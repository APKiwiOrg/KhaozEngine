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
    const string Prefix = "ke-native-test-";
    const string OwnerSuffix = ".owner";
    static readonly Lock Gate = new();
    static readonly Dictionary<string, (string Path, FileStream Owner)> Folders = new(StringComparer.Ordinal);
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
            if (Folders.TryGetValue(key, out var folder)) return folder.Path;
            RemoveAbandoned();
            string path = Path.Combine(Path.GetTempPath(), Prefix + Path.GetRandomFileName());
            // The system drops this lock however the host ends, so a later host can tell that the folder is abandoned.
            var owner = CreateOwner(path + OwnerSuffix);
            try
            {
                Directory.CreateDirectory(path);
                Fill(path, library);
            }
            catch
            {
                Remove(path, owner);
                throw;
            }
            Folders[key] = (path, owner);
            return path;
        }
    }

    // VSTest kills its host before a ProcessExit handler could remove the folders.
    public void Dispose()
    {
        lock (Gate)
        {
            if (--s_users > 0) return;
            var folders = Folders.Values.ToArray();
            Folders.Clear();
            var failures = new List<Exception>();
            foreach (var (path, owner) in folders)
            {
                try
                {
                    Remove(path, owner);
                }
                catch (Exception failure)
                {
                    failures.Add(failure);
                }
            }
            if (failures.Count > 0) throw new AggregateException(failures);
        }
    }

    static void RemoveAbandoned()
    {
        foreach (string file in Directory.EnumerateFiles(Path.GetTempPath(), Prefix + "*" + OwnerSuffix))
        {
            string path = file[..^OwnerSuffix.Length];
            try
            {
                var owner = OpenOwner(file, FileMode.Open);
                if (Directory.Exists(path)) Remove(path, owner);
                else
                {
                    owner.Dispose();
                    File.Delete(file);
                }
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // Its host still runs, or a child of a dead host still uses the folder. A later host tries again.
            }
        }
    }

    static FileStream CreateOwner(string file)
    {
        if (OperatingSystem.IsWindows()) return OpenOwner(file, FileMode.CreateNew);
        // Unix creates and locks a file in two steps, so other hosts may see this one only after both.
        var owner = OpenOwner(file + ".new", FileMode.CreateNew);
        File.Move(owner.Name, file);
        return owner;
    }

    static FileStream OpenOwner(string file, FileMode mode) => new(file, mode, FileAccess.ReadWrite, FileShare.None);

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

    static void Remove(string path, FileStream owner)
    {
        try
        {
            using (owner) Delete(path);
        }
        finally
        {
            // A folder that cannot go keeps its owner file, so a later host removes both.
            if (!Directory.Exists(path)) File.Delete(path + OwnerSuffix);
        }
    }

    internal static void Delete(string folder)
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
