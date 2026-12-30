using System.Threading;
using System.Threading.Tasks;

namespace KhaozEngine.Catalog.Authoring;

/// <summary>A store whose freeze compares the draft with the caller's in the step that reads what the publish takes.</summary>
internal interface IContentExpectedDraftFreeze
{
    /// <summary>Freezes the draft only when it is the one <paramref name="expectedDraftHash"/> names and writes nothing otherwise.</summary>
    Task<ContentTextPublishSnapshot> FreezeExpectedChangesAsync(
        int expectedBaseVersion, string expectedDraftHash, CancellationToken cancellationToken);
}
