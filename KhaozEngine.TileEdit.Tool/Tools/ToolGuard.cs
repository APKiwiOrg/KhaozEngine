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

    internal static T Save<T>(Func<T> save, bool create = false)
    {
        try { return save(); }
        catch (Exception error) when (error is not McpException)
        {
            var outcome = (error as TileWorldException)?.SaveOutcome ?? TileWorldSaveOutcome.Refused;
            throw new TileSaveToolException(outcome, create, error);
        }
    }
}

internal sealed class TileSaveToolException(TileWorldSaveOutcome outcome, bool create, Exception error) :
    McpException(Describe(outcome, create, error), error)
{
    internal TileWorldSaveOutcome Outcome { get; } = outcome;

    private static string Describe(TileWorldSaveOutcome outcome, bool create, Exception error) => outcome switch
    {
        TileWorldSaveOutcome.SavedWithLeftovers =>
            "The world is saved with leftovers. Run world_finish_save to move staged region files into place. " +
            "Never delete a .new file, it can be the only copy of a saved region. " +
            "Delete a normal region file by hand only when world.json no longer lists its region. " + error.Message,
        TileWorldSaveOutcome.Uncertain when create => error.Message,
        TileWorldSaveOutcome.Uncertain => Uncertain(error),
        _ => "Save refused. No new world revision was published. Address the error before retrying. " + error.Message,
    };

    private static string Uncertain(Exception error)
    {
        string destination = error is TileWorldException { WorldDirectory: { } path }
            ? TileRefusalDetails.Location(path) : "the same destination";
        return $"The save outcome is uncertain. Retry the same save to {destination} to settle it. " +
            "Opening a world in this editor replaces the current world and its unsaved changes. " +
            "Use a separate session to inspect the destination. " + error.Message;
    }
}
