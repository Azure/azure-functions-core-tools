// Copyright (c) .NET Foundation. All rights reserved.
// Licensed under the MIT License. See LICENSE in the project root for license information.

using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Azure.Functions.Cli.Workloads;
using Azure.Functions.Cli.Workloads.Discovery;
using Azure.Functions.Cli.Workloads.Loading;
using Azure.Functions.Cli.Workloads.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using NSubstitute;

namespace Azure.Functions.Cli.Tests.Workloads.Loading;

public class WorkloadLoaderTests
{
    private const string FixturePackageId = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Default";
    private const string FixtureAssemblyFile = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Default.dll";
    private const string FixtureTypeName = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Default.StubWorkload";

    private const string SdkFixturePackageId = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Sdk";
    private const string SdkFixtureAssemblyFile = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Sdk.dll";
    private const string SdkFixtureTypeName = "Azure.Functions.Cli.Workloads.Tests.Fixtures.Sdk.StubWorkload";

    [Fact]
    public void Load_ReturnsEmpty_WhenNoEntries()
    {
        var loader = new WorkloadLoader();

        var loaded = loader.Load([]);

        loaded.Should().BeEmpty();
    }

    [Fact]
    public void Load_HydratesEntry_FromAssemblyOnDisk()
    {
        var loader = new WorkloadLoader();

        var loaded = loader.Load([FixtureEntry(FixturePackageId)]);

        var item = loaded.Should().ContainSingle().Subject;
        item.Instance.GetType().FullName.Should().Be(FixtureTypeName);
        item.PackageId.Should().Be(FixturePackageId);
        item.InstallDirectory.Should().Be(AppContext.BaseDirectory);
    }

    [Fact]
    public void Load_Throws_WhenAssemblyFileMissing()
    {
        var loader = new WorkloadLoader();
        var entry = FixtureEntry(FixturePackageId, assemblyFileOverride: "DoesNotExist.dll");

        var ex = FluentActions.Invoking(() => loader.Load([entry])).Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().StartWith($"[{FixturePackageId}]");
        ex.Message.Should().Contain("DoesNotExist.dll");
        ex.Message.Should().Contain(AppContext.BaseDirectory);
    }

    [Fact]
    public void Load_Throws_WhenPackageRootIsMissing()
    {
        var loader = new WorkloadLoader();
        WorkloadEntry entry = FixtureEntry(FixturePackageId);
        entry.PackageRoot = string.Empty;

        var ex = FluentActions.Invoking(() => loader.Load([entry])).Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().Contain("package root is missing");
    }

    [Fact]
    public void Load_InvalidWorkloadForDifferentRid_IncludesUpdateGuidance()
    {
        var runtimeIdentifierProvider = Substitute.For<IWorkloadRuntimeIdentifierProvider>();
        runtimeIdentifierProvider.Current.Returns("linux-x64");
        var loader = new WorkloadLoader(runtimeIdentifierProvider);
        WorkloadEntry entry = FixtureEntry(
            FixturePackageId,
            assemblyFileOverride: "DoesNotExist.dll",
            runtimeIdentifier: "win-x64",
            logicalPackage: new LogicalPackage
            {
                PackageId = "Fixture.Pointer",
                PackageVersion = "1.0.0",
            });

        InvalidWorkloadException ex = FluentActions.Invoking(() => loader.Load([entry]))
            .Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().Contain("targets runtime identifier 'win-x64'");
        ex.Message.Should().Contain("this machine uses 'linux-x64'");
        ex.Message.Should().Contain("azfunc workload update Fixture.Pointer");
        ex.InnerException.Should().BeOfType<InvalidWorkloadException>();
    }

    [Fact]
    public void Load_InvalidWorkloadForCurrentRid_DoesNotIncludeUpdateGuidance()
    {
        var runtimeIdentifierProvider = Substitute.For<IWorkloadRuntimeIdentifierProvider>();
        runtimeIdentifierProvider.Current.Returns("win-x64");
        var loader = new WorkloadLoader(runtimeIdentifierProvider);
        WorkloadEntry entry = FixtureEntry(
            FixturePackageId,
            assemblyFileOverride: "DoesNotExist.dll",
            runtimeIdentifier: "win-x64");

        InvalidWorkloadException ex = FluentActions.Invoking(() => loader.Load([entry]))
            .Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().NotContain("azfunc workload update");
        ex.InnerException.Should().BeNull();
    }

