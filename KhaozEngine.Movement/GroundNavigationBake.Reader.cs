using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using KhaozEngine.Locomotion;
using KhaozEngine.Navigation;

namespace KhaozEngine.Movement;

public sealed partial class GroundNavigationBake
{
    private const int CaptureHeaderBytes = 24;
    private const int SurfaceBytes = 12;
    private const int WaterCountBytes = 4;
    private const int WaterBytes = 12;
    private const int LayerHeaderBytes = 32;
    private const int LinkCountBytes = 4;

    // Exit bit order of NavTraversalLayer: +X, -X, +Z, -Z, +X+Z, +X-Z, -X+Z, -X-Z.
    private static readonly (int X, int Z)[] ExitDirections =
        [(1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1)];

    /// <summary>Loads against <paramref name="engineVersion"/> instead of the Movement assembly's version.</summary>
    internal static NavBakeLoadResult Load(Stream source, NavBakeExpectation expected, string engineVersion)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(expected);
        NavBakeProfile[]? snapshot = expected.Profiles is null ? null : [.. expected.Profiles];
        LoadPlan plan = Plan(expected, snapshot, engineVersion, out byte[] encoded);

        Span<byte> header = stackalloc byte[HeaderLength];
        int read = source.ReadAtLeast(header, HeaderLength, throwOnEndOfStream: false);
        if (read < Magic.Length || !header[..Magic.Length].SequenceEqual(Magic))
            return Refuse(NavBakeLoadStatus.NotABake, "The bytes do not start with the KENB magic.");
        if (read < HeaderLength)
            return Refuse(NavBakeLoadStatus.Corrupt, $"The header is truncated at {read} of {HeaderLength} bytes.");
        ushort version = BinaryPrimitives.ReadUInt16LittleEndian(header[4..]);
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(header[6..]);
        uint identityLength = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        ulong payloadLength = BinaryPrimitives.ReadUInt64LittleEndian(header[12..]);
        bool versionedEvidence = version == NavBakeIdentity.TerrainFormatVersion && flags == TerrainEvidenceEncoding.VersionedFlag;
        if (version is not (NavBakeIdentity.FormatVersion or NavBakeIdentity.ContactFormatVersion or NavBakeIdentity.DropFormatVersion or NavBakeIdentity.TerrainFormatVersion) ||
            flags != 0 && !versionedEvidence)
            return Refuse(NavBakeLoadStatus.UnsupportedFormat, $"Format version {version} with flags {flags} is not " +
                "supported. This engine reads versions 1, 2, 3 and 4 with flags 0, and version 4 with flags 1.");
        if (identityLength > MaxIdentityLength)
            return Refuse(NavBakeLoadStatus.Corrupt, $"Identity block length {identityLength} exceeds 1 MiB.");
        if (source.CanSeek && identityLength > source.Length - source.Position)
            return Refuse(NavBakeLoadStatus.Corrupt,
                $"Identity block length {identityLength} exceeds the {source.Length - source.Position} remaining stream bytes.");

        byte[] identity = new byte[identityLength];
        read = source.ReadAtLeast(identity, identity.Length, throwOnEndOfStream: false);
        if (read < identity.Length)
            return Refuse(NavBakeLoadStatus.Corrupt, $"The identity block is truncated at {read} of {identity.Length} bytes.");
        (NavBakeLoadStatus status, string detail) = NavBakeIdentity.Compare(identity, encoded, version, NavBakeIdentity.FormatFor(plan.Options, plan.Profiles));
        if (status != NavBakeLoadStatus.Loaded) return Refuse(status, detail);

