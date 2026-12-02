using System.IO;

namespace KhaozEngine.Audio;

internal static class MusicAssetPath
{
    private static readonly string[] Extensions = { ".ogg", ".mp3", ".wav" };

    internal static string? Find(string contentDirectory, string trackName)
    {
        foreach (string extension in Extensions)
        {
            string path = Path.Combine(contentDirectory, trackName + extension);
            if (File.Exists(path)) return path;
        }
        return null;
    }
}
