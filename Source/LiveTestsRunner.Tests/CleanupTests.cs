using Multiplayer.LiveTestsRunner;
using NUnit.Framework;

namespace LiveTestsRunner.Tests;

public class CleanupTests
{
    private string root = null!;
    private string Mods => Path.Combine(root, "Game", "Mods");
    private string JournalFile => Path.Combine(root, "state", "journal.json");

    [SetUp]
    public void SetUp()
    {
        root = Path.Combine(Path.GetTempPath(), "mplivetest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Mods);
    }

    [TearDown]
    public void TearDown()
    {
        // Remove links first so a recursive delete can never follow them.
        foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories).Where(FsLinks.IsLink).ToList())
            FsLinks.RemoveLink(dir);
        Directory.Delete(root, recursive: true);
    }

    private string MakeMod(string parent, string folder, string packageId)
    {
        var dir = Path.Combine(parent, folder);
        Directory.CreateDirectory(Path.Combine(dir, "About"));
        File.WriteAllText(Path.Combine(dir, "About", "About.xml"),
            $"<ModMetaData><name>{folder}</name><packageId>{packageId}</packageId><modVersion>1.0</modVersion></ModMetaData>");
        File.WriteAllText(Path.Combine(dir, "payload.txt"), "keep me");
        return dir;
    }

    private Journal NewJournal() => new(JournalFile, TextWriter.Null);

    [Test]
    public void RemovingALinkLeavesItsTargetIntact()
    {
        var source = MakeMod(root, "Source", "test.mod");
        var link = Path.Combine(Mods, "link");
        FsLinks.CreateDirectoryLink(link, source);
        Assert.That(FsLinks.IsLink(link));

        Assert.That(FsLinks.RemoveLinkIfTarget(link, source), Is.True);

        Assert.That(Directory.Exists(link) || FsLinks.IsLink(link), Is.False);
        Assert.That(File.ReadAllText(Path.Combine(source, "payload.txt")), Is.EqualTo("keep me"));
    }

    [Test]
    public void ARealFolderIsNeverRemovedAsALink()
    {
        var real = MakeMod(Mods, "real", "test.mod");
        Assert.That(FsLinks.RemoveLinkIfTarget(real, real), Is.False);
        Assert.Throws<IOException>(() => FsLinks.RemoveLink(real));
        Assert.That(File.Exists(Path.Combine(real, "payload.txt")));
    }

    [Test]
    public void ALinkToSomethingElseIsLeftAlone()
    {
        var expected = MakeMod(root, "Expected", "a.mod");
        var other = MakeMod(root, "Other", "b.mod");
        var link = Path.Combine(Mods, "link");
        FsLinks.CreateDirectoryLink(link, other);
        Assert.That(FsLinks.RemoveLinkIfTarget(link, expected), Is.False);
        Assert.That(FsLinks.IsLink(link));
    }

    [Test]
    public void StagingParksALocalCopyAndReplayRestoresEverything()
    {
        var theirs = MakeMod(Mods, "Multiplayer", "rwmt.multiplayer");
        var ours = MakeMod(root, "Bundle", "rwmt.multiplayer");
        var stager = new ModStager(Mods, NewJournal(), TextWriter.Null);

        var folder = stager.Stage(ModFolder.Read(ours)!, "multiplayer");

        Assert.That(folder, Is.EqualTo("zz-mplivetest-multiplayer"));
        Assert.That(Directory.Exists(theirs), Is.False, "their copy must not be visible to the game");
        Assert.That(ModFolder.Scan(Mods).Select(m => m.PackageId), Is.EqualTo(new[] { "rwmt.multiplayer" }));

        // A fresh journal, as after a crash: the next run must undo everything from the file alone.
        NewJournal().Replay();
        new ModStager(Mods, NewJournal(), TextWriter.Null).RemoveEmptyParkDir();

        Assert.That(Directory.EnumerateFileSystemEntries(Mods).Select(Path.GetFileName), Is.EqualTo(new[] { "Multiplayer" }));
        Assert.That(File.ReadAllText(Path.Combine(theirs, "payload.txt")), Is.EqualTo("keep me"));
        Assert.That(File.ReadAllText(Path.Combine(ours, "payload.txt")), Is.EqualTo("keep me"));
        Assert.That(Directory.Exists(Path.Combine(root, "Game", "zz-mplivetest-parked")), Is.False);
        Assert.That(NewJournal().Entries, Is.Empty);
    }

    [Test]
    public void AnExistingLinkToTheSameSourceIsReused()
    {
        var ours = MakeMod(root, "Repo", "rwmt.multiplayer");
        FsLinks.CreateDirectoryLink(Path.Combine(Mods, "Multiplayer"), ours);
        var journal = NewJournal();

        var folder = new ModStager(Mods, journal, TextWriter.Null).Stage(ModFolder.Read(ours)!, "multiplayer");

        Assert.That(folder, Is.EqualTo("Multiplayer"));
        Assert.That(journal.Entries, Is.Empty);
    }

    [Test]
    public void ParkedFolderIsNotRestoredOverANewOne()
    {
        var theirs = MakeMod(Mods, "Multiplayer", "rwmt.multiplayer");
        var stager = new ModStager(Mods, NewJournal(), TextWriter.Null);
        stager.Stage(ModFolder.Read(MakeMod(root, "Bundle", "rwmt.multiplayer"))!, "multiplayer");
        MakeMod(Mods, "Multiplayer", "user.reinstalled");

        var journal = NewJournal();
        journal.Replay();

        Assert.That(ModFolder.Read(theirs)!.PackageId, Is.EqualTo("user.reinstalled"));
        Assert.That(Directory.EnumerateDirectories(stager.ParkDir).Count(), Is.EqualTo(1), "the parked copy stays where it is");
    }

    [Test]
    public void StaleLinksWithoutAJournalAreSwept()
    {
        var source = MakeMod(root, "Source", "x.mod");
        FsLinks.CreateDirectoryLink(Path.Combine(Mods, "zz-mplivetest-x"), source);
        MakeMod(Mods, "zz-mplivetest-real", "y.mod");

        new ModStager(Mods, NewJournal(), TextWriter.Null).SweepStaleLinks();

        Assert.That(Directory.EnumerateFileSystemEntries(Mods).Select(Path.GetFileName), Is.EqualTo(new[] { "zz-mplivetest-real" }));
        Assert.That(File.Exists(Path.Combine(source, "payload.txt")));
    }
}
