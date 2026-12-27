using System;
using System.Collections.Generic;
using System.Globalization;
using KhaozEngine.App;

namespace KhaozEngine.Game;

/// <summary>The localization keys of the message a player reads when the window or the graphics can't start, with English defaults.</summary>
public static class StartupFailureStrings
{
    /// <summary>The computer has no graphics driver with Vulkan. No arguments.</summary>
    public static readonly StringId DriverMissing = new("startup.failure.driverMissing");

    /// <summary>The graphics driver offers only a Vulkan before 1.3. No arguments.</summary>
    public static readonly StringId DriverTooOld = new("startup.failure.driverTooOld");

    /// <summary>The graphics driver lacks something the game needs. No arguments.</summary>
    public static readonly StringId DriverLacksFeature = new("startup.failure.driverLacksFeature");

    /// <summary>What a player on Linux reads instead of <see cref="DriverMissing"/>. No arguments.</summary>
    public static readonly StringId DriverMissingOnLinux = new("startup.failure.driverMissingOnLinux");

    /// <summary>What a player on Linux reads instead of <see cref="DriverTooOld"/>. No arguments.</summary>
    public static readonly StringId DriverTooOldOnLinux = new("startup.failure.driverTooOldOnLinux");

    /// <summary>What a player on Linux reads instead of <see cref="DriverLacksFeature"/>. No arguments.</summary>
    public static readonly StringId DriverLacksFeatureOnLinux = new("startup.failure.driverLacksFeatureOnLinux");

    /// <summary>A file that belongs to the game is missing or does not fit. No arguments.</summary>
    public static readonly StringId GameFilesIncomplete = new("startup.failure.gameFilesIncomplete");

    /// <summary>Every other reason, a window that can't be created included. No arguments.</summary>
    public static readonly StringId General = new("startup.failure.general");

    /// <summary>A Direct3D 11 request redirected to Vulkan and driver admission failed. No arguments.</summary>
    public static readonly StringId Direct3D11Retired = new("startup.failure.direct3D11Retired");

    /// <summary>A label preceding detected graphics card names. No arguments.</summary>
    public static readonly StringId GraphicsCards = new("startup.failure.graphicsCards");

    /// <summary>Stands above the path of the crash file. No arguments, the path follows on a line of its own.</summary>
    public static readonly StringId CrashFile = new("startup.failure.crashFile");

    /// <summary>The text of <paramref name="id"/> from <see cref="LocalizationContext.Catalog"/> when it has the key, otherwise in English.</summary>
    public static string Resolve(StringId id)
        => LocalizationContext.Catalog is { } catalog && catalog.TryGet(id.Key, out string? text)
            ? text : EnglishDefaults.Get(id.Key);

    /// <summary>The built-in English texts by key.</summary>
    public static IStringCatalog EnglishDefaults { get; } = new EnglishCatalog();

    sealed class EnglishCatalog : IStringCatalog
    {
        static readonly Dictionary<string, string> Texts = new(StringComparer.Ordinal)
        {
            [DriverMissing.Key] = "This game needs a graphics driver with Vulkan 1.3. "
                + "Install the newest driver from the maker of the graphics card.",
            [DriverTooOld.Key] = "This game needs Vulkan 1.3. Install the newest driver from the maker of the graphics card. "
                + "If this message comes back, the card is too old for this version of the game.",
            [DriverLacksFeature.Key] = "The graphics driver lacks something this game needs. "
                + "Install the newest driver from the maker of the graphics card.",
            [DriverMissingOnLinux.Key] = "This game needs a graphics driver with Vulkan 1.3. "
                + "Install the Vulkan driver package of your Linux distribution.",
            [DriverTooOldOnLinux.Key] = "This game needs Vulkan 1.3. Update the Vulkan packages of your Linux distribution. "
                + "If this message comes back, the graphics card is too old for this version of the game.",
            [DriverLacksFeatureOnLinux.Key] = "The graphics driver lacks something this game needs. "
                + "Update the Vulkan packages of your Linux distribution.",
            [GameFilesIncomplete.Key] = "Some of the game's files are missing or damaged. Install the game again. "
                + "If you downloaded it as an archive, unpack all of it into an empty folder.",
            [General.Key] = "The game could not open its window or start its graphics. "
                + "Restart the computer and install the newest updates for it and for the graphics card. Then start the game again.",
            [Direct3D11Retired.Key] = "Direct3D 11 is no longer supported. This game needs Vulkan 1.3. "
                + "Install the newest driver from the maker of your graphics card. A newer driver may add Vulkan 1.3.",
            [GraphicsCards.Key] = "Detected graphics cards:",
            [CrashFile.Key] = "If that does not help, send this file to the makers of the game:",
        };

        public string Get(string key) => Texts.GetValueOrDefault(key, key);

        public string Format(string key, params object?[] args)
            => IStringCatalog.SafeFormat(CultureInfo.InvariantCulture, Get(key), args);

        public bool TryGet(string key, out string value)
        {
            bool found = Texts.TryGetValue(key, out string? text);
            value = text ?? key;
            return found;
        }
    }
}
