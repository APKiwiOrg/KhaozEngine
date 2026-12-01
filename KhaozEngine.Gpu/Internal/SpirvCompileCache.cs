using System;
using System.Collections.Concurrent;
using System.Threading;

namespace KhaozEngine.Gpu.Internal
{
    /// <summary>Shares device-independent SPIR-V for runtime GLSL requests across the process.</summary>
    internal sealed class SpirvCompileCache
    {
        /// <summary>How many distinct modules the cache will hold. Above every engine-owned run by a wide margin,
        /// and low enough that a consumer generating sources cannot grow the process without bound.</summary>
        internal const int DefaultCapacity = 512;

        /// <summary>The environment variable that switches the memo off for a whole process.</summary>
        internal const string DisableVariable = "KE_SPIRV_CACHE";

        /// <summary>
        /// The one every caller uses. Its enabled state is read from the environment at first touch, which is the
        /// only time reading it can be free of an ordering question.
        /// </summary>
        internal static SpirvCompileCache Shared => ProcessMemo.Value;
        static class ProcessMemo
        {
            internal static readonly SpirvCompileCache Value =
                new(IsEnabled(Environment.GetEnvironmentVariable(DisableVariable)), DefaultCapacity);
        }

        readonly ConcurrentDictionary<CacheKey, byte[]> _modules = new();
        readonly bool _enabled;
        readonly int _capacity;

        long _compiles;
        long _hits;

        /// <param name="enabled">False makes every call compile, which is what the kill switch buys.</param>
        /// <param name="capacity">How many distinct modules to hold before the cache stops inserting.</param>
        internal SpirvCompileCache(bool enabled, int capacity)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(capacity);
            _enabled = enabled;
            _capacity = capacity;
        }

        /// <summary>
        /// Whether a raw <see cref="DisableVariable"/> value asks for the memo. Blank or unset means yes, because
        /// the memo is the default, and the disable words are the same set <see cref="GpuDiskCache"/> takes so a
        /// reader who knows one knows the other.
        /// </summary>
        internal static bool IsEnabled(string? envValue)
        {
            if (string.IsNullOrWhiteSpace(envValue)) return true;
            return envValue.Trim().ToLowerInvariant() switch
            {
                "off" or "0" or "false" or "no" or "none" => false,
                _ => true,
            };
        }

        /// <summary>Whether runtime GLSL requests reuse modules in this memo.</summary>
        internal bool Enabled => _enabled;

        /// <summary>Counts runtime GLSL requests that reached the compiler, including requests with memoization disabled.</summary>
        internal long CompileCount => Interlocked.Read(ref _compiles);

        /// <summary>Counts runtime GLSL requests served by the memo.</summary>
        internal long HitCount => Interlocked.Read(ref _hits);

        /// <summary>How many distinct modules are held right now, which is what <see cref="DefaultCapacity"/>
        /// bounds.</summary>
        internal int Count => _modules.Count;

        /// <summary>
        /// The SPIR-V for one source under one option set: the bytes this exact triple produced earlier in the
        /// process, or a fresh compile when it has not been seen.
        /// </summary>
        /// <param name="optionsIdentity">A stable one-line rendering of the compile options the
        /// <paramref name="compile"/> callback will use, so two callers with different options cannot collide.
        /// </param>
        /// <param name="stage">Which stage the source is compiled as. Part of the key, since one source string
        /// compiled as two stages is two modules.</param>
        /// <param name="glsl">The shader source.</param>
        /// <param name="compile">Produces the module. Called on a miss, and on every call when the cache is off or
        /// full. Its exception is never cached, so a source that failed to compile fails the same way next time.
        /// </param>
        internal byte[] GetOrCompile(
            string optionsIdentity, GpuShaderStages stage, string glsl, Func<byte[]> compile)
        {
            ArgumentNullException.ThrowIfNull(optionsIdentity);
            ArgumentNullException.ThrowIfNull(glsl);
            ArgumentNullException.ThrowIfNull(compile);

            if (!_enabled) return Compiled(compile);

            var key = new CacheKey(optionsIdentity, stage, glsl);
            if (_modules.TryGetValue(key, out byte[]? hit))
            {
                Interlocked.Increment(ref _hits);
                return (byte[])hit.Clone();
            }

            byte[] compiled = Compiled(compile);

            // NOT INSIDE A LOCK, unlike VulkanShaderModuleCache, and for the reason that one needs one: there a
            // duplicate creation LEAKS a native handle for the device's life, and here a duplicate compile
            // produces a managed array the loser drops on the floor. Two threads that both miss both compile, both
            // answer correctly, and one of the two entries is discarded by TryAdd.
            if (_modules.Count < _capacity) _modules.TryAdd(key, compiled);

            return (byte[])compiled.Clone();
        }

        byte[] Compiled(Func<byte[]> compile)
        {
            Interlocked.Increment(ref _compiles);
            return compile();
        }

        /// <summary>The triple that identifies a module. Ordinal string comparison, which is what the default
        /// <see cref="string"/> equality on a record struct already gives.</summary>
        readonly record struct CacheKey(string OptionsIdentity, GpuShaderStages Stage, string Glsl);
    }
}
