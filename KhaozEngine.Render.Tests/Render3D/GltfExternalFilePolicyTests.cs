using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using KhaozEngine.Render3D;
using KhaozEngine.Tests.TileWorld;
using SharpGLTF.Materials;
using Xunit;

namespace KhaozEngine.Tests.Render3D;

public sealed class GltfExternalFilePolicyTests
{
    [Fact]
    [Trait("Issue", "2406")]
    public void The_caller_selects_or_refuses_the_file_opened_for_a_normalized_request()
    {
        using var directory = new TempDir();
        string child = Directory.CreateDirectory(directory.Sub("models")).FullName;
        const string statedUri = "../a.png";
        string model = WriteModel(child, "abcd.png");
        string glb = Encoding.Latin1.GetString(File.ReadAllBytes(model));
        File.WriteAllBytes(model, Encoding.Latin1.GetBytes(glb.Replace("abcd.png", statedUri, StringComparison.Ordinal)));
        string requested = directory.Sub("a.png");
        string approved = directory.Sub("approved.png");
        File.Move(Path.Combine(child, "abcd.png"), approved);
        var native = Assert.Single(GltfLoader.LoadPartsWithMaterials(model, entryId: null, allow: request =>
        {
            Assert.Equal(model, request.Model);
            Assert.Equal(statedUri, request.Uri);
            Assert.Equal(1u, request.LevelsUp);
            Assert.Equal(requested, request.Path);
            return approved;
        })).Maps.Albedo;
        var image = Assert.IsType<DecodedImage>(native);
        Assert.Equal("file:" + requested, image.Identity);

        var refusal = Assert.Throws<GltfImportStateException>(() =>
            GltfLoader.LoadPartsWithMaterials(model, entryId: null, allow: static _ => null));
        Assert.Equal(GltfImportRefusal.ExternalFileDenied, refusal.Reason);
        Assert.Equal(model, refusal.Identity);
        Assert.Equal(requested, refusal.ExternalPath);
    }

    [Fact]
    public async Task A_fifo_is_refused_without_waiting_for_a_writer()
    {
        if (OperatingSystem.IsWindows()) return;
        using var directory = new TempDir();
        string model = WriteModel(directory.Path, "texture.png");
        string resource = directory.Sub("texture.png");
        File.Delete(resource);
        Assert.Equal(0, MakeFifo(resource, 0x180));

        var load = DedicatedThread.Run(() => Record.Exception(() => GltfLoader.LoadPartsWithMaterials(model)));
        var refusal = Assert.IsType<GltfImportStateException>(await load.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(GltfImportRefusal.ExternalFileNotRegular, refusal.Reason);
        Assert.Equal(model, refusal.Identity);
        Assert.Equal(resource, refusal.ExternalPath);
    }

    [Fact]
    public void A_link_to_a_regular_image_loads_with_the_default_policy()
    {
        if (OperatingSystem.IsWindows()) return;
        using var directory = new TempDir();
        string model = WriteModel(directory.Path, "link.png");
        string link = directory.Sub("link.png");
        string target = directory.Sub("target.png");
        File.Move(link, target);
        File.CreateSymbolicLink(link, target);

        var image = Assert.IsType<DecodedImage>(Assert.Single(GltfLoader.LoadPartsWithMaterials(model)).Maps.Albedo);
        Assert.Equal("file:" + link, image.Identity);
    }

    static string WriteModel(string directory, string imageName) =>
        MaterialGlbFixture.Write(directory, "model.glb",
            new MaterialBuilder("material").WithBaseColor(new SharpGLTF.Memory.MemoryImage(MaterialGlbFixture.UniquePng())),
            satelliteNames: [imageName]);

    [DllImport("libc", EntryPoint = "mkfifo")]
    static extern int MakeFifo([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint mode);
}
