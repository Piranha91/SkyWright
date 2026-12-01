using System.Text.Json;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class NamedServerToolsTests
{
    [Fact]
    public async Task The_named_stdio_server_supplies_its_schemas_and_only_tools_list_is_asked()
    {
        string root = Path.Combine(Path.GetTempPath(), "sw-tools-list-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string fixture = Path.Combine(root, "tools.json"), script = Path.Combine(root, "server.py"), trace = Path.Combine(root, "trace.jsonl");
            using (var input = typeof(NamedServerToolsTests).Assembly.GetManifestResourceStream("skill-tools.json")!)
            using (var output = File.Create(fixture)) input.CopyTo(output);
            File.WriteAllText(script, """
                import json,os,sys
                from pathlib import Path
                tools=json.loads(Path(sys.argv[1]).read_text(encoding='utf-8'))['tools']
                trace=Path(sys.argv[2])
                with trace.open('a',encoding='utf-8') as f:f.write(json.dumps({'env':os.getenv('SW_SCHEMA_TOKEN')})+'\n')
                for line in sys.stdin:
                    m=json.loads(line)
                    with trace.open('a',encoding='utf-8') as f:f.write(json.dumps({'method':m['method']})+'\n')
                    if 'id' not in m:continue
                    if m['method']=='initialize':r={'protocolVersion':m['params']['protocolVersion'],'capabilities':{'tools':{}},'serverInfo':{'name':'controlled-schema-provider','version':'1'}}
                    elif m['method']=='tools/list':r={'tools':tools}
                    else:
                        print(json.dumps({'jsonrpc':'2.0','id':m['id'],'error':{'code':-32601,'message':'only tools/list is allowed'}}),flush=True)
                        continue
                    print(json.dumps({'jsonrpc':'2.0','id':m['id'],'result':r}),flush=True)
                """);
            string launch = Path.Combine(root, "launch.json");
            File.WriteAllText(launch, JsonSerializer.Serialize(new
            {
                command = "python", args = new[] { script, fixture, trace }, env = new Dictionary<string, string> { ["SW_SCHEMA_TOKEN"] = "descriptor-value" },
            }));
            var got = await NamedServerTools.ReadAsync(launch, allowLaunch: true);
            using var expected = JsonDocument.Parse(File.ReadAllText(fixture));
            var schemas = NamedServerTools.FromJson(expected.RootElement).Schemas;
            Assert.Null(got.UncheckedReason);
            Assert.Equal(schemas.Keys.Order(), got.Schemas.Keys.Order());
            foreach (var (name, schema) in schemas) Assert.Equal(JsonSerializer.Serialize(schema), JsonSerializer.Serialize(got.Schemas[name]));
            var lines = File.ReadAllLines(trace).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToArray();
            Assert.Equal("descriptor-value", lines[0].GetProperty("env").GetString());
            var methods = lines.Skip(1).Select(l => l.GetProperty("method").GetString()).ToArray();
            Assert.Contains("initialize", methods);
            Assert.Contains("tools/list", methods);
            Assert.DoesNotContain("tools/call", methods);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public async Task A_named_but_missing_launch_is_a_failure_not_an_unchecked_success()
    {
        string missing = Path.Combine(Path.GetTempPath(), "sw-missing-launch-" + Guid.NewGuid().ToString("N") + ".json");
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => NamedServerTools.ReadAsync(missing, allowLaunch: true));
        Assert.Contains("tools/list could not be read", ex.Message);
        Assert.Contains("WB_HOUSECARL_LAUNCH", ex.Message);
        Assert.Contains(Path.GetFileName(missing), ex.Message);
        Assert.DoesNotContain("\n", ex.Message);
    }

    [Fact]
    public async Task A_client_entry_alone_does_not_opt_the_test_into_launching_it()
    {
        var result = await NamedServerTools.ReadAsync("this-descriptor-must-not-be-opened.json");
        Assert.Empty(result.Schemas);
        Assert.Contains("SKYWRIGHT_TEST_NAMED_SERVER=1", result.UncheckedReason);
    }
}
