# Console Cards — Network Architecture Specification (N0)

| | |
|---|---|
| **Date** | 2026-12-08 |
| **Status** | Draft for owner approval. No production implementation is authorized. |
| **Inputs** | [CONSOLE_CARDS_NETWORK_ARCHITECTURE_AUDIT.md](CONSOLE_CARDS_NETWORK_ARCHITECTURE_AUDIT.md) (the "audit"), doc 37 §12, doc 38 §7, doc 10, ADR-025, and the owner direction of 2026-12-08 (OD-1 to OD-5) |
| **Scope** | Online play for the whole tabletop platform, with Trap Floor as the first game |
| **Out of scope** | Offline play, which keeps its current behaviour and feel (CLAUDE.md, the TTS-feel definition of done) |

Every item below is labelled as one of three kinds:

| Label | Meaning |
|---|---|
| **[DECIDED]** | The owner has decided it, or it follows necessarily from an owner decision. |
| **[PROPOSED]** | A design choice made in this spec. It needs approval. |
| **[OPEN]** | A technical question. It needs a bounded prototype or investigation (§11) before it can be decided. |

---

## 1. Principles

1. **[DECIDED] The host is the canonical source of every piece of gameplay state.** This includes physical simulation results and die faces (OD-1). A client's own state is a projection of the host's state, plus any local predictions the host has not yet confirmed.
2. **[DECIDED] The rest of the architecture is kept:**
   - the transport adapter (`IMultiplayerSession`, `FusionMultiplayerSession`);
   - the domain model (`MatchState`, the use cases);
   - host command validation (`HostCommandPolicy`);
   - ordered delivery;
   - deterministic identities (`CommandScopedIdentitySource`);
   - host-decided rules dice (AUTH-DICE).

   There is no rewrite and no wholesale move to NetworkObjects.
3. **[DECIDED] Network authority is separate from gameplay ownership and interaction permissions.** The existing permission rules decide *who may* act. The network layer decides only *where it is computed and how it is delivered*. No permission changes.
4. **[DECIDED] Privacy is mandatory for public release (OD-2).** Hidden identities and hidden order never reach an unauthorized client in any message, snapshot, hash, rejoin, Undo or diagnostic.
5. **[PROPOSED] The host replicates results, not commands.** The host runs each intent once and sends each recipient a per-recipient change set. Clients stop replaying commands on shared state. §3.1 explains why privacy forces this.
6. **[DECIDED] There are two channels:**
   - a **reliable** channel for gameplay transactions and final physical outcomes;
   - a **disposable** channel for poses and hold input. It never decides an outcome.
7. **[DECIDED] Whole-table snapshots are only a recovery boundary:** join, rejoin, new match or floor, and exceptional recovery. They are applied without destroying valid views, UI or Undo.

---

## 2. Target architecture

```
                         CLIENT (guest)                                      HOST (also a player)
 ┌──────────────────────────────────────────────┐        ┌──────────────────────────────────────────────────────┐
 │ Input → permission check (existing rules,    │        │ Intent gate                                          │
 │         UX only)                             │        │  • dedupe (session epoch, sender, clientSeq)         │
 │   │                                          │ Intent │  • resolve references (handles → real ids)           │
 │   ├─► Predict? (§4 classes)                  │──────► │  • existing permission rules (authoritative)         │
 │   │     yes: speculative local apply,        │reliable│  • preconditions (per-object versions, §3.4)         │
 │   │          add to Pending                  │        │  • HostCommandPolicy                                 │
 │   │     no : show "pending" state            │        │        │ accept                │ reject              │
 │   ▼                                          │        │        ▼                       ▼                     │
 │ Pending list (intentId, clientSeq, objects)  │        │ Run existing command/use case   Verdict(Rejected)    │
 │                                              │◄────── │ on canonical MatchState → HostSeq++                  │
 │ Apply authoritative ChangeSet(HostSeq):      │Verdict │ Undo record (host-only, OD-3)                        │
 │  • overwrite touched records (absolute)      │ +      │        │                                             │
 │  • drop confirmed/rejected pending           │Change- │        ▼                                             │
 │  • re-apply remaining speculation            │Set     │ Per-recipient projection (RecipientHandleTable,      │
 │  • update views in place; cancel only        │(per    │  PrivateChangeSetBuilder) → ChangeSet per seat       │
 │    invalidated interactions                  │ recip.)│                                                      │
 │                                              │        │ Physics: canonical PhysX for all loose pieces        │
 │ Physics presentation:                        │ Hold-  │  • held body driven by holder's HoldInput            │
 │  • own held piece: local predicted body      │ Input  │  • release velocity from holder, clamped             │
 │  • all other pieces: kinematic replicas      │──────► │  • settle → face → final state in a ChangeSet        │
 │    interpolated from BodyStates              │unrel.  │                                                      │
 │                                              │◄────── │ BodyStates (awake bodies only) ~20–30 Hz             │
 │ Digest check at matching HostSeq             │unrel.  │ Digest(HostSeq, per-recipient) every 3 s             │
 │ Roster / link-state UI                       │◄────── │ Roster 1 Hz (RTT, app RTT, conn type, quality)       │
 └──────────────────────────────────────────────┘        └──────────────────────────────────────────────────────┘
                     IMultiplayerSession (Fusion 2 Host/Client transport, unchanged contract + unreliable send)
```

The host's own player goes through the same intent gate, over a loopback path. **[PROPOSED]** Offline play keeps today's direct path, so its behaviour and feel do not change.

---

## 3. State and authority model

### 3.1 Why the host must replicate results **[DECIDED by OD-2, design PROPOSED]**

