using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>R20: the 3D view gives the mouse back only when no button is still down, and its own release is not "the view
/// lost the mouse". The message sequences are the ones Windows sends, with their literal MK_ flags.</summary>
public class ViewCaptureTests
{
    static readonly IntPtr Self = new(0x1234), Other = new(0x5678);
    const int MkMiddle = 0x0010, MkRight = 0x0002, MkLeft = 0x0001;

    [Fact]
    public void Tapping_right_during_a_middle_drag_keeps_the_mouse_and_the_drag()
    {
        var c = new ViewCapture();
        // middle down (the view takes the mouse), right down, right up: Windows sends the up with MK_MBUTTON still set
        Assert.False(c.Up(new IntPtr(MkMiddle)));                  // no release, so no WM_CAPTURECHANGED and no stopped drag
        Assert.False(c.Up(new IntPtr(MkMiddle | MkLeft)));         // nor with two others still down
        // middle up, nothing left down: the view releases, and the WM_CAPTURECHANGED its release sends (lParam 0) stops nothing
        Assert.True(c.Up(IntPtr.Zero));
        Assert.False(c.Lost(IntPtr.Zero, Self));
        c.Released();
    }

    [Fact]
    public void Another_window_taking_the_mouse_still_stops_the_drag()
    {
        var c = new ViewCapture();
        Assert.True(c.Lost(Other, Self));                          // another window took it
        Assert.True(c.Lost(IntPtr.Zero, Self));                    // taken away, not by the view's own release (Alt+Tab)
        Assert.False(c.Lost(Self, Self));                          // the view taking it again is no loss
        // after the view's own release has finished, a later loss is a loss again
        Assert.True(c.Up(new IntPtr(0)));
        c.Released();
        Assert.True(c.Lost(IntPtr.Zero, Self));
        Assert.False(c.Up(new IntPtr(MkRight)));
    }
}
