using System.Globalization;
using System.Text.Json;

namespace WheelGuard.Core;

public sealed class CalibrationEventRecord
{
    public int Delta { get; set; }
    public uint Time { get; set; }
    public string Kind { get; set; } = "";
    public int GapMs { get; set; }
    public string Description { get; set; } = "";
}

public sealed class CalibrationMarkRecord
{
    public uint Time { get; set; }
    public string Kind { get; set; } = "";
    public int GapMs { get; set; }
    public string Description { get; set; } = "";
}

public sealed class CalibrationPhaseRecord
{
    public int ExpectedDirection { get; set; }
    public List<CalibrationEventRecord> Events { get; set; } = new();
    /// <summary>"Didn't register" presses and what the analysis found for each.</summary>
    public List<CalibrationMarkRecord> Missed { get; set; } = new();
}

/// <summary>One saved mouse test: what was recorded, how each event was classified, and what was recommended.</summary>
public sealed class CalibrationRecord
{
    public string Module { get; set; } = "calibration";
    public DateTime TimestampUtc { get; set; }
    public string Status { get; set; } = "ok";       // "ok" | "insufficient"
    public int RecordCount { get; set; }               // number of raw wheel events recorded
    public bool Applied { get; set; }
    public CalibrationResult Result { get; set; } = new();
    public List<CalibrationPhaseRecord> Phases { get; set; } = new();

    public static CalibrationRecord Create(IReadOnlyList<CalibrationPhase> phases, CalibrationResult result, DateTime timestampUtc)
    {
        bool hiRes = CalibrationAnalyzer.IsHiRes(phases);
        var record = new CalibrationRecord
        {
            TimestampUtc = timestampUtc,
            Status = result.Sufficient ? "ok" : "insufficient",
            Result = result,
        };
        foreach (var p in phases)
        {
            var pr = new CalibrationPhaseRecord { ExpectedDirection = p.ExpectedDirection };
            var classified = CalibrationAnalyzer.Classify(p, hiRes);
            foreach (var m in CalibrationAnalyzer.ExplainMisses(p, classified))
            {
                pr.Missed.Add(new CalibrationMarkRecord
                {
                    Time = m.Time,
                    Kind = m.Kind.ToString(),
                    GapMs = m.GapMs,
                    Description = CalibrationAnalyzer.Describe(m),
                });
            }
            foreach (var e in classified)
            {
                pr.Events.Add(new CalibrationEventRecord
                {
                    Delta = e.Sample.Delta,
                    Time = e.Sample.Time,
                    Kind = e.Kind.ToString(),
                    GapMs = e.GapMs,
                    Description = CalibrationAnalyzer.Describe(e),
                });
            }
            record.RecordCount += pr.Events.Count;
            record.Phases.Add(pr);
        }
        return record;
    }
}

/// <summary>Saves each test as calibration-yyyyMMdd-HHmmss.json and keeps the newest MaxKept.</summary>
public static class CalibrationStore
{
    public const int MaxKept = 20;
    private const string Prefix = "calibration-";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WheelGuard", "calibrations");

    public static string FileNameFor(CalibrationRecord r) =>
        Prefix + r.TimestampUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "Z.json";

    /// <summary>Atomic write (temp file + rename). Re-saving the same record overwrites its file.</summary>
    public static string Save(CalibrationRecord record, string directory)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, FileNameFor(record));
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(fs, record, JsonOptions);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
        Prune(directory);
        return path;
    }

    /// <summary>Newest readable test, or null if there is none.</summary>
    public static CalibrationRecord? LoadLatest(string directory)
    {
        foreach (var file in ListFiles(directory))
        {
            try
            {
                var r = JsonSerializer.Deserialize<CalibrationRecord>(File.ReadAllText(file), JsonOptions);
                if (r != null) return r;
            }
            catch (Exception)
            {
                // unreadable file: try the next older one
            }
        }
        return null;
    }

    /// <summary>Test files, newest first (UTC timestamps in the name sort by time).</summary>
    public static IEnumerable<string> ListFiles(string directory) =>
        Directory.Exists(directory)
            ? Directory.GetFiles(directory, Prefix + "*.json").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            : Enumerable.Empty<string>();

    private static void Prune(string directory)
    {
        foreach (var old in ListFiles(directory).Skip(MaxKept))
        {
            try { File.Delete(old); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
