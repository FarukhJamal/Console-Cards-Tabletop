# Console Cards — Network Architecture Audit

- **Date:** 2026-12-08
- **Branch:** `Ui-Game-Flow` (working tree as of this date, including the M0 diagnostic changes listed in doc 37 §12.2).
- **Engine and SDK:** Unity 6000.5.4f1, Photon Fusion 2.1.3 Stable (build 2390), Photon Realtime 5.1.20.
- **Method:** a read-only investigation of the source code, the design documents (doc 04 ADR-025, doc 10, doc 27) and the evidence already gathered for docs 37 and 38. No code, prefab, scene or network setting was changed for this report, and no new tests or gameplay sessions were run.
- **Companion documents:** [37_Fusion2_Network_Audit.md](37_Fusion2_Network_Audit.md) (M0 evidence, §12) and [38_Network_Test_Plan.md](38_Network_Test_Plan.md) (runbook, §7). This report refers to them rather than repeating them.

**How to read the evidence labels**

| Label | Meaning |
|---|---|
| **CONFIRMED** | Seen at runtime in the M0 logs and traced in the code (doc 37 §12.3). |
| **CODE** | Follows directly from code read for this report. The behaviour is deterministic given the code, but it was not observed at runtime. |
| **RISK** | The code allows a failure under conditions that were not exercised, such as timing, load or concurrency. |
| **HYPOTHESIS** | A plausible explanation that the code alone cannot settle. |
| **UNVERIFIED** | Not established either way. Section 18 gives the smallest test that would settle it. |

Nothing in this report claims runtime scalability has been verified. All bandwidth and load figures are estimates from the code, except the ~9 KB whole-table size measured in M0.

---

## 1. Executive summary

Console Cards does **not** use Fusion's replication model. Fusion 2 serves only as a **reliable message transport** between a host and its clients (`SendReliableDataToServer` / `SendReliableDataToPlayer`). There are no NetworkObjects, no `[Networked]` properties, no RPCs, no tick simulation and no Fusion physics. On top of that transport, the game runs its own architecture:

1. **A host-ordered command stream.** Each guest runs its commands locally at once (optimistically), then sends them to the host. The host validates each command, replays it, and broadcasts it in order to everyone.
2. **Whole-table snapshots**, about 9 KB gzipped (M0). The receiver **tears down and rebuilds the entire presentation** to apply one.
3. **Unreliable-in-spirit but reliable-in-fact pose streams** for moving pieces, at 10 Hz.
4. **Controller-owned physics.** The computer of the player who touched a piece simulates it and decides its rest pose and die face. Observers simulate the piece too and hard-snap it to each accepted checkpoint.

**The command door is sound and worth keeping.** It has command ids, duplicate rejection, host policy checks, deterministic per-command identity and seeds, ordered inboxes with gap detection, and a hash check. It is a legitimate design for a turn-based tabletop game, and Fusion is not the problem.

**The architecture's weaknesses are concentrated in four places:**

1. **The whole-table snapshot is used as routine gameplay transport, and applying it is destructive.** Every turn end, every pen stroke, toy or mark, every refusal, and every hash mismatch rebuilds every view on every receiving computer. A rebuild:
   - closes open UI,
   - clears a pending purchase pick,
   - destroys any drag in progress,
   - resets the host's Undo history, which is the room's only Undo.

   This is the single largest source of the "UI resets, lost selections, things jump" class of symptoms. Of those effects, the pen-stroke path is CONFIRMED and the turn-end path is CODE.
2. **Optimistic guest execution has no rollback.** When a guest's command and a host-ordered command conflict in order, the guest diverges silently until the 3-second hash check, which is itself suspended while the guest has unconfirmed commands. The only repair is another destructive whole-table rebuild. `Restamp` also disables the revision-conflict checks that doc 10 §13 requires.
3. **Physics authority contradicts the approved design.** ADR-025 and doc 10 §2 say one host simulation decides accepted motion and dice results. The code lets each controller client decide them. Observers re-simulate other players' pieces in a collision world that differs from the controller's, then teleport to each checkpoint, with no interpolation. Several distinct symptom mechanisms follow from this (section 7). They are not one bug.
4. **Normal online play sends hidden information to every guest.** The whole table, including deck order and other hands, goes to every seat, against doc 10 §7. A second, per-recipient private protocol of about 4,000 lines exists, but only in Editor and development builds.

**None of this calls for a rewrite or a move to Fusion NetworkObjects.** The smallest safe direction keeps the transport adapter, the command door and the ordered inbox. It then:

- stops using whole tables for routine events (turn end, marks, toys);
- makes the table apply non-destructive, keeping views, transient UI and Undo;
- makes contested commands, such as shared-deck draws, host-confirmed rather than optimistic;
- settles the physics-authority question formally (owner decision OD-1), then adds an observer interpolation buffer and symmetric collision rules;
- adds per-player connection observability (RTT, connection type, link state) through existing message paths.

---

## 2. Verdict

| Question | Answer |
|---|---|
| Is the foundation fundamentally sound? | **Yes, at the transport and command-ordering layer.** The host-authoritative ordered command stream is a correct pattern for this genre. |
| Is it maintainable? | **Partly.** The networking presentation layer is large: `OnlinePlayPresenter` spans about 10,000 lines across partials, plus about 4,000 in `.Private.cs`. It has two coexisting replication paths (normal and private), and many state changes travel outside the command door. Each new feature must choose between "command" and "mark dirty and send the whole table", and the second choice is the easy one. |
| Is it reliable? | **Not yet, for 2–4 players under real latency.** The destructive whole-table apply, the lack of rollback and the distributed physics authority produce user-visible faults. They are structural, not random. |
| Is it scalable? | **UNVERIFIED**, and nothing static can settle it. By the code, whole-table traffic grows with the number of players times the event rate, poses are relayed by the host, and each rebuild costs instantiation and GC on every client. 4-player runs are BLOCKED (doc 37 §12.8 D1). |
| Rewrite? | **No.** The recommended changes are targeted refactors inside the existing architecture (section 16). |
| Replace Fusion replication with NetworkObjects? | **No.** The game's state is a rich domain model (`MatchState`) with Undo, containers and rules. Mirroring it into `[Networked]` state would duplicate the source of truth. Fusion stays a transport, and only specific features are adopted (unreliable channel, RTT, connection type). |

**Overall: KEEP the core (transport adapter, command door). REFACTOR whole-table use and apply. Owner decision, then REFACTOR, on physics authority. IMPROVE observability, reconciliation and host-loss handling.**

---

## 3. Current architecture diagram

