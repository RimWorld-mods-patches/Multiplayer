# API-driven Multiplayer live tests

This is a separate test mod and runner for native RimWorld **1.7** on Windows and macOS.
It is not part of the distributed Multiplayer mod or the ordinary solution build.
Released RIMAPI and RIMAPI Debug Actions builds drive the games over HTTP; the runner
downloads pinned versions of both.

See [live-test findings](FINDINGS.md) for observed failures and the limits of the
implemented assertions.

## Test plan and acceptance

`Suite.cs` in the runner lists implemented and planned coverage. The suite covers host/join,
synchronized fixtures and commands from either peer, stockpile cache/filter paths,
time control, pawn generation/name hashes, join-point save/reload, client rejoin,
independent map speeds/viewer counts, UI exception cleanup and desync detection.
It also checks all ten live Harmony 3 ritual registrations. Full ritual assignment
scenarios need Ideology/Anomaly; unavailable DLC is reported as **BLOCKED**, never
as a passing ritual test. Fresh-connection catch-up verifies replay of the pawn/map
fixtures after a complete disconnect and new connection with a new server player ID.

Labelled long events (connecting, hosting, join points) run without waiting for their loading window to be
drawn, because RimWorld 1.7's engine does not repaint a covered window; see [FINDINGS.md](FINDINGS.md).

Actions exposed to RIMAPI are parameterless static debug actions. Hosting/joining
and snapshots are local. Fixture mutations go through registered Multiplayer sync
methods, with a guard that rejects execution outside synchronized commands.
Filter changes invoke Multiplayer's existing patched handler and wrapper serializer.
The fixture is a forbidden steel stack in a dedicated stockpile, with IDs and
sequence state stored in a scribed GameComponent.

The runner freshly discovers each exact action by name, category and assembly before
invoking it. It does not retry an uncertain mutation. Invocation success alone is
insufficient: fresh log events and matching state on both connected peers establish
acceptance. The time test also requires the client's successful sync-opinion tick
to advance. `report.json` retains the full evidence. A failing case stops the batch;
subsequent cases remain NOT RUN. Any ERROR/FATAL log message fails the run;
`MpServerLog Error:` messages also fail it even when the engine prints them as INFO,
unless they match a known issue (see below).

The cache probe makes 101 calls to the game's real cached hidden-filter method
and verifies object reuse. This covers the cache path behind the stockpile failure,
but does not draw the complete storage tab. A separate exception case adds a
temporary final prefix to the UI/storage methods. It proves the production
prefixes set their markers, throws, and checks that the production finalizers
cleared them. The injection prefixes are removed in a finally block.

The reload test sends a real autosaving request to create a synchronized join
point on both peers, checks fresh Game reconstruction and fixture preservation,
and verifies the CRCs of native Multiplayer save ZIPs. Calling SaveAndReload
independently on each peer is not an equivalent test: it bypasses the join-point
protocol and leaves an older server snapshot in use. Rejoin subsequently exercises
the production client-loading path and verifies game reconstruction and catch-up.

The two-map fixture uses a small second settlement map. Only its first map resumes;
the test checks that the other remains paused and that switching the client view
changes synchronized viewer counts from 2/0 to 1/1 and back.

The final case deliberately corrupts the remote peer's world RNG state and waits
for the real desync detector to flag it. A successful full run therefore leaves
the remote peer intentionally desynced; the host is paused. This is terminal test
state, not an unexpected failure. Other cases reject any desync immediately.

## Running it

`Source/LiveTestsRunner` is a self-contained console runner (`multiplayer-livetests`). It finds the game
through Steam (or `--game`), downloads pinned RIMAPI, RIMAPI Debug Actions and, when no local copy exists,
Harmony into a cache, links the mods into the game's `Mods` folder, launches both peers with throwaway profiles,
runs the cases and writes `report.md`, `report.json` and `report.zip` under `results/` in a per-user folder
(`~/Library/Application Support/multiplayer-livetests`, `%LOCALAPPDATA%\multiplayer-livetests`).

**Downloads.** Every `integration` build attaches one runner per OS to the `integration-latest` release:
`…-windows.exe`, `…-macos-apple-silicon.zip` and `…-macos-intel.zip` (a zip only to keep the executable bit).
CI embeds the Multiplayer build and test mod from the same workflow run, because the test mod reflects into
Multiplayer internals, plus Harmony and Debug Actions, which are marked `embed` in
[pins.json](../LiveTestsRunner/pins.json). RIMAPI is GPL-3.0, so it is not redistributed and is downloaded on
first run instead. The tester instructions are in the release notes
([integration-notes.md](../../.github/workflows/integration-notes.md)). For a pull request, add the `live-tests`
label: `pr-livetests.yml` then attaches the same downloads as workflow artifacts, rebuilt on every push while
the label stays.

