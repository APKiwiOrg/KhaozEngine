using System;

namespace KhaozEngine.Movement;

/// <summary>Versions of the terrain evidence block. Exact evidence keeps the unversioned format-four layout.</summary>
internal static class TerrainEvidenceEncoding
{
    /// <summary>Container header flag: the evidence block starts with its encoding version byte.</summary>
    internal const ushort VersionedFlag = 1;

    /// <summary>Drifted evidence: installed addresses, audited drift, authored triangles and canonical raw keys beside the represented data.</summary>
    internal const byte Drifted = 6;
}

/// <summary>A versioned evidence block this engine does not read.</summary>
internal sealed class TerrainEvidenceEncodingException(byte encoding)
    : NotSupportedException($"Terrain evidence encoding {encoding} is not supported. This engine reads encoding {TerrainEvidenceEncoding.Drifted}. " +
        "Bake the map again with this engine.");
