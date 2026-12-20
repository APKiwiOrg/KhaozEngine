using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using KhaozEngine.Items;
using Xunit;

namespace KhaozEngine.Tests;

/// <summary>
/// Mechanical enforcement of the engine's dependency-graph rules, which otherwise live only in prose
/// (docs/DEPENDENCY-SEAMS.md and the AGENTS.md "Dependency layering" section). These read the real
/// <c>*.csproj</c> files, so a ProjectReference / PackageReference edit that breaks a documented seam,
/// a layering invariant, or an umbrella's membership fails CI instead of silently drifting from the docs.
/// The graph is pure XML parsing, no build or GPU needed.
/// </summary>
public partial class ArchitectureTests
{
    // The four code-free umbrella metapackages. A package is "in an umbrella" iff it is in the umbrella's
    // transitive ProjectReference closure.
    static readonly string[] Umbrellas =
    {
        "KhaozEngine.Foundation", "KhaozEngine.Game2D", "KhaozEngine.Game3D", "KhaozEngine.Server",
    };

    // The GPU / runtime stack. None of these may appear in the Foundation or Server umbrella closures (both
    // are documented GPU-free metapackages: the GPU-free foundation, and the headless no-GPU sim server).
    // Short names.
    static readonly string[] GpuRuntimeStack =
    {
        "Gpu", "Windowing", "Render2D", "Render3D", "Gui", "Audio", "Particles", "Telegraphs",
    };

    // Third-party package id -> the engine packages (short names) allowed to reference it, straight from
    // docs/DEPENDENCY-SEAMS.md. Two directions are enforced against this map (see the two containment tests):
    // a listed package may only be referenced by a home in its set, and every third-party PackageReference
    // must appear here (or in IgnoredInfraPackages) so adding a dependency is always a deliberate edit.
    static readonly Dictionary<string, string[]> ThirdPartyHomes = new(StringComparer.Ordinal)
    {
        // The D3D11 binding. Declared in Gpu for the driver-threading probe (Internal/D3D11ThreadingProbe), and in
        // Gpu.D3D11 because that package IS the Direct3D11 interop. Two homes, one binding: both pin the same
        // Vortice 2.3.0 line, so there is exactly one D3D11 binding and one SharpGen.Runtime in the graph.
        ["Vortice.Direct3D11"] = new[] { "Gpu", "Gpu.D3D11" },
        // FXC, for the native backend's own D3DCompile call. Only the backend compiles shaders to DXBC.
        ["Vortice.D3DCompiler"] = new[] { "Gpu.D3D11" },
        // Windowing / input: only AppWindow (KhaozEngine.Windowing) touches Silk.NET / GLFW.
        ["Silk.NET.Windowing"] = new[] { "Windowing" },
        ["Silk.NET.Windowing.Glfw"] = new[] { "Windowing" },
        ["Silk.NET.Input"] = new[] { "Windowing" },
        ["Silk.NET.Input.Glfw"] = new[] { "Windowing" },
        ["Silk.NET.GLFW"] = new[] { "Windowing" },
        // The Vulkan binding (decision V-P2), contained in the native Vulkan backend package and nowhere else.
        // Same Silk.NET 2.23.0 line as the windowing and audio stacks, which is the whole argument for taking
        // it: one vendor, one Silk.NET.Core, one lockstep upgrade. The two extension assemblies are separate
        // packages in this binding rather than members of the core one, so all three are mapped.
        ["Silk.NET.Vulkan"] = new[] { "Gpu.Vulkan" },
        ["Silk.NET.Vulkan.Extensions.KHR"] = new[] { "Gpu.Vulkan" },
        ["Silk.NET.Vulkan.Extensions.EXT"] = new[] { "Gpu.Vulkan" },
        // KhaozEngine.Gpu.Metal has NO ROW HERE, and its absence is the assertion (decision M-P3). It is the
        // only backend in the native-GPU program with no third-party package at all: there is no maintained
        // managed Metal binding to take (Silk.NET ships none, Vortice ships none, Apple ships none), and
        // vendoring Veldrid.MetalBindings is rejected by name, so the Objective-C interop is engine-owned
        // [LibraryImport] over objc_msgSend. Do not add a row here for symmetry with the two above: a row would
        // bless an edge that is supposed to stay impossible, and EveryThirdPartyPackage_IsDeliberatelyMapped
        // already fails the moment that package declares one.
        // Audio backend: OpenAL plus the ogg / mp3 decoders, all contained in KhaozEngine.Audio.
        ["Silk.NET.OpenAL"] = new[] { "Audio" },
        ["Silk.NET.OpenAL.Soft.Native"] = new[] { "Audio" },
        ["NVorbis"] = new[] { "Audio" },
        ["NLayer"] = new[] { "Audio" },
        // 3D physics seam backend.
        // Netcode transport seam backend.
        ["LiteNetLib"] = new[] { "Netcode.LiteNetLib" },
        // Persistence + commerce SQL backends. Managed provider plus the bundled native sqlite engine.
        // KhaozEngine.Sqlite is the shared store lifecycle the two SQLite backends sit on, so it is a third home
        // for the provider rather than an escape from the seam: the unpooled open and the dispose have to touch
        // SqliteConnection, and that discipline living once is the whole point of the package (#731).
        ["Microsoft.Data.Sqlite"] = new[] { "Sqlite", "WorldStore.Sqlite", "Commerce.Sqlite", "Catalog.Sqlite", "Accounts.Sqlite" },
        ["SQLitePCLRaw.lib.e_sqlite3"] = new[] { "Sqlite", "WorldStore.Sqlite", "Commerce.Sqlite", "Catalog.Sqlite", "Accounts.Sqlite" },
        ["Microsoft.Data.SqlClient"] = new[] { "WorldStore.SqlServer", "Commerce.SqlServer", "Catalog.SqlServer", "Accounts.SqlServer" },
        ["System.Security.Cryptography.Pkcs"] = new[] { "WorldStore.SqlServer", "Commerce.SqlServer", "Catalog.SqlServer", "Accounts.SqlServer" }, // patched override, #1407
        // Storage SDKs stay in their opt-in backends. Azure.Identity still has NO row here: hosts supply
        // ready clients and own credentials. Only non-packable live test projects build a credential.
        ["Azure.Storage.Blobs"] = new[] { "Catalog.AzureBlob", "BugReports.Relay.Azure" },
        ["Azure.Storage.Queues"] = new[] { "BugReports.Relay.Azure" },
        ["Azure.Data.Tables"] = new[] { "BugReports.Relay.Azure" },
        // glTF load contained in Render3D's GltfLoader.
        ["SharpGLTF.Core"] = new[] { "Render3D" },
        // Image + font decode contained in Render2D (ImageRgba / SpriteFont).
        ["StbImageSharp"] = new[] { "Render2D" },
        ["StbTrueTypeSharp"] = new[] { "Render2D" },
        // Content validation contained in KhaozEngine.Content (JsonSchemaValidator).
        ["JsonSchema.Net"] = new[] { "Content" },
        // OIDC identity backend.
        ["Microsoft.IdentityModel.Protocols.OpenIdConnect"] = new[] { "Identity.Oidc" },
        ["Microsoft.IdentityModel.JsonWebTokens"] = new[] { "Identity.Oidc" },
        ["Microsoft.Bcl.Cryptography"] = new[] { "Identity.Oidc" }, // patched transitive override
        // The localization analyzer and the file-size ratchet analyzer are both Roslyn analyzers
        // (netstandard2.0), so both carry Roslyn.
        ["Microsoft.CodeAnalysis.CSharp"] = new[] { "Localization.Analyzers", "CodeHealth.Analyzers" },
    };

