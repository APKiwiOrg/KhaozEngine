namespace KhaozEngine.Probes.WindowSystem;

/// <summary>The window host and the GPU route an open window was found on.</summary>
readonly record struct WindowRoute(string Host, string Route)
{
    /// <summary>The host an explicit KE_WINDOW_PROVIDER value asks for, or null for any other value.</summary>
    internal static string? RequestedHost(string? provider) => provider switch
    {
        "silk" => "silk",
        "native" => "sdl",
        _ => null,
    };

    /// <summary>Whether the window is on the requested host and on the route that host gives the provider.</summary>
    internal bool Serves(string? requested, bool candidate) =>
        Host == requested && Route == (candidate && Host == "sdl" ? "platform-window" : "borrowed-handles");
}
