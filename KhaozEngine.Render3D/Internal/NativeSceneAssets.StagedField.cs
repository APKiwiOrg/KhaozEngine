using System;
using KhaozEngine.Gpu;

namespace KhaozEngine.Render3D.Internal;

internal sealed partial class NativeSceneAssets
{
    /// <summary>One field of the frame. Its recorded version stays loaded until a view has recorded a newer one.</summary>
    abstract class StagedField(NativeRendererHandle renderer)
    {
        readonly record struct Version(ulong Key, ulong Token);

        Version _recorded, _prepared;

        protected NativeRendererHandle Renderer { get; } = renderer;

        /// <summary>Whether the frame needs a version that is not loaded, so <see cref="Load"/> has to follow.</summary>
        internal bool Misses(ulong key, GpuRetireQueue retire)
        {
            if (key == _prepared.Key) return false;
            var unrecorded = _prepared;
            _prepared = _recorded;
            if (unrecorded.Token != _recorded.Token) Retire(unrecorded.Token, retire);
            return key != _recorded.Key;
        }

        internal void Load(ulong key, ulong token) => _prepared = new(key, token);

        /// <summary>Call after a view that carried the prepared version has recorded.</summary>
        internal void Commit(GpuRetireQueue retire)
        {
            var replaced = _recorded;
            _recorded = _prepared;
            if (replaced.Token != _recorded.Token) Retire(replaced.Token, retire);
        }

        internal bool Read(Span<byte> destination)
        {
            if (_prepared.Token == 0) return false;
            Read(_prepared.Token, destination);
            return true;
        }

        internal void Clear() => _recorded = _prepared = default;

        protected abstract void Unpublish(ulong token);
        protected abstract void Read(ulong token, Span<byte> destination);

        void Retire(ulong token, GpuRetireQueue retire)
        {
            if (token == 0) return;
            Unpublish(token);
            retire.Retire(new AssetRetirement(Renderer, token));
        }
    }
}
