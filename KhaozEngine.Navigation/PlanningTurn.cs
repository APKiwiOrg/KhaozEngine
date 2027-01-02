namespace KhaozEngine.Navigation;

/// <summary>The row of a mover that wants to plan. The host knows the distances, the engine does not.</summary>
internal enum PlanningRank : byte
{
    Near,
    Far,
}

/// <summary>What keeps a mover from its search.</summary>
internal enum PlanningWait : byte
{
    None,

    /// <summary>Others plan first.</summary>
    Turn,

    /// <summary>A part of the map is not loaded.</summary>
    Block,
}

/// <summary>What one mover has in <see cref="PlanningTurns"/>, which alone changes it. Only the rank is the host's.</summary>
internal sealed class PlanningTurn
{
    internal enum Step : byte
    {
        Idle,
        Waiting,
        Chosen,
        Searching,
        LacksBlock,
    }

    internal PlanningRank Rank { get; set; }

    internal PlanningWait Waits => State switch
    {
        Step.Waiting or Step.Chosen => PlanningWait.Turn,
        Step.LacksBlock => PlanningWait.Block,
        _ => PlanningWait.None,
    };

    /// <summary>Whether its search has begun and still has its place.</summary>
    internal bool Searches => State == Step.Searching;

    /// <summary>The place of its search, or -1.</summary>
    internal int Place { get; set; } = -1;

    internal Step State { get; set; }

    internal PlanningRank Row { get; set; }

    internal long Number { get; set; }

    internal int BrokenTries { get; set; }

    internal long AskedAt { get; set; } = long.MinValue;

    internal int Work { get; set; }

    internal bool BeganLate { get; set; }
}
