using Unicomp.Core.Serialization;

namespace Unicomp.Core.Tests;

public class SkeletonTests
{
    [Fact]
    public void Format_version_is_three_since_several_boards_and_loose_pieces()
    {
        Assert.Equal(3, FormatVersion.Current);
    }
}
