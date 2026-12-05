namespace Multiplayer.LiveTestsRunner;

internal static class Suites
{
    public static readonly SuiteDefinition Core = new("core", "Multiplayer's own cases", [],
        (h, c, t) => new CoreSuite(h, c, t));

    public static readonly SuiteDefinition[] All =
    [
        Core,
        // Most popular first; see Source/LiveTests/COMPAT-COVERAGE.md.
        LoadOnlySuite.Define("hugslib", "HugsLib; compat only guards its map-init long event", "HUGS", CompatSuite.HugsLib),
        VanillaExpandedFrameworkSuite.Definition,
        AllowToolSuite.Definition,
        LoadOnlySuite.Define("humanoid-alien-races", "Humanoid Alien Races; its styling-station patch needs a race mod", "HAR",
            new("erdelf.humanoidalienraces", "Humanoid Alien Races", "https://github.com/erdelf/AlienRaces")),
        LoadOnlySuite.Define("vanilla-furniture-expanded", "Vanilla Furniture Expanded; its bin cleanup slider is drawn, not pressed",
            "VFE", Ve("vanillaexpanded.vfecore", "Vanilla Furniture Expanded", "VanillaFurnitureExpanded"), CompatSuite.VanillaExpandedFramework),
        CommonSenseSuite.Definition,
        SmarterConstructionSuite.Definition,
        LoadOnlySuite.Define("dubs-mint-menus", "Dubs Mint Menus; compat hands it Multiplayer's sync methods", "DMM",
            new("dubwise.dubsmintmenus", "Dubs Mint Menus", "https://github.com/Dubwise56/Dubs-Mint-Menus")),
        VfeSecuritySuite.Definition,
        LoadOnlySuite.Define("vanilla-events-expanded", "Vanilla Events Expanded; its synced choices are in letters and debug tools",
            "VEE", Ve("vanillaexpanded.vee", "Vanilla Events Expanded", "VanillaEventsExpanded"), CompatSuite.VanillaExpandedFramework),
        LoadOnlySuite.Define("vanilla-fishing-expanded", "Vanilla Fishing Expanded; its fish size menu needs a fishing zone",
            "VCEF", Ve("vanillaexpanded.vcef", "Vanilla Fishing Expanded", "VanillaFishingExpanded"), CompatSuite.VanillaExpandedFramework),
        LoadOnlySuite.Define("vanilla-hair-expanded", "Vanilla Hair Expanded; its hairstyle window opens at a styling station",
            "VHE", Ve("vanillaexpanded.vhe", "Vanilla Hair Expanded", "VanillaHairExpanded"), CompatSuite.VanillaExpandedFramework),
        DubsBadHygieneSuite.Definition,
        RpgStyleInventorySuite.Definition,
        LoadOnlySuite.Define("designator-shapes", "Designator Shapes; its undo history is per player", "DS",
            new("merthsoft.designatorshapes", "Designator Shapes", "https://github.com/merthsoft/designator-shapes")),
    ];

    private static ModRequirement Ve(string packageId, string name, string repository) =>
        new(packageId, name, "https://github.com/Vanilla-Expanded/" + repository);

    public static SuiteDefinition Get(string name) =>
        All.FirstOrDefault(s => s.Name == name)
        ?? throw new SetupException($"Unknown suite {name}. Suites: {string.Join(", ", All.Select(s => s.Name))}");

    /// <summary>
    /// The suite's mods, in its load order, followed by any other --mod folders. A mod comes from --mod when given
    /// there, otherwise from the game's Mods folder, otherwise from the Steam Workshop folder.
    /// </summary>
    public static List<ModFolder> ResolveMods(SuiteDefinition suite, IReadOnlyList<ModFolder> explicitMods, GameInstall game)
    {
        var installed = ModFolder.Scan(game.ModsDir).Where(m => !m.FolderName.StartsWith(ModStager.Prefix))
            .Concat(game.WorkshopDir == null ? [] : ModFolder.Scan(game.WorkshopDir)).ToList();
        var resolved = new List<ModFolder>();
        var missing = new List<string>();
        foreach (var required in suite.Mods)
        {
            var copies = installed.Where(m => m.PackageId == required.PackageId).ToList();
            // An installed copy for another game version would not load; --mod is taken as the tester's choice.
            var mod = explicitMods.FirstOrDefault(m => m.PackageId == required.PackageId)
                ?? copies.FirstOrDefault(m => m.Supports(game.Version));
            if (mod != null) resolved.Add(mod);
            else missing.Add($"  {required.Name} ({required.PackageId}): {required.Source}"
                + (copies.Count > 0 ? $"\n    installed at {copies[0].Path}, but not for RimWorld {game.Version}" : ""));
        }
        if (missing.Count > 0)
            throw new SetupException($"The {suite.Name} suite needs mods that are not installed for this game version:\n"
                + string.Join("\n", missing)
                + "\nSubscribe to them on the Steam Workshop, or pass a mod folder with --mod.");
        return [.. resolved, .. explicitMods.Where(m => resolved.All(r => r.PackageId != m.PackageId))];
    }
}
