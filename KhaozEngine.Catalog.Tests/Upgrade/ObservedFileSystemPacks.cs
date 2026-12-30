using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using KhaozEngine.Catalog;
using KhaozEngine.Catalog.Authoring;

namespace KhaozEngine.Tests.Catalog.Upgrade;

/// <summary>Observes real filesystem pruning without losing pointer or deletion capabilities.</summary>
internal sealed class ObservedFileSystemPacks(FileSystemPackStore inner)
    : IPackStore, IPackStorePruning, IPackVersionPointerStore, IContentVersionPointerSource
{
    public Action? BeforeRead { get; set; }
    public Func<CancellationToken, Task>? BeforeEnumeration { get; set; }
    public Func<CancellationToken, Task>? AfterEnumeration { get; set; }
    public Exception? WriteFailure { get; private set; }
    public OperationCanceledException? EnumerationCancellation { get; private set; }
    public int Enumerations { get; private set; }
    public int Deletions { get; private set; }

    public Task<bool> ExistsAsync(string hash, CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.FileSystemPackExists, () => inner.ExistsAsync(hash, cancellationToken));

    public Task<ReadOnlyMemory<byte>?> GetAsync(string hash, CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.FileSystemPackRead, () =>
        {
            BeforeRead?.Invoke();
            return inner.GetAsync(hash, cancellationToken);
        });

    public async Task PutAsync(string hash, ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default)
    {
        try
        {
            await CatalogPhaseWatch.ObserveAsync(CatalogPhase.FileSystemPackWrite, () => inner.PutAsync(hash, bytes, cancellationToken));
        }
        catch (Exception failure)
        {
            WriteFailure = failure;
            throw;
        }
    }

    public async IAsyncEnumerable<string> ListAsync(int versionNumber,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using IAsyncEnumerator<string> hashes = inner.ListAsync(versionNumber, cancellationToken).GetAsyncEnumerator();
        while (await CatalogPhaseWatch.ObserveAsync(CatalogPhase.FileSystemVersionListing, () => hashes.MoveNextAsync().AsTask()))
        {
            yield return hashes.Current;
        }
    }

    public Task PutVersionPointerAsync(int versionNumber, string serverManifestHash, string clientManifestHash,
        CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.FileSystemPointerWrite,
            () => inner.PutVersionPointerAsync(versionNumber, serverManifestHash, clientManifestHash, cancellationToken));

    public Task<PackVersionPointer?> GetVersionPointerAsync(int versionNumber, CancellationToken cancellationToken = default)
        => CatalogPhaseWatch.ObserveAsync(CatalogPhase.FileSystemPointerRead, () => inner.GetVersionPointerAsync(versionNumber, cancellationToken));

    public async Task<bool> DeleteAsync(string hash, CancellationToken cancellationToken = default)
    {
        bool deleted = await CatalogPhaseWatch.ObserveAsync(CatalogPhase.FileSystemPruneDelete, () => inner.DeleteAsync(hash, cancellationToken));
        Deletions += deleted ? 1 : 0;
        return deleted;
    }

    public async IAsyncEnumerable<string> EnumerateAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        CatalogPhaseWatch.Enter(CatalogPhase.FileSystemPruningEnumerationEntry);
        Enumerations++;
        if (BeforeEnumeration is not null)
        {
            await BeforeEnumeration(cancellationToken);
        }

        await using IAsyncEnumerator<string> files = inner.EnumerateAsync(cancellationToken).GetAsyncEnumerator();
        while (true)
        {
            bool moved;
            try
            {
                moved = await CatalogPhaseWatch.ObserveAsync(CatalogPhase.FileSystemPruningEnumeration, () => files.MoveNextAsync().AsTask());
            }
            catch (OperationCanceledException failure)
            {
                EnumerationCancellation = failure;
                throw;
            }

            if (!moved)
            {
                if (AfterEnumeration is not null)
                {
                    await AfterEnumeration(cancellationToken);
                }

                yield break;
            }

            yield return files.Current;
        }
    }
}