```
 ┌──────────────────────────── each computer ────────────────────────────┐
 │                                                                        │
 │  Input ─► TabletopInteractionRouter ─► Move/Contained coordinators     │
 │                     │                          │                       │
 │                     ▼                          ▼                       │
 │        Game rules (TrapFloorCartridge)   PhysicalLooseObject (per piece)│
 │                     │                          │ Commit(Held/Dynamic/  │
 │                     │ Submit(cmd)              │  Sleeping)            │
 │                     ▼                          ▼                       │
 │        ReplicatedTableAuthority ◄──── LocalPhysicalObjectAuthority     │
 │          (optimistic local run,                                        │
 │           Restamp, Replay)                                             │
 │                     │                                                  │
 │                     ▼                                                  │
 │              MatchState (revision, PhysicalRevision, Undo records)     │
 │                     │ AuthoritativeActionAccepted                      │
 │                     ▼                                                  │
 │   OnlinePlayPresenter (.Table/.Authority/.Link/.Host/.Live/.Content/   │
 │                        .Private/.Diagnostics)                          │
 │     • ordered inbox per sender (seq, Early dict, 4 s gap → table)      │
 │     • MarkDirty → whole table after 0.25 s                             │
 │     • poses every 0.1 s, hash every 3 s (host), alive every 2 s        │
 │                     │ byte[] + ReliableKey                             │
 │                     ▼                                                  │
 │   IMultiplayerSession ── FusionMultiplayerSession (NetworkRunner,      │
 │                          GameMode.Host/Client, ProvideInput=false)     │
 └─────────────────────────────┬──────────────────────────────────────────┘
                               │ Photon Fusion reliable data (only)
            ┌──────────────────┴──────────────────┐
            ▼                                     ▼
   HOST computer                            GUEST computers
   - HostCommandPolicy → Replay →           - run own commands first
     broadcast MsgCommand to all            - receive host order; own ids
   - HostEndTurn (not a command)              come back as AlreadyApplied
     → whole table to all                   - mismatch/gap/reject → ask
   - HostPush: guest table → KeepHostPieces   for whole table
     → apply → rebroadcast                  - simulate/decide own pieces'
   - relays poses (PoseRelayPolicy)           physics; snap others' pieces
   - hash every 3 s
```

Message ids, as listed in doc 37 §2:

| Id | Message |
|---|---|
| 7 | Command |
| 8 | Table |
| 10 | Poses |
| 12 | Check (hash) |
| 18 | Live |
| 19 | EndTurn request |
| 20 | Piece correction |
| 21 | Level |
| 22 | BoardGrid |
| 23–25 | Rules ballots |
| 26 | Alive |
| 27 | Offer |
| 28–29 | Content |
| 40–57 | Private session (development builds only) |

---

## 4. Subsystem inventory

| # | Subsystem | Main files (lines) | Role |
|---|---|---|---|
| S1 | Transport adapter | `Networking/FusionMultiplayerSession.cs` (708), `Runtime/Application/Authority/IMultiplayerSession.cs`, `MultiplayerSessions` | Runner lifecycle, create and join, retries, reliable send and receive |
| S2 | Command door | `ReplicatedTableAuthority.cs` (383), `HostCommandPolicy.cs`, `CommandScopedIdentitySource` | Optimistic local run, host validation, replay, dedupe, deterministic ids and seeds |
| S3 | Ordered delivery | `OnlinePlayPresenter.Table.cs` (`ReceiveOrdered` :1666, `SkipGap` :1691, `UseOrdered` :1712) | Per-sender sequence, early buffer, gap skip |
| S4 | Whole-table sync | `OnlinePlayPresenter.Table.cs` (`TablePayload` :888, `SendTable` :946, `BroadcastTable` :967, `HostPush` :1002, `ApplyPacket` :1130), `TableWire.cs` (475), `TabletopComposition.Online.cs` (`RestoreOnlineSnapshot` :260) | Join, resync, and in practice routine sync |
| S5 | Consistency check | `TableStateHash.cs`, `ClientCheck` :1397 | 3-second hash; two mismatches lead to a whole table |
| S6 | Turn authority | `OnlinePlayPresenter.Authority.cs` (`TrySendEndTurnRequest` :51, `HostEndTurn` :81, `RunHostForced` :141), `TrapFloorCartridge.cs` (`AdvanceTrapFloorTurn` :2109) | Turn end through the host, applied directly, followed by a whole table |
| S7 | Physics sync | `PhysicalLooseObject.cs` (1964), `LocalPhysicalObjectAuthority.cs`, `CommitPhysicalObjectUseCase.cs` | Controller-owned simulation, checkpoints, observer snaps |
| S8 | Pose stream | `SendPoses` :1447, `ApplyPoses` :1494, `HostRelayPoses` :1525, `PoseRelayPolicy` | Held and moving pieces at 10 Hz |
| S9 | Rules dice | `awaitingHostDice` (Table.cs :544), `TryHostRulesDie`, `TrapFloorCartridge.HostRules.cs` | AUTH-DICE: host decides collapse and Blind dice |
| S10 | Link and reconnect | `OnlinePlayPresenter.Link.cs` (`TableLinkGuard`), `OnlinePlayPresenter.Host.cs`, `RejoinCredentialBook`, `MsgAlive` | Freeze on link loss, rejoin seat, ended chip |
| S11 | Undo online | `OnlinePlayPresenter.Host.cs` (`HostOnlyUndo=true`), `undoHistory.EstablishBaseline` | Host-only Undo, which then sends a whole table |
| S12 | Marks, toys, grid, level | `TableSessionService.cs:1013`, `Marks.cs`, `Toys.cs`, MsgBoardGrid, MsgLevel | Out-of-door state, mostly through `MarkDirty` |
| S13 | Content and live | `OnlinePlayPresenter.Content.cs` (859), `.Live.cs` (399) | Custom content transfer, live presence |
| S14 | Private session (dev) | `OnlinePlayPresenter.Private.cs` (3993, `UNITY_EDITOR \|\| DEVELOPMENT_BUILD`) | Per-recipient projections (PRIVACY-P4, doc 10 §57) |
| S15 | Diagnostics (M0) | `OnlinePlayPresenter.Diagnostics.cs`, `NetDiagnosticsProbe.cs`, `NetDiagnosticsSwitch.cs` | Off by default; NetDiag lines (doc 37 §12.2) |

---

## 5. Authority and source-of-truth matrix

