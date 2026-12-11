using WheelGuard.Core;
using Xunit;

namespace WheelGuard.Tests;

public class CalibrationStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "WheelGuardCal_" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static List<CalibrationPhase> Phases()
    {
        var list = new List<CalibrationPhase>();
        foreach (int dir in new[] { -1, 1 })
        {
            var s = new List<WheelSample>();
            for (int i = 0; i < 12; i++)
            {
                uint t = (uint)(1000 + i * 400);
                s.Add(new WheelSample(dir * 120, t));
                if (i % 4 == 0) s.Add(new WheelSample(-dir * 120, t + 10));
            }
            list.Add(new CalibrationPhase(dir, s));
        }
        return list;
    }

    [Fact]
    public void NoTests_LoadLatestReturnsNull()
    {
        Assert.Null(CalibrationStore.LoadLatest(_dir));
    }

    [Fact]
    public void SaveThenLoadLatest_RoundTripsResultAndEvents()
    {
        var phases = Phases();
        var record = CalibrationRecord.Create(phases, CalibrationAnalyzer.Analyze(phases), new DateTime(2026, 11, 6, 18, 0, 0, DateTimeKind.Utc));
        string path = CalibrationStore.Save(record, _dir);

        Assert.True(File.Exists(path));
        var loaded = CalibrationStore.LoadLatest(_dir)!;
        Assert.Equal("calibration", loaded.Module);
        Assert.Equal("ok", loaded.Status);
        Assert.Equal(30, loaded.RecordCount);           // 24 notches + 6 bounces
        Assert.False(loaded.Applied);
        Assert.Equal(6, loaded.Result.Ghosts);
        Assert.Equal(2, loaded.Phases.Count);
        Assert.Equal("Bounce", loaded.Phases[0].Events[1].Kind);
        Assert.Equal(10, loaded.Phases[0].Events[1].GapMs);
    }

    [Fact]
    public void Resave_OverwritesSameFile_WithAppliedFlag()
    {
        var phases = Phases();
        var record = CalibrationRecord.Create(phases, CalibrationAnalyzer.Analyze(phases), DateTime.UtcNow);
        string p1 = CalibrationStore.Save(record, _dir);
        record.Applied = true;
        string p2 = CalibrationStore.Save(record, _dir);

        Assert.Equal(p1, p2);
        Assert.Single(Directory.GetFiles(_dir, "*.json"));
        Assert.True(CalibrationStore.LoadLatest(_dir)!.Applied);
    }

    [Fact]
    public void KeepsOnlyNewestTests()
    {
        var phases = Phases();
        var result = CalibrationAnalyzer.Analyze(phases);
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i < CalibrationStore.MaxKept + 5; i++)
            CalibrationStore.Save(CalibrationRecord.Create(phases, result, start.AddMinutes(i)), _dir);

        Assert.Equal(CalibrationStore.MaxKept, Directory.GetFiles(_dir, "*.json").Length);
        Assert.Equal(start.AddMinutes(CalibrationStore.MaxKept + 4), CalibrationStore.LoadLatest(_dir)!.TimestampUtc);
    }

    [Fact]
    public void CorruptFile_IsSkipped()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "calibration-29990101-000000.json"), "{ broken");
        Assert.Null(CalibrationStore.LoadLatest(_dir));
    }
}
