using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class SkeletonTests
{
    [Fact]
    public void Format_version_is_five_since_uid_and_animation()
    {
        Assert.Equal(5, FormatVersion.Current);
    }
}