        ulong bound = PayloadBound(plan, version);
        if (payloadLength > bound)
            return Refuse(NavBakeLoadStatus.Corrupt, $"Payload length {payloadLength} exceeds the bound {bound} for the expected options.");
        if (source.CanSeek)
        {
            long remaining = source.Length - source.Position;
            if (remaining < 0 || (ulong)remaining != payloadLength)
                return Refuse(NavBakeLoadStatus.Corrupt, $"Payload length {payloadLength} differs from the {remaining} remaining stream bytes.");
        }
        byte[] payload;
        if (version == NavBakeIdentity.TerrainFormatVersion)
        {
            byte[]? terrainPayload = ReadTerrainPayload(source, (int)payloadLength);
            if (terrainPayload is null) return Refuse(NavBakeLoadStatus.Corrupt, "The terrain payload is truncated.");
            payload = terrainPayload;
        }
        else
        {
            payload = new byte[(int)payloadLength];
            read = source.ReadAtLeast(payload, payload.Length, throwOnEndOfStream: false);
            if (read < payload.Length)
                return Refuse(NavBakeLoadStatus.Corrupt, $"The payload is truncated at {read} of {payload.Length} bytes.");
        }
        Span<byte> probe = stackalloc byte[1];
        if (source.Read(probe) != 0) return Refuse(NavBakeLoadStatus.Corrupt, "Bytes follow the payload.");
        Span<byte> checksum = stackalloc byte[32];
        SHA256.HashData(payload, checksum);
        if (!checksum.SequenceEqual(header[20..HeaderLength]))
            return Refuse(NavBakeLoadStatus.Corrupt, "The payload checksum does not match.");

        GroundNavigationBake bake;
        GroundNavigation[]? profiles;
        try
        {
            Vector3 origin; PhysicsNavColumns? columns; PhysicsNavDescentEvidence? terrain = null;
            string? problem = version == NavBakeIdentity.TerrainFormatVersion
                ? DecodeTerrain(payload, plan, identity, versionedEvidence, out origin, out columns, out profiles, out terrain)
                : Decode(payload, plan, version, out origin, out columns, out profiles);
            if (problem is not null) return Refuse(NavBakeLoadStatus.Corrupt, problem);
            var names = Array.ConvertAll(plan.Profiles, static p => p.Name);
            bake = new GroundNavigationBake(identity, origin, columns!, names, profiles!, version, terrain);
        }
        catch (TerrainEvidenceEncodingException e)
        {
            return Refuse(NavBakeLoadStatus.UnsupportedFormat, e.Message);
        }
        catch (ArgumentException e)
        {
            return Refuse(NavBakeLoadStatus.Corrupt, $"Navigation validation rejected the payload: {e.Message}");
        }
        catch (Exception e) when (version == NavBakeIdentity.TerrainFormatVersion &&
            e is InvalidDataException or PhysicsNavDescentEvidenceException or InvalidOperationException or OverflowException)
        {
            return Refuse(NavBakeLoadStatus.Corrupt, e.Message);
        }

