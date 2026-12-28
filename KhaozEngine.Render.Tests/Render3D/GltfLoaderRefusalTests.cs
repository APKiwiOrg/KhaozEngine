using System.IO;
using System.Linq;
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

        // A column may go on with "=>" and what the loader on the native reader will answer instead.
        [Theory]
        [MemberData(nameof(Damaged))]
        public void EachDamagedFixtureIsAnsweredAsTheListSays(string name)
        {
            var row = RefusedModels.Read(Fixtures).Single(each => each.Name == name);
            Assert.Contains(RefusedModels.FromBytes(Fixtures, row), RefusedModels.Today(row.Bytes));
            Assert.Contains(RefusedModels.FromPath(Fixtures, row), RefusedModels.Today(row.Path));
        }
    }
}
