# Live-test findings

## Cursor packets arrive while a rejoining client is loading (fixed)

Fixed: a packet that a rejoining client drops is logged as `MpServerLog Warning:`, which doesn't fail a run, and so is
an unreliable packet without a handler in any state. A reliable one outside a rejoin still throws. The same fix covers a
second bug, found in the code and shown by a unit test, never seen in a live run: a rejoin that started while a
fragmented packet was half received never got its world data. The half-received packet is now discarded when the state
changes. The rest of this section describes the behaviour before the fix.

Observed on RimWorld 1.7.4990 with the current runtime-fixes Multiplayer build.
The API-only run `live-suite-20261028-020753-752986` passed all 15 implemented
case assertions. Ideology/Anomaly ritual scenarios were blocked by unavailable
DLC. The overall report is FAIL because the client logged eight instances of:

```text
INFO MpServerLog Error: No handler for packet Server_Cursor in state ClientLoading
```

A later run also logged `No handler for packet Server_PlayerList in state ClientLoading` once during rejoin.
Both come from the same window: `Rejoiner.DoRejoin` switches the client to `ClientLoading` right after sending
`Client_RequestRejoin`, on the same connection and with `Lenient` set, while the server keeps sending to the player
as playing until `ServerPlayingState.HandleRejoin` moves it to loading. Packets in that window, such as the latencies
broadcast every second through `SendToPlaying`, are logged and dropped. Dropping player-list packets is harmless:
`ServerLoadingState` sends the full list after the world data. `Server_SyncInfo` was dropped in the same way: the last
sync opinions are part of the world data. The code is the same on upstream `codex/rimworld-1.7-runtime-fixes` and
`dev`. Reported upstream as [rwmt/Multiplayer#1015](https://github.com/rwmt/Multiplayer/issues/1015).

Reproduce with MP12: host a disposable game, connect a peer, create a production
join point, then invoke `Rejoiner.DoRejoin` on the remote peer. Cursor updates
continue while that peer downloads/reconstructs its game. The rejoin completes,
its fixture remains intact, and later synchronization checks pass. No engine
exception occurred in the final run.

The server's `ServerPlayingState.HandleCursor` broadcasts with `SendToIngame`.
The client handles cursor updates in `ClientPlayingState`, while `ClientLoadingState`
has no matching handler. A loading transition can also leave already-sent
unreliable cursor packets in flight. The evidence establishes an unhandled-packet
diagnostic during rejoin; it does not establish simulation data loss.

The test reporter includes semantic network errors even when the outer engine
severity is INFO.

## Long events stall while a game window is not shown (RimWorld 1.7.5028)

Connecting (`MpConnecting`), hosting and join points (`MpCreatingJoinPoint`) run as synchronous long events
with a label. Vanilla holds such an event until its loading window has been drawn once
(`LongEventHandler.QueuedLongEvent.ShouldWaitUntilDisplayed`, cleared by a repaint in
`DrawLongEventWindowContents`). On the Waylith engine a game window that is covered or otherwise not shown
gets no repaint while `Update` keeps running, so the event never starts. RIMAPI calls still work.

Observed on 2026-12-05 in 6 of 10 runs, as MP01 (client stuck connecting) or MP11 (join point never created).
A stuck client reported `MpConnecting` pending with `alreadyDisplayed: false` and an advancing frame counter;
bringing its window to the front ran the event within seconds and the client joined.

The test mod now lets these events run without the wait (`LongEventDisplayPatch`), and the report says so. The
Multiplayer code they run is unchanged. Players are still affected: a host whose game window is covered while a
join point is created holds it up until the window is shown again.

## MP14 needs the thing-filter finalizer

MP14 fails with "Drawing marker leaked after exception" on any Multiplayer build without
`e8f4c2c Clear thing filter context when drawing throws` (fork PR #30), whose marker reset is a postfix that a
throwing draw skips. With that commit, as on `integration`, MP14 passes.

## Coverage limitations

- MP09/MP10 do not have full ritual fixtures yet: Ideology/Anomaly are absent
  from this installation. MP16 verifies live Harmony 3 registration/prefix
  installation for all ten normal/psychic widget targets; that does not prove
  ritual role assignment serialization or ritual execution.
- MP14 tests real finalizers after a deliberately thrown final prefix. It
  verifies marker initialization and exception cleanup, without rendering a
  full storage tab.
- MP15 deliberately creates a local RNG mismatch as the terminal case. A
  detected desync is required for this case to pass. All earlier cases require
  healthy peers and matching fixture state.

Failed development runs are retained separately in ignored artifacts. The initial
reload probe called SaveAndReload locally and bypassed the join-point protocol;
the final test uses the production autosaving/join-point request. The initial
disconnect probe omitted the normal return-to-menu transition; the final fresh
connection test uses `GenScene.GoToMainMenu` and waits for the entry scene.