    // Benign build-infrastructure packages that any package may carry. Listed, not silently skipped, so the
    // completeness check stays honest. SourceLink is injected globally by Directory.Build.props for packable
    // projects, so it does not appear in a per-project scan today, but naming it keeps the intent explicit.
    static readonly HashSet<string> IgnoredInfraPackages = new(StringComparer.Ordinal)
    {
        "Microsoft.SourceLink.GitHub",
    };

    // The only packages multi-targeted below the repo-wide single <TargetFramework>, and the exact set each
    // must carry. KhaozEngine.ServerStatus plus its full ProjectReference chain (Diagnostics, Primitives) ship
    // a net8.0 lib alongside net10.0 so an Azure Functions isolated-worker app on the Linux Consumption (Y1)
    // plan can reference them. KhaozEngine.Http joins them on its own (it has no ProjectReference chain to
    // carry along, being a zero-dependency leaf): the same bounded-retry helper is exactly what a Functions
    // consumer also wants. Linux Consumption does not support .NET 10 (its newest supported LTS is .NET 8),
    // so dropping net8.0 would silently break those Functions consumers, and adding a second TFM to any other
    // package would bloat the fleet for no reason. Both directions are pinned here: the named packages must
    // carry exactly this set, and no other project may declare a plural <TargetFrameworks> at all.
    static readonly Dictionary<string, string[]> MultiTargetedPackages = new(StringComparer.Ordinal)
    {
        ["KhaozEngine.ServerStatus"] = new[] { "net8.0", "net10.0" },
        ["KhaozEngine.Diagnostics"] = new[] { "net8.0", "net10.0" },
        ["KhaozEngine.Primitives"] = new[] { "net8.0", "net10.0" },
        ["KhaozEngine.Http"] = new[] { "net8.0", "net10.0" },
    };

