using System.Text.Json.Nodes;
using Multiplayer.LiveTestsRunner;
using NUnit.Framework;

namespace LiveTestsRunner.Tests;

public class SuiteTests
{
    private string root = null!;
    private GameInstall game = null!;

    [SetUp]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), "mplivetest-" + Guid.NewGuid().ToString("N"));
        var gameRoot = Path.Combine(root, "steamapps", "common", "RimWorld");
        Directory.CreateDirectory(Path.Combine(gameRoot, "Mods"));
        Directory.CreateDirectory(Path.Combine(root, "steamapps", "workshop", "content", GameInstall.SteamAppId));
        game = new GameInstall(gameRoot, "", Path.Combine(gameRoot, "Mods"), "1.7", []);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(root, recursive: true);

    private string Mod(string dir, string packageId, string version = "1.7")
    {
        Directory.CreateDirectory(Path.Combine(dir, "About"));
        File.WriteAllText(Path.Combine(dir, "About", "About.xml"),
            $"<ModMetaData><packageId>{packageId}</packageId><supportedVersions><li>{version}</li></supportedVersions></ModMetaData>");
        return dir;
    }

    private static SuiteDefinition Needs(params string[] ids) =>
        new("x", "", ids.Select(id => new ModRequirement(id, id, "https://example.invalid/" + id)).ToArray(), (_, _, _) => null!);

    [Test]
    public void ModsComeFromArgumentsThenModsThenWorkshopInSuiteOrder()
    {
        var workshop = game.WorkshopDir!;
        Mod(Path.Combine(game.ModsDir, "LocalB"), "b");
        Mod(Path.Combine(workshop, "111"), "a");
        Mod(Path.Combine(workshop, "222"), "b");
        Mod(Path.Combine(workshop, "333"), "c");
        var explicitC = ModFolder.Read(Mod(Path.Combine(root, "mine-c"), "c"))!;
        var extra = ModFolder.Read(Mod(Path.Combine(root, "extra"), "extra"))!;

        var mods = Suites.ResolveMods(Needs("a", "b", "c"), [extra, explicitC], game);

        Assert.That(mods.Select(m => m.PackageId), Is.EqualTo(new[] { "a", "b", "c", "extra" }));
        Assert.That(mods[0].Path, Does.StartWith(workshop));
        Assert.That(mods[1].Path, Does.StartWith(game.ModsDir));
        Assert.That(mods[2].Path, Is.EqualTo(explicitC.Path));
    }

    [Test]
    public void InstalledCopiesForAnotherGameVersionAreSkipped()
    {
        Mod(Path.Combine(game.WorkshopDir!, "111"), "a", "1.6");
        var e = Assert.Throws<SetupException>(() => Suites.ResolveMods(Needs("a"), [], game));
        Assert.That(e!.Message, Does.Contain("not for RimWorld 1.7"));
        Mod(Path.Combine(game.WorkshopDir!, "222"), "a");
        Assert.That(Suites.ResolveMods(Needs("a"), [], game)[0].FolderName, Is.EqualTo("222"));
    }

    [Test]
    public void OwnLinksAreNotTakenForInstalledMods()
    {
        Mod(Path.Combine(game.ModsDir, ModStager.Prefix + "a"), "a");
        var e = Assert.Throws<SetupException>(() => Suites.ResolveMods(Needs("a"), [], game));
        Assert.That(e!.Message, Does.Contain("https://example.invalid/a"));
    }

    [Test]
    public void EverySuiteHasAUniqueNameAndCompatSuitesNeedCompat()
    {
        Assert.That(Suites.All.Select(s => s.Name), Is.Unique);
        foreach (var suite in Suites.All.Where(s => s != Suites.Core))
            Assert.That(suite.Mods.Select(m => m.PackageId), Does.Contain(CompatSuite.Compat.PackageId), suite.Name);
    }

    [Test]
    public void ActiveDlcComesFromTheSnapshotAndIgnoresUnknownNames()
    {
        var snapshot = new JsonObject { ["dlc"] = new JsonArray("Royalty", "Biotech", "SomeFutureDlc") };
        Assert.That(DlcGate.Active(snapshot), Is.EqualTo(new[] { Dlc.Royalty, Dlc.Biotech }));
        Assert.That(DlcGate.Active(new JsonObject()), Is.Empty);
    }

    [Test]
    public void BlockedDetailNamesEveryMissingDlc()
    {
        Assert.That(DlcGate.Detail([Dlc.Royalty]), Is.EqualTo("needs Royalty, which is not loaded"));
        Assert.That(DlcGate.Detail([Dlc.Royalty, Dlc.Biotech]), Is.EqualTo("needs Royalty and Biotech, which are not loaded"));
    }
}
