# 38 — Network test plan (doc 37 §9, T1–T9)

Status: ready to run. Owner approval: "Yes, plan the tests" (2026-12-07). Investigation only: nothing here changes gameplay.

## 1. What was added (test builds only)

- **`netdiag.txt` switch** (`NetDiagnosticsSwitch`). Only a development build or the Editor reads it, once at start. A release build never reads it.
  - With no file, nothing changes.
  - An empty file turns on the `[NetDiag]` log lines.
  - These lines also make Fusion simulate a worse network for that computer (Fusion's own `NetworkConditions`):
    ```
    delay=150
    jitter=50
    loss=5
    ```
    `delay` and `jitter` are in ms; `loss` is a percent. Lines starting with `#` are ignored.
- **Every 5 s, two log lines per computer:**
  - `[NetDiag] link: host|guest, tick N Hz; … Direct|Relayed RTT avg ms (min, max)`. This is Fusion's own round trip (`GetPlayerRtt`) and connection type, sampled once a second.
  - `[NetDiag] table (host|guest): …` reports, for those 5 s:
    - `confirm`: average and max time from sending an action to the host confirming it.
    - `tables in/out/pushes (KB)`: whole-table sends.
    - `piece fixes`, `replay refused`, `hash mismatches`, `gap skips`.
    - `poses (longest gap)`: held-piece pose messages, with the longest gap between two of them.
    - `remote snaps (avg/max units)`: how far a piece someone else controls jumped when a checkpoint arrived.
    - `dice face changed`: a remote die whose local face differed from the host's when it settled.
    - `waiting for host`: actions not yet confirmed.
- No room code, chat or card is ever written. Nothing is allocated per frame.

## 2. Where the file and the logs are

| Copy | `netdiag.txt` goes | Log |
|---|---|---|
| Editor (host) | `E:\Console-Cards-Tabletop\netdiag.txt` (project folder, next to `Assets`) | Console (filter `[NetDiag]`), or `E:\Console-Cards-Tabletop\Logs\Editor.log` |
| MH1 (guest) | `E:\Console-Cards-Tabletop\Builds\MLP\MH1\netdiag.txt` (next to `Console Cards.exe`) | `%USERPROFILE%\AppData\LocalLow\Always Imagine\Console Cards\Player.log` |

The file is read only at start. After you change it, restart that copy (stop and start Play mode, or close and reopen MH1). Do not commit `netdiag.txt`.

You don't need to copy log lines out by hand. After each test, tell me its number and what you saw on screen, and I will read both logs.

## 3. Before the tests (T0, once)

1. Put an **empty** `netdiag.txt` in both places. Start the Editor host and the MH1 guest, then join the same room as usual.
2. Within 10 s, both logs should show `[NetDiag] On (netdiag.txt found): no simulated network.` and then a `link` line every 5 s.
   - If either copy logs nothing, stop and tell me.
3. Put `delay=150` in **MH1's** file only and restart MH1. The guest's `link` line should now show a clearly higher RTT than in step 2 (+150 to +300 ms).
   - If the RTT does not rise, the Fusion simulation is not active in this build. Tell me before T2, T3 and T6; we will use another way to slow the link.
   - Put MH1's file back to empty afterwards.

Always record the RTT the `link` line reports, not the number in the file. Fusion may delay only one direction.

## 4. The tests

For each test, start from a fresh room. The simulated network goes on **MH1 only** unless a test says otherwise.

| # | `netdiag.txt` on MH1 | Steps | Note down (on screen) |
|---|---|---|---|
| T1 | empty | 1. Guest throws a die on the floor 20 times (flick, let it settle).<br>2. After each throw, compare the face on both screens. | How many of 20 throws showed a **different face** or a visible **jump** of the die on the host screen. |
| T2 | `delay=150`<br>`jitter=50` | Same as T1. | Same counts. Do the jumps get bigger? |
| T3 | `loss=5` | Guest picks up a pawn and drags it in slow circles for 30 s. Then the host does the same with another pawn. | Does the pawn stutter or jump on the **other** screen? Does a piece ever end up in a different place on the two screens? |
| T4a | empty | Play Collapse Floor 10 times (any player). | On the screen of the player who did **not** trigger it: delay between the tile collapsing and the pieces and dice settling. Any piece in the wrong place? |
| T4b | `delay=150`<br>`jitter=50` | Same as T4a. | Same. Compare with T4a. |
| T5 | empty | 1. Host enters the Buy Phase and starts buying.<br>2. At the same time, the guest draws or paints on the table for about 10 s.<br>3. Host finishes the purchase. | Is the purchase still right on both screens (items, money, whose turn)? Any flicker or reset of the shop? |
| T6 | `delay=150`<br>`jitter=50` | 1. Set the assist level to **Full**.<br>2. On the guest, move the pawn and **immediately** use an Action card.<br>3. Repeat 5 times. | Did the host and guest agree each time (card used or refused on both)? Any "refused" message on one screen only? |
| T7 | empty | 1. Host plays a few turns alone with custom content loaded.<br>2. MH1 joins mid-game.<br>3. While MH1 is still loading, the host rolls dice 5 times.<br>4. As soon as MH1 shows the table, the guest rolls a die and moves a pawn. | How long until MH1 shows the table? Are the host's 5 rolls right on MH1? Is the guest's first roll or move slow or refused? |
| T8a | empty | 1. Mid-game, freeze MH1 for **5 s**: open Resource Monitor (`resmon`) → CPU tab → right-click `Console Cards.exe` → **Suspend Process**.<br>2. Count 5 s, then **Resume Process**. | Does the guest come back to the same seat? Is the table the same on both screens? Was any action lost? |
| T8b | empty | Same as T8a, but **40 s**. | Same. Did the host drop the guest? Can the guest rejoin into the same seat? |
| T9 | empty | No action; this is read from T0's logs. | Nothing. I read the tick rate, Direct/Relayed and RTT. |

Optional region check (doc 37 §9): run T1–T4 once with both copies in the EU region, then once in a non-EU region that gives a similar RTT. If the symptoms follow RTT and not the region, the region is not the cause.

## 5. What I will look for in the logs

- **T1/T2:** `remote snaps` average/max and `dice face changed`. These show whether R1 (physics re-simulated on each computer, then snapped) gets worse with latency.
- **T3:** `poses (longest gap)` and `replay refused` (R2/R3).
- **T4:** `remote snaps` and `tables in` during collapses (issue 2).
- **T5:** `tables out/pushes` and `KB` while drawing (R5, issue 6).
- **T6:** `replay refused`, `hash mismatches`, `piece fixes` (R4).
- **T7:** `confirm` max and `waiting for host` during the upload (R3).
- **T8:** `[Online]` reconnect lines and `gap skips` (doc 37 §8).
- **T9:** `tick` and `Direct/Relayed` from the `link` line.

## 6. After the tests

Results go into a new §11 of doc 37, with cause and evidence per finding. Fixes are chosen by the owner afterwards (doc 37 §10). To remove the diagnostics later, delete the code marked `NET-DIAG`. Until then it does nothing without `netdiag.txt`.

## 7. M0 runs (2026-12-08): what is still to run, and how

Status per requirement: doc 37 §12.4. This section is the runbook for the rows marked NOT RUN or BLOCKED. The bar is unchanged: 10 collapses per condition, 5 Action uses, and four players for section 5. Two-player results do not count for four-player rows.

### 7.1 Copies and files

| Copy | Seat | `netdiag.txt` | Log |
|---|---|---|---|
| Editor (host) | 1 | `E:\Console-Cards-Tabletop\netdiag.txt` | `Logs\Editor.log` |
| `Builds\MLP\LG1` | guest | next to its exe | `Builds\MLP\LG1\Player.log` |
| `Builds\MLP\MH1` | guest | next to its exe | `Builds\MLP\MH1\Player.log` |
| `Builds\MLP\MH2` | guest | next to its exe | `Builds\MLP\MH2\Player.log` |

All copies would otherwise write the same `%USERPROFILE%\AppData\LocalLow\Always Imagine\Console Cards\Player.log`. So start each guest with its own log file, from its folder:

```powershell
Start-Process ".\Console Cards.exe" -ArgumentList "-screen-fullscreen 0 -screen-width 960 -screen-height 540 -logFile Player.log"
```

All three builds contain the M0 diagnostics (built 2026-12-08 00:53). Each folder keeps its own `Profiles`, so each is a different player.

Each copy reads `netdiag.txt` only at start. For a condition, write the lines into the file of each copy that should be slowed, restart that copy, then read the **measured** RTT from its `link` line. Tune `delay` until the measured value is near the target: 100, 200, 300 or 500 ms. Fusion adds only part of the configured delay.

### 7.2 New log lines to read

| Line | Requirement |
|---|---|
| `[NetDiag] die … at rest … FACE DIFFERS FROM VALUE` / `die … committed here` | A |
| `[NetDiag] whole table applied (…) purchase card pick open -> LOST` | B, C |
| `[NetDiag] payment not ready … : <reason>` | C |
| `[NetDiag] large correction: …` | D |
| `[NetDiag] lifecycle (…)`, `[NetDiag] session: …` | E |
| `[NetDiag] click at …: top UI …` | F |
| table line `inbox wait`, `host work` | confirm stages |

### 7.3 Order of runs

1. **C offline control** (Editor alone): buy an Ability with an exact payment. If it fails, read the `payment not ready` reason. This tells whether C is a networking issue at all.
2. **B with the new probe** (2 players, baseline): host opens the Buy Card dialog and picks cards; the guest draws 3 strokes. Expect `whole table applied … LOST` on the host.
3. **A** (2 players, baseline, then delay): 20 generic d6 throws by the guest. On every throw, compare the thrower's `committed` value with each computer's `at rest` line.
4. **4.1 / 4.2 / 4.3** (2 players, baseline, then delay): 10 floor collapses each, of which at least 3 are on an occupied tile (*Console Cards ▸ … ▸ Stage ▸ Put seat N pawn on the collapse tile*). Then Grand Exit protection and reroll (*Stage turn pawn next to: Grand Exit*).
5. **4.5** (after decision D2): 5 Action uses with an immediate move, at delay.
6. **4.9 / 4.10:** 10 reconnects in one room (suspend 40 s each, as T8b). Then a 60-minute session with clicks on menu buttons every 10 minutes.
7. **Section 5** (four copies). **BLOCKED for M0 by owner decision D1 (2026-12-08); kept here for when it is run.** For each condition:
   - 100, 200, 300 and 500 ms on all guests.
   - Asymmetric: one guest at 300 ms, the others at baseline.
   - Jitter 50 ms.
   - Loss of 1, 3 and 5 %.

   In each condition play one full round: concurrent drags, a collapse under a pawn, a Reaction, an elimination with two players left, then one guest reconnects. Repeat the baseline and the 300 ms runs with a standalone host (a built copy hosts and the Editor joins).

After each run, tell Claude the run number and what you saw. Claude reads the logs and fills doc 37 §12.4.
