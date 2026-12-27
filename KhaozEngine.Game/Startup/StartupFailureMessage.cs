using System;
using System.Runtime.CompilerServices;
using System.Threading;
using KhaozEngine.App;
using KhaozEngine.Diagnostics;
using KhaozEngine.Windowing;

namespace KhaozEngine.Game;

/// <summary>Tells the player why the window or its graphics device could not be created, once that failure ends the process.</summary>
internal static class StartupFailureMessage
{
    sealed record Startup(string Title, bool Suppressed);

    static readonly ConditionalWeakTable<Exception, Startup> failures = new();
    // A game can catch a failed start and try again, and every try holds the lock once more.
    static Action? releases;
    static int listening;
    static int reported;

    internal static Func<StartupFailureSurroundings> ReadSurroundings { get; set; } = StartupFailureSurroundings.Read;
    internal static Action<string, string> Show { get; set; } = SystemMessageBox.ShowError;

    /// <summary>An exception filter that remembers a creation failure on its way out and never catches it.</summary>
    internal static bool Mark(Exception failure, in GameAppOptions options, Action releaseInstance)
    {
        failures.AddOrUpdate(failure, new Startup(options.Title ?? "", options.SuppressStartupFailureMessage));
        lock (failures) releases += releaseInstance;
        // Listening from here on puts the box behind the handlers of the game, which then have written their logs.
        if (Interlocked.Exchange(ref listening, 1) == 0) AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        return false;
    }

    internal static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        for (var failure = e.ExceptionObject as Exception; failure is not null; failure = failure.InnerException)
        {
            if (!failures.TryGetValue(failure, out Startup? startup)) continue;
            if (Interlocked.Exchange(ref reported, 1) == 0) Report(failure, startup, e);
            return;
        }
    }

    static void Report(Exception failure, Startup startup, UnhandledExceptionEventArgs e)
    {
        try
        {
            string? crashFile = CrashReport.OnUnhandled(e.ExceptionObject, e.IsTerminating);
            if (!ReadSurroundings().HasPlayer(startup.Suppressed)) return;
            // The box can stay open for long, and a second start has to fail with its own instead of ending in silence.
            releases?.Invoke();
            Show(startup.Title, Compose(failure, crashFile, OperatingSystem.IsLinux()));
        }
        catch (Exception problem)
        {
            try
            {
                Log.Error("The startup failure message could not be shown.", problem);
                Log.Flush();
            }
            catch { }
        }
    }

    internal static string Compose(Exception failure, string? crashFile, bool linux)
    {
        string text;
        if (!linux && StartupFailureCauses.TryGetDirect3D11Redirect(failure, out var names))
        {
            text = Resolve(StartupFailureStrings.Direct3D11Retired);
            if (names is { Count: > 0 }) text += "\n" + Resolve(StartupFailureStrings.GraphicsCards) + " " + string.Join(", ", names);
        }
        else text = Resolve(TextFor(StartupFailureCauses.Of(failure), linux));
        return crashFile is null ? text : text + "\n\n" + Resolve(StartupFailureStrings.CrashFile) + "\n" + crashFile;

        // The boxes of Windows and macOS break lines themselves.
        string Resolve(StringId id) => linux ? MessageLines.Wrap(StartupFailureStrings.Resolve(id)) : StartupFailureStrings.Resolve(id);
    }

    static StringId TextFor(StartupFailureCause cause, bool linux) => cause switch
    {
        StartupFailureCause.DriverMissing => linux ? StartupFailureStrings.DriverMissingOnLinux : StartupFailureStrings.DriverMissing,
        StartupFailureCause.DriverTooOld => linux ? StartupFailureStrings.DriverTooOldOnLinux : StartupFailureStrings.DriverTooOld,
        StartupFailureCause.DriverLacksFeature => linux
            ? StartupFailureStrings.DriverLacksFeatureOnLinux : StartupFailureStrings.DriverLacksFeature,
        StartupFailureCause.GameFilesIncomplete => StartupFailureStrings.GameFilesIncomplete,
        _ => StartupFailureStrings.General,
    };
}
