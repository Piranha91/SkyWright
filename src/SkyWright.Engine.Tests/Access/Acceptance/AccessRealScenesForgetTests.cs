using HarnessShared;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

public partial class AccessRealScenesTests
{
    /// <summary>A run that judges room by room lets a room go when it is done with it: the room is read again when it is asked
    /// for again, and every use gets the answer it had.</summary>
    [Fact]
    public void A_room_let_go_is_read_again_and_gives_the_same_answers()
    {
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var (_, real, source, _) = Inputs(s, [s.F.Master, strip]);
        var first = Answers(NpcAccessCheck.Run(real));
        var view = source.Build(AccessArms.Combined, []).View!;
        var held = view.Scene(hall.Cell.ToString());
        Assert.NotNull(held);
        Assert.Same(held, view.Scene(hall.Cell.ToString()));
        source.ForgetRooms();
        Assert.NotSame(held, view.Scene(hall.Cell.ToString()));
        // the check lets each room go itself once its uses are judged, and what a saved result is keyed by stays known
        held = view.Scene(hall.Cell.ToString()); var shapes = ((AccessReadArmView)view).ShapesOf(hall.Cell.ToString());
        Assert.Equal(held!.ShapesRead.Select(x => (x.Path, x.Sha256)), shapes);
        Assert.Equal(first, Answers(NpcAccessCheck.Run(real)));
        Assert.NotSame(held, view.Scene(hall.Cell.ToString()));
        Assert.Equal(first, Answers(NpcAccessCheck.Run(real)));
    }
}
