using System.Text.Json;
using RunControl;
using Xunit;

namespace HousecarlIntegration.Tests;

public sealed class RecordReaderTransportTests
{
    const string Call = "{\"jsonrpc\":\"2.0\",\"id\":\"first\",\"method\":\"tools/call\",\"params\":{\"name\":\"housecarl_records\",\"arguments\":{}}}";
    const string Next = "{\"jsonrpc\":\"2.0\",\"id\":37,\"method\":\"initialize\",\"params\":{}}";

    [Fact]
    public void Unexpected_request_failure_answers_its_id_and_next_request_succeeds()
    {
        var wire = new FaultWire(new IOException("destination locked\r\nby another writer"));
        using var output = new StringWriter();
        using var diagnostics = new StringWriter();
        int code = RecordReader.Serve(wire, new StringReader(Call + "\n" + Next + "\n"), output, diagnostics);
        Assert.Equal(0, code);
        var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        Assert.Equal("first", first.RootElement.GetProperty("id").GetString());
        var result = first.RootElement.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean());
        string text = result.GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.Contains("housecarl_records", text);
        Assert.Contains("destination locked", text);
        Assert.Contains("retry", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('\n', text);
        using var next = JsonDocument.Parse(lines[1]);
        Assert.Equal(37, next.RootElement.GetProperty("id").GetInt32());
        Assert.True(wire.Closed);
    }

    [Fact]
    public void Fatal_failure_names_the_reason_before_exit_and_closes_the_conversation()
    {
        // An injected exception, never an allocation or a real machine memory failure.
        var wire = new FaultWire(new OutOfMemoryException("controlled allocation failure"));
        using var output = new StringWriter();
        using var diagnostics = new StringWriter();
        int code = RecordReader.Serve(wire, new StringReader(Call + "\n" + Next + "\n"), output, diagnostics);
        Assert.Equal(2, code);
        Assert.Contains("controlled allocation failure", diagnostics.ToString());
        using var reply = JsonDocument.Parse(output.ToString());
        Assert.Equal("first", reply.RootElement.GetProperty("id").GetString());
        Assert.Contains("controlled allocation failure", reply.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Equal(1, wire.Sends);
        Assert.True(wire.Closed);
    }

    [Fact]
    public void A_failed_notification_has_no_reply_and_the_next_request_succeeds()
    {
        var wire = new FaultWire(new ArgumentException("controlled notification failure"));
        using var output = new StringWriter();
        using var diagnostics = new StringWriter();
        int code = RecordReader.Serve(wire,
            new StringReader("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}\n" + Next + "\n"),
            output, diagnostics);
        Assert.Equal(0, code);
        using var reply = JsonDocument.Parse(output.ToString());
        Assert.Equal(37, reply.RootElement.GetProperty("id").GetInt32());
        Assert.True(wire.Closed);
    }

    sealed class FaultWire(Exception failure) : IReaderWire
    {
        readonly Queue<string> answers = new();
        public int Sends;
        public bool Closed;
        public void Send(string text)
        {
            if (++Sends == 1) throw failure;
            using var request = JsonDocument.Parse(text);
            answers.Enqueue(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = request.RootElement.GetProperty("id"), result = new { ok = true } }));
        }
        public string? ReadLine() => answers.TryDequeue(out var answer) ? answer : null;
        public void Close() => Closed = true;
    }
}
