namespace KhaozEngine.Platform;

/// <summary>Provides best-effort system clipboard access for text and images.</summary>
public static class Clipboard
{
    /// <summary>Registers the preferred window-system text clipboard provider.</summary>
    public static void RegisterTextProvider(System.Func<string?> read, System.Func<string, bool> write)
        => ClipboardInterop.RegisterTextProvider(read, write);

    /// <summary>Removes the current text provider and reverts to the platform fallbacks.</summary>
    public static void ClearTextProvider() => ClipboardInterop.ClearTextProvider();

    /// <summary>Registers a text provider whose owner can remove it while it is current.</summary>
    internal static System.IDisposable RegisterScopedTextProvider(System.Func<string?> read, System.Func<string, bool> write)
        => ClipboardInterop.RegisterTextProvider(read, write);

    /// <summary>
    /// Fully-qualified type name of the consumer's mobile clipboard bridge, used to resolve the
    /// Android/iOS backend by reflection across loaded assemblies. The named type must expose static
    /// <c>bool TryGetClipboardText(out string)</c>, <c>bool TrySetClipboardText(string)</c>, and
    /// <c>bool TrySetClipboardImagePng(byte[])</c> methods (public or non-public). Leave <c>null</c>/empty
    /// (the default) to skip the mobile fallback. Set it once at startup; reassigning clears the
    /// resolution cache so a later value is picked up.
    /// </summary>
    public static string? MobileBridgeTypeName
    {
        get => ClipboardInterop.MobileBridgeTypeName;
        set => ClipboardInterop.MobileBridgeTypeName = value;
    }

    /// <summary>
    /// Returns the clipboard's plain text, or an empty string when the clipboard is empty or no backend
    /// is available.
    /// </summary>
    public static string TryGetClipboardText() => ClipboardInterop.TryGetClipboardText();

    /// <summary>
    /// Sets the clipboard's plain text. Returns <c>false</c> for null/empty input or when no backend
    /// could set it.
    /// </summary>
    public static bool TrySetClipboardText(string text) => ClipboardInterop.TrySetClipboardText(text);

    /// <summary>
    /// Puts a PNG image on the clipboard (macOS and mobile). Windows is not attempted for PNG; use
    /// <see cref="TrySetClipboardImageRgba32"/> there. Returns <c>false</c> for null/empty input or when
    /// no backend could set it.
    /// </summary>
    public static bool TrySetClipboardImagePng(byte[] pngBytes) => ClipboardInterop.TrySetClipboardImagePng(pngBytes);

    /// <summary>
    /// Puts a raw RGBA32 (top-down, 4 bytes/pixel) image on the clipboard as a <c>CF_DIB</c> (Windows
    /// only). Returns <c>false</c> on other platforms or when the dimensions and buffer length disagree.
    /// </summary>
    public static bool TrySetClipboardImageRgba32(int width, int height, byte[] rgbaPixels)
        => ClipboardInterop.TrySetClipboardImageRgba32(width, height, rgbaPixels);
}
