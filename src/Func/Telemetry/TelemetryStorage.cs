// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Azure.Functions.Cli.Telemetry;

internal enum TelemetrySignalKind
{
    Activity,
    Metric,
}

internal sealed record TelemetryAttribute
{
    public required string Key { get; init; }

    public string? StringValue { get; init; }

    public long? LongValue { get; init; }
}

internal sealed record TelemetryRecord
{
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string ItemId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    public required TelemetrySignalKind SignalKind { get; init; }

    public string? ProducerVersion { get; init; }

    public string? OsType { get; init; }

    public string? OsArchitecture { get; init; }

    public string? RuntimeDescription { get; init; }

    public string? Name { get; init; }

    public string? DisplayName { get; init; }

    public string? TraceId { get; init; }

    public string? SpanId { get; init; }

    public string? ParentSpanId { get; init; }

    public DateTimeOffset? StartTimeUtc { get; init; }

    public long? DurationTicks { get; init; }

    public bool IsError { get; init; }

    public string? InstrumentName { get; init; }

    public long? LongValue { get; init; }

    public double? DoubleValue { get; init; }

    public long? Count { get; init; }

    public IReadOnlyList<TelemetryAttribute> Attributes { get; init; } = [];
}

internal sealed record TelemetryQueueEnvelope
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string BatchId { get; init; }

    public required DateTimeOffset CreatedAtUtc { get; init; }

    public required IReadOnlyList<TelemetryRecord> Records { get; init; }
}

internal sealed record TelemetryFile(string Path, TelemetryQueueEnvelope Envelope);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(TelemetryQueueEnvelope))]
internal sealed partial class TelemetryJsonContext : JsonSerializerContext;

internal interface ITelemetryStorage
{
    public bool Write(
        string storageDirectory,
        IReadOnlyList<TelemetryRecord> records,
        TelemetryOptions options,
        bool enforceBounds = true);

    public void EnforceBounds(string storageDirectory, TelemetryOptions options);

    public IReadOnlyList<TelemetryFile> ReadPending(string storageDirectory, TelemetryOptions options);

    public void Delete(TelemetryFile file);

    public bool HasPendingTelemetry(string storageDirectory, TelemetryOptions options);

    public void DeleteOtherPartitions(string telemetryRoot, string currentStorageDirectory);

    public bool IsOptedOut(string telemetryRoot);

    public bool MarkOptedOut(string telemetryRoot);

    public void ClearOptOut(string telemetryRoot);

    public void DeleteAll(string telemetryRoot);
}

internal sealed class TelemetryStorage(TimeProvider timeProvider) : ITelemetryStorage
{
    private const string QueueDirectoryName = "queue";
    private const string TelemetryFilePattern = "*.telemetry.json";
    private const string InvalidFileExtension = ".invalid";
    private const int MaximumInvalidFilesPerPass = 10;
    private const long MaximumHistogramReplayCount = 1024;
    private readonly TimeProvider _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