| State | Designed authority (doc 10, ADR-025) | Actual authority (code) | Transport | Match? |
|---|---|---|---|---|
| Command order | Host | Host (`HostCommand` :581, then broadcast) | MsgCommand, reliable, sequenced | ✅ |
| Command validity | Host | Host policy (Duplicate, DrawIntoAnotherHand, InvalidPosition, RefusedByGame). Revision conflicts are disabled by `Restamp` :304 | MsgCommand | ⚠ partial |
| Turn advance | Host | Host checks it (`TrapFloorEndTurnAuthority.Check`). The turn owner's computer starts it (AUTH-2). Applied directly, **not as a command** | MsgEndTurn, then a whole table | ⚠ out of the door |
| Shop and money | Host | Commands (`BuyFromShop`, `FinishBuying`); the guest runs them first | MsgCommand | ✅ (see the race in R-3) |
| Ability deck draws | Host | The guest picks specific top card ids locally (`TrapFloorCartridge.Abilities.cs:551`); the host refuses conflicts | MsgCommand | ⚠ race |
| Controller decks and hands | Host | `DrawCardsCommand` per player deck | MsgCommand | ✅ |
| Rules dice (collapse X/Y, Blind) | Host | Host (AUTH-DICE, `awaitingHostDice`) | MsgCommand | ✅ |
| Generic dice value | Host simulation | **The thrower's computer** (face read locally, committed as `SettledDieValue`) | Physical commit | ❌ contradicts ADR-025 |
| Piece motion and rest pose | Host simulation | **The controller's computer** (`ControllingPlayerId`) | Commits every 0.25 s and on sleep; poses at 10 Hz | ❌ contradicts ADR-025 |
| Out-of-bounds recovery | Host | The controller only; observers freeze (`WaitForControllerRecovery` :1512) | Physical commit | ❌ |
| Marks, pen, toys, grid | Not specified | Whichever computer drew them; sent as a whole table (MARKS-SYNC keeps unsent marks) | Whole table | ⚠ |
| Undo | Host | Host only; applied as a whole table; **reset by any guest push** | Whole table | ❌ defect CD-2 |
| Hidden information | Host keeps it; per-recipient projections (doc 10 §7) | Every seat receives everything in normal play; the private protocol is dev-only | Whole table | ❌ (owner decision OD-2) |
| Seat ownership and rejoin | Host | Host (rejoin key) | Join messages | ✅ |
| Room existence | Photon cloud | Photon cloud; the host does not detect losing it (doc 37 E) | Fusion | ⚠ |

---

## 6. Gameplay state lifecycle

The column "Whole table?" says whether the action normally causes a destructive rebuild on the receivers.

| Action | Started on | Path | Order and authority | Whole table? | Notes |
|---|---|---|---|---|---|
| Rules dice (collapse, Blind) | Roller | Physical throw; the host overrides the value (`TryHostRulesDie`); the roller waits up to 4 s (`awaitingHostDice` :544) | Host value | No | KEEP. Shown sound in T4a/T4b (doc 37 A). |
| Generic die | Thrower | Physical commit; Sleeping carries the face read locally | The thrower decides | No | Doc 37 A: faces diverged. H-A1/2/3 remain open. |
| Collapse | Turn owner | `BeginCollapse` / `ResolveCollapse` commands, using host dice | Host order | No, unless refused | Commands, deterministic per command seed. |
| Pawn move | Owner | `MoveObject` / physical commits; the host keeps its own pieces in pushes (`KeepHostPieces`) | Command and controller | No | Knocked resting pawns snap back (`IsKnockedFromRest` :400). |
| Turn end | Turn owner | `TrySendEndTurnRequest` :51 (sends a whole table first if dirty) → host `HostEndTurn` :81 → `AdvanceTrapFloorTurn` applied directly → `SendWholeTable` | Host | **Yes, every turn**, to all | CD-1. Undo and transient UI on guests are reset each turn. |
| Purchase | Buyer | `BuyFromShop` / `FinishBuying` commands | Optimistic, then host | No, unless refused | The pick is lost if any whole table arrives during the payment flow (doc 37 C, H-C1). |
| Draw and ownership | Drawer | `DrawCardsCommand` / `TransferCard` | Optimistic, then host | Only on refusal | Controller decks are per player, so there is no race. |
| Ability draw | Drawer | Transfers specific top card ids from the **shared** Ability deck | Optimistic; the host refuses the second of two concurrent draws | On refusal (the loser gets a table) | R-3, CODE. Runtime UNVERIFIED. |
| Ability use | Owner | `UseAbility` command | Host order | No | — |
| Reactions | Target | Commands (trap and reaction resolution) | Host order | No | A popup open during any whole-table rebuild closes (CODE). |
| Elimination | Host or turn flow | `EliminatePlayer` command | Host order | No | — |
| Team outcome | Rules | Derived from replicated state after commands | Deterministic | No | Correct as long as replicas agree, which only the hash check guards. |
| Floor transition | Host | `ArrangeFloor` / `RevealFloor` commands; floor deal at `FloorSetup.cs:103` calls `MarkDirty` | Host | **Yes** | Level change: MsgLevel plus a table. |
| Marks, pen, toys | Anyone | `RecordTableMarkStep`, then `MarkDirty` | No order | **Yes, per stroke** | CONFIRMED (doc 37 B): about 9 KB per stroke, plus a rebroadcast to every other guest. |
| Host Undo | Host | Undo, then a whole table to all | Host | **Yes** | Correct but heavy. |

**Determinism note (CODE).** Replay correctness depends on each command producing the same result on every computer. Command-scoped ids and seeds support this. Out-of-door mutations break it: turn advance, marks, and physics outcomes read locally. That is why the design leans on whole tables to re-converge.

---

## 7. Physical object sync lifecycle

```
 CONTROLLER (player who grabbed/threw)        OBSERVER (every other computer)
 ─────────────────────────────────────        ───────────────────────────────
 BeginHold → Commit(Held, Intermediate) ───►  ApplyAccepted: remoteRest=false,
   dynamic body, follows cursor               body dynamic, collisions ON,
   B07: ignores resting pieces (here only)    FollowRemote sets held target from
   poses @10 Hz ────────────────────────────►   poses (reliable, unsequenced)
 Release → Commit(Dynamic) ─────────────────► hard set pos/rot/vel (:544,:583)
   every 0.25 s Commit(Dynamic) ────────────► observer re-simulates between
                                                checkpoints in ITS world → snap
   cocked die: local Random nudge             (observer does not nudge)
   out of bounds: controller recovers         observer: WaitForControllerRecovery
                                                → kinematic freeze, then snap
 Settle → face read locally →
   Commit(Sleeping, Transaction) ───────────► hard set; remoteRest → kinematic
   SettledDieValue = local face              value = thrower's value
```

**Does a logical outcome depend on independently simulated physics?**
- **Generic dice: yes (CODE).** The value is whatever the thrower's simulation settled on. Each observer's own simulation of the same throw is discarded at the next snap. No rule reads a generic die (doc 37 A), so this affects fairness and display, not rules.
- **Rules dice: no.** The host value overrides them (AUTH-DICE).
- **Pawn positions: partly.** The controller's rest pose is accepted. A pawn that another piece pushed on an observer snaps back each tick. Tile-based rules read logical positions set by commands, which are not affected.

**The symptom mechanisms are separate.** Do not treat them as one root cause.

