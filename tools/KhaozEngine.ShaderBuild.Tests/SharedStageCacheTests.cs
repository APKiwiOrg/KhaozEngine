using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using KhaozEngine.ShaderBuild;
using Xunit;

namespace KhaozEngine.Tests.ShaderBuild;

[Trait("Issue", "2247")]
public sealed class SharedStageCacheTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"khaozengine-shared-stage-tests-{Guid.NewGuid():N}");
    private string Shared => Path.Combine(_folder, "shared");

    [Fact]
    public void A_second_checkout_compiles_no_stage_and_fills_its_project_cache()
    {
        var first = Build(Checkout("first"));
        var second = Checkout("second");

        var reused = Build(second);
        var warm = Build(second, sharedRoot: null);

        Assert.True(first.Stages.Compiled > 0);
        Assert.Equal(new StageCounts(0, 0, first.Stages.Compiled), reused.Stages);
        Assert.Equal(new StageCounts(0, first.Stages.Compiled, 0), warm.Stages);
        Assert.Equal(BuildUncached(second), reused.Bundle);
        Assert.Equal(first.Bundle, reused.Bundle);
    }

    [Theory]
    [InlineData("khaoz/shared.slang", true)]
    [InlineData("a/khaoz/shared.slang", false)]
    public void Checkouts_with_an_edited_or_shadowing_module_each_keep_their_own_entries(string module, bool sharesOtherStages)
    {
        var original = Build(LinkedCheckout("original"));
        var edited = LinkedCheckout("edited", EditModule);

        var changed = Build(edited);

        Assert.True(changed.Stages.Compiled > 0);
        Assert.Equal(sharesOtherStages, changed.Stages.Shared > 0);
        Assert.Equal(BuildUncached(edited), changed.Bundle);
        Assert.NotEqual(original.Bundle, changed.Bundle);
        var originalAgain = Build(LinkedCheckout("original-again"));
        var editedAgain = Build(LinkedCheckout("edited-again", EditModule));
        Assert.Equal((0, 0), (originalAgain.Stages.Compiled, editedAgain.Stages.Compiled));
        Assert.Equal(original.Bundle, originalAgain.Bundle);
        Assert.Equal(changed.Bundle, editedAgain.Bundle);

        void EditModule(string checkout)
        {
            var path = Path.Combine(checkout, module);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, """
                module "khaoz.shared";
                public float4 sharedColor() { return float4(0.0, 0.5, 0.0, 1.0); }
                """);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_damaged_shared_entry_is_compiled_again_and_replaced(bool truncate)
    {
        var clean = Build(Checkout("first"));
        var entry = SharedEntries().First();
        var bytes = File.ReadAllBytes(entry);
        if (truncate)
            bytes = bytes[..(bytes.Length / 2)];
        else
            bytes[^1] ^= 0xff;
        File.WriteAllBytes(entry, bytes);

        var repaired = Build(Checkout("second"));
        var reused = Build(Checkout("third"));

        Assert.Equal((1, 0), (repaired.Stages.Compiled, reused.Stages.Compiled));
        Assert.Equal(clean.Bundle, repaired.Bundle);
        Assert.Equal(clean.Bundle, reused.Bundle);
    }

    [Fact]
    public async Task Checkouts_building_at_once_share_one_cache()
    {
        string[] checkouts = [LinkedCheckout("first"), LinkedCheckout("second")];
        var clean = BuildUncached(checkouts[0]);

        var builds = await Task.WhenAll(checkouts.Select(checkout => Task.Run(() => Build(checkout))));

        Assert.All(builds, build => Assert.Equal(clean, build.Bundle));
        var reused = Build(LinkedCheckout("third"));
        Assert.Equal(0, reused.Stages.Compiled);
        Assert.Equal(clean, reused.Bundle);
    }

    [Fact]
    public void A_build_whose_project_cache_is_owned_still_reuses_shared_stages()
    {
        var first = Build(Checkout("first"));
        var second = Checkout("second");
        Directory.CreateDirectory(ProjectCache(second));
        using var owner = new FileStream(Path.Combine(ProjectCache(second), ".stage-cache.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var reused = Build(second);

        Assert.Equal(new StageCounts(0, 0, first.Stages.Compiled), reused.Stages);
        Assert.Equal(first.Bundle, reused.Bundle);
    }

    [Fact]
    public void Cached_diagnostics_name_the_checkout_being_built()
    {
        var first = WarningCheckout("first");
        var second = WarningCheckout("second");
        Assert.Contains(first + Path.DirectorySeparatorChar, Build(first).Diagnostics);

        var reused = Build(second);

        Assert.Equal(0, reused.Stages.Compiled);
        Assert.Contains(second + Path.DirectorySeparatorChar, reused.Diagnostics);
        Assert.DoesNotContain(first + Path.DirectorySeparatorChar, reused.Diagnostics);

        string WarningCheckout(string checkoutName)
        {
            var checkout = FamilyCheckout(checkoutName, "a.one");
            File.AppendAllText(Path.Combine(checkout, "a", "one.slang"), "\n#if UNDEFINED_DIAGNOSTIC_PROBE\n#endif\n");
            return checkout;
        }
    }

    [Fact]
    public void An_unusable_shared_cache_does_not_fail_the_build()
    {
        var checkout = Checkout("first");
        File.WriteAllText(Shared, "not a folder");

        var build = Build(checkout);

        Assert.Equal(0, build.Stages.Shared);
        Assert.Equal(BuildUncached(checkout), build.Bundle);
    }

    [Fact]
    public void Pruning_removes_unused_entries_then_the_least_recently_used_over_the_size_limit()
    {
        var store = new SharedStageStore(Shared);
        string Key(char digit) => new(digit, SlangStageCache.KeyLength);
        foreach (var digit in "ABC")
            store.Write(Key(digit), new string('0', SlangStageCache.ContentsLength), [1, 2, 3, 4]);
        string Entry(char digit) => SharedEntries().Single(path => Path.GetFileName(path).StartsWith(digit));
        var (reused, unused, recent) = (Entry('A'), Entry('B'), Entry('C'));
        var foreign = Path.Combine(Path.GetDirectoryName(unused)!, "notes.stage");
        File.WriteAllText(foreign, "not an entry");
        foreach (var path in new[] { reused, unused, foreign })
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-30));
        File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddHours(-2));
        Assert.NotNull(store.Read(Key('A'), _ => new CachedStage("", new Dictionary<string, string>(), [], "", ""), out _));

        store.Prune(TimeSpan.FromDays(14), maxBytes: 1024);

        Assert.Equal([reused, recent, foreign], new[] { reused, unused, recent, foreign }.Where(File.Exists));

        store.Prune(TimeSpan.FromDays(14), maxBytes: 4);

        Assert.Equal([reused, foreign], new[] { reused, recent, foreign }.Where(File.Exists));
    }

    [Fact]
    public void A_build_prunes_the_shared_cache_once_a_day()
    {
        Build(Checkout("first"));
        var unused = Path.Combine(Shared, "AA", $"{new string('A', SlangStageCache.KeyLength)}.{new string('0', SlangStageCache.ContentsLength)}.stage");
        Directory.CreateDirectory(Path.GetDirectoryName(unused)!);
        File.WriteAllText(unused, "");
        File.SetLastWriteTimeUtc(unused, DateTime.UtcNow.AddYears(-1));

        Build(Checkout("second"));
        Assert.True(File.Exists(unused));

        File.SetLastWriteTimeUtc(Path.Combine(Shared, SharedStageStore.PruneMarker), DateTime.UtcNow.AddDays(-2));
        Build(Checkout("third"));
        Assert.False(File.Exists(unused));
    }

    [Fact]
    public void The_variable_names_the_shared_folder_and_CI_has_none_without_it()
    {
        static string? Root(string? configured, string? ci) => SharedStageStore.DefaultRoot(name => name switch
        {
            SharedStageStore.Variable => configured,
            "CI" => ci,
            _ => null,
        });

        Assert.Null(Root(configured: null, ci: "true"));
        Assert.Null(Root(configured: "off", ci: null));
        Assert.Equal(Shared, Root(Shared, ci: "true"));
        Assert.True(Path.IsPathFullyQualified(Root(configured: null, ci: null)!));
    }

    [Fact]
    public void A_relative_shared_folder_is_refused_because_each_project_would_get_its_own()
    {
        var refusal = Assert.Throws<ShaderBuildException>(() => SharedStageStore.DefaultRoot(_ => "stages"));

        Assert.Equal((ShaderBuildFailure.InvalidSharedCache, SharedStageStore.Variable), (refusal.Failure, refusal.OverrideVariable));
    }

    [Fact]
    public void The_tool_identity_is_the_content_of_every_tool_source_and_nothing_else()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "ToolSources");
        var sources = Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories);

        Assert.NotEmpty(sources);
        Assert.Equal(
            sources.Select(path => $"{Path.GetRelativePath(folder, path).Replace('\\', '/')}={Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}")
                .Order(StringComparer.Ordinal),
            SlangStageCache.ToolSources, StringComparer.OrdinalIgnoreCase);
    }

    private string Checkout(string name) => BundleBuildTests.CopyComputeFixture(Path.Combine(_folder, name));

    private string FamilyCheckout(string name, params string[] programs) => BundleBuildTests.KeepFamilyPrograms(
        BundleBuildTests.CopyFamilyFixture(Path.Combine(_folder, name)), programs);

    private string LinkedCheckout(string name, Action<string>? edit = null)
    {
        var checkout = FamilyCheckout(name, "a.one", "a.resource-base1");
        edit?.Invoke(checkout);
        return checkout;
    }

    private static string ProjectCache(string checkout) => checkout + "-obj";

    private string[] SharedEntries() =>
        Directory.GetFiles(Shared, "*.stage", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    private (byte[] Bundle, StageCounts Stages, string Diagnostics) Build(string checkout) => Build(checkout, Shared);

    private static (byte[] Bundle, StageCounts Stages, string Diagnostics) Build(string checkout, string? sharedRoot)
    {
        var (pins, slangc) = Compiler();
        var output = Path.Combine(ProjectCache(checkout), "bundle.json");
        using var diagnostics = new StringWriter();
        var stages = ShaderBundleBuilder.BuildToFile(Path.Combine(checkout, "programs.json"), slangc, pins.Version,
            Environment.GetEnvironmentVariable, diagnostics, output, ProjectCache(checkout), sharedRoot);
        return (File.ReadAllBytes(output), stages, diagnostics.ToString());
    }

    private static byte[] BuildUncached(string checkout)
    {
        var (pins, slangc) = Compiler();
        return ShaderBundleBuilder.Build(Path.Combine(checkout, "programs.json"), slangc.Executable, pins.Version,
            Environment.GetEnvironmentVariable, TextWriter.Null);
    }

    private static (SlangcPins Pins, ResolvedSlangc Slangc) Compiler()
    {
        var pins = SlangcPins.Load(Path.Combine(AppContext.BaseDirectory, "slangc.pins.json"));
        return (pins, SlangcResolver.ResolveToolchain(pins, slangcOverride: null, SlangcResolver.DefaultCacheRoot()));
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }
}
