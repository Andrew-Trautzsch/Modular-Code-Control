namespace Mcc.Evaluation.Tests;

public sealed class SuiteTests
{
    [Fact]
    public void The_real_suite_file_pins_the_model_track_repeats_and_repositories()
    {
        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "MCC.slnx")))
        {
            root = Path.GetDirectoryName(root)!;
        }

        var suite = Suite.Load(Path.Combine(root, "benchmark", "suites", "bug-finding.yaml"));

        Assert.Equal("bug-finding", suite.Name);
        Assert.Equal(Path.Combine(root, "benchmark"), suite.BenchmarkDirectory);
        Assert.Equal(3, suite.LineTolerance);
        Assert.Equal("claude-haiku-5-5", suite.Model);
        Assert.Equal(("mcc-default-track", "1.0.0"), (suite.Track.Id, suite.Track.Version));
        Assert.Equal((2, 2, 1), (suite.RepeatsFor("dev"), suite.RepeatsFor("heldout"), suite.RepeatsFor("calibration")));
        Assert.Equal(1, suite.CleanRepeats);
        Assert.Equal((0.05, 0.10), (suite.GateCatchRateGain, suite.GateFalseAlarmDrop));
        Assert.Equal(4, suite.Repositories.Count); // the 3 first-build repositories and Mapster, added by the extension
        Assert.Contains("MapsterMapper/Mapster", suite.Repositories.Keys);
        Assert.Equal(Path.Combine(root, "benchmark", "data", "results", "bug-finding", "claude-haiku-5-5"), suite.ResultsDirectory);
    }
}