| Symptom (owner reports, doc 37 D) | Mechanism | Evidence |
|---|---|---|
| Large single correction (17 units) | The observer re-simulates a throw from latency-old checkpoints in a different collision world (bounce or collision differs), and the next checkpoint teleports the piece | OBSERVED once, mechanism CODE |
| Wobbling pawns | A remote held body is dynamic and collides with resting pawns on the observer (the B07 ignore applies only on the carrier). The `IsKnockedFromRest` snap-back loop then repeats | CODE, HYPOTHESIS as the cause of the reports |
| Flying or disappearing pieces | Out of bounds on the observer's simulation but not the controller's (T1: 32.5 units), followed by a recovery freeze and a snap | CODE, partly OBSERVED |
| Different die faces | Thrower-local versus accepted value (H-A1 lost commit, H-A2 woke after commit, H-A3 face reader versus mesh) | OBSERVED, cause HYPOTHESIS |
| Jerky remote motion | No interpolation buffer: 10 Hz poses applied as targets, with hard snaps at 4 Hz | CODE |

**Other physics points**

| Point | Finding | Evidence |
|---|---|---|
| Interpolation | None. Poses carry no timestamp or sequence number, so out-of-order and stale samples cannot be told apart. | CODE |
| Parenting and activation | Pieces in containers use `SetContainedCollisions` (`Physics.IgnoreCollision`). A whole-table rebuild destroys and re-creates every body, so all physical state resets. | CODE |
| Elimination | Eliminated pieces follow commands. Physical bodies are rebuilt on the next whole table. | CODE |
| Authority transfer | Implicit: whoever grabs a piece becomes its controller through the Held commit. `CommitPhysicalObjectUseCase` returns Conflict for a held piece controlled by someone else. Two near-simultaneous grabs both succeed locally until host order decides, and the loser gets a correction or table. | CODE, runtime UNVERIFIED |

---

## 8. Whole-table analysis

**What it contains (`TablePayload` :888):** `CaptureSetup` plus `CaptureUndoSnapshot().WithoutPayment()`, serialized by the reflection-based `TableWire` with type tags and gzip. That is every card, pawn, token, die, container, placement, seat, console, board, play area and the rules state. It includes hidden cards and deck order. Size: about 9 KB per table in the M0 2-player runs (doc 37 B). The size with 4 players and late-game state is UNVERIFIED.

**Triggers:**

| Trigger | Who builds | Who receives | Necessary? |
|---|---|---|---|
| Join and rejoin | Host | The joiner | **Yes.** This is the legitimate use. |
| Ordered-inbox gap longer than 4 s (`SkipGap`) | Host, on request | Requester | Yes, as a last resort. |
| Hash mismatch twice (`ClientCheck` :1397) | Host, on request | Requester | Yes, as a last resort. Ideally rare. |
| `ClientCommand` Rejected or Unknown (:825) | Host, on request | Requester | Could be a targeted correction. |
| Host refusal with `RefusalReconciliation.SendsTable` | Host | Sender | Could be a targeted correction. |
| **Turn end** (`HostEndTurn` :81) | Host | **Everyone** | **No.** The turn advance should replicate as an ordered command or delta. |
| `RunHostForced` :141 | Host | Everyone | No (as above). |
| Host Undo | Host | Everyone | Acceptable for now. A diff apply would make it cheap. |
| **Marks, pen, toys** (`MarkDirty`) | The drawing computer, then the host rebroadcasts | Everyone | **No.** A small ordered message is enough. |
| Floor deal (`FloorSetup.cs:103`), level change | Host | Everyone | Acceptable for now, since it happens once per floor. |
| Any revision change outside a command (`TickTable` :400 → `MarkDirty`) | Any | Everyone | **No.** This is a catch-all that hides out-of-door mutations. |
| Guest `PushTableToHost` | Guest | Host, then everyone | **No.** The host applies a guest's whole world view, guarded only by `KeepHostPieces` and `KeepHostRules`. |

**How it is applied (`ApplyPacket` :1130 → `RestoreOnlineSnapshot`):**
1. `BuildFromSetup` runs if the table belongs to another match.
2. `Shutdown(true)` destroys every view and clears transient state, including `pendingPurchaseDefinitionStableId`.
3. `InitializeActiveSession` rebuilds everything.
4. `undoHistory.EstablishBaseline` resets Undo.
5. `ForgetAppliedCommands` runs, and `KeepUnsentMarks` preserves local unsent marks.

**Interruption, stale overwrite, duplication and disappearance:**
- **Interruption (CONFIRMED / CODE).** Open panels, a payment dialog, a drag, popups and a pending pick are all lost (doc 37 B table).
- **Stale overwrite (CODE).** A guest push built before host commands that the guest had not yet received can overwrite host-side non-piece state. `KeepHostPieces` protects only physical pieces, and `KeepHostRules` (`HostMergePushedRules`) protects the rules state. Other state, such as marks and container order, is taken from the guest.
- **Duplication or disappearance (HYPOTHESIS).** Commands in flight are cleared by `ForgetAppliedCommands` after a table. A command the guest ran optimistically, then lost to a table that does not include it, disappears from the guest without notice. If it is replayed later by the host, it reappears. This is UNVERIFIED (test V-6).
- **Separation from incremental updates (CODE).** The ordered command inbox is paused while a table is applied (`rebuildingFromUndo` / `InsideCommand`). Commands sequenced before the table but arriving after it are skipped by `ForgetAppliedCommands`. Commands sequenced after it are applied on top. The table carries no sequence watermark, so "is this command already in the table?" depends only on `appliedHere` ids. This is RISK.

**Is it necessary?** Yes, for join, rejoin and last-resort resync. Not for turns, marks, toys, out-of-door revision changes or guest pushes.

---

## 9. Fusion 2 utilization

| Fusion feature | Used? | Comment |
|---|---|---|
| `NetworkRunner`, Host and Client modes | ✅ | A new runner per attempt (`NewRunner` :396), DontDestroyOnLoad. |
| Reliable data (`SendReliableDataToServer/ToPlayer`, `OnReliableDataReceived` :758) | ✅ | The only data path. `ReliableKey` carries a counter and a protocol version. |
| Session list, `SessionInfo.IsOpen` | ✅ | `UpdateRoom` :176. Lobby region default "eu" (:431). |
| Tick simulation (64 Hz), `ProvideInput` | ❌ | `ProvideInput=false`. Gameplay has no tick. |
| NetworkObject, NetworkBehaviour, `[Networked]` | ❌ | None. |
| RPCs (including static RPCs on a `SimulationBehaviour`, which need no NetworkObject) | ❌ | `RpcChannel.Unreliable` is available. This is the only Fusion-native way to send **unreliable** messages without NetworkObjects. |
| Fusion physics (`NetworkRigidbody`, Physics Addon) | ❌ | Custom controller physics instead. |
| `GetPlayerRtt(PlayerRef)` | ❌ in production (M0 diagnostics only) | Available for per-player ping. |
| `CurrentConnectionType` / `GetPlayerConnectionType` | ❌ | Direct versus relayed, for diagnostics. |
| `StartGameArgs.ConnectionToken` | ❌ | The game uses its own rejoin key instead. That is acceptable. |
| Host migration (`SendHostMigrationSnapshot`, `HostMigrationToken`) | ❌ | MP-5 takeover is disabled for shared tables. |
| `TryGetFusionStatistics` | ❌ | Doc 37 §7. |

