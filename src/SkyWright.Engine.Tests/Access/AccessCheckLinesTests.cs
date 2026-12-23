using System.Text;
using HarnessShared;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// What the probe prints while the NPC check runs (plan 13.71 (1)): a stubbed check sends its heartbeat and progress through the
// options the probe gives it, and each line is in the output as soon as it is sent (a run stopped from outside still shows its
// last step), not buffered until the end; the counters follow as one JSON object per line.
public class AccessCheckLinesTests
{
    [Fact]
    public void A_stubbed_checks_heartbeat_and_progress_reach_the_output_at_once_and_its_counters_at_the_end()
    {
        var bytes = new MemoryStream();
        var writer = new StreamWriter(bytes, new UTF8Encoding(false)) { AutoFlush = false };
        string Out() => Encoding.UTF8.GetString(bytes.ToArray());
        var lines = new AccessCheckLines(writer, () => new DateTime(2026, 12, 22, 13, 5, 7, 250));
        var options = lines.Options(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(600));
        Assert.Equal(TimeSpan.FromSeconds(3), options.HeartbeatInterval);
        Assert.Equal(TimeSpan.FromSeconds(600), options.Budget);

        // the stubbed check: a heartbeat during a reach, then a use begun and judged
        options.Heartbeat!(new AccessCheckHeartbeat("reach", "combined", "000801:Sf.esm", "sit 000802:Sf.esm", 1234, 5678, 2, 12.5));
        Assert.Equal("13:05:07.250 heartbeat step=reach setup=combined room=000801:Sf.esm use=sit 000802:Sf.esm samples=1234 moves=5678 rooms=2 s=12.5\n",
                     Out().Replace("\r\n", "\n"));
        options.Progress!(new AccessCheckProgress(0, 2, "000801:Sf.esm", "sit 000802:Sf.esm", false));
        options.Progress!(new AccessCheckProgress(1, 2, "000801:Sf.esm", "sit 000802:Sf.esm", true) { Cost = new AccessUseCost(76.04, 1.5, 8, 6, 921330, 1086124, 1) });
        var text = Out().Replace("\r\n", "\n").Split('\n');
        Assert.Equal("13:05:07.250 progress 0/2 room=000801:Sf.esm use=sit 000802:Sf.esm begun", text[1]);
        Assert.Equal("13:05:07.250 progress 1/2 room=000801:Sf.esm use=sit 000802:Sf.esm judged s=76.04 naming=1.50 asked=8 walked=6 samples=921330 moves=1086124 grounds=1", text[2]);

        var work = new AccessSearchWork([new AccessReachWork("combined", "000801:Sf.esm", AccessPass.Strict, 3, 2, 2, 100, 40, 1, 0.5)],
                                        [new AccessRoomRead("combined", "000901:Sf.esm")], 0.25);
        lines.Counters(work, "stopped at the budget, done so far");
        var end = Out().Replace("\r\n", "\n").Split('\n');
        Assert.Equal("13:05:07.250 counters stopped at the budget, done so far: 1 reach rows, 1 rooms read beyond those asked", end[3]);
        Assert.StartsWith("13:05:07.250 counter reach {", end[4]);
        Assert.Contains("\"movesTested\":100", end[4]); Assert.Contains("\"movesRepeated\":40", end[4]); Assert.Contains("\"usesServed\":1", end[4]);
        Assert.Equal("13:05:07.250 counter room-read-beyond {\"setup\":\"combined\",\"cell\":\"000901:Sf.esm\"}", end[5]);
        Assert.Equal("13:05:07.250 counter evidence-seconds 0.25", end[6]);
    }
}
