using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Threading;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Tests.Gpu;

internal sealed class MetalValidationRecording(TextWriter writer, JsonSerializerOptions json) : ILogSink
{
    const string Category = "MetalValidationLogHost";
    static readonly ILogger ValidationLog = Log.Get(Category);

    /// <summary>What the log sources of the Objective-C and the C++ Metal backend start with.</summary>
    internal static readonly string[] CategoryPrefixes = ["Metal", "CppMetal"];

    readonly object _gate = new();
    readonly ConcurrentDictionary<string, byte> _recorded = new();
    bool _closed;
    bool _writeFailed;

    internal MetalValidationRecording(string path, JsonSerializerOptions json)
        : this(new StreamWriter(path) { AutoFlush = true }, json) { }

    internal string? Record<T>(string purpose, T facts)
    {
        string id = Guid.NewGuid().ToString("N");
        string message = JsonSerializer.Serialize(new Evidence<T>(id, purpose, facts), json);
        ValidationLog.Info(message);
        Log.Flush();
        return _recorded.TryRemove(message, out _) && !Volatile.Read(ref _writeFailed) ? id : null;
    }

    public void Emit(in LogEntry entry)
    {
        string category = entry.Category;
        if (!Array.Exists(CategoryPrefixes, prefix => category.StartsWith(prefix, StringComparison.Ordinal))) return;

        lock (_gate)
        {
            if (_closed) return;
            try
            {
                writer.WriteLine(JsonSerializer.Serialize(new Entry(entry.Category, entry.Level.ToString(), entry.Message), json));
                if (entry.Category == Category && entry.Message.StartsWith('{'))
                    _recorded.TryAdd(entry.Message, 0);
            }
            catch (Exception)
            {
                Volatile.Write(ref _writeFailed, true);
            }
        }
    }

    public void Flush()
    {
        lock (_gate)
        {
            if (_closed) return;
            try { writer.Flush(); }
            catch (Exception) { Volatile.Write(ref _writeFailed, true); }
        }
    }

    internal void Complete(string path, string? validationEvent)
    {
        Log.Flush();
        bool failed;
        lock (_gate)
        {
            failed = _closed;
            Close();
            failed |= _writeFailed;
        }
        try { File.WriteAllText(path, JsonSerializer.Serialize(new RecordingStatus(validationEvent, failed), json)); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        lock (_gate) Close();
    }

    void Close()
    {
        if (_closed) return;
        _closed = true;
        try { writer.Dispose(); }
        catch (Exception) { Volatile.Write(ref _writeFailed, true); }
    }

    sealed record Entry(string Category, string Level, string Message);
    sealed record Evidence<T>(string Id, string Purpose, T Data);
    sealed record RecordingStatus(string? ValidationEvent, bool WriteFailed);
}