**Overlap and double synchronization:** none. Fusion replicates nothing on its own, so there is no conflict between Fusion state and game state.

**Under-use:** the transport has only a reliable, ordered-per-pair channel. Poses, which are perishable, share that channel with tables and content, and a 9 KB or larger table can delay poses behind it (head-of-line blocking, R2/R3 in doc 37). That is the main technical cost of not using Fusion's unreliable path.

**Over-serialization:** whole tables, gzip and reflection. `TableStateHash` serializes every object every 3 seconds on every computer, allocating per item.

**Recommendation:**
- **KEEP** Fusion as the transport behind `IMultiplayerSession`.
- **Adopt selectively:** an unreliable channel for poses, `GetPlayerRtt`, and the connection type.
- **Do not** migrate the domain state into NetworkObjects. It would duplicate the source of truth, fight the Undo and container model, and is not needed for a turn-based tabletop game.
- Fusion's tick-aligned physics replication would be the natural tool only if owner decision OD-1 chooses host-simulated physics, and even then a custom approach on the existing commits is likely the smaller change.

---

## 10. Confirmed defects and weaknesses

### 10.1 Confirmed at runtime
| Id | Defect | Evidence |
|---|---|---|
| CF-1 | Each pen, mark or toy step sends a whole table, which every receiver rebuilds destructively. Buy Phase panels and the payment dialog close (3 of 3). | doc 37 §12.3 B |

### 10.2 Established from code (deterministic, not yet observed)
| Id | Defect | Location |
|---|---|---|
| CD-1 | Every turn end rebuilds every computer's presentation | `OnlinePlayPresenter.Authority.cs:81` (`HostEndTurn` → `SendWholeTable`) |
| CD-2 | A guest's whole-table push resets the **host's** Undo history, which is the room's only Undo | `TabletopComposition.Online.cs:298` (`EstablishBaseline`) combined with `HostOnlyUndo` |
| CD-3 | A whole-table apply clears the purchase pick and destroys in-progress drags and popups | `TabletopComposition.cs:889`, `Shutdown(true)` |
| CD-4 | `Restamp` stamps the local revision on replay, which disables doc 10 §13's stale-expected-revision check | `ReplicatedTableAuthority.cs:304` |
| CD-5 | Physics and generic-die authority sit with the controller client, against ADR-025 and doc 10 §2 | `LocalPhysicalObjectAuthority.Commit` :126, `PhysicalLooseObject.Tick` :1283 |
| CD-6 | Normal play sends hidden cards and deck order to every seat, against doc 10 §7 | `TablePayload` :888 |
| CD-7 | Turn advance mutates state outside the command door | `TrapFloorCartridge.cs:2109` |
| CD-8 | The cocked-die nudge uses non-deterministic local `UnityEngine.Random` | `PhysicalLooseObject.Tick` |
| CD-9 | The hash check allocates per object every 3 s on every computer | `TableStateHash.cs` |

### 10.3 Risks (allowed by the code, conditions not exercised)
| Id | Risk |
|---|---|
| R-1 | Order inversion between an optimistic guest command and in-flight host commands is not detected or rolled back. It is repaired only by the hash, which is suspended while `UnconfirmedCount>0` (`ClientCheck` :1397). An active player can therefore stay diverged for well over 6 s. |
| R-2 | A guest push can overwrite host-side non-piece state built after the guest's snapshot (doc 37 B table). |
| R-3 | Concurrent Ability-deck draws race. The second is refused and its sender receives a table, closing their UI. |
| R-4 | Poses are reliable, unsequenced and untimestamped, so they suffer head-of-line delay behind tables and content. |
| R-5 | The host is a single point of failure. Takeover is disabled, and losing the cloud room is not detected on the host (doc 37 E). |
| R-6 | Two near-simultaneous grabs of one piece are both accepted locally. One player sees their grab undone. |
| R-7 | Whole-table size and rebuild cost grow with content. With 4 players, each guest event costs 1 push plus 2 rebuilding broadcasts. |

### 10.4 Hypotheses (open, from doc 37 §12.3)
- **A** (die faces): H-A1, H-A2, H-A3.
- **C** (purchase): H-C1 (cleared pick, a consequence of CD-3) or H-C2 (rules).
- **D** (large corrections and wobble): the mechanisms in section 7.
- **E** (room lost): H-E1, the host lost its cloud membership.
- **F** (UI unclickable after long sessions): H-F1, H-F2 or H-F3. H-F2 is plausibly linked to repeated whole-table rebuilds.

The diagnostics that decide each one are already in place (doc 37 §12.2). They were not run for this report, by the brief.

---

## 11. Concurrency and scalability

All figures below are **estimates from code**. None of them is verified.

| Dimension | Assessment |
|---|---|
| **2 players** | Workable for turn-based play. Faults appear around turn end, marks, refusals and physics throws. |
| **4 players** | UNVERIFIED (D1 BLOCKED). Host fan-out: each guest command goes to 3 recipients. Each guest whole-table push becomes 2 rebroadcasts, and every recipient rebuilds. Poses relayed by the host scale with the number of moving pieces times the number of recipients. Concurrent shared-deck actions (R-3) become more likely. |
| **Simultaneous actions** | Ordered by the host. Losers are corrected by refusal or a table, with no rebase (R-1, R-3, R-6). Simultaneous out-of-turn actions such as marks, toys and grabs are the main contention points. Turn-gated rules actions are naturally serialized. |
| **International latency** | Own actions feel instant thanks to optimistic execution. Turn end costs a round trip plus a whole-table rebuild. Observers see remote throws at one-way latency with no interpolation, and correction size grows with latency (17 units at ~106 ms RTT, doc 37 D). AUTH-DICE waits up to 4 s for the host value. |
| **Asymmetry, jitter, loss** | Fusion's reliable delivery hides loss but turns it into delay. With no unreliable channel, jitter on poses shows directly as motion stutter. A gap longer than 4 s in the ordered inbox forces a table. |
| **Long sessions** | `HostCommandPolicy` remembers the last 2,048 ids, which is adequate. `TableStateHash` and rebuild GC accumulate. Doc 37 F (UI failure after a long session) is open. Undo baselines are reset often, so Undo memory stays bounded. |
| **CPU and GC** | Every whole-table apply destroys and instantiates every view. The hash allocates every 3 s. Both are UNVERIFIED in magnitude (test V-1). |
| **Bandwidth** | Tables about 9 KB each (measured). Poses: up to 32 per message at 10 Hz, about 1–2 KB per message (estimate), relayed by the host to each other guest. Not a bandwidth problem at 4 players by estimate. The cost is latency and CPU, not bytes. |

