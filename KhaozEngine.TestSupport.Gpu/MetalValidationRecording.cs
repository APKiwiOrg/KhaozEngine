using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Tests.Gpu;

internal sealed class MetalValidationRecording(string path, JsonSerializerOptions json) : ILogSink
{
    const string Category = "MetalValidationLogHost";
    static readonly ILogger ValidationLog = Log.Get(Category);

    readonly TextWriter _writer = TextWriter.Synchronized(new StreamWriter(path) { AutoFlush = true });
    readonly ConcurrentDictionary<string, byte> _recorded = new();

    internal string? Record<T>(string purpose, T facts)
    {
        string id = Guid.NewGuid().ToString("N");
        string message = JsonSerializer.Serialize(new Evidence<T>(id, purpose, facts), json);
        ValidationLog.Info(message);
        Log.Flush();
        return _recorded.TryRemove(message, out _) ? id : null;
    }

    public void Emit(in LogEntry entry)
    {
        if (!entry.Category.StartsWith("Metal", StringComparison.Ordinal)) return;

        try
        {
            _writer.WriteLine(JsonSerializer.Serialize(new Entry(entry.Category, entry.Level.ToString(), entry.Message), json));
            if (entry.Category == Category && entry.Message.StartsWith('{'))
                _recorded.TryAdd(entry.Message, 0);
        }
        catch (Exception)
        {
            // An unwritten event cannot acknowledge receipt, even if another diagnostic sink received it.
        }
    }

    public void Flush() { }

    public void Dispose()
    {
        try { _writer.Dispose(); }
        catch (IOException) { }
    }

    sealed record Entry(string Category, string Level, string Message);
    sealed record Evidence<T>(string Id, string Purpose, T Data);
}
