using System.Globalization;
using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The player body a count's trials ran with (plan 13.105 ruling 2): the jump, step, gap and head-room rows name the
/// body the lab measured; a caller stating another body reads open with the sentence saying which body was measured; a caller
/// stating no body reads the row as before, with the body named.</summary>
public partial class AccessCalibrationTests
{
    /// <summary>The lab's player as its games recorded it (lab/RESULTS-interim.md "Setup", lab/HANDBACK-C1.md, -C1S, -C2, -C2S):
    /// a Nord, race 0x00013746, scale 1.03, height 128.</summary>
    static readonly AccessPlayerBody LabPlayer = new("Nord", "0x00013746", 1.03f, 128f);
    const string LabPlayerWords = "a Nord (race 0x00013746) at scale 1.03 and height 128";

    static JsonObject PlayerJson(AccessPlayerBody b) =>
        new() { ["race"] = b.Race, ["raceForm"] = b.RaceForm, ["scale"] = b.Scale, ["height"] = b.Height };

    /// <summary>The shipped row <paramref name="id"/> with every count given <paramref name="player"/> (a fresh copy each).</summary>
    static string EveryCountWith(string id, Func<JsonObject> player) =>
        ShippedWith(id, o => { foreach (var c in o["counts"]!.AsArray()) c!.AsObject()["player"] = player(); });

