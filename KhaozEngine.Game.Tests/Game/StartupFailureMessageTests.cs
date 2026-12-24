using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.App;
using KhaozEngine.Game;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Platform;
using Xunit;

namespace KhaozEngine.Tests.Game;

public sealed class StartupFailureMessageTests
{
    static readonly Dictionary<StringId, Exception> Failures = new()
    {
        [StartupFailureStrings.DriverMissing] = Refusal(VulkanBackendCreationRefusal.DriverMissing),
        [StartupFailureStrings.DriverTooOld] = Refusal(VulkanBackendCreationRefusal.DriverTooOld),
        [StartupFailureStrings.DriverLacksFeature] = Refusal(VulkanBackendCreationRefusal.EligibleDeviceMissing),
        [StartupFailureStrings.GameFilesIncomplete] = Refusal(VulkanBackendCreationRefusal.NativeLibraryUnavailable),
        [StartupFailureStrings.General] = new InvalidOperationException("engine words"),
    };

    static readonly Dictionary<StringId, StringId> OnLinux = new()
    {
        [StartupFailureStrings.DriverMissing] = StartupFailureStrings.DriverMissingOnLinux,
        [StartupFailureStrings.DriverTooOld] = StartupFailureStrings.DriverTooOldOnLinux,
        [StartupFailureStrings.DriverLacksFeature] = StartupFailureStrings.DriverLacksFeatureOnLinux,
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_kind_of_failure_has_its_own_English_text(bool linux)
    {
        using var _ = LocalizationContext.Use(null);
        var texts = new HashSet<string>();
        foreach (var (id, failure) in Failures)
        {
            StringId expected = linux ? OnLinux.GetValueOrDefault(id, id) : id;
            Assert.True(StartupFailureStrings.EnglishDefaults.TryGet(expected.Key, out string english));
            string text = StartupFailureMessage.Compose(failure, null, linux);
            Assert.Equal(english, linux ? text.Replace('\n', ' ') : text);
            Assert.True(texts.Add(text));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_path_of_a_written_crash_file_ends_the_text_in_one_piece(bool linux)
    {
        using var _ = LocalizationContext.Use(null);
        Assert.True(StartupFailureStrings.EnglishDefaults.TryGet(StartupFailureStrings.CrashFile.Key, out string label));
        string path = $"/{new string('a', 60)}/My Game/{new string('b', 60)}-crash.log";
        string text = StartupFailureMessage.Compose(Failures[StartupFailureStrings.General], path, linux);
        Assert.EndsWith($"\n{label}\n{path}", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 3)]
    public void Only_the_box_of_Linux_gets_its_lines_broken(bool linux, int lines)
    {
        string words = string.Join(' ', Enumerable.Repeat("treiber", 25));
        using var _ = LocalizationContext.Use(new PartialCatalog(StartupFailureStrings.General.Key, words));
        string text = StartupFailureMessage.Compose(Failures[StartupFailureStrings.General], null, linux);
        Assert.Equal(lines, text.Split('\n').Length);
    }

    [Fact]
    public void A_wired_catalog_translates_the_keys_it_has()
    {
        using var _ = LocalizationContext.Use(new PartialCatalog(StartupFailureStrings.DriverLacksFeature.Key, "Der Treiber ist zu alt."));
        Assert.Equal("Der Treiber ist zu alt.", StartupFailureMessage.Compose(Failures[StartupFailureStrings.DriverLacksFeature], null, false));
        Assert.Equal(StartupFailureStrings.EnglishDefaults.Get(StartupFailureStrings.General.Key),
            StartupFailureMessage.Compose(Failures[StartupFailureStrings.General], null, false));
    }

    [Theory]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.Missing), nameof(StandardStreamKind.Missing), true)]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.Device), nameof(StandardStreamKind.Device), true)]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.Journal), nameof(StandardStreamKind.Journal), true)]
    [InlineData(true, true, false, false, nameof(StandardStreamKind.Device), nameof(StandardStreamKind.Device), false)]
    [InlineData(false, false, false, false, nameof(StandardStreamKind.Device), nameof(StandardStreamKind.Device), false)]
    [InlineData(false, true, true, false, nameof(StandardStreamKind.Device), nameof(StandardStreamKind.Device), false)]
    [InlineData(false, true, false, true, nameof(StandardStreamKind.Device), nameof(StandardStreamKind.Device), false)]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.File), nameof(StandardStreamKind.Device), false)]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.Device), nameof(StandardStreamKind.File), false)]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.Pipe), nameof(StandardStreamKind.Missing), false)]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.Missing), nameof(StandardStreamKind.Pipe), false)]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.Socket), nameof(StandardStreamKind.Journal), false)]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.Journal), nameof(StandardStreamKind.Socket), false)]
    [InlineData(false, true, false, false, nameof(StandardStreamKind.Unknown), nameof(StandardStreamKind.Device), false)]
    public void Only_a_player_at_a_desktop_gets_a_message(bool suppressed, bool desktop, bool continuousIntegration, bool frameLimited,
        string output, string error, bool expected)
        => Assert.Equal(expected, new StartupFailureSurroundings(desktop, continuousIntegration, frameLimited,
            Enum.Parse<StandardStreamKind>(output), Enum.Parse<StandardStreamKind>(error)).HasPlayer(suppressed));

    static VulkanBackendCreationUnsupportedException Refusal(VulkanBackendCreationRefusal reason) => new(reason, "engine words");

    sealed class PartialCatalog(string known, string text) : IStringCatalog
    {
        public string Get(string key) => key == known ? text : key;
        public string Format(string key, params object?[] args) => Get(key);
        public bool TryGet(string key, out string value)
        {
            value = Get(key);
            return key == known;
        }
    }
}
