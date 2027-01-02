using System.Text.Json.Nodes;
using LiveTests.Runner;

namespace Tests;

public class CaravanProgressTest
{
    private static JsonNode Snapshot(int ticks, int tile, double left, bool moving = true, bool rests = false) =>
        new JsonObject
        {
            ["ticks"] = ticks,
            ["caravans"] = new JsonObject
            {
                ["party 3x"] = new JsonObject
                {
                    ["rests"] = rests,
                    ["needs"] = new JsonObject { ["food"] = 1 - ticks / 10000.0 },
                    ["way"] = new JsonObject
                    {
                        ["tile"] = tile, ["next"] = tile - 1, ["moving"] = moving,
                        ["cost_left"] = left, ["cost_total"] = 2000.0,
                    },
                },
            },
        };

    [TestCase(900)] // Frozen despite changing food.
    [TestCase(720)] // Half speed.
    [TestCase(180)] // Double speed.
    public void WrongSpeedNamesCaravan(int left)
    {
        var problem = CaravanProgress.Problem(Snapshot(0, 7, 900), Snapshot(360, 7, left), "colony B", "party 3x");
        Assert.That(problem, Does.Contain("colony B's caravan party 3x").And.Contain("360 world ticks"));
    }

    [TestCase(900, 7, 540)]
    [TestCase(100, 6, 1760)] // 100 to finish, 20 for rounding and entry, 240 on the new leg.
    public void AcceptsTravelAtWorldSpeed(int left, int tile, int remaining)
    {
        Assert.That(CaravanProgress.Problem(Snapshot(0, 7, left), Snapshot(360, tile, remaining), "colony B", "party 3x"), Is.Null);
    }

    [TestCase(true, true)]
    [TestCase(false, false)]
    public void RestOrArrivalIsInconclusive(bool moving, bool rests)
    {
        var problem = CaravanProgress.Problem(Snapshot(0, 7, 900), Snapshot(360, 7, 540, moving, rests), "colony B", "party 3x");
        Assert.That(problem, Does.StartWith("setup:"));
    }
}