Clients today replay commands such as `DrawCardsCommand`, `ShuffleDeckCommand` and `TransferCard` from a shared deck. Replaying them requires the client to know the deck order and the card identities. Under OD-2 a client does not have them, so it **cannot** replay such commands. The host must run them and send each recipient what it may see.

The private development pipeline already implements this, as `PrivateChangeSet` over `RecipientHandleTable` (§7.1). One consequence is that determinism of client-side replay stops mattering for shared state. That removes the order-inversion class (audit R-1) and the need for `Restamp`.

### 3.2 Authority matrix (target)

| State | Decides | Computed on | Delivered to clients as | Prediction (§4) |
|---|---|---|---|---|
| Command validity and order | Host | Host | Verdict plus ChangeSet (reliable) | — |
| Turn advance, phases, round steps | Host | Host (as an intent or a host-originated operation) | ChangeSet | Confirm |
| Shop, money, purchases | Host | Host | ChangeSet | Confirm |
| Draws, shuffles, transfers involving hidden cards | Host | Host | Per-recipient ChangeSet (handles) | Confirm, with a placeholder |
| Public moves (a visible card or piece placed by command) | Host | Host | ChangeSet | Predict |
| Hold / interaction lock (`HolderPlayerId`) | Host arbitrates the first claim | Host | ChangeSet (Held) | Predict (holder side), with rollback |
| Physical motion and rest pose | Host simulation | Host | BodyStates (disposable), then the final state in a ChangeSet | Holder's own held piece only |
| Die face (all dice) | Host simulation (rules dice keep AUTH-DICE) | Host | ChangeSet | None |
| Marks, pen, toys, grid | Host orders and validates | Host | ChangeSet (public) | Predict (local stroke shown at once) |
| Undo / Redo | Host only (OD-3) | Host | ChangeSet, or a non-destructive snapshot if large | None |
| Seats, rejoin, roster | Host | Host | Roster / Join messages | — |
| Pointer and hand presence (Live) | Each client | Client | Disposable | — |

**[PROPOSED] Concepts that are kept apart.** Today `ControllingPlayerId` mixes the interaction lock with simulation authority. In the target they are four separate things:

| Concept | Meaning |
|---|---|
| **Seat ownership** | Gameplay. Unchanged. |
| **Interaction permission** | The existing rules. Unchanged. Checked locally for UX, then again on the host. |
| **Interaction lock** | `HolderPlayerId`. The host arbitrates it. |
| **Simulation authority** | Always the host in online play. |

### 3.3 Identifiers, ordering and acknowledgements **[PROPOSED]**

