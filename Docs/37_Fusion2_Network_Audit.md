# 37 — Photon Fusion 2 network audit (investigation only)

Date: 2026-12-07. Branch `Bug-fixes-polishes` at `54c9ad2`.
Scope: the eight areas in the owner's "Mandatory Technical Correction — Photon Fusion 2".
Method: code and configuration reading only. No runtime measurements have been taken yet. Nothing in the project was changed.
Each finding is marked **Evidence** (seen in code/config), **Inference** (follows from the code, not yet observed), or **To measure** (needs a run).

---

## 0. Summary

1. **Fusion is used only as a transport.** The game has no `NetworkObject`, no `NetworkBehaviour`, no `[Networked]` state, no RPCs, no `NetworkTransform`, no `FixedUpdateNetwork`, no Fusion input and no Fusion physics. Every game message is a Fusion *reliable data transfer* (`SendReliableDataToServer` / `SendReliableDataToPlayer`). The table is replicated by the game's own layer: a host-ordered stream of game commands, which every computer re-runs on its own copy of the table, plus whole-table snapshots and a 10 Hz pose stream.
   So most of the Fusion-specific items in the brief (State/Input Authority, Networked Properties, change detection, prediction/resimulation, NetworkTransform, Fusion host migration) **do not apply as written**. Each section below says so, then audits the game's own equivalent.
