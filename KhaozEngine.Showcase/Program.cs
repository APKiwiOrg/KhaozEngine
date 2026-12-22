using KhaozEngine.Showcase;

// The native Metal backend is opt-in and never self-registers (see KhaozEngineMetal's own doc), so the
// showcase, as the engine's windowed testbed, makes the one explicit call a consuming app makes at startup.
// Since 17.40.0 the OS probe SELECTS that backend on macOS, so this line is what the showcase boots on
// rather than only what makes KE_GRAPHICS_BACKEND=metal-native honourable. Until 18.0.0 the showcase would
// still have booted without it, on the Veldrid incumbent with a WARN. That incumbent is gone, so a game that
// has not taken the package now gets a wiring error naming the missing registration instead.
if (KhaozEngine.Gpu.Metal.KhaozEngineMetal.IsPlatformSupported)
    KhaozEngine.Gpu.Metal.KhaozEngineMetal.Register();

// Session log + crash capture, before anything that can throw. The testbed is where a one-off managed
// exception is most likely to be seen once and never again (#607), so it gets the same bootstrap every game
// head runs rather than relying on whoever launched it still having the terminal open.
KhaozEngine.Diagnostics.SessionLog.Configure(ShowcaseApp.BootLogOptions());

#if PACKED_SHOWCASE
return KhaozEngine.Gpu.Qualification.ShowcaseQualification.Run(args, () =>
{
    try { Play(); }
    catch (ShowcaseRoomException error)
    {
        throw new KhaozEngine.Gpu.Qualification.PlayerException(
            KhaozEngine.Gpu.Qualification.PlayerRefusal.MissingRoom, error.Prefix);
    }
});
#else
Play();
return 0;
#endif

static void Play()
{
    using var app = new ShowcaseApp();
    app.Run();
}
