using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Mutagen.Bethesda.Plugins;

namespace Workbench;

/// <summary>The state tools' verb "parents" (an AI driving the app, or a live capture): the record conflict view as the
/// modder uses it. op open (ref: the record) opens it as "Parent records" or "Cell record" does; take (ref, plugin, search:
/// the property, or "all") makes the click's or the right-click menu's choice; undo_all; menu (ref, plugin, search) opens a
/// value's right-click menu and its "Make PLUGIN the winner for" entries and writes both to path (a .png, beside it the
/// entries' picture, and the screen over the record window with the menu and submenu open); capture (ref, path) writes the
/// record view's window; window_menu (search, path) opens the menu of a button in the main window whose tip or entries hold
/// the text, as its click does, and writes the screen over the main window with it open. Its arguments are documented with the state
/// tools' (StateTools.Act). It writes no patch: every choice it makes is the view's own, and a write goes through the
/// commit and its gate.</summary>
internal static class ParentRecordTools
{
    /// <summary>The verb's ops; none of them writes.</summary>
    internal static readonly string[] Ops = { "open", "take", "undo_all", "menu", "capture", "window_menu" };

    internal static async Task<string> ActAsync(string? op, string? record, string? plugin, string? property, string? path)
    {
        var verb = (op ?? "").Trim().ToLowerInvariant();
        if (!Ops.Contains(verb)) throw new InvalidOperationException("parents takes op open, take, undo_all, menu, capture or window_menu.");
        if (verb == "window_menu") return await WindowMenuAsync(property, path);
        if (!FormKey.TryFactory(record, out var key)) throw new InvalidOperationException("parents needs ref, the record as XXXXXX:Plugin.esp.");
        switch (verb)
        {
            case "open":
                if (Shell.Current is not { } host) throw new InvalidOperationException("no scene is open; open a conflict row first.");
                await host.OpenParentRecordAsync(key);
                return RecordConflictWindow.Find(key) is { } opened ? $"the record view for {opened.View.State.Title} is open" : Shell.BannerText;
        }
        var (window, view) = RecordConflictWindow.Find(key) ?? throw new InvalidOperationException($"no record view of {key} is open; open it with op open first.");
        switch (verb)
        {
            case "take":
                if (plugin is null || property is null) throw new InvalidOperationException("take needs plugin and search (the property, or all).");
                await (property == "all" ? view.TakeAll(plugin) : view.Take(property, plugin));
                return view.Said ?? $"took {plugin}'s value for {property}";
            case "undo_all":
                await view.UndoAll();
                return view.Said ?? "every choice for the record was undone";
            case "capture":
                if (path is null) throw new InvalidOperationException("capture needs path, an absolute .png path.");
                window.UpdateLayout();
                var (w, h) = WindowCapture.SaveWindow(window, path);
                return $"record view captured ({w}x{h}) to {path}";
            case "menu":
            {
                if (plugin is null || property is null || path is null) throw new InvalidOperationException("menu needs plugin, search (the property) and path.");
                window.Activate();
                // every row, so every value has its menu (a record no plugin changed shows none under "Rows that differ")
                if (!view.State.AllRows) { view.State.AllRows = true; view.Refresh(); window.UpdateLayout(); }
                var menu = view.OpenMenu(property, plugin)
                           ?? throw new InvalidOperationException($"{plugin}'s value of {property} has no right-click menu in the view; values with one: {string.Join(", ", view.MenuCells.Take(12))}.");
                var raised = new List<IntPtr>();
                try
                {
                    await KeepOpenAsync(menu);   // OpenMenu opened it under the value
                    Save(menu, path);
                    FrameworkElement? entries = null;
                    if (menu.Items[0] is MenuItem head)
                    {
                        head.IsSubmenuOpen = true;
                        await Task.Delay(500);
                        if (head.Template.FindName("PART_Popup", head) is Popup { Child: FrameworkElement e }) Save(entries = e, Path.ChangeExtension(path, null) + "-entries.png");
                    }
                    // as the screen shows it: the record window's area, and the menu and its submenu wherever they opened
                    var rects = new List<(int, int, int, int)>();
                    foreach (var popup in new FrameworkElement?[] { menu, entries })
                        if (popup is not null && WindowCapture.RaiseOnScreen(popup) is { } on) { raised.Add(on.Hwnd); rects.Add(on.Rect); }
                    WindowCapture.SaveScreenArea(window, Path.ChangeExtension(path, null) + "-screen.png", rects.ToArray());
                    string words = string.Join(" | ", menu.Items.OfType<MenuItem>().SelectMany(m => new[] { m.Header?.ToString() ?? "" }.Concat(m.Items.OfType<MenuItem>().Select(s => "  " + s.Header))));
                    return $"menu captured to {path}: {words}";
                }
                finally { foreach (var hwnd in raised) WindowCapture.Lower(hwnd); menu.IsOpen = false; menu.StaysOpen = false; }
            }
            default: throw new InvalidOperationException("parents takes op open, take, undo_all, menu or capture.");
        }
    }

