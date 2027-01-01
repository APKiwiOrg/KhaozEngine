namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>Why a test asks a whole map only. A run over pieces leaves out the tests with one of these values.</summary>
internal static class WholeMapOnly
{
    internal const string Reason = nameof(WholeMapOnly);

    /// <summary>A mover refuses a drop over a slope in pieces.</summary>
    internal const string Drop = nameof(Drop);

    /// <summary>The test takes the native map away from the profile.</summary>
    internal const string NativeMap = nameof(NativeMap);

    /// <summary>What a publication digest says on this run. Over pieces the routes have to be the same, and the calls on
    /// which they are ready follow from other work units.</summary>
    internal static string Published(string digest) => CutGroundMap.CutsEveryMap ? digest.Split('/')[0] : digest;
}
