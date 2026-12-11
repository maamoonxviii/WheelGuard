using System.Text.Json;

namespace WheelGuard.Core;

public sealed class AppSettings
{
    public bool Enabled { get; set; } = true;
    public int ReverseBlockMs { get; set; } = FilterDefaults.ReverseBlockMs;
    public bool SameDirEnabled { get; set; }
    public int SameDirBlockMs { get; set; } = FilterDefaults.SameDirBlockMs;
    public int PostGhostBlockMs { get; set; } = FilterDefaults.PostGhostBlockMs;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Clamp values to their allowed ranges (protects against hand-edited JSON).</summary>
    public AppSettings Normalize()
    {
        ReverseBlockMs = Math.Clamp(ReverseBlockMs, FilterDefaults.ReverseBlockMinMs, FilterDefaults.ReverseBlockMaxMs);
        SameDirBlockMs = Math.Clamp(SameDirBlockMs, FilterDefaults.SameDirBlockMinMs, FilterDefaults.SameDirBlockMaxMs);
        PostGhostBlockMs = Math.Clamp(PostGhostBlockMs, FilterDefaults.PostGhostBlockMinMs, FilterDefaults.PostGhostBlockMaxMs);
        return this;
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WheelGuard", "settings.json");

    /// <summary>Loads settings; any missing or corrupt file yields defaults (never throws).</summary>
    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions);
                if (loaded != null)
                    return loaded.Normalize();
            }
        }
        catch (Exception)
        {
            // Corrupt or unreadable file: fall back to defaults rather than refusing to start.
        }
        return new AppSettings();
    }

    /// <summary>Atomic save: write a temp file in the same folder, then rename over the target.</summary>
    public void Save(string path)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(fs, this, JsonOptions);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true); // MoveFileEx(REPLACE_EXISTING): atomic on the same NTFS volume
    }
}
