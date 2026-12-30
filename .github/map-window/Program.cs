using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;
using KhaozEngine.MapDoc.Assets;
using KhaozEngine.MapDoc.Editing;
using KhaozEngine.MapDoc.Foliage;
using KhaozEngine.MapDoc.Render3D;
using KhaozEngine.MapDoc.Scene;
using KhaozEngine.MapDoc.Storage;
using KhaozEngine.MapDoc.Surfaces;
using KhaozEngine.Primitives;
using KhaozEngine.Render3D.Internal;
using KhaozEngine.Terrain;

namespace HostedWindows;

/// <summary>The managed side: prepares one window on request and times its three steps.</summary>
internal static class Program
{
    private delegate MapNativeFoliageGroup GroupOf(string owner, GroundCoverBatch cover, MapBox3 bounds,
        NativeFoliagePolicy policy, bool explicitlyPlaced, MapSubmissionAnchor? anchorOverride,
        MapFoliageColumnOwner.Reader? instances);

    private static readonly GroupOf Group = typeof(NativeMapFoliage)
        .GetMethod("Group", BindingFlags.Static | BindingFlags.NonPublic)!.CreateDelegate<GroupOf>();

    private sealed record Window(MapSceneSource Generation, MapSceneScope Scope, NativeFoliagePolicy Policy);

    private static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        if (args is ["build", var target])
        {
            PlantMaps.Write(target);
            return 0;
        }
        if (args is [] or ["rounds", _])
        {
            Drive.Time(args.Length == 0 ? 0 : int.Parse(args[1], CultureInfo.InvariantCulture));
            return 0;
        }
        if (args is ["equal", var compared])
        {
            Drive.Compare(compared);
            return 0;
        }
        if (args is not ["serve", var directory])
            throw new ArgumentException("Use HostedWindows [rounds N] | equal|build|serve DIRECTORY.");

