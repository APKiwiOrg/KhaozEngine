using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace KhaozEngine.ShaderBuild;

/// <summary>The targets every program compiles to.</summary>
public enum SlangTarget
{
    Spirv,
    Metal,
    Hlsl,
}

/// <summary>Runs the pinned slangc, one entry point and target per invocation, on LF copies of a manifest folder's Slang sources.</summary>
public sealed class SlangCompiler
{
    private readonly string _slangc;
    private readonly StagedSlangSources _sources;
    private readonly string _workFolderName;
    private readonly string _outputs;
    private readonly TextWriter _diagnostics;
    private readonly SlangStageCache? _cache;
    private int _next;
    private int _compiled;

    /// <summary>Stages every .slang file under the manifest folder into the work folder with CRLF turned into LF.</summary>
    public SlangCompiler(string slangc, string manifestFolder, string workFolder, TextWriter diagnostics)
        : this(slangc, new StagedSlangSources(manifestFolder, workFolder), workFolder, diagnostics, cache: null)
    {
    }

    internal SlangCompiler(string slangc, StagedSlangSources sources, string workFolder, TextWriter diagnostics, SlangStageCache? cache)
    {
        _slangc = slangc;
        _sources = sources;
        _workFolderName = Path.GetFileName(Path.GetFullPath(workFolder));
        _outputs = Path.GetFullPath(Path.Combine(workFolder, "out"));
        _diagnostics = TextWriter.Synchronized(diagnostics);
        _cache = cache;
        Directory.CreateDirectory(_outputs);
    }

    /// <summary>Compiles one entry point for one target, returning the code and its reflection JSON.</summary>
    public SlangOutput Compile(
        string source, string entryPoint, string stage, SlangTarget target, IReadOnlyDictionary<string, string> defines, bool preciseMath)
        => Compile(source, entryPoint, stage, target, defines, preciseMath, _diagnostics, validator: null, fragmentTargetDefines: null);

    internal SlangOutput Compile(
        string source, string entryPoint, string stage, SlangTarget target, ManifestVariant variant,
        bool preciseMath, TextWriter diagnostics, string? validator = null)
        => Compile(source, entryPoint, stage, target, variant.Defines, preciseMath, diagnostics, validator,
            stage == "fragment" ? variant.FragmentTargetDefines : null);

    private SlangOutput Compile(
        string source, string entryPoint, string stage, SlangTarget target, IEnumerable<KeyValuePair<string, string>> defines,
        bool preciseMath, TextWriter diagnostics, string? validator,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? fragmentTargetDefines)
    {
        var number = Interlocked.Increment(ref _next);
        var (targetName, extension, profile) = target switch
        {
            SlangTarget.Spirv => ("spirv", ".spv", "spirv_1_3"),
            SlangTarget.Metal => ("metal", ".metal", null),
            _ => ("hlsl", ".hlsl", "sm_5_0"),
        };
        var output = Path.Combine(_outputs, number + extension);
        var reflection = Path.Combine(_outputs, number + ".json");
        source = source.Replace('\\', '/');
        var arguments = new List<string> { source, "-I", _sources.Root, "-target", targetName };
        if (profile is not null)
            arguments.AddRange(["-profile", profile]);
        // slangc 2026.23 emits no float-controls mode for precise, so the Vulkan loader declares it on the unoptimized module.
        if (preciseMath)
            arguments.AddRange(["-fp-mode", "precise", "-O0"]);
        arguments.AddRange(["-matrix-layout-column-major", "-line-directive-mode", "none"]);
        // Visual Studio diagnostics are the file(line,col): error form MSBuild and IDEs recognise.
        arguments.AddRange(["-diagnostic-format", "vs", "-diagnostic-color", "never"]);
        arguments.AddRange(["-entry", entryPoint, "-stage", stage]);
        if (fragmentTargetDefines?.TryGetValue(targetName, out var targetDefines) == true)
            defines = defines.Concat(targetDefines);
        foreach (var define in defines.OrderBy(d => d.Key, StringComparer.Ordinal))
            arguments.AddRange(["-D", $"{define.Key}={define.Value}"]);
        var key = _cache?.Key(arguments, validator is not null);
        if (key is not null && _cache!.Read(key) is { } cached)
        {
            WriteDiagnostics(diagnostics, _sources.ToOriginalDiagnostics(cached.Diagnostics));
            File.WriteAllBytes(output, cached.Code);
            if (validator is not null)
                SpirvValidator.Validate(validator, output);
            return new SlangOutput(output, cached.Code, cached.Reflection);
        }

        arguments.AddRange(["-o", output, "-reflection-json", reflection]);
        var depfile = Path.Combine(_outputs, number + ".d");
        if (key is not null)
            arguments.AddRange(["-depfile", depfile]);

        var text = RunCompiler(arguments, entryPoint, stage, target);
        WriteDiagnostics(diagnostics, _sources.ToOriginalDiagnostics(text));
        var compiled = new SlangOutput(output, File.ReadAllBytes(output), File.ReadAllText(reflection));
        if (validator is not null)
            SpirvValidator.Validate(validator, output);
        Interlocked.Increment(ref _compiled);
        if (key is not null && !NamesWorkFolder(compiled, text))
            _cache!.Write(key, source, depfile, compiled, text);
        return compiled;
    }

    internal StageCounts Counts => new(_compiled, _cache?.ProjectHits ?? 0, _cache?.SharedHits ?? 0);

    // The work folder is the only build-specific path slangc sees, and an entry must read the same for every checkout.
    private bool NamesWorkFolder(SlangOutput output, string diagnostics) =>
        diagnostics.Contains(_workFolderName, StringComparison.Ordinal)
        || output.Reflection.Contains(_workFolderName, StringComparison.Ordinal)
        || output.Code.AsSpan().IndexOf(Encoding.UTF8.GetBytes(_workFolderName)) >= 0;

    private string RunCompiler(List<string> arguments, string entryPoint, string stage, SlangTarget target)
    {
        int exitCode;
        string text;
        try
        {
            var result = ToolProcess.Run(_slangc, arguments, _sources.Root);
            exitCode = result.ExitCode;
            text = _sources.ToRelativeDiagnostics(result.Error + result.Output);
        }
        catch (Win32Exception problem)
        {
            throw new ShaderBuildException(
                ShaderBuildFailure.ToolchainMissing, $"Could not run slangc at {_slangc}: {problem.Message}",
                overrideVariable: SlangcResolver.OverrideVariable, innerException: problem);
        }
        if (exitCode != 0)
            throw new ShaderBuildException(
                ShaderBuildFailure.CompileFailed,
                $"slangc failed compiling {entryPoint} ({stage}) for {target}:\n{_sources.ToOriginalDiagnostics(text).TrimEnd()}")
            { EntryPoint = entryPoint };
        return text;
    }

    private static void WriteDiagnostics(TextWriter diagnostics, string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
            diagnostics.WriteLine(text.TrimEnd());
    }
}

/// <summary>Where one build's stage requests were answered.</summary>
internal readonly record struct StageCounts(int Compiled, int Project, int Shared);

/// <summary>One slangc compile: the output file, its bytes and the reflection JSON.</summary>
public sealed record SlangOutput(string OutputPath, byte[] Code, string Reflection)
{
    /// <summary>The output as text with LF line endings, for the MSL and HLSL targets.</summary>
    public string Text => Encoding.UTF8.GetString(Code).Replace("\r\n", "\n");
}
