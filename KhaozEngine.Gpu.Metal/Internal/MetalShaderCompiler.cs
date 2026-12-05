using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using KhaozEngine.Gpu;
using KhaozEngine.Gpu.Internal;
using KhaozEngine.Gpu.Metal.Internal.ObjC;

namespace KhaozEngine.Gpu.Metal.Internal
{
    /// <summary>
    /// THE DEVICE-FACING HALF OF THE SHADER PATH: turns the MSL <see cref="MetalShaderBuild"/> emits into the
    /// <c>MTLLibrary</c> and <c>MTLFunction</c> objects a pipeline is created from. One per device, built by the
    /// resource factory.
    ///
    /// <para>
    /// EVERYTHING INTERESTING HAPPENED BEFORE THIS TYPE RUNS, which is the shape section 12 designed for. The
    /// front end, the cross-compile, the entry-point read and the whole binding-table join are device-free and
    /// tested on the free Linux leg over every shipped program. What is left here is one
    /// <c>newLibraryWithSource:options:error:</c> per stage and one <c>newFunctionWithName:</c> per entry point,
    /// and that is genuinely all of it.
    /// </para>
    /// <para>
    /// A FAILED COMPILE CARRIES METAL'S OWN DIAGNOSTIC. <c>newLibraryWithSource:</c> answers nil and writes an
    /// <c>NSError</c> whose localized description is carried in ShaderValidationException.Diagnostic, with
    /// Reason = MetalLibraryRejected, Stage, EntryPoint, SourceOrigin and NativeDiagnosticMissing.
    /// Without that a broken shader is an unexplained nil, and the MSL that failed is not something the caller
    /// wrote: it is SPIRV-Cross output, so "which line" is the only way anyone works backwards to the GLSL.
    /// </para>
    /// <para>
    /// AND A NIL FUNCTION IS A SEPARATE FAILURE FROM A NIL LIBRARY, deliberately. A library that compiled but
    /// carries no function of the emitted name means the name read out of the MSL and the name Metal saw
    /// disagree, which is M-S5's whole subject. Reason is MetalLibraryFunctionMissing, with Stage, EntryPoint
    /// and Policy, rather than the compile refusal MetalLibraryRejected.
    /// </para>
    /// <para>
    /// EVERY BODY OPENS AN AUTORELEASE POOL (M-N5). The <c>NSString</c>s this creates are autoreleased, the
    /// <c>NSError</c> Metal writes is autoreleased, and the class lookups underneath return autoreleased objects.
    /// <c>MetalAutoreleaseArchitectureTests</c> walks the IL rather than trusting this paragraph.
    /// </para>
    /// <para>
    /// THE EMISSION CACHE IS READ ONCE, HERE, for the reason <c>D3D11ShaderCompiler</c> gives for its two levers:
    /// where the cache lives is a property of a SESSION, so re-reading the variable per shader would let it change
    /// halfway through a load and leave a device holding programs loaded two different ways. Reading it once also
    /// gives a diagnostic line one honest place to come from.
    /// </para>
    /// </summary>
    internal sealed class MetalShaderCompiler
    {
        readonly MTLDevice _device;
        readonly IDeviceLiveness _liveness;
        readonly MetalIndexTableCache _tables;
        readonly MetalMslCache? _cache;
        readonly SpirvCompileCache? _memo;
        readonly GpuEffectiveDiagnosticConfiguration? _effective;

        /// <summary>Builds the compiler for a device, reading the emission cache's location off the live
        /// environment.</summary>
        /// <param name="device">The device to compile on.</param>
        /// <param name="liveness">The device's identity token, handed to every shader set this makes.</param>
        /// <param name="tables">The device's index-table cache. THIS is the one site that deduplicates
        /// (row 10), because the table is a property of the emission and this is where an emission becomes a
        /// shader set: a table canonicalised any later would already have been handed out twice.</param>
        internal MetalShaderCompiler(MTLDevice device, IDeviceLiveness liveness, MetalIndexTableCache tables)
            : this(device, liveness, tables, MetalMslCache.FromEnvironment())
        {
        }

        /// <summary>The explicit form, for a test that wants a known cache rather than whatever the machine's
        /// environment says.</summary>
        /// <param name="device">The device to compile on.</param>
        /// <param name="liveness">The device's identity token.</param>
        /// <param name="tables">The device's index-table cache.</param>
        /// <param name="memo">An explicit device frontend memo.</param>
        /// <param name="effective">The full actual explicit device configuration.</param>
        /// <param name="cache">The emission cache, or null to emit unconditionally.</param>
        internal MetalShaderCompiler(MTLDevice device, IDeviceLiveness liveness, MetalIndexTableCache tables,
            MetalMslCache? cache, SpirvCompileCache? memo = null, GpuEffectiveDiagnosticConfiguration? effective = null)
        {
            _memo = memo; _effective = effective;
            ArgumentNullException.ThrowIfNull(liveness);
            ArgumentNullException.ThrowIfNull(tables);

            _device = device;
            _liveness = liveness;
            _tables = tables;
            _cache = cache;
        }

