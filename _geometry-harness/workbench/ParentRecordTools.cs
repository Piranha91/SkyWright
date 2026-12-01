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
/// entries' picture); capture (ref, path) writes the record view's window. Its arguments are documented with the state
/// tools' (StateTools.Act). It writes no patch: every choice it makes is the view's own, and a write goes through the
/// commit and its gate.</summary>
internal static class ParentRecordTools
{
    /// <summary>The verb's ops; none of them writes.</summary>
    internal static readonly string[] Ops = { "open", "take", "undo_all", "menu", "capture" };

    internal static async Task<string> ActAsync(string? op, string? record, string? plugin, string? property, string? path)
    {
        var verb = (op ?? "").Trim().ToLowerInvariant();
        if (!Ops.Contains(verb)) throw new InvalidOperationException("parents takes op open, take, undo_all, menu or capture.");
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
                var menu = view.OpenMenu(property, plugin) ?? throw new InvalidOperationException($"{plugin}'s value of {property} has no right-click menu in the view.");
                await Task.Delay(300);
                Save(menu, path);
                if (menu.Items[0] is MenuItem head)
                {
                    head.IsSubmenuOpen = true;
                    await Task.Delay(300);
                    if (head.Template.FindName("PART_Popup", head) is Popup { Child: FrameworkElement entries }) Save(entries, Path.ChangeExtension(path, null) + "-entries.png");
                }
                string words = string.Join(" | ", menu.Items.OfType<MenuItem>().SelectMany(m => new[] { m.Header?.ToString() ?? "" }.Concat(m.Items.OfType<MenuItem>().Select(s => "  " + s.Header))));
                menu.IsOpen = false;
                return $"menu captured to {path}: {words}";
            }
            default: throw new InvalidOperationException("parents takes op open, take, undo_all, menu or capture.");
        }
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
