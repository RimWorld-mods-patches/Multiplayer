using System.Text.Json.Nodes;

namespace Multiplayer.LiveTestsRunner;

/// <summary>Vanilla Expanded Framework's pipe system, through the buildings of Vanilla Chemfuel Expanded.</summary>
internal sealed class VanillaExpandedFrameworkSuite(Peer hostPeer, Peer clientPeer, CancellationToken token)
    : CompatSuite(hostPeer, clientPeer, token)
{
    public static readonly SuiteDefinition Definition = new(
        "vanilla-expanded-framework", "Vanilla Expanded Framework pipe system buttons",
        [
            new("oskarpotocki.vanillafactionsexpanded.core", "Vanilla Expanded Framework",
                "https://github.com/Vanilla-Expanded/VanillaExpandedFramework"),
            new("vanillaexpanded.vchemfuele", "Vanilla Chemfuel Expanded",
                "https://github.com/Vanilla-Expanded/VanillaChemfuelExpanded"),
            Compat,
        ],
        (h, c, t) => new VanillaExpandedFrameworkSuite(h, c, t));

    private const string Storage = "PipeSystem.CompResourceStorage", Converter = "PipeSystem.CompConvertToThing";

    protected override string Prefix => "VEF";
    protected override string[] CompatFor => ["oskarpotocki.vanillafactionsexpanded.core"];

    protected override IEnumerable<ModCase> ModCases() =>
    [
        new("Synchronized chemfuel tank and tap", () => Spawn(("tank", "PS_ChemfuelTank"), ("tap", "VCHE_ChemfuelTap"))),
        new("Client toggles tank extraction", async () =>
        {
            await PressField(client, "tank", Storage, "extractGizmo");
            return Arr(await WaitThings(t => Value(t["tank"], "markedForExtract") == "True"));
        }),
        new("Tap output stack buttons from both peers", async () =>
        {
            var start = int.Parse(Value((await Things())["tap"], "maxHeldThingStackSize") ?? "10");
            await PressField(host, "tap", Converter, "augment10");
            var plus = await WaitThings(t => Value(t["tap"], "maxHeldThingStackSize") == (start + 10).ToString());
            await PressField(client, "tap", Converter, "decrease1");
            var minus = await WaitThings(t => Value(t["tap"], "maxHeldThingStackSize") == (start + 9).ToString());
            return new JsonObject { ["plus_10"] = Arr(plus), ["minus_1"] = Arr(minus) };
        }),
        new("Save/reload keeps the pipe buildings' state",
            () => SaveReloadKeeps(("tank", "markedForExtract"), ("tap", "maxHeldThingStackSize"))),
    ];
}
