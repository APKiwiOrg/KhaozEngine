using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.Loader;
using KhaozEngine.Physics.Jolt;

namespace JoltSpike.Cost;

internal sealed class PinnedFallbackHost : IDisposable
{
    private readonly ArchiveContext _archive;
    private readonly Type _wearer;
    private readonly ConstructorInfo _create;
#if KHAOZ_MANAGED_COST_PROBES
    private readonly Func<int, int>? _phaseSwitch;
#else
    private const Func<int, int>? NoObserver = null;
#endif

    internal PinnedFallbackHost(string revision, bool attribute)
    {
        string directory = Environment.GetEnvironmentVariable("KE_JOLT_FALLBACK_HOST")
            ?? throw new InvalidOperationException("Set KE_JOLT_FALLBACK_HOST to the detached pinned cloth host.");
        _archive = new ArchiveContext(Path.GetFullPath(directory));
        var assembly = _archive.LoadFromAssemblyPath(Path.Combine(_archive.Directory, "KhaozEngine.Render.Tests.dll"));
        _wearer = assembly.GetType("KhaozEngine.Tests.Render3D.PinnedFallbackWearer", throwOnError: true)!;
        if (_wearer.GetField("Revision")?.GetRawConstantValue() as string != revision)
            throw new InvalidDataException("The fallback host revision differs from the frozen cloth recipe.");
        ProbesAvailable = _wearer.GetField("ProbesAvailable")?.GetRawConstantValue() as bool?
            ?? throw new InvalidDataException("The fallback host has no compiled probe mode.");
#if KHAOZ_MANAGED_COST_PROBES
        _phaseSwitch = attribute ? ClothPhaseTrace.SwitchExternal : null;
#endif
        _create = _wearer.GetConstructor([typeof(bool), typeof(bool)])
            ?? throw new InvalidDataException("The fallback host has an incompatible wearer constructor.");
    }

    internal bool ProbesAvailable { get; }

    internal Wearer Create(bool equipped, bool layered, int proxyCount, int vertexCount)
    {
        try
        {
            return new(_wearer, _create.Invoke([equipped, layered]), equipped ? proxyCount : 0, equipped ? vertexCount : 0,
#if KHAOZ_MANAGED_COST_PROBES
                _phaseSwitch);
#else
                NoObserver);
#endif
        }
        catch (TargetInvocationException error) when (error.InnerException is Exception failure)
        {
            throw new InvalidOperationException("The pinned wearer could not be prepared.", failure);
        }
    }

    public void Dispose() => _archive.Unload();

    internal sealed class Wearer : IDisposable
    {
#if KHAOZ_MANAGED_COST_PROBES
        private readonly Func<int, int>? _phaseSwitch;
        private Func<int, int>? PhaseObserver => _phaseSwitch;
#else
        private static Func<int, int>? PhaseObserver => NoObserver;
#endif
        private readonly IDisposable _resource;
        private readonly Action<double, Vector3> _pose;
        private readonly PrepareFrame _prepare;
        private delegate int DrawFrame(ReadOnlyMemory<Vector3> vertices, ReadOnlySpan<Vector3> nodes, Func<int, int>? phases);
        private readonly DrawFrame _draw;
        internal delegate bool MatchShading(ReadOnlySpan<Vector3> nodes);
        internal MatchShading MatchesMaterialShading { get; }
        internal Func<(string, string, int, int, int, string?, int, int, int, bool)> RequestLiveCloth { get; }
        internal Action<Vector4[]> CopySupports { get; }
        internal int Supports { get; }
        private readonly Vector3[] _proxy;
        private readonly Vector3[] _vertices;

        private delegate bool PrepareFrame(float dt, bool held, bool owner, bool handoff, Vector3[] proxy, Vector3[] vertices,
            Func<int, int>? phases, out int packed);

        internal Wearer(Type type, object instance, int proxyCount, int vertexCount, Func<int, int>? phaseSwitch)
        {
            _resource = (IDisposable)instance;
#if KHAOZ_MANAGED_COST_PROBES
            _phaseSwitch = phaseSwitch;
#endif
            _pose = type.GetMethod("Pose")!.CreateDelegate<Action<double, Vector3>>(instance);
            _prepare = type.GetMethod("Prepare")!.CreateDelegate<PrepareFrame>(instance);
            CopySupports = type.GetMethod("CopySupports")!.CreateDelegate<Action<Vector4[]>>(instance);
            RequestLiveCloth = type.GetMethod("RequestLiveCloth")!
                .CreateDelegate<Func<(string, string, int, int, int, string?, int, int, int, bool)>>(instance);
            MatchesMaterialShading = type.GetMethod("MatchesMaterialShading")!.CreateDelegate<MatchShading>(instance);
            _draw = type.GetMethod("Draw")!.CreateDelegate<DrawFrame>(instance);
            Supports = (int)type.GetProperty("Supports")!.GetValue(instance)!;
            LowerTailJoints = (int)type.GetProperty("LowerTailJoints")!.GetValue(instance)!;
            BodyVertices = (int)type.GetProperty("BodyVertices")!.GetValue(instance)!;
            _proxy = new Vector3[proxyCount];
            _vertices = new Vector3[vertexCount];
        }

        internal int LowerTailJoints { get; }
        internal int BodyVertices { get; }
        internal int CapeVertices { get; private set; }

        internal void Pose(double seconds, Vector3 position) => _pose(seconds, position);

        internal int Draw(ReadOnlyMemory<Vector3> vertices, ReadOnlySpan<Vector3> nodes = default) =>
            _draw(vertices, nodes, PhaseObserver);

        internal FallbackEndpoint Prepare(float dt, bool held, bool owner, bool handoff)
        {
            bool referenceCertified = _prepare(dt, held, owner, handoff, _proxy, _vertices, PhaseObserver, out int packed);
            CapeVertices = packed;
            return handoff ? new(_proxy, _vertices, referenceCertified) : default;
        }

        public void Dispose() => _resource.Dispose();
    }

    private sealed class ArchiveContext(string directory) : AssemblyLoadContext(isCollectible: true)
    {
        private static readonly HashSet<string> RuntimeAssemblies = RuntimePaths();
        internal string Directory => directory;

        protected override Assembly? Load(AssemblyName name)
        {
            if (name.Name is null || RuntimeAssemblies.Contains(name.Name))
                return null;
            string local = Path.Combine(directory, name.Name + ".dll");
            if (File.Exists(local))
                return LoadFromAssemblyPath(local);
            if (name.Name?.StartsWith("KhaozEngine.", StringComparison.Ordinal) == true)
                throw new FileNotFoundException("The pinned renderer dependency is missing from the detached host.", local);
            return null;
        }

        private static HashSet<string> RuntimePaths()
        {
            string? directory = Path.GetDirectoryName(typeof(object).Assembly.Location);
            var paths = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            return paths.Where(path => Path.GetDirectoryName(path) == directory)
                .Select(path => Path.GetFileNameWithoutExtension(path)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }
}

internal readonly record struct FallbackEndpoint(ReadOnlyMemory<Vector3> Proxy, ReadOnlyMemory<Vector3> Vertices,
    bool ReferenceCertified);