        // A tick never pays for a profile's native map. The file has passed, so a native failure here is not its fault.
        foreach (GroundNavigation profile in profiles!) _ = profile.NativeView;
        return new NavBakeLoadResult(NavBakeLoadStatus.Loaded, "", bake);
    }

    // Validates the expectation as Create would, so invalid options or tuning never size a buffer.
    private static LoadPlan Plan(NavBakeExpectation expected, NavBakeProfile[]? profiles,
        string engineVersion, out byte[] encoded)
    {
        if (profiles is not null)
            foreach (NavBakeProfile profile in profiles)
                if (profile is not null) _ = profile.ResolveKind();
        encoded = NavBakeIdentity.Encode(expected with { Profiles = profiles! }, engineVersion);
        if (encoded.Length > MaxIdentityLength)
            throw new ArgumentException("The expected identity block exceeds 1 MiB.", nameof(expected));
        PhysicsNavBakeOptions options = expected.Options;
        (int width, int height, int cells, _) = options.ValidateWithoutOrigin();
        if (options.MaxSurfacesPerColumn > MaxStoredSurfacesPerColumn)
            throw new ArgumentOutOfRangeException(nameof(expected), "A bake stores at most 255 surfaces per column.");
        NavBakeProfile[] sorted = SortedByName(profiles!);
        foreach (NavBakeProfile profile in sorted)
        {
            GroundMoveContext.CheckTuning(profile.Tuning);
            if (profile.Tuning.MaxSlopeRadians != options.MaxSlopeRadians)
                throw new NavigationProfileException(NavigationProfileRefusal.CaptureSlopeMismatch,
                    $"Profile '{profile.Name}' slope must equal the capture slope.", nameof(expected))
                { ProfileName = profile.Name, ExpectedSlope = options.MaxSlopeRadians, ActualSlope = profile.Tuning.MaxSlopeRadians };
            if (!float.IsFinite(2f * profile.Tuning.CapsuleHalfHeight))
                throw new ArgumentOutOfRangeException(nameof(expected), $"Profile '{profile.Name}' height must be finite.");
            if (profile.Aquatic && !options.SampleWater)
                throw new NavigationProfileException(NavigationProfileRefusal.CaptureWaterNotSampled,
                    $"Aquatic profile '{profile.Name}' needs a capture that sampled water.", nameof(expected))
                { ProfileName = profile.Name };
            MoveTuning swim = profile.Tuning;
            if (profile.Aquatic && !(swim.SwimExitDepthFraction <= swim.SwimSurfaceSubmersionFraction &&
                swim.SwimSurfaceSubmersionFraction <= swim.SwimEnterDepthFraction))
                throw new NavigationProfileException(NavigationProfileRefusal.SwimFractionsUnordered,
                    $"Aquatic profile '{profile.Name}' needs swim fractions ordered exit, submersion, enter.", nameof(expected))
                {
                    ExitFraction = swim.SwimExitDepthFraction,
                    SubmersionFraction = swim.SwimSurfaceSubmersionFraction,
                    EnterFraction = swim.SwimEnterDepthFraction
                };
        }
        return new LoadPlan(options, width, height, cells, options.MaxLayerCells / cells, sorted);
    }

    // The design bound plus one stored candidate count per profile, saturating instead of overflowing.
    private static ulong PayloadBound(LoadPlan plan, ushort version)
    {
        if (version == NavBakeIdentity.TerrainFormatVersion) return (ulong)Array.MaxLength;
        ulong c = (ulong)plan.Cells, m = (ulong)plan.Options.MaxSurfacesPerColumn;
        ulong layers = (ulong)plan.MaxLayers, n = (ulong)plan.Profiles.Length;
        ulong surfaces = Add(Add(CaptureHeaderBytes, c), Mul(Mul(SurfaceBytes, c), m));
        ulong capture = Add(Add(surfaces, WaterCountBytes), Mul(WaterBytes, c));
        ulong layer = Add(Add(LayerHeaderBytes, (c + 7) / 8), Mul(5, c));
        ulong links = Mul(Mul(layers, layers == 0 ? 0 : layers - 1), c);
        ulong profile = Add(Add(Add(4, Mul(layers, layer)), LinkCountBytes), links);
        ulong total = Add(capture, Mul(n, profile));
        if (NavBakeIdentity.HasContactIdentity(version))
        {
            ulong contact = 0;
            foreach (NavBakeProfile selection in plan.Profiles)
                if (selection.Tuning.Controller == MovementControllerKind.Contact) contact++;
            total = Add(total, Mul(Mul(Mul(4, c), layers), contact));
        }
        if (version == NavBakeIdentity.DropFormatVersion)
            foreach (NavBakeProfile selection in plan.Profiles)
                if (selection.MaxDropMetres > 0) total = Add(total, Mul(c, layers));
        return Math.Min(total, (ulong)Array.MaxLength);
    }

    private static ulong Add(ulong a, ulong b) => a > ulong.MaxValue - b ? ulong.MaxValue : a + b;

    private static ulong Mul(ulong a, ulong b) => a != 0 && b > ulong.MaxValue / a ? ulong.MaxValue : a * b;

    private static string? Decode(ReadOnlySpan<byte> payload, LoadPlan plan, ushort version, out Vector3 origin,
        out PhysicsNavColumns? columns, out GroundNavigation[]? profiles)
    {
        profiles = null;
        var reader = new NavBakeReader(payload);
        if (DecodeColumns(ref reader, plan, out origin, out columns) is { } problem) return problem;
        var built = new GroundNavigation[plan.Profiles.Length];
        // One scratch set for every layer of every profile. Grids and traversal layers copy their inputs.
        var scratch = new LayerScratch(new bool[plan.Cells], new bool[plan.Cells], new float[plan.Cells], new byte[plan.Cells],
            NavBakeIdentity.HasContactIdentity(version) ? new float[plan.Cells] : null);
        for (int i = 0; i < built.Length; i++)
        {
            if (DecodeProfile(ref reader, plan, version, plan.Profiles[i], columns!, scratch, out GroundNavigation? profile) is { } failed)
                return failed;
            built[i] = profile!;
        }
        if (reader.Remaining != 0) return $"The payload has {reader.Remaining} trailing bytes.";
        profiles = built;
        return null;
    }

    private static string? DecodeColumns(ref NavBakeReader reader, LoadPlan plan, out Vector3 origin, out PhysicsNavColumns? columns)
    {
        origin = default;
        columns = null;
        if (!reader.TryReadInt32(out int width) || !reader.TryReadInt32(out int height) ||
            !reader.TryReadSingle(out float x) || !reader.TryReadSingle(out float y) || !reader.TryReadSingle(out float z) ||
            !reader.TryReadInt32(out int surfaceCount))
            return "The payload is truncated in the capture header.";
        if (width != plan.Width || height != plan.Height)
            return $"Capture dimensions {width} by {height} differ from the options' {plan.Width} by {plan.Height}.";
        origin = new Vector3(x, y, z);
        int cap = plan.Options.MaxSurfacesPerColumn;
        if (surfaceCount < 0 || surfaceCount > (long)plan.Cells * cap ||
            (long)surfaceCount * SurfaceBytes > reader.Remaining - (long)plan.Cells)
            return $"Capture surface count {surfaceCount} is impossible for {plan.Cells} cells and the remaining bytes.";
        if (!reader.TryReadBytes(plan.Cells, out ReadOnlySpan<byte> counts)) return "The payload is truncated in the surface counts.";

        var starts = new int[plan.Cells + 1];
        int sum = 0;
        for (int cell = 0; cell < plan.Cells; cell++)
        {
            starts[cell] = sum;
            if (counts[cell] > cap) return $"Cell {cell} surface count {counts[cell]} is above MaxSurfacesPerColumn {cap}.";
            sum += counts[cell];
        }
        starts[plan.Cells] = sum;
        if (sum != surfaceCount) return $"Per-cell surface counts sum to {sum}, not the stored {surfaceCount}.";

        var surfaces = new PhysicsNavSurface[surfaceCount];
        for (int cell = 0; cell < plan.Cells; cell++)
        {
            float previous = float.NegativeInfinity;
            for (int i = starts[cell]; i < starts[cell + 1]; i++)
            {
                if (!reader.TryReadSingle(out float surfaceHeight) || !reader.TryReadSingle(out float headroom) ||
                    !reader.TryReadUInt32(out uint areas))
                    return "The payload is truncated in the surfaces.";
                if (!float.IsFinite(surfaceHeight) || surfaceHeight <= previous)
                    return $"Column {cell} heights are not finite and strictly ascending.";
                if (float.IsNaN(headroom) || headroom < 0f) return $"Column {cell} headroom {headroom} is NaN or negative.";
                surfaces[i] = new PhysicsNavSurface(surfaceHeight, headroom, areas);
                previous = surfaceHeight;
            }
        }
        if (DecodeWater(ref reader, plan, starts, surfaces, out PhysicsNavWater[]? water) is { } failed) return failed;
        columns = PhysicsNavColumns.Own(plan.Options, width, height, starts, surfaces, water!);
        return null;
    }

    // One entry per wet column in strictly ascending cell order, each above its column's lowest surface or the probe
    // floor, exactly as capture records them.
    private static string? DecodeWater(ref NavBakeReader reader, LoadPlan plan, int[] starts, PhysicsNavSurface[] surfaces,
        out PhysicsNavWater[]? water)
    {
        water = null;
        if (!reader.TryReadInt32(out int count)) return "The payload is truncated before the water entries.";
        if (count < 0 || count > plan.Cells || (long)count * WaterBytes > reader.Remaining)
            return $"Water entry count {count} is impossible for {plan.Cells} cells and the remaining bytes.";
        PhysicsNavBakeOptions options = plan.Options;
        if (count != 0 && !options.SampleWater) return $"The payload stores {count} water entries but SampleWater is false.";
        var entries = new PhysicsNavWater[count];
        float probeFloor = options.ProbeHeight - options.ProbeRange;
        int previous = -1;
        for (int i = 0; i < count; i++)
        {
            if (!reader.TryReadInt32(out int cell) || !reader.TryReadSingle(out float surfaceY) || !reader.TryReadUInt32(out uint areas))
                return "The payload is truncated in the water entries.";
            if (cell <= previous || cell >= plan.Cells)
                return $"Water entry {i} cell {cell} is not strictly ascending below {plan.Cells}.";
            float centreX = options.MinX + (cell % plan.Width + 0.5f) * options.CellSize;
            float centreZ = options.MinZ + (cell / plan.Width + 0.5f) * options.CellSize;
            if (centreX >= options.MaxX || centreZ >= options.MaxZ)
                return $"Water entry {i} cell {cell} centre lies outside the bounds.";
            if (!float.IsFinite(surfaceY)) return $"Water entry {i} surface at cell {cell} is not finite.";
            float floor = starts[cell + 1] > starts[cell] ? surfaces[starts[cell]].Height : probeFloor;
            if (surfaceY <= floor)
                return $"Water entry {i} surface {surfaceY} at cell {cell} is not above the column's lowest surface {floor}.";
            entries[i] = new PhysicsNavWater(cell, surfaceY, areas);
            previous = cell;
        }
        water = entries;
        return null;
    }

    private static string? DecodeProfile(ref NavBakeReader reader, LoadPlan plan, ushort version, NavBakeProfile profile,
        PhysicsNavColumns columns, LayerScratch scratch, out GroundNavigation? navigation)
    {
        navigation = null;
        string name = profile.Name;
        int cells = plan.Cells, maskBytes = BitsetLength(cells);
        if (!reader.TryReadInt32(out int layerCount)) return $"The payload is truncated before profile '{name}'.";
        if (layerCount < 1 || layerCount > plan.MaxLayers || layerCount > reader.Remaining / (LayerHeaderBytes + maskBytes))
            return $"Profile '{name}' layer count {layerCount} is impossible for the layer budget and the remaining bytes.";

        var grids = new NavGrid[layerCount];
        var traversal = new NavTraversalLayer[layerCount];
        (bool[] blocked, bool[] accepted, float[] heights, byte[] exits, float[]? resting) = scratch;
        bool contact = NavBakeIdentity.HasContactIdentity(version) && profile.Tuning.Controller == MovementControllerKind.Contact;
        PhysicsNavBakeOptions options = plan.Options;
        for (int layer = 0; layer < layerCount; layer++)
        {
            if (!reader.TryReadInt32(out int width) || !reader.TryReadInt32(out int height) ||
                !reader.TryReadSingle(out float cellSize) || !reader.TryReadSingle(out float originX) ||
                !reader.TryReadSingle(out float originZ) || !reader.TryReadSingle(out float yaw) ||
                !reader.TryReadSingle(out float yMin) || !reader.TryReadSingle(out float yMax) ||
                !reader.TryReadBytes(maskBytes, out ReadOnlySpan<byte> mask))
                return $"Profile '{name}' layer {layer} is truncated.";
            if (width != plan.Width || height != plan.Height)
                return $"Profile '{name}' layer {layer} dimensions {width} by {height} differ from the capture.";
            if (Bits(cellSize) != Bits(options.CellSize) || Bits(originX) != Bits(options.MinX) ||
                Bits(originZ) != Bits(options.MinZ) || Bits(yaw) != 0u)
                return $"Profile '{name}' layer {layer} placement differs from the options.";
            if (float.IsNaN(yMin) || float.IsNaN(yMax)) return $"Profile '{name}' layer {layer} has a NaN band.";
            if (!UnusedBitsClear(mask, cells)) return $"Profile '{name}' layer {layer} blocked bitset has unused bits set.";

            int open = 0;
            for (int i = 0; i < cells; i++)
            {
                blocked[i] = IsSet(mask, i);
                accepted[i] = !blocked[i];
                if (accepted[i]) open++;
            }
            if (open * (contact ? 9L : 5L) > reader.Remaining) return $"Profile '{name}' layer {layer} is truncated in its open cells.";
            for (int i = 0; i < cells; i++)
            {
                heights[i] = 0f;
                if (blocked[i]) continue;
                if (!reader.TryReadSingle(out heights[i])) return $"Profile '{name}' layer {layer} is truncated in its heights.";
                if (!float.IsFinite(heights[i])) return $"Profile '{name}' layer {layer} open height at cell {i} is not finite.";
            }
            for (int i = 0; i < cells; i++)
            {
                exits[i] = 0;
                if (!blocked[i] && !reader.TryReadUInt8(out exits[i]))
                    return $"Profile '{name}' layer {layer} is truncated in its exits.";
            }
            if (FirstBadExit(blocked, exits, width, height) is int bad)
                return $"Profile '{name}' layer {layer} cell {bad} has an exit to a blocked or outside cell.";
            grids[layer] = NavGrid.FromBlockedSurfaces(width, height, cellSize, originX, originZ, blocked, heights, yMin, yMax, yaw);
            if (contact)
            {
                Array.Copy(heights, resting!, cells);
                for (int i = 0; i < cells; i++)
                {
                    if (blocked[i]) continue;
                    if (!reader.TryReadSingle(out resting![i])) return $"Profile '{name}' layer {layer} is truncated in its resting heights.";
                    if (!float.IsFinite(resting[i]) || (double)resting[i] < (double)heights[i] - profile.Tuning.GroundedEpsilon ||
                        (double)resting[i] > (double)heights[i] + profile.Tuning.StepHeight)
                        return $"Profile '{name}' layer {layer} resting height at cell {i} is outside its raw height band.";
                }
                grids[layer] = grids[layer].WithRestingHeights(resting!);
            }
            traversal[layer] = new NavTraversalLayer(width, height, accepted, exits);
        }

        // Bound the stored count by the bytes left before link generation can allocate a candidate list.
        if (!reader.TryReadInt32(out int storedCandidates)) return $"Profile '{name}' is truncated before its links.";
        if (storedCandidates < 0 || BitsetLength(storedCandidates) > reader.Remaining)
            return $"Profile '{name}' candidate link count {storedCandidates} is impossible for the remaining bytes.";
        MoveTuning tuning = profile.Tuning;
        bool formatThree = version == NavBakeIdentity.DropFormatVersion;
        int regeneratedCount = formatThree ? ContactDropTopology.Count(grids, traversal, tuning, profile.MaxDropMetres) : -1;
        if (formatThree && storedCandidates != regeneratedCount)
            return $"Profile '{name}' stores {storedCandidates} candidate links but its grids regenerate {regeneratedCount}.";
        IReadOnlyList<NavLink> candidates = formatThree
            ? ContactDropTopology.Generate(grids, traversal, tuning, profile.MaxDropMetres, regeneratedCount)
            : NavLayerLinks.GenerateGrounded(grids, tuning.StepHeight);
        if (storedCandidates != candidates.Count)
            return $"Profile '{name}' stores {storedCandidates} candidate links but its grids regenerate {candidates.Count}.";
        if (!reader.TryReadBytes(BitsetLength(candidates.Count), out ReadOnlySpan<byte> linkBits))
            return $"Profile '{name}' is truncated in its accepted links.";
        if (!UnusedBitsClear(linkBits, candidates.Count)) return $"Profile '{name}' accepted-link bitset has unused bits set.";
        var links = new List<NavLink>();
        for (int i = 0; i < candidates.Count; i++)
            if (IsSet(linkBits, i)) links.Add(candidates[i]);

        var graph = new NavTraversalGraph(new NavSpace(grids, candidates), tuning.CapsuleRadius,
            2f * tuning.CapsuleHalfHeight, traversal, links);
        // An aquatic profile rebuilds its own derived view, as BuildProfile does. Ground profiles share the captured one.
        PhysicsNavColumns footprintColumns = profile.Aquatic ? AquaticColumns.Derive(columns, tuning) : columns;
        navigation = new GroundNavigation(graph, tuning, new NavAreaFootprint(footprintColumns, options, tuning, profile.Areas),
            profile.Aquatic, profile.MaxDropMetres);
        return null;
    }

    private static int? FirstBadExit(bool[] blocked, byte[] exits, int width, int height)
    {
        for (int i = 0; i < exits.Length; i++)
        {
            if (exits[i] == 0) continue;
            int x = i % width, z = i / width;
            for (int direction = 0; direction < ExitDirections.Length; direction++)
            {
                if ((exits[i] & (1 << direction)) == 0) continue;
                int nx = x + ExitDirections[direction].X, nz = z + ExitDirections[direction].Z;
                if (nx < 0 || nz < 0 || nx >= width || nz >= height || blocked[nz * width + nx]) return i;
            }
        }
        return null;
    }

    private static bool IsSet(ReadOnlySpan<byte> bits, int index) => (bits[index >> 3] & (1 << (index & 7))) != 0;

    private static bool UnusedBitsClear(ReadOnlySpan<byte> bits, int count)
        => (count & 7) == 0 || bits[^1] >> (count & 7) == 0;

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static NavBakeLoadResult Refuse(NavBakeLoadStatus status, string detail) => new(status, detail, null);

    private sealed record LoadPlan(PhysicsNavBakeOptions Options, int Width, int Height, int Cells, int MaxLayers,
        NavBakeProfile[] Profiles);

    private readonly record struct LayerScratch(bool[] Blocked, bool[] Accepted, float[] Heights, byte[] Exits, float[]? Resting);
}
