using System;
using System.IO;
using static Perun.Client.Constants.SavedFile;

namespace Perun.Client;

// Saved lists (loadouts, groups, weather) are rewritten whole on every change, so a failed write or an unreadable
// file must never cost the player what was in it.
internal static class SavedFile
{
    // Written next to the file and swapped in, so a crash mid-write leaves the old file intact.
    public static void Write(string path, string text)
    {
        string temp = path + FileTempSuffix;
        File.WriteAllText(temp, text);
        if (File.Exists(path))
        {
            File.Replace(temp, path, null);
        }
        else
        {
            File.Move(temp, path);
        }
    }

    // Keeps a copy of a file that couldn't be read, because the next save replaces it.
    public static void SetAside(string path)
    {
        string aside = path + FileBadSuffix;
        try
        {
            File.Copy(path, aside, true);
            Plugin.Log.LogWarning($"Saved file {Path.GetFileName(path)} could not be read; a copy was kept as {aside}");
        }
        catch (Exception ex)
        {
            Plugin.Log.LogWarning($"Saved file {Path.GetFileName(path)} could not be read, and keeping a copy failed: {ex.Message}");
        }
    }
}
