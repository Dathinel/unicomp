using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class SkeletonTests
{
    [Fact]
    public void Format_version_starts_at_one()
    {
        Assert.Equal(1, FormatVersion.Current);
    }
}
