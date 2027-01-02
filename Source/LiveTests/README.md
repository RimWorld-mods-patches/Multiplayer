# API-driven Multiplayer live tests

Multiplayer's own cases for the [RimWorld live-test harness](https://github.com/RimWorld-mods-patches/rimworld-livetests),
which runs them in two native RimWorld **1.7** games on Windows and macOS. They are not part of the distributed
Multiplayer mod or the ordinary solution build. A released RIMAPI build drives the games over HTTP; the runner
downloads the version the harness pins.

| Path | What it is |
|---|---|
| `Runner/CoreSuite.cs` | The `core` suite, MP01–MP20: the default |
| `Runner/CaravanAttackSuite.cs` | The five `caravan-attack` suites, CAT01–CAT13 |
| `Runner/CaravanFormingSuite.cs` | The `caravan-forming` suite, CF01–CF05 |
| `Runner/CaravanMeetingsSuite.cs` | The `caravan-meetings` suite, CM01–CM11 |
| `Runner/CaravanAsyncSuite.cs` | The `caravan-async` suite, CY01–CY07 |
| `Runner/CaravanSuite.cs` | The steps that `caravan-meetings` and `caravan-async` share |
| `Runner/LongGameSuite.cs` | The `long-game` and `long-game-arbiter` suites, LG01–LG04 |
| `TestMod/` | Their actions in the test mod: the stockpile and pawn fixture, the marker, ritual and desync cases, the battles of caravans, forming a caravan, caravan meetings, and founding a colony |
| `livetests.proj` | The harness pin (repository, version, commit) and this repo's settings |
| `livetests-wrapper.targets` | The harness's wrapper, copied unchanged |
| `livetests.json` | The dependency manifest: Multiplayer is this repo's own mod |
| `known-issues.json` | Multiplayer log errors reported as known instead of failing a run |

Hosting, joining, save/reload, rejoin and the pair checks come from the harness's multiplayer module, and the second
map and view changes from its generic actions. The compatibility suites live in Multiplayer Compatibility's own case pack.

See [live-test findings](FINDINGS.md) for observed failures and the limits of the
implemented assertions.

## Test plan and acceptance

`Runner/CoreSuite.cs` lists implemented and planned coverage. The suite covers host/join,
synchronized fixtures and commands from either peer, stockpile cache/filter paths,
time control, pawn generation/name hashes, join-point save/reload, client rejoin,
independent map speeds/viewer counts, UI exception cleanup and desync detection.
It also checks all ten live Harmony 3 ritual registrations. Full ritual assignment
scenarios need Ideology/Anomaly; unavailable DLC is reported as **BLOCKED**, never
as a passing ritual test. Fresh-connection catch-up verifies replay of the pawn/map
fixtures after a complete disconnect and new connection with a new server player ID.

A joining client either loads a new join point or replays the commands since the last one. The harness hosts without
Multiplayer's default of making one for each join, so MP18 and MP19 switch it on. In MP18 the last join point is too
young for a new one, and the client replays three commands of one tick, for two maps and the world: any other order
than the host's leaves another stack count. In MP19 the client gets a new join point.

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

The suite starts on the harness's fixed starting game: a sterile map built from the suite's name, with no threats.

The two-map case makes a small second settlement map. Only its first map resumes;
the test checks that the other remains paused and that switching the client view
changes synchronized viewer counts from 2/0 to 1/1 and back.

The final case deliberately corrupts the remote peer's world RNG state and waits
for the real desync detector to flag it. A successful full run therefore leaves
the remote peer intentionally desynced; the host is paused. This is terminal test
state, not an unexpected failure. Other cases reject any desync immediately.

### Attacks, ambushes and first arrivals

The game makes the map of a caravan's battle, and of the escape ship, in a long event of its own. These suites check that
every game then has the same map, that the game pauses, and that a battle is won once. They aren't part of a normal run:
name them with `--suite`. All of them run headless.

