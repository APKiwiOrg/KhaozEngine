using System;
using System.Collections.Generic;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>One bundled Metal stage and its native entry point.</summary>
    internal readonly record struct MetalMslStage(MetalShaderStage Stage, string EntryPointName, string Msl);

    /// <summary>Bundled Metal stages and their device-free binding table.</summary>
    internal sealed class MetalMslProgram
    {
        readonly MetalMslStage[] _stages;

        internal MetalMslProgram(MetalMslStage[] stages, MetalShaderIndexTable table)
        {
            ArgumentNullException.ThrowIfNull(stages);
            ArgumentNullException.ThrowIfNull(table);

            _stages = stages;
            Table = table;
        }

        /// <summary>Every stage of the program, in the order the emission produced them.</summary>
        internal IReadOnlyList<MetalMslStage> Stages => _stages;

        /// <summary>Where the engine authored each declared element, and which stages bind it (M-B1,
        /// 2.2b, #693).</summary>
        internal MetalShaderIndexTable Table { get; }

        /// <summary>The one stage of a compute program, or the named stage of a graphics pair.</summary>
        /// <exception cref="ShaderValidationException">The program has no such stage, which a caller asking for
        /// one it did not compile would hit.</exception>
        internal MetalMslStage StageOf(MetalShaderStage stage)
        {
            foreach (MetalMslStage candidate in _stages)
                if (candidate.Stage == stage) return candidate;

            throw new ShaderValidationException(ShaderValidationRefusal.MetalProgramStageMissing,
                $"this Metal program has no {stage.ToString().ToLowerInvariant()} stage, so there is no library "
                + "function to create from it.")
            {
                Stage = stage.ToGpu(),
            };
        }
    }
}
