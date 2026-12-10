// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Functions.Cli.Common;
using Azure.Functions.Cli.Telemetry;
using NSubstitute;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Azure.Functions.Cli.Tests.Telemetry;

[Collection("Telemetry")]
public sealed class TelemetryPipelineTests
{
    [Fact]
    public void DiskActivityExporter_FiltersSensitiveDataAndPreservesFailureShape()
    {
        string directory = CreateTemporaryDirectory();
        TelemetryOptions options = CreateOptions(directory);
        TelemetryStorage storage = new(TimeProvider.System);
        DiskActivityExporter exporter = new(storage, options, TimeProvider.System);
        using DiskActivityListener listener = new(exporter);

        using (Activity? activity = CliTelemetry.Trace.StartCommandActivity())
        {
            activity.Should().NotBeNull();
            activity.SetCommandName("start");
            activity.DisplayName = @"C:\private-display-name";
            activity.SetTag("user.path", @"C:\secret");
            activity.AddEvent(new("secret", tags: new ActivityTagsCollection { ["message"] = "do not persist" }));
            activity.Fail(new InvalidOperationException("private message"));
        }

        TelemetryFile file = storage.ReadPending(directory, options).Should().ContainSingle().Subject;
        TelemetryRecord record = file.Envelope.Records.Should().ContainSingle().Subject;
        record.Name.Should().Be(Azure.Functions.Cli.Telemetry.ActivityExtensions.CommandActivityName);
        record.IsError.Should().BeTrue();
        record.TraceId.Should().NotBeNullOrEmpty();
        record.SpanId.Should().NotBeNullOrEmpty();
        record.Attributes.Should().ContainSingle(attribute =>
            attribute.Key == TelemetryConventions.CliCommandName && attribute.StringValue == "start");
        record.Attributes.Should().ContainSingle(attribute =>
            attribute.Key == TelemetryConventions.ErrorType
            && attribute.StringValue == typeof(InvalidOperationException).FullName);
        record.Attributes.Should().NotContain(attribute => attribute.Key == "user.path");
        File.ReadAllText(file.Path).Should()
            .NotContain("private message")
            .And.NotContain(@"C:\secret")
            .And.NotContain(@"C:\private-display-name")
            .And.NotContain("do not persist");

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void DiskMetricListener_PersistsOnlyApprovedInstrumentsAndTags()
    {
        string directory = CreateTemporaryDirectory();
        TelemetryOptions options = CreateOptions(directory);
        TelemetryStorage storage = new(TimeProvider.System);
        using DiskMetricListener listener = new(storage, options, TimeProvider.System);

        CliTelemetry.Metric.RecordCommand("help", exitCode: 0, durationMs: 42);
        listener.Flush().Should().BeTrue();

        IReadOnlyList<TelemetryRecord> records = storage.ReadPending(directory, options)
            .SelectMany(file => file.Envelope.Records)
            .ToArray();
        records.Should().HaveCount(2);
        records.Select(record => record.InstrumentName).Should().BeEquivalentTo(
            [TelemetryConventions.CommandCountInstrument, TelemetryConventions.CommandDurationInstrument]);
        records.Should().OnlyContain(record => record.Attributes.All(attribute =>
            attribute.Key == TelemetryConventions.CliCommandName
            || attribute.Key == TelemetryConventions.ProcessExitCode));

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void TelemetryStorage_QueueBoundsEvictOldestDeterministically()
    {
        string directory = CreateTemporaryDirectory();
        TelemetryOptions options = CreateOptions(directory);
        options.MaximumQueueFiles = 2;
        TelemetryStorage storage = new(TimeProvider.System);
        DateTimeOffset start = DateTimeOffset.UtcNow;

        TelemetryRecord oldest = CreateRecord("00000000000000000000000000000001", start);
        TelemetryRecord middle = CreateRecord("00000000000000000000000000000002", start.AddTicks(1));
        TelemetryRecord newest = CreateRecord("00000000000000000000000000000003", start.AddTicks(2));
        storage.Write(directory, [oldest], options).Should().BeTrue();
        storage.Write(directory, [middle], options).Should().BeTrue();
        storage.Write(directory, [newest], options).Should().BeTrue();

        storage.ReadPending(directory, options).SelectMany(file => file.Envelope.Records).Select(record => record.ItemId).Should()
            .Equal(middle.ItemId, newest.ItemId);

        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void TelemetryStorage_InvalidSchemaEnvelopeIsQuarantinedAfterRead()
    {
        string directory = CreateTemporaryDirectory();
        string queueDirectory = Path.Combine(directory, "queue");
        Directory.CreateDirectory(queueDirectory);
        string path = Path.Combine(queueDirectory, "invalid.telemetry.json");
        TelemetryRecord invalid = CreateRecord(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow) with { TraceId = null };
        TelemetryQueueEnvelope envelope = new()
        {
            BatchId = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = invalid.CreatedAtUtc,
            Records = [invalid],
        };
        using (FileStream stream = File.Create(path))
        {
            JsonSerializer.Serialize(stream, envelope, TelemetryJsonContext.Default.TelemetryQueueEnvelope);
        }

        TelemetryStorage storage = new(TimeProvider.System);
        IReadOnlyList<TelemetryFile> pending = storage.ReadPending(directory, CreateOptions(directory));

        pending.Should().BeEmpty();
        File.Exists(path).Should().BeFalse();
        File.Exists($"{path}.invalid").Should().BeTrue();
        Directory.Delete(directory, recursive: true);
    }

    [Fact]
    public void DiskActivityListener_StorageFailureDoesNotEscapeActivityStop()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        storage.Write(
                Arg.Any<string>(),
                Arg.Any<IReadOnlyList<TelemetryRecord>>(),
                Arg.Any<TelemetryOptions>(),
                Arg.Any<bool>())
            .Returns(_ => throw new IOException("disk unavailable"));
        DiskActivityExporter exporter = new(storage, CreateOptions("storage"), TimeProvider.System);
        using DiskActivityListener listener = new(exporter);

        Action stop = () =>
        {
            using Activity? activity = CliTelemetry.Trace.StartCommandActivity();
            activity.Should().NotBeNull();
        };

        stop.Should().NotThrow();
    }

    [Fact]
    public void ExplicitFlushMetricReader_UsesDeltaAndDisposeDoesNotRepeatLastExport()
    {
        const string meterName = "test.telemetry.explicit-flush";
        CountingMetricExporter exporter = new();
        using Meter meter = new(meterName);
        MeterProvider provider = Sdk.CreateMeterProviderBuilder()
            .AddMeter(meterName)
            .AddReader(new ExplicitFlushMetricReader(exporter))
            .Build();
        Counter<long> counter = meter.CreateCounter<long>("test.counter");
        counter.Add(1);

        provider.ForceFlush().Should().BeTrue();
        counter.Add(1);
        provider.ForceFlush().Should().BeTrue();
        provider.Dispose();

        exporter.ExportedSums.Should().Equal(1, 1);
    }

    [Fact]
    public void ResultTrackingTransport_EarlierFailureIsNotClearedByLaterSuccess()
    {
        SequenceTransport inner = new(HttpStatusCode.InternalServerError, HttpStatusCode.OK);
        ResultTrackingTransport transport = new(inner);
        transport.Reset();

        Send(transport);
        Send(transport);

        transport.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task TelemetryUploadCommand_AcquiresLockBeforeSenderAndDeletesOnlyAfterSuccess()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryOptions options = CreateOptions("storage");
        TelemetryFile file = CreateFile(CreateRecord(Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow));
        int readCount = 0;
        storage.ReadPending(options.StorageDirectory, options).Returns(_ => readCount++ == 0 ? [file] : []);
        storage.HasPendingTelemetry(options.StorageDirectory, options).Returns(false);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        bool lockAcquired = false;
        fileLock.TryAcquire(options.DrainLockFilePath).Returns(_ =>
        {
            lockAcquired = true;
            return Substitute.For<IDisposable>();
        });
        ITelemetryBatchSender sender = Substitute.For<ITelemetryBatchSender>();
        sender.Export(Arg.Any<IReadOnlyList<TelemetryRecord>>()).Returns(new TelemetryBatchSendResult(true, true));
        ITelemetryBatchSenderFactory senderFactory = Substitute.For<ITelemetryBatchSenderFactory>();
        senderFactory.Create().Returns(_ =>
        {
            lockAcquired.Should().BeTrue();
            return sender;
        });
        IProcessEnvironment environment = Substitute.For<IProcessEnvironment>();
        TelemetryUploadCommand command = new(storage, fileLock, senderFactory, environment, TimeProvider.System, options);

        int exitCode = await command.RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        storage.Received(1).Delete(file);
        sender.Received(1).Export(Arg.Is<IReadOnlyList<TelemetryRecord>>(records => records.Count == 1));
    }

    [Theory]
    [InlineData(TelemetryConfiguration.OptOutEnvironmentVariable)]
    [InlineData(TelemetryConfiguration.LegacyOptOutEnvironmentVariable)]
    [InlineData(TelemetryConfiguration.DotNetOptOutEnvironmentVariable)]
    public async Task TelemetryUploadCommand_OptedOutDeletesQueueWithoutAcquiringLock(string variable)
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryOptions options = CreateOptions("storage");
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IProcessEnvironment environment = Substitute.For<IProcessEnvironment>();
        environment.Get(variable).Returns("1");
        TelemetryUploadCommand command = new(
            storage,
            fileLock,
            Substitute.For<ITelemetryBatchSenderFactory>(),
            environment,
            TimeProvider.System,
            options);

        int exitCode = await command.RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        storage.Received(1).DeleteAll(options.TelemetryRoot);
        fileLock.DidNotReceive().TryAcquire(Arg.Any<string>());
    }

    [Fact]
    public void IngestionEndpointResolver_RegionalEndpointDoesNotProbe()
    {
        StubHttpMessageHandler handler = new(_ => throw new InvalidOperationException("Regional endpoints must not be probed."));
        using HttpClient client = new(handler);
        IngestionEndpointResolver resolver = new(client, TimeProvider.System);

        string result = resolver.Resolve(
            "InstrumentationKey=11111111-1111-1111-1111-111111111111;"
            + "IngestionEndpoint=https://westus-0.in.applicationinsights.azure.com/");

        result.Should().Contain("westus-0.in.applicationinsights.azure.com");
        handler.RequestCount.Should().Be(0);
    }

    [Fact]
    public void IngestionEndpointResolver_GlobalEndpointAcceptsOnlyTrustedRedirect()
    {
        StubHttpMessageHandler handler = new(_ => new(HttpStatusCode.TemporaryRedirect)
        {
            Headers =
            {
                Location = new Uri("https://westus-0.in.applicationinsights.azure.com/v2.1/track"),
            },
        });
        using HttpClient client = new(handler);
        IngestionEndpointResolver resolver = new(client, TimeProvider.System);

        string result = resolver.Resolve(
            "InstrumentationKey=11111111-1111-1111-1111-111111111111;"
            + "IngestionEndpoint=https://dc.services.visualstudio.com/");

        result.Should().Contain("IngestionEndpoint=https://westus-0.in.applicationinsights.azure.com/");
        handler.RequestCount.Should().Be(1);
    }

    [Fact]
    public void BackgroundProcessLauncher_StartUsesHiddenPathAndNoInheritedHandles()
    {
        CapturingProcessLauncher launcher = new();

        launcher.Start("func.exe", null, "home");

        launcher.StartInfo.Should().NotBeNull();
        launcher.StartInfo.ArgumentList.Should().Equal(TelemetryUploadCommand.CommandName);
        launcher.StartInfo.InheritedHandles.Should().BeEmpty();
        launcher.StartInfo.StartDetached.Should().BeTrue();
        launcher.StartInfo.Environment[Azure.Functions.Cli.Abstractions.Common.Constants.FuncHomeEnvironmentVariable]
            .Should().Be("home");
        launcher.StartInfo.StandardInputHandle.Should().NotBeNull();
        launcher.StartInfo.StandardOutputHandle.Should().NotBeNull();
        launcher.StartInfo.StandardErrorHandle.Should().NotBeNull();
    }

    [Fact]
    public void BackgroundProcessLauncher_MuxerInvocationIncludesEntryAssembly()
    {
        CapturingProcessLauncher launcher = new();

        launcher.Start("dotnet", @"C:\tools\func.dll", "home");

        launcher.StartInfo.Should().NotBeNull();
        launcher.StartInfo.ArgumentList.Should().Equal(@"C:\tools\func.dll", TelemetryUploadCommand.CommandName);
    }

    [Fact]
    public void TelemetryRuntimeFactory_NoticeNotRecordedDoesNotCreatePipeline()
    {
        string home = CreateTemporaryDirectory();
        ITelemetryNoticeStore noticeStore = Substitute.For<ITelemetryNoticeStore>();
        noticeStore.IsRecorded(home).Returns(false);
        TelemetryRuntimeFactory factory = CreateRuntimeFactory(home, noticeStore, Substitute.For<IProcessEnvironment>());

        using TelemetryRuntime? runtime = factory.Create();

        runtime.Should().BeNull();
        Directory.EnumerateFiles(Path.Combine(home, "telemetry"), "*.telemetry.json", SearchOption.AllDirectories)
            .Should().BeEmpty();
        Directory.Delete(home, recursive: true);
    }

    [Theory]
    [InlineData(TelemetryConfiguration.OptOutEnvironmentVariable)]
    [InlineData(TelemetryConfiguration.LegacyOptOutEnvironmentVariable)]
    [InlineData(TelemetryConfiguration.DotNetOptOutEnvironmentVariable)]
    public void TelemetryRuntimeFactory_OptedOutDeletesExistingQueue(string variable)
    {
        string home = CreateTemporaryDirectory();
        string root = Path.Combine(home, "telemetry");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, "queued.telemetry.json"), "{}");
        IProcessEnvironment environment = Substitute.For<IProcessEnvironment>();
        environment.Get(variable).Returns("true");
        ITelemetryNoticeStore noticeStore = Substitute.For<ITelemetryNoticeStore>();
        noticeStore.IsRecorded(home).Returns(true);
        TelemetryRuntimeFactory factory = CreateRuntimeFactory(home, noticeStore, environment);

