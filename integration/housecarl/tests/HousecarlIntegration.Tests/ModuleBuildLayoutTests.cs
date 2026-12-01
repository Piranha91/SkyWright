using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class ModuleBuildLayoutTests
{
    [Fact]
    public void The_module_marker_reads_the_paired_apps_own_rulebook()
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
        using var module = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "housecarl-integration-layout.json")));
        string data = Path.GetFullPath(Path.Combine(root, module.RootElement.GetProperty("appData").GetString()!));
        string appRoot = Path.GetDirectoryName(data)!;
        using var app = JsonDocument.Parse(File.ReadAllText(Path.Combine(appRoot, "skywright-layout.json")));
        Assert.Equal(module.RootElement.GetProperty("configuration").GetString(), app.RootElement.GetProperty("configuration").GetString());
        string corpus = Path.Combine(data, "corpus.json");
        Assert.Equal(Path.GetFullPath(Path.Combine(appRoot, app.RootElement.GetProperty("corpus").GetString()!)), corpus);
        var checkout = new DirectoryInfo(appRoot);
        while (checkout is not null && !File.Exists(Path.Combine(checkout.FullName, "SkyWright.sln"))) checkout = checkout.Parent;
        Assert.NotNull(checkout);
        static string Sha(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));
        Assert.Equal(Sha(Path.Combine(checkout.FullName, "generated", "corpus.json")), Sha(corpus));
    }
}
