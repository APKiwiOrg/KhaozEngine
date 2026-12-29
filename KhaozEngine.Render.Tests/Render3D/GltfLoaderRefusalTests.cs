using System;
using System.IO;
using System.Linq;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.TileWorld;
using Xunit;

namespace KhaozEngine.Tests.Render3D
{
    public sealed class GltfLoaderRefusalTests
    {
        static string Fixtures => Path.Combine(SourceSweep.RepositoryRoot(), "native", "tests", "fixtures", "gltf");

        public static TheoryData<string> Damaged()
        {
            var names = new TheoryData<string>();
            foreach (var row in RefusedModels.Read(Fixtures)) names.Add(row.Name);
            return names;
        }

        // The leading outcome in each column is the current managed contract.
        [Theory]
        [MemberData(nameof(Damaged))]
        public void EachDamagedFixtureIsAnsweredAsTheListSays(string name)
        {
            var row = RefusedModels.Read(Fixtures).Single(each => each.Name == name);
            Assert.Contains(RefusedModels.FromBytes(Fixtures, row), RefusedModels.Today(row.Bytes));
            Assert.Contains(RefusedModels.FromPath(Fixtures, row), RefusedModels.Today(row.Path));
        }

        [Fact]
        public void Path_import_reports_missing_files_and_directories_as_io_errors()
        {
            using var directory = new TempDir();
            string file = directory.Sub("missing.glb");
            Assert.Equal(file, Assert.Throws<FileNotFoundException>(() => GltfLoader.Load(file)).FileName);
            Assert.Throws<DirectoryNotFoundException>(() => GltfLoader.Load(Path.Combine(directory.Sub("missing"), "model.glb")));
        }

        [Fact]
        public void Path_import_rejects_null_empty_and_blank_arguments()
        {
            Assert.Throws<ArgumentNullException>("path", () => GltfLoader.Load(null!));
            Assert.Throws<ArgumentException>("path", () => GltfLoader.Load(""));
            Assert.Throws<ArgumentException>("path", () => GltfLoader.Load(" "));
        }

        [Fact]
        public void Model_file_limit_reports_observed_size_and_ceiling()
        {
            using var directory = new TempDir();
            string path = directory.Sub("large.glb");
            const ulong limit = 256ul * 1024 * 1024;
            using (var file = File.Create(path))
                file.SetLength((long)limit + 1);
            var refusal = Assert.Throws<GltfImportStateException>(() => GltfLoader.Load(path));
            Assert.Equal((GltfImportRefusal.LimitExceeded, path, (ulong?)(limit + 1), (ulong?)limit),
                (refusal.Reason, refusal.Identity, refusal.Found, refusal.Bound));
        }

        [Fact]
        public void Accessor_limit_reports_observed_count_and_ceiling()
        {
            var row = RefusedModels.Read(Fixtures).Single(each => each.Name == "accessor_too_long");
            var bytes = RefusedModels.Damaged(Fixtures, row);
            var refusal = Assert.Throws<GltfImportStateException>(() => GltfLoader.LoadSkinned(bytes, "accessor-limit"));
            Assert.Equal((GltfImportRefusal.LimitExceeded, "accessor-limit", (ulong?)16_777_217, (ulong?)16_777_216),
                (refusal.Reason, refusal.Identity, refusal.Found, refusal.Bound));
        }
    }
}
