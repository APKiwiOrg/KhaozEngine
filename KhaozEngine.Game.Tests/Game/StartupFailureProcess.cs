using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using KhaozEngine.App;
using KhaozEngine.Diagnostics;
using KhaozEngine.Game;
using KhaozEngine.Gpu.Vulkan;
using KhaozEngine.Platform;
using KhaozEngine.Windowing;

namespace KhaozEngine.Tests.Game;

/// <summary>The child side of <see cref="StartupFailureProcessTests"/>, with a stand-in where the system would open its box.</summary>
internal static class StartupFailureProcess
{
    internal const string Command = "startup-failure";
    internal const string Title = "Broken Game";
    internal const string Shown = "shown", GameHandler = "handler", GameCatch = "catch", Problem = "problem";
    internal const string InstanceHeld = "instance held", InstanceFree = "instance free";

    static readonly StartupFailureSurroundings Desktop = new(true, false, false, StandardStreamKind.Device, StandardStreamKind.Device);
    static string s_folder = "";

    internal static int Run(string scenario, string folder)
    {
        s_folder = folder;
        StartupFailureMessage.Show = static (title, text) => ReportShown(title, text);
        if (scenario == "surroundings")
        {
            Report(StartupFailureSurroundings.Read().ToString());
            return 0;
        }

        if (scenario != "real-surroundings")
            StartupFailureMessage.ReadSurroundings = static () => Desktop;
        if (scenario != "without-crash-file") ArmCrashFile();
        AppDomain.CurrentDomain.UnhandledException += static (_, _) => Report(GameHandler);

        switch (scenario)
        {
            case "unrelated":
                throw new InvalidOperationException("not a startup failure");
            case "handled":
                Handle();
                return 0;
            case "handled-then-unrelated":
                Handle();
                throw new InvalidOperationException("not a startup failure");
            case "rethrown":
                try { Start(); }
                catch (Exception) { Report(GameCatch); throw; }
                break;
            case "wrapped":
                try { Start(); }
                catch (Exception failure) { throw new InvalidOperationException("boot", failure); }
                break;
            case "reported-twice":
                try { Start(); }
                catch (Exception failure)
                {
                    StartupFailureMessage.OnUnhandledException(AppDomain.CurrentDomain, new UnhandledExceptionEventArgs(failure, true));
                    throw;
                }
                break;
            case "crash-file-armed-last":
                try { Start(); }
                catch (Exception) { ArmCrashFile(); throw; }
                break;
            case "show-fails":
                StartupFailureMessage.Show = static (_, _) => throw new NotSupportedException();
                var log = new LoggerOptions();
                log.Sinks.Add(new ProblemSink());
                Log.Configure(log);
                Start();
                break;
            case "single-instance" or "single-instance-twice":
                StartupFailureMessage.ReadSurroundings = static () => { ReportInstance(); return Desktop; };
                StartupFailureMessage.Show = static (title, text) => { ReportInstance(); ReportShown(title, text); };
                Change once = static (ref GameAppOptions options) => (options.SingleInstance, options.SingleInstanceId) = (true, InstanceKey);
                if (scenario == "single-instance-twice") Handle(once);
                Start(once);
                break;
            case "catalog":
                LocalizationContext.Catalog = new KeyCatalog();
                StartupFailureMessage.Show = static (_, text) => Report(text[..text.IndexOf('\n')]);
                Start();
                break;
            case "suppressed":
                Start(static (ref GameAppOptions options) => options.SuppressStartupFailureMessage = true);
                break;
            case "without-crash-file":
                Start(static (ref GameAppOptions options) => options.SuppressCrashReportFile = true);
                break;
            case "default-window":
                Start(static (ref GameAppOptions options) => (options.WindowFactory, options.Width) = (null, 0));
                break;
            case "after-the-window":
                // An AppWindow without its constructor ends a later step in a null reference. Windows gives a process
                // that dies of one an exit code of its own, so the game throws.
                try
                {
                    Start(static (ref GameAppOptions options) => options.WindowFactory =
                        static _ => (AppWindow)RuntimeHelpers.GetUninitializedObject(typeof(AppWindow)));
                }
                catch (NullReferenceException failure) { throw new InvalidOperationException("boot", failure); }
                break;
            default:
                Start();
                break;
        }
        return 3;
    }

    static void ArmCrashFile() => CrashReport.Install(new CrashReportOptions
    {
        Directory = Path.Combine(s_folder, "crash"),
        ProcessLabel = Title,
    });

    static void Handle(Change? change = null)
    {
        try { Start(change); }
        catch (VulkanBackendCreationUnsupportedException) { }
    }

    delegate void Change(ref GameAppOptions options);

    static void Start(Change? change = null)
    {
        var options = GameAppOptions.For(Title, 64, 48);
        options.WindowFactory = static _ => throw new VulkanBackendCreationUnsupportedException(
            VulkanBackendCreationRefusal.EligibleDeviceMissing, "no device");
        change?.Invoke(ref options);
        new BrokenGame(options).Dispose();
    }

    static void ReportShown(string title, string text)
    {
        string path = text[(text.LastIndexOf('\n') + 1)..];
        Report($"{Shown}|{title}|{(File.Exists(path) ? path : "")}");
    }

    static string InstanceKey => "KhaozEngine.Tests." + Path.GetFileName(s_folder);

    // The lock belongs to a thread, so another one has to ask for it.
    static void ReportInstance()
    {
        var second = new Thread(static () =>
        {
            using var instance = new SystemSingleInstanceLock();
            Report(instance.TryAcquire(InstanceKey, TimeSpan.Zero) ? InstanceFree : InstanceHeld);
        });
        second.Start();
        second.Join();
    }

    static void Report(string line) => File.AppendAllText(Path.Combine(s_folder, "report.txt"), line + "\n");

    sealed class BrokenGame(GameAppOptions options) : GameApp(options);

    /// <summary>Has every key and no text but the key itself.</summary>
    sealed class KeyCatalog : IStringCatalog
    {
        public string Get(string key) => key;
        public string Format(string key, params object?[] args) => key;
        public bool TryGet(string key, out string value)
        {
            value = key;
            return true;
        }
    }

    sealed class ProblemSink : ILogSink
    {
        public void Emit(in LogEntry entry)
        {
            if (entry.Exception is NotSupportedException) Report(Problem);
        }

        public void Flush() { }
        public void Dispose() { }
    }
}
