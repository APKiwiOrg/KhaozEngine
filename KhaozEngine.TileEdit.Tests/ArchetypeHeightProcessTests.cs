using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Threading.Tasks;
using KhaozEngine.TileEdit;
using KhaozEngine.TileEdit.Tools;
using KhaozEngine.Tests.Native;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace KhaozEngine.Tests.TileEdit;

public sealed class ArchetypeHeightProcessTests
{
    [NativeFact]
    public async Task MeasuresTexturedArchetypeWithoutDecodingItsDamagedTexture()
    {
        using var temp = new TempDir();
        File.WriteAllText(temp.Sub("props.json"), """
            { "archetypes": [ { "id": "rock", "name": "Rock", "meshRef": "rock_a.glb", "collisionKind": "Solid" } ] }
            """);
        string kit = temp.Sub("kit");
        Directory.CreateDirectory(kit);
        string model = Path.Combine(AppContext.BaseDirectory, "Fixtures", "rock_a.glb");
        File.WriteAllBytes(Path.Combine(kit, "rock_a.glb"), WithDamagedTexture(File.ReadAllBytes(model)));
        using var install = new TempDir();
        string assembly = InstallTool(install.Path);

        await using var client = await McpClient.CreateAsync(new StdioClientTransport(new StdioClientTransportOptions
        {
            Command = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
            Arguments = [assembly],
            WorkingDirectory = temp.Path,
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["KE_RUNTIME_IMAGE_CODEC"] = null,
                ["LD_LIBRARY_PATH"] = null,
                ["DYLD_LIBRARY_PATH"] = null,
                ["DYLD_FALLBACK_LIBRARY_PATH"] = null,
            },
        }));

        var created = await client.CallToolAsync("world_create", new Dictionary<string, object?>
        {
            ["path"] = temp.Path,
            ["id"] = "heights",
            ["displayName"] = "Heights",
            ["catalogPaths"] = new[] { "props.json" },
        });
        Assert.NotEqual(true, created.IsError);
        var result = await client.CallToolAsync("archetype_measure_heights", new Dictionary<string, object?>
        {
            ["kitRoot"] = kit,
        });
        Assert.NotEqual(true, result.IsError);
        var payload = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
        var measured = JsonSerializer.Deserialize<MeasureHeightsResult>(payload.Text, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(measured);
        MeasuredArchetypeHeight rock = Assert.Single(measured.Archetypes);
        Assert.NotNull(rock.Height);
        Assert.Equal(1.9886073f, rock.Height.Value, precision: 5);
        Assert.Null(rock.Error);
    }

    static string InstallTool(string install)
    {
        string assembly = typeof(ArchetypeHeightTools).Assembly.Location;
        string source = Path.GetDirectoryName(assembly)!;
        // RID-specific managed assets, such as the Windows EventLog implementation, live under runtimes/<rid>/lib.
        foreach (string file in Directory.EnumerateFiles(source, "*.dll", SearchOption.AllDirectories))
        {
            using var stream = File.OpenRead(file);
            using var image = new PEReader(stream);
            if (!image.HasMetadata)
                continue;

            Copy(file);
        }
        string nativeLibrary = NativeTestProcess.LibraryFile("khaoz_native");
        var nativeAssets = Directory.GetFiles(source, nativeLibrary, SearchOption.AllDirectories);
        Assert.NotEmpty(nativeAssets);
        foreach (string native in nativeAssets) Copy(native);

        string app = Path.GetFileNameWithoutExtension(assembly);
        foreach (string suffix in new[] { ".deps.json", ".runtimeconfig.json" })
            File.Copy(Path.Combine(source, app + suffix), Path.Combine(install, app + suffix));

        return Path.Combine(install, Path.GetFileName(assembly));

        void Copy(string file)
        {
            string destination = Path.Combine(install, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }
    }

    static byte[] WithDamagedTexture(byte[] glb)
    {
        int jsonSize = BinaryPrimitives.ReadInt32LittleEndian(glb.AsSpan(12));
        using var json = JsonDocument.Parse(glb.AsMemory(20, jsonSize));
        var view = json.RootElement.GetProperty("bufferViews")[
            json.RootElement.GetProperty("images")[0].GetProperty("bufferView").GetInt32()];
        int offset = view.TryGetProperty("byteOffset", out var value) ? value.GetInt32() : 0;
        int length = view.GetProperty("byteLength").GetInt32();
        glb.AsSpan(28 + jsonSize + offset + 12, length - 12).Clear();
        return glb;
    }
}