    [Fact]
    public void ThirdPartyPackages_StayInTheirSeamOrBackendHome()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        var violations = new List<string>();
        foreach (Project p in graph.Values.Where(p => p.IsPackableLibrary))
        {
            foreach (string pkg in p.PackageRefs)
            {
                if (IgnoredInfraPackages.Contains(pkg)) continue;
                if (ThirdPartyHomes.TryGetValue(pkg, out string[]? homes) && !homes.Contains(Short(p.Name)))
                    violations.Add($"{Short(p.Name)} references {pkg}, contained to [{string.Join(", ", homes)}]");
            }
        }

        bool clean = violations.Count == 0;
        Assert.True(clean, "A third-party package escaped its documented seam/backend home: " + string.Join("; ", violations));
    }

    [Fact]
    public void EveryThirdPartyPackage_IsDeliberatelyMapped()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        var unmapped = new List<string>();
        foreach (Project p in graph.Values.Where(p => p.IsPackableLibrary))
            foreach (string pkg in p.PackageRefs)
                if (!IgnoredInfraPackages.Contains(pkg) && !ThirdPartyHomes.ContainsKey(pkg))
                    unmapped.Add($"{pkg} (in {Short(p.Name)})");

        bool clean = unmapped.Count == 0;
        Assert.True(clean,
            "A third-party PackageReference is not in the containment allowlist. Add it to ThirdPartyHomes mapped to " +
            "the engine package that owns it, or to IgnoredInfraPackages if it is benign build infrastructure: " +
            string.Join("; ", unmapped.Distinct()));
    }

    [Fact]
    public void MultiTargetedPackages_CarryTheirPinnedFrameworks_AndNoOtherPackageMultiTargets()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        var violations = new List<string>();
        foreach (Project p in graph.Values)
        {
            string[] actual = p.TargetFrameworks.OrderBy(s => s, StringComparer.Ordinal).ToArray();
            if (MultiTargetedPackages.TryGetValue(p.Name, out string[]? expected))
            {
                string[] want = expected.OrderBy(s => s, StringComparer.Ordinal).ToArray();
                if (!want.SequenceEqual(actual, StringComparer.Ordinal))
                    violations.Add($"{Short(p.Name)} must multi-target [{string.Join(", ", want)}] but declares [{string.Join(", ", actual)}]");
            }
            else if (actual.Length > 0)
            {
                violations.Add(
                    $"{Short(p.Name)} declares <TargetFrameworks> [{string.Join(", ", actual)}] but is not in the multi-target " +
                    "allowlist. Every package except KhaozEngine.ServerStatus (+ its ProjectReference chain) and KhaozEngine.Http " +
                    "stays on the single repo-wide TargetFramework.");
            }
        }

        bool clean = violations.Count == 0;
        Assert.True(clean,
            "Multi-targeting drifted from the pinned set. KhaozEngine.ServerStatus and its ProjectReference chain (Diagnostics, " +
            "Primitives), plus the dependency-free KhaozEngine.Http, ship net8.0 alongside net10.0 so an Azure Functions app on " +
            "Linux Consumption (which has no .NET 10) can reference them. Keep that set exact: " + string.Join("; ", violations));
    }

    [Theory]
    [InlineData("KhaozEngine.Primitives")]
    public void ZeroDependencyLeaves_CarryNoProjectReferences(string package)
    {
        IReadOnlySet<string> refs = LoadGraph()[package].ProjectRefs;
        bool leaf = refs.Count == 0;
        Assert.True(leaf, package + " is a zero-dependency leaf but references: " + string.Join(", ", refs));
    }

    [Fact]
    public void Catalog_CarriesNoPackage_AndNeverReachesItsAuthoringHalf()
    {
        // The content catalog splits in two on purpose: KhaozEngine.Catalog is the read side a game CLIENT
        // links, and KhaozEngine.Catalog.Authoring plus its two SQL providers are the server-only authoring
        // half. A client that reached the authoring half would drag a database into its graph, so the edge is
        // checked mechanically rather than by review, in both directions that matter: no package reference at
        // all (System.IO.Compression and System.Security.Cryptography are in box), and no path to Authoring
        // through anything. The Authoring package need not exist yet for this to hold, which is the point.
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        Project catalog = graph["KhaozEngine.Catalog"];
        string[] packages = catalog.PackageRefs.Where(p => !IgnoredInfraPackages.Contains(p)).ToArray();

        bool bare = packages.Length == 0;
        Assert.True(bare, "KhaozEngine.Catalog takes no third-party dependency at all, and references: " + string.Join(", ", packages));

        HashSet<string> closure = TransitiveClosure("KhaozEngine.Catalog", graph);
        bool clean = !closure.Contains("KhaozEngine.Catalog.Authoring");
        Assert.True(clean, "KhaozEngine.Catalog must never reference KhaozEngine.Catalog.Authoring: the authoring types stay out of a client graph.");
    }

    [Fact]
    public void Simulation_ReferencesOnlyDeterminism()
    {
        // Simulation was a zero-dependency leaf until 16.12.0, when ThreadPoolJobScheduler took on pinning the
        // canonical FP environment around each worker body. DeterministicFp pins the FP control register per THREAD,
        // and the whole point of that scheduler is to run sim work on threads that are neither the caller's nor a
        // dedicated sim thread, so the determinism primitive belongs at the scheduling boundary rather than at every
        // consumer call site. The guard is kept and narrowed rather than deleted: exactly one edge is allowed, so a
        // future reference still fails here.
        IReadOnlySet<string> refs = LoadGraph()["KhaozEngine.Simulation"].ProjectRefs;
        string[] unexpected = refs.Select(Short).Where(r => r != "Determinism").ToArray();
        bool clean = unexpected.Length == 0;
        Assert.True(clean, "Simulation sits at the bottom of the server/netcode stack and may reference only "
            + "KhaozEngine.Determinism, but also references: " + string.Join(", ", unexpected));
    }

    [Fact]
    public void FoundationUmbrella_StaysGpuFree()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        HashSet<string> closure = TransitiveClosure("KhaozEngine.Foundation", graph).Select(Short).ToHashSet(StringComparer.Ordinal);
        string[] hits = GpuRuntimeStack.Where(closure.Contains).ToArray();

        bool clean = hits.Length == 0;
        Assert.True(clean, "Foundation is the GPU-free foundation but its ProjectReference closure pulls in the GPU/runtime stack: " + string.Join(", ", hits));
    }

    [Fact]
    public void ServerUmbrella_StaysGpuFree()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        HashSet<string> closure = TransitiveClosure("KhaozEngine.Server", graph).Select(Short).ToHashSet(StringComparer.Ordinal);
        string[] hits = GpuRuntimeStack.Where(closure.Contains).ToArray();

        bool clean = hits.Length == 0;
        Assert.True(clean, "Server is the headless no-GPU sim-server metapackage but its ProjectReference closure pulls in the GPU/runtime stack: " + string.Join(", ", hits));
    }

    [Fact]
    public void App_NeverReferencesGui()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        HashSet<string> closure = TransitiveClosure("KhaozEngine.App", graph).Select(Short).ToHashSet(StringComparer.Ordinal);

        bool cyclic = closure.Contains("Gui");
        Assert.False(cyclic, "App must never reference Gui. The localization sink edge runs Gui -> App, so App stays acyclic and Gui-free.");
    }

    [Theory]
    [MemberData(nameof(UmbrellaMembership))]
    public void UmbrellaMembership_MatchesTheLockedList(string umbrella, string[] expectedShort)
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        string[] actual = graph[umbrella].ProjectRefs.Select(Short).OrderBy(s => s, StringComparer.Ordinal).ToArray();
        string[] expected = expectedShort.OrderBy(s => s, StringComparer.Ordinal).ToArray();

        bool same = expected.SequenceEqual(actual, StringComparer.Ordinal);
        Assert.True(same,
            $"{Short(umbrella)} umbrella membership changed. Expected [{string.Join(", ", expected)}] but found [{string.Join(", ", actual)}]. " +
            "Membership is locked here on purpose: change the expected list only when the umbrella really should gain or lose a package.");
    }

    // Expected ProjectReference set of each umbrella, taken from the current csproj files. A membership change
    // must edit this list, which is the visible, deliberate record the lock exists to force.
    public static TheoryData<string, string[]> UmbrellaMembership() => new()
    {
        {
            "KhaozEngine.Foundation",
            new[]
            {
                "App", "Catalog", "Catalog.GameTypes", "CodeHealth.Analyzers", "Collision", "Content", "Determinism",
                "Diagnostics", "Dungeon", "Ecs", "Http", "Identity", "ItemInstances", "Items", "Locomotion",
                "MapDoc", "Navigation", "Objectives", "Persistence", "Physics", "Platform", "Primitives",
                "Progression", "SegmentRig", "Serialization", "ServerStatus", "Skills", "Social", "Stats", "StatusEffects",
                "Terrain", "TileWorld", "TileWorld.Editing", "Updates",
            }
        },
        {
            "KhaozEngine.Game2D",
            new[]
            {
                "Windowing", "Render2D", "Gui", "Audio", "Particles", "Telegraphs", "Game", "Foundation",
                "Localization.Analyzers", "CodeHealth.Analyzers",
                // The three engine-owned native GPU backends, no longer opt-in as of 18.0.0. See
                // NativeGpuBackends_AreCarriedByEveryUmbrellaThatCarriesGpu below for why.
                "Gpu.Metal", "Gpu.D3D11", "Gpu.Vulkan",
            }
        },
        {
            "KhaozEngine.Game3D",
            new[]
            {
                "Game2D", "Render3D", "Render3D.Ecs", "Game.Render3D", "Telegraphs.Render3D", "Terrain.Render3D",
                "TileWorld.Render3D", "Particles.Render3D", "Physics", "CodeHealth.Analyzers", "Attachments.Render3D",
            }
        },
        {
            "KhaozEngine.Server",
            new[]
            {
                "Foundation", "Netcode", "Netcode.Abstractions", "Netcode.LiteNetLib", "Simulation",
                "Replication", "StatusEffects.Netcode", "WorldStore", "ItemInstances.Journal", "Catalog.Authoring", "Catalog.Netcode",
                "Sharding", "NetWorld", "TileWorld.Netcode", "Physics", "CodeHealth.Analyzers",
            }
        },
    };

    /// <summary>
    /// The INVERSE of the rule above, for the three native GPU backends, and it is the guard that keeps the
    /// 18.0.0 delete shippable. They were opt-in until then, on pay-for-what-you-use. That argument required a
    /// built-in backend to fall back to, and deleting the Veldrid incumbent deleted it: <c>KhaozEngine.Gpu</c>
    /// builds no device of its own any more, so an umbrella that carries <c>Gpu</c> and no backend ships a stack
    /// that throws <c>GpuBackendProviderMissingException</c> at the first device.
    /// <para>
    /// ALL THREE, not the build machine's one, because a NuGet package restores on every platform its consumer
    /// builds on and the umbrella cannot know which. A foreign backend is inert rather than merely harmless:
    /// each package is platform-guarded, its interop sits behind <c>NoInlining</c> bodies the JIT never compiles
    /// off its platform, and <c>GpuBackends.RegisterResolvedIfUnregistered()</c> registers only what this OS can
    /// run (the platform's own, plus the resolved kind when that differs and its package is not OS-specific), so
    /// <c>GpuBackendSelector.SupportedBackends()</c> never offers a player a row that cannot boot.
    /// </para>
    /// <para>
    /// GATED ON CARRYING <c>Gpu</c>, so this says nothing about <c>Foundation</c> or <c>Server</c>: both are
    /// GPU-free metapackages and stay that way under <see cref="FoundationUmbrella_StaysGpuFree"/> and
    /// <see cref="ServerUmbrella_StaysGpuFree"/>. What it catches is the shape that would ship a
    /// broken repin: a graphics umbrella losing a backend edge, or a fourth umbrella gaining Gpu without one.
    /// </para>
    /// </summary>
    [Fact]
    public void NativeGpuBackends_AreCarriedByEveryUmbrellaThatCarriesGpu()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        var violations = new List<string>();
        foreach (string umbrella in Umbrellas)
        {
            HashSet<string> closure = TransitiveClosure(umbrella, graph).Select(Short).ToHashSet(StringComparer.Ordinal);
            if (!closure.Contains("Gpu")) continue;

            foreach (string backend in NativeGpuBackends.Where(b => !closure.Contains(b)))
                violations.Add($"{Short(umbrella)} carries Gpu but not {backend}");
        }

        bool clean = violations.Count == 0;
        Assert.True(clean,
            "Every umbrella that carries KhaozEngine.Gpu must carry all three native GPU backends: " +
            string.Join("; ", violations) +
            ". KhaozEngine.Gpu builds no device of its own since 18.0.0, so an umbrella with Gpu and no backend " +
            "ships a stack that cannot create one.");
    }

    // The three engine-owned native GPU backends (short names), which every Gpu-carrying umbrella must reach.
    static readonly string[] NativeGpuBackends = { "Gpu.Metal", "Gpu.D3D11", "Gpu.Vulkan" };

    [Fact]
    public void NoRuntimeShaderToolchainPackages()
    {
        var offenders = new List<string>();
        foreach (Project project in LoadGraph().Values.OrderBy(p => p.Name, StringComparer.Ordinal))
            foreach (string package in project.PackageRefs.Where(IsRuntimeShaderCompilerPackage))
                offenders.Add($"{project.Name} references {package}");

        string central = Path.Combine(RepoRoot(), "Directory.Packages.props");
        foreach (XElement item in XDocument.Load(central).Descendants("PackageVersion"))
            if ((string?)item.Attribute("Include") is string id && IsRuntimeShaderCompilerPackage(id))
                offenders.Add($"Directory.Packages.props declares {id}");

        Assert.Empty(offenders);
    }

    static bool IsRuntimeShaderCompilerPackage(string id)
        => new[] { "Veldrid", "Silk.NET.Shaderc", "Silk.NET.SPIRV", "KhaozEngine.ShaderBuild" }.Any(
            family => id.Equals(family, StringComparison.OrdinalIgnoreCase)
                || id.StartsWith(family + ".", StringComparison.OrdinalIgnoreCase));

    [Fact]
    public void Terrain_NeverReferencesRender3DOrPhysics()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        HashSet<string> closure = TransitiveClosure("KhaozEngine.Terrain", graph).Select(Short).ToHashSet(StringComparer.Ordinal);
        string[] hits = new[] { "Render3D", "Physics" }.Where(closure.Contains).ToArray();

        bool clean = hits.Length == 0;
        Assert.True(clean,
            "KhaozEngine.Terrain carries the render/physics-free streamer core (TerrainStreamer and friends) so a " +
            "headless server can reference it, but its ProjectReference closure pulls in: " + string.Join(", ", hits));
    }

    [Fact]
    public void TileWorldNetcode_NeverReferencesNetWorld()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        var violations = new List<string>();

        // The TEST project is held to the same rule as the package. Its InMemoryTransportHub is a deliberate
        // copy of the KhaozEngine.Server.Tests helper rather than a reference to it, and the whole price of that
        // duplication buys nothing unless this suite's own reference graph stays narrow.
        foreach (string node in new[] { "KhaozEngine.TileWorld.Netcode", "KhaozEngine.TileWorld.Netcode.Tests" })
        {
            HashSet<string> closure = TransitiveClosure(node, graph).Select(Short).ToHashSet(StringComparer.Ordinal);
            string[] hits = new[] { "NetWorld", "Locomotion" }.Where(closure.Contains).ToArray();
            if (hits.Length > 0)
                violations.Add(Short(node) + " pulls in: " + string.Join(", ", hits));
        }

        bool clean = violations.Count == 0;
        Assert.True(clean,
            "KhaozEngine.TileWorld.Netcode is a SIBLING of NetWorld over the same generic layers, not a dependent " +
            "of it: pulling NetWorld in would drag the float locomotion stack into every tile server. The test " +
            "project is covered too, because its InMemoryTransportHub is a copy rather than a reference precisely " +
            "so this suite's graph stays narrow. ProjectReference closures: " + string.Join(" | ", violations));
    }

    [Fact]
    public void Render3D_StaysSeamsOnly()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        HashSet<string> actual = graph["KhaozEngine.Render3D"].ProjectRefs.Select(Short).ToHashSet(StringComparer.Ordinal);

        // Native supplies the frame-packet ABI layouts. Collision and Physics supply the simulation seams.
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "Windowing", "Gpu", "Primitives", "Render2D", "Collision", "Physics", "Diagnostics", "Native",
        };
        string[] extra = actual.Where(a => !allowed.Contains(a)).OrderBy(a => a, StringComparer.Ordinal).ToArray();
        bool withinSeams = extra.Length == 0;
        Assert.True(withinSeams,
            $"Render3D gained ProjectReference(s) outside its seam set: [{string.Join(", ", extra)}]. " +
            "A new simulation-facing edge belongs behind a seam interface or in an adapter package, not directly on Render3D.");

        string[] backendEdges = actual.Where(OptInBackends.Contains).ToArray();
        bool noBackend = backendEdges.Length == 0;
        Assert.True(noBackend, "Render3D must never reference an opt-in backend package but references: " + string.Join(", ", backendEdges));
    }

    [Fact]
    public void Render3D_ClosureStaysEcsFree()
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        HashSet<string> closure = TransitiveClosure("KhaozEngine.Render3D", graph).Select(Short).ToHashSet(StringComparer.Ordinal);
        string[] hits = new[] { "Ecs", "Simulation", "Serialization" }.Where(closure.Contains).ToArray();

        bool clean = hits.Length == 0;
        Assert.True(clean,
            "KhaozEngine.Render3D must stay ECS-free so a render-only consumer (ke-propbake, SnapshotTool) does not " +
            "pay for the ECS. Entity rendering belongs in KhaozEngine.Render3D.Ecs, but the closure pulls in: " +
            string.Join(", ", hits));
    }

    [Theory]
    [InlineData("Render3D.Ecs", new[] { "Ecs", "Render3D" })]
    [InlineData("Attachments.Render3D", new[] { "Attachments", "Determinism", "Render3D", "Simulation" })]
    public void RendererArms_ReferenceOnlyTheirDeclaredDependencies(string arm, string[] expected)
    {
        IReadOnlyDictionary<string, Project> graph = LoadGraph();
        string[] actual = graph["KhaozEngine." + arm].ProjectRefs.Select(Short).OrderBy(a => a, StringComparer.Ordinal).ToArray();

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void IdentityExchange_ReferencesOnlyIdentityAccountsAndNetcode()
    {
        // The exchange core takes Identity for the validator seam and the wire DTOs, Accounts for the store, and
        // Netcode for SignedToken and SigningSecret, and nothing else: no HTTP stack (the ASP.NET Core handler is a
        // package over this one) and no third-party package.
        Project exchange = LoadGraph()["KhaozEngine.Identity.Exchange"];
        string[] packages = exchange.PackageRefs.Where(p => !IgnoredInfraPackages.Contains(p)).ToArray();

        Assert.Equal(new[] { "Accounts", "Identity", "Netcode" },
            exchange.ProjectRefs.Select(Short).OrderBy(a => a, StringComparer.Ordinal).ToArray());
        Assert.Empty(packages);
    }

    [Fact]
    public void IdentityExchangeAspNetCore_ReferencesOnlyTheExchange()
    {
        // The handler takes the exchange core, which brings Identity, Accounts and Netcode, plus the shared web framework,
        // and no package: the rate limiting and forwarded headers it configures are in that framework.
        Project handler = LoadGraph()["KhaozEngine.Identity.Exchange.AspNetCore"];
        string[] packages = handler.PackageRefs.Where(p => !IgnoredInfraPackages.Contains(p)).ToArray();

        Assert.Equal(new[] { "Identity.Exchange" }, handler.ProjectRefs.Select(Short).ToArray());
        Assert.Equal(new[] { AspNetCoreFramework }, handler.FrameworkRefs.ToArray());
        Assert.Empty(packages);
    }

    /// <summary>
    /// The shared ASP.NET Core framework is carried by exactly the two web packages, the admin endpoint and the sign-in
    /// exchange handler. Both stay out of every umbrella (<see cref="OptInBackends"/>), so a sim server or a client never
    /// carries the web stack. A third packable project taking the framework reference fails here, which is what keeps
    /// the docs' "the two packages that reference ASP.NET Core" true. Test projects are not packable and are not scanned.
    /// </summary>
    [Fact]
    public void AspNetCoreFramework_IsContainedToWebPackages()
    {
        string[] carriers = LoadGraph().Values
            .Where(p => p.IsPackableLibrary && p.FrameworkRefs.Contains(AspNetCoreFramework))
            .Select(p => Short(p.Name))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { "Identity.Exchange.AspNetCore", "Server.Admin" }, carriers);
    }

    [Fact]
    public void TileWorld_ReferencesOnlyDocumentDependenciesAndNativeMath()
    {
        Project tileWorld = LoadGraph()["KhaozEngine.TileWorld"];
        Assert.Equal(new[] { "Content", "Native", "Primitives", "Serialization" },
            tileWorld.ProjectRefs.Select(Short).OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(tileWorld.PackageRefs, package => !IgnoredInfraPackages.Contains(package));
    }

    [Fact]
    public void TileWorldPhysics_ReferencesOnlyTileWorldPhysicsAndLocomotion()
    {
        // The seams only: no renderer, no physics backend and no third-party package.
        Project tilePhysics = LoadGraph()["KhaozEngine.TileWorld.Physics"];
        string[] packages = tilePhysics.PackageRefs.Where(p => !IgnoredInfraPackages.Contains(p)).ToArray();
        Assert.Equal(new[] { "Locomotion", "Physics", "TileWorld" },
            tilePhysics.ProjectRefs.Select(Short).OrderBy(a => a, StringComparer.Ordinal).ToArray());
        Assert.Empty(packages);
    }

    [Fact]
    public void Accounts_ReferencesOnlyNetcode()
    {
        // The account seam takes Netcode for IBanStore and BanRecord, which AccountBanStore implements, and nothing
        // else: a game server and an admin console reach the store and the ban adapter without the exchange or
        // Identity, and the SQL drivers live in the backend packages. No third-party package either.
        Project accounts = LoadGraph()["KhaozEngine.Accounts"];
        string[] packages = accounts.PackageRefs.Where(p => !IgnoredInfraPackages.Contains(p)).ToArray();

        Assert.Equal(new[] { "Netcode" }, accounts.ProjectRefs.Select(Short).OrderBy(a => a, StringComparer.Ordinal).ToArray());
        Assert.Empty(packages);
    }

    /// <summary>
    /// <see cref="ItemStack"/> has exactly three components, and the empty stack is the all-zero one. The
    /// point is not the shape. A positional record struct generates a Deconstruct with one out parameter per
    /// component, so every <c>var (id, count) = stack</c> in the fleet stops compiling the moment a component
    /// is added, and equality widens with it. That break is fine when it is chosen and paid for, which is what
    /// the third component was. What this fact refuses is a FOURTH arriving as a side effect of someone adding
    /// a field to a record header, because the consumer sweep that pays for it only happens when somebody
    /// knows it is due.
    /// </summary>
    [Fact]
    public void ItemStack_has_three_components_so_a_fourth_is_a_deliberate_fleet_break()
    {
        MethodInfo deconstruct = typeof(ItemStack).GetMethod("Deconstruct")!;
        Assert.Equal(3, deconstruct.GetParameters().Length);
        Assert.Equal(new ItemStack(0, 0, 0), ItemStack.Empty);
    }

    // A parsed engine project: its ProjectReference / PackageReference sets, whether it is a scan target
    // for third-party containment (a packable engine library, not a test, sample, or Exe tool), and the
    // frameworks it declares in a plural <TargetFrameworks> (empty when it inherits the single repo-wide
    // <TargetFramework> from Directory.Build.props).
    sealed record Project(
        string Name, bool IsPackableLibrary, IReadOnlySet<string> ProjectRefs, IReadOnlySet<string> PackageRefs,
        IReadOnlySet<string> TargetFrameworks, IReadOnlySet<string> FrameworkRefs);

    const string AspNetCoreFramework = "Microsoft.AspNetCore.App";

    static string Short(string stem) =>
        stem.StartsWith("KhaozEngine.", StringComparison.Ordinal) ? stem["KhaozEngine.".Length..] : stem;

    // Repo tree located from this source file's compile-time path, so the graph is read regardless of the
    // test runner's working directory. Test projects are non-packable, so the deterministic-source pathmap
    // does not rewrite [CallerFilePath] here (same trick as CetCompatDefaultTests / GoldenCompare).
    static string RepoRoot([CallerFilePath] string thisFile = "") =>
        Path.GetDirectoryName(Path.GetDirectoryName(thisFile)!)!;

    // Parses every <repo>/<dir>/<dir>.csproj (one level deep, so bin/obj is never walked) into the graph.
    static IReadOnlyDictionary<string, Project> LoadGraph()
    {
        var graph = new Dictionary<string, Project>(StringComparer.Ordinal);
        foreach (string dir in Directory.EnumerateDirectories(RepoRoot()))
        {
            foreach (string csproj in Directory.EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly))
            {
                string name = Path.GetFileNameWithoutExtension(csproj);
                XElement root = XDocument.Load(csproj).Root!;

                bool hasPackageId = root.Descendants("PackageId").Any();
                bool nonPackable = root.Descendants("IsPackable").Any(e => string.Equals((string?)e, "false", StringComparison.OrdinalIgnoreCase));
                bool isExe = root.Descendants("OutputType").Any(e => string.Equals(((string?)e)?.Trim(), "Exe", StringComparison.OrdinalIgnoreCase));

                HashSet<string> projRefs = root.Descendants("ProjectReference")
                    .Select(e => (string?)e.Attribute("Include"))
                    .Where(s => s is not null)
                    .Select(s => Path.GetFileNameWithoutExtension(s!.Replace('\\', '/')))
                    .ToHashSet(StringComparer.Ordinal);
                HashSet<string> pkgRefs = root.Descendants("PackageReference")
                    .Select(e => (string?)e.Attribute("Include"))
                    .Where(s => s is not null)
                    .Select(s => s!)
                    .ToHashSet(StringComparer.Ordinal);
                HashSet<string> frameworkRefs = root.Descendants("FrameworkReference")
                    .Select(e => (string?)e.Attribute("Include"))
                    .Where(s => s is not null)
                    .Select(s => s!)
                    .ToHashSet(StringComparer.Ordinal);
                HashSet<string> targetFrameworks = root.Descendants("TargetFrameworks")
                    .SelectMany(e => ((string?)e ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    .ToHashSet(StringComparer.Ordinal);

                graph[name] = new Project(name, hasPackageId && !nonPackable && !isExe, projRefs, pkgRefs, targetFrameworks,
                    frameworkRefs);
            }
        }
        return graph;
    }

    // Transitive ProjectReference closure of a node, excluding the node itself. The engine graph is acyclic.
    static HashSet<string> TransitiveClosure(string start, IReadOnlyDictionary<string, Project> graph)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            string cur = stack.Pop();
            if (!graph.TryGetValue(cur, out Project? p)) continue;
            foreach (string dep in p.ProjectRefs)
                if (seen.Add(dep)) stack.Push(dep);
        }
        return seen;
    }
}