    public bool Write(
        string storageDirectory,
        IReadOnlyList<TelemetryRecord> records,
        TelemetryOptions options,
        bool enforceBounds = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(options);
        if (records.Count == 0)
        {
            return true;
        }

        if (IsOptedOut(options.TelemetryRoot))
        {
            return false;
        }

        string queueDirectory = GetQueueDirectory(storageDirectory);
        CreatePrivateStorageDirectories(storageDirectory, queueDirectory);

        string batchId = Guid.NewGuid().ToString("N");
        DateTimeOffset createdAt = records.Min(record => record.CreatedAtUtc);
        TelemetryQueueEnvelope envelope = new()
        {
            BatchId = batchId,
            CreatedAtUtc = createdAt,
            Records = records,
        };
        string fileName = $"{createdAt:yyyyMMddHHmmssfffffff}-{batchId}.telemetry.json";
        string destinationPath = Path.Combine(queueDirectory, fileName);
        string temporaryPath = $"{destinationPath}.tmp";
        bool moved = false;

        try
        {
            long incomingBytes;
            using (FileStream stream = new(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.None))
            {
                JsonSerializer.Serialize(stream, envelope, TelemetryJsonContext.Default.TelemetryQueueEnvelope);
                incomingBytes = stream.Position;
            }

            if (incomingBytes > options.MaximumQueueBytes)
            {
                return false;
            }

            if (enforceBounds)
            {
                EnforceQueueBounds(queueDirectory, options, incomingBytes, incomingFiles: 1);
            }

            if (IsOptedOut(options.TelemetryRoot))
            {
                return false;
            }

            File.Move(temporaryPath, destinationPath);
            moved = true;
            return true;
        }
        finally
        {
            if (!moved)
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public IReadOnlyList<TelemetryFile> ReadPending(string storageDirectory, TelemetryOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        ArgumentNullException.ThrowIfNull(options);

        string queueDirectory = GetQueueDirectory(storageDirectory);
        if (!Directory.Exists(queueDirectory))
        {
            return [];
        }

        EnforceQueueBounds(queueDirectory, options, incomingBytes: 0, incomingFiles: 0);
        DateTimeOffset cutoff = _timeProvider.GetUtcNow() - options.MaximumItemAge;
        List<TelemetryFile> files = [];
        foreach (string path in EnumerateTelemetryFiles(queueDirectory).Take(options.MaximumBatchSize))
        {
            if (TryRead(path, out TelemetryFile? file))
            {
                if (file.Envelope.CreatedAtUtc < cutoff)
                {
                    Delete(file);
                }
                else
                {
                    files.Add(file);
                }
            }
        }

        return files;
    }

    public void Delete(TelemetryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        File.Delete(file.Path);
    }

    public void EnforceBounds(string storageDirectory, TelemetryOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        ArgumentNullException.ThrowIfNull(options);

        string queueDirectory = GetQueueDirectory(storageDirectory);
        if (Directory.Exists(queueDirectory))
        {
            EnforceQueueBounds(queueDirectory, options, incomingBytes: 0, incomingFiles: 0);
        }
    }

    public bool HasPendingTelemetry(string storageDirectory, TelemetryOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        ArgumentNullException.ThrowIfNull(options);

        string queueDirectory = GetQueueDirectory(storageDirectory);
        if (!Directory.Exists(queueDirectory))
        {
            return false;
        }

        foreach (string path in Directory.EnumerateFiles(queueDirectory, TelemetryFilePattern, SearchOption.TopDirectoryOnly))
        {
            if (TryRead(path, out _))
            {
                return true;
            }
        }

        return false;
    }

    public void DeleteOtherPartitions(string telemetryRoot, string currentStorageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentStorageDirectory);

        string storageRoot = Path.Combine(telemetryRoot, "storage");
        if (!Directory.Exists(storageRoot) || IsReparsePoint(storageRoot))
        {
            return;
        }

        string current = Path.GetFullPath(currentStorageDirectory);
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        foreach (string partition in Directory.EnumerateDirectories(storageRoot, "*", SearchOption.TopDirectoryOnly))
        {
            if (!string.Equals(Path.GetFullPath(partition), current, comparison))
            {
                TryDeleteDirectory(partition);
            }
        }
    }

    public void DeleteAll(string telemetryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        if (!Directory.Exists(telemetryRoot) || IsReparsePoint(telemetryRoot))
        {
            return;
        }

        _ = MarkOptedOut(telemetryRoot);
        TryDeleteDirectory(Path.Combine(telemetryRoot, "storage"));
        TryDeleteFile(Path.Combine(telemetryRoot, "installation.id"));
        foreach (string temporaryIdentifier in Directory.EnumerateFiles(
                     telemetryRoot,
                     "installation.id.*.tmp",
                     SearchOption.TopDirectoryOnly))
        {
            TryDeleteFile(temporaryIdentifier);
        }

        foreach (string legacyQueueFile in Directory.EnumerateFiles(
            telemetryRoot,
            TelemetryFilePattern,
            SearchOption.TopDirectoryOnly))
        {
            TryDeleteFile(legacyQueueFile);
        }

    }

    public bool IsOptedOut(string telemetryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        return File.Exists(Path.Combine(telemetryRoot, TelemetryConfiguration.OptOutMarkerFileName));
    }

    public bool MarkOptedOut(string telemetryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        return TryWriteOptOutMarker(telemetryRoot);
    }

    public void ClearOptOut(string telemetryRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(telemetryRoot);
        TryDeleteFile(Path.Combine(telemetryRoot, TelemetryConfiguration.OptOutMarkerFileName));
    }

    private void EnforceQueueBounds(string queueDirectory, TelemetryOptions options, long incomingBytes, int incomingFiles)
    {
        DateTimeOffset cutoff = _timeProvider.GetUtcNow() - options.MaximumItemAge;
        List<FileInfo> files = [];
        foreach (string path in EnumerateTelemetryFiles(queueDirectory))
        {
            try
            {
                FileInfo file = new(path);
                if (file.LastWriteTimeUtc < cutoff.UtcDateTime)
                {
                    file.Delete();
                }
                else
                {
                    _ = file.Length;
                    files.Add(file);
                }
            }
            catch (FileNotFoundException)
            {
                // Another process already removed this queue item.
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
        }

        long totalBytes = files.Sum(file => file.Length);
        int index = 0;
        while (index < files.Count
            && (files.Count - index + incomingFiles > options.MaximumQueueFiles
                || totalBytes + incomingBytes > options.MaximumQueueBytes))
        {
            FileInfo oldest = files[index++];
            totalBytes -= oldest.Length;
            try
            {
                oldest.Delete();
            }
            catch (FileNotFoundException)
            {
                // Another process already removed this queue item.
            }
        }

        foreach (string invalidPath in Directory.EnumerateFiles(queueDirectory, $"*{InvalidFileExtension}", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal)
            .Take(MaximumInvalidFilesPerPass))
        {
            try
            {
                File.Delete(invalidPath);
            }
            catch (FileNotFoundException)
            {
                // Another process already removed this quarantined item.
            }
        }

        foreach (string temporaryPath in Directory.EnumerateFiles(queueDirectory, "*.tmp", SearchOption.TopDirectoryOnly))
        {
            try
            {
                FileInfo temporary = new(temporaryPath);
                if (temporary.LastWriteTimeUtc < cutoff.UtcDateTime)
                {
                    temporary.Delete();
                }
            }
            catch (FileNotFoundException)
            {
                // Another process already removed this abandoned write.
            }
        }
    }

    private static IEnumerable<string> EnumerateTelemetryFiles(string queueDirectory) =>
        Directory.EnumerateFiles(queueDirectory, TelemetryFilePattern, SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal);

    private static string GetQueueDirectory(string storageDirectory) => Path.Combine(storageDirectory, QueueDirectoryName);

    private static bool TryRead(string path, [NotNullWhen(true)] out TelemetryFile? file)
    {
        file = null;
        TelemetryQueueEnvelope? envelope;
        try
        {
            using (FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                envelope = JsonSerializer.Deserialize(stream, TelemetryJsonContext.Default.TelemetryQueueEnvelope);
            }
        }
        catch (JsonException)
        {
            Quarantine(path);
            return false;
        }
        catch (IOException)
        {
            // A producer can still be completing an atomic rename; retry on the next pass.
            return false;
        }

        if (envelope is not null
            && envelope.SchemaVersion == TelemetryQueueEnvelope.CurrentSchemaVersion
            && Guid.TryParseExact(envelope.BatchId, "N", out _)
            && envelope.Records is { Count: > 0 } records
            && records.All(record => record is not null && IsValidRecord(record))
            && envelope.CreatedAtUtc == records.Min(record => record.CreatedAtUtc))
        {
            file = new(path, envelope);
            return true;
        }

        Quarantine(path);
        return false;
    }

    private static bool IsValidRecord(TelemetryRecord record)
    {
        if (record.SchemaVersion != TelemetryRecord.CurrentSchemaVersion
            || !Guid.TryParseExact(record.ItemId, "N", out _)
            || record.ProducerVersion is not { Length: > 0 and <= 256 }
            || record.OsType is not { Length: > 0 and <= 256 }
            || record.OsArchitecture is not { Length: > 0 and <= 64 }
            || record.RuntimeDescription is not { Length: > 0 and <= 256 }
            || record.Attributes is not { Count: <= 4 } attributes
            || attributes.Any(attribute => attribute is null || !IsValidAttribute(attribute)))
        {
            return false;
        }

        return record.SignalKind switch
        {
            TelemetrySignalKind.Activity =>
                record.Name is ActivityExtensions.CommandActivityName or TelemetryConventions.WorkloadBootActivityName
                && record.StartTimeUtc is not null
                && record.DurationTicks is >= 0
                && IsValidEndTime(record.StartTimeUtc.Value, record.DurationTicks.Value)
                && IsHexIdentifier(record.TraceId, 32)
                && IsHexIdentifier(record.SpanId, 16)
                && (record.ParentSpanId is null || IsHexIdentifier(record.ParentSpanId, 16)),
            TelemetrySignalKind.Metric =>
                record.InstrumentName is TelemetryConventions.CommandCountInstrument
                    or TelemetryConventions.CommandDurationInstrument
                    or TelemetryConventions.WorkloadBootDurationInstrument
                && record.StartTimeUtc is not null
                && (record.Count is null or > 0 and <= MaximumHistogramReplayCount),
            _ => false,
        };
    }

    private static bool IsValidAttribute(TelemetryAttribute attribute) =>
        attribute.Key is TelemetryConventions.CliCommandName
            or TelemetryConventions.CliWorkloadCount
            or TelemetryConventions.ProcessExitCode
            or TelemetryConventions.ErrorType
        && (attribute.StringValue is null || attribute.StringValue.Length <= 256);

    private static bool IsHexIdentifier(string? value, int expectedLength) =>
        value is not null
        && value.Length == expectedLength
        && value.All(char.IsAsciiHexDigit);

    private static bool IsValidEndTime(DateTimeOffset startTime, long durationTicks) =>
        durationTicks <= DateTimeOffset.MaxValue.Ticks - startTime.Ticks;

    private static void Quarantine(string path)
    {
        try
        {
            File.Move(path, $"{path}{InvalidFileExtension}", overwrite: true);
        }
        catch (IOException)
        {
            // Another process can already have quarantined or removed the file.
        }
        catch (UnauthorizedAccessException)
        {
            // The queue is best effort; leave the inaccessible item for a later cleanup pass.
        }
    }

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static void TryDeleteDirectory(string path)
    {
        if (!Directory.Exists(path) || IsReparsePoint(path))
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Another telemetry process can be completing a file operation.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort privacy cleanup must not change CLI behavior.
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Another telemetry process can be completing a file operation.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort privacy cleanup must not change CLI behavior.
        }
    }

    private static bool TryWriteOptOutMarker(string telemetryRoot)
    {
        string path = Path.Combine(telemetryRoot, TelemetryConfiguration.OptOutMarkerFileName);
        try
        {
            File.WriteAllText(path, string.Empty);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }

            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void CreatePrivateDirectory(string path, bool updateExistingPermissions = true)
    {
        bool existed = Directory.Exists(path);
        Directory.CreateDirectory(path);
        if (IsReparsePoint(path))
        {
            throw new IOException($"Telemetry directory '{path}' cannot be a reparse point.");
        }

        if (!OperatingSystem.IsWindows() && (updateExistingPermissions || !existed))
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void CreatePrivateStorageDirectories(string storageDirectory, string queueDirectory)
    {
        string? storageRoot = Path.GetDirectoryName(storageDirectory);
        if (!string.IsNullOrEmpty(storageRoot))
        {
            CreatePrivateDirectory(storageRoot, updateExistingPermissions: false);
        }

        CreatePrivateDirectory(storageDirectory);
        CreatePrivateDirectory(queueDirectory);
    }
}