| Item | Contract |
|---|---|
| `IntentId` | A Guid made by the client (today's `CommandId.New()`). Unique per action. |
| `ClientSeq` | Monotonic per (session epoch, sender). The host drops any `ClientSeq` at or below the last one it processed for that sender (dedupe across retries). It resets on rejoin together with a new epoch. |
| `HostSeq` | Monotonic per match epoch. Assigned by the host to each accepted change. It is the single order for all clients. |
| `MatchEpoch` | Changes on a new match or floor, or on an Undo past a boundary. A ChangeSet whose epoch differs from the client's is never applied: the client asks for a snapshot. |
| Acknowledgement | The sender learns the outcome from a Verdict (`Accepted(HostSeq)`, `Rejected(reason)` or `Conflict(reason)`). Other clients receive only the ChangeSet. |
| Snapshot watermark | Every snapshot carries `(MatchEpoch, HostSeq)`. The client applies only ChangeSets with a higher `HostSeq` after it. |
| Recovery boundaries | Join, rejoin, a new epoch, a gap in `HostSeq` with no fill within 4 s, two digest mismatches at the same `HostSeq`, an exception while applying. Nothing else causes a snapshot. |

### 3.4 Stale revisions without `Restamp` **[PROPOSED]**

- **The problem.** The global `MatchState.Revision` changes with every unrelated action, so comparing it rejects valid work. `Restamp` therefore switches the comparison off (audit CD-4).
- **Target:**
  1. Conflict checks happen **once, on the host**, against the state of **the objects the intent names**: they exist, they are in the expected container, at the expected index or top card, and their per-object `PhysicalRevision` matches.
  2. Global revision is not compared.
  3. Clients do not conflict-check authoritative ChangeSets. Host order is final.
  4. `Restamp` is retired with client-side replay.
- **[OPEN] INV-4.** Which use cases already carry enough per-object preconditions, and where a per-object version must be added. `PhysicalRevision` exists for physical objects; a container or card-order version may need adding.

---

## 4. Prediction and reconciliation

### 4.1 Prediction classes **[PROPOSED]**

| Class | Rule | Examples |
|---|---|---|
| **Predict** | The effect touches only public state the actor may already see, and loses nothing if it is undone. | Moving or rotating a visible piece or card by command, flipping a card in one's own hand, reordering one's own hand, a pen stroke, the holder's own held piece |
| **Confirm** | The effect touches a shared resource, needs hidden information, uses randomness, or changes turn, rules or economy state. | Draws, shuffles, Ability draws, shop purchases, money, End Turn, collapse, elimination, rules dice, floor transitions, Undo |
| **Host-originated** | No client intent. The host's rules or timers produce it. | Round steps (`TrapFloorRoundOrchestration.Complete*`), floorfall resolution, physics settle |

For a Confirm intent the UI shows a pending state, such as a card-back placeholder or a disabled button with a spinner, until the Verdict arrives. The expected wait is one RTT. The latency cost of this class is in §11, PR-3.

### 4.2 Reconciliation rules **[PROPOSED]**

| Event | Client action |
|---|---|
| ChangeSet for its own pending intent (Accepted) | Overwrite the touched records with the host's absolute values. Remove the intent from Pending. Re-apply the speculative effects still pending on top. |
| Verdict `Rejected` or `Conflict` | Remove the intent from Pending. Restore the touched records from the last confirmed values. Re-apply the remaining Pending. Show the reason, using the existing feedback line. |
| ChangeSet from someone else while Pending is not empty | Apply it to the confirmed state. Then re-apply Pending. If a Pending intent's preconditions no longer hold, mark it doomed and show it as pending. The host's Verdict ends it. |
| `HostSeq` gap | Buffer later ChangeSets (the existing `Early` logic). Fill within 4 s, or else it is a recovery boundary. |
| Snapshot | Replace confirmed state non-destructively (§6). Drop Pending intents with `HostSeq` at or below the watermark. Re-apply the rest. |

**Why this stays cheap.** ChangeSets carry **absolute object records**, not deltas, so "rollback" means overwriting the touched objects only. Predict-class effects are limited to objects whose records the client fully knows. No whole-state rollback is needed.

**[OPEN] PR-4.** Measure how often speculation is re-applied in practice. If it is rare, a simpler "drop speculation and wait" may be enough.

### 4.3 Interactions invalidated by authoritative state **[PROPOSED]**

An open UI or drag is cancelled **only** if the ChangeSet removes, conceals or re-owns an object it references, or ends the phase it belongs to. Otherwise it survives. Each cancellation tells the player why, for example "That card was taken by …".

This replaces today's whole rebuild in `Shutdown(true)`, which cancels everything (audit CD-3).

---

## 5. Message contracts

### 5.1 Reliable channel (gameplay)

All messages carry `ProtocolVersion` (the existing `ReliableKey`).

| Message | Direction | Fields | Notes |
|---|---|---|---|
| `Intent` | C→H | `IntentId`, `Epoch`, `ClientSeq`, `BaseHostSeq`, `Kind`, `Payload` (references as **handles** for hidden cards), `Preconditions` | Replaces guest `MsgCommand` and `PushTableToHost` |
| `Verdict` | H→sender | `IntentId`, `Outcome`, `HostSeq` or `Reason` | — |
| `ChangeSet` | H→each recipient | `Epoch`, `HostSeq`, `CauseIntentId?`, `Actor`, `Records[]`, `Removals[]`, `Orders[]`, `Turn?`, `Hud?`, `UndoDepth` | Per-recipient projection. Built on `PrivateChangeSet` |
| `Snapshot` | H→one recipient | `Epoch`, `HostSeq`, `Reason`, projected table, `Digest` | Recovery boundaries only |
| `ResyncRequest` | C→H | `Epoch`, `LastHostSeq`, `Reason` | Rate-limited |
| `Digest` | H→each recipient | `Epoch`, `HostSeq`, a hash **of that recipient's projection** | Never a hash of hidden state (§7.3) |
| `Roster` | H→all | Per seat: `TransportRtt`, `AppRtt`, `Jitter`, `ConnType`, `Quality`, `LastHeardAge`, `LinkState` | About 1 Hz. Public information |
| `Alive` | both | `SendTime`, `EchoTime` | Extends `MsgAlive` (every 2 s) for application RTT |
| `Prompt` / `Selection` / `Answer` | H→one seat / back | Game UI requests for one player | Generalised from MsgPrivate 51–54 |

### 5.2 Disposable channel

| Message | Direction | Fields | Rate |
|---|---|---|---|
| `HoldInput` | Holder→H | `ObjectId`, `Seq`, `ClientTime`, target position and rotation, grab offset, rotation input | 30 Hz while holding |
| `BodyStates` | H→all | `HostTime`/`Tick`, `Seq`, then per **awake** body: `Id`, quantized position, rotation (smallest-three), linear velocity, flags | 20–30 Hz while any body is awake |
| `Presence` | C→H→all | Pointer, hand and held-card presentation (today's Live / Hand / Held) | 10 Hz |

**Rules [DECIDED by owner correction 10]:**
- A disposable message never changes domain state.
- Older `Seq` values are dropped.
- Losing one has no gameplay effect.
- Final rest poses and faces travel only in ChangeSets.

**[OPEN] PR-1.** Whether Fusion 2.1.3 can carry the disposable channel unreliably without NetworkObjects. **Fallback:** the same messages on the reliable channel, with coalescing (only the newest pending `BodyStates` is sent), sequence numbers and timestamps.

---

## 6. Snapshots, Undo and non-destructive apply

| Item | Spec |
|---|---|
| When snapshots are sent | Only at recovery boundaries (§3.3). Turn ends, marks, toys, refusals and pushes no longer send whole tables. |
| How they are applied **[PROPOSED]** | Diff by object id: update existing views in place, create missing views, destroy only the views of objects that are gone. Open UI and drags follow §4.3. The audit (§17) suggests a fallback first step: keep the full rebuild, but carry open UI state and Undo across it. |
| Undo **[DECIDED OD-3]** | Undo is host only. The host's Undo history is reset only by:<br>• a new match;<br>• a new floor, if that is the existing offline rule;<br>• the host's own explicit reset.<br><br>Guest intents run on the host as normal Undo-recorded commands, so they *join* the host's history instead of resetting it. Applying a snapshot on a client never touches the host's history. Clients keep no Undo history online. |
| Undo across hidden information | An Undo is executed on the host and sent as ChangeSets per recipient. A card revealed and then undone stays concealed in the projection, though the player may remember it. **[OPEN] OQ-4** asks whether the owner accepts this. |

---

## 7. Privacy model

### 7.1 Evaluation of the existing private pipeline

| Part | Size | Assessment | Verdict |
|---|---|---|---|
| `RecipientSnapshotProjection` (`MayKnowIdentity`, `Classify`, `Project`) | 115 lines | Pure and tested (`PrivacyProjectionTests`). Explicit policy (doc 11 §12): hands are owner-only, face-down cards hidden from everyone, AuthorityOnly never shown. | **RETAIN** |
| `RecipientHandleTable` (HMAC handles, withdraw on reveal or shuffle, order from public data only), `HiddenCardRequestGate` | 310 lines | Correct technique: handles prevent id probing and tracking cards across shuffles. Tested (`PrivacyBootstrapTests`). | **RETAIN** |
| `PrivateChangeSetBuilder` / `PrivateChangeSet` | 518 lines | Already the per-recipient absolute-record change set this spec needs. Tested. | **RETAIN and extend** (`HostSeq`, `Epoch`, `CauseIntentId`, physics final states) |
| `PrivateOperationPolicy` | 168 lines | Encodes **its own** ownership and permission rules ("never another seat's hand …"). This risks diverging from the existing tabletop interaction permissions (correction 12). | **REFACTOR:** delegate the "may" decision to the existing permission rules; keep only reference resolution and privacy checks. **[OPEN] INV-2:** compare both rule sets. |
| `PrivateDrawFlow`, `PrivateShop` | 711 + 283 lines | Useful flows, but Trap Floor-shaped. | **REFACTOR** behind game-neutral intents |
| `OnlinePlayPresenter.Private.cs` and `TabletopComposition.PrivateView.cs` | 3,993 + 873 lines, `UNITY_EDITOR \|\| DEVELOPMENT_BUILD` | A complete second protocol (MsgPrivate 40–57) parallel to normal play. It is Trap Floor-specific (shop, ability offer, prompts), mixed with scenario and test-panel hooks. It includes a valuable wire-leak check (`CheckSentBytes`). | **REFACTOR into the single production pipeline.** Do not ship two pipelines and do not grow this one. Move the game-neutral parts into a recipient replication service. Keep scenario and panel hooks dev-only. |

**Conclusion [PROPOSED]:** keep the runtime privacy building blocks, retire the parallel presenter protocol by merging it, and make the per-recipient path the **only** online path. There is no full replacement, because the core techniques are sound and tested.

### 7.2 Threat model **[OPEN → owner question OQ-1]**

In Fusion Host mode, the host is a player's computer and holds the full table, so the **host player** can see hidden information. OD-2 protects against *unauthorized clients*. Fully protecting against the host requires a dedicated server (Fusion Server mode). This spec assumes **host-trusted** privacy unless the owner decides otherwise.

### 7.3 Privacy across subsystems **[PROPOSED]**

| Area | Rule |
|---|---|
| Intent payloads | References to hidden cards are handles. The host refuses a hidden card's real id (`ReferenceResolution`). |
| ChangeSets and snapshots | Always projected per recipient. The full `SessionUndoSnapshot` is never sent. |
| Digests | A hash of the recipient's projection. A hash of the full state can be brute-forced for small hidden sets, such as which 1 of 3 cards. |
| Deterministic ids | Template ids encode identity, so hidden objects use handles (already handled by projection). |
| Rejoin | The seat is authenticated by the rejoin key **before** any projection is sent. Handles are re-issued for the new connection. |
| Undo | §6. |
| Physics | Physical poses are public. A face-down card's mesh carries no identity until revealed. **[OPEN] INV-3:** check whether card views load art for hidden cards. |
| Diagnostics and logs | Clients never log hidden ids or definitions. Room codes, chat and hidden cards are never logged (standing rule). `CheckSentBytes` becomes a development-build wire assertion on every reliable send. |
| Spectators | A seatless recipient (projection already supports this). |

---

## 8. Physical simulation (OD-1, Option B)

### 8.1 Canonical model **[DECIDED: host-authoritative; details PROPOSED]**

- **The host runs PhysX for every loose piece.** The existing `PhysicalLooseObject` dynamics are reused on the host: velocity-driven hold in `FixedUpdate`, release sampling (`PhysicalReleaseMotion`), settle detection, cocked-die handling, out-of-bounds recovery.
- **The holder** sends `HoldInput`. The host drives the held body toward that target with the existing velocity follow, so the held piece shoves other pieces on the host as it does offline.
- **On release,** the holder sends a reliable `Release` intent with its sampled release velocity, angular velocity and its last target. The host applies it, clamped by the per-kind profile caps.
- **Settle.** The host reads the face, commits the `Sleeping` (or `SleepingUnresolved`) state through `Commit(...)` with the existing record modes, and sends it in a ChangeSet. Generic dice become host-decided too.
- **Cocked dice** are nudged on the host only, with a per-throw seeded random (replaces audit CD-8).

### 8.2 Responsive presentation **[PROPOSED]**

| Computer | Presentation |
|---|---|
| Holder | Its held piece is a **locally predicted dynamic body**, using the same follow code, so it is under the cursor with no network delay. Other pieces are kinematic replicas, so the held piece is blocked by them locally. Pushes the held piece causes appear after about one RTT, from the host. If the host pose differs from the prediction by more than a threshold, the local body blends toward the host pose over about 100 ms. |
| Holder, after release | **[OPEN] PR-2** chooses between:<br>(a) blend at once into the interpolated host stream (a short hitch of about RTT/2 plus buffer);<br>(b) keep predicting the free flight locally until the first contact, then blend. |
| Everyone else | All pieces are **kinematic replicas** interpolated from `BodyStates` with a buffer of about 100 ms (2–3 samples). Extrapolation is capped at 100 ms. A hard snap happens only above a large error. There is no local simulation of remote pieces, which removes the divergent-world mechanisms in audit §7. |
| Resting pieces | Not streamed. Their final pose comes from the ChangeSet. |

### 8.3 Authority recovery **[PROPOSED]**

| Case | Behaviour |
|---|---|
| Holder disconnects | The host releases the hold with zero velocity after the link-loss timeout (§9). |
| Two players claim one piece | The host accepts the first `Held` claim. The second receives a Verdict and its prediction rolls back. |
| Out of bounds | Recovered on the host only. |
| Host lost | The session ends (OD-4). |

### 8.4 Custom implementation versus Fusion features

| Option | What it needs | For | Against | Verdict |
|---|---|---|---|---|
| **Custom on the existing transport** | `HoldInput` / `BodyStates` messages, host-side driving, a client interpolation buffer, quantization | Fits the domain model and ids; no NetworkObject spawning or id mapping; offline path untouched; reuses `PhysicalLooseObject` | Interpolation, quantization and the time base must be written and tuned | **[PROPOSED] Recommended** |
| Fusion selective features | `RpcChannel.Unreliable` static RPCs (PR-1); `GetPlayerRtt`; Fusion tick and simulation time as a shared clock (PR-5) | No NetworkObjects; solves transport and clock | Behaviour and limits are unproven in this project | **Adopt where the prototype passes** |
| Fusion NetworkObjects with NetworkRigidbody / Physics Addon | A NetworkObject per piece, spawned by the host and mapped to domain ids; Fusion tick simulation | Built-in interpolation and snapshot compression; area of interest | Duplicates identity and lifecycle (cards move into containers and are destroyed or created by the domain); fights Undo and snapshots; changes the offline path; client forecast physics is complex | **Not justified now.** Reconsider only if PR-2 or PR-6 shows that custom interpolation or bandwidth fails the §12 N5 criteria. |

### 8.5 Performance (estimates; nothing verified) **[OPEN] PR-6**

- **Host CPU:** about the same as today, since every computer already simulates every piece. Clients get lighter, because replicas are kinematic.
- **Host upload:** roughly 20 bytes per awake body per sample (quantized), times 30 Hz, times recipients. For example, 10 awake bodies to 3 clients is about 18 KB/s, plus headers. Only awake bodies are sent.
- **Latency:** the holder sees none on its held piece. Pushes and throw outcomes on the holder arrive after about one RTT. Observers see RTT/2 plus about 100 ms buffer, which is smooth instead of today's snaps.

---

## 9. Observability and session resilience

| Item | Spec |
|---|---|
| Per-player RTT **[PROPOSED]** | Two figures:<br>• `TransportRtt` from `runner.GetPlayerRtt(player)`, sampled on the host;<br>• `AppRtt` from the `Alive` echo, which includes queueing.<br><br>Jitter is the standard deviation of the last 8 `AppRtt` values. **[OPEN] PR-5:** what `GetPlayerRtt` returns on a client. |
| Quality bucket | Good: `AppRtt` < 80 ms and jitter < 20 ms.<br>Fair: < 150 ms.<br>Poor: otherwise, or `LastHeardAge` > 4 s.<br>The thresholds are to be calibrated in N1. |
| Link state (per seat, public) | `Connected`, `Reconnecting(attempt)`, `Frozen` (awaiting a snapshot), `Lost` (no traffic > 12 s, the existing timeout), `Left`, `HostLost`, `Ended` |
| Connection type | `CurrentConnectionType` / `GetPlayerConnectionType`: direct or relayed |
| Region | From the session or room code. Shown to the host only if room codes stay private. |
| Room-loss detection (OD-4) **[PROPOSED]** | The host watches Fusion's cloud and session callbacks (`OnDisconnectedFromServer`, `OnShutdown`, session validity) and periodically checks that it is still in the session list or still in a valid session. **[OPEN] INV-1:** which Fusion signal reliably shows "runner alive but cloud room gone" (doc 37 H-E1). On loss: tell everyone `HostLost`, end gracefully (§ below). |
| Graceful termination | One end reason is shown on every computer. Input is frozen, with no unclickable UI (doc 37 F). "Return to Main Menu" always works. Diagnostics are flushed. No silent half-sessions. |
| Developer overlay (development builds) | Per piece: lock holder and awake or asleep. Global: `HostSeq`, Pending count, the oldest Pending age, digest status, snapshots by reason, disposable-message drop rate. Reuses the M0 NetDiag backend (doc 37 §12.2). |
| Host migration | Deferred (OD-4) |

---

## 10. The `MarkDirty` fallback: mutations that depend on it

`MarkDirty` can be removed **only after every row below has a destination.** Static inventory (CODE):

| # | Source | Today | Target |
|---|---|---|---|
| M1 | `TableSessionService.RecordTableMarkStep` (`:1013`): pen, shape, label, erase, clear, hex grid (`Marks.cs` 951/980/995/1043/1072/1144) | Guest whole-table push | `Intent(Mark*)`, Predict class |
| M2 | Table toys (`Toys.cs` 795/1203/1267/1282) | Same as M1 | `Intent(Toy*)` |
| M3 | Floor deal (`TrapFloorCartridge.FloorSetup.cs:103`) | Whole table | Host-originated operation, projected ChangeSet (floor tiles may be hidden), new `Epoch` if it is a floor boundary |
| M4 | Turn end (`HostEndTurn`, `Authority.cs:81/134`), `RunHostForced` (`:156`), end-turn pre-push (`:62`) | Direct mutation, then whole table | `Intent(EndTurn)`, Confirm class. The host runs `AdvanceTrapFloorTurn` and sends a ChangeSet |
| M5 | Silent `AdvanceRevision()` with no event: `TrapFloorFloorfall.RollAndResolve` (:226, :258), `TrapFloorFloormasterLifecycle.Search` (:399) / `CompleteResolvedCard` (:481), `TrapFloorRoundOrchestration.CompleteStart` (:480) / `CompleteFloorfallPhase` (:641) / `CompleteEnd` (:660) | Caught only by the `Revision != lastRevision` check (`Table.cs:428`) | Host-originated operations producing ChangeSets. In the target, clients never run them |
| M6 | `TrapFloorCartridge.CancelPhysicalBlindDirection` (`:1731`) | `AdvanceRevision` with an event, outside the door | Intent or host-originated |
| M7 | Use cases held directly by the composition: `CreateTabletopComponentUseCase`, `CreateGenericCardBatchUseCase`, `PopulateDeckUseCase`, `DeleteTabletopComponentUseCase` (`TabletopComposition.Build.cs:88–92`), `CollectHandIntoDeckUseCase` (`Authority.cs:133`) | Likely run outside the door, caught by `OnAcceptance` → `MarkDirty` (to confirm, INV-5) | Toolbox intents (Predict for public creation; Confirm when hidden content or decks are populated) |
| M8 | Command serialization failure (`Table.cs:517`) | Falls back to a whole table | A development-build error. In production, a Rejected Verdict and resync of that client |
| M9 | `KeepUnsentMarks` (`Table.cs:1239`) | Re-push | Gone. Marks are intents with retry by `ClientSeq` |
| M10 | `matchReplaced` (host Undo, Reset, new game or floor, `Table.cs:467`) | Whole table | Undo as ChangeSets. Reset, new game and floor as a new `Epoch` plus a projected snapshot |
| M11 | Development fixtures (`TrapFloorDevFixtures.cs:353`) | `MarkDirty` on the host | Development-only host operation through the same path |
| M12 | State outside `MatchState` revision tracking: board grid (MsgBoardGrid), level (MsgLevel), rules ballots, presentation-held flags such as `physicalFloorCollapsePending` and `collapsePreviewId` | Separate messages or the table payload | **[OPEN] INV-5:** decide for each whether it is domain state (move it into ChangeSets) or presentation |

**Completion gate [PROPOSED]:** N1 adds a development-only census line on every `MarkDirty`, every out-of-door acceptance and every silent revision change, with its cause and call site. N2 may delete the fallback only when the census shows **zero unknown causes** over one ordinary full game played by the owner. The owner can do this during normal play; it needs no dedicated test session. Until then the fallback stays, as a logged safety net.

---

## 11. Bounded prototypes and investigations [OPEN]

All of these run outside the production build (a scratch scene or branch) or are read-only. Each has a time box and a decision it unblocks.

| Id | Question | Method (bounded) | Decides | Box |
|---|---|---|---|---|
| PR-1 | Can Fusion 2.1.3 send unreliable data without NetworkObjects? | A scratch scene with one `SimulationBehaviour` and a static `[Rpc(Channel = Unreliable)]` carrying a byte payload, in Host and Client mode. Measure delivery, maximum payload and ordering. | Disposable channel transport (§5.2) | 1 day |
| PR-2 | Holder throw feel under latency | A scratch scene: host physics, a predicted held body, a replica stream, artificial delay of 50, 100 and 200 ms. Compare options (a) and (b) in §8.2. The owner judges feel once, on a prototype, not in multiplayer sessions. | §8.2 handoff | 3 days |
| PR-3 | Cost of the Confirm class | Measure Verdict round trip at 100–200 ms RTT for a draw and a purchase with a placeholder UI | Whether any Confirm item needs prediction | 1 day (during N3) |
| PR-4 | Re-application rate and cost of speculation | Count in the N3 development overlay | Keep or drop speculation for each class | During N3 |
| PR-5 | Shared clock and client RTT | Log `GetPlayerRtt` and `SimulationTime` on host and client with the `Alive` echo | Timestamps for `BodyStates`; the client RTT figure | 0.5 day |
| PR-6 | Bandwidth and CPU of host physics | Synthetic: 20 awake bodies, 3 recipients, quantized | Whether NetworkObjects are ever justified (§8.4) | 1 day |
| PR-7 | Diff-apply feasibility | Read-only analysis of view lifecycles in `TabletopComposition` (Shutdown/Initialize, view registries) | N4 approach: true diff, or rebuild while keeping UI and Undo | 1 day |
| INV-1 | A Fusion signal for cloud-room loss | API and documentation review, plus PR-1's scene | §9 detection | 0.5 day |
| INV-2 | `PrivateOperationPolicy` against the existing permission rules | Static comparison, rule by rule | §7.1 refactor | 1 day |
| INV-3 | Do hidden card views load identifying art or text? | Static review of the card view creation path | §7.3 | 0.5 day |
| INV-4 | Per-object preconditions in use cases | Static review of each command | §3.4 | 1 day |
| INV-5 | Confirm M7 and classify M12 | Static review, then the N1 census | §10 | 0.5 day |

---

## 12. Phases, dependencies and acceptance criteria

### 12.1 Sequence (the owner's order, with justified changes)

```
N0 Spec ──► N1 Observability ──► N2 Routine tables out ──► N3 Command integrity ──► N4 Non-destructive apply ─┬─► N6 Privacy ──► N8 Acceptance
              (+ census, + room-loss detection)               (intent/ChangeSet path)                          └─► N5 Physics ─┘
                                            PR-1, PR-2, PR-5, PR-6 can run any time after approval (scratch only) ──► feed N5
                                                                                     N7 Session resilience: after N3, in parallel with N5/N6
```

**Justified changes:**

| Change | Reason |
|---|---|
| Room-loss **detection** and link-state reporting move into **N1** | They are observability, and they explain doc 37 E. Graceful termination stays in N7. |
| **N2 and N3 overlap** | Removing routine tables (M1–M7) means turning those mutations into intents. That needs the N3 envelope (`IntentId`, `ClientSeq`, Verdict). The proposed order: N3a defines the envelope and Verdict, then N2 converts M1–M7, then N3b moves to ChangeSets and retires `Restamp`. |
| **Privacy constraints are designed into N3 and N4** (handles in intents, per-recipient ChangeSets and digests) **even though N6 delivers the projection switch** | Otherwise N3 and N4 would be rebuilt for N6. |
| **N6 before N5 is recommended** | N6 is a release gate and reshapes every reliable message. N5's disposable messages carry only public data. The physics prototypes (PR-2, PR-6) run early, so N5 is not delayed by this. |
| **N8 is not the only testing** | Each phase has its own acceptance criteria below. N8 is the final 2- and 4-player network matrix, which needs D1 lifted. |

### 12.2 Measurable acceptance criteria

The thresholds are targets to confirm in N1 measurements. "Normal session" means one ordinary full game played by the owner, with no repeated scripted tests.

| Phase | Criteria |
|---|---|
| **N1** | • Every seat shows `TransportRtt`, `AppRtt`, quality and link state, updated at least every 2 s.<br>• Idle `AppRtt` is within 30 ms of `TransportRtt`.<br>• A disconnect is shown as `Reconnecting` within 3 s.<br>• Host cloud-room loss is detected and shown within 15 s (INV-1 permitting).<br>• The census logs a cause for 100% of `MarkDirty` and out-of-door changes.<br>• Diagnostics are off by default, with no GC per frame. |
| **N2** | • Zero whole-table sends in a normal session except join or rejoin (counter by cause).<br>• Turn end and marks no longer close panels or clear the purchase pick.<br>• Host Undo depth is never reset by a guest action (OD-3). |
| **N3** | • 100% of intents receive a Verdict. The p95 time from intent to Verdict is at most RTT + 100 ms.<br>• `Restamp` is removed.<br>• Concurrent Ability draws produce one Accepted and one Rejected Verdict, with no snapshot.<br>• Digest mismatches: 0 per normal session.<br>• Duplicate or retried intents are applied exactly once. |
| **N4** | • A recovery snapshot keeps open panels, drags of unaffected objects and the purchase pick.<br>• Only objects that changed are re-created.<br>• Apply time is at most 50 ms on the reference PC for a late-game table (to calibrate).<br>• Invalidated interactions are cancelled with a reason. |
| **N5** | • Observers' corrections above 0.5 units: 0 in steady state, per throw.<br>• Die faces are identical on every computer in 100% of throws.<br>• The held piece stays under the holder's cursor with no network delay.<br>• Holder pushes move pieces on all computers.<br>• Host upload is at most 50 KB/s with 4 players and 10 awake bodies.<br>• Offline feel is unchanged (the TTS-feel definition of done in CLAUDE.md). |
| **N6** | • The development-build wire assertion (`CheckSentBytes`, generalized) finds 0 hidden identities or orders sent to an unauthorized recipient over a normal session, including a rejoin and an Undo.<br>• Digests are per recipient.<br>• Client logs contain no hidden ids.<br>• Interaction permissions are unchanged (INV-2 rule table). |
| **N7** | • Host quit or room loss: every guest shows `HostLost` or `Ended` within 15 s and can return to the menu.<br>• A guest rejoin restores the seat and its private projection within 15 s.<br>• No frozen or unclickable UI after termination. |
| **N8** | 2- and 4-player matrix at about 50, 150 and 250 ms RTT, using the doc 38 runbook. All of the above hold. |

---

## 13. Affected systems

| System | N-phase | Change type |
|---|---|---|
| `IMultiplayerSession` / `FusionMultiplayerSession` | N1, N5 | Add an unreliable send and RTT and connection queries (contract extension) |
| `OnlinePlayPresenter` (Table, Authority, Link, Host, Live) | N1–N4, N7 | Intent, Verdict and ChangeSet handling; remove routine tables and guest push |
| `OnlinePlayPresenter.Private.cs`, `TabletopComposition.PrivateView.cs` | N6 | Merge into the single pipeline |
| `ReplicatedTableAuthority` | N3 | Becomes the intent gate on the host and the Pending list on clients. `Restamp` retired |
| `Runtime/GameTemplates/Privacy/*` | N3, N6 | Retained and extended (`HostSeq`, `Epoch`, records for physics outcomes) |
| `TabletopComposition.Online.cs` (`RestoreOnlineSnapshot`) | N4 | Non-destructive apply. No Undo reset |
| `TrapFloorCartridge` (turn, round, floor) | N2 | Out-of-door mutations become host operations |
| `PhysicalLooseObject`, `LocalPhysicalObjectAuthority`, `CommitPhysicalObjectUseCase` | N5 | Host drive mode, a client replica mode, and the holder prediction mode. Offline mode unchanged |
| `TableStateHash` | N3, N6 | Per-recipient, cached digest |
| UI (roster, link chip, pending states) | N1, N3 | New presentation only. Coordinate with the parallel UI work |

---

## 14. Major risks

| Risk | Impact | Mitigation |
|---|---|---|
| The move from command replay to result replication touches every online path | High | Phase it: the N3a envelope first, then one action family at a time behind the same `IMultiplayerSession`; the census gate; keep the private-pipeline tests green |
| Confirm-class latency makes draws and purchases feel slow | Medium | Placeholders and pending UI; PR-3 measurement; move items to Predict only where privacy allows |
| Host-physics feel for the holder (pushes delayed by one RTT) | Medium | Local held-piece prediction; PR-2 before committing to N5 |
| Hidden state lives outside `MatchState` (M12) | Medium | INV-5 classification before N2 completes |
| The two privacy pipelines diverge during the transition | Medium | Freeze feature work on `.Private.cs`. All new work goes to the merged pipeline |
| Host-trusted privacy may not meet public-release expectations | High (product) | OQ-1 decision. The architecture allows a later dedicated-server host because the host role is isolated |
| Conflicts with parallel UI and ability-card work | Medium | Schedule N2–N4 after the UI branch merges. Small commits. No restructuring |
| Performance of host-side per-recipient projection | Low–Medium | Incremental change sets (already the design). PR-6 / N4 timing |

---

## 15. Owner questions

| Id | Question | Default if not answered |
|---|---|---|
| OQ-1 | Privacy threat model: is the host player trusted (host mode), or are dedicated servers required for public release? | Host-trusted |
| OQ-2 | Approve result replication (§3.1) as the production direction? | Required for OD-2. Blocks N3 |
| OQ-3 | Approve the prediction classes (§4.1), in particular making End Turn, draws and purchases Confirm-class? | As in §4.1 |
| OQ-4 | Undo across a reveal: allow it, with the card concealed again, or forbid Undo past a reveal online? | Allow and conceal again |
| OQ-5 | Accept the sequence changes in §12.1 (N3a before N2; N6 before N5; detection in N1)? | As proposed |
| OQ-6 | May PR-1, PR-2, PR-5 and PR-6 run as scratch prototypes outside the production code before N5? | Not started until approved |

---

## 16. Housekeeping done with this spec

- **D3:**
  - `netdiag.txt` was unstaged (`git restore --staged netdiag.txt`). The file is empty and is kept on disk.
  - `.gitignore` gained a `netdiag.txt` entry (any folder), so the local diagnostics switch is excluded from future commits.
  - The M0 evidence in `Logs/M0_Archive/2026-12-07_run/` and in the builds was not touched.
- **Earlier fixture changes:** recorded in audit §20 and doc 37 §12.8 (D2a, D2b). These are Editor-only changes in `TrapFloorFixtureMenu.cs` (16 Action-card menu items) and `TrapFloorDevFixtures.cs` (host guard and `MarkDirty`). They are unchanged and not reverted. The `MarkDirty` call is listed as M11 in §10.
- **Not touched:** production code, prefabs, scenes and network settings.

---

## 17. Corrections (owner review, 2026-12-12)

These amend the sections named. Where they conflict with earlier text, this section wins.

| # | Amends | Correction |
|---|---|---|
| C1 | §3.3, §5.1 | **Idempotent intents.** The host keeps an outcome cache keyed by sender seat and `ClientSeq`, also indexed by `IntentId`. A duplicate or retried intent gets back its **stored** Verdict and `HostSeq`; it is never run twice. The cache is bounded per seat (the last 256 `ClientSeq`). `ClientSeq` belongs to the **seat and match epoch**, not the connection, so it does **not** reset on rejoin. This replaces "resets on rejoin". |
| C2 | §4.2, §6 | **Pending intents across snapshots and reconnects.** Every snapshot and every ChangeSet header carries `LastClientSeqProcessed` for its recipient. On a snapshot or a rejoin, the client:<br>1. drops Pending entries at or below that value (they are already in the snapshot);<br>2. re-sends the rest **with the same `IntentId` and `ClientSeq`**.<br><br>The host answers from the cache (C1) or runs them against current state. No intent is lost silently or applied twice. |
| C3 | §4.2 | **Concurrent actions.** The host resolves them strictly in arrival order, against the **current authoritative state**, using the existing rules and use cases. There is no tie-breaking by client timestamps, and none on clients. The loser gets `Rejected` or `Conflict`, with the rule's own reason. |
| C4 | §3.3, §5.1 | **Per-recipient sequencing.** Each recipient has its own contiguous `RecipientSeq`, used for gap detection, and every message also carries `HostSeq`. An operation that changes nothing a recipient can see still advances that recipient's watermark. It does so with a header-only `Advance(HostSeq)` marker, coalesced up to 250 ms, so that gaps, digests and C2 stay consistent. |
| C5 | §10 | **Mutation coverage.** The gate for removing `MarkDirty` has three parts:<br>(a) a **static** source inventory, enforced by an EditMode test that fails on any new unclassified `MarkDirty` / `SendWholeTable` / `AdvanceRevision()` call site;<br>(b) **automated** regression tests for each migrated operation family;<br>(c) the runtime census showing zero unknown causes.<br><br>One gameplay session alone is not enough. N1 delivers (a) and the census. |
| C6 | §5.2, §8.3 | **Physics packet validity.** `HoldInput` and `BodyStates` carry `Epoch`, the object's `AuthorityGeneration`, `HoldId` and `Seq`. A receiver drops a packet when:<br>• its `Seq` is at or below the last one received;<br>• its `HoldId` is not the current lock;<br>• its generation is older than current.<br><br>The generation advances on every hold, release, host recovery and snapshot. The host ignores `HoldInput` from anyone except the current holder. |
| C7 | §12.2 (N8) | **Final acceptance stress cases.** These are kept, and automated where possible:<br>• asymmetric latency (different per client and per direction);<br>• jitter;<br>• packet loss;<br>• high latency (≥ 300 ms RTT with 5% loss).<br><br>They use the existing `netdiag.txt` network simulation (Fusion `NetworkConditions`). |