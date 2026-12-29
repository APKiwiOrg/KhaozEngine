using System;
using System.IO;
using System.Text;
using KhaozEngine.TileEdit;
using KhaozEngine.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.TileEdit;

[CollectionDefinition("TileEdit diagnostics", DisableParallelization = true)]
public sealed class TileEditDiagnosticCollection;

[Collection("TileEdit diagnostics")]
public sealed class TileEditDiagnosticTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_failed_diagnostic_keeps_open_save_and_finish_results_consistent(bool disposed)
    {
        using var temp = new TempDir();
        string world = temp.Sub("staged");
        var session = TileEditTestWorld.NewSession(temp.Sub("previous"));
        new MutationService(session).MarkerSet("unsaved", 1, 1, 0);
        Assert.True(session.Summary().Dirty);

        new TileEditSession().Create(world, "staged", "Staged", 1, 1, []);
        string region = TileWorldFile.RegionPath(world, new RegionCoord(0, 0));
        StageRegion();
        TextWriter original = Console.Error;
        using var stderr = new FailedDiagnosticWriter(disposed);
        try
        {
            Console.SetError(stderr);
            OpenResult opened = session.Open(world);
            Assert.Equal(world, opened.Path);
            Assert.Equal("staged", session.Summary().Id);
            Assert.False(session.Summary().Dirty);

            new MutationService(session).MarkerSet("published", 1, 1, 0);
            SaveResult saved = session.Save((doc, directory) =>
            {
                TileWorldFile.Save(doc, directory);
                return false;
            });
            Assert.Equal(world, saved.Path);
            Assert.False(session.Summary().Dirty);
            Assert.Equal("published", Assert.Single(TileWorldFile.Load(world).AllMarkers()).Name);

            StageRegion();
            TileWorldFinishSaveResult finished = session.FinishSave(world, directory =>
                (TileWorldFiles.FinishSave(directory), false));
            Assert.Equal(1, finished.PromotedRegions);
            Assert.True(File.Exists(region));
            Assert.Equal(saved.WorldHash, session.Summary().WorldHash);
            Assert.False(session.Summary().Dirty);
        }
        finally { Console.SetError(original); }

        void StageRegion() => File.Move(region, $"{region}.{TileWorldHash.OfRegionBytes(File.ReadAllBytes(region))}.new");
    }

    sealed class FailedDiagnosticWriter(bool disposed) : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void WriteLine(string? value)
        {
            if (disposed) throw new ObjectDisposedException(nameof(FailedDiagnosticWriter));
            throw new IOException("Diagnostic sink failed.");
        }
    }
}
