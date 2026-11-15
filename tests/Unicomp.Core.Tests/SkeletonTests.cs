using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class SkeletonTests
{
    [Fact]
    public void Format_version_is_four_since_the_mechanics_section()
    {
        Assert.Equal(4, FormatVersion.Current);
    }
}
