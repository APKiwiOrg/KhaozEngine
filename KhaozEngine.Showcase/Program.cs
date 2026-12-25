using KhaozEngine.Showcase;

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