| Suite | Hosted with | Cases |
|---|---|---|
| `caravan-attack` | One colony | CAT01, CAT02 |
| `caravan-attack-async` | One colony, async time | CAT03 |
| `caravan-attack-arbiter` | One colony, the arbiter | CAT04, CAT05, CAT13 |
| `caravan-attack-colonies` | Two colonies | CAT06, CAT07, CAT09, CAT08, CAT10, in this order |
| `caravan-attack-colonies-arbiter` | Two colonies, the arbiter | CAT11, CAT12 |

CAT10 fails until RIMW-249 is fixed.

- A case goes on with the battle of the one before it. After a failed case the client joins anew, so that both games have
  the host's battle and the next case finds its own faults. The arbiter can't join again, so with one the next case is
  BLOCKED instead.
- The caravan's owner fires the incident and chooses to attack. Who else may answer a meeting isn't tested here.
- On a battle map nobody is hurt (`Live: battle rules`), so that a battle can go on for an hour and ends only when the case
  removes the enemies (`Live: remove enemies`). Nobody falls ill by chance either: a colonist can die of a heart attack on
  the way, and the caravan then never arrives.
- The games are compared through what each holds of every colony (the state group `battles`), never through the active
  one, which is another in each game.

### Caravan forming

`caravan-forming` hosts two colonies with async time and checks that only the players of the colony that forms or
reforms a caravan see its window and change it. It isn't part of a normal run: name it with `--suite caravan-forming`.
After a failed case the client joins anew, and the next case starts with a camp of its own. Only CF02 runs headless: the
others need the game windows. A local build of Multiplayer needs its translations (`git submodule update --init
Languages`), as the cases find the window on the Dialogs button by its text.

- The camp is made inside a synced command (`Live: camp`), not in a long event as the caravan's button does.
- `Live: forming command` sends one synced command of the session, or changes a pawn's count, from a player without a
  window, as a player of another colony could. A command that doesn't reach both games is a problem of its own. When "send" or "reform" does nothing for them, the owner sends it too, and it must work then: the game
  may have refused it for another reason than the sender.
- CF01 and CF03 also have the other player start a caravan at the same camp. They must get a message, not the window.
- `Live: forming window` uses the window as its controls do, but doesn't draw it, so the cases don't show whether a
  control is greyed out.

### Caravan meetings

`caravan-meetings` hosts two colonies without async time and checks who gets the choice in a caravan meeting or demand, and
that both games stand still until every one is answered. It isn't part of a normal run: name it with
`--suite caravan-meetings`. CM01 to CM08 fail until RIMW-268 is fixed. It needs the game windows, as the Dialogs button is
part of the colonist bar, and a local build of Multiplayer needs its translations, as for `caravan-forming`.

- Every check covers both games: the open dialogs, what the Dialogs button of each group on the colonist bar offers, the
  trade window, and the clocks, looked at twice. The game runs when a caravan meets another, so a pause can only come from
  the meeting. A case stops at the first check that finds something wrong and names all of it.
- The caravan's owner fires the incident. A caravan bears its test name in the game too, so a dialog's text tells whose it is.
- A fix gives its option on the Dialogs button a text of its own. Any option that isn't a trade's, a split's or a forming
  caravan's counts as a meeting's.
- The Dialogs button of every caravan offers an open trade of any colony, and a split opens its window for the other colony
  too (both RIMW-499). No case fails for either; the evidence in the report shows both.

### Caravans with async time

`caravan-async` takes the caravans of `caravan-meetings` into a game with async time, where each map has its own speed. A
meeting, trade or split must then pause colony A alone, while colony B plays on. It isn't part of a normal run: name it with
`--suite caravan-async`. CY01 to CY04 fail until RIMW-269 is fixed, and CY06 until RIMW-270.

- Colony A's map runs at Fast and colony B's at Normal. The world, and with it every caravan, runs at the speed of the
  fastest map that isn't paused, so it slows down to colony B's speed while colony A waits.
