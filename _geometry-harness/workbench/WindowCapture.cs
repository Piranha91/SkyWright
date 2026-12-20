using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Workbench;

/// <summary>A picture of the workbench window as the modder sees it: the WPF content (tabs, banner, status bar) rendered by
/// WPF, with the scene's own frame placed where the view sits. WPF cannot render the native GL child window and Win32
/// PrintWindow returned a blank window here (stage 4, run 1), so the picture is a composite, and is called one.</summary>
internal static class WindowCapture
{
    /// <summary>Save the window's content alone (no scene view: the launcher before a run) as PNG; returns its size in device pixels.</summary>
    internal static (int W, int H) SaveWindow(Window window, string path)
    {
        if (window.Content is not FrameworkElement content || content.ActualWidth <= 0)
            throw new InvalidOperationException("the workbench window has no laid-out content yet, so it cannot be captured.");
        var dpi = VisualTreeHelper.GetDpi(window);
        int w = (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX), h = (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY);
        var ui = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
            dc.DrawRectangle(window.Background ?? Brushes.White, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
        ui.Render(dv);                                    // the window's background first, then its content at its own size
        ui.Render(content);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var f = File.Create(path);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(ui));
        enc.Save(f);
        return (w, h);
    }

    /// <summary>Save the composite as PNG; returns its size in device pixels.</summary>
    internal static (int W, int H) SaveComposite(Window window, FrameworkElement viewSlot, string viewPng, string path)
    {
        // Cell streaming can finish between layout passes. Paint the current selection
        // and legend beside the current frame, including a partner in a neighbouring cell.
        window.UpdateLayout();
        if (window.Content is not FrameworkElement content || content.ActualWidth <= 0)
            throw new InvalidOperationException("the workbench window has no laid-out content yet, so it cannot be captured.");
        var dpi = VisualTreeHelper.GetDpi(window);
        int w = (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX), h = (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY);
        var ui = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        ui.Render(content);
        var view = new BitmapImage();
        view.BeginInit(); view.CacheOption = BitmapCacheOption.OnLoad; view.UriSource = new Uri(Path.GetFullPath(viewPng)); view.EndInit();
        var at = viewSlot.TranslatePoint(new Point(0, 0), content);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            // The window's own background first: WPF renders unpainted areas transparent, which a PNG viewer shows black.
            dc.DrawRectangle(window.Background ?? Brushes.White, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            dc.DrawImage(ui, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            dc.DrawImage(view, new Rect(at, new Size(viewSlot.ActualWidth, viewSlot.ActualHeight)));
        }
        var all = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        all.Render(dv);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var f = File.Create(path);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(all));
        enc.Save(f);
        return (w, h);
    }

    /// <summary>Save the screen's pixels over <paramref name="window"/>'s client area as PNG, as the screen shows them: an open
    /// menu or submenu (its own popup window) is in the picture. What covers the window on screen is in it too, so the window
    /// is brought to the front first. Returns the size in device pixels.</summary>
    internal static (int W, int H) SaveScreenArea(Window window, string path, params (int L, int T, int R, int B)[] alsoShow)
    {
        if (window.ActualWidth <= 0 || PresentationSource.FromVisual(window) is null)
            throw new InvalidOperationException("the window is not on screen, so its area cannot be captured.");
        var tl = window.PointToScreen(new Point(0, 0));
        var br = window.PointToScreen(new Point(((FrameworkElement)window.Content).ActualWidth, ((FrameworkElement)window.Content).ActualHeight));
        int l = (int)tl.X, t = (int)tl.Y, r = (int)Math.Ceiling(br.X), b = (int)Math.Ceiling(br.Y);
        foreach (var a in alsoShow) { l = Math.Min(l, a.L); t = Math.Min(t, a.T); r = Math.Max(r, a.R); b = Math.Max(b, a.B); }
        // only what is on a screen: the virtual screen (every monitor) bounds the copy
        int vl = GetSystemMetrics(76), vt = GetSystemMetrics(77), vr = vl + GetSystemMetrics(78), vb = vt + GetSystemMetrics(79);
        l = Math.Max(l, vl); t = Math.Max(t, vt); r = Math.Min(r, vr); b = Math.Min(b, vb);
        if (r <= l || b <= t) throw new InvalidOperationException("the window is outside every screen, so its area cannot be captured; move it onto a screen and capture again.");
        int x = l, y = t, w = r - l, h = b - t;
        IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen), bmp = CreateCompatibleBitmap(screen, w, h);
        try
        {
            var old = SelectObject(mem, bmp);
            // CAPTUREBLT: layered windows (a popup with transparency) are copied too
            if (!BitBlt(mem, 0, 0, w, h, screen, x, y, 0x00CC0020 | 0x40000000)) throw new InvalidOperationException("the screen could not be copied.");
            SelectObject(mem, old);
            var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var f = File.Create(path);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(src));
            enc.Save(f);
            return (w, h);
        }
        finally { DeleteObject(bmp); DeleteDC(mem); ReleaseDC(IntPtr.Zero, screen); }
    }

    /// <summary>The open popup that holds <paramref name="content"/> (a menu, a submenu) brought to the top of the screen without
    /// taking the focus, for a screen copy: a tool opens it in a program Windows may not count as the one in front, where it
    /// can sit under other windows. Returns its window, its screen rectangle, and what the screen showed at its middle before
    /// and after; null when it has no window on screen.</summary>
    internal static (IntPtr Hwnd, (int L, int T, int R, int B) Rect, string Before, string After)? RaiseOnScreen(Visual content)
    {
        if (PresentationSource.FromVisual(content) is not System.Windows.Interop.HwndSource src) return null;
        var hwnd = src.Handle;
        if (!IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var rc)) return null;
        string Seen()
        {
            var at = GetAncestor(WindowFromPoint(new POINT { X = (rc.L + rc.R) / 2, Y = (rc.T + rc.B) / 2 }), 2);
            if (at == hwnd) return "the menu";
            var title = new System.Text.StringBuilder(256); GetWindowText(at, title, title.Capacity);
            GetWindowThreadProcessId(at, out var pid);
            return pid == (uint)Environment.ProcessId ? $"this program's window '{title}'" : $"another program's window '{title}' (process {pid})";
        }
        var before = Seen();
        SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);   // topmost; no move, size or focus; shown
        return (hwnd, (rc.L, rc.T, rc.R, rc.B), before, Seen());
    }

    /// <summary>Undo <see cref="RaiseOnScreen"/>: the popup is no longer kept above every window.</summary>
    internal static void Lower(IntPtr hwnd) => SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hWnd, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int GetWindowText(IntPtr hWnd, System.Text.StringBuilder s, int max);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hWnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr hdc);
}
