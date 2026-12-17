// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Diagnostics;
using System.Runtime.Versioning;
using Azure.Functions.Cli.Commands.Start.Host;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Azure.Functions.Cli.Tests.Commands;

// Each test skips on other platforms; the attribute tells the platform analyzer the same.
[SupportedOSPlatform("windows")]
public sealed class HostProcessJunctionTests : IDisposable
{
    private const string ExecutableName = "cmd.exe";
    private readonly string _root = Directory.CreateTempSubdirectory("func-host-test-").FullName;
    private readonly string _junctionRoot;
    private readonly WindowsHostExecutableJunctions _junctions;

    public HostProcessJunctionTests()
    {
        _junctionRoot = Directory.CreateDirectory(Path.Combine(_root, "j")).FullName;
        _junctions = new WindowsHostExecutableJunctions(NullLogger<WindowsHostExecutableJunctions>.Instance, _junctionRoot);
    }

    [Theory]
    [InlineData(259, false)]
    [InlineData(260, true)]
    [InlineData(278, true)]
    public async Task Start_UsesJunctionOnlyAtWindowsPathLimit(int pathLength, bool usesJunction)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Host junctions are Windows only.");
        string executablePath = CreateExecutable(pathLength, "a");
        ProcessStartInfo startInfo = CreateStartInfo(executablePath);

        string? junctionPath = null;
        await using (IHostProcess process = CreateProcess(startInfo))
        {
            process.Start();
            if (usesJunction)
            {
                junctionPath = Path.GetDirectoryName(startInfo.FileName)!;
                var junction = new DirectoryInfo(junctionPath);
                junction.Parent!.FullName.Should().Be(_junctionRoot);
                junction.LinkTarget.Should().Be(Path.GetDirectoryName(executablePath));
            }

            var cancellationToken = TestContext.Current.CancellationToken;
            string output = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            process.ExitCode.Should().Be(0);
            output.Trim().Should().Be(_root);
        }

        if (usesJunction)
        {
            startInfo.FileName.Length.Should().BeLessThan(WindowsHostExecutableJunctions.MaxPath);
            Directory.Exists(junctionPath).Should().BeFalse();
        }
        else
        {
            startInfo.FileName.Should().Be(executablePath);
        }