- A check compares two looks at both games, 360 ticks of Multiplayer's timer apart: the ticks of each map and of the world,
  and each caravan's way and its pawns' needs (`travel` in the snapshot). The timer runs on while a map is paused, so the
  result doesn't depend on how fast the PC is. A pawn's needs change every 150 ticks of the world.
- The needs of pawns in a caravan go on with the world's pawns, not with the caravan's own tick. Stopping the caravan alone
  doesn't stop them, which only CY01 checks, after its other checks.
- During A's meeting CY01 compares B's travel with elapsed world ticks in each game. If B crosses a tile, it adds the
  cost of the new leg to the change in remaining cost. Rest or arrival makes this check inconclusive (`setup:`), as
  it does for the stopped caravans in CY01 and CY06.
- The day of CY05 runs last. It can end at night, when caravans rest, and the other cases need caravans that travel.
- In CY03 the game is asked whether the incident may happen, as the storyteller asks. It must not happen, with or without a
  dialog. Once the meeting is over the same incident must happen, so that a refusal can only come from the meeting.
- In CY04 the report shows whether the trading caravan itself stops, but the case doesn't check it.

### Founding a colony and a long game

`long-game` and `long-game-arbiter` found a second colony, let the client join again, and run the game for 20,000 ticks.
They aren't part of a normal run: name them with `--suite`. Both run headless.

- LG01 and LG03 compare what every game gave the new colony, before anything loads the game again. It must also have the
  spectators' ideoligion and crop yield: headless, every game can copy the same wrong colony. Colony A's crop yield is
  halved first, so that a storyteller copied from it shows. The list of ideoligions is compared too: a starting pawn can
  get a random one from it.
- LG02 and LG04 find what differs only later: a colonist looks for recreation below a joy of 0.35, which takes about 16,000
  ticks from a new colonist's.
- With an arbiter a joining player loads the arbiter's game, not the host's. Only the host then still differs, and it is the
  host that desyncs.

## Running it

**Downloads.** Every `integration` build attaches one runner per OS to the `integration-latest` release:
`…-windows.exe`, `…-macos-apple-silicon.zip` and `…-macos-intel.zip` (a zip only to keep the executable bit). It
carries this Multiplayer build and the test mod built against it, because the test mod reflects into Multiplayer
internals. The tester instructions are in the release notes
([integration-notes.md](../../.github/workflows/integration-notes.md)). For a pull request, add the `live-tests`
label: `pr-livetests.yml` then attaches the same downloads as workflow artifacts, rebuilt on every push while the
label stays. Both build them with the wrapper:

```sh
dotnet msbuild Source/LiveTests/livetests.proj -t:Bundle -p:LiveTestsMods=<packaged Multiplayer folder> \
  -p:LiveTestsStamp=<version> -p:LiveTestsOutput=<folder>
```

The first build fetches the pinned harness commit into a per-user cache, which needs `git`.

**Your own build.** Build Multiplayer, then the runner and the test mod against it, and point the runner at both:

```sh
dotnet msbuild Source/LiveTests/livetests.proj -t:Build
dotnet artifacts/livetests/runner/multiplayer-livetests.dll --mod "$PWD" \
  --test-mod artifacts/livetests/testmod --work-dir artifacts/livetests-work
```

`--keep-open` leaves both games running for inspection; `multiplayer-livetests cleanup` closes them and undoes the
mod changes afterwards. `--mod` also runs the core cases next to other mods. What the runner changes in the game's
`Mods` folder and how it is undone, the exit codes and the options are in the harness's README. To change the
harness and these cases together, set `LiveTestsHarnessSource` to a harness checkout.

**Log errors.** Any ERROR/FATAL line or `MpServerLog Error:` fails the run unless it matches a pattern in
[known-issues.json](known-issues.json) or in the harness's own list, which reports it as a known issue instead.
Delete an entry once its bug is fixed, so a regression fails again.

Current 1.7 builds ignore `-logFile` and log to stdout, which the runner captures into `<role>.log`.

This suite needs native game processes and is intentionally separate from `run-local-tests.sh`, which runs assembly
probes without starting RimWorld.
