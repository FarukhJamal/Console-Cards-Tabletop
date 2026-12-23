#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Text;
using ConsoleCards.Application.Random;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Presentation.Views;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Games.TrapFloor;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// DEV-FIXTURE (2026-11-06, "stop relying on random floor layouts"): reproducible Trap Floor deals for testing Keys,
    /// exits and eliminations live.
    /// <list type="bullet">
    /// <item>Editor only: the whole file is inside <c>#if UNITY_EDITOR</c>, so no player build (development builds
    /// included) contains it. It is driven from the Editor menu Console Cards › Debug › Fixtures.</item>
    /// <item>It changes nothing but the deal's seed. The deal itself is the game's normal path (the same template
    /// factory, the game's own authored content and rules, the room's seed message), so a fixed seed gives the same
    /// layout for the same game, difficulty, win mode, floor and player count, on every computer in the room.</item>
    /// <item>Online, only the host's deal reads it (the seed then travels in the normal table setup), so the joined
    /// computers deal the same floor.</item>
    /// <item>The floor description names face-down tiles. It goes to the Editor's own Console only; it is never sent
    /// to another computer.</item>
    /// </list>
    /// </summary>
    public static class TrapFloorDevFixtures
    {
        private static int pendingSeed;
        private static bool armed;

        // ---------- P8A debug: peek at the floor (owner, 2026-11-13) ----------
        // "Flip all the floor cards … a little cheat … win it to check it." The floor's face-down tiles are DRAWN face up
        // on this Editor only (CardView.EditorPeek); the table, the rules and every other computer are unchanged, so the
        // floor is then played and won through the normal rules. Editor-only like the rest of this file.

        public static bool IsFloorPeekOn => CardView.EditorPeek != null;

        public static string ToggleFloorPeek(TabletopComposition host)
        {
            if (host == null || host.trapFloorTemplate == null) return "[Debug] No Trap Floor table in play.";
            if (IsFloorPeekOn)
            {
                CardView.EditorPeek = null;
            }
            else
            {
                CardView.EditorPeek = id =>
                    host != null && host.trapFloorTemplate != null && host.trapFloorTemplate.TryGetFloorCoordinate(id, out _);
            }

            int redrawn = 0;
            for (int i = 0; i < host.Registry.cardViews.Count; i++)
            {
                CardView card = host.Registry.cardViews[i];
                if (card == null || !card.IsBound || card.CardState == null || !card.IsFacePresentationConfigured) continue;
                card.ApplyAcceptedFacePresentation();
                redrawn++;
            }

            return IsFloorPeekOn
                ? $"[Debug] Floor peek ON: face-down floor tiles are drawn face up on this Editor only ({redrawn} cards redrawn). The table is unchanged."
                : $"[Debug] Floor peek OFF ({redrawn} cards redrawn).";
        }

        /// <summary>True while the next deal will use <see cref="PendingSeed"/>.</summary>
        public static bool IsArmed => armed;

        public static int PendingSeed => pendingSeed;

        /// <summary>The next deal made on this computer (offline, or as the online host) uses this seed, once.</summary>
        public static void ArmDealSeed(int seed)
        {
            pendingSeed = seed;
            armed = true;
            Debug.Log($"[Fixture] The next deal uses seed {seed} (Editor only).");
        }

        public static void Disarm()
        {
            armed = false;
        }

        /// <summary>Takes the armed seed for this deal (online host path). False when none is armed.</summary>
        internal static bool TryTakeDealSeed(out int seed)
        {
            seed = pendingSeed;
            if (!armed) return false;
            armed = false;
            Debug.Log($"[Fixture] Dealing with fixed seed {seed}.");
            return true;
        }

        /// <summary>Offline deals: the armed seed starts the table's random numbers for this deal.</summary>
        internal static void ApplyOfflineSeed(TabletopComposition host)
        {
            if (host == null || !TryTakeDealSeed(out int seed)) return;
            if (host.authoritativeRandomValueSource == null) host.authoritativeRandomValueSource = new SystemRandomValueSource(seed);
            else host.authoritativeRandomValueSource.Reseed(seed);
        }

        /// <summary>The floor in play on this computer as a grid (top row first), with the pawns' tiles.</summary>
        public static string DescribeFloor(TabletopComposition host)
        {
            if (host == null || host.trapFloorTemplate == null) return "[Fixture] No Trap Floor table in play.";
            Dictionary<TabletopObjectId, string> pawns = new Dictionary<TabletopObjectId, string>();
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            StringBuilder players = new StringBuilder();
            for (int i = 0; i < template.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition player = template.Players[i];
                string where = host.TrapFloorGame != null && host.TrapFloorGame.TryReadPawnTile(player.PawnId, out TrapFloorCoordinate tile)
                    ? tile.ToString()
                    : "off the floor";
                players.Append($"\n  seat {i + 1}: pawn at {where}");
            }

            return $"{DescribeTemplate(template)}{players}";
        }

        /// <summary>A floor's layout, top row first: each cell is "(x,y) name". Pure, so it is unit tested.</summary>
        public static string DescribeTemplate(TrapFloorTemplateDefinition template)
        {
            if (template == null) return "[Fixture] No floor.";
            StringBuilder text = new StringBuilder();
            text.Append($"[Fixture] Floor {template.FloorIndex + 1} of {template.FloorCount}, {template.GridColumns}×{template.GridRows}, "
                + $"mode {template.ActiveMode.StableId}, Keys needed {template.FloorRequiredKeyCount}:");
            for (int y = template.GridRows; y >= 1; y--)
            {
                text.Append("\n ");
                for (int x = 1; x <= template.GridColumns; x++)
                {
                    TrapFloorCoordinate cell = new TrapFloorCoordinate(x, y);
                    string name = template.TryGetFloorCardId(cell, out TabletopObjectId id)
                        && template.CardLabels.TryGetValue(id, out string label)
                            ? label
                            : "-";
                    text.Append($" ({x},{y}) {Short(name)} |");
                }
            }

            return text.ToString();
        }

        /// <summary>Where the floor's cards of one kind lie (for example "Key"), as cells.</summary>
        public static List<TrapFloorCoordinate> CellsNamed(TrapFloorTemplateDefinition template, string name)
        {
            List<TrapFloorCoordinate> cells = new List<TrapFloorCoordinate>();
            if (template == null || string.IsNullOrEmpty(name)) return cells;
            foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> cell in template.FloorCardIds)
            {
                if (template.CardLabels.TryGetValue(cell.Value, out string label)
                    && label.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    cells.Add(cell.Key);
                }
            }

            cells.Sort((a, b) => a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
            return cells;
        }

        // ---------- P7 (s159) SCENARIO SEAM: deterministic situations without random play ----------
        // Setup only. A scenario puts the turn player's pawn on a tile next to a named target (a Key, an exit, a Trap)
        // so the gameplay under test is the next step, made through the production path (a guest's private pawn
        // request, or the host's own). The setup is written straight into the host's table (no command, no landing
        // rules run, the tile it stands on stays as it was); the host's piece sweep then publishes the pawn's new
        // public place to every guest like any host-side change. Nothing hidden is sent: a pawn's place is public.
        // Editor only (this whole file), host only (it refuses on a joined computer), logged as "[Scenario] SETUP".

        /// <summary>Places the turn player's pawn next to the nearest tile named <paramref name="targetName"/>; returns the step to take.</summary>
        public static string StageActivePawnNextTo(TabletopComposition host, string targetName) =>
            StageActivePawnNextToCells(host, CellsNamed(host != null ? host.trapFloorTemplate : null, targetName), targetName);

        private static string StageActivePawnNextToCells(TabletopComposition host, List<TrapFloorCoordinate> cells, string targetName)
        {
            if (host == null || host.trapFloorTemplate == null || host.TrapFloorGame == null || host.trapFloorTurnState == null || host.matchState == null)
                return "[Scenario] FAIL setup: no Trap Floor table in play.";
            // R2/R3 testing (2026-12-21): a normal room's host may stage too; the moved pawn reaches the guests through
            // the table check (whole table after two mismatches), as this staging runs no command.
            if (host.HasOnline && host.Online.InRoom && !host.Online.IsPrivateHost && !host.Online.IsHosting)
                return "[Scenario] FAIL setup: only the host may stage a scenario.";
            TrapFloorCartridge game = host.TrapFloorGame;
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (turn.IsCurrentFloorFailed || turn.Phase != TrapFloorTurnPhase.PlayerTurn)
                return "[Scenario] FAIL setup: not a player turn.";
            PlayerId active = turn.ActivePlayerId;
            if (!game.TryGetTrapFloorPlayerSetup(active, out TrapFloorPlayerSetupDefinition setup)
                || !host.matchState.Pawns.TryGetValue(setup.PawnId, out PawnState pawn))
                return "[Scenario] FAIL setup: the turn player has no pawn.";
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            game.TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate from);
            int[] dx = { 1, -1, 0, 0 }, dy = { 0, 0, 1, -1 };
            TrapFloorCoordinate? bestTarget = null, bestStand = null;
            int bestDistance = int.MaxValue;
            int named = 0, collapsed = 0, taken = 0;
            foreach (TrapFloorCoordinate target in cells)
            {
                named++;
                if (!template.TryGetFloorCardId(target, out TabletopObjectId targetId)) continue;
                if (host.trapFloorCollapseState != null && host.trapFloorCollapseState.IsCollapsed(targetId)) { collapsed++; continue; }
                if (host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.TryGetClaim(targetId, out _)) { taken++; continue; } // a Key already taken
                for (int d = 0; d < 4; d++)
                {
                    int x = target.X + dx[d], y = target.Y + dy[d];
                    if (x < 1 || y < 1 || x > template.GridColumns || y > template.GridRows || !game.IsWalkableTile(x, y)) continue;
                    int distance = Math.Abs(x - from.X) + Math.Abs(y - from.Y);
                    if (distance >= bestDistance) continue;
                    bestDistance = distance;
                    bestTarget = target;
                    bestStand = new TrapFloorCoordinate(x, y);
                }
            }

            if (!bestStand.HasValue)
                return named == 0
                    ? $"[Scenario] FAIL setup: this floor has no '{targetName}' (floor {template.FloorIndex + 1}, {template.GridColumns}×{template.GridRows})."
                    : $"[Scenario] FAIL setup: '{targetName}' ×{named} on this floor: {collapsed} collapsed, {taken} already taken, the rest have no open neighbour.";
            if (!template.TryGetFloorCardId(bestStand.Value, out TabletopObjectId standId)
                || !host.matchState.Cards.TryGetValue(standId, out CardInstanceState standCard))
                return "[Scenario] FAIL setup: the tile to stand on is missing.";
            PawnView view = null;
            foreach (PawnView candidate in host.Registry.pawnViews)
                if (candidate != null && candidate.IsBound && candidate.ObjectId == setup.PawnId) view = candidate;
            TabletopObjectState state = pawn.BaseState;
            TabletopPose pose = new TabletopPose(standCard.BaseState.Pose.Position, state.Pose.RotationDegrees, state.Pose.Layer, state.Pose.LocalOrder);
            if (state.PhysicalState != null && view != null && view.PhysicalObject != null && host.physicalAuthority != null)
            {
                if (!host.physicalAuthority.Surfaces.TryResolveAuthoredLooseObject(pose, active, view.PhysicalObject.PhysicalCollider, state.IsUserLocked, out PhysicalObjectState placed))
                    return "[Scenario] FAIL setup: the tile's place is not on the table.";
                state.SetPhysicalState(view.PhysicalObject.RestingOnTable(placed));
            }

            state.SetPose(pose);
            view?.ApplyAcceptedState();
            game.ForgetMoveStartForScenario(setup.PawnId, bestStand.Value); // this turn's move now counts from the staged tile
            int stepX = bestTarget.Value.X - bestStand.Value.X, stepY = bestTarget.Value.Y - bestStand.Value.Y;
            return $"[Scenario] SETUP (host-only, no rules run): {host.FormatPlayerName(active)}'s pawn {from} → {bestStand.Value}, next to "
                + $"'{targetName}' at {bestTarget.Value}. Production step to make now: Pawn ({stepX:+0;-0;0},{stepY:+0;-0;0}).";
        }

        // ---------- Team Play tests (owner, 2026-12-23: "give myself Lasso and test that with my teammate") ----------

        /// <summary>The seat (0-based, as the Test Bench counts them) of the turn player; -1: none.</summary>
        public static int TurnSeat(TabletopComposition host)
        {
            if (host == null || host.trapFloorTemplate == null || host.trapFloorTurnState == null || host.matchState == null) return -1;
            PlayerId active = host.trapFloorTurnState.ActivePlayerId;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                if (host.matchState.Seats.TryGetValue(host.trapFloorTemplate.Players[i].SeatId, out ConsoleCards.Core.Domain.Seats.SeatState seat)
                    && seat.OccupantPlayerId == active)
                    return i;
            }

            return -1;
        }

        /// <summary>The turn player's teammate's seat (Team Play: partners sit opposite); -1: none.</summary>
        public static int TeammateSeatOfTurnPlayer(TabletopComposition host)
        {
            int turnSeat = TurnSeat(host);
            if (turnSeat < 0 || host.TrapFloorGame == null || host.TrapFloorGame.WinMode != TrapFloorWinMode.TeamPlay) return -1;
            int team = host.trapFloorTemplate.Players[turnSeat].LayoutSeatIndex % 2;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                if (i != turnSeat && host.trapFloorTemplate.Players[i].LayoutSeatIndex % 2 == team) return i;
            }

            return -1;
        }

        /// <summary>
        /// Setup only: puts seat <paramref name="seatIndex"/>'s pawn on the free floor tile nearest to it (a Lasso pulls a
        /// teammate to the holder's tile, so the holder must stand on the floor). Written straight into the host's table
        /// like the other scenario setups (no rules run: the tile is not turned over).
        /// </summary>
        public static string PutSeatPawnOnFloor(TabletopComposition host, int seatIndex)
        {
            if (host == null || (host.HasOnline && host.Online.InRoom && !host.Online.IsHosting && !host.Online.IsPrivateHost))
                return "[Scenario] FAIL setup: host only.";
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            TrapFloorCartridge game = host.TrapFloorGame;
            if (template == null || game == null || host.matchState == null || seatIndex < 0 || seatIndex >= template.Players.Count)
                return "[Scenario] FAIL setup: no such seat on this Trap Floor table.";
            TrapFloorPlayerSetupDefinition setup = template.Players[seatIndex];
            if (!host.matchState.Pawns.TryGetValue(setup.PawnId, out PawnState pawn)
                || !host.matchState.Seats.TryGetValue(setup.SeatId, out ConsoleCards.Core.Domain.Seats.SeatState seat))
                return "[Scenario] FAIL setup: the seat has no pawn.";
            if (game.TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate already)
                && game.IsWalkableTile(already.X, already.Y))
                return $"[Scenario] SETUP: seat {seatIndex + 1}'s pawn already stands on the floor at {already}.";
            TabletopPose at = pawn.BaseState.Pose;
            TrapFloorCoordinate? best = null;
            CardInstanceState bestCard = null;
            float bestDistance = float.MaxValue;
            foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> cell in template.FloorCardIds)
            {
                if (!game.IsWalkableTile(cell.Key.X, cell.Key.Y) || !host.matchState.Cards.TryGetValue(cell.Value, out CardInstanceState card)) continue;
                bool taken = false;
                for (int i = 0; i < template.Players.Count && !taken; i++)
                    taken = i != seatIndex && game.TryReadPawnTile(template.Players[i].PawnId, out TrapFloorCoordinate other) && other.Equals(cell.Key);
                if (taken) continue;
                double dx = card.BaseState.Pose.Position.X - at.Position.X, dy = card.BaseState.Pose.Position.Y - at.Position.Y;
                float distance = (float)((dx * dx) + (dy * dy));
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = cell.Key;
                bestCard = card;
            }

            if (!best.HasValue) return "[Scenario] FAIL setup: no free floor tile.";
            PawnView view = null;
            foreach (PawnView candidate in host.Registry.pawnViews)
                if (candidate != null && candidate.IsBound && candidate.ObjectId == setup.PawnId) view = candidate;
            TabletopObjectState state = pawn.BaseState;
            TabletopPose pose = new TabletopPose(bestCard.BaseState.Pose.Position, state.Pose.RotationDegrees, state.Pose.Layer, state.Pose.LocalOrder);
            if (state.PhysicalState != null && view != null && view.PhysicalObject != null && host.physicalAuthority != null)
            {
                if (!host.physicalAuthority.Surfaces.TryResolveAuthoredLooseObject(pose, seat.OccupantPlayerId, view.PhysicalObject.PhysicalCollider, state.IsUserLocked, out PhysicalObjectState placed))
                    return "[Scenario] FAIL setup: the tile's place is not on the table.";
                state.SetPhysicalState(view.PhysicalObject.RestingOnTable(placed));
            }

            state.SetPose(pose);
            view?.ApplyAcceptedState();
            return $"[Scenario] SETUP (host-only, no rules run): seat {seatIndex + 1}'s pawn put on the floor at {best.Value} (the tile is not turned over).";
        }

        /// <summary>A Lasso from the Ability deck for the turn player's teammate, owned like a bought card.</summary>
        public static string GiveTeammateLasso(TabletopComposition host)
        {
            int teammate = TeammateSeatOfTurnPlayer(host);
            return teammate < 0
                ? "[Scenario] FAIL setup: Team Play only, during a player turn (the teammate of the turn player gets the Lasso)."
                : GiveSeatAbility(host, teammate, "Lasso");
        }

        /// <summary>Puts the turn player's pawn next to a face-down tile named <paramref name="targetName"/> (one already turned over does nothing again).</summary>
        public static string StageActivePawnNextToFaceDown(TabletopComposition host, string targetName)
        {
            TrapFloorTemplateDefinition template = host != null ? host.trapFloorTemplate : null;
            if (template == null || host.matchState == null) return "[Scenario] FAIL setup: no Trap Floor table in play.";
            List<TrapFloorCoordinate> cells = CellsNamed(template, targetName);
            for (int i = cells.Count - 1; i >= 0; i--)
            {
                if (!template.TryGetFloorCardId(cells[i], out TabletopObjectId id)
                    || !template.TryGetFloorCardState(host.matchState, id, out TrapFloorFloorCardState floor)
                    || floor.IsRevealed)
                    cells.RemoveAt(i);
            }

            return cells.Count == 0
                ? $"[Scenario] FAIL setup: no face-down '{targetName}' is left on this floor."
                : StageActivePawnNextToCells(host, cells, targetName + " (face down)");
        }

        /// <summary>Puts the turn player's pawn next to a face-down Spring Trap that throws off the floor.</summary>
        public static string StageActivePawnNextToEdgeSpring(TabletopComposition host)
        {
            List<TrapFloorCoordinate> cells = new List<TrapFloorCoordinate>();
            TrapFloorTemplateDefinition template = host != null ? host.trapFloorTemplate : null;
            if (template == null || host.matchState == null) return "[Scenario] FAIL setup: no Trap Floor table in play.";
            foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> cell in template.FloorCardIds)
            {
                if (!template.TryGetFloorCardState(host.matchState, cell.Value, out TrapFloorFloorCardState floor)
                    || floor.IsRevealed
                    || floor.Content.TrapEffect != TrapFloorTrapEffectCategory.SpringLaunch)
                    continue;
                int x = cell.Key.X, y = cell.Key.Y;
                switch (floor.Content.LaunchDirection)
                {
                    case TrapFloorBlindMovementDirection.Up: y += 1; break;
                    case TrapFloorBlindMovementDirection.Down: y -= 1; break;
                    case TrapFloorBlindMovementDirection.Left: x -= 1; break;
                    case TrapFloorBlindMovementDirection.Right: x += 1; break;
                    default: continue;
                }

                if (x < 1 || y < 1 || x > template.GridColumns || y > template.GridRows) cells.Add(cell.Key);
            }

            return cells.Count == 0
                ? "[Scenario] FAIL setup: no face-down Spring on this floor throws off the floor (deal again: Debug › Deal Next Trap Floor)."
                : StageActivePawnNextToCells(host, cells, "Spring Trap (throws off the floor)");
        }

        /// <summary>The state every computer must agree on, from the host's table (Editor Console only; names no hidden tile).</summary>
        // ---------- Host-side dice seam (Editor only) ----------
        private static readonly Dictionary<TabletopObjectId, Queue<int>> queuedFaces = new Dictionary<TabletopObjectId, Queue<int>>();

        internal static bool TryTakeQueuedFace(TabletopObjectId dieId, int sides, out int face)
        {
            face = 0;
            if (!queuedFaces.TryGetValue(dieId, out Queue<int> q) || q.Count == 0) return false;
            face = q.Dequeue();
            if (face < 1 || face > sides) return false;
            Debug.Log($"[Scenario] DICE: the host's random face for this die was set by the scenario: {face}.");
            return true;
        }

        /// <summary>
        /// Setup only: the next host result for each floor die points at the named exit (its tile stays secret to the
        /// guests; only the host log names it). The throw, the reroll rule and the collapse are the production path.
        /// </summary>
        public static string AimFloorDiceAt(TabletopComposition host, string exitKind)
        {
            if (host == null || (host.HasOnline && host.Online.InRoom && !host.Online.IsPrivateHost)) return "[Scenario] FAIL setup: host only.";
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            if (template == null || host.matchState == null) return "[Scenario] FAIL setup: no Trap Floor table.";
            foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> pair in template.FloorCardIds)
            {
                if (!template.TryGetFloorCardState(host.matchState, pair.Value, out TrapFloorFloorCardState floor)
                    || floor.Content.Category != TrapFloorFloorContentCategory.SecretExit) continue;
                bool grand = TrapFloorObjectiveUseCase.IsGrandExit(floor.Content);
                if (grand != (exitKind == "Grand Exit")) continue;
                if (host.trapFloorCollapseState != null && host.trapFloorCollapseState.IsCollapsed(pair.Value)) continue;
                Enqueue(template.FloorfallXAxisDieId, pair.Key.X);
                Enqueue(template.FloorfallYAxisDieId, pair.Key.Y);
                return $"[Scenario] SETUP (host-only): the next floor dice will be {pair.Key.X}/{pair.Key.Y}, the {exitKind} "
                    + "(host log only). Now throw both floor dice in the floor turn.";
            }

            return $"[Scenario] FAIL setup: this floor has no standing {exitKind} (floor {template.FloorIndex + 1}, {template.GridColumns}×{template.GridRows}).";
        }

        /// <summary>
        /// Setup only (2026-11-17, step 5 checks): in the floor turn, puts seat <paramref name="seatIndex"/>'s pawn
        /// (0-based) on the tile the floor dice point at (waiting for Collapse), written straight into the host's table
        /// like the other scenario setups (no rules run), so a collapse under that player can be tested.
        /// </summary>
        public static string PutSeatPawnOnCollapseTile(TabletopComposition host, int seatIndex)
        {
            // Owner, 2026-12-23: a normal room's host may stage it too (as StageActivePawnNextTo); a joined computer may not.
            if (host == null || (host.HasOnline && host.Online.InRoom && !host.Online.IsHosting && !host.Online.IsPrivateHost))
                return "[Scenario] FAIL setup: host only.";
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            TrapFloorCartridge game = host.TrapFloorGame;
            if (template == null || game == null || host.matchState == null || seatIndex < 0 || seatIndex >= template.Players.Count)
                return "[Scenario] FAIL setup: no such seat on this Trap Floor table.";
            TrapFloorCoordinate? target = game.CollapsePreviewTileForScenario;
            if (!target.HasValue) return "[Scenario] FAIL setup: no tile is waiting for Collapse (roll the floor dice first).";
            TrapFloorPlayerSetupDefinition setup = template.Players[seatIndex];
            if (!host.matchState.Pawns.TryGetValue(setup.PawnId, out PawnState pawn)
                || !host.matchState.Seats.TryGetValue(setup.SeatId, out ConsoleCards.Core.Domain.Seats.SeatState seat)
                || !template.TryGetFloorCardId(target.Value, out TabletopObjectId standId)
                || !host.matchState.Cards.TryGetValue(standId, out CardInstanceState standCard))
                return "[Scenario] FAIL setup: the pawn or the tile is missing.";
            PawnView view = null;
            foreach (PawnView candidate in host.Registry.pawnViews)
                if (candidate != null && candidate.IsBound && candidate.ObjectId == setup.PawnId) view = candidate;
            TabletopObjectState state = pawn.BaseState;
            TabletopPose pose = new TabletopPose(standCard.BaseState.Pose.Position, state.Pose.RotationDegrees, state.Pose.Layer, state.Pose.LocalOrder);
            if (state.PhysicalState != null && view != null && view.PhysicalObject != null && host.physicalAuthority != null)
            {
                if (!host.physicalAuthority.Surfaces.TryResolveAuthoredLooseObject(pose, seat.OccupantPlayerId, view.PhysicalObject.PhysicalCollider, state.IsUserLocked, out PhysicalObjectState placed))
                    return "[Scenario] FAIL setup: the tile's place is not on the table.";
                state.SetPhysicalState(view.PhysicalObject.RestingOnTable(placed));
            }

            state.SetPose(pose);
            view?.ApplyAcceptedState();
            return $"[Scenario] SETUP (host-only, no rules run): seat {seatIndex + 1}'s pawn put on {target.Value}, the tile waiting for Collapse.";
        }

        /// <summary>
        /// Setup only (2026-11-17, step 5 checks): moves a card named <paramref name="cardName"/> from the Ability deck
        /// into seat <paramref name="seatIndex"/>'s hand (0-based), through the normal transfer command.
        /// </summary>
        public static string GiveSeatAbility(TabletopComposition host, int seatIndex, string cardName)
        {
            // M0 (owner, 2026-12-08, doc 37 §12.8 D2b): the host of a normal online room may run it too, as with
            // LayFloorDeckOnEmptySpaces below. A joined computer is refused.
            if (host == null || (host.HasOnline && host.Online.InRoom && !host.Online.IsHosting && !host.Online.IsPrivateHost))
                return "[Scenario] FAIL setup: host only.";
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            if (template == null || host.matchState == null || seatIndex < 0 || seatIndex >= template.Players.Count)
                return "[Scenario] FAIL setup: no such seat on this Trap Floor table.";
            TrapFloorPlayerSetupDefinition setup = template.Players[seatIndex];
            if (!host.matchState.Seats.TryGetValue(setup.SeatId, out ConsoleCards.Core.Domain.Seats.SeatState seat) || seat.OccupantPlayerId.IsEmpty)
                return $"[Scenario] FAIL setup: seat {seatIndex + 1} is empty.";
            if (!host.matchState.Containers.TryGetValue(template.AbilityDeckId, out ConsoleCards.Core.Domain.Containers.ContainerState deck))
                return "[Scenario] FAIL setup: no Ability deck.";
            for (int i = 0; i < deck.Count; i++)
            {
                TabletopObjectId cardId = deck.GetObjectAt(i);
                if (!host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card)
                    || !host.TryGetAuthoredCardDefinition(card.BaseState.DefinitionId, out ConsoleCards.Definitions.CardDefinition definition)
                    || !string.Equals(definition.DisplayName, cardName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // Online test, 24 Dec: a joined computer's seat is not played here, so a step in that player's name is
                // not run on the host ("another computer plays that seat"); the host's own player makes the move for it.
                ConsoleCards.Application.Results.TransferCardResult moved =
                    host.TableAuthority.Submit<ConsoleCards.Application.Commands.TransferCardCommand, ConsoleCards.Application.Results.TransferCardResult>(
                        new ConsoleCards.Application.Commands.TransferCardCommand(
                            host.IsPlayerOnThisComputer(seat.OccupantPlayerId)
                                ? host.CreateCommandContext(seat.OccupantPlayerId)
                                : host.CreateCommandContext(),
                            cardId, deck.Id, setup.HandContainerId, null));
                if (!moved.Succeeded) return $"[Scenario] FAIL setup: the move was refused ({moved.Error}).";
                // Owned like a bought card (TrapFloorShop sets the owner); an unowned card is an unbought draw.
                card.BaseState.SetOwner(seat.OccupantPlayerId);
                // The owner is set outside a command, so in a normal online room the whole table goes out once to carry
                // it; otherwise a joined computer would see an unbought draw in that hand.
                if (host.HasOnline && host.Online.IsHosting && !host.Online.IsPrivateHost) host.Online.MarkDirty();
                host.ViewSync.SyncContainer(deck.Id);
                host.ViewSync.SyncContainer(setup.HandContainerId);
                host.RefreshAcceptedCardFaces();
                return $"[Scenario] SETUP (host-only): {cardName} moved from the Ability deck into seat {seatIndex + 1}'s hand.";
            }

            return $"[Scenario] FAIL setup: no '{cardName}' left in the Ability deck.";
        }

        /// <summary>
        /// Setup only (2026-11-17, stage 2 checks): the floor deck's tiles (top first) laid face down on the board's empty
        /// spaces in cell order, as a player would put them, through the normal transfer command. Then Floor set up —
        /// Done is pressed by hand.
        /// </summary>
        public static string LayFloorDeckOnEmptySpaces(TabletopComposition host)
        {
            // Online the host may run it too (2026-11-18 online checks): it only submits ordinary transfers, which every
            // computer gets as commands. A joined computer is refused.
            if (host == null || (host.HasOnline && host.Online.InRoom && !host.Online.IsHosting && !host.Online.IsPrivateHost))
                return "[Scenario] FAIL setup: host only.";
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            if (template == null || host.matchState == null) return "[Scenario] FAIL setup: no Trap Floor table.";
            int cells = template.CellCount;
            TabletopPose[] homes = new TabletopPose[cells];
            for (int i = 0; i < cells; i++)
                if (!template.TryGetHomeCellPose(template.CellAt(i), out homes[i])) return "[Scenario] FAIL setup: a board space was not found.";
            bool[] taken = new bool[cells];
            ConsoleCards.Core.Identifiers.ContainerId deckId = ConsoleCards.Core.Identifiers.ContainerId.Empty;
            foreach (TabletopObjectId tileId in template.FloorCardIds.Values)
            {
                if (!host.matchState.Cards.TryGetValue(tileId, out CardInstanceState tile)) continue;
                if (!tile.BaseState.ContainerId.IsEmpty)
                {
                    deckId = tile.BaseState.ContainerId;
                    continue;
                }

                for (int i = 0; i < cells; i++)
                {
                    if (Math.Abs(tile.BaseState.Pose.Position.X - homes[i].Position.X) <= template.Grid.CellWidth * 0.5d
                        && Math.Abs(tile.BaseState.Pose.Position.Y - homes[i].Position.Y) <= template.Grid.CellHeight * 0.5d)
                        taken[i] = true;
                }
            }

            if (deckId.IsEmpty || !host.matchState.Containers.TryGetValue(deckId, out ConsoleCards.Core.Domain.Containers.ContainerState deck))
                return "[Scenario] FAIL setup: no floor deck on the table.";
            List<TabletopObjectId> cards = new List<TabletopObjectId>();
            for (int c = deck.Count - 1; c >= 0; c--) cards.Add(deck.GetObjectAt(c));
            int laid = 0;
            int next = 0;
            for (int k = 0; k < cards.Count; k++)
            {
                while (next < cells && taken[next]) next++;
                if (next >= cells) break;
                ConsoleCards.Application.Results.TransferCardResult moved =
                    host.TableAuthority.Submit<ConsoleCards.Application.Commands.TransferCardCommand, ConsoleCards.Application.Results.TransferCardResult>(
                        new ConsoleCards.Application.Commands.TransferCardCommand(host.CreateCommandContext(), cards[k], deckId, ConsoleCards.Core.Identifiers.ContainerId.Empty, homes[next]));
                if (!moved.Succeeded) return $"[Scenario] FAIL setup: tile {k + 1} was refused ({moved.Error}); {laid} laid.";
                taken[next] = true;
                host.PresentAcceptedObject(cards[k]);
                laid++;
            }

            host.ViewSync.SyncContainer(deckId);
            host.RefreshAcceptedCardFaces();
            return $"[Scenario] SETUP (host-only): {laid} floor tiles laid face down on the empty spaces; now press Floor set up — Done.";
        }

        private static void Enqueue(TabletopObjectId dieId, int face)
        {
            if (!queuedFaces.TryGetValue(dieId, out Queue<int> q)) queuedFaces[dieId] = q = new Queue<int>();
            q.Clear();
            q.Enqueue(face);
        }

        // ---------- Test Bench (owner, 2026-12-19: "a debug where I can get all the Ability cards to test them") ----------
        // Read by the Editor window Console Cards › Debug › Trap Floor Test Bench. Names only; shown in that window on this
        // Editor, never logged or sent. Giving and shuffling go through the normal commands (GiveSeatAbility, ShuffleDeck).

        /// <summary>How many seats the Trap Floor table in play has (0: none).</summary>
        public static int SeatCount(TabletopComposition host) =>
            host != null && host.trapFloorTemplate != null && host.matchState != null ? host.trapFloorTemplate.Players.Count : 0;

        /// <summary>The Abilities in the Ability deck now, by name (sorted), with how many copies of each.</summary>
        public static List<KeyValuePair<string, int>> AbilityDeckCounts(TabletopComposition host)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            List<string> order = AbilityDeckOrder(host, int.MaxValue);
            for (int i = 0; i < order.Count; i++) counts[order[i]] = counts.TryGetValue(order[i], out int n) ? n + 1 : 1;
            List<KeyValuePair<string, int>> list = new List<KeyValuePair<string, int>>(counts);
            list.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        /// <summary>The Ability deck's cards by name, top first (at most <paramref name="max"/>).</summary>
        public static List<string> AbilityDeckOrder(TabletopComposition host, int max)
        {
            List<string> names = new List<string>();
            if (host == null || host.trapFloorTemplate == null || host.matchState == null
                || !host.matchState.Containers.TryGetValue(host.trapFloorTemplate.AbilityDeckId, out ConsoleCards.Core.Domain.Containers.ContainerState deck))
            {
                return names;
            }

            for (int i = deck.Count - 1; i >= 0 && names.Count < max; i--)
            {
                names.Add(host.matchState.Cards.TryGetValue(deck.GetObjectAt(i), out CardInstanceState card)
                    && host.TryGetAuthoredCardDefinition(card.BaseState.DefinitionId, out ConsoleCards.Definitions.CardDefinition definition)
                        ? definition.DisplayName
                        : "(unknown card)");
            }

            return names;
        }

        /// <summary>One of every Ability the Ability deck holds, into seat <paramref name="seatIndex"/>'s hand.</summary>
        public static string GiveSeatEveryAbility(TabletopComposition host, int seatIndex)
        {
            List<KeyValuePair<string, int>> kinds = AbilityDeckCounts(host);
            if (kinds.Count == 0) return "[Scenario] FAIL setup: the Ability deck is empty or there is no Trap Floor table.";
            StringBuilder text = new StringBuilder($"[Scenario] SETUP (host-only): one of every Ability for seat {seatIndex + 1}:");
            for (int i = 0; i < kinds.Count; i++) text.Append("\n  ").Append(GiveSeatAbility(host, seatIndex, kinds[i].Key));
            return text.ToString();
        }

        /// <summary>The names on the floor's tiles that have not collapsed (sorted, each once), to stage a pawn next to.</summary>
        public static List<string> FloorTileNames(TabletopComposition host)
        {
            List<string> names = new List<string>();
            TrapFloorTemplateDefinition template = host != null ? host.trapFloorTemplate : null;
            if (template == null) return names;
            foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> cell in template.FloorCardIds)
            {
                if (host.trapFloorCollapseState != null && host.trapFloorCollapseState.IsCollapsed(cell.Value)) continue;
                if (template.CardLabels.TryGetValue(cell.Value, out string label) && !string.IsNullOrEmpty(label) && !names.Contains(label))
                    names.Add(label);
            }

            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        /// <summary>Shuffles the Ability deck through the normal shuffle command (host or offline only).</summary>
        public static string ShuffleAbilityDeck(TabletopComposition host)
        {
            if (host == null || (host.HasOnline && host.Online.InRoom && !host.Online.IsHosting && !host.Online.IsPrivateHost))
                return "[Scenario] FAIL: host only.";
            if (host.trapFloorTemplate == null || host.trapFloorTemplate.AbilityDeckId.IsEmpty)
                return "[Scenario] FAIL: no Ability deck.";
            ConsoleCards.Application.Results.ShuffleDeckResult result = host.ShuffleDeck(host.trapFloorTemplate.AbilityDeckId);
            return result.Succeeded ? "[Scenario] The Ability deck was shuffled." : $"[Scenario] FAIL: the shuffle was refused ({result.Error}).";
        }

        public static string Report(TabletopComposition host)
        {
            if (host == null || host.trapFloorTemplate == null || host.trapFloorTurnState == null) return "[Scenario] REPORT: no Trap Floor table in play.";
            TrapFloorTurnState turn = host.trapFloorTurnState;
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            StringBuilder text = new StringBuilder();
            text.Append($"[Scenario] REPORT floor {template.FloorIndex + 1}/{template.FloorCount} ({template.GridColumns}×{template.GridRows}), round {turn.CurrentRound}, "
                + $"phase {turn.Phase}, floor failed {turn.IsCurrentFloorFailed}, won {host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsWon}, "
                + $"keys {host.trapFloorObjectiveState?.CollectedKeyCount ?? 0}/{host.trapFloorObjectiveState?.RequiredKeyCount ?? 0}, revision {host.matchState?.Revision ?? 0}");
            for (int i = 0; i < template.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition player = template.Players[i];
                PlayerId id = PlayerId.Empty;
                if (host.matchState != null && host.matchState.Seats.TryGetValue(player.SeatId, out ConsoleCards.Core.Domain.Seats.SeatState seat)) id = seat.OccupantPlayerId;
                string where = host.TrapFloorGame.TryReadPawnTile(player.PawnId, out TrapFloorCoordinate tile) ? tile.ToString() : "off the floor";
                string status = id.IsEmpty ? "empty" : host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsPlayerEscaped(id) ? "ESCAPED"
                    : turn.GetPlayerState(id) == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound ? "OUT" : "in";
                text.Append($"\n  seat {i + 1}: {status}, pawn {where}, keys held {host.TrapFloorGame.KeysHeldBy(id)}{(turn.ActivePlayerId == id ? " ← turn" : string.Empty)}");
            }

            return text.ToString();
        }

        private static string Short(string name)
        {
            if (string.IsNullOrEmpty(name)) return "-";
            return name.Length <= 16 ? name : name.Substring(0, 16);
        }
    }
}
#endif
