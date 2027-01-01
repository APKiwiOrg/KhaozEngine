using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace KhaozEngine.Tests.Gui;

internal sealed record ReaderInput(string Theme, bool Notices, string[] Folders, ReaderFile[] Files)
{
    internal void Replay(ThemeFixture fixture)
    {
        foreach (string folder in Folders)
        {
            if (!ReaderFile.Safe(folder) || folder.Contains('/'))
                throw new InvalidDataException("Invalid reader fixture folder.");
            if (folder != ThemeFixture.Main) fixture.Offer(folder);
        }
        foreach (var file in Files)
        {
            int separator = file.Name.IndexOf('/');
            if (!ReaderFile.Safe(file.Name) || separator <= 0 || !Folders.Contains(file.Name[..separator]))
                throw new InvalidDataException("Invalid reader fixture path.");
            fixture.WriteFile(file.Name[(separator + 1)..], file.Bytes, file.Name[..separator]);
        }
    }
}

internal sealed record ReaderFile(string Name, byte[] Bytes)
{
    internal static bool Safe(string path) =>
        path.Split('/').All(part => part.Length != 0 && part is not ("." or "..") &&
            part.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) == -1);
}

internal static class ReaderInputCapture
{
    internal const string Variable = "KE_UI_RECORD_READER_COLLECT";

    internal static void Collect(string root, IEnumerable<string> offered, string theme, bool notices)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } destination) return;
        var folders = new List<string>();
        var files = new List<ReaderFile>();
        foreach (string folder in offered.Order(StringComparer.Ordinal))
        {
            string source = Path.Combine(root, folder);
            if (!ReaderFile.Safe(folder) || Directory.Exists(source) && !Read(source, root, files)) return;
            folders.Add(folder);
        }
        Directory.CreateDirectory(destination);
        byte[] packet = JsonSerializer.SerializeToUtf8Bytes(new ReaderInput(theme, notices, folders.ToArray(), files.ToArray()));
        string path = Path.Combine(destination, Convert.ToHexString(SHA256.HashData(packet)) + ".json");
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            stream.Write(packet);
        }
        catch (IOException) when (File.Exists(path)) { }
    }

    private static bool Read(string directory, string root, List<ReaderFile> output)
    {
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
        foreach (string entry in Directory.GetFileSystemEntries(directory).Order(StringComparer.Ordinal))
        {
            FileAttributes attributes = File.GetAttributes(entry);
            string shortPath = Path.GetRelativePath(root, entry).Replace(Path.DirectorySeparatorChar, '/');
            if ((attributes & FileAttributes.ReparsePoint) != 0 || !ReaderFile.Safe(shortPath)) return false;
            if ((attributes & FileAttributes.Directory) != 0)
            {
                if (!Read(entry, root, output)) return false;
                continue;
            }
            if (new FileInfo(entry).Length > 512 * 1024) return false;
            output.Add(new(shortPath, File.ReadAllBytes(entry)));
        }
        return true;
    }
}
