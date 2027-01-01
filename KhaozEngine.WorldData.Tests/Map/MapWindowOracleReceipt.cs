using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using KhaozEngine.MapDoc;

namespace KhaozEngine.Tests.WorldData.MapReading;

internal static class MapWindowOracleReceipt
{
    internal static void ValidateGenerated(string directory, string? receipt = null)
    {
        var accepted = new List<string>();
        var refused = new List<string>();
        var registry = MapDocRegistry.CreateDefault();
        foreach (string file in Directory.EnumerateFiles(directory, "seed-*.json").Order(StringComparer.Ordinal))
        {
            string name = Path.GetFileName(file);
            try
            {
                byte[] bytes = File.ReadAllBytes(file);
                using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8);
                var document = MapDocumentFile.LoadText(reader.ReadToEnd(), sourcePath: file);
                var findings = MapDocumentValidator.Validate(document, registry);
                if (findings.Count != 0)
                    throw new InvalidOperationException(string.Join("\n", findings));
                _ = MapDocumentFile.LoadText(MapDocumentFile.SaveText(document));
                accepted.Add(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
                Console.WriteLine(name);
            }
            catch (Exception failure) when (failure is MapDocumentException or InvalidOperationException)
            {
                refused.Add($"{name} {failure.Message}");
            }
        }
        if (accepted.Count + refused.Count == 0)
            throw new InvalidOperationException("No generated maps were found.");
        if (receipt is not null)
            File.WriteAllLines(receipt, accepted.Order(StringComparer.Ordinal));
        if (refused.Count != 0)
            throw new InvalidOperationException(string.Join("\n", refused));
    }
}
