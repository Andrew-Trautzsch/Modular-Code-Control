using Mcc.Core;

namespace Mcc.Core.Tests;

public class MccInfoTests
{
    [Fact]
    public void Version_is_populated()
    {
        Assert.False(string.IsNullOrWhiteSpace(MccInfo.Version));
    }
}
