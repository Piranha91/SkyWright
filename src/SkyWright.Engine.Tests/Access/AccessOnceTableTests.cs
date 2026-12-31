using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

public class AccessOnceTableTests
{
    [Fact]
    public void A_second_entry_of_a_key_is_refused_and_named()
    {
        var once = new AccessOnceTable<NotAssessedCode, string> { [NotAssessedCode.NpcShapeUnread] = "one", [NotAssessedCode.NpcNoStart] = "two" };
        Assert.Equal(("one", "two"), (once[NotAssessedCode.NpcShapeUnread], once[NotAssessedCode.NpcNoStart]));
        var e = Assert.Throws<InvalidOperationException>(() => new AccessOnceTable<NotAssessedCode, string> { [NotAssessedCode.NpcShapeUnread] = "one", [NotAssessedCode.NpcShapeUnread] = "two" });
        Assert.Equal("The table has two entries for NpcShapeUnread; join them into one.", e.Message);
    }

}
