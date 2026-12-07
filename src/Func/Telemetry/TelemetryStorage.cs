// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Azure.Functions.Cli.Telemetry;

internal sealed record TelemetryEnvelope
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required DateTimeOffset StartTimeUtc { get; init; }

    public required long DurationMilliseconds { get; init; }

    public required string CommandName { get; init; }

    public required int ExitCode { get; init; }

    public string? ErrorType { get; init; }

    public DateTimeOffset? WorkloadBootStartTimeUtc { get; init; }

    public long? WorkloadBootDurationMilliseconds { get; init; }

    public int WorkloadCount { get; init; }

    public string? WorkloadBootErrorType { get; init; }
}

internal sealed record TelemetryFile(string Path, TelemetryEnvelope Envelope);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(TelemetryEnvelope))]
internal sealed partial class TelemetryJsonContext : JsonSerializerContext;

internal interface ITelemetryStorage
{
    public void Write(string storageDirectory, TelemetryEnvelope envelope);

    public IReadOnlyList<TelemetryFile> ReadPending(string storageDirectory);

    public void Delete(TelemetryFile file);

    public bool HasPendingTelemetry(string storageDirectory);
}

internal sealed class TelemetryStorage : ITelemetryStorage
{
    private const string QueueDirectoryName = "queue";
    private const string TelemetryFilePattern = "*.telemetry.json";
    private const string InvalidFileExtension = ".invalid";

    public void Write(string storageDirectory, TelemetryEnvelope envelope)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        ArgumentNullException.ThrowIfNull(envelope);

        string queueDirectory = GetQueueDirectory(storageDirectory);
        CreatePrivateDirectory(queueDirectory);

        string fileName = $"{DateTimeOffset.UtcNow:yyyyMMddHHmmssfffffff}-{Guid.NewGuid():N}.telemetry.json";
        string destinationPath = Path.Combine(queueDirectory, fileName);
        string temporaryPath = $"{destinationPath}.tmp";

        try
        {
            using (FileStream stream = new(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, envelope, TelemetryJsonContext.Default.TelemetryEnvelope);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, destinationPath);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public IReadOnlyList<TelemetryFile> ReadPending(string storageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);

        string queueDirectory = GetQueueDirectory(storageDirectory);
        if (!Directory.Exists(queueDirectory))
        {
            return [];
        }

        List<TelemetryFile> files = [];
        foreach (string path in Directory.EnumerateFiles(queueDirectory, TelemetryFilePattern, SearchOption.TopDirectoryOnly))
        {
            if (TryRead(path, out TelemetryFile? file))
            {
                files.Add(file);
            }
        }

        return files;
    }

    public void Delete(TelemetryFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        File.Delete(file.Path);
    }

    public bool HasPendingTelemetry(string storageDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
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

    private static string GetQueueDirectory(string storageDirectory) => Path.Combine(storageDirectory, QueueDirectoryName);

    private static bool TryRead(string path, [NotNullWhen(true)] out TelemetryFile? file)
    {
        file = null;
        try
        {
            using FileStream stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            TelemetryEnvelope? envelope = JsonSerializer.Deserialize(stream, TelemetryJsonContext.Default.TelemetryEnvelope);
            if (envelope is not null && envelope.SchemaVersion == TelemetryEnvelope.CurrentSchemaVersion)
            {
                file = new(path, envelope);
                return true;
            }

            Quarantine(path);
        }
        catch (JsonException)
        {
            Quarantine(path);
        }
        catch (IOException)
        {
            // A producer may still be completing an atomic rename; retry on the next pass.
        }

        return false;
    }

    private static void Quarantine(string path)
    {
        try
        {
            File.Move(path, $"{path}{InvalidFileExtension}", overwrite: true);
        }
        catch (IOException)
        {
            // Another helper may have already quarantined or removed the file.
        }
    }

    private static void CreatePrivateDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException($"Telemetry directory '{path}' cannot be a reparse point.");
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }
}