        using TelemetryRuntime? runtime = factory.Create();

        runtime.Should().BeNull();
        Directory.Exists(root).Should().BeFalse();
        Directory.Delete(home, recursive: true);
    }

    [Fact]
    public void TelemetryRuntimeFactory_UnconfiguredBuildPreservesExistingQueue()
    {
        string home = CreateTemporaryDirectory();
        string root = Path.Combine(home, "telemetry");
        Directory.CreateDirectory(root);
        string queued = Path.Combine(root, "queued.telemetry.json");
        File.WriteAllText(queued, "{}");
        ITelemetryNoticeStore noticeStore = Substitute.For<ITelemetryNoticeStore>();
        noticeStore.IsRecorded(home).Returns(true);
        TelemetryRuntimeFactory factory = CreateRuntimeFactory(
            home,
            noticeStore,
            Substitute.For<IProcessEnvironment>(),
            configuredConnectionString:
                "InstrumentationKey=00000000-0000-0000-0000-000000000000;"
                + "IngestionEndpoint=https://dc.services.visualstudio.com/");

        using TelemetryRuntime? runtime = factory.Create();

        runtime.Should().BeNull();
        File.Exists(queued).Should().BeTrue();
        Directory.Delete(home, recursive: true);
    }

    [Fact]
    public async Task TelemetryRuntime_SuppressedUploadDoesNotStartBackgroundProcess()
    {
        string home = CreateTemporaryDirectory();
        IProcessEnvironment environment = Substitute.For<IProcessEnvironment>();
        environment.Get(TelemetryConfiguration.SuppressUploadEnvironmentVariable).Returns("1");
        ITelemetryNoticeStore noticeStore = Substitute.For<ITelemetryNoticeStore>();
        noticeStore.IsRecorded(home).Returns(true);
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        using TelemetryRuntime? runtime = CreateRuntimeFactory(home, noticeStore, environment, processLauncher).Create();

        runtime.Should().NotBeNull();
        await runtime.CompleteAsync("help", TestContext.Current.CancellationToken);

        processLauncher.DidNotReceive().Start(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>());
        Directory.Delete(home, recursive: true);
    }

    [Fact]
    public async Task TelemetryUploadCommand_FailedSendPreservesStableItemForRetry()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryOptions options = CreateOptions("storage");
        TelemetryFile file = CreateFile(CreateRecord("11111111111111111111111111111111", DateTimeOffset.UtcNow));
        int readCount = 0;
        storage.ReadPending(options.StorageDirectory, options).Returns(_ => readCount++ == 0 ? [file] : []);
        storage.HasPendingTelemetry(options.StorageDirectory, options).Returns(false);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire(options.DrainLockFilePath).Returns(Substitute.For<IDisposable>());
        ITelemetryBatchSender sender = Substitute.For<ITelemetryBatchSender>();
        sender.Export(Arg.Any<IReadOnlyList<TelemetryRecord>>()).Returns(new TelemetryBatchSendResult(false, false));
        ITelemetryBatchSenderFactory senderFactory = Substitute.For<ITelemetryBatchSenderFactory>();
        senderFactory.Create().Returns(sender);
        TelemetryUploadCommand command = new(
            storage,
            fileLock,
            senderFactory,
            Substitute.For<IProcessEnvironment>(),
            TimeProvider.System,
            options);

        int exitCode = await command.RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        storage.DidNotReceive().Delete(Arg.Any<TelemetryFile>());
        sender.Received(1).Export(Arg.Is<IReadOnlyList<TelemetryRecord>>(records =>
            records.Single().ItemId == file.Envelope.Records.Single().ItemId));
    }

    [Fact]
    public async Task TelemetryUploadCommand_PartialSignalSuccessRetriesOnlyFailedSignal()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryOptions options = CreateOptions("storage");
        TelemetryRecord activity = CreateRecord("11111111111111111111111111111111", DateTimeOffset.UtcNow);
        TelemetryRecord metric = activity with
        {
            ItemId = "22222222222222222222222222222222",
            SignalKind = TelemetrySignalKind.Metric,
            Name = null,
            DisplayName = null,
            InstrumentName = TelemetryConventions.CommandCountInstrument,
            LongValue = 1,
        };
        TelemetryFile file = CreateFile(activity, metric);
        TelemetryFile? rewritten = null;
        storage.Write(
                Arg.Any<string>(),
                Arg.Any<IReadOnlyList<TelemetryRecord>>(),
                Arg.Any<TelemetryOptions>(),
                Arg.Any<bool>())
            .Returns(call =>
            {
                rewritten = CreateFile([.. call.Arg<IReadOnlyList<TelemetryRecord>>()]);
                return true;
            });
        int readCount = 0;
        storage.ReadPending(options.StorageDirectory, options).Returns(_ => readCount++ switch
        {
            0 => [file],
            1 => [rewritten!],
            _ => [],
        });
        storage.HasPendingTelemetry(options.StorageDirectory, options).Returns(false);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire(options.DrainLockFilePath).Returns(Substitute.For<IDisposable>());
        ITelemetryBatchSender sender = Substitute.For<ITelemetryBatchSender>();
        sender.Export(Arg.Any<IReadOnlyList<TelemetryRecord>>()).Returns(
            new TelemetryBatchSendResult(true, false),
            new TelemetryBatchSendResult(true, true));
        ITelemetryBatchSenderFactory senderFactory = Substitute.For<ITelemetryBatchSenderFactory>();
        senderFactory.Create().Returns(sender);
        TelemetryUploadCommand command = new(
            storage,
            fileLock,
            senderFactory,
            Substitute.For<IProcessEnvironment>(),
            TimeProvider.System,
            options);

        int exitCode = await command.RunAsync(TestContext.Current.CancellationToken);

        exitCode.Should().Be(0);
        storage.Received(1).Write(
            options.StorageDirectory,
            Arg.Is<IReadOnlyList<TelemetryRecord>>(records =>
                records.Count == 1
                && records[0].ItemId == metric.ItemId
                && records[0].SignalKind == TelemetrySignalKind.Metric),
            options,
            enforceBounds: false);
        storage.Received(1).Delete(file);
        sender.Received(2).Export(Arg.Any<IReadOnlyList<TelemetryRecord>>());
        sender.Received(1).Export(Arg.Is<IReadOnlyList<TelemetryRecord>>(records =>
            records.Count == 1
            && records[0].ItemId == metric.ItemId
            && records[0].SignalKind == TelemetrySignalKind.Metric));
    }

    [Fact]
    public async Task TelemetryUploadLauncher_LaunchLockHeldDoesNotStartDuplicate()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryOptions options = CreateOptions("storage");
        storage.HasPendingTelemetry(options.StorageDirectory, options).Returns(true);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire(options.LaunchLockFilePath).Returns((IDisposable?)null);
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        TelemetryUploadLauncher launcher = new(storage, fileLock, processLauncher, options);

        await launcher.EnsureRunningAsync(TestContext.Current.CancellationToken);

        processLauncher.DidNotReceive().Start(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>());
    }

    [Fact]
    public async Task TelemetryUploadLauncher_ActiveDrainLockDoesNotStartDuplicate()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryOptions options = CreateOptions("storage");
        storage.HasPendingTelemetry(options.StorageDirectory, options).Returns(true);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire(options.LaunchLockFilePath).Returns(Substitute.For<IDisposable>());
        fileLock.TryAcquire(options.DrainLockFilePath).Returns((IDisposable?)null);
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        TelemetryUploadLauncher launcher = new(storage, fileLock, processLauncher, options);

        await launcher.EnsureRunningAsync(TestContext.Current.CancellationToken);

        processLauncher.DidNotReceive().Start(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<string>());
    }

    [Fact]
    public async Task TelemetryUploadLauncher_NoActiveUploaderStartsBackgroundProcess()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryOptions options = CreateOptions("storage");
        storage.HasPendingTelemetry(options.StorageDirectory, options).Returns(true);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire(options.LaunchLockFilePath).Returns(Substitute.For<IDisposable>());
        fileLock.TryAcquire(options.DrainLockFilePath).Returns(Substitute.For<IDisposable>());
        IBackgroundProcessLauncher processLauncher = Substitute.For<IBackgroundProcessLauncher>();
        TelemetryUploadLauncher launcher = new(storage, fileLock, processLauncher, options);

        await launcher.EnsureRunningAsync(TestContext.Current.CancellationToken);

        processLauncher.Received(1).Start(options.ExecutablePath, options.EntryAssemblyPath, options.FuncHomeDirectory);
    }

    [Fact]
    public void TelemetryUploadCommand_ExactHiddenPathOnly()
    {
        TelemetryUploadCommand.IsRequested([TelemetryUploadCommand.CommandName]).Should().BeTrue();
        TelemetryUploadCommand.IsRequested([]).Should().BeFalse();
        TelemetryUploadCommand.IsRequested([TelemetryUploadCommand.CommandName, "extra"]).Should().BeFalse();
    }

    private static TelemetryOptions CreateOptions(string directory) => new()
    {
        StorageDirectory = directory,
        TelemetryRoot = directory,
        DrainLockFilePath = Path.Combine(directory, "drain.lock"),
        LaunchLockFilePath = Path.Combine(directory, "launch.lock"),
        ExecutablePath = "func",
        FuncHomeDirectory = directory,
        ConnectionString =
            "InstrumentationKey=11111111-1111-1111-1111-111111111111;"
            + "IngestionEndpoint=https://westus-0.in.applicationinsights.azure.com/",
        RetryInterval = TimeSpan.Zero,
    };

    private static TelemetryRecord CreateRecord(string id, DateTimeOffset createdAt) => new()
    {
        ItemId = id,
        CreatedAtUtc = createdAt,
        SignalKind = TelemetrySignalKind.Activity,
        Name = Azure.Functions.Cli.Telemetry.ActivityExtensions.CommandActivityName,
        TraceId = "11111111111111111111111111111111",
        SpanId = "2222222222222222",
        StartTimeUtc = createdAt,
        DurationTicks = 1,
    };

    private static TelemetryFile CreateFile(params TelemetryRecord[] records) => new(
        "record.json",
        new TelemetryQueueEnvelope
        {
            BatchId = Guid.NewGuid().ToString("N"),
            CreatedAtUtc = records.Min(record => record.CreatedAtUtc),
            Records = records,
        });

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), $"func-telemetry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Send(HttpPipelineTransport transport)
    {
        using Request request = transport.CreateRequest();
        using HttpMessage message = new(request, new ResponseClassifier());
        transport.Process(message);
    }

    private static TelemetryRuntimeFactory CreateRuntimeFactory(
        string home,
        ITelemetryNoticeStore noticeStore,
        IProcessEnvironment environment,
        IBackgroundProcessLauncher? processLauncher = null,
        string configuredConnectionString =
            "InstrumentationKey=11111111-1111-1111-1111-111111111111;"
            + "IngestionEndpoint=https://westus-0.in.applicationinsights.azure.com/")
    {
        TimeProvider timeProvider = TimeProvider.System;
        return new(
            new TestTelemetryDirectoryProvider(home),
            new TelemetryStorage(timeProvider),
            new TelemetryFileLock(),
            processLauncher ?? Substitute.For<IBackgroundProcessLauncher>(),
            noticeStore,
            environment,
            timeProvider,
            configuredConnectionString);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responseFactory =
            responseFactory ?? throw new ArgumentNullException(nameof(responseFactory));

        public int RequestCount { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return _responseFactory(request);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    private sealed class CapturingProcessLauncher : BackgroundProcessLauncher
    {
        public ProcessStartInfo? StartInfo { get; private set; }

        protected override void Start(ProcessStartInfo startInfo) => StartInfo = startInfo;
    }

    private sealed class SequenceTransport(params HttpStatusCode[] statuses) : HttpPipelineTransport
    {
        private readonly Queue<HttpStatusCode> _statuses = new(statuses);
        private readonly HttpPipelineTransport _requests = new HttpClientTransport();

        public override Request CreateRequest() => _requests.CreateRequest();

        public override void Process(HttpMessage message) =>
            message.Response = new TestResponse((int)_statuses.Dequeue());

        public override ValueTask ProcessAsync(HttpMessage message)
        {
            Process(message);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class TestResponse(int status) : Response
    {
        public override int Status { get; } = status;

        public override string ReasonPhrase => string.Empty;

        public override Stream? ContentStream { get; set; }

        public override string ClientRequestId { get; set; } = string.Empty;

        public override void Dispose()
        {
        }

        protected override bool ContainsHeader(string name) => false;

        protected override IEnumerable<HttpHeader> EnumerateHeaders() => [];

        protected override bool TryGetHeader(string name, out string value)
        {
            value = null!;
            return false;
        }

        protected override bool TryGetHeaderValues(string name, out IEnumerable<string> values)
        {
            values = null!;
            return false;
        }
    }

    private sealed class CountingMetricExporter : BaseExporter<Metric>
    {
        public List<long> ExportedSums { get; } = [];

        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (Metric metric in batch)
            {
                foreach (ref readonly MetricPoint point in metric.GetMetricPoints())
                {
                    ExportedSums.Add(point.GetSumLong());
                }
            }

            return ExportResult.Success;
        }
    }

    private sealed class TestTelemetryDirectoryProvider(string home) : TelemetryDirectoryProvider
    {
        protected override string GetFuncHomePath() => home;
    }
}
