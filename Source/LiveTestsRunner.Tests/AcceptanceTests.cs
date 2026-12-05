using System.Text.Json.Nodes;
using Multiplayer.LiveTestsRunner;
using NUnit.Framework;

namespace LiveTestsRunner.Tests;

public class AcceptanceTests
{
    private static JsonObject Peer() => JsonNode.Parse("""
        {"connected":true,"desynced":false,"simulating":false,"players":["client","host"],
         "map_id":0,"thing_id":42,"zone_id":1,"sequence":3,"stack_count":19,"allows_steel":true,
         "pawns":[{"id":2,"name":"Test Pawn"}],"generated_pawn":null,"second_map_id":-1}
        """)!.AsObject();

    [Test]
    public void MatchingPeersAreAccepted() => Assert.DoesNotThrow(() => Acceptance.AssertPair([Peer(), Peer()]));

    [TestCase("connected", "false")]
    [TestCase("desynced", "true")]
    [TestCase("simulating", "true")]
    [TestCase("players", """["host"]""")]
    public void LocalSuccessIsInsufficient(string field, string value)
    {
        var other = Peer();
        other[field] = JsonNode.Parse(value);
        Assert.Throws<CaseFailure>(() => Acceptance.AssertPair([Peer(), other]));
    }

    [TestCase("thing_id", "99")]
    [TestCase("zone_id", "99")]
    [TestCase("sequence", "0")]
    [TestCase("allows_steel", "false")]
    [TestCase("pawns", """[{"id":2,"name":"Different Pawn"}]""")]
    public void EqualCountsCannotHideDifferentObjects(string field, string value)
    {
        var other = Peer();
        other[field] = JsonNode.Parse(value);
        Assert.Throws<CaseFailure>(() => Acceptance.AssertPair([Peer(), other]));
    }

    [Test]
    public void NetworkErrorsInsideInfoAreNotHidden()
    {
        string[] lines =
        [
            "01:00:00 ERROR unexpected exception",
            "01:00:01  INFO MpServerLog Error: No handler for packet Server_Cursor in state ClientLoading",
            "01:00:02  INFO MPLiveClient Desynced after last valid tick 100: Wrong random state for the world",
        ];
        Assert.That(Acceptance.LoggedErrors(string.Join("\r\n", lines)), Is.EqualTo(lines[..2]));
    }

    [Test]
    public void ErrorsCarryTheirFirstStackFrame()
    {
        var log = "01:00:00 ERROR Root level exception in OnGUI(): System.NullReferenceException: boom\n"
            + "[Ref 1234]\n   at Verse.Prefs.get_UIScale() in Assembly-CSharp.dll\n   at Verse.UI.ApplyUIScale()\n";
        var error = Acceptance.LoggedErrors(log).Single();
        Assert.That(error, Does.EndWith(" | at Verse.Prefs.get_UIScale() in Assembly-CSharp.dll"));
        Assert.That(KnownIssue.Match(KnownIssue.LoadEmbedded(), error)?.Id, Is.EqualTo("startup-scroll-before-prefs"));
        Assert.That(KnownIssue.Match(KnownIssue.LoadEmbedded(),
            "01:00:00 ERROR Root level exception in OnGUI(): System.NullReferenceException: boom | at Mod.Draw()"), Is.Null);
    }

    [Test]
    public void AnsiColorsDoNotHideErrors() =>
        Assert.That(Acceptance.LoggedErrors("\u001b[31m01:00:00 ERROR boom\u001b[0m"), Is.EqualTo(new[] { "01:00:00 ERROR boom" }));

    [Test]
    public void EmbeddedKnownIssuesMatchTheRejoinCursorError()
    {
        var known = KnownIssue.LoadEmbedded();
        var line = "01:00:01  INFO MpServerLog Error: No handler for packet Server_Cursor in state ClientLoading";
        Assert.That(KnownIssue.Match(known, line)?.Id, Is.EqualTo("rejoin-cursor-packets"));
        Assert.That(KnownIssue.Match(known, "01:00:00 ERROR unexpected exception"), Is.Null);
    }

    [Test]
    public void UnknownErrorsFailTheRunButKnownOnesDoNot()
    {
        var report = new Report { RunDir = "", Cases = [], Environment = [], Evidence = [] };
        var known = new KnownIssue("k", new("Server_Cursor"), "known");
        report.LogErrors.Add(new LogError("client", "Server_Cursor", known));
        Assert.That(report.Status, Is.EqualTo("PASS"));
        report.LogErrors.Add(new LogError("client", "ERROR other", null));
        Assert.That(report.Status, Is.EqualTo("FAIL"));
    }

    [Test]
    public void ABlockedBatchIsBlockedUnlessSomethingFailed()
    {
        var report = new Report { RunDir = "", Cases = [], Environment = [], Evidence = [], Blocked = "no OnGUI" };
        Assert.That(report.Status, Is.EqualTo("BLOCKED"));
        report.LogErrors.Add(new LogError("client", "ERROR other", null));
        Assert.That(report.Status, Is.EqualTo("FAIL"));
    }
}
