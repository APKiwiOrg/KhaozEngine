using System;
using System.Collections.Generic;
using System.Linq;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Tests.Gpu;

/// <summary>Records this flow's log entries and passes them on to the manager that was active before it.</summary>
internal sealed class LogCapture : IDisposable
{
    readonly InMemorySink _sink = new();
    readonly LogManager _manager;
    readonly IDisposable _scope;

    internal LogCapture()
    {
        var options = new LoggerOptions { Synchronous = true, MinimumLevel = LogLevel.Info };
        options.Sinks.Add(_sink);
        if (Log.Manager is { } outer) options.Sinks.Add(new ForwardingSink(outer));
        _manager = new LogManager(options);
        _scope = Log.Use(_manager);
    }

    internal IReadOnlyList<LogEntry> Entries => _sink.Entries;

    internal int Count(LogLevel level, string? category = null)
        => Entries.Count(entry => entry.Level == level && (category is null || entry.Category == category));

    public void Dispose()
    {
        _scope.Dispose();
        _manager.Dispose();
    }

    sealed class ForwardingSink(LogManager outer) : ILogSink
    {
        public void Emit(in LogEntry entry)
            => outer.GetLogger(entry.Category).Log(entry.Level, entry.Message, entry.Exception);

        public void Flush() => outer.Flush();

        public void Dispose() { }
    }
}
