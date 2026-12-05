namespace Multiplayer.LiveTestsRunner;

internal sealed class Options
{
    public static string Usage => UsageText + "\nCompatibility suites:\n" + string.Join("\n",
        Suites.All.Where(s => s != Suites.Core).Select(s => $"  {s.Name,-28} {s.Description}; needs {string.Join(", ", s.Mods.Select(m => m.Name))}")) + "\n";

    private const string UsageText = """
        Runs the Multiplayer two-player live tests against your RimWorld 1.7 install.

        Usage:
          multiplayer-livetests [options]     run the tests
          multiplayer-livetests cleanup       undo what an interrupted run left behind

        Options:
          --suite <name>         which cases to run: core (default), or a compatibility suite (see below)
          --game <path>          RimWorld folder (default: found through Steam)
          --dlc <list>           all (default), none, or e.g. Royalty,Ideology
          --multiplayer <dir>    Multiplayer mod folder to test (default: the one built into this program)
          --test-mod <dir>       test mod folder (default: the one built into this program)
          --mod <dir>            another mod to load after Multiplayer; repeat in load order. A suite finds
                                 its own mods in the Mods and Workshop folders; --mod overrides them
          --work-dir <dir>       where downloads, state and results go (default: a per-user folder)
          --keep-open            leave both games running afterwards; run `cleanup` when done
          --no-open              do not open the results folder at the end
          --verbose              show stack traces for unexpected errors
        """;

    public string Command { get; private set; } = "run";
    public string? Game { get; private set; }
    public string Dlc { get; private set; } = "all";
    public string Suite { get; private set; } = "core";
    public string? Multiplayer { get; private set; }
    public string? TestMod { get; private set; }
    public List<string> Mods { get; } = [];
    public string? WorkDir { get; private set; }
    public bool KeepOpen { get; private set; }
    public bool NoOpen { get; private set; }
    public bool Verbose { get; private set; }
    public bool Help { get; private set; }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            string Value() => i + 1 < args.Length ? args[++i] : throw new SetupException($"{args[i]} needs a value");
            switch (args[i])
            {
                case "run" or "cleanup" when i == 0: o.Command = args[i]; break;
                case "--game": o.Game = Value(); break;
                case "--dlc": o.Dlc = Value(); break;
                case "--suite": o.Suite = Suites.Get(Value().ToLowerInvariant()).Name; break;
                case "--multiplayer": o.Multiplayer = Value(); break;
                case "--test-mod": o.TestMod = Value(); break;
                case "--mod": o.Mods.Add(Value()); break;
                case "--work-dir": o.WorkDir = Value(); break;
                case "--keep-open": o.KeepOpen = true; break;
                case "--no-open": o.NoOpen = true; break;
                case "--verbose": o.Verbose = true; break;
                case "-h" or "--help": o.Help = true; break;
                default: throw new SetupException("Unknown argument: " + args[i]);
            }
        }
        return o;
    }

    /// <summary>The DLC to enable, by folder name under Data/ (Royalty, Ideology, ...).</summary>
    public IReadOnlyList<ModFolder> SelectDlc(IReadOnlyList<ModFolder> installed)
    {
        if (Dlc.Equals("all", StringComparison.OrdinalIgnoreCase)) return installed;
        if (Dlc.Equals("none", StringComparison.OrdinalIgnoreCase)) return [];
        var wanted = Dlc.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return wanted.Select(name => installed.FirstOrDefault(d => d.FolderName.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw new SetupException($"DLC {name} is not installed. Installed: {string.Join(", ", installed.Select(d => d.FolderName))}"))
            .ToList();
    }
}
