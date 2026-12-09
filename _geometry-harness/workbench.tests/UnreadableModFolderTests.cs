using System.Security.AccessControl;
using System.Security.Principal;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>R94: a mod folder that cannot be read is said in SkyWright.Core's one sentence on the Start tab, never shown as a
/// mod with no plugins that ticks like any other. The folder is made unreadable by denying this user the right to list it.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class UnreadableModFolderTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-wb-r94-" + Guid.NewGuid().ToString("N"));
    string Inst => Path.Combine(_root, "inst");
    string Locked => Path.Combine(Inst, "mods", "Locked");
    readonly FileSystemAccessRule _deny = new(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);

    public UnreadableModFolderTests()
    {
        foreach (var d in new[] { "inst/profiles/P", "inst/mods/Locked", "inst/mods/Open", "inst/overwrite", "inst/Data" }) Directory.CreateDirectory(Path.Combine(_root, d));
        File.WriteAllText(Path.Combine(Inst, "ModOrganizer.ini"), "[General]\nselected_profile=@ByteArray(P)\n");
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "modlist.txt"), new[] { "+Locked", "+Open" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "loadorder.txt"), new[] { "Locked.esp", "Open.esp" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "plugins.txt"), new[] { "*Locked.esp", "*Open.esp" });
        File.WriteAllText(Path.Combine(Locked, "Locked.esp"), "x");
        File.WriteAllText(Path.Combine(Inst, "mods", "Open", "Open.esp"), "x");
        var info = new DirectoryInfo(Locked);
        var sec = info.GetAccessControl();
        sec.AddAccessRule(_deny);
        info.SetAccessControl(sec);
    }

    public void Dispose()
    {
        try { var info = new DirectoryInfo(Locked); var sec = info.GetAccessControl(); sec.RemoveAccessRule(_deny); info.SetAccessControl(sec); } catch { }
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void R94_a_mod_folder_that_cannot_be_read_is_said_and_cannot_be_ticked()
    {
        var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
        l.OpenProfileAsync("free", Inst, "P", Inst).GetAwaiter().GetResult();
        var locked = l.Mods.Single(m => m.Name == "Locked");
        Assert.Empty(locked.Plugins);
        Assert.StartsWith($"the folder {Locked} cannot be read (", locked.Unreadable);
        Assert.EndsWith("); check that Windows lets you open it, then try again.", locked.Unreadable);
        var refused = Assert.Throws<InvalidOperationException>(() => l.SelectMods(new[] { "Locked" }, "add"));
        Assert.Equal(locked.Unreadable, refused.Message);
        Assert.False(locked.Selected);
        Assert.Null(l.Mods.Single(m => m.Name == "Open").Unreadable);   // the other folder reads as before
    }
}
