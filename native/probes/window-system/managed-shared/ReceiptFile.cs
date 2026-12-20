using System.IO;
using System.Text.Json;

namespace KhaozEngine.Probes.WindowSystem;

static class ReceiptFile
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static void Save<T>(string path, T receipt)
    {
        string staged = path + ".tmp";
        File.WriteAllText(staged, JsonSerializer.Serialize(receipt, Json));
        File.Move(staged, path, overwrite: true);
    }
}
