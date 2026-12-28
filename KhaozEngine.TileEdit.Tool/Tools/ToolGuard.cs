using System;
using KhaozEngine.TileWorld;
using ModelContextProtocol;

namespace KhaozEngine.TileEdit.Tools;

/// <summary>The one error-mapping choke point shared by every tool class. The MCP SDK passes an
/// <see cref="McpException"/> message to the client verbatim but masks every other exception behind a generic
/// message, so each adapter runs its delegating call through <see cref="Guard{T}"/>: an
/// <see cref="McpException"/> already thrown by a lower layer flows on untouched, and any other exception is
/// rewrapped as an <see cref="McpException"/> carrying its precise message and the original exception in
/// <see cref="Exception.InnerException"/>. That keeps the service layer free to
/// throw ordinary, well-worded exceptions (TileWorldException, ArgumentException, ArgumentOutOfRangeException)
/// while the client still sees the real reason a verb failed.</summary>
internal static class ToolGuard
{
    /// <summary>Runs <paramref name="fn"/> and returns its result, translating any thrown exception other than an
    /// <see cref="McpException"/> into one so its message reaches the client and its original cause remains available
    /// through <see cref="Exception.InnerException"/> to in-process callers.</summary>
    public static T Guard<T>(Func<T> fn)
    {
        try
        {
            return fn();
        }
        catch (McpException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    internal static T Save<T>(TileEditSession session, Func<T> save, bool create = false)
    {
        if (!session.UsesVersionWriter) return Guard(save);
        try { return save(); }
        catch (Exception error) when (error is not McpException)
        {
            var outcome = (error as TileWorldException)?.SaveOutcome ?? TileWorldSaveOutcome.Refused;
            throw new TileSaveToolException(outcome, create, error);
        }
    }
}

internal sealed class TileSaveToolException(TileWorldSaveOutcome outcome, bool create, Exception error) :
    McpException(Describe(outcome, create, error.Message), error)
{
    internal TileWorldSaveOutcome Outcome { get; } = outcome;

    private static string Describe(TileWorldSaveOutcome outcome, bool create, string details) => outcome switch
    {
        TileWorldSaveOutcome.SavedWithLeftovers =>
            "The world is saved with leftovers. Save again or run world_finish_save to clean them up. Do not create the world again. " + details,
        TileWorldSaveOutcome.Uncertain when create => details,
        TileWorldSaveOutcome.Uncertain =>
            "The save outcome is uncertain. Open the destination to check which revision is there, or save again. " + details,
        _ => "Save refused. No new world revision was published. Address the error before retrying. " + details,
    };
}