        /// <summary>The emission cache in use, or null when it is off or the platform reports no cache
        /// location.</summary>
        internal MetalMslCache? Cache => _cache;

        /// <summary>Emit a GLSL 450 vertex and fragment pair to MSL and compile both stages.</summary>
        /// <exception cref="ShaderValidationException">A source failed to compile to SPIR-V, the pair failed to
        /// cross-compile, its emission could not be read, or Metal rejected the emitted MSL.</exception>
        [SupportedOSPlatform("macos")]
        internal MetalShaderSet CreateShaderSet(string vertexGlsl, string fragmentGlsl, GpuShaderCompileOptions options = default)
        {
            MetalMslProgram program = MetalShaderBuild.Pair(vertexGlsl, fragmentGlsl, _cache, memo: _memo, options: options);

            // THE TABLE IS CANONICALISED AFTER THE COMPILE RATHER THAN BEFORE IT, so a program Metal rejects
            // leaves nothing in the cache. The cache is never evicted, so an entry made for a shader set that was
            // never handed out would sit there for the device's life. A table rebuilt from the DISK cache arrives
            // here through this same call, so it deduplicates exactly as a freshly emitted one does (M-R9).
            var evidence = new[] { MetalShaderEvidence.Capture(program.StageOf(MetalShaderStage.Vertex), vertexGlsl, _effective, options),
                MetalShaderEvidence.Capture(program.StageOf(MetalShaderStage.Fragment), fragmentGlsl, _effective) };
            return new MetalShaderSet(_liveness, CompileOnMacOs(program, options), _tables.Canonical(program.Table), evidence);
        }

        /// <summary>Compile a compiled program's bundled MSL, with its index table from the bundled bindings.</summary>
        [SupportedOSPlatform("macos")]
        internal MetalShaderSet CreateShaderSet(GpuShaderProgram program)
        {
            MetalMslProgram msl = MetalBundledProgram.Msl(program);
            MetalCompiledStage[] stages = CompileOnMacOs(msl, MetalBundledProgram.Options(program), program.Id);
            return MetalBundledProgram.ShaderSet(_liveness, stages, _tables.Canonical(msl.Table), program, _effective);
        }

        /// <summary>Emit a GLSL 450 compute source to MSL and compile it.</summary>
        /// <exception cref="ShaderValidationException">The source failed to compile to SPIR-V, failed to
        /// cross-compile, declares no resolvable workgroup size, its emission could not be read, or Metal
        /// rejected the emitted MSL.</exception>
        [SupportedOSPlatform("macos")]
        internal MetalComputeShader CreateComputeShader(string computeGlsl, GpuShaderCompileOptions options = default)
        {
            (MetalMslProgram program, uint x, uint y, uint z) = MetalShaderBuild.Compute(computeGlsl, _cache, memo: _memo, options: options);
            var evidence = MetalShaderEvidence.Capture(program.StageOf(MetalShaderStage.Compute), computeGlsl, _effective, options);
            MetalCompiledStage[] stages = CompileOnMacOs(program, options);
            return new MetalComputeShader(_liveness, stages[0], _tables.Canonical(program.Table), x, y, z, evidence);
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
        internal MetalCompiledStage[] CompileOnMacOs(MetalMslProgram program, GpuShaderCompileOptions options = default,
            string? bundleProgramId = null)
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
        MetalCompiledStage CompileStage(MetalMslStage stage, MTLCompileOptions options, string? bundleProgramId)
        {
            string where = stage.Stage.ToString().ToLowerInvariant() + " stage '" + stage.EntryPointName + "'";

            bool? fastMathEnabled = stage.Stage == MetalShaderStage.Compute && bundleProgramId is not null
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
                    + (bundleProgramId is null
                        ? " The diagnostic refers to SPIRV-Cross output. Use ShaderValidation.ValidatePair to see the emitted MSL."
                        : $" The diagnostic refers to the MSL bundled for '{bundleProgramId}'."))
                {
                    Label = bundleProgramId,
                    Stage = stage.Stage.ToGpu(),
                    EntryPoint = stage.EntryPointName,
                    Diagnostic = diagnostic,
                    NativeDiagnosticMissing = error.IsNull,
                    SourceOrigin = bundleProgramId is null ? "SPIRV-Cross output" : "bundled MSL",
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
