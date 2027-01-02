namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>Why a test asks a whole map only. A run over pieces leaves these out, with the filter
/// WholeMapOnly!=NativeMap&amp;WholeMapOnly!=Refused&amp;WholeMapOnly!=NoTimeLimit.</summary>
internal static class WholeMapOnly
{
    internal const string Reason = nameof(WholeMapOnly);

    /// <summary>The test takes the native map away from the profile.</summary>
    internal const string NativeMap = nameof(NativeMap);

    /// <summary>The test wants a whole map refused.</summary>
    internal const string Refused = nameof(Refused);

    /// <summary>The test holds a body for so long that a walk over pieces ends.</summary>
    internal const string NoTimeLimit = nameof(NoTimeLimit);

    /// <summary>What a publication digest says on this run. Over pieces the routes have to be the same, and the calls on
    /// which they are ready follow from other work units.</summary>
    internal static string Published(string digest) => CutGroundMap.CutsEveryMap ? digest.Split('/')[0] : digest;
}
