using WheelGuard.Core;
using Xunit;

namespace WheelGuard.Tests;

public class AppSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "WheelGuardTests_" + Guid.NewGuid().ToString("N"));
    private string PathIn => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void MissingFile_GivesDefaults()
    {
        var s = AppSettings.Load(PathIn);
        Assert.True(s.Enabled);
        Assert.Equal(120, s.ReverseBlockMs);
        Assert.False(s.SameDirEnabled);
        Assert.Equal(15, s.SameDirBlockMs);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips_AndLeavesNoTempFile()
    {
        new AppSettings { Enabled = false, ReverseBlockMs = 200, SameDirEnabled = true, SameDirBlockMs = 30 }.Save(PathIn);
        new AppSettings { Enabled = false, ReverseBlockMs = 210, SameDirEnabled = true, SameDirBlockMs = 30 }.Save(PathIn); // overwrite

        var s = AppSettings.Load(PathIn);
        Assert.False(s.Enabled);
        Assert.Equal(210, s.ReverseBlockMs);
        Assert.True(s.SameDirEnabled);
        Assert.Equal(30, s.SameDirBlockMs);
        Assert.False(File.Exists(PathIn + ".tmp"));
    }

    [Fact]
    public void CorruptFile_GivesDefaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(PathIn, "{ not json");
        Assert.Equal(120, AppSettings.Load(PathIn).ReverseBlockMs);
    }

    [Fact]
    public void OutOfRangeValues_AreClamped()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(PathIn, "{\"ReverseBlockMs\": 5000, \"SameDirBlockMs\": 0}");
        var s = AppSettings.Load(PathIn);
        Assert.Equal(FilterDefaults.ReverseBlockMaxMs, s.ReverseBlockMs);
        Assert.Equal(5, s.SameDirBlockMs);
    }
}
