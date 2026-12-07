using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using KhaozEngine.Gpu.Internal;

namespace KhaozEngine.Gpu.Vulkan.Internal
{
    /// <summary>Shares Vulkan shader modules by their effective SPIR-V bytes for the life of the device.</summary>
    internal sealed class VulkanShaderModuleCache
    {
        readonly IVulkanShaderApi _api;
        readonly object _gate = new();
        readonly Dictionary<string, ulong> _byHash = new(StringComparer.Ordinal);

        int _requests;

        /// <param name="api">The native shader seam. Held here and NOT handed to a shader set, so a
        /// <see cref="VulkanShaderSet"/> carries handles and no way to create another module.</param>
        internal VulkanShaderModuleCache(IVulkanShaderApi api)
        {
            ArgumentNullException.ThrowIfNull(api);
            _api = api;
        }

        /// <summary>How many distinct SPIR-V modules have a handle. The observable half of the dedup claim: a run
        /// that creates the eleven fullscreen post programs leaves this counting ONE vertex module.</summary>
        internal int DistinctModuleCount
        {
            get { lock (_gate) return _byHash.Count; }
        }

        /// <summary>How many stages have asked, distinct or not. With <see cref="DistinctModuleCount"/> this is
        /// the hit rate, which is what the teardown diagnostic reports and what the dedup test asserts on.
        /// </summary>
        internal int RequestCount
        {
            get { lock (_gate) return _requests; }
        }

        /// <summary>
        /// The shared <c>VkShaderModule</c> for one SPIR-V module: the existing handle when these exact bytes have
        /// been seen on this device, and a freshly created one otherwise.
        /// </summary>
        /// <param name="spirv">The module's SPIR-V, as the front end emitted it. Not retained.</param>
        /// <exception cref="ShaderValidationArgumentException">SpirvLengthInvalid identifies an incomplete header or a partial word.</exception>
        internal ulong GetOrCreate(ReadOnlySpan<byte> spirv)
        {
            SpirvValidation.RequireLength(spirv.Length);

            string key = Convert.ToHexStringLower(SHA256.HashData(spirv));

            lock (_gate)
            {
                _requests++;

                if (_byHash.TryGetValue(key, out ulong existing)) return existing;

                // INSIDE THE LOCK. Two threads that both missed would both create, and the loser's handle would
                // leak until vkDestroyDevice collected it.
                ulong created = _api.CreateShaderModule(spirv);
                _byHash[key] = created;
                return created;
            }
        }

        /// <summary>
        /// Destroy every shared module. Called ONCE, from the device's teardown window. Returns how many were
        /// destroyed, which is <see cref="DistinctModuleCount"/> before the call.
        /// </summary>
        internal int DestroyAll(VulkanCloseSequence? close = null)
        {
            lock (_gate)
            {
                int destroyed = 0;
                foreach (ulong handle in _byHash.Values)
                    if (VulkanCloseSequence.Release(close, "vkDestroyShaderModule", _api.DestroyShaderModule, handle)) destroyed++;
                _byHash.Clear();
                return destroyed;
            }
        }

        /// <summary>The line a teardown diagnostic quotes, with the hit rate that makes the dedup observable
        /// rather than asserted.</summary>
        internal string Describe()
        {
            lock (_gate)
            {
                return _requests.ToString(CultureInfo.InvariantCulture)
                    + " shader stages shared "
                    + _byHash.Count.ToString(CultureInfo.InvariantCulture)
                    + " VkShaderModules";
            }
        }
    }
}
