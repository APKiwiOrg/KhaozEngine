using System;
using System.IO;
using KhaozEngine.Native.Interop;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_field;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_kind;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_parameter;
using static KhaozEngine.Native.Interop.khaoz_tiles_outcome_presence;

namespace KhaozEngine.TileWorld;

/// <summary>What the managed read throws at the first failing value of an admitted product read.</summary>
internal readonly record struct TileProductOutcome(khaoz_tiles_outcome_kind Kind,
    khaoz_tiles_outcome_parameter Parameter, khaoz_tiles_outcome_field Field)
{
    internal RegionCoord? Region { get; init; }
    internal int? Plane { get; init; }
    internal uint? Index { get; init; }

    internal static TileProductOutcome Read(in khaoz_tiles_product_outcome value)
    {
        const uint known = (uint)(KHAOZ_TILES_OUTCOME_HAS_KEY | KHAOZ_TILES_OUTCOME_HAS_PLANE | KHAOZ_TILES_OUTCOME_HAS_INDEX);
        var outcome = new TileProductOutcome((khaoz_tiles_outcome_kind)value.kind,
            (khaoz_tiles_outcome_parameter)value.parameter, (khaoz_tiles_outcome_field)value.field)
        {
            Region = Has(value, KHAOZ_TILES_OUTCOME_HAS_KEY) ? new RegionCoord(value.rx, value.rz) : null,
            Plane = Has(value, KHAOZ_TILES_OUTCOME_HAS_PLANE) ? value.plane : null,
            Index = Has(value, KHAOZ_TILES_OUTCOME_HAS_INDEX) ? value.index : null,
        };
        bool argument = outcome.Kind == KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE;
        if (!Enum.IsDefined(outcome.Kind) || !Enum.IsDefined(outcome.Parameter) || !Enum.IsDefined(outcome.Field) ||
            value.reserved != 0 || (value.presence & ~known) != 0 ||
            argument != (outcome.Parameter != KHAOZ_TILES_PARAMETER_NONE) ||
            (outcome.Kind == KHAOZ_TILES_OUTCOME_NONE && outcome != default))
            throw new InvalidDataException("Invalid tiles product outcome.");
        return outcome;
    }

    /// <summary>The managed exception, rebuilt from the enums alone. Null on success.</summary>
    internal Exception? ToException() => Kind switch
    {
        KHAOZ_TILES_OUTCOME_NONE => null,
        KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE when RefusedGrowth is { } tiles => TileRect.DoesNotFit(ParameterName, tiles),
        KHAOZ_TILES_OUTCOME_ARGUMENT_OUT_OF_RANGE => new ArgumentOutOfRangeException(ParameterName),
        KHAOZ_TILES_OUTCOME_INDEX_OUT_OF_RANGE => new IndexOutOfRangeException(),
        KHAOZ_TILES_OUTCOME_NULL_REFERENCE => new NullReferenceException(),
        KHAOZ_TILES_OUTCOME_INVALID_OPERATION => new InvalidOperationException(),
        KHAOZ_TILES_OUTCOME_ARGUMENT => new ArgumentException(),
        _ => throw new InvalidDataException("Unknown tiles product outcome."),
    };

    /// <summary>Reports a transport error or a refusal before it reads the outcome of an admitted call.</summary>
    internal static void ThrowIfFailed(int status, in khaoz_tiles_product_outcome outcome, in khaoz_tiles_refusal refusal)
    {
        TileNativeRefusal.ThrowIfFailed(status, refusal);
        if (Read(outcome).ToException() is { } failure) throw failure;
    }

    /// <summary>The tiles by which a rectangle could not grow. The footprint of an object grows by one.</summary>
    private int? RefusedGrowth => Parameter != KHAOZ_TILES_PARAMETER_N ? null :
        Field == KHAOZ_TILES_OUTCOME_FIELD_OBJECTS ? 1 : (int?)Index;

    private string ParameterName => Parameter switch
    {
        KHAOZ_TILES_PARAMETER_PLANE => "plane",
        KHAOZ_TILES_PARAMETER_P => "p",
        KHAOZ_TILES_PARAMETER_AGENT_SIZE => "agentSize",
        KHAOZ_TILES_PARAMETER_D => "d",
        KHAOZ_TILES_PARAMETER_N => "n",
        KHAOZ_TILES_PARAMETER_MAX_RADIUS => "maxRadius",
        KHAOZ_TILES_PARAMETER_START => "start",
        KHAOZ_TILES_PARAMETER_PLANE_COUNT => "planeCount",
        _ => throw new InvalidDataException("Unknown tiles outcome parameter."),
    };

    private static bool Has(in khaoz_tiles_product_outcome value, khaoz_tiles_outcome_presence flag) =>
        (value.presence & (uint)flag) != 0;
}
