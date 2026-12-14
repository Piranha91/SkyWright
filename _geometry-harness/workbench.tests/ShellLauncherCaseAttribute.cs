using System.Collections;
using System.Reflection;
using Workbench;
using Xunit;
using Xunit.Sdk;

[assembly: WorkbenchTests.ShellLauncherCase]

namespace WorkbenchTests;

/// <summary>Per test, including each theory case: shared launcher state belongs to the UI thread, not a collection's
/// lifetime. Both collections use it. Keep this reset test-only, and preserve the app's original event wiring.</summary>
public sealed class ShellLauncherCaseAttribute : BeforeAfterTestAttribute
{
    const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
    string? _settings;
    string? _scratch;
    Dictionary<string, string?>? _environment;
    List<(FieldInfo Field, object? Owner, object? Value)>? _events;

    public override void Before(MethodInfo methodUnderTest)
    {
        var collection = methodUnderTest.DeclaringType?.GetCustomAttributesData()
            .FirstOrDefault(a => a.AttributeType == typeof(CollectionAttribute))?.ConstructorArguments.FirstOrDefault().Value;
        if (collection is not ("Shell" or "palette")) return;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            _environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
                .Where(e => TestVariable((string)e.Key)).ToDictionary(e => (string)e.Key, e => (string?)e.Value);
            _events = new[] { typeof(Launcher), typeof(ViewChoices), typeof(Palette), typeof(ViewGestures), typeof(WeatherChoice) }
                .SelectMany(t => t.GetFields(Fields)).Where(f => typeof(Delegate).IsAssignableFrom(f.FieldType))
                .Where(f => f.IsStatic || f.DeclaringType == typeof(Launcher))
                .Select(f => (f, f.IsStatic ? null : (object?)Shell.Launcher, f.GetValue(f.IsStatic ? null : Shell.Launcher))).ToList();
            _settings = Shell.Launcher.SettingsPath;
            _scratch = Path.Combine(Path.GetTempPath(), "sw-shell-case-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_scratch);
            Shell.Launcher.SettingsPath = Path.Combine(_scratch, LauncherSettings.FileName);
            ResetLauncher();
        });
    }

    public override void After(MethodInfo methodUnderTest)
    {
        if (_scratch is null) return;
        try
        {
            ShellCollection.Ui.Value.Invoke(() =>
            {
                // Restore subscriptions before reset can notify listeners left by a failed case.
                foreach (var (field, owner, value) in _events!) field.SetValue(owner, value);
                ResetLauncher();
                Shell.Launcher.SettingsPath = _settings!;
                var names = Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(TestVariable)
                    .Concat(_environment!.Keys).Distinct().ToArray();
                foreach (var name in names) Environment.SetEnvironmentVariable(name, _environment.GetValueOrDefault(name));
            });
        }
        finally
        {
            Directory.Delete(_scratch, recursive: true);
            _scratch = null; _events = null; _environment = null;
        }
    }

    static bool TestVariable(string name) => name.StartsWith("WB_", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("SKYWRIGHT_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("HC_", StringComparison.OrdinalIgnoreCase);

    static void ResetLauncher()
    {
        var l = Shell.Launcher;
        foreach (var (name, value) in new (string, object?)[] { (nameof(Launcher.Mode), "free"), (nameof(Launcher.Instance), null),
            (nameof(Launcher.Profile), null), (nameof(Launcher.Game), null), (nameof(Launcher.Output), null),
            (nameof(Launcher.WorkFolder), null), (nameof(Launcher.WorkFolderChosen), false) })
            typeof(Launcher).GetProperty(name, Fields)!.SetValue(l, value);
        typeof(Launcher).GetField("_folders", Fields)!.SetValue(l, null);
        l.Mods.Clear();
        l.NewSession();
    }
}