        var (windows, limitsRead, bytes) = Open(directory);
        Console.WriteLine($"READY\t{NativeFrameMath.FusedTransforms}\t{string.Join(',', bytes)}");
        while (Console.ReadLine() is { } command)
            Console.WriteLine(Run(windows[int.Parse(command, CultureInfo.InvariantCulture)], limitsRead));
        return 0;
    }

    private static (List<Window>, Limits, List<long>) Open(string directory)
    {
        var extents = new Dictionary<string, MapFoliageModelExtent>(StringComparer.Ordinal);
        var windows = new List<Window>();
        var bytes = new List<long>();
        var limits = new Limits("");
        var captured = new Dictionary<string, (MapSceneSource Source, long Bytes)>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(Path.Combine(directory, "windows.tsv")))
        {
            var cells = line.Split('\t');
            if (cells[0] == "E")
            {
                var w = cells[2].Split(',').Select(v => BitConverter.Int32BitsToSingle(int.Parse(v, CultureInfo.InvariantCulture)))
                    .ToArray();
                extents.Add(cells[1], new(cells[1], new(new(w[0], w[1], w[2]), new(w[3], w[4], w[5])), w[6], w[7]));
                continue;
            }
            if (cells[0] == "L")
            {
                limits = new Limits(cells[1]);
                continue;
            }
            string map = Path.Combine(directory, cells.Length > 6 ? cells[6] : Path.Combine(cells[1], "whole.json"));
            string root = Path.Combine(directory, cells.Length > 6 ? cells[7] : cells[1]);
            if (!captured.TryGetValue(map, out var known))
                captured.Add(map, known = Capture(map, root, limits));
            var edge = cells.Skip(2).Take(4).Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            var scope = new MapSceneScope(new(WorldFrame.Origin, new(edge[0], edge[1]), new(edge[2], edge[3]), null, null,
                    Enum.GetValues<MapSurfaceRole>(), null, limits.Apply(new MapQueryLimits(), "queries")),
                new(edge[0], -limits.Height, edge[1], edge[2], limits.Height, edge[3]), MapSceneChannels.All);
            windows.Add(new(known.Source, scope,
                new(MapFrozenFoliageOptions.Capture(new GroundCoverRenderOptions
                    { UseGpuBatches = true, FadeMode = GroundCoverFadeMode.HeightScale }), extents)));
            bytes.Add(known.Bytes);
        }
        return (windows, limits, bytes);
    }

    internal static (MapSceneSource Source, long Bytes) Capture(string map, string root, Limits limits)
    {
        var document = Directory.Exists(map)
            ? MapDocumentSource.OpenTiled(map)
            : MapDocumentSource.FromDocument(MapDocumentFile.Load(map));
        var assets = MapAssetClosure.Load(document.Manifest.NativeAssets, new MapDirectoryAssetSource(root));
        var captured = MapSceneSource.Capture(document, assets, limits.Apply(new MapSceneLimits(), "scene"));
        if (captured.Status != MapSceneSourceStatus.Ready || captured.Source is null)
            throw new InvalidDataException($"scene capture refused as {captured.Status} {captured.Capacity?.LimitName}.");
        return (captured.Source, captured.Work.RetainedBytes);
    }

    private static string Run(Window window, Limits limits)
    {
        long start = Now();
        var captured = MapFoliageWindowCapture.Capture(window.Generation, window.Scope,
            limits.Apply(new MapFoliageContextLimits(), "foliageContext"));
        long captureDone = Now();
        if (captured.Context is not { } context)
            return Refused($"refused:{(int)captured.Status}:{captured.Capacity?.LimitName}");

        var chunkLimits = limits.Apply(new MapFoliageLimits(), "foliage");
        var batches = new List<MapFoliageInstanceBatch>();
        foreach (var layer in ((IMapFoliageInputs)context).Foliage!.Layers)
            foreach (var key in context.ChunksFor(layer.Id))
            {
                var batch = MapFoliageDistribution.GenerateInstances(context, layer.Id, key, chunkLimits);
                if (batch.Status != MapFoliageStatus.Complete)
                    return Refused($"chunk-refused:{layer.Id}/{key.X}/{key.Z}:{(int)batch.Status}");
                batches.Add(batch);
            }
        long computeDone = Now();

        var groups = new List<(MapNativeFoliageGroup? Group, MapFoliageColumnOwner.Reader? Reader)>(batches.Count);
        foreach (var batch in batches)
        {
            var handoff = MapFoliageRenderHandoff.Create(batch, window.Policy.Extents.Values.ToArray());
            if (handoff.Status != MapFoliageStatus.Complete)
                throw new InvalidDataException($"{batch.LayerId}: handoff refused as {handoff.Status}.");
            if (handoff.Bounds is not { } bounds)
            {
                groups.Add((null, null));
                continue;
            }
            var columns = new MapFoliageColumnOwner(batch);
            var reader = columns.Retain();
            columns.Release();
            var cover = new GroundCoverBatch(reader);
            string owner = FormattableString.Invariant($"{batch.LayerId}/{batch.Chunk.X}/{batch.Chunk.Z}");
            groups.Add((Group(owner, cover, bounds, window.Policy, false, null, reader), reader));
        }
        foreach (var (_, reader) in groups)
            reader?.Dispose();
        long summaryDone = Now();

        var proof = new StringBuilder();
        int plants = 0;
        for (int i = 0; i < batches.Count; i++)
        {
            var batch = batches[i];
            plants += batch.Count;
            proof.Append(CultureInfo.InvariantCulture,
                $"{batch.LayerId}/{batch.Chunk.X}/{batch.Chunk.Z}:{batch.DependencyDigest}:{Columns(batch)}:");
            if (groups[i].Group is { } group)
            {
                var box = group.Bounds;
                double[] edges = [box.MinX, box.MinY, box.MinZ, box.MaxX, box.MaxY, box.MaxZ];
                proof.Append(CultureInfo.InvariantCulture, $"{group.Digest}:{group.Anchor.X},{group.Anchor.Y},{group.Anchor.Z}:")
                    .AppendJoin(',', edges.Select(BitConverter.DoubleToInt64Bits));
            }
            else proof.Append('-');
            proof.Append(';');
        }
        return FormattableString.Invariant(
            $"R\t{captureDone - start}\t{computeDone - captureDone}\t{summaryDone - computeDone}\t{plants}\t{proof}");

        static string Refused(string why) => $"R\t0\t0\t0\t0\t{why}";
    }

    /// <summary>Every column of a chunk, which the row digest of the renderer covers only in part.</summary>
    private static string Columns(MapFoliageInstanceBatch batch)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        void Text(string value)
        {
            var encoded = Encoding.UTF8.GetBytes(value);
            writer.Write(encoded.Length);
            writer.Write(encoded);
        }
        var columns = batch.Columns;
        // Each of these copies its whole column.
        var positions = columns.Positions.Span;
        var transforms = columns.Transforms.Span;
        var ranks = columns.Ranks.Span;
        writer.Write(batch.Count);
        writer.Write(columns.ModelIds.Count);
        foreach (string model in columns.ModelIds) Text(model);
        writer.Write(batch.SupportIds.Length);
        foreach (string? support in batch.SupportIds) Text(support!);
        for (int i = 0; i < batch.Count; i++)
        {
            var address = batch.Key(i).Address;
            writer.Write(address.X);
            writer.Write(address.Z);
            Text(address.SupportOwnerId!);
            writer.Write(columns.ModelIndex(i));
            var position = positions[i];
            writer.Write(position.X);
            writer.Write(position.Y);
            writer.Write(position.Z);
            var transform = transforms[i];
            for (int row = 0; row < 4; row++)
                for (int column = 0; column < 4; column++)
                    writer.Write(transform[row, column]);
            writer.Write(ranks[i]);
        }
        writer.Flush();
        return Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray()));
    }

    private static long Now()
    {
        if (!OperatingSystem.IsLinux())
            return (long)(Stopwatch.GetTimestamp() * (1e9 / Stopwatch.Frequency));
        const int threadCpuClock = 3;
        if (Clock(threadCpuClock, out var time) != 0)
            throw new InvalidOperationException("Thread CPU clock failed.");
        return checked(time.Seconds * 1_000_000_000 + time.Nanos);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Timespec
    {
        internal long Seconds;
        internal long Nanos;
    }

    [DllImport("libc", EntryPoint = "clock_gettime")]
    private static extern int Clock(int clock, out Timespec time);
}
