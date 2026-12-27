using System;
using System.Collections.Generic;
using KhaozEngine.Diagnostics;

namespace KhaozEngine.Tests.Gpu
{
    /// <summary>An <see cref="ILogger"/> that keeps what it was told, by level.</summary>
    internal sealed class RecordingLogger : ILogger
    {
        internal List<string> Infos { get; } = new();
        internal List<string> Warns { get; } = new();
        internal List<string> Errors { get; } = new();

        public string Category => "test";

        public bool IsEnabled(LogLevel level) => true;

        public void Log(LogLevel level, string message, Exception? exception = null)
        {
            switch (level)
            {
                case LogLevel.Info: Infos.Add(message); break;
                case LogLevel.Warn: Warns.Add(message); break;
                case LogLevel.Error: case LogLevel.Fatal: Errors.Add(message); break;
                default: break;
            }
        }

        public void Trace(string message, Exception? exception = null) => Log(LogLevel.Trace, message, exception);
        public void Debug(string message, Exception? exception = null) => Log(LogLevel.Debug, message, exception);
        public void Info(string message, Exception? exception = null) => Log(LogLevel.Info, message, exception);
        public void Warn(string message, Exception? exception = null) => Log(LogLevel.Warn, message, exception);
        public void Error(string message, Exception? exception = null) => Log(LogLevel.Error, message, exception);
        public void Fatal(string message, Exception? exception = null) => Log(LogLevel.Fatal, message, exception);
    }
}