    static string N(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    [Fact]
    public void A_stated_player_body_reads_the_row_as_before_when_it_is_the_measured_one_and_open_when_it_is_another()
    {
        string id = AccessBehaviours.PlayerJumpGap;
        var cal = ReadOrFail(EveryCountWith(id, () => PlayerJson(LabPlayer)));
        var none = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run));
        Assert.True(none.Band.Generous is not null && none.Band.Strict is not null, $"the test needs both ends of '{id}' settled: {none.Band}");
        string named = $"The lab's player in the trials of '{Q(id)}': {LabPlayerWords} (games ";
        // no body stated: the row as before, with the measured body named in the answer and on the scope of each settled end
        Assert.StartsWith(named, none.PlayerBody);
        Assert.StartsWith(named, cal.ForVerdict(id).PlayerBody);
        Assert.Equal((LabPlayer, LabPlayer), (none.GenerousScope?.Player, none.StrictScope?.Player));
        var plain = AccessCalibration.ReadFile(ShippedPath).ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run));
        Assert.Equal((plain.Band, plain.GenerousHeldOpen, plain.StrictHeldOpen), (none.Band, none.GenerousHeldOpen, none.StrictHeldOpen));
        // the same body, its form id written either way: as before
        foreach (var same in new[] { LabPlayer, LabPlayer with { RaceForm = "0x13746" } })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run, Player: same));
            Assert.Equal((none.Band, none.GenerousHeldOpen, none.StrictHeldOpen, none.GenerousScope, none.StrictScope),
                         (v.Band, v.GenerousHeldOpen, v.StrictHeldOpen, v.GenerousScope, v.StrictScope));
            Assert.StartsWith(named, v.PlayerBody);
        }
        // another body: open, with the sentence that names the body measured and the body stated
        foreach (var other in new[] { LabPlayer with { Scale = 1.08f }, LabPlayer with { Race = "High Elf", RaceForm = "0x00013743" }, LabPlayer with { Height = 120f } })
        {
            var v = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run, Player: other));
            Assert.True(new AccessBand(null, false, null, false) == v.Band, $"{other}: '{id}' reads as {v.Band}");
            Assert.Equal($"The generous end {N(none.Band.Generous!.Value)} u of '{Q(id)}' is open for this use: its trials measured the lab's player as {LabPlayerWords}, and this use states {other.Words}.",
                         v.GenerousHeldOpen);
            Assert.Equal($"The strict end {N(none.Band.Strict!.Value)} u of '{Q(id)}' is open for this use: its trials measured the lab's player as {LabPlayerWords}, and this use states {other.Words}.",
                         v.StrictHeldOpen);
            Assert.Equal(((AccessTrialScope?)null, (AccessTrialScope?)null), (v.GenerousScope, v.StrictScope));
            Assert.StartsWith(named, v.PlayerBody);
        }
        // a row whose counts name no player ignores a stated body, as before
        var pick = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal(pick.ForScope(AccessBehaviours.PlayerPickLength, new AccessScopeClaim()).Band,
                     pick.ForScope(AccessBehaviours.PlayerPickLength, new AccessScopeClaim(Player: LabPlayer with { Scale = 1.08f })).Band);
        Assert.Null(pick.ForScope(AccessBehaviours.PlayerPickLength, new AccessScopeClaim()).PlayerBody);
    }

    [Fact]
    public void Trials_whose_player_was_not_recorded_credit_no_stated_body_and_say_why()
    {
        string id = AccessBehaviours.PlayerJumpGap;
        const string note = "the lab's player, race and height not recorded (a test game)";
        var cal = ReadOrFail(EveryCountWith(id, () => new JsonObject { ["note"] = note }));
        var none = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run));
        var plain = AccessCalibration.ReadFile(ShippedPath).ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run));
        Assert.Equal(plain.Band, none.Band);
        Assert.Equal($"The lab's player in the trials of '{Q(id)}': {note}.", none.PlayerBody);
        Assert.Equal(note, none.StrictScope?.PlayerNote);
        var v = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run, Player: LabPlayer));
        Assert.True(new AccessBand(null, false, null, false) == v.Band, $"'{id}' reads as {v.Band}");
        Assert.Equal($"The strict end {N(plain.Band.Strict!.Value)} u of '{Q(id)}' is open for this use: its trials name no one recorded player body ({note}), and this use states {LabPlayerWords}.",
                     v.StrictHeldOpen);
    }

    [Fact]
    public void A_player_body_that_does_not_fit_is_refused()
    {
        string id = AccessBehaviours.PlayerJumpGap;
        string? first = null, second = null;
        string Change(Action<JsonObject> change) => ShippedWith(id, o =>
        {
            var withAt = o["counts"]!.AsArray().Select(n => n!.AsObject()).Where(c => c["at"] is JsonArray { Count: > 0 }).ToList();
            (first, second) = ((string)withAt[0]["class"]!, (string)withAt[1]["class"]!);
            foreach (var c in withAt) c["player"] = PlayerJson(LabPlayer);
            change(withAt[0]);
        });
        string bad(string cls) => Because($"the count '{cls}' of '{id}' states the lab's player without its race, race form (0x and hex digits), scale and height, or a note alone that says why its trials name no one recorded body");
        var noHeight = Change(c => c["player"]!.AsObject().Remove("height"));
        Assert.Equal(bad(first!), Refused(noHeight));
        Assert.Equal(bad(first!), Refused(Change(c => c["player"]!["raceForm"] = "13746")));
        Assert.Equal(bad(first!), Refused(Change(c => c["player"]!["scale"] = 0)));
        Assert.Equal(bad(first!), Refused(Change(c => c["player"]!["note"] = "and a note")));
        Assert.Equal(bad(first!), Refused(Change(c => c["player"] = new JsonObject { ["note"] = " " })));
        // one count at a value without it, where the row's other counts state it
        var missing = ShippedWith(id, o =>
        {
            var withAt = o["counts"]!.AsArray().Select(n => n!.AsObject()).Where(c => c["at"] is JsonArray { Count: > 0 }).ToList();
            second = (string)withAt[1]["class"]!;
            foreach (var c in withAt) c.Remove("player");
            withAt[0]["player"] = PlayerJson(LabPlayer);
        });
        Assert.Equal(Because($"the count '{second}' of '{id}' does not state the lab's player its trials ran with, and other counts of its row do"), Refused(missing));
        // an NPC body and the lab's player on one count
        string? npcClass = null;
        var both = ShippedWith(AccessBehaviours.NpcHeadRoom, o =>
        {
            var c = o["counts"]!.AsArray()[0]!.AsObject();
            npcClass = (string)c["class"]!;
            c["player"] = PlayerJson(LabPlayer);
        });
        Assert.Equal(Because($"the count '{npcClass}' of 'npc.head-room' names both an NPC body and the lab's player"), Refused(both));
    }

    static readonly string[] PlayerBodyRows =
    [
        AccessBehaviours.PlayerStepUp, AccessBehaviours.PlayerStepUpOpenSheet, AccessBehaviours.PlayerBodyHeight, AccessBehaviours.PlayerJumpStandingHeight, AccessBehaviours.PlayerJumpRunningHeight,
        AccessBehaviours.PlayerJumpGap, AccessBehaviours.PlayerGapWithoutJump, AccessBehaviours.PlayerFloorSeam, AccessBehaviours.PlayerJumpCeiling,
        AccessBehaviours.PlayerJumpStepLanding, AccessBehaviours.PlayerJumpStepRoof, AccessBehaviours.PlayerJumpRunUp, AccessBehaviours.PlayerJumpGapRunUp,
        AccessBehaviours.PlayerFloorGap, AccessBehaviours.PlayerJumpRoofedLedge, AccessBehaviours.PlayerUseDoor, AccessBehaviours.PlayerUseSeat,
    ];

    [Fact]
    public void The_jump_step_gap_and_head_room_rows_name_the_lab_player_each_game_recorded()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        // exactly these rows name the lab's player
        Assert.Equal(PlayerBodyRows.Order(StringComparer.Ordinal), cal.Entries.Values.Where(e => e.PlayerBody is not null).Select(e => e.Id).Order(StringComparer.Ordinal));
        int endsRead = 0;
        foreach (var id in PlayerBodyRows)
        {
            var e = cal.Entry(id);
            foreach (var c in e.Counts.Where(k => k.Games.Count > 0))
            {
                var games = c.Games.Select(g => g.Game).ToList();
                if (c.Class.Contains("player scale 0.95 and 1.08", StringComparison.Ordinal))
                {
                    Assert.Null(c.Player);
                    Assert.Contains("resized to scale 0.95 for one attempt and to scale 1.08 for the other", c.PlayerNote, StringComparison.Ordinal);
                }
                else Assert.Equal(LabPlayer, c.Player);
            }
            foreach (var pace in new AccessPace?[] { null, AccessPace.Walk, AccessPace.Run, AccessPace.Sprint, AccessPace.Standing })
            {
            var claim = new AccessScopeClaim(Holds: AccessScopeConditions.All, LedgeHeight: e.AppliesTo?.LedgeHeight?.Low, TopDepth: e.AppliesTo?.TopDepth?.Low, Pace: pace);
            var none = cal.ForScope(id, claim);
            var same = cal.ForScope(id, claim with { Player = LabPlayer });
            var other = cal.ForScope(id, claim with { Player = LabPlayer with { Race = "High Elf", RaceForm = "0x00013743", Scale = 1.08f } });
            Assert.Equal(e.PlayerBody, none.PlayerBody);
            Assert.Equal(e.PlayerBody, same.PlayerBody);
            // another body: every end open, with the sentence naming the body measured
            Assert.True(other.Band.Generous is null && other.Band.Strict is null && other.StrictEntries.Count == 0, $"{id}: another body reads {other.Band}");
            // the same body: an end settled on the lab's player's counts reads as before; one settled only on trials whose player was
            // not recorded is open, and says why
            foreach (var (side, end, by, one, sameEnd, sameHeld) in new[]
            {
                ("generous", none.Band.Generous, none.GenerousSettledBy, none.GenerousScope, same.Band.Generous, same.GenerousHeldOpen),
                ("strict", none.Band.Strict, none.StrictSettledBy, none.StrictScope, same.Band.Strict, same.StrictHeldOpen),
            })
            {
                if (end is null) { Assert.Null(sameEnd); continue; }
                var scopes = by.Count > 0 ? by : one is null ? [] : new[] { one };
                if (scopes.Any(s => s.Player == LabPlayer)) Assert.Equal(end, sameEnd);
                else
                {
                    Assert.Null(sameEnd);
                    Assert.Contains("its trials name no one recorded player body", sameHeld, StringComparison.Ordinal);
                }
                Assert.Contains("its trials", side == "generous" ? other.GenerousHeldOpen : other.StrictHeldOpen, StringComparison.Ordinal);
                endsRead++;
            }
            }
        }
        Assert.True(endsRead >= 20, $"only {endsRead} settled ends were read for the lab's player");
        // pins: games c3 and c3c recorded the same body in their own start-up step, so the 60 u step reads as before for it
        var step = cal.ForScope(AccessBehaviours.PlayerJumpStepLanding, new AccessScopeClaim(TopDepth: 63.988f, LedgeHeight: 60, Pace: AccessPace.Standing));
        var stepSame = cal.ForScope(AccessBehaviours.PlayerJumpStepLanding, new AccessScopeClaim(TopDepth: 63.988f, LedgeHeight: 60, Pace: AccessPace.Standing, Player: LabPlayer));
        Assert.Equal((64f, 64f), (step.Band.Strict, stepSame.Band.Strict));
        Assert.Equal($"The lab's player in the trials of '{Q("player.jump.step-landing")}': {LabPlayerWords} (games c3, c3c, c4a2, c4b).", step.PlayerBody);
        // the 0.95 and 1.08 attempts are named apart in the step-up row's answer
        Assert.Contains("resized to scale 0.95", cal.ForScope(AccessBehaviours.PlayerStepUp, new AccessScopeClaim()).PlayerBody, StringComparison.Ordinal);
        // the gap and the body height's generous end rest on the lab's player: as before for that body
        foreach (var id in new[] { AccessBehaviours.PlayerJumpGap, AccessBehaviours.PlayerJumpRunningHeight })
        {
            var a = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run));
            var b = cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run, Player: LabPlayer));
            Assert.Equal((a.Band, a.GenerousHeldOpen, a.StrictHeldOpen), (b.Band, b.GenerousHeldOpen, b.StrictHeldOpen));
            Assert.StartsWith($"The lab's player in the trials of '{Q(id)}': {LabPlayerWords} (games ", a.PlayerBody);
        }
        Assert.Equal(140f, cal.ForScope(AccessBehaviours.PlayerBodyHeight, new AccessScopeClaim(Player: LabPlayer)).Band.Generous);
    }
}