    [Fact]
    public void Load_Throws_WhenTypeNotFoundInAssembly()
    {
        var loader = new WorkloadLoader();
        var entry = FixtureEntry(FixturePackageId, typeNameOverride: "Some.Missing.Type");

        var ex = FluentActions.Invoking(() => loader.Load([entry])).Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().StartWith($"[{FixturePackageId}]");
        ex.Message.Should().Contain("Some.Missing.Type");
        ex.Message.Should().Contain(AppContext.BaseDirectory);
    }

    [Fact]
    public void Load_Throws_WhenTypeDoesNotDeriveFromWorkload()
    {
        var loader = new WorkloadLoader();
        var entry = FixtureEntry(
            FixturePackageId,
            typeNameOverride: "Azure.Functions.Cli.Workloads.Tests.Fixtures.Default.NotAWorkload");

        var ex = FluentActions.Invoking(() => loader.Load([entry])).Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().StartWith($"[{FixturePackageId}]");
        ex.Message.Should().Contain("NotAWorkload");
        ex.Message.Should().Contain(nameof(Workload));
        ex.Message.Should().Contain(AppContext.BaseDirectory);
    }

    [Fact]
    public void Load_LoadsEachWorkloadInOwnAssemblyLoadContext()
    {
        var loader = new WorkloadLoader();
        var entries = new[]
        {
            FixtureEntry("fixture-a"),
            FixtureEntry("fixture-b"),
        };

        var loaded = loader.Load(entries);

        loaded.Count.Should().Be(2);
        var ctxA = AssemblyLoadContext.GetLoadContext(loaded[0].Instance.GetType().Assembly);
        var ctxB = AssemblyLoadContext.GetLoadContext(loaded[1].Instance.GetType().Assembly);
        ctxA.Should().NotBeNull();
        ctxB.Should().NotBeNull();
        ctxB.Should().NotBeSameAs(ctxA);
        ctxA.Should().NotBeSameAs(AssemblyLoadContext.Default);
    }

    [Fact]
    public void Load_LoadContextIsCollectible()
    {
        var loader = new WorkloadLoader();

        var loaded = loader.Load([FixtureEntry("collectible-fixture")]);

        var ctx = AssemblyLoadContext.GetLoadContext(loaded[0].Instance.GetType().Assembly);
        ctx.Should().NotBeNull();
        ctx!.IsCollectible.Should().BeTrue("WorkloadLoadContext must be collectible so a single CLI invocation can release the workload's DLL handle.");
    }

    [Fact]
    public void Load_DelegatesAbstractionsAssemblyToDefaultContext()
    {
        var loader = new WorkloadLoader();

        var loaded = loader.Load([FixtureEntry("identity-fixture")]);

        // The Workload type the workload was activated as must be the same Type
        // identity the host knows. If the load context loaded its own copy of
        // Azure.Functions.Cli.Abstractions, the cast in WorkloadLoader would
        // have failed; this test pins that contract.
        var hostWorkload = typeof(Workload);
        var workloadBase = loaded[0].Instance.GetType().BaseType;
        workloadBase.Should().NotBeNull();
        workloadBase.Should().BeSameAs(hostWorkload);
        workloadBase!.Assembly.Should().BeSameAs(hostWorkload.Assembly);
    }