    /// <summary>window_menu: the menu of the main window's button whose tip holds <paramref name="tip"/>, opened as its click
    /// opens it, and the screen over the main window written to <paramref name="path"/> while it is open.</summary>
    static async Task<string> WindowMenuAsync(string? tip, string? path)
    {
        if (tip is null || path is null) throw new InvalidOperationException("window_menu needs search (words of the button's tip) and path.");
        var main = Shell.Window ?? throw new InvalidOperationException("the workbench window is not open.");
        static IEnumerable<DependencyObject> All(DependencyObject d)
        {
            yield return d;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) foreach (var c in All(VisualTreeHelper.GetChild(d, i))) yield return c;
        }
        static string Words(Button b) => (b.ToolTip?.ToString() ?? "") + " | " + string.Join(" | ", b.ContextMenu!.Items.OfType<MenuItem>().Select(m => m.Header?.ToString()));
        var withMenus = All(main).OfType<Button>().Where(b => b.ContextMenu is not null && b.IsVisible).ToList();
        var button = withMenus.FirstOrDefault(b => Words(b).Contains(tip, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"no visible button with a menu has '{tip}' in its tip or its entries; those with one: {string.Join("; ", withMenus.Select(Words))}.");
        main.Activate();
        var menu = button.ContextMenu!;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;   // under the button, as its click opens it, not at the mouse, which a tool does not move
        var how = await KeepOpenAsync(menu);
        var raised = default(IntPtr);
        try
        {
            var on = WindowCapture.RaiseOnScreen(menu) ?? throw new InvalidOperationException("the menu is open but has no window on screen, so it cannot be captured; capture again.");
            raised = on.Hwnd;
            if (on.After != "the menu") throw new InvalidOperationException($"the menu is open but {on.After} covers it on screen, so it cannot be captured; close that window and capture again.");
            var (w, h) = WindowCapture.SaveScreenArea(main, path, on.Rect);
            if (!menu.IsOpen) throw new InvalidOperationException("the menu closed before the screen was copied, so the picture does not show it; capture again.");
            return $"the menu of the button '{button.ToolTip ?? button.Content}' captured on screen ({w}x{h}) to {path}, with the menu at {on.Rect} " +
                   $"({how}; the screen showed {on.Before} at the menu's middle before it was raised): {string.Join(" | ", menu.Items.OfType<MenuItem>().Select(m => m.Header))}";
        }
        finally { if (raised != default) WindowCapture.Lower(raised); menu.IsOpen = false; menu.StaysOpen = false; }
    }

    /// <summary>Open <paramref name="menu"/> as a click does and keep it open for a capture. A menu closes when its program
    /// loses the mouse, and a program a tool drives is often not the one in front, so a menu that closes by itself is opened
    /// again held open (the caller sets StaysOpen back). Says which happened.</summary>
    static async Task<string> KeepOpenAsync(ContextMenu menu)
    {
        menu.IsOpen = true;
        await Task.Delay(500);
        if (menu.IsOpen) return "it stayed open by itself";
        menu.StaysOpen = true;
        menu.IsOpen = true;
        await Task.Delay(500);
        if (!menu.IsOpen) throw new InvalidOperationException("the menu closed as soon as it opened, even held open, so it cannot be captured; bring SkyWright's window to the front and capture again.");
        return "it closed at once by itself, so it was opened again held open for the capture";
    }

    static void Save(FrameworkElement e, string path)
    {
        var dpi = VisualTreeHelper.GetDpi(e);
        int w = (int)Math.Ceiling(e.ActualWidth * dpi.DpiScaleX), h = (int)Math.Ceiling(e.ActualHeight * dpi.DpiScaleY);
        if (w <= 0 || h <= 0) throw new InvalidOperationException("the menu is not laid out, so it cannot be captured.");
        var bmp = new RenderTargetBitmap(w, h, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(e);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var f = File.Create(path);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp)); enc.Save(f);
    }
}