---

## 12. Reconnection and recovery

| Scenario | Current behaviour | Assessment |
|---|---|---|
| Guest link drop | `TableLinkGuard` freezes the guest's table. The client retries at 1, 2, 3, 5, 8 and 10 s with a **new runner** and a new PlayerRef. The rejoin key (`RejoinCredentialBook`) restores the seat. The host resets `member.SentSeq` (Host.cs:266) and sends a whole table. The guest resets its inbox and sequence (OnlinePlayPresenter.cs:502). | **KEEP.** Sound and simple. |
| Guest app restart | Rejoin key, then the same path. | KEEP. Credential persistence across restart is UNVERIFIED. |
| Host link drop or quit | Guests freeze and then see the "Ended" chip. Takeover is disabled for shared tables (MP-5). The session is lost. | RISK R-5. Acceptable for a first release if the owner accepts it (OD-4). |
| Cloud room lost while host runs | The host keeps running and never sees it. A guest's rejoin gets `GameNotFound` and marks the room as closed by the host (doc 37 E). | **IMPROVE.** The host should watch for cloud loss and surface it. |
| Authority recovery for pieces | A piece's controller leaving mid-throw leaves observers waiting (`WaitForControllerRecovery`). The next table resolves it. | UNVERIFIED (V-7). |
| Fusion host migration | Not used. It would need the full table handed to a new host, and the game already has that snapshot. | Defer. A possible future option, not a priority. |

---

## 13. Observability and ping recommendations

The aim is to let players and developers see link quality and authority without changing gameplay. Nothing here is implemented, by the brief.

**Data sources (Fusion 2.1.3, verified in `Fusion.Runtime.xml`):**
- **`runner.GetPlayerRtt(PlayerRef)`**: RTT in seconds. On the host it works for each client. On a client, querying its own player or the server is expected to give the RTT to the host. That expectation is UNVERIFIED (V-8).
- **`runner.CurrentConnectionType`** and **`GetPlayerConnectionType(player)`**: direct or relayed.
- **The session region** and the room-code region prefix.
- **`TryGetFusionStatistics`** (doc 37 §7) for transport counters.
- **Limits:** these figures describe the transport. They do not include the game's own reliable-queue delay behind large messages (R-4), and Fusion reports no loss or jitter for reliable data directly.

**Recommended design (smallest, using existing paths):**
1. **Application RTT.** Add a timestamp echo to the existing `MsgAlive`, sent every 2 s. This measures what players actually feel, including head-of-line delay. Keep `GetPlayerRtt` beside it to separate the transport from the queue.
2. **Quality bucket per player:**
   - good: under 80 ms;
   - fair: 80–150 ms;
   - poor: over 150 ms, or if the last-heard age is over 4 s.

   Jitter is the variance of the last N application RTTs.