    [Theory]
    [InlineData(typeof(Workload), true)]
    [InlineData(typeof(IServiceCollection), true)]
    [InlineData(typeof(IConfiguration), true)]
    [InlineData(typeof(IChangeToken), true)]
    [InlineData(typeof(System.CommandLine.Command), false)]
    public void Load_WithPrivateCopies_SharesOnlyHostContracts(Type dependency, bool shared)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"wl-dependency-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        WorkloadLoadContext? loadContext = null;
        try
        {
            CopyFixtureToDirectory(FixtureAssemblyFile, directory);
            Assembly hostAssembly = dependency.Assembly;
            string dependencyFile = Path.GetFileName(hostAssembly.Location);
            string privateCopy = Path.Combine(directory, dependencyFile);
            File.Copy(hostAssembly.Location, privateCopy);
            string fixtureLibrary = FixturePackageId + "/1.0.0";
            string dependencyLibrary = hostAssembly.GetName().Name + "/" + hostAssembly.GetName().Version;
            const string runtimeTarget = ".NETCoreApp,Version=v11.0";
            Dictionary<string, object> libraries = new()
            {
                [fixtureLibrary] = new { type = "project", serviceable = false, sha512 = "" },
                [dependencyLibrary] = new { type = "project", serviceable = false, sha512 = "" },
            };
            Dictionary<string, object> assets = new()
            {
                [fixtureLibrary] = new
                {
                    dependencies = new Dictionary<string, string>
                    {
                        [hostAssembly.GetName().Name!] = hostAssembly.GetName().Version!.ToString(),
                    },
                    runtime = new Dictionary<string, object> { [FixtureAssemblyFile] = new { } },
                },
                [dependencyLibrary] = new { runtime = new Dictionary<string, object> { [dependencyFile] = new { } } },
            };
            string depsFile = Path.ChangeExtension(Path.Combine(directory, FixtureAssemblyFile), ".deps.json");
            File.WriteAllText(depsFile, JsonSerializer.Serialize(new
            {
                runtimeTarget = new { name = runtimeTarget },
                targets = new Dictionary<string, object> { [runtimeTarget] = assets },
                libraries,
            }));
            var resolver = new AssemblyDependencyResolver(Path.Combine(directory, FixtureAssemblyFile));
            resolver.ResolveAssemblyToPath(hostAssembly.GetName()).Should().Be(privateCopy);
            var entry = FixtureEntry(FixturePackageId);
            entry.PackageRoot = directory;
            var workload = new WorkloadLoader().Load([entry]).Should().ContainSingle().Subject;
            loadContext = workload.LoadContext;

            Assembly resolved = loadContext.LoadFromAssemblyName(hostAssembly.GetName());

            if (shared)
            {
                resolved.Should().BeSameAs(hostAssembly);
                AssemblyLoadContext.GetLoadContext(resolved).Should().BeSameAs(AssemblyLoadContext.Default);
            }
            else
            {
                resolved.Location.Should().Be(privateCopy);
                AssemblyLoadContext.GetLoadContext(resolved).Should().BeSameAs(loadContext);
            }
        }
        finally
        {
            if (loadContext is not null)
            {
                UnloadAndRelease(loadContext);
            }

            TryDeleteDirectory(directory);
        }
    }

    [Fact]
    public void Load_HydratesEntry_WithSdkShapedFixture()
    {
        // Sibling of Load_HydratesEntry_FromAssemblyOnDisk, but using
        // the Workloads.Tests.Fixtures.Sdk project, whose csproj follows the
        // future workload SDK convention (Private="false",
        // ExcludeAssets="runtime") so its deps.json does not list the contract
        // assemblies as runtime assets. This exercises the natural-resolution
        // path: AssemblyDependencyResolver returns null for the contract
        // assemblies and the default context resolves them, distinct from the
        // defensive intercept path exercised by the sibling test using the
        // mis-packaged Workloads.Tests.Fixtures.Default fixture.
        var loader = new WorkloadLoader();

        var loaded = loader.Load([SdkFixtureEntry(SdkFixturePackageId)]);

        var item = loaded.Should().ContainSingle().Subject;
        item.Instance.GetType().FullName.Should().Be(SdkFixtureTypeName);

        var hostWorkload = typeof(Workload);
        var workloadBase = item.Instance.GetType().BaseType;
        workloadBase.Should().NotBeNull();
        workloadBase.Should().BeSameAs(hostWorkload);
        workloadBase!.Assembly.Should().BeSameAs(hostWorkload.Assembly);
    }

    [Fact]
    public void SdkShapedFixture_ExcludesContractAssemblyFromRuntimeClosure()
    {
        // Pins the SDK convention end-to-end: the WorkloadSdk fixture project
        // must NOT ship Azure.Functions.Cli.Abstractions in its runtime closure
        // (deps.json). If this fails, someone removed Private="false" /
        // ExcludeAssets="runtime" from Workloads.Tests.Fixtures.Sdk.csproj
        // and the fixture is silently no longer exercising the natural-
        // resolution path: the Load_HydratesEntry_WithSdkShapedFixture
        // test would still pass via the loader's defensive intercept, hiding
        // the regression. Asserting the resolver invariant directly is what
        // separates the two test cases.
        var fixturePath = Path.Combine(AppContext.BaseDirectory, "tools", "any", SdkFixtureAssemblyFile);
        var resolver = new AssemblyDependencyResolver(fixturePath);

        var resolved = resolver.ResolveAssemblyToPath(
            new System.Reflection.AssemblyName("Azure.Functions.Cli.Abstractions"));

        resolved.Should().BeNull();
    }

    [Fact]
    public void Ctor_NullRuntimeIdentifierProvider_Throws()
    {
        FluentActions.Invoking(() => new WorkloadLoader(null!)).Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public void Ctor_NullCompatibilityChecker_Throws()
    {
        FluentActions.Invoking(() => new WorkloadLoader(new WorkloadRuntimeIdentifierProvider(), null!))
            .Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public void Load_IncompatibleAbstractionsReference_ThrowsAndUnloadsLoadContext()
    {
        Version hostVersion = typeof(Workload).Assembly.GetName().Version!;
        var checker = new WorkloadAssemblyCompatibilityChecker(new Version(hostVersion.Major - 1, 0));
        var loader = new WorkloadLoader(new WorkloadRuntimeIdentifierProvider(), checker);
        string packageId = $"incompatible-{Guid.NewGuid():N}";

        InvalidWorkloadException ex = FluentActions.Invoking(() => loader.Load([FixtureEntry(packageId)]))
            .Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().StartWith($"[{packageId}]");
        ex.Message.Should().Contain("Azure.Functions.Cli.Abstractions");

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        AssemblyLoadContext.All.Should().NotContain(c => c.Name == packageId);
    }

    [Fact]
    public void Load_ResolvesAssembly_FromInstallRootDirectly()
    {
        // Simulates the new publish layout where the DLL lives directly relative
        // to the install root (where workload.json is), without tools/any/.
        string tempDir = Path.Combine(Path.GetTempPath(), $"wl-loader-test-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempDir);
            CopyFixtureToDirectory(FixtureAssemblyFile, tempDir);

            var loader = new WorkloadLoader();
            var entry = FixtureEntry(FixturePackageId);
            entry.PackageRoot = tempDir;

            var loaded = loader.Load([entry]);

            var item = loaded.Should().ContainSingle().Subject;
            item.Instance.GetType().FullName.Should().Be(FixtureTypeName);
            item.ContentRoot.Should().Be(tempDir);
            UnloadAndRelease(item.LoadContext);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Load_ResolvesAssembly_FromSubdirectoryRelativeToInstallRoot()
    {
        // Assembly path includes a subdirectory (e.g. "lib/MyWorkload.dll")
        // resolved relative to the install root.
        string tempDir = Path.Combine(Path.GetTempPath(), $"wl-loader-test-{Guid.NewGuid():N}");
        try
        {
            string subDir = Path.Combine(tempDir, "lib");
            Directory.CreateDirectory(subDir);
            CopyFixtureToDirectory(FixtureAssemblyFile, subDir);

            var loader = new WorkloadLoader();
            var entry = FixtureEntry(FixturePackageId, assemblyFileOverride: $"lib/{FixtureAssemblyFile}");
            entry.PackageRoot = tempDir;

            var loaded = loader.Load([entry]);

            var item = loaded.Should().ContainSingle().Subject;
            item.Instance.GetType().FullName.Should().Be(FixtureTypeName);
            item.ContentRoot.Should().Be(subDir);
            UnloadAndRelease(item.LoadContext);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Load_PrefersInstallRoot_OverToolsAny()
    {
        // When the assembly exists both at the install root and under tools/any/,
        // the install root takes precedence.
        string tempDir = Path.Combine(Path.GetTempPath(), $"wl-loader-test-{Guid.NewGuid():N}");
        try
        {
            string toolsAny = Path.Combine(tempDir, "tools", "any");
            Directory.CreateDirectory(toolsAny);
            CopyFixtureToDirectory(FixtureAssemblyFile, tempDir);
            CopyFixtureToDirectory(FixtureAssemblyFile, toolsAny);

            var loader = new WorkloadLoader();
            var entry = FixtureEntry(FixturePackageId);
            entry.PackageRoot = tempDir;

            var loaded = loader.Load([entry]);

            var item = loaded.Should().ContainSingle().Subject;
            item.Instance.GetType().FullName.Should().Be(FixtureTypeName);
            // ContentRoot is the directory of the resolved assembly — should be the install root.
            item.ContentRoot.Should().Be(tempDir);
            UnloadAndRelease(item.LoadContext);
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Load_Throws_WhenSubdirectoryPathEscapesInstallRoot()
    {
        // Relative paths that escape the install directory must be rejected,
        // even when they point to valid files on disk.
        string tempDir = Path.Combine(Path.GetTempPath(), $"wl-loader-test-{Guid.NewGuid():N}");
        try
        {
            string nested = Path.Combine(tempDir, "inner");
            Directory.CreateDirectory(nested);

            // Place the DLL one level above the "install directory" to simulate escape.
            CopyFixtureToDirectory(FixtureAssemblyFile, tempDir);

            var loader = new WorkloadLoader();
            var entry = FixtureEntry(FixturePackageId, assemblyFileOverride: $"../{FixtureAssemblyFile}");
            entry.PackageRoot = nested;

            var ex = FluentActions.Invoking(() => loader.Load([entry])).Should().ThrowExactly<InvalidWorkloadException>().Which;

            ex.Message.Should().StartWith($"[{FixturePackageId}]");
            ex.Message.Should().Contain("escapes its base directory");
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    [Fact]
    public void Load_ResolvesTemplateRoot_RelativeToPackageRoot()
    {
        var loader = new WorkloadLoader();

        var loaded = loader.Load([FixtureEntry(FixturePackageId, templateRoot: "templates/missing")]);

        loaded.Should().ContainSingle().Which.TemplateRoot.Should().Be(Path.Combine(AppContext.BaseDirectory, "templates", "missing"));
    }

    [Fact]
    public void Load_LeavesTemplateRootNull_WhenNotDeclared()
    {
        var loader = new WorkloadLoader();

        var loaded = loader.Load([FixtureEntry(FixturePackageId)]);

        loaded.Should().ContainSingle().Which.TemplateRoot.Should().BeNull();
    }

    [Theory]
    [InlineData("../templates")]
    [InlineData(".")]
    public void Load_Throws_WhenTemplateRootIsNotInsidePackageRoot(string templateRoot)
    {
        var loader = new WorkloadLoader();
        WorkloadEntry entry = FixtureEntry(FixturePackageId, templateRoot: templateRoot);

        var ex = FluentActions.Invoking(() => loader.Load([entry])).Should().ThrowExactly<InvalidWorkloadException>().Which;

        ex.Message.Should().StartWith($"[{FixturePackageId}]");
        ex.Message.Should().Contain($"template root '{templateRoot}'");
    }

    private static WorkloadEntry FixtureEntry(
        string packageId,
        string? assemblyFileOverride = null,
        string? typeNameOverride = null,
        string? runtimeIdentifier = null,
        LogicalPackage? logicalPackage = null,
        string? templateRoot = null) => new()
        {
            PackageId = packageId,
            PackageVersion = "1.0.0",
            PackageRoot = AppContext.BaseDirectory,
            TemplateRoot = templateRoot,
            RuntimeIdentifier = runtimeIdentifier,
            LogicalPackage = logicalPackage,
            EntryPoint = new EntryPointSpec
            {
                AssemblyPath = assemblyFileOverride ?? FixtureAssemblyFile,
                Type = typeNameOverride ?? FixtureTypeName,
            },
        };

    private static WorkloadEntry SdkFixtureEntry(string packageId) => new()
    {
        PackageId = packageId,
        PackageVersion = "1.0.0",
        PackageRoot = AppContext.BaseDirectory,
        EntryPoint = new EntryPointSpec
        {
            AssemblyPath = SdkFixtureAssemblyFile,
            Type = SdkFixtureTypeName,
        },
    };

    /// <summary>
    /// Copies the fixture assembly (and its deps.json / runtimeconfig.json) from the
    /// test output's tools/any/ directory into the specified target directory.
    /// </summary>
    private static void CopyFixtureToDirectory(string assemblyFileName, string targetDir)
    {
        string sourceDir = Path.Combine(AppContext.BaseDirectory, "tools", "any");
        string baseName = Path.GetFileNameWithoutExtension(assemblyFileName);

        foreach (string ext in new[] { ".dll", ".deps.json", ".runtimeconfig.json", ".pdb" })
        {
            string source = Path.Combine(sourceDir, baseName + ext);
            if (File.Exists(source))
            {
                File.Copy(source, Path.Combine(targetDir, baseName + ext), overwrite: true);
            }
        }
    }

    /// <summary>
    /// Unloads a collectible <see cref="WorkloadLoadContext"/> and waits for the GC
    /// to release file handles so temp directories can be deleted on Windows.
    /// </summary>
    private static void UnloadAndRelease(WorkloadLoadContext context)
    {
        context.Unload();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    /// <summary>
    /// Best-effort cleanup of temp directories. On Windows, collectible ALC file
    /// handles may linger briefly after unload; swallow access errors so test
    /// assertions are not masked by cleanup failures.
    /// </summary>
    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (UnauthorizedAccessException)
        {
            // File still locked by the OS after ALC unload; acceptable in tests.
        }
        catch (IOException)
        {
            // Same — lingering handle.
        }
    }
}
