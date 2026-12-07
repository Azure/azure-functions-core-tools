// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using Azure.Functions.Cli.Telemetry;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Telemetry;

public class TelemetryUploaderTests
{
    [Fact]
    public async Task DrainAsync_LockHeldByAnotherUploader_DoesNotCreateExporter()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire("lock").Returns((IDisposable?)null);
        ITelemetryBatchExporterFactory exporterFactory = Substitute.For<ITelemetryBatchExporterFactory>();
        TelemetryUploader uploader = CreateUploader(storage, fileLock, exporterFactory);

        await uploader.DrainAsync(TestContext.Current.CancellationToken);

        exporterFactory.DidNotReceive().Create();
        storage.DidNotReceive().ReadPending(Arg.Any<string>());
    }

    public class TelemetryStorageTests
    {
        [Fact]
        public void Write_ValidEnvelope_PersistsReadableTelemetryFile()
        {
            string storageDirectory = CreateTemporaryDirectory();
            TelemetryStorage storage = new();
            TelemetryEnvelope envelope = CreateEnvelope();

            try
            {
                storage.Write(storageDirectory, envelope);

                TelemetryFile persisted = storage.ReadPending(storageDirectory).Should().ContainSingle().Subject;
                persisted.Envelope.Should().Be(envelope);
                persisted.Path.Should().EndWith(".telemetry.json");
            }
            finally
            {
                Directory.Delete(storageDirectory, recursive: true);
            }
        }

        [Fact]
        public void HasPendingTelemetry_UnrelatedAndMalformedFiles_ReturnsFalse()
        {
            string storageDirectory = CreateTemporaryDirectory();
            string queueDirectory = Path.Combine(storageDirectory, "queue");
            Directory.CreateDirectory(queueDirectory);
            File.WriteAllText(Path.Combine(queueDirectory, "uploader.lock"), string.Empty);
            string malformedPath = Path.Combine(queueDirectory, "malformed.telemetry.json");
            File.WriteAllText(malformedPath, "{");
            TelemetryStorage storage = new();

            try
            {
                bool result = storage.HasPendingTelemetry(storageDirectory);

                result.Should().BeFalse();
                File.Exists($"{malformedPath}.invalid").Should().BeTrue();
            }
            finally
            {
                Directory.Delete(storageDirectory, recursive: true);
            }
        }

        private static string CreateTemporaryDirectory()
        {
            string path = Path.Combine(Path.GetTempPath(), $"func-telemetry-storage-{Guid.NewGuid():N}");
            Directory.CreateDirectory(path);
            return path;
        }

        private static TelemetryEnvelope CreateEnvelope() => new()
        {
            StartTimeUtc = DateTimeOffset.UtcNow,
            DurationMilliseconds = 42,
            CommandName = "workload list",
            ExitCode = 0,
        };
    }

    [Fact]
    public async Task DrainAsync_PendingTelemetry_AcquiresLockBeforeCreatingExporterAndDeletesSuccessfulBatch()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryFile file = new("telemetry.json", CreateEnvelope());
        int readCount = 0;
        storage.ReadPending("storage").Returns(_ => readCount++ == 0 ? [file] : []);
        storage.HasPendingTelemetry("storage").Returns(false);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IDisposable lease = Substitute.For<IDisposable>();
        bool lockAcquired = false;
        fileLock.TryAcquire("lock").Returns(_ =>
        {
            lockAcquired = true;
            return lease;
        });
        ITelemetryBatchExporter exporter = Substitute.For<ITelemetryBatchExporter>();
        exporter.Export(Arg.Any<IReadOnlyList<TelemetryEnvelope>>()).Returns(true);
        ITelemetryBatchExporterFactory exporterFactory = Substitute.For<ITelemetryBatchExporterFactory>();
        bool exporterCreatedAfterLock = false;
        exporterFactory.Create().Returns(_ =>
        {
            exporterCreatedAfterLock = lockAcquired;
            return exporter;
        });
        exporterFactory.HasPendingTelemetry().Returns(false);
        TelemetryUploader uploader = CreateUploader(storage, fileLock, exporterFactory);

        await uploader.DrainAsync(TestContext.Current.CancellationToken);

        exporterCreatedAfterLock.Should().BeTrue();
        exporter.Received(1).Export(Arg.Is<IReadOnlyList<TelemetryEnvelope>>(batch => batch.Count == 1));
        storage.Received(1).Delete(file);
        lease.Received(1).Dispose();
    }

    [Fact]
    public async Task DrainAsync_TransientExporterCreationFailure_RetriesWithoutDeletingTelemetry()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryFile file = new("telemetry.json", CreateEnvelope());
        int readCount = 0;
        storage.ReadPending("storage").Returns(_ => readCount++ < 2 ? [file] : []);
        storage.HasPendingTelemetry("storage").Returns(false);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire("lock").Returns(Substitute.For<IDisposable>());
        ITelemetryBatchExporter exporter = Substitute.For<ITelemetryBatchExporter>();
        exporter.Export(Arg.Any<IReadOnlyList<TelemetryEnvelope>>()).Returns(true);
        ITelemetryBatchExporterFactory exporterFactory = Substitute.For<ITelemetryBatchExporterFactory>();
        exporterFactory.Create().Returns(
            _ => throw new HttpRequestException(),
            _ => exporter);
        TelemetryUploader uploader = CreateUploader(storage, fileLock, exporterFactory);

        await uploader.DrainAsync(TestContext.Current.CancellationToken);

        exporterFactory.Received(2).Create();
        exporter.Received(1).Export(Arg.Is<IReadOnlyList<TelemetryEnvelope>>(batch => batch.Count == 1));
        storage.Received(1).Delete(file);
    }

    [Fact]
    public async Task DrainAsync_MaximumRuntimeElapsed_PreservesBacklogAndReleasesLock()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IDisposable lease = Substitute.For<IDisposable>();
        fileLock.TryAcquire("lock").Returns(lease);
        ITelemetryBatchExporterFactory exporterFactory = Substitute.For<ITelemetryBatchExporterFactory>();
        TelemetryUploader uploader = CreateUploader(storage, fileLock, exporterFactory, maximumRuntime: TimeSpan.Zero);

        await uploader.DrainAsync(TestContext.Current.CancellationToken);

        lease.Received(1).Dispose();
        exporterFactory.DidNotReceive().Create();
        storage.DidNotReceive().Delete(Arg.Any<TelemetryFile>());
    }

    [Fact]
    public async Task DrainAsync_ExporterBacklogWithoutEnvelopes_DrivesExporterUntilCancelled()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IDisposable lease = Substitute.For<IDisposable>();
        fileLock.TryAcquire("lock").Returns(lease);
        ITelemetryBatchExporter exporter = Substitute.For<ITelemetryBatchExporter>();
        exporter.Export(Arg.Any<IReadOnlyList<TelemetryEnvelope>>()).Returns(true);
        ITelemetryBatchExporterFactory exporterFactory = Substitute.For<ITelemetryBatchExporterFactory>();
        exporterFactory.HasPendingTelemetry().Returns(true);
        exporterFactory.Create().Returns(exporter);
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();
        TelemetryUploader uploader = CreateUploader(
            storage,
            fileLock,
            exporterFactory,
            retryInterval: TimeSpan.FromMinutes(1));

        Func<Task> act = () => uploader.DrainAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        exporter.Received(1).Export(Arg.Is<IReadOnlyList<TelemetryEnvelope>>(batch => batch.Count == 0));
        exporter.Received(1).Dispose();
        lease.Received(1).Dispose();
    }

    [Fact]
    public async Task DrainAsync_BacklogExceedsBatchLimit_ExportsOnlyBoundedBatch()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        TelemetryFile[] files =
        [
            .. Enumerable.Range(0, 513)
                .Select(index => new TelemetryFile($"{index}.telemetry.json", CreateEnvelope())),
        ];
        int readCount = 0;
        storage.ReadPending("storage").Returns(_ => readCount++ == 0 ? files : []);
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        fileLock.TryAcquire("lock").Returns(Substitute.For<IDisposable>());
        ITelemetryBatchExporter exporter = Substitute.For<ITelemetryBatchExporter>();
        exporter.Export(Arg.Any<IReadOnlyList<TelemetryEnvelope>>()).Returns(true);
        ITelemetryBatchExporterFactory exporterFactory = Substitute.For<ITelemetryBatchExporterFactory>();
        exporterFactory.Create().Returns(exporter);
        TelemetryUploader uploader = CreateUploader(storage, fileLock, exporterFactory);

        await uploader.DrainAsync(TestContext.Current.CancellationToken);

        exporter.Received(1).Export(Arg.Is<IReadOnlyList<TelemetryEnvelope>>(batch => batch.Count == 512));
        storage.Received(512).Delete(Arg.Any<TelemetryFile>());
    }

    [Fact]
    public async Task DrainAsync_WorkAppearsAfterLockRelease_ReacquiresLock()
    {
        ITelemetryStorage storage = Substitute.For<ITelemetryStorage>();
        ITelemetryFileLock fileLock = Substitute.For<ITelemetryFileLock>();
        IDisposable firstLease = Substitute.For<IDisposable>();
        IDisposable secondLease = Substitute.For<IDisposable>();
        fileLock.TryAcquire("lock").Returns(firstLease, secondLease);
        ITelemetryBatchExporterFactory exporterFactory = Substitute.For<ITelemetryBatchExporterFactory>();
        exporterFactory.HasPendingTelemetry().Returns(false, true, false, false);
        TelemetryUploader uploader = CreateUploader(storage, fileLock, exporterFactory);

        await uploader.DrainAsync(TestContext.Current.CancellationToken);

        fileLock.Received(2).TryAcquire("lock");
        firstLease.Received(1).Dispose();
        secondLease.Received(1).Dispose();
    }

    private static TelemetryUploader CreateUploader(
        ITelemetryStorage storage,
        ITelemetryFileLock fileLock,
        ITelemetryBatchExporterFactory exporterFactory,
        TimeSpan? retryInterval = null,
        TimeSpan? maximumRuntime = null)
    {
        return new(
            storage,
            fileLock,
            exporterFactory,
            TimeProvider.System,
            Options.Create(new TelemetryStorageOptions
            {
                StorageDirectory = "storage",
                LockFilePath = "lock",
                RetryInterval = retryInterval ?? TimeSpan.Zero,
                MaximumRuntime = maximumRuntime ?? TimeSpan.FromMinutes(5),
            }));
    }

    private static TelemetryEnvelope CreateEnvelope() => new()
    {
        StartTimeUtc = DateTimeOffset.UtcNow,
        DurationMilliseconds = 1,
        CommandName = "test",
        ExitCode = 0,
    };
}
