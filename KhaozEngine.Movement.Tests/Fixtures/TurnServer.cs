using System;
using System.Collections.Generic;
using KhaozEngine.Movement;
using KhaozEngine.Navigation;

namespace KhaozEngine.Tests.Movement.Fixtures;

/// <summary>The shared pool of a server whose real movers the test ticks itself. Others wait in the same rows, ask before
/// them in every tick, and only take a start.</summary>
internal sealed class TurnServer : IDisposable
{
    private readonly List<PlanningTurn> _others = [];

    private long _tick;

    internal GroundTurnWorkspaces Pool { get; } = new(PathQueryBudget.Default);

    /// <summary>How many of the others have not had their start.</summary>
    internal int Others => _others.Count;

    internal long AskedAgain => Pool.Turns.AskedAgain;

    /// <summary>How a mover of this server follows its routes.</summary>
    internal PathFollowConfig Follow(int quota = int.MaxValue, float tolerance = 1.5f, float cooldown = 0.5f)
        => new() { GoalRetargetTolerance = tolerance, ReplanCooldownSeconds = cooldown, Planning = new(new(quota), Pool) };

    internal void Join(int others)
    {
        for (int i = 0; i < others; i++) _others.Add(new());
    }

    internal void BeginTick()
    {
        Pool.BeginTick(_tick++);
        _others.RemoveAll(other =>
        {
            if (!Pool.HasTurn(other)) return false;
            Pool.LeaveTurn(other);
            return true;
        });
    }

    public void Dispose() => Pool.Dispose();
}