        Directory.EnumerateFileSystemEntries(_junctionRoot).Should().BeEmpty();
        File.Exists(executablePath).Should().BeTrue();
    }

    [Fact]
    public void Acquire_SameHostDirectory_SharesJunctionAcrossConcurrentRuns()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Host junctions are Windows only.");
        string executablePath = CreateExecutable(278, "a");
        string otherExecutablePath = CreateExecutable(278, "b");

        using IDisposable first = _junctions.Acquire(executablePath, out string firstLaunchPath);
        using IDisposable second = _junctions.Acquire(executablePath.ToUpperInvariant(), out string secondLaunchPath);
        using IDisposable other = _junctions.Acquire(otherExecutablePath, out string otherLaunchPath);

        Path.GetDirectoryName(secondLaunchPath).Should().Be(Path.GetDirectoryName(firstLaunchPath));
        otherLaunchPath.Should().NotBe(firstLaunchPath);
        File.Exists(firstLaunchPath).Should().BeTrue();
        File.Exists(otherLaunchPath).Should().BeTrue();
        Directory.EnumerateFileSystemEntries(_junctionRoot).Should().HaveCount(2);
    }

    [Fact]
    public void Release_RemovesJunctionOnlyAfterLastRunReleasesIt()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Host junctions are Windows only.");
        string executablePath = CreateExecutable(278, "a");
        IDisposable first = _junctions.Acquire(executablePath, out string launchPath);
        IDisposable second = _junctions.Acquire(executablePath, out _);
        string junctionPath = Path.GetDirectoryName(launchPath)!;

        first.Dispose();
        Directory.Exists(junctionPath).Should().BeTrue();
        File.Exists(launchPath).Should().BeTrue();

        second.Dispose();
        Directory.Exists(junctionPath).Should().BeFalse();
        File.Exists(executablePath).Should().BeTrue();
    }

    [Fact]
    public void PruneUnused_RemovesEveryJunctionNoRunIsUsing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Host junctions are Windows only.");
        string installedHost = Path.GetDirectoryName(CreateExecutable(278, "a"))!;
        string removedHost = Path.GetDirectoryName(CreateExecutable(278, "b"))!;
        using IDisposable lease = _junctions.Acquire(CreateExecutable(278, "c"), out string inUseLaunchPath);

        // Simulate junctions left behind by runs that were killed before releasing them.
        string abandoned = Path.Combine(_junctionRoot, "func-host-abandoned");
        string dangling = Path.Combine(_junctionRoot, "func-host-dangling");
        CreateJunctionWithMklink(abandoned, installedHost);
        CreateJunctionWithMklink(dangling, removedHost);
        Directory.Delete(removedHost, recursive: true);
        string pending = Directory.CreateDirectory(Path.Combine(_junctionRoot, "func-host-0.1.pending")).FullName;
        string unrelated = Directory.CreateDirectory(Path.Combine(_junctionRoot, "func-host-unrelated")).FullName;
        File.WriteAllText(Path.Combine(unrelated, "keep.txt"), "keep");

        _junctions.PruneUnused();

        Directory.Exists(abandoned).Should().BeFalse();
        Directory.Exists(dangling).Should().BeFalse();
        Directory.Exists(pending).Should().BeFalse();
        File.Exists(inUseLaunchPath).Should().BeTrue();
        File.Exists(Path.Combine(installedHost, ExecutableName)).Should().BeTrue();
        File.Exists(Path.Combine(unrelated, "keep.txt")).Should().BeTrue();
    }

    [Fact]
    public void Acquire_ExistingJunctionToAnotherDirectory_IsRetargeted()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Host junctions are Windows only.");
        string executablePath = CreateExecutable(278, "a");
        string otherDirectory = Path.GetDirectoryName(CreateExecutable(278, "b"))!;
        _junctions.Acquire(executablePath, out string launchPath).Dispose();
        string junctionPath = Path.GetDirectoryName(launchPath)!;
        CreateJunctionWithMklink(junctionPath, otherDirectory);

        using IDisposable lease = _junctions.Acquire(executablePath, out string retargetedLaunchPath);

        retargetedLaunchPath.Should().Be(launchPath);
        new DirectoryInfo(junctionPath).LinkTarget.Should().Be(Path.GetDirectoryName(executablePath));
        File.Exists(Path.Combine(otherDirectory, ExecutableName)).Should().BeTrue();
    }

    [Fact]
    public async Task Acquire_ConcurrentStaleJunctions_RetriesReplacementRace()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Host junctions are Windows only.");
        string executablePath = CreateExecutable(278, "a");
        string otherDirectory = Path.GetDirectoryName(CreateExecutable(278, "b"))!;
        string junctionPath;
        using (_junctions.Acquire(executablePath, out string launchPath))
        {
            junctionPath = Path.GetDirectoryName(launchPath)!;
        }

        CreateJunctionWithMklink(junctionPath, otherDirectory);
        using var barrier = new Barrier(2);
        var junctions = new WindowsHostExecutableJunctions(new JunctionReplacementLogger(barrier), _junctionRoot);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IDisposable? first = null;
        IDisposable? second = null;
        Task firstTask = Task.Run(() => first = junctions.Acquire(executablePath, out _), cancellationToken);
        Task secondTask = Task.Run(() => second = junctions.Acquire(executablePath, out _), cancellationToken);
        try
        {
            await Task.WhenAll(firstTask, secondTask).WaitAsync(cancellationToken);
            new DirectoryInfo(junctionPath).LinkTarget.Should().Be(Path.GetDirectoryName(executablePath));
            File.Exists(Path.Combine(junctionPath, ExecutableName)).Should().BeTrue();
        }
        finally
        {
            first?.Dispose();
            second?.Dispose();
        }
    }

    public void Dispose()
    {
        // Windows can keep a just-exited executable locked briefly, so retry before failing the test.
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
                return;
            }
            catch (UnauthorizedAccessException) when (attempt < 20)
            {
                Thread.Sleep(100);
            }
        }
    }

    private IHostProcess CreateProcess(ProcessStartInfo startInfo)
        => new DefaultHostProcessFactory(_junctions).Create(startInfo);

    private string CreateExecutable(int pathLength, string name)
    {
        string parent = Path.Combine(_root, name);
        int padding = pathLength - parent.Length - ExecutableName.Length - 2;
        string directory = Directory.CreateDirectory(Path.Combine(parent, new string('x', padding))).FullName;
        string executablePath = Path.Combine(directory, ExecutableName);
        File.Copy(Path.Combine(Environment.SystemDirectory, ExecutableName), executablePath);
        return executablePath;
    }

    private ProcessStartInfo CreateStartInfo(string executablePath)
    {
        var startInfo = new ProcessStartInfo(executablePath)
        {
            WorkingDirectory = _root,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("cd");
        return startInfo;
    }

    private static void CreateJunctionWithMklink(string junctionPath, string target)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, ExecutableName))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("/d");
        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(junctionPath);
        startInfo.ArgumentList.Add(target);
        using Process process = Process.Start(startInfo)!;
        process.WaitForExit();
        process.ExitCode.Should().Be(0);
    }

    private sealed class JunctionReplacementLogger(Barrier barrier) : ILogger<WindowsHostExecutableJunctions>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Debug;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (formatter(state, exception).StartsWith("Replacing host junction", StringComparison.Ordinal))
            {
                barrier.SignalAndWait(TimeSpan.FromSeconds(10)).Should().BeTrue();
            }
        }
    }
}
