namespace Mcc.Core.Tests;

public class IdentifiersTests
{
    [Theory]
    [InlineData("security-review", true)]
    [InlineData("pr_review", true)]
    [InlineData("v2", true)]
    [InlineData("Security-Review", false)]
    [InlineData("-leading", false)]
    [InlineData("trailing-", false)]
    [InlineData("double--dash", false)]
    [InlineData("has space", false)]
    [InlineData("", false)]
    public void Slugs(string value, bool expected) => Assert.Equal(expected, Identifiers.IsSlug(value));

    [Theory]
    [InlineData("security-review", true)]
    [InlineData("v2", true)]
    [InlineData("pr_review", false)]       // Agent Skills names don't allow underscores
    [InlineData("Security-Review", false)]
    [InlineData("double--dash", false)]
    [InlineData("../x", false)]
    [InlineData("", false)]
    public void ToolIds(string value, bool expected) => Assert.Equal(expected, Identifiers.IsToolId(value));

    [Fact]
    public void Slugs_have_a_length_limit()
    {
        Assert.True(Identifiers.IsSlug(new string('a', Identifiers.MaxSlugLength)));
        Assert.False(Identifiers.IsSlug(new string('a', Identifiers.MaxSlugLength + 1)));
    }

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("1.3.0-rc.1", true)]
    [InlineData("1.0", false)]
    [InlineData("v1.0.0", false)]
    public void SemVer(string value, bool expected) => Assert.Equal(expected, Identifiers.IsSemVer(value));

    [Theory]
    [InlineData("1.0.0", true)]
    [InlineData("^1.2.0", true)]
    [InlineData("~1.2.0", true)]
    [InlineData("2.x", true)]
    [InlineData(">=1.0.0 <2.0.0", true)]
    [InlineData("latest", false)]
    [InlineData("", false)]
    public void VersionRanges(string value, bool expected) => Assert.Equal(expected, Identifiers.IsVersionRange(value));

    [Theory]
    [InlineData("output.schema.json", true)]
    [InlineData("scripts/check.sh", true)]
    [InlineData(@"scripts\check.sh", true)]
    [InlineData("a/..b/c", true)]
    [InlineData("../x", false)]
    [InlineData("a/../../x", false)]
    [InlineData("/etc/passwd", false)]
    [InlineData(@"C:\x", false)]
    [InlineData("c:x", false)]
    [InlineData("", false)]
    public void SafeRelativePaths(string value, bool expected) => Assert.Equal(expected, Identifiers.IsSafeRelativePath(value));
}
