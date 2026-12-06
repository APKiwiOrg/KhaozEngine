using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KhaozEngine.Gpu.D3D11.Internal
{
    /// <summary>One entry of a compiled shader's input signature: an HLSL semantic name and its index, which is
    /// how <c>TEXCOORD3</c> is spelled once FXC has reflected it apart.</summary>
    internal readonly struct D3D11ShaderInputSemantic : IEquatable<D3D11ShaderInputSemantic>
    {
        /// <summary>The semantic name, upper case as FXC reports it (<c>TEXCOORD</c>, <c>SV_VertexID</c>).
        /// </summary>
        internal string Name { get; }

        /// <summary>The semantic index within <see cref="Name"/>.</summary>
        internal uint Index { get; }

        internal D3D11ShaderInputSemantic(string name, uint index)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Index = index;
        }

        public bool Equals(D3D11ShaderInputSemantic other)
            => Index == other.Index && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);
        public override bool Equals(object? obj) => obj is D3D11ShaderInputSemantic o && Equals(o);
        public override int GetHashCode()
            => HashCode.Combine(Name.ToUpperInvariant(), Index);
        public override string ToString() => Name + Index.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Rejects gaps in user vertex semantics that FXC and WARP can miscompile.</summary>
    internal static class D3D11ShaderSignature
    {
        /// <summary>The semantic SPIRV-Cross emits for a user vertex input.</summary>
        internal const string UserSemantic = "TEXCOORD";

        /// <summary>
        /// Throw when <paramref name="signature"/> has a holed <see cref="UserSemantic"/> sequence.
        /// ShaderValidationException carries Label, Semantic, FirstMissingIndex when present, and RepairSourcePaths.
        /// A signature with no user inputs at all is legal and passes: the fullscreen passes declare none.
        /// </summary>
        /// <exception cref="ShaderValidationException">The indices are not exactly 0 to n-1.
        /// Reason is D3D11UserSemanticHole.</exception>
        internal static void RequireContiguousUserSemantics(
            IReadOnlyList<D3D11ShaderInputSemantic> signature, string label)
        {
            ArgumentNullException.ThrowIfNull(signature);
            string? problem = DescribeHole(signature);
            if (problem is null) return;

            throw new ShaderValidationException(ShaderValidationRefusal.D3D11UserSemanticHole,
                $"{label}: the compiled vertex input signature is {problem}. FXC and WARP can miscompile gaps. "
                + "Use live reads to keep intermediate inputs in the signature, as in Shaders/shadow/cascade.slang "
                + "and Shaders/ground/splat.slang. Keep the engine vertex layout aligned with the mesh streams.")
            {
                Label = label,
                Semantic = UserSemantic,
                FirstMissingIndex = FirstMissingIndex(signature),
                RepairSourcePaths = Array.AsReadOnly(new[] { "Shaders/shadow/cascade.slang", "Shaders/ground/splat.slang" }),
            };
        }

        /// <summary>
        /// What is wrong with <paramref name="signature"/>, as a phrase for a message, or null when it is clean.
        /// Separate from the throw so a test can assert the DIAGNOSIS rather than the fact that something threw.
        /// </summary>
        internal static string? DescribeHole(IReadOnlyList<D3D11ShaderInputSemantic> signature)
        {
            ArgumentNullException.ThrowIfNull(signature);

            var indices = new List<uint>();
            foreach (D3D11ShaderInputSemantic entry in signature)
            {
                // System-value inputs (SV_VertexID, SV_InstanceID) have their own space and never participate.
                if (string.Equals(entry.Name, UserSemantic, StringComparison.OrdinalIgnoreCase))
                    indices.Add(entry.Index);
            }
            if (indices.Count == 0) return null;

            indices.Sort();
            var duplicates = indices.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
            if (duplicates.Length != 0)
            {
                return $"has a REPEATED {UserSemantic} index ({Join(duplicates)}), which Direct3D rejects as an "
                    + $"input signature, so the emitted HLSL is malformed rather than merely holed. Found "
                    + $"[{Join(indices)}]";
            }

            for (int i = 0; i < indices.Count; i++)
            {
                if (indices[i] == (uint)i) continue;
                return $"HOLED: it runs [{Join(indices)}] where a contiguous sequence from 0 would be "
                    + $"[{Join(Enumerable.Range(0, indices.Count).Select(n => (uint)n))}]. The first missing "
                    + $"index is {i.ToString(CultureInfo.InvariantCulture)}";
            }
            return null;
        }

        static int? FirstMissingIndex(IReadOnlyList<D3D11ShaderInputSemantic> signature)
        {
            var indices = signature.Where(entry => string.Equals(entry.Name, UserSemantic, StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.Index).OrderBy(index => index).ToArray();
            if (indices.Distinct().Count() != indices.Length) return null;
            for (int i = 0; i < indices.Length; i++)
                if (indices[i] != (uint)i) return i;
            return null;
        }

        static string Join(IEnumerable<uint> indices)
            => string.Join(", ", indices.Select(i => UserSemantic + i.ToString(CultureInfo.InvariantCulture)));
    }
}
