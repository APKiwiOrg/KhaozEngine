using System;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace KhaozEngine.Probes.MetalWindow;

sealed partial class CocoaLayerTrace : IDisposable
{
    const string Library = "cocoa_window_witness";

    internal CocoaLayerTrace() => Start();
    internal void SetFrame(int frame) => MarkFrame(frame);
    internal JsonElement Snapshot() => JsonSerializer.Deserialize<JsonElement>(
        CopyTrace() ?? throw new InvalidOperationException("Could not encode the Metal layer trace."));
    public void Dispose() => Stop();

    [LibraryImport(Library, EntryPoint = "smoke_start_layer_trace")]
    private static partial void Start();

    [LibraryImport(Library, EntryPoint = "smoke_set_trace_frame")]
    private static partial void MarkFrame(int frame);

    [LibraryImport(Library, EntryPoint = "smoke_copy_layer_trace", StringMarshalling = StringMarshalling.Utf8)]
    private static partial string? CopyTrace();

    [LibraryImport(Library, EntryPoint = "smoke_stop_layer_trace")]
    private static partial void Stop();
}