2. **Topology:** Fusion `GameMode.Host` (one player's computer hosts, Photon relay when a direct connection fails). `GameMode.Client` for guests. Fixed lobby region `eu` unless the player picks another; the region is part of the room code.
3. **Main risks found, ranked by likely player impact:**
   - **R1 (Evidence):** pieces another computer throws or drops (dice above all) run their own local physics here and are **hard-snapped** to the controller's state every ~0.25 s plus network delay (`PhysicalLooseObject.ApplyAccepted` writes `body.position`, rotation and velocity). The snap target is already one-way-latency old. That matches the "sync and buffer" reports for Collapse Floor.
   - **R2 (Evidence):** held-piece poses (10 Hz) carry **no sequence number or timestamp** and are applied as soon as they arrive. With no interpolation buffer, delay and jitter show directly as stutter. Guest → guest poses go through the host (two hops).
   - **R3 (Evidence):** commands, poses, whole tables and game-content uploads (64 KB parts) all share **one reliable channel per connection**. A large transfer or a lost packet delays everything behind it.
   - **R4 (Evidence):** some rule checks that run *inside* commands on every computer read **presentation-local state** (for example `HasMovedThisTurn` uses local move-tracking fields and the pawn tile read from local physics). Two computers can judge the same command differently. A divergence is caught only by a 3 s hash check (two misses → whole table re-sent).
   - **R5 (Evidence):** drawings trigger a **whole-table push** (`RecordTableMarkStep` → `MarkDirty`), replacing the table on every computer (Buy Phase playtest issue 6).
   - **R6 (Evidence):** there is **no latency or connection-quality display** at all. Fusion 2.1.3 offers the APIs (section 7).
   - **R7 (Evidence):** the host is a single point of failure: host leaving ends the room by design. Fusion host migration is off and the game's own takeover (MP-5) was removed.
4. **High ping or the EU region is not established as a cause of anything.** The mechanisms above would produce visible effects at any latency. Latency only makes them larger. Section 9 gives the tests that would establish causation.

---

## 1. Network topology

| Item | Finding | Where |
|---|---|---|
| Fusion version | **2.1.3 Stable, build 2390** (2026-09-17). Photon Realtime 5.1.20. | `Assets/Photon/Fusion/build_info.txt`, `PhotonRealtime/Code/RealtimeClientVersion.cs` |
| Game mode | `GameMode.Host` to create, `GameMode.Client` to join. No Shared mode, no dedicated server. | `Networking/FusionMultiplayerSession.cs:135`, `:157` |
| Room list | `JoinSessionLobby(SessionLobby.ClientServer)` | `FusionMultiplayerSession.cs:97` |
| Runner | One new `NetworkRunner` per connection on a DontDestroyOnLoad object; `ProvideInput = false`; callbacks only (no scene, no spawned objects). | `:397-405` |
| Peer mode | `PeerMode = 0` (single peer). | `Resources/NetworkProjectConfig.fusion` |
| Tick rate | Config `TickRateSelection` values are all `0`. **To measure:** read `runner.TickRate` / `runner.DeltaTime` at runtime. The game runs no gameplay on ticks. The tick rate only affects how often Fusion sends, which sets the floor on message delay. | `NetworkProjectConfig.fusion` |
| Reliable send budget | Asset: `GameReliableChannelSendCount = 1`. At runtime a copy raises it to **16** packets per send (CONTENT-SPEED). `ReliableDataTransferModes = 3`. | `FusionMultiplayerSession.cs:475-490` |
| Timeouts | Fusion `ConnectionTimeout = 10 s`. Game: guest "alive" every 2 s, host drops a silent guest after 12 s; hello 15 s. | config; `OnlinePlayPresenter.Join.cs:27-28` |
| Encryption | `EnableEncryption = true` (commit 4724e5c). | config |
| Region | Lobby region = player's pick (PlayerPrefs) → else `PhotonAppSettings.FixedRegion` (empty) → else **`"eu"`**. A room code carries its region (`eu-K7PQ2X`); joining by code connects to that region. `UseNameServer = 1`, no best-region ping is used for the lobby. | `FusionMultiplayerSession.cs:419-458`, `:688-720` |
| Rooms kept apart | `AppVersion = Application.version + "-cc1"`. | `:494-500` |
| Session lifecycle | Offline → Connecting → InLobby → JoiningRoom → InRoom → (Reconnecting) → back to lobby. Each step makes a fresh runner. Quit waits 600 ms to send a goodbye. | `FusionMultiplayerSession.cs`; `OnlinePlayBootstrap.cs` |
| Fusion simulation config not used | Lag compensation off, `PhysicsForecast` off, no `RunnerSimulatePhysics`. Unity physics runs in `FixedUpdate` (`m_SimulationMode: 0`, fixed step 0.02 s = 50 Hz). | `ProjectSettings/DynamicsManager.asset`, `TimeManager.asset` |
| `AssembliesToWeave` | Only `Assembly-CSharp` / `-firstpass`. The game's own asmdefs (`ConsoleCards.*`) are not woven, so they could not hold Fusion networked state even by accident. | config |

## 2. Authority architecture

Fusion State/Input Authority: **not used** (no NetworkObjects). The game's own authority model:

- **Host-ordered commands (Evidence).** Every table change is an `ITabletopCommand` submitted to `ReplicatedTableAuthority`. A computer runs its own command **at once** (optimistic). A guest then sends it to the host (`MsgCommand`, numbered). The host re-runs it on its own table through `HostCommandPolicy` (seat check, duplicate check, game checks), then broadcasts it **in one order** to everyone, the sender included. The sender recognises its own (`AlreadyApplied`). `OnlinePlayPresenter.Table.cs:580-700`, `:822-837`.
- **Refused guest command (Evidence).** The guest has already applied it. The host answers with a one-piece correction (`MsgPiece`) or the whole table, and a refused settling piece re-sends the whole table at most every few seconds (`RefusalReconciliation`). Until then the guest shows a state the host does not have.
- **Physical pieces = "one physics owner per piece" (Evidence).** `PhysicalObjectState.ControllingPlayerId` is the owner. Only the controller's computer commits checkpoints and the final rest. A resting piece another computer controls is kinematic here (`remoteRest`). Picking it up here makes this computer the controller (`BeginHold`). `PhysicalLooseObject.cs:560-575`.
- **Ownership conflicts (Inference).** Two players grabbing the same resting piece within one round trip both see a local `BeginHold`. The host accepts the first `Held` commit and refuses the second. The loser's piece is put back by `HeldReturnPolicy` + piece correction. Correct in the end, but the loser sees the piece jump back. **To measure** under 150 ms.
- **Dice (Evidence).** The thrower's computer is the controller. The settled face it reads travels in the commit (`SettledDieValue`), and the host keeps it (`TryHostRulesDie` no longer rewrites faces, `TrapFloorCartridge.HostRules.cs:339-360`). The result is therefore the same everywhere. **But the die shown on other screens is a local simulation that may show another face until the final rest snaps it (R1).**
- **Turn changes (Evidence).** A guest's End Turn is a request (`MsgEndTurn`) that the host decides (AUTH-ET).

## 3. State replication

| Fusion item | Status | The game's equivalent |
|---|---|---|
| Networked properties / collections | Not used | `MatchState` replicated by command replay; whole-table snapshots (`MsgTable`) for joins, refusals and repairs |
| RPCs | Not used | ~40 custom message types (`OnlinePlayPresenter*.cs`, `Msg*` constants) |
| Change detection | Not used | Each command's `Observe` handlers update the views; `PublicStateHash` + table hash every 3 s (`MsgCheck`) |

Findings:
- **Ordering (Evidence).** The game numbers its own messages and reorders them (`ReceiveOrdered`, `OnlinePlayPresenter.Table.cs:1650`). A gap older than 4 s is skipped and the whole table follows. Unnumbered (no ordering): poses, live pointer/strokes, content parts, alive, ballots.
- **Divergence check (Evidence).** The guest compares its hash with the host's every 3 s. It skips the check while it has unconfirmed commands, is waiting for a table, or is dirty. Two misses in a row → whole table. So a divergence can last **6 s or more** before repair, and longer while the guest keeps acting.
- **Local-only state that feeds rules (Evidence, R4).** Command executors read "evidence" from presentation: `HasMovedThisTurn` (`TrapFloorCartridge.TurnRules.cs:194`) uses local `moveStartTile` / `moveSpentByRule` fields and the pawn tile read from local physics. `StandsOnFloorCard` reads the local pawn pose. On a guest those can lag the host by one checkpoint. **To measure:** count `Replay Rejected` warnings and hash mismatches in a 150 ms / 5 % loss run.
- **Assist level (correction to the playtest audit).** It is sent **in order with the host's commands** (`MsgLevel`, ASSIST-ORDER), not only in the roster, so my earlier statement was too strong. A remaining window (Inference): a guest's own command run optimistically under its old level just before the host's change arrives.
- **Table marks (Evidence, R5).** Drawings are not commands. They ride whole-table pushes (`TableSessionService.RecordTableMarkStep` → `Online.MarkDirty()`).
- **Whole-table pushes from guests (Evidence).** `MarkDirty` also fires when `matchState.Revision` changes outside the command door (`OnlinePlayPresenter.Table.cs:427`). A guest's push replaces the host's table (`HostPush`, with `KeepHostPieces` protecting pieces only) and is broadcast to all. Anything the host did after the guest's snapshot and before the push arrives can be lost (Inference).
- **Reconnect reconstruction (Evidence).** A reconnecting guest gets the whole table plus its seat back by rejoin key. Local transient UI (open offers, tile picks, pending purchase) is not rebuilt.

## 4. Simulation integrity

- No `FixedUpdateNetwork`, `Render`, prediction or resimulation: **not applicable**.
- Game logic runs in Unity `Update` (composition, cartridge, online presenter tick). Physics runs in `FixedUpdate` at 50 Hz. Physical code times rest and checkpoints with `Time.unscaledTime` (Evidence).
- **Duplicate execution (Evidence).** Guarded by command ids (`AlreadyApplied`, `HostCommandVerdict.Duplicate`). Commands made while replaying are not run (`ReplicatedTableAuthority` notes). The computer that made the change sends its follow-ups.
- **Follow-up commands depend on which computer "acts" (Evidence).** Many rules steps run only on one computer (for example `RunForcedMove` "on the turn player's own computer", collapse "by the computer whose player threw the dice"). A dropped or late message therefore delays the whole step, not just a view. **To measure** with packet loss.
- **Frame-rate dependence (Inference).** Checkpoints are every 0.25 s of real time but are only sent when the controller's frame runs. A low-FPS controller sends fewer, larger corrections.

## 5. Network physics

- No `NetworkTransform`, no `NetworkRigidbody`, no Fusion physics forecast: **not applicable**.
- **Held pieces (Evidence).** The controller streams poses of held pieces at 10 Hz (`SendPoses`, max 32). Receivers call `FollowRemote` (`PhysicalLooseObject.cs:706`), which sets the held target directly. Positions are float32, with no timestamp, sequence or interpolation buffer (R2). The host validates and relays guest poses (`HostRelayPoses`, PHY-6).
- **Thrown or released pieces (Evidence, R1).** The release commit carries velocity. Remote computers simulate the body themselves from that velocity. Every accepted Dynamic checkpoint (every 0.25 s, `PhysicalLooseObject.cs:1316`) **sets `body.position`, rotation and both velocities** (`:542-580`). That is a teleport to a pose one-way-latency old, after which local simulation continues. Expected look: rubber-banding, dice tumbling differently, a final snap onto the reported face.
- **Interpolation.** Rigidbody interpolation is on for loose bodies (smooths between fixed steps only, not network samples).
- **Collisions with remote pieces (Inference).** A remote held piece follows its 10 Hz target with collisions on, so it shoves local pieces this computer does not own. Those local pushes are only committed if this computer controls them. Otherwise the controller's next checkpoint snaps them back.
- **Elimination (Evidence).** The out pawn's move off the board is done by "the seat's own computer, or the host for a seat nobody else plays" (OUT-PAWN-OFF). Refused physics commits of an out pawn were a known loop (P8A notes). Logging is in place.

## 6. Gameplay integrity under latency, jitter, loss

| Outcome | Same on every computer? | Notes |
|---|---|---|
| Die result | Yes (value in the commit) | Visual face may differ until rest (R1) |
| Tile collapse | Yes (`TrapFloorResolveCollapseCommand`) | Other screens can show the collapse before their dice settle (R1). `OnCollapseResolved` does not clear their preview or waiting state. |
| Turn progression | Yes (host decides End Turn) | |
| Elimination | Yes (command) | Visual pawn removal is seat-local, then replicated |
| Reactions / Abilities | Usually | Rule evidence read from local state (R4) can make one computer refuse what another accepts |
| Card ownership | Yes (host checks draws/payments) | Whole-table pushes from drawings can roll back in-flight Buy Phase changes (R5) |
| Game outcome | Yes, after repair | Divergence repaired by hash check (≥6 s) or refusal reconciliation |

None of this has been measured yet. Section 9 gives the tests.

## 7. Network diagnostics: Fusion 2.1.3 APIs (verified in `Fusion.Runtime.xml`)

| API | What it measures | Who can call it |
|---|---|---|
| `NetworkRunner.GetPlayerRtt(PlayerRef)` | Fusion transport round-trip time **in seconds**, *including processing time on the other machine*, so it reads higher than an ICMP ping | Host: every client. Client: only its own (to the host). |
| `NetworkRunner.CurrentConnectionType` | `Direct` or `Relayed` (through Photon) to the remote server | Any |
| `NetworkRunner.GetPlayerConnectionType(PlayerRef)` | Same, per client | Host only |
| `NetworkRunner.TryGetFusionStatistics(out FusionStatisticsManager)` → `SimulationSnapshot` | Per-update Fusion statistics (`FusionStatType`) | Any |
| `NetworkRunner.TickRate`, `DeltaTime` | Actual tick rate in use | Any |
| `NetworkProjectConfig.NetworkConditions` | **Simulated** delay, jitter and loss (already present, disabled: 150 ms delay, 50 ms jitter, 5 % loss) | Test builds |

What each displayed number should mean (proposal, for decision):
- **"Ping to host"** (guest): `GetPlayerRtt(LocalPlayer)` × 1000, ms. Transport RTT, guest ↔ host, including the relay when Relayed.
- **"Ping" per player** (host list): `GetPlayerRtt(player)` for each client.
- **Guest-to-guest delay** is not a Fusion number. Everything between guests goes through the host, so it is about RTT(A)/2 + RTT(B)/2 + host processing.
- **"Action confirm time"** (game level, recommended): time from a guest's `MsgCommand` send to its own command coming back from the host (`AlreadyApplied`). It is the delay players feel for turns and actions, and includes queueing behind content and tables (R3).
- **Connection label:** Direct / Relayed from `CurrentConnectionType`.
- Never log room codes, chat or hidden cards with these (existing rule).

## 8. Recovery

- **Fusion host migration:** disabled (`HostMigration.EnableAutoUpdate = false`), `OnHostMigration` empty. The game's own takeover (MP-5) was turned off (NO-TAKEOVER, `OnlinePlayPresenter.Host.cs:205-233`) because it ran on stale copies and failed inside `StartGame`. **Host leaving ends the room** (owner decision, commit 59bc1fb).
- **Guest connection loss (Evidence):** `OnShutdown` → reconnect as a new runner to the same code, retries at 1, 2, 3, 5, 8, 10 s (~29 s total). A gone room ends the session. On re-entry the rejoin key gives the seat back and the host sends the whole table.
- **Guest departure (Evidence):** goodbye message on quit; otherwise Fusion timeout 10 s or game alive-timeout 12 s; then a departure grace.
- **Gaps (Inference / To measure):** commands a guest made just before its connection dropped are lost (not re-sent). The whole table on return overrides them, without telling the player. Transient UI (offers, picks, purchase in progress) is not restored.

## 9. Reproducible tests to establish causation (none run yet)

Setup: Editor host + MH1 guest, same Wi-Fi, same region. Fusion `NetworkConditions` **enabled only in a test build**. Logs: `[Online]`, `[Authority]`, `Replay …` warnings, hash mismatches.

| # | Condition | Action | Record | Shows |
|---|---|---|---|---|
| T1 | none (baseline) | 20 floor-dice throws by the guest | face on host screen vs guest screen at rest; snap count | R1 at zero added latency |
| T2 | 150 ms ± 50 ms | same as T1 | same | whether R1 grows with latency |
| T3 | 5 % loss | drag a pawn in circles 30 s | pose stutter, `Replay Rejected` count | R2, R3 |
| T4 | baseline, then 150 ms | Collapse Floor 10× | time between tile collapse and dice settling on the other screen | issue 2 |
| T5 | baseline | guest draws while host buys | purchase state before/after; whole-table count | R5 |
| T6 | 150 ms | guest uses an Action right after moving, in Full | host vs guest verdict; hash mismatch | R4 |
| T7 | guest joins mid-game (content upload running) | host rolls dice | action-confirm time during upload | R3 |
| T8 | pull the guest's network for 5 s, then 40 s | reconnect | seat back? table right? lost actions? | section 8 |
| T9 | runtime log once | — | `runner.TickRate`, `CurrentConnectionType`, `GetPlayerRtt` | section 1, 7 |

Testing the EU region as a cause: run T1–T4 with both machines in the EU region and then with a non-EU pick at equal measured RTT. If the symptoms follow RTT and not region, the region is not the cause.

## 10. Decisions for the owner before any implementation

1. Approve the test plan in section 9, and say whether I may add a temporary, test-build-only diagnostics log (RTT, connection type, tick rate, action-confirm time). That is a code change, so I am asking first.
2. The display design for section 7 (what goes on screen, where, which numbers).
3. Whether R1/R2 should be addressed inside the current custom layer (interpolation buffer for remote poses and checkpoints) or by moving physics replication to Fusion objects. The brief says no topology migration in this phase, so this is only flagged.
4. Order of the playtest fixes (issues 1–7) relative to this work.

---

## 11. Test results (doc 38, run 2026-12-07)

Run by Claude through computer use, on one PC: Editor host (Unity 6000.5.4f1, Play mode, seat Red) and `Builds\MLP\MH1` guest (development build, seat 2 "Legionary – Blue"). Lobby region **Asia** (listed in the public lobby list), connection **Direct**, tick **64 Hz** on both (T9). Numbers come from the `[NetDiag]` lines of `Logs\Editor.log` and MH1's `Player.log`, summed over each test's line range. Only one screen could be watched at a time, so "on the other screen" observations are spot checks, not continuous viewing.

### 11.1 Results per test

| # | Network on MH1 | What was done | Logs (host / guest) | Seen on screen |
|---|---|---|---|---|
| T9 | none | read from every run | tick 64 Hz, Direct both ways. Baseline RTT: guest 23 ms avg (16–56), host 31 ms avg (24–116) | — |
| T1 | none | 20 guest d6 flicks | Guest: 158 confirms, avg 146 ms, max 267 ms. Host: 66 poses, longest gap 144 ms; 114 remote snaps, avg 0.34, max 32.5 units. Throw 1 flew off the table; its window alone had 7 snaps avg 5.07 units. The other 107 snaps average about 0.03 units. `dice face changed` 0, refusals 0, hash mismatches 0 | No visible jump seen on the guest. One throw right after T8a: guest showed **5**, host showed **3**. The guest kept 5 for about a minute, until the T8b whole-table resync set it to 3 |
| T2 | delay 150, jitter 50, loss 5 | 20 guest d6 flicks | Guest RTT 105 ms avg (83–150). Guest: 141 confirms, avg **210 ms**, max **367 ms**. Host: 59 poses, longest gap **282 ms**; 101 remote snaps, avg 0.03, max 0.30 units. `dice face changed` 0, refusals 0 | Two spot checks. Throw 3: 5 and 5. Throw 12: guest **1**, host **3**; within about 10 s the guest's own die changed to 3 |
| T3 | same | 30 s slow circles by the guest, then 30 s by the host. **A d4 die was used**: the table has no loose pawn, and the piece taken for a pawn is the d4 | Guest → host: 510 poses, longest gap **171 ms**. Host → guest: 514 poses, longest gap **317 ms**. Replay refused 0, piece fixes 0, hash mismatches 0. Confirms avg 206–214 ms | The d4 ended in the same place on both screens. Stutter during the drag could not be watched (one screen at a time) |
| T5 | none | Host drew 3 Abilities and tried to buy Jump. Meanwhile the guest drew 6 pen strokes (Draw tool through the **I** key) | Guest: **7 whole-table pushes, 63 KB** (about 9 KB each, one per stroke). The host's `tables in` stayed 0: the probe does not count guest pushes arriving at the host | Each stroke that reached the host closed the host's open buy UI: the Ability Draw panel twice, and the **Buy Card payment dialog** once, mid-selection (3 of 3). Control: switching windows for 6 s with no stroke left the panel open. The draw itself survived (deck 26 → 23, "Buy from your draw" still offered). The purchase could not be finished: with a valid selection (▲, ▶, A, X; "4 of 4 selected"), "Use 4 cards to pay" did nothing even with no guest input. Cause not found; it may not be a network issue. The host pressed Done Buying ("Buy Phase: you are done"). Money and turn order were not compared on both screens |
| T7 | none | MH1 closed and relaunched, then joined from the lobby list. The host flicked the d6 5 times during the join. The guest then rolled the d6 and moved the d4 | Join → host table applied within the first 5 s window. Seat restored by the saved seat key (seat 2). Content upload: **1 part, 0 KB**; the host had no custom content, so R3's upload case was **not** reproduced. Guest's first actions: 14 confirms, avg 142 ms, max 200 ms, `waiting for host` max 2, no refusals. Host: one held-piece pose gap of **900 ms** during the guest's first drag; all other gaps ≤ 124 ms | MH1 showed the table about 5 s after Join. The host's last face (3) was correct on MH1. The guest's first roll and move were not slow or refused |
| T8a | none | MH1 suspended 5 s (`NtSuspendProcess`, the call behind Resource Monitor's Suspend Process), then resumed | No `[Online]` line on either side; no reconnect. RTT max 182 ms (host), 250 ms (guest) | Same seat, same table. The next throw was accepted |
| T8b | none | MH1 suspended 40 s, then resumed | Host: `Player 1's connection closed (connection 5); their seat waits for them` (Fusion timeout, about 10 s), then `Player 1: Restore`. Guest: `Disconnected from the host (Timeout)` → back in the room → whole table asked for and applied (2 tables in, 19 KB), seat 2, all within one 5 s window after resume | Same seat; the table matched the host's. No action was in flight, so loss of a pending action was not tested. The stale die face from T1 was corrected by this resync |
| T4a, T4b, T6 | — | Not run in this room; run later in a fresh room, once each (see 11.5) | — | The game stayed in the Round 1 Buy Phase here (see 11.4) |

### 11.2 Findings (cause and evidence)

1. **A die's face can differ between the thrower and the host, and stay different (R1). Observed.**
   - Baseline, after T8a: the guest showed 5 and the host 3 for about a minute. Only the whole-table resync in T8b fixed it.
   - T2: the guest showed 1 and the host 3, corrected on the guest within about 10 s.
   - Neither case moved `dice face changed`, because the probe counts only *remote* dice on an observer, not the thrower's own die.
   - *Inference:* the host resolves the face from its own simulation, and the thrower's local value is only replaced by a later checkpoint or a whole table. This contradicts §6's "Die result: Yes (value in the commit)" from the thrower's point of view.
   - Next measurement: log each die's face at rest on the thrower against the host's accepted value.
2. **Drawing resets the host's Buy Phase UI (R5, playtest issue 6). Observed, 3 of 3.**
   - Each pen stroke sent one about 9 KB whole-table push from the guest. Each closed the host's open Ability Draw panel or Buy Card dialog. Switching windows alone did not.
   - The draw state itself survived. Whether a purchase in flight can be lost was not shown, because the purchase could not be completed (see 11.1, T5).
3. **Latency makes confirms and pose gaps clearly worse; snaps stay small for one die (R1/R2).**
   - From T1 to T2, guest RTT went from about 23 to about 105 ms, and action confirm went from 146 to 210 ms avg (max 267 → 367).
   - Longest held-piece pose gap: host view 144 → 282 ms; guest view 317 ms in T3.
   - Remote snap size did not grow (avg about 0.03 units). One die does not reproduce the Collapse Floor case, which was not run.
4. **Action confirm is about 6× RTT even at baseline.** 146 ms average against 23 ms RTT, so most of the confirm time is not transport.
   - *Inference:* host frame and command processing, or the Editor host's frame rate.
   - *To measure:* the same test with a built host.
5. **Pose stream gaps.** A single 900 ms gap on the host during the guest's first drag after joining (T7), with 5 % loss off. This suggests a stall right after join (R3, sharing the reliable channel with the join's table and content traffic). *Inference*, from one occurrence.
6. **Reconnect works as designed (§8).** A 5 s freeze is absorbed. A 40 s freeze gives a Fusion timeout at about 10 s, the seat waits, and after resume the guest is back in the same seat with the host's whole table within about 5 s.
7. **Simulated network is weaker than configured.** `delay=150, jitter=50, loss=5` raised the guest's RTT by about 80 ms, not the +150–300 ms doc 38 §3 expected. Fusion seems to delay one direction only, or to apply part of the delay. T2/T3 therefore ran at about 100 ms RTT.
8. **Measurement caveats.**
   - The Editor host's RTT and frame time spike while it is not the focused window (host RTT max 708 ms in the T5 window).
   - The host labels the guest "Player 1" in `[Online]` lines while the table shows seat 2 / Legionary.
   - Throw 1 of T1 left the table (32.5-unit snap, out-of-bounds recovery) and inflates T1's averages.

### 11.3 Probe gaps to fix before the next run (diagnostics only)

- Count whole-table pushes **received** by the host (`tables in` stays 0 while the guest pushes).
- Compare the thrower's own die face at rest with the host's accepted face (finding 1 is invisible to the current counters).

### 11.4 Second attempt in the first room (stopped)

After the owner pressed Done Buying, the first room reached round 1's Move Phase with MH1 at delay 150 / jitter 50 / loss 5.

1. **A refusal that was correct.** MH1 dragged the Blue pawn and the host answered `Pawn move refused (Full, NotYourPawn)`. MH1 was the **Red** seat. The portrait at the top of each screen shows the *other* player, not the local one, and I misread it. The host was right. (A first version of this section called it a seat mix-up after reconnects; that was wrong.)
2. **The guest lost the room and could not get back in.** About a minute later MH1 logged `The connection to the host closed (shutdown GameNotFound)`. Its rejoin failed with Photon `Game does not exist` (32758), then `HostClosedRoom`. The host kept running, logged `Player 1's connection closed (connection 8); their seat waits for them`, and never logged a room close. Nothing was suspended at the time. Cause not found; this room had already had five reconnects.
3. **MH1's in-game buttons ignored mouse clicks** in that long-running copy ("Return to Main Menu" on the session-ended banner, and earlier Done Buying), while dragging table pieces worked. In the fresh MH1 of 11.5, right-click menus and their buttons worked. So this looks tied to that copy's long session, not to the build.

### 11.5 Fresh room: T4a, T6 and T4b (one run each)

New room (Asia, Direct, tick 64 Hz, Full assist). The host is Legionary (Blue, seat 1), MH1 is Player 1 (Red, seat 2). Both pressed Done Buying from the Ability deck's right-click menu. The floor turn collapses a tile when both floor dice are thrown after the round-end prompt (die → Roll, twice), then **Collapse** in the popup. Both collapses were triggered on the host and watched on MH1.

| # | Network on MH1 | What was done | Logs (host / guest) | Seen on screen |
|---|---|---|---|---|
| T4a | none | Round 1: one floor collapse, tile (5,4). Both pawns still at their start places, off the floor | Host: RTT 31 ms avg; no snaps, no table sends, no fixes. Guest: the dice roll gave 7 remote snaps, avg 0.03–0.04, max 0.17 units | MH1 showed "Tile (5,4) collapsed" within a few seconds. No piece moved on either screen. The hole showed on the host's board only after the floor turn ended |
| T6 | delay 150, jitter 50, loss 5 | Round 2, guest's turn: move the Red pawn onto the floor, then **at once** use an Ability | Guest RTT 112 ms avg. Guest: 14 confirms, avg **244 ms**, max **362 ms**, `waiting for host` max 2; 1 table in (7 KB). Host: 2× `Pawn move refused (Full, TooFar)`, 1 piece put back, poses 23 (longest gap 152 ms). Replay refused 0, hash mismatches 0 | Try 1: an instant drag flicked the pawn; it rolled 3.5 units onto a refused tile, the host refused (TooFar) and put it back on both screens. A test-input artifact, not a rules disagreement. Try 2 (slow drag): accepted, the pawn landed on a **Blind Trap**, and the guest at once used **Shield** as a Reaction. Both screens logged "used Shield: the trap is blocked". The starting Ability (Shield) is a Reaction, so "use an Action" became "use a Reaction right after moving" |
| T4b | same | Round 2: one floor collapse, tile (1,4), Red pawn on the floor but not on that tile | Guest RTT 106 ms avg. Guest: 34 remote snaps, avg 0.65 units, **max 17.31 units**, in the window of the first throw of the two floor dice. The other windows stayed at max 0.09–1.07 units. Host: no snaps. No fixes, mismatches or table sends | MH1 showed "Tile (1,4) collapsed" within about 3 s. The 17-unit snap was not seen (only the board was watched); it means one floor die ended far from where MH1's own simulation had it |

Findings from this room:

1. **With delay, a host-thrown die can land far from where the guest simulated it (R1).** One 17-unit correction of a floor die on MH1, against a max of 0.17 units without delay. The face still matched (`dice face changed` 0). Single occurrence.
2. **T6 found no disagreement:** move, trap and Reaction were judged the same on both computers, with no replay refusals or hash mismatches. That is one rep, with a Reaction, not the five Action uses doc 38 asks for.
3. **T4 did not test the risky case.** Neither collapse hit a tile with a pawn on it. So "pieces in the wrong place after a collapse" was not exercised.
4. **A rejoined guest's Activity log starts empty** ("Nothing yet."), while the host keeps the history. Seen after every MH1 relaunch.
5. **The Trap Floor setup screen has its tabs swapped:** "How to play" shows the setup (players, difficulty, START) and "Setup" shows the rules.

### 11.6 Still to run

- T4a/T4b with a collapse under a pawn, and with more repeats (doc 38 asks for 10). Each collapse needs a full round: Buy Phase, both turns, floor turn.
- T6 five times, with Action Abilities bought in the Buy Phase. This needs a purchase that completes; T5's pay button did nothing (11.1).
- T5's purchase result on both screens.
- MH1's `netdiag.txt` still holds `delay=150 / jitter=50 / loss=5`.

---

## 12. M0 — networking audit and root-cause investigation (2026-12-08, for owner review)

Status: **submitted for review. No production fix, no topology change, no rule change was made.** Every code change in M0 is a diagnostic gated by `NetDiagnosticsSwitch.Enabled` (a development build or the Editor, with `netdiag.txt` present). Without that file the game behaves exactly as before.

Labels used below: **CONFIRMED** = seen in code *and* in a run; **OBSERVED** = seen in a run, cause not proven; **HYPOTHESIS** = a candidate cause not yet proven; **CODE** = follows from reading the code, not yet seen in a run.

### 12.1 Evidence kept

| Item | Value |
|---|---|
| Archive | `Logs/M0_Archive/2026-12-07_run/` (git-ignored, about 20 MB): `logs/` (Editor.log, Editor-prev.log, MH1 Player.log and Player-prev.log), `config/` (both `netdiag.txt` files used), `scratch/`, `screens/` (241 screenshots), `MANIFEST.md` (SHA-256 of every file, environment, limits) |
| Code the runs used | `54c9ad2` plus the uncommitted diagnostics. HEAD at archive time: `41387d2` (parallel UI work, branch `Ui-Game-Flow`) |
| Unity / Fusion | Unity 6000.5.4f1. Photon Fusion 2.1.3 Stable build 2390, Photon Realtime 5.1.20 |
| Topology | Fusion `GameMode.Host` / `GameMode.Client`, used only as a reliable-data transport (§0). One Windows PC: Editor host + standalone development builds. Region Asia, connection Direct, tick 64 Hz |
| Builds for the next runs | `Builds/MLP/LG1` rebuilt 2026-12-08 00:53 with the M0 diagnostics (menu *Console Cards ▸ Debug ▸ Privacy ▸ Build normal online test copy*). `MH1` refreshed from it (its `Profiles` kept), `MH2` new. Each has an **empty** `netdiag.txt` (diagnostics on, no simulated network) |

Instrumentation limits (also in `MANIFEST.md`):
- One PC, so "network" delay, jitter and loss are Fusion's simulated `NetworkConditions`, which add only about 80 ms RTT for `delay=150` (§11.2-7). Real 300–500 ms RTT has not been produced.
- One operator watching one screen at a time: "other screen" observations are spot checks.
- An unfocused Editor host throttles (RTT and frame-time spikes), which colours host-side timings.
- The probe in the 2026-12-07 runs did not count pushes arriving at the host, did not compare the thrower's die with the host's, and logged no lifecycle, click or payment detail. All four are fixed in 12.2 but **no run has used them yet**.

### 12.2 Diagnostic changes (isolated, off by default, no behaviour change)

All lines are marked `NET-DIAG` or `M0` and only log or count when `NetDiagnosticsSwitch.Enabled`. No room code, chat, name or hidden card is written. Nothing new allocates per frame while nothing happens (strings are built only when a line is written, on an event or every 5 s).

| File | Change | Covers |
|---|---|---|
| `Runtime/Application/Authority/NetDiagnosticsSwitch.cs` | `LargeCorrectionUnits = 1`, `Tick` (last Fusion tick, for log lines outside the runner) | all |
| `Networking/NetDiagnosticsProbe.cs` | Sets `Tick`; `NoteLifecycle()` logs `[NetDiag] lifecycle (…)` on each change of running / cloud ready / connected / session valid / room open, with player count and tick | E |
| `Networking/FusionMultiplayerSession.cs` | `[NetDiag] session:` lines on player joined/left (with tick) and on connected to the host (with Direct/Relayed) | E |
| `Presentation/Composition/OnlinePlayPresenter.cs` | Each queued message keeps its arrival time; the wait in the inbox is measured when it is read | confirm stages |
| `Presentation/Composition/OnlinePlayPresenter.Table.cs` | Host's own work per guest command (Stopwatch); `HostPush` now counts the push it received (`DiagTableIn`); whole-table apply begin/end | B, confirm stages |
| `Presentation/Composition/OnlinePlayPresenter.Diagnostics.cs` | `[NetDiag] whole table applied (…)`: revision before → after, packet revision, tick, **purchase pick open → kept / LOST**, payment active → none. `[NetDiag] click at (x,y): top UI …, N UI hit(s); event systems N, current on/OFF, selected …` on each left click. Table line adds inbox wait, host work, revision, tick | B, C, F, confirm stages |
| `Presentation/Interaction/PhysicalLooseObject.cs` | `[NetDiag] large correction:` for any remote snap ≥ 1 unit, with kind, id, jump, tick, frame, local mode/pos/vel/angvel/kinematic/gravity/sleeping/interpolation/parent **before**, accepted mode/pos/vel/angvel, revision and controller **after**. `[NetDiag] die … at rest: table value V, face here before F, face shown S, thrown here / on another computer … — FACE DIFFERS FROM VALUE` on every computer, thrower included | A, D |
| `Presentation/Interaction/LocalPhysicalObjectAuthority.cs` | `[NetDiag] die … committed here: value V (rules result X), mode, accepted/refused here, revision, tick` | A |
| `Editor/Board/TrapFloorFixtureMenu.cs` | Editor-only test tooling (owner decision D2a): *Give seat N / Jump, Run, Arm and Disarm, Safe Search*. Not a diagnostic, and in no player build | 4.5 |
| `Presentation/Composition/TrapFloorDevFixtures.cs` | Editor-only test tooling (owner decision D2b): `GiveSeatAbility` allowed for the normal-room host; one whole-table send carries the owner | 4.5 |
| `Presentation/Composition/TrapFloorCartridge.cs` | `IsPurchasePaymentReady` names the failing check (`[NetDiag] payment not ready with N card(s) chosen: …`): pick cleared / hand not found / card not in hand / cost not paid exactly. Return values unchanged; it runs only when the selection changes or Confirm is pressed | C |

Compiled in Unity 6000.5.4f1 on 2026-12-08 with **0 errors and no new warnings** (one obsolete-API warning in the click line was removed). To remove all of it later: delete the `NET-DIAG` / `M0` code; `netdiag.txt` must never be committed.

Action-confirm latency now splits into four stages: **guest send → host inbox wait (host's `inbox wait`) → host work (`host work`) → back to the guest's inbox (guest's `inbox wait`)**. The rest of the guest's `confirm` time is network and frame timing both ways.

### 12.3 Investigation results

#### A. Dice face divergence — OBSERVED, root cause NOT confirmed

- **Seen:** a *generic* d6 thrown by the guest at rest showed **5 on the guest, 3 on the host** for about a minute (baseline), and **1 vs 3** in T2. The guest's own die was later corrected (whole-table resync, or within about 10 s).
- **Which layer:** observer-side counters (`dice face changed`) stayed 0, so remote dice on the observer matched the value they received. The divergence is between the **thrower's local die** and the **host's accepted value**.
- **Rules dice are protected (CODE):** the floor-collapse X/Y dice and a Blind d4 are awaited from the host (`awaitingHostDice`). The collapse tile comes from the host's value, and T4a/T4b showed no face difference. Registration: `OnlinePlayPresenter.Table.cs:531` (`IsRulesDie`, `TrapFloorCartridge.HostRules.cs:324`).
- **Generic dice (CODE):** they are *not* awaited. `TabletopComposition.TakeHostDieResult` (`TabletopComposition.Online.cs:97`) ignores them, and `TryHostRulesDie` keeps the thrower's face (P8A face-thrown rule). By the code, the host should end with the **thrower's** value, so a host showing another face contradicts the expected path.
- **Gameplay consequence:** none found in rules: no Trap Floor rule reads a generic die. It is visual or local-value only, but a player reading the die sees a different number from their opponent.
- **Hypotheses (to separate with the 12.2 lines):**
  - **H-A1:** the thrower's final `Sleeping` commit was refused or lost, and the host kept its own simulated rest.
  - **H-A2:** the thrower's die woke after its commit (a nudge or a remote push) and resettled on another face locally, without a new commit.
  - **H-A3:** the face read on one computer differs from the face drawn (reader vs mesh orientation).
- **What decides it:** `die … committed here` on the thrower plus `die … at rest` on both. Different committed and accepted values point to H-A1. Same committed value but a later different "face shown" on the thrower points to H-A2. Value equal but "face shown" different points to H-A3.

#### B. Whole-table updates and UI resets — CONFIRMED

Trace of one pen stroke (guest side → host → every other guest):
1. `TabletopComposition.Marks.cs:951` → `TableSessionService.RecordTableMarkStep` (`TableSessionService.cs:1011`), which calls `host.Online.MarkDirty()` at `:1013`. The same path runs for hex grid, shapes, labels, erase, clear (`Marks.cs:980-1144`) and table toys (`Toys.cs:795, 1203, 1267, 1282`). `TrapFloorCartridge.FloorSetup.cs:103` also calls `MarkDirty`.
2. `OnlinePlayPresenter.MarkDirty` (`OnlinePlayPresenter.Table.cs:487`) → `SendWholeTable` (`:494`) → on a guest `PushTableToHost` (`:993`), about **9 KB per stroke**.
3. Host: `HostPush` (`:1002`) → `KeepHostPieces` (`:1021`, protects physical pieces only) → `ApplyPacket` (`:1130`) → `TabletopComposition.RestoreOnlineSnapshot` (`TabletopComposition.Online.cs:260`).
4. `RestoreOnlineSnapshot` calls `Shutdown(true)` (`:292` → `TabletopComposition.cs:746`), which **clears `pendingPurchaseDefinitionStableId`** (`TabletopComposition.cs:889`) and destroys every view, then `InitializeActiveSession` rebuilds them (`:297`). Only a local `pendingControllerPurchaseState` is carried over (B01, `:278-279`).
5. The host then `BroadcastTable`s (`:967`) the result to every other guest, and each repeats step 4.

Effects:

| Area | Effect | Status |
|---|---|---|
| Buy Phase panels / card selection | Ability Draw panel and Buy Card payment dialog closed by each stroke, 3 of 3 | CONFIRMED |
| Purchase pick | `pendingPurchaseDefinitionStableId` cleared on every restore | CODE |
| Turn state, money, deck counts | Kept (replicated data; deck 26 → 23 survived) | OBSERVED |
| A drag in progress on the receiving computer | Its view is destroyed by `Shutdown` | CODE, not run |
| An open Reaction / trap popup | UI only, so expected to close | CODE, not run |
| Host changes made after the guest's snapshot | Can be overwritten by the push (only pieces are protected) | CODE (§3) |

Frequency and size: **one whole table per mark step**, about 9 KB (T5: 6 strokes → 7 pushes, 63 KB), plus one broadcast per other guest. With 4 players that is 1 push + 2 broadcasts per stroke, each rebuilding the whole presentation.

#### C. Purchase failure — OBSERVED, cause NOT confirmed

- **Code path:** the button is wired in `FocusedCardSelectionView.cs` (around lines 146–157). `Confirm` (`:393`) returns **silently** when `model.CanConfirm` is false. `CanConfirm` is `TrapFloorCartridge.IsPurchasePaymentReady` (`TrapFloorCartridge.cs:486`). `RefreshSelectionState` (`:375`) sets `interactable` only when the selection changes.
- **Evidence:** the archived T5 log has no `[Payment] Began` line, so `ConfirmFocusedPurchasePayment` (`:516`) never passed its first check.
- **H-C1 (from B):** a whole-table restore cleared the pick (`TabletopComposition.cs:889`) while the selection view stayed or was reopened with its old model. The button then looks enabled but `Confirm` returns.
- **H-C2:** `ControllerInputCostEvaluator.EvaluateExact` rejected the chosen set (a rules or data issue, not networking).
- **What decides it:** the new `[NetDiag] payment not ready … : <reason>` line on the next attempt.
- **Offline control still to run:** the same purchase in a solo or offline session. If it fails there too, C is not a networking issue.

#### D. The 17-unit correction — OBSERVED once, link to earlier reports is a HYPOTHESIS

- **Seen:** T4b (MH1 at ~106 ms RTT). One floor die thrown on the host was corrected by **17.31 units** on MH1. Every other snap in that run was ≤ 1.07 units, and the largest without delay was 0.17. The face matched.
- **Mechanism (CODE):** `PhysicalLooseObject.ApplyAccepted` (`PhysicalLooseObject.cs:514`) writes `body.position` (`:544`), rotation and both velocities for each accepted checkpoint of a piece controlled elsewhere. The observer simulates the throw itself between checkpoints that are one-way-latency old; when its simulation differs (a bounce, a collision with a local piece), the next checkpoint teleports the die.
- **Link to the earlier "flying, disappearing, wobbling" reports (HYPOTHESIS):**
  - A long correction looks like the die vanishing and reappearing.
  - Repeated small corrections every 0.25 s look like wobble.
  - A die that flew off the table on the observer's simulation but not the controller's (T1 throw 1: 32.5 units, out-of-bounds recovery) looks like a flying die.
- **What decides it:** the new `large correction:` line, which records the local state before and the accepted state after with the tick, so each event can be classified (diverged bounce, local collision, out-of-bounds recovery, parent change).

#### E. Room lifecycle failure — OBSERVED, cause NOT confirmed

Each layer separately, for the lost room in §11.4:

| Layer | What the logs show |
|---|---|
| Room visibility | The room was listed in the public lobby before the failure. Visibility after it is unknown (not logged then) |
| Session existence (Photon cloud) | The guest's rejoin got **32758 `Game does not exist`**, then `HostClosedRoom`. The cloud no longer had the room |
| Host runner | The host kept running, logged the guest leaving ("seat waits"), and **never logged `OnShutdown`** or a room close |
| Authentication | No authentication error on either side |
| Timeout | The guest's reason was `GameNotFound`, not `Timeout` |
| Region | Asia throughout; no region switch |

- **H-E1:** the Editor host lost its Photon cloud room membership (for example while throttled, unfocused, after five reconnects) while its runner and direct link stayed alive. The guest's reconnect then looked the room up in the cloud and found nothing. Relevant code: `FusionMultiplayerSession` callbacks (`:662-790`), `RoomFailed` (`:287`), `UpdateRoom` setting `IsOpen` (`:182`).
- **What decides it:** the new `lifecycle` line on the host shows whether *cloud ready* or *session valid* drops while *running* stays on.

#### F. Long-running input failure — OBSERVED, cause NOT confirmed

- **Seen:** in the long-running MH1 copy, UI buttons ("Return to Main Menu", Done Buying) ignored clicks while table pieces could still be dragged. A fresh copy worked.
- **What this rules in:** pieces are hit by physics raycasts, buttons by the UI `EventSystem`. So the Input System still delivered the mouse, and the **UI raycast path** failed.
- **Hypotheses:**
  - **H-F1:** a second or disabled `EventSystem` after scene or UI rebuilds.
  - **H-F2:** an invisible full-screen raycast blocker (a modal left active after a whole-table rebuild or the session-ended banner).
  - **H-F3:** a canvas or `GraphicRaycaster` rebuilt without its camera.
- **What decides it:** the new `click at …` line names the top UI object under the click, the number of hits, the EventSystem count and whether it is enabled.

### 12.4 Requirement matrix (M0 §4 and §5)

PASS / FAIL only where a run showed it. "1 rep" means a single repetition where the brief asks for more.

| # | Requirement | Status | Evidence / reason |
|---|---|---|---|
| 4.1 | Floor collapse ×10 per condition (baseline, delay) | **NOT RUN** | 1 of 10 each (T4a, T4b) |
| 4.2 | Collapse on an occupied tile | **NOT RUN** | Fixture exists: *Stage ▸ Put seat N pawn on the collapse tile* (`TrapFloorFixtureMenu.cs:77-80`) |
| 4.3 | Grand Exit protection and reroll | **NOT RUN** | Fixture: *Stage turn pawn next to: Grand Exit* (`:54`) |
| 4.4 | Real pawn dragging | **PASS (1 rep)** | T6 try 2: accepted on both at ~112 ms RTT. Try 1 refused correctly (`TooFar`) after a flicked drag |
| 4.5 | ≥ 5 real Action card executions | **NOT RUN** | Unblocked by owner decisions D2, D2a and D2b: the host gives the Action cards with the fixture. Needs a joined guest copy |
| 4.6 | Reactions, no duplicate effects | **PASS (1 rep)** | Shield after a Blind Trap: one "used Shield" on both computers, no replay refusals |
| 4.7 | Elimination with players remaining; turn marker after; elimination authority and permissions | **NOT RUN** | Needs 3+ players for "players remaining" |
| 4.8 | Team outcome | **NOT RUN** | Needs 4 players |
| 4.9 | Repeated reconnects | **FAIL** | After 5 reconnects in one room the guest could not return (E) |
| 4.10 | Long-session stability | **FAIL** | Room lost (E) and UI clicks dead in the long-running copy (F) |
| 4.11 | Ability mechanics kept separate from network failures | Done | No ability-mechanic issue is counted as a network failure here; C is flagged as possibly not networking |
| 5.1 | 4 players at measured RTT ≈ 100 / 200 / 300 / 500 ms | **BLOCKED** (owner, D1) | Only ~100 ms has been reached (2 players) |
| 5.2 | Asymmetric latency and jitter | **BLOCKED** (owner, D1) | Possible (one `netdiag.txt` per copy) |
| 5.3 | Packet loss 1 / 3 / 5 % | **BLOCKED** (owner, D1) | 5 % run with 2 players only (T2/T3/T6), not 4 |
| 5.4 | Concurrent interactions, collapse, reactions, elimination, reconnect | **BLOCKED** (owner, D1) | — |
| 5.5 | Editor-hosted vs standalone-hosted | **BLOCKED** (owner, D1) | All runs so far were Editor-hosted |
| — | Two-player results are **not** used in place of four-player ones | — | — |

### 12.5 Architecture and authority map (summary; details in §1–§8)

| State | Authority | Replicated by | Local only? |
|---|---|---|---|
| `MatchState` (containers, cards, money, turn, floor) | Host orders every command; each computer re-runs it | `MsgCommand` stream, `MsgTable` snapshots, `MsgCheck` hash every 3 s | No |
| Rules dice value (floor X/Y, Blind d4) | Host (awaited) | Commit → host → ordered echo | No |
| Generic dice value | Thrower's computer | Physical commit | Value no; **face shown can differ (A)** |
| Physical piece pose at rest / in flight | Its controller (`ControllingPlayerId`) | Commits every 0.25 s + final rest; observers hard-snap (`ApplyAccepted`) | Observer's in-flight motion is **local simulation** |
| Held-piece pose | Holder | `MsgPoses` 10 Hz, no sequence or timestamp, guest → host → guests | No buffer |
| Table marks (drawings, labels, toys) | Whoever drew | **Whole table** (`MarkDirty`) | No, but costs a full rebuild (B) |
| Purchase pick, open panels, selections, popups, drag in progress, activity log | Local UI | Not replicated | **Yes**; lost on every whole-table restore (B) and on rejoin |
| Move tracking for rule checks (`HasMovedThisTurn`, pawn tile) | Local presentation | Not replicated | **Yes**; can be judged differently on two computers (R4) |
| Room / seat / rejoin key | Host + Photon cloud | Fusion session + `MsgHello`/roster | No |

Transaction and duplicate risks:
- Commands are de-duplicated by `CommandId` (`AlreadyApplied`, `HostCommandVerdict.Duplicate`). No duplicate effect was seen (Shield once).
- Remaining risks (CODE): a guest push overwriting host work (B); commands lost with a dropped connection (§8); follow-up steps run by one specific computer stall when its message is late (§4).

Reconnect behaviour: per §8. It is confirmed for single 5 s and 40 s freezes (§11.2-6) and failed after repeated reconnects (E).

Fusion 2 RTT and quality APIs and their limits: per §7. In short:
- `GetPlayerRtt` includes remote processing and reads above ICMP ping.
- A guest can read only its own RTT.
- Guest-to-guest delay is not a Fusion number.
- `TryGetFusionStatistics` gives per-update stats only.

There is **no production ping UI**, and none is proposed for M0.

### 12.6 Remediation phases (proposal only, nothing started)

| Phase | Target | Proposed direction (owner to approve) |
|---|---|---|
| P1 Correctness | B, then C | Send table marks as their own ordered message or command instead of a whole table, so no rebuild. Make whole-table restores keep local transient UI (purchase pick, open panels) like B01 does for payment. Re-test C; fix it per the diagnostic reason |
| P2 Dice and physics | A, D | Decide A from the new logs. For observers: buffer and blend accepted checkpoints instead of hard snaps above a threshold; confirm the thrower's local face equals the committed value |
| P3 Lifecycle and input | E, F | Detect loss of the cloud session on the host and tell players; guard against duplicate or disabled EventSystems and stale modal blockers, per the diagnostics |
| P4 Visibility | doc 37 §7 | Optional ping and connection label, design decision 2 of §10 |

Each phase is a separate change with its own review. None changes the topology (host + custom replication stays).

### 12.7 Regression and acceptance criteria

The acceptance bar is: "Network latency may affect responsiveness, but it must not compromise gameplay correctness." For every scenario in 12.4, at each RTT, jitter and loss condition, with 4 players:
1. **Same outcome everywhere:** die values, collapse tile, elimination, turn marker, money, hands and the winner/team outcome are equal on every computer at rest. Zero `FACE DIFFERS FROM VALUE`, and zero hash mismatches left unrepaired after 10 s.
2. **No lost local intent:** a drawing or another player's action never closes or empties a panel, selection, drag or popup on another computer. `whole table applied` never reports `purchase pick … LOST`.
3. **No duplicate effects:** each Reaction, Action, purchase and collapse appears exactly once in every activity log.
4. **Physics:** no remote correction ≥ 1 unit in a normal throw (`large correction` count 0). Pieces at rest are in the same place on every screen.
5. **Lifecycle:** 10 reconnects in one room all return to the same seat. A 60-minute session keeps every UI button working (click line shows the expected target).
6. **Responsiveness (informative, not a pass bar):** record confirm time and its stages per condition.

The current results fail criteria 2 (B), 5 (E, F) and possibly 1 (A).

### 12.8 Blockers and owner decisions

- **D1 — Four-player runs need an operator.** Four copies are ready on this PC (Editor + `LG1` + `MH1` + `MH2`), but the computer-use tool cannot control unpacked development builds (`Console Cards.exe` is not an installed application), so Claude can drive only the Editor. Options were:
  - (a) The owner or a tester drives the three guest windows while Claude drives the host and reads all logs.
  - (b) Four PCs or people.
  - (c) Mark section 5 BLOCKED for M0.

  **Decided by the owner (2026-12-08): (c). Section 5 (rows 5.1–5.5) stays BLOCKED for M0.** No four-player result is claimed, and no two-player result stands in for one. The four-player acceptance criteria in 12.7 remain the bar for the remediation phases.

  Also, when section 5 is run, 300 and 500 ms RTT need larger `delay` values tuned against the measured RTT (Fusion adds only part of the configured delay).
- **D2 — Action tests while C is open.** May the Action tests (4.5) use the dev fixture *Give seat N/Lasso* (Editor only, a test path) instead of a real purchase?

  **Decided by the owner (2026-12-08): yes, use the fixture.** Correction to the question: **Lasso is not an Action.** It is a Team Play Reaction-type card, and the fixture menu (`TrapFloorFixtureMenu.cs:64-75`) offers only Lasso, Insurance and Shield, none of them an Action. The fixture method itself, `TrapFloorDevFixtures.GiveSeatAbility` (`TrapFloorDevFixtures.cs:320`), takes any card name and is host-only. The Action cards are Jump, Run, Arm and Disarm, and Safe Search (`TrapFloorCartridge.Abilities.cs:41-55`; card assets `AbilityJump`, `AbilityLongStep`, `AbilitySafeSearch`, `AbilitySafeSearchCard`). Using the fixture for an Action therefore needs Editor-only menu entries for those names (follow-up question D2a). 4.5 stays BLOCKED until then.

  **D2a, decided by the owner (2026-12-08): add them. Done.** `Editor/Board/TrapFloorFixtureMenu.cs` adds *Console Cards ▸ … ▸ Stage ▸ Give seat 1–4 / Jump, Run, Arm and Disarm, Safe Search* (16 entries and one helper, 21 lines added). They call the existing `GiveSeatAbility`. Editor assembly only, so the code is in no player build. Compiled with 0 errors and no new warnings.

  **Limit found while adding them (D2b, owner to decide):** `GiveSeatAbility` refuses inside a **normal online room** ("host only", `TrapFloorDevFixtures.cs:322`). It works offline or when the Editor hosts the **private development session** (`IsPrivateHost`). That session uses a different replication path: each computer gets its own package, and a join, reconnect or resync rebuilds the whole scene. Action tests run there would not fully stand for normal online play. Options:
  - (a) Run the 5 Action uses in the private development session (Editor host + a `Build private-session guest` copy), and label the result as such.
  - (b) Loosen the fixture guard for development builds in a normal room. That changes test tooling, not the game.
  - (c) Keep 4.5 BLOCKED until C is fixed and a real purchase works.

  **D2b, decided by the owner (2026-12-08): (b). Done.** `TrapFloorDevFixtures.GiveSeatAbility` now lets the **host** of a normal online room run it, with the same guard as `LayFloorDeckOnEmptySpaces` in that file. A joined computer is still refused. Because the fixture sets the card's owner outside a command, it then marks the table dirty once, so the host sends the whole table and every computer sees the card as owned, not as an unbought draw. The file is `#if UNITY_EDITOR` (no player build contains it). Diff: 7 lines added, 1 changed. Compiled with no errors or warnings in that file.

  Consequence for the test: giving a card causes **one whole-table rebuild on every guest** (finding B). So give all the cards **before** the timed Action uses, never during them.

  4.5 is no longer blocked by tooling. It is NOT RUN: it needs a guest copy to join the room (Claude cannot click in the guest builds).
- **D3 — `netdiag.txt` is staged in git.** It must not be committed. It, the M0 diagnostics and docs 37/38 show as staged (`A`). Should Claude unstage `netdiag.txt` (`git restore --staged netdiag.txt`)?
- **D4 — Approve M0 and the order of P1–P4.** No implementation starts before this approval.