3. **Roster replication.** The host already knows every member. It adds RTT, connection type, quality and last-heard age to a small roster message at about 1 Hz, so every player sees every other player's link. Use the reliable channel, since the message is small.
4. **Link state chip:** Connected, Reconnecting (with attempt count), Frozen (awaiting the host's table), Host lost, Ended. `TableLinkGuard` already has these states.
5. **Developer overlay (development builds):**
   - per-piece controller, PhysicalRevision and mode (Held, Dynamic or Sleeping);
   - inbox sequence, `Early` count and gap count;
   - `UnconfirmedCount`;
   - time since the last hash match and the mismatch count;
   - whole-table counts **by cause**.
6. **Reuse the M0 NetDiag lines** (doc 37 §12.2) as the logging backend rather than adding a new logger.
7. **Privacy:** never show or log room codes, chat or hidden cards. This standing rule applies to the overlay too.

---

## 14. KEEP / IMPROVE / REFACTOR / REPLACE / UNVERIFIED matrix

Severity: **Critical** blocks reliable play, **High** is user-visible often, **Medium** is user-visible sometimes or a maintainability cost, **Low** is minor. Confidence reflects the evidence.

| Subsystem | Location | Current | Concern | Consequence | Sev. | Evidence | Verdict and direction | Change risk | Conf. |
|---|---|---|---|---|---|---|---|---|---|
| S1 Transport adapter | `FusionMultiplayerSession`, `IMultiplayerSession` | Fusion reliable data behind a vendor-neutral interface | No unreliable channel; no RTT exposed | Pose head-of-line delay; no ping UI | Medium | CODE | **KEEP**, and IMPROVE: add an unreliable send to the interface and RTT queries | Low | High |
| S2 Command door | `ReplicatedTableAuthority`, `HostCommandPolicy` | Optimistic run, host policy, replay, dedupe | No rollback; `Restamp` disables revision conflicts | Silent divergence (R-1) | High | CODE | **KEEP the core.** IMPROVE: make contested commands (shared decks, shared containers) host-confirmed. Later, possibly rebase unconfirmed commands | Medium | High |
| S3 Ordered delivery | `ReceiveOrdered`, `SkipGap` | Per-sender sequence, 4 s gap skip | The gap leads to a table | One lost message means a rebuild | Low | CODE | **KEEP** | — | High |
| S4 Whole-table sync | `TablePayload`, `ApplyPacket`, `RestoreOnlineSnapshot` | Used for routine events; destructive apply | UI, drag, pick and Undo loss; GC; stale overwrite | CF-1, CD-1, CD-2, CD-3 | **Critical** | CONFIRMED and CODE | **REFACTOR:** (a) remove routine triggers; (b) diff-based apply that keeps views; (c) no Undo reset for guest-originated changes; (d) a sequence watermark in the table | Medium–High | High |
| S4b Guest push | `PushTableToHost`, `HostPush`, `KeepHostPieces` | A guest sends its whole world | The host trusts a guest snapshot for non-piece state | R-2, CD-2 | High | CODE | **REPLACE** this path with small ordered messages or commands for marks and toys | Medium | High |
| S5 Hash check | `TableStateHash`, `ClientCheck` | Reflection serialize every 3 s; suspended while unconfirmed | Allocation; a blind spot for active players | Late detection | Medium | CODE | **IMPROVE:** an incremental or cached hash; check against the last confirmed revision even while unconfirmed | Low | Medium |
| S6 Turn authority | `HostEndTurn`, `AdvanceTrapFloorTurn` | Host check, direct mutation, whole table | Out of the door; a rebuild every turn | CD-1, CD-7 | High | CODE | **REFACTOR:** turn advance as a host-originated ordered command, replayed on all computers | Medium | High |
| S7 Physics authority | `PhysicalLooseObject`, `LocalPhysicalObjectAuthority` | Controller simulates and decides; observers re-simulate and snap | ADR conflict; divergent worlds | Corrections, wobble, flying pieces, face differences | High | CODE, partly OBSERVED | **Owner decision OD-1, then REFACTOR** (section 15) | High | Medium |
| S8 Pose stream | `SendPoses`, `ApplyPoses` | Reliable, 10 Hz, no sequence or time | Stale samples; jitter; no interpolation | Jerky motion | Medium | CODE | **IMPROVE:** add sequence and timestamp, an interpolation buffer, then the unreliable channel | Low–Medium | High |
| S9 Rules dice | AUTH-DICE | Host decides | — | — | — | OBSERVED sound | **KEEP** | — | High |
| S10 Link and reconnect | `TableLinkGuard`, rejoin key | Freeze, rejoin, table | Host SPOF; cloud loss undetected | Room loss (E) | Medium | OBSERVED | **KEEP.** IMPROVE: host-side cloud-loss detection | Low | Medium |
| S11 Online Undo | `HostOnlyUndo` | Host only, whole table | Reset by guest pushes | CD-2 | High | CODE | **IMPROVE**, through the S4 refactor | Low | High |
| S12 Marks and toys | `RecordTableMarkStep` → `MarkDirty` | Whole table per step | CF-1 | UI resets | High | CONFIRMED | **REFACTOR:** a dedicated small ordered message (MsgBoardGrid is the precedent) | Low–Medium | High |
| S13 Content and live | `.Content.cs`, `.Live.cs` | Chunked content, live presence | Shares the reliable channel | Delay | Low | CODE (not fully read) | **UNVERIFIED** | — | Low |
| S14 Private session | `.Private.cs` (dev only) | Per-recipient projections | A second replication path | Maintenance; normal play leaks info | Medium | CODE | **Owner decision OD-2:** promote or retire | High | High |
| S15 Diagnostics | M0 NetDiag | Off by default | — | — | — | — | **KEEP** as the observability backend | — | High |
| Fusion NetworkObjects migration | — | Not used | — | — | — | — | **Do not adopt** (section 9) | — | High |

---

## 15. Current versus recommended architecture

**Current**
```
 guest action ──► run locally ──► MsgCommand ──► host policy ─► replay ─► broadcast
 turn end ──────► host direct mutation ───────────────────────► WHOLE TABLE ► rebuild all
 pen/toy/mark ──► MarkDirty ─► guest WHOLE TABLE push ─► host apply ─► WHOLE TABLE ► rebuild all
 revision change outside door ─► MarkDirty ─► WHOLE TABLE
 throw ─► controller sim ─► Dynamic/Sleeping commits ─► observers re-sim + hard snap
 poses ─► reliable, no seq/time ─► set target
 hash mismatch / refusal / gap ─► WHOLE TABLE ► rebuild (UI, drag, pick, Undo lost)
```

**Recommended (smallest safe change)**
```
 guest action ──► run locally* ──► MsgCommand ──► host policy ─► replay ─► broadcast
                  (*contested commands: wait for host order instead)
 turn end ──────► host issues AdvanceTurn COMMAND ─► ordered broadcast ─► replay
 pen/toy/mark ──► small ordered MsgMark (like MsgBoardGrid) ─► host relays
 throw ─► [OD-1 = A] controller sim, observers FOLLOW (kinematic, interpolated
                     from timestamped samples), symmetric collision rules
          [OD-1 = B] host sim, holder sends targets, all others interpolate
 poses ─► seq + timestamp, interpolation buffer, unreliable channel (after spike)
 WHOLE TABLE only for join/rejoin/last-resort resync, applied as a DIFF
   (keep views/UI/Undo; carries a command-sequence watermark)
 roster @1 Hz: RTT, connection type, quality, link state
```

**Physics options for OD-1:**

| | A: keep controller authority, amend ADR-025 | B: host-simulated physics (as in ADR-025) |
|---|---|---|
| Feel for the thrower | Instant (as today) | One round trip of delay on throws and holds unless predicted |
| Observers | Follow and interpolate. No local re-simulation, so no divergent bounces. | Follow and interpolate the host |
| Dice fairness | The thrower's computer decides generic dice. Rules dice are already host-decided. | The host decides all dice |
| Change size | **Smaller.** It is an observer-side change: follow instead of simulate, plus symmetric collisions. | Larger. It touches hold, release, checkpoints and the authority flow. |
| Recommendation | **Recommended first step.** It removes most observer artefacts (17-unit snaps, flying pieces, wobble) at the lowest risk. | Revisit if fairness of generic dice matters for competitive play. |

---

## 16. Prioritized roadmap

Each phase is independent and shippable. **No work has started.** Doc 37 §12.6 (P1–P4) is consistent with this roadmap: P-phases there map to the phases below.

| Phase | Goal | Changes (summary) | Fixes | Risk | Size |
|---|---|---|---|---|---|
| **N0: Observe** | See before changing | Roster RTT, connection type and link state through `MsgAlive`/roster; whole-table count by cause; dev overlay (section 13) | Visibility for every later phase | Low | S |
| **N1: Stop routine tables** | Remove rebuilds from normal play | Turn advance as a host command (CD-1, CD-7); marks and toys as a small ordered message (CF-1); remove the guest whole-table push (R-2); turn the "revision changed outside a command" catch-all into a logged warning | CF-1, CD-1, CD-2 mostly, CD-7, H-C1, possibly H-F2 | Medium | M |
| **N2: Non-destructive apply** | Make the remaining tables harmless | Diff-apply by object id (keep views, transient UI and drags); Undo baseline untouched unless the host requests it; sequence watermark | CD-2, CD-3, duplication and disappearance (section 8) | Medium–High | M–L |
| **N3: Contested commands** | No silent divergence | Host-confirmed (non-optimistic) execution for shared-deck and shared-container commands; hash check against the last confirmed state even while unconfirmed; optionally a rebase of unconfirmed commands later | R-1, R-3, R-6 | Medium | M |
| **N4: Physics (after OD-1)** | Consistent observers | Option A: observers follow (kinematic, interpolated), symmetric collision rules for remote held pieces, observers never run out-of-bounds recovery, deterministic cocked-die handling by the controller only | Doc 37 D, CD-8, wobble, flying pieces; A partly | High | M–L |
| **N5: Transport polish** | Smooth motion under jitter | Pose sequence and timestamp, interpolation buffer; unreliable static RPC after spike V-9; cached or incremental hash | R-4, CD-9 | Low–Medium | S–M |
| **N6: Resilience** | Fewer lost sessions | Host-side cloud-loss detection and surfacing; optional host takeover later (OD-4) | E, R-5 | Medium | M |
| **N7: Privacy (after OD-2)** | Hidden information | Promote per-recipient projections to normal play, or record the accepted risk | CD-6 | High | L |

**Suggested order:** N0, then N1, N2, N3. N4 follows once OD-1 is decided. N5 can run alongside any phase. N6 and N7 depend on owner priorities.

---

## 17. Complexity and risks of the recommended changes

| Change | Main risk | Mitigation |
|---|---|---|
| Turn advance as a command | `AdvanceTrapFloorTurn` touches many rules structures. A replay must be deterministic on all computers. | It already runs on the host from replicated state. The work is to wrap it with a command id and seed, then compare hashes before and after in diagnostics. |
| Diff-based table apply | The largest change. View lifecycles in `TabletopComposition` (about 16,900 lines) assume a full rebuild. | First phase: keep the full rebuild but preserve transient UI and Undo across it. Diff the views later. |
| Removing the guest push | Hidden out-of-door mutations would stop syncing silently. | First log every `MarkDirty` caller under N0 (cause tags), then convert them one at a time. |
| Host-confirmed contested commands | Higher perceived latency for those actions. | Apply only to shared resources. Show a pending state. |
| Observer follow mode (OD-1 A) | Observers lose local collisions for remote pieces, which is intended, but pushes against local resting pieces need a rule. | Remote moving pieces push nothing on observers. The controller's commits carry the outcome. |
| Unreliable channel | Static RPC behaviour in Host mode without NetworkObjects is UNVERIFIED in this project. | Spike first (V-9). Fall back to sequence and timestamp on the reliable channel. |
| Parallel UI and ability-card work | Merge conflicts in `TrapFloorCartridge` and the composition | Schedule N1 and N2 after the current UI branch merges, with small commits. |

---

## 18. Minimal targeted validation tests

These are the smallest tests that would settle each UNVERIFIED point. **None of them is a prerequisite for this report.** They are listed so the owner can choose which, if any, to run. Most need only the existing NetDiag lines.

| Id | Question | Smallest test |
|---|---|---|
| V-1 | Whole-table size and apply cost with 4 seats late in a game | One host and one guest, a late-game state, one forced resync. Read the NetDiag size and apply-time lines. |
| V-2 | Does a turn end close an open guest panel (CD-1)? | 2 players. The guest opens any panel; the host's turn ends. Expected by code: the panel closes. |
| V-3 | Does a guest pen stroke reset host Undo (CD-2)? | Host moves a piece; guest draws one stroke; host presses Undo. Expected by code: nothing to undo. |
| V-4 | Ability-deck race (R-3) | Two guests draw from the Ability deck within about 100 ms (fixture D2a gives the cards). Expect one refusal and a table on the loser. |
| V-5 | Order inversion (R-1) | A guest acts on a container while the host acts on the same container. Compare hashes 1 s later. |
| V-6 | Duplication or disappearance across a table | A guest sends a command just before a forced resync. Check that it appears exactly once on every computer. |
| V-7 | Controller leaves mid-throw | The guest throws a die and quits before it settles. Watch the observer's die. |
| V-8 | `GetPlayerRtt` on a client | Log `GetPlayerRtt(LocalPlayer)` on a guest next to `MsgAlive` application RTT. |
| V-9 | Unreliable static RPC without NetworkObjects in Host mode | A throwaway scratch scene or branch with one `SimulationBehaviour` and a static RPC on `RpcChannel.Unreliable` between host and client. Measure delivery and payload limit. Not in the game build. |
| V-10 | Doc 37 A, C, D, E, F | As listed in doc 37 §12.3 ("What decides it"), using the M0 builds and the doc 38 §7 runbook. |

---

## 19. Uncertainties and limitations

- **Static analysis only.** No runtime figures except those already in doc 37. Scalability, CPU and GC costs, and 4-player behaviour are not verified.
- **Not fully read:**
  - `OnlinePlayPresenter.Content.cs` and `.Live.cs` (only their role is known);
  - most of `OnlinePlayPresenter.Private.cs` (beyond its compile guard and purpose);
  - the full `TabletopComposition.Shutdown` path (key effects only);
  - the held-motion `FixedUpdate` code in `PhysicalLooseObject`.
- **Fusion behaviour** has been checked against the shipped API documentation (`Fusion.Runtime.xml`), not by running it. This affects V-8 and V-9.
- **The 9 KB table size** comes from one 2-player session and may not hold for other states.
- **The owner reports of "wobbling, flying, disappearing" pieces** are mapped to mechanisms by code reading. Which mechanism produced which report is a hypothesis until the NetDiag `large correction` lines are collected.
- **The approved documents** (ADR-025, doc 10) may be intentionally out of date. If controller-owned physics was a deliberate later decision, CD-5 becomes a documentation issue, not a defect (OD-1).

---

## 20. Owner decisions

| Id | Decision needed | Options | Recommendation |
|---|---|---|---|
| **OD-1** | Physics and generic-dice authority | A: amend ADR-025 to controller authority and make observers follow. B: implement host-simulated physics as ADR-025 states. | **A first.** Revisit B if generic-dice fairness matters. |
| **OD-2** | Hidden information in normal online play | Promote the private projection protocol; keep full tables and record the accepted risk (friends play); or a middle path that strips other hands and deck order from tables | Decide before public release. **Middle path** as the smallest step. |
| **OD-3** | Online Undo semantics | Host-only (as now, but protected from guest resets), or per-player Undo of one's own last action | Keep host-only and fix CD-2. |
| **OD-4** | Host-loss policy | Accept session loss and show a clear message; or plan host takeover or migration | Accept for now, add detection (N6). |
| **OD-5** | Roadmap order and timing relative to the UI and ability-card work | — | N0 now (low risk); N1 and N2 after the UI branch merges. |
| **D1** (open, doc 37) | 4-player section 5 | — | Remains BLOCKED. V-1 and V-4 need 3 or more computers. |
| **D3** (open, doc 37) | `netdiag.txt` is staged in git (`A netdiag.txt`) | Unstage it (`git restore --staged netdiag.txt`) and add it to `.gitignore` | Unstage. It must never be committed. |
| **D4** (open, doc 37) | Approve the M0 work and the P1–P4 proposal | — | Fold P1–P4 into roadmap N0–N5. |

### Record of the fixture modification already made (M0, before this audit)

The two Editor-only fixture changes below were made under owner decisions D2a and D2b (doc 37 §12.8). They are recorded here as required. **No further changes were made and nothing was reverted.**

| File | Change | Scope |
|---|---|---|
| `Assets/ConsoleCards/Editor/Board/TrapFloorFixtureMenu.cs` | 16 menu items "Give seat N/Jump, Run, Arm and Disarm, Safe Search" plus a `GiveAbility` helper (lines 77–96) | Editor assembly only |
| `Assets/ConsoleCards/Presentation/Composition/TrapFloorDevFixtures.cs` (`#if UNITY_EDITOR`) | The `GiveSeatAbility` guard now allows the host of a normal online room (a joined computer is still refused). After a card's owner is set, `host.Online.MarkDirty()` is called on a normal-room host so guests receive it. | Editor only. Uses the whole-table path, consistent with this report's description of current behaviour. |

Other uncommitted M0 files are listed in doc 37 §12.2 and the changed-files table. They are diagnostics, off by default.
