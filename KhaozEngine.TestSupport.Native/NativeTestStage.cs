using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KhaozEngine.Tests.Native;

/// <summary>Read-only copies of the test output, one per native library, that child processes share until their last user is disposed.</summary>
public sealed class NativeTestStage : IDisposable
{
    static readonly Lock Gate = new();
    static readonly Dictionary<string, string> Folders = new(StringComparer.Ordinal);
    static int s_users;

    public NativeTestStage()
    {
        lock (Gate) s_users++;
    }

    internal string For(string? library)
    {
        lock (Gate)
        {
            string key = library ?? "";
            if (Folders.TryGetValue(key, out string? folder)) return folder;
            folder = Directory.CreateTempSubdirectory("ke-native-test-").FullName;
            try
            {
                Fill(folder, library);
            }
            catch
            {
                Remove(folder);
                throw;
            }
            return Folders[key] = folder;
        }
    }

    // VSTest kills its host before a ProcessExit handler could remove the folders.
    public void Dispose()
    {
        lock (Gate)
        {
            if (--s_users > 0) return;
            string[] folders = [.. Folders.Values];
            Folders.Clear();
            foreach (string folder in folders) Remove(folder);
        }
    }

    static void Fill(string folder, string? library)
    {
        string output = AppContext.BaseDirectory;
        string relativeAssets = Path.Combine("runtimes", RuntimeInformation.RuntimeIdentifier, "native");
        string assets = Path.Combine(folder, relativeAssets);
        Directory.CreateDirectory(assets);
        CopyFiles(output, folder);
        string originalAssets = Path.Combine(output, relativeAssets);
        if (Directory.Exists(originalAssets)) CopyFiles(originalAssets, assets);
        if (library is not null) File.Copy(library, Path.Combine(assets, NativeTestProcess.LibraryFile("khaoz_native")));
        SetAttributes(folder, FileAttributes.ReadOnly);
    }

    static void CopyFiles(string source, string destination)
    {
        foreach (string file in Directory.EnumerateFiles(source))
            if (Path.GetFileName(file) != NativeTestProcess.LibraryFile("khaoz_native"))
                File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
    }

    static void Remove(string folder)
    {
        SetAttributes(folder, FileAttributes.Normal);
        Directory.Delete(folder, recursive: true);
    }

    static void SetAttributes(string folder, FileAttributes attributes)
    {
        foreach (string entry in Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Append(folder))
            File.SetAttributes(entry, attributes);
    }
}
