using Mcc.Core.Instances;

namespace Mcc.Core.Tests;

public class InstanceConfigHashTests
{
    private const string Yaml = "name: pr-review\nadapter: mock\n";

    [Fact]
    public void Line_endings_and_a_bom_do_not_change_the_hash()
    {
        var hash = InstanceConfigHash.Compute(Yaml);

        Assert.Equal(hash, InstanceConfigHash.Compute(Yaml.Replace("\n", "\r\n", StringComparison.Ordinal)));
        Assert.Equal(hash, InstanceConfigHash.Compute("﻿" + Yaml));
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }

    [Fact]
    public void Any_other_change_does()
    {
        Assert.NotEqual(InstanceConfigHash.Compute(Yaml), InstanceConfigHash.Compute(Yaml + "# a comment\n"));
    }

    [Fact]
    public void Normalize_gives_what_is_stored_and_committed() =>
        Assert.Equal(Yaml, InstanceConfigHash.Normalize("﻿" + Yaml.Replace("\n", "\r\n", StringComparison.Ordinal)));
}
