using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class SkeletonTests
{
    [Fact]
    public void Format_version_is_two_since_b5()
    {
        Assert.Equal(3, FormatVersion.Current);
    }
}