**Your own build.** Build Multiplayer and the test mod (`dotnet build Source/LiveTests/LiveTests.csproj`, output
in `artifacts/live-tests/mod`), publish the runner, then point it at both:

```sh
dotnet publish Source/LiveTestsRunner -c Release -r osx-arm64 --self-contained \
  -p:PublishSingleFile=true -p:PublishTrimmed=true -o artifacts/livetests-runner/osx-arm64
artifacts/livetests-runner/osx-arm64/multiplayer-livetests --multiplayer "$PWD" \
  --test-mod "$PWD/artifacts/live-tests/mod" --work-dir "$PWD/artifacts/livetests-work"
```

`--keep-open` leaves both games running for inspection; `multiplayer-livetests cleanup` closes them and undoes
the mod changes afterwards.

**Compatibility suites.** Without `--suite` the runner runs Multiplayer's own cases (`core`). Each other suite
checks Multiplayer Compatibility against one mod, and only runs when asked for; `--help` lists them. A suite finds
its mods in the game's `Mods` folder or the Steam Workshop folder, skipping copies made for another game version;
`--mod <dir>` gives a folder instead, which needs neither Steam nor a subscription. `--mod` also works with
`core`, to run Multiplayer's cases next to other mods.

```sh
multiplayer-livetests --suite common-sense
multiplayer-livetests --suite allow-tool --mod <HugsLib 1.7 port> --mod <Allow Tool 1.7 port>
```

Every suite joins, checks that compat initialized for the mod on both peers, and fails on any error compat logs
while patching. Its own cases then use the test mod's generic actions (`GenericCases.cs`): the runner writes each
request to a file, because debug actions take no arguments. A case presses a button, calls a mod method or uses a
designator on one peer, as a player would, then compares everything the named things save, plus thing counts,
areas and designations, on both peers. A sync patch that is missing changes only the presser's game, and the case
fails. A case that needs a DLC names it (`new(name, run, Dlc.Royalty)`); when that DLC is not loaded on both
peers, because it is not installed or `--dlc` left it out, the case is reported as **BLOCKED** without running, and
the run can still pass. Mods often use a DLC for only part of their features, so the gate is per case, not per
suite. A later case that relies on what a DLC case set up must name the same DLC.

Some compat patches watch a field only while a gizmo or window draws: its prefix starts watching, a slider or list
changes the field, its postfix sends the change. A `Live: gui` request runs in a real OnGUI event, draws the gizmo
(a window is drawn by the game) and changes the field in a postfix that runs before every other postfix, where the
slider would have changed it. RimWorld 1.7 runs no OnGUI for a covered or minimized game window, so such a case needs
both game windows visible; otherwise it is **BLOCKED**, the cases after it are not run, and the runner exits with 4. [COMPAT-COVERAGE.md](COMPAT-COVERAGE.md) ranks the patched mods by popularity and lists the suites and what
they found.

**What it changes, and how that is undone.** Profiles, saves and logs stay in the work directory. In the game's
`Mods` folder it creates `zz-mplivetest-*` links, and it moves aside any *local* copy of a mod it links (a second
local folder with the same package ID makes RimWorld log an error and load whichever it lists first; Workshop
copies get a `_steam` ID and can stay). A local Harmony is used as-is. Each change is written to
`state/journal.json` before it is made, and undone in reverse at the end of the run, on Ctrl+C, SIGTERM/SIGHUP
or a closed console window, and otherwise by the next start or `cleanup`. A link is only removed while it still
points where the journal says; a parked folder is never restored over a new one.

**Log errors.** Any ERROR/FATAL line or `MpServerLog Error:` fails the run unless it matches a pattern in
[known-issues.json](known-issues.json), which reports it as a known issue instead. Delete an entry once its bug is
fixed, so a regression fails again.

Exit codes: 0 pass, 1 failure, 2 setup problem, 3 interrupted, 4 blocked (a case could not run on this machine). Current 1.7 builds ignore `-logFile` and log to
stdout, which the runner captures into `<role>.log`.

The Python scripts (`session.py`, `run_suite.py`) are the earlier harness. They remain only because the trace
benchmark still imports them; new cases go into the runner's `Suite.cs`.

Run the runner's own checks without starting the game:

```sh
dotnet test Source/LiveTestsRunner.Tests
```

This suite needs native game processes and is intentionally separate from
`run-local-tests.sh`, which runs assembly probes without starting RimWorld.
