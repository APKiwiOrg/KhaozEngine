using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>Compiles bundled MSL and resolves its entry points on the Metal device.</summary>
    internal sealed class MetalShaderCompiler
    {
        readonly MTLDevice _device;
        readonly IDeviceLiveness _liveness;
        readonly MetalIndexTableCache _tables;
        readonly GpuEffectiveDiagnosticConfiguration? _effective;

        internal MetalShaderCompiler(MTLDevice device, IDeviceLiveness liveness, MetalIndexTableCache tables,
            GpuEffectiveDiagnosticConfiguration? effective = null)
        {
            _device = device;
            _liveness = liveness ?? throw new ArgumentNullException(nameof(liveness));
            _tables = tables ?? throw new ArgumentNullException(nameof(tables));
            _effective = effective;
        }

        /// <summary>Compile a compiled program's bundled MSL, with its index table from the bundled bindings.</summary>
        [SupportedOSPlatform("macos")]
        internal MetalShaderSet CreateShaderSet(GpuShaderProgram program)
        {
            MetalMslProgram msl = MetalBundledProgram.Msl(program);
            MetalCompiledStage[] stages = CompileOnMacOs(msl, MetalBundledProgram.Options(program), program.Id);
            return MetalBundledProgram.ShaderSet(_liveness, stages, _tables.Canonical(msl.Table), program, _effective);
        }

        /// <summary>Compile bundled MSL and retain the kernel's exact argument table and workgroup dimensions.</summary>
        [SupportedOSPlatform("macos")]
        internal MetalComputeShader CreateComputeShader(GpuComputeProgram program)
        {
            MetalMslProgram msl = MetalBundledProgram.Msl(program);
            MetalCompiledStage stage = CompileOnMacOs(msl, MetalBundledProgram.Options(program), bundleProgramId: program.Id)[0];
            try
            {
                return MetalBundledProgram.ComputeShader(_liveness, stage, _tables.Canonical(msl.Table), program, _effective);
            }
            catch
            {
                using ObjCAutoreleasePool pool = ObjCAutoreleasePool.Enter();
                stage.Function.Release();
                stage.Library.Release();
                throw;
            }
        }

        /// <summary>Compile each stage and resolve its entry point, releasing completed stages if a later stage fails.</summary>
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal MetalCompiledStage[] CompileOnMacOs(MetalMslProgram program, GpuShaderCompileOptions options,
            string bundleProgramId)
        {
            using ObjCAutoreleasePool pool = ObjCAutoreleasePool.Enter();

            var compiled = new List<MetalCompiledStage>(program.Stages.Count);
            try
            {
                foreach (MetalMslStage stage in program.Stages)
                {
                    MTLCompileOptions nativeOptions = NewPinnedOptions(stage.Stage, options);
                    try { compiled.Add(CompileStage(stage, nativeOptions, bundleProgramId)); }
                    finally { nativeOptions.Release(); }
                }

                return compiled.ToArray();
            }
            catch
            {
                foreach (MetalCompiledStage stage in compiled)
                {
                    stage.Function.Release();
                    stage.Library.Release();
                }
                throw;
            }
        }

        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        MetalCompiledStage CompileStage(MetalMslStage stage, MTLCompileOptions options, string bundleProgramId)
        {
            string where = stage.Stage.ToString().ToLowerInvariant() + " stage '" + stage.EntryPointName + "'";

            bool? fastMathEnabled = stage.Stage == MetalShaderStage.Compute
                ? options.GetFastMathEnabled() : null;
            MTLLibrary library = MTLLibrary.NewWithSource(
                _device, NSString.FromManaged(stage.Msl), options, out NSError error);

            if (library.IsNull)
            {
                string? diagnostic = error.IsNull ? null : error.LocalizedDescription();
                throw new ShaderValidationException(ShaderValidationRefusal.MetalLibraryRejected,
                    "the native Metal device rejected the emitted MSL for the " + where + ": "
                    + (error.IsNull ? "-newLibraryWithSource:options:error: answered nil and wrote no NSError, "
                        + "which means the failure is not a compile error at all." : diagnostic)
                    + $" The diagnostic refers to the MSL bundled for '{bundleProgramId}'.")
                {
                    Label = bundleProgramId,
                    Stage = stage.Stage.ToGpu(),
                    EntryPoint = stage.EntryPointName,
                    Diagnostic = diagnostic,
                    NativeDiagnosticMissing = error.IsNull,
                    SourceOrigin = "bundled MSL",
                };
            }

            try
            {
                MTLFunction function = library.NewFunction(NSString.FromManaged(stage.EntryPointName));
                if (function.IsNull)
                {
                    throw new ShaderValidationException(ShaderValidationRefusal.MetalLibraryFunctionMissing,
                        "The MSL for the " + where + " compiled, but the library carries no function of that name.")
                    {
                        Label = bundleProgramId,
                        Stage = stage.Stage.ToGpu(),
                        EntryPoint = stage.EntryPointName,
                        Policy = "M-S5",
                    };
                }

                return new MetalCompiledStage(stage.Stage, library, function) { NativeFastMathEnabled = fastMathEnabled };
            }
            catch
            {
                library.Release();
                throw;
            }
        }

        // The pin, applied. Written every time rather than cached on the device, because MTLCompileOptions is
        // mutable and a shared instance is a shared mutable object on a path M-W8 says is free-threaded.
        [SupportedOSPlatform("macos")]
        [MethodImpl(MethodImplOptions.NoInlining)]
        static MTLCompileOptions NewPinnedOptions(MetalShaderStage stage, GpuShaderCompileOptions compileOptions)
        {
            MTLCompileOptions options = MTLCompileOptions.New();
            MetalShaderNativeValidation.RequireClassAvailable(!options.IsNull, "MTLCompileOptions", shader: true);

            options.SetLanguageVersion(MslCompilePin.LanguageVersion);
            options.SetFastMathEnabled(MslCompilePin.FastMathEnabledFor(stage, compileOptions));
            options.SetPreserveInvariance(MslCompilePin.PreserveInvariance);
            return options;
        }
    }
}
