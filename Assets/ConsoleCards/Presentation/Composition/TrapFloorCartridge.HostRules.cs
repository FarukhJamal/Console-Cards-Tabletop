using System.Collections.Generic;
using System.Text;
using System;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.Random;
using ConsoleCards.Application.Results;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain.Boards;
using ConsoleCards.Core.Domain.Cards;
using ConsoleCards.Core.Domain.Consoles;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Domain.PlayAreas;
using ConsoleCards.Core.Domain.PlayerLayouts;
using ConsoleCards.Core.Domain.Seats;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Events;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Definitions;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.GameTemplates.Definitions;
using ConsoleCards.GameTemplates;
using ConsoleCards.Games.TrapFloor;
using ConsoleCards.Presentation.Art;
using ConsoleCards.Presentation.Camera;
using ConsoleCards.Presentation.Catalog;
using ConsoleCards.Presentation.Content;
using ConsoleCards.Presentation.Coordinates;
using ConsoleCards.Presentation.Feedback;
using ConsoleCards.Presentation.Hints;
using ConsoleCards.Presentation.Input;
using ConsoleCards.Presentation.Interaction;
using ConsoleCards.Presentation.Saving;
using ConsoleCards.Presentation.Settings;
using ConsoleCards.Presentation.UI.Toolbox;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.Views.Containers;
using ConsoleCards.Presentation.Views;
using UnityCamera = UnityEngine.Camera;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine;
using static ConsoleCards.Presentation.Composition.TabletopComposition;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// The host's side of Trap Floor's rules authority (2026-11-06). Runs only on the host, for what a joined computer
    /// sends. Every fact here is read from the host's own table, never from the sender's message.
    /// <list type="bullet">
    /// <item>AUTH-RULES: a pushed table's rules state is merged by <see cref="TrapFloorRulesPushGuard"/>: the host keeps
    /// its own Keys, escapes, collapse, turn and floor result, applies an elimination only when its table shows why, and
    /// takes the sender's own Trap outcomes and statuses only.</item>
    /// <item>AUTH-MOVE: in Full, a joined computer's pawn move is checked by <see cref="TrapFloorHostMoveRules"/> against
    /// the host's table (turn, seat, out players, holes, straight line, distance, Sticky, Blind, lit tiles). Free and
    /// Reminders keep tabletop freedom: nothing is refused for the game's rules.</item>
    /// </list>
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        private HostEvidence hostEvidence;
        private string hostRefusal;
        private int hostMoveRound = -1;
        private MatchState hostMoveMatch;
        private Guid hostMoveMatchId;
        private PlayerId hostMovePlayer;
        private TrapFloorCoordinate? hostMoveStart;
        private long hostMoveStartRevision;
        private bool hostGuidedMoveDone;
        private bool hostMoveFromWaiting; // the turn's pawn started beside the board (owner, 2026-11-14)
        // Where each pawn last rested on the host's table this turn, as the host accepted it. Physics sends a pawn's
        // carry and release as separate steps, so "where it is now" on the host can already be the release point; the
        // check counts from here instead.
        private readonly Dictionary<TabletopObjectId, TrapFloorCoordinate?> hostRestTiles =
            new Dictionary<TabletopObjectId, TrapFloorCoordinate?>();

        /// <summary>Why the host last refused a joined computer's command (for the notice), or null.</summary>
        internal string HostRefusal => hostRefusal;

        // ---------- AUTH-RULES ----------

        /// <summary>
        /// AUTH-RULES-2: the rules state the host keeps after a joined computer's pushed table: always its own
        /// (<see cref="TrapFloorRulesPushGuard"/>); <paramref name="refused"/> lists what the push tried to change. Null when
        /// this table has no Trap Floor state (another game: unchanged behaviour).
        /// </summary>
        internal ICartridgeUndoState HostMergePushedRules(ICartridgeUndoState pushed, PlayerId sender, List<string> refused)
        {
            if (!(CaptureUndoState() is TrapFloorUndoState mine)) return null;
            if (!(pushed is TrapFloorUndoState theirs))
            {
                refused?.Add("no rules state in the push");
                return mine;
            }

            TrapFloorSessionStateSnapshot kept = TrapFloorRulesPushGuard.Merge(mine.Snapshot, theirs.Snapshot, sender, refused);
            return new TrapFloorUndoState(kept);
        }

        // ---------- AUTH-EFFECTS ----------

        private TrapFloorEffectExecutor EffectExecutor()
        {
            if (hostEvidence == null) hostEvidence = new HostEvidence(this);
            return new TrapFloorEffectExecutor(
                host.trapFloorAbilityResolutionService,
                host.trapFloorAbilityResolutionState,
                host.trapFloorTurnService,
                host.trapFloorTurnState,
                host.trapFloorTemplate,
                hostEvidence,
                DefinitionData);
        }

        // This table's own text for a card (never the sender's).
        private CardDefinitionData DefinitionData(ObjectDefinitionId definitionId) =>
            host.TryGetAuthoredCardDefinition(definitionId, out CardDefinition definition) ? definition.ToData() : null;

        // An effect command ran on this table. Another computer's step: its result shows here (lit tiles, statuses, the
        // player card). A rule read the floor dice or a d4: the host's next result for them is a new one (AUTH-DICE).
        private void OnEffectAccepted(bool floorDiceRead = false, TabletopObjectId dieRead = default)
        {
            if (floorDiceRead) FloorDiceRead();
            if (!dieRead.IsEmpty) hostDice.Consumed(dieRead);
            if (!host.ViewSync.Ready || !host.Replicated.Replaying) return;
            RefreshMovementAssistancePresentation();
            RefreshNeutralizedTrapPresentation();
            RefreshTrapFloorStatusUi();
        }

        private void FloorDiceRead()
        {
            if (host.trapFloorTemplate == null) return;
            hostDice.Consumed(host.trapFloorTemplate.FloorfallXAxisDieId);
            hostDice.Consumed(host.trapFloorTemplate.FloorfallYAxisDieId);
        }

        // The command context of a player who plays on this computer, for a step about another player (a collapse that
        // drops someone, a stuck player): the step is made here, by the player whose action caused it.
        private CommandContext LocalContextFor(PlayerId preferred)
        {
            if (!preferred.IsEmpty && host.IsPlayerOnThisComputer(preferred)) return host.CreateCommandContext(preferred);
            PlayerId active = host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty;
            if (!active.IsEmpty && host.IsPlayerOnThisComputer(active)) return host.CreateCommandContext(active);
            return host.CreateCommandContext();
        }

        /// <summary>AUTH-EFFECTS: a player is out for the floor, for a reason every table checks for itself.</summary>
        internal TrapFloorTurnAdvanceResult SubmitElimination(PlayerId player, TrapFloorEliminationReason reason, PlayerId causedBy)
        {
            return host.TableAuthority.Submit<TrapFloorEliminatePlayerCommand, TrapFloorTurnAdvanceResult>(
                new TrapFloorEliminatePlayerCommand(LocalContextFor(causedBy), player, reason));
        }

        private sealed class HostEvidence : ITrapFloorEffectEvidence, ITrapFloorBlindEvidence, ITrapFloorTurnEvidence
        {
            private readonly TrapFloorCartridge game;

            public HostEvidence(TrapFloorCartridge game) => this.game = game;

            // Rules v1.151126: a turn is a move or an Action; no Reaction after an Action (enforced in Full).
            public bool EnforcesMoveOrAction => AssistRules.Enforces(AssistRule.PawnMoveRules);

            public bool HasMovedThisTurn(PlayerId player) => game.HasMovedThisTurn(player);

            // P8A (Blind d4): a step that way from the player's pawn lands on a tile of this floor that is not a hole.
            public bool HasLegalStep(PlayerId player, TrapFloorBlindMovementDirection direction) =>
                game.TryGetBlindPawnTile(player, out TrapFloorCoordinate pawn)
                && TrapFloorBlindRules.HasLegalStep(pawn, direction, game.IsOpenFloorTile);

            public bool IsSurvivalEndgame => game.IsSurvivalEndgame();

            public bool IsEscaped(PlayerId player) =>
                game.host.trapFloorObjectiveState != null && game.host.trapFloorObjectiveState.IsPlayerEscaped(player);

            public bool StandsOnFloorCard(PlayerId player, TabletopObjectId floorCardId) => game.HostSeesPawnOnTile(player, floorCardId);

            public bool StandsOnHoleOrOffFloor(PlayerId player)
            {
                TabletopComposition host = game.host;
                if (host.trapFloorTemplate == null
                    || host.matchState == null
                    || !game.TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                    || !host.matchState.Pawns.ContainsKey(setup.PawnId))
                {
                    return false;
                }

                if (!game.TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate tile)) return true; // off the floor
                if (!host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId floorCardId)) return true; // an empty cell
                return host.trapFloorCollapseState != null
                    && host.trapFloorCollapseState.TryGetCollapsedFloor(floorCardId, out TrapFloorCollapsedFloorState collapsed)
                    && !collapsed.IsTakenPrize;
            }

            public bool CannotEscape(PlayerId player) => game.IsProvenTrapped(player) || game.TrustsHostsNoEscapeProof; // P8A

            public bool IsStuckWithoutKey(PlayerId player)
            {
                TabletopComposition host = game.host;
                // Owner, 2026-11-15: Survival needs a Key of your own too, so a player left without one is stuck there as well.
                if (host.trapFloorObjectiveState == null
                    || host.trapFloorObjectiveUseCase == null
                    || host.trapFloorObjectiveState.IsWon
                    || host.trapFloorObjectiveState.IsPlayerEscaped(player)
                    || game.FreeKeyTileLeft())
                {
                    return false;
                }

                bool hasKey = game.WinMode == TrapFloorWinMode.TeamPlay
                    ? game.TeamHasKey(player)
                    : host.trapFloorObjectiveUseCase.HasClaimedKey(player);
                return !hasKey;
            }
        }

        // ---------- AUTH-TILE ----------

        // Full: a landing reveal, a Key claim and an escape are made by the player whose pawn stands on that tile on the
        // host's table (as a prize already is, AUTH-PRIZE). Free / Reminders: tabletop freedom, except a Key claim, which
        // is made from the Key's own tile at every level (owner, 2026-12-19).
        private bool HostAllowsTileCommand(object command, PlayerId sender)
        {
            if (host.trapFloorTemplate == null || host.matchState == null || host.trapFloorTurnState == null) return true;
            // Every level: whether an escape wins the floor, and whether it uses a Key, are the host's to work out (the
            // sender's own computer works them out the same way; a request that says otherwise is not run).
            if (command is TrapFloorAttemptEscapeCommand claim
                && host.trapFloorObjectiveState != null
                && IsOpenExit(claim.FloorCardId, out bool grand)
                && (claim.WinsFloor != !AnyOtherPlayerStillIn(sender) || claim.UsesKey != !grand))
            {
                hostRefusal = "The host refused that escape: the floor result it names is not the host's.";
                Debug.Log("[Authority] Escape refused (its floor result or Key use is not the host's).");
                return false;
            }

            TabletopObjectId floorCardId;
            string what;
            bool everyLevel = false;
            switch (command)
            {
                case TrapFloorRevealFloorCommand reveal: floorCardId = reveal.FloorCardId; what = "turn that tile over"; break;
                // Owner, 2026-12-19: a Key is taken from its own tile at every level.
                case TrapFloorClaimKeyCommand key: floorCardId = key.FloorCardId; what = "take that Key"; everyLevel = true; break;
                case TrapFloorAttemptEscapeCommand escape: floorCardId = escape.FloorCardId; what = "use that exit"; break;
                default: return true;
            }

            if (!everyLevel && !AssistRules.Enforces(AssistRule.EscapeChecks)) return true;
            if (HostSeesPawnOnTile(sender, floorCardId)) return true;
            hostRefusal = $"The host refused that: on the host's table your pawn is not on that tile, so you cannot {what}.";
            Debug.Log($"[Authority] {command.GetType().Name} refused (Full, the pawn is not on that tile).");
            return false;
        }

        // ---------- AUTH-UNDO-2 ----------

        private readonly HashSet<CommandId> hostRolledSteps = new HashSet<CommandId>();

        /// <summary>
        /// Full: true when the step Undo would take back is a rules result (a tile turned over, a Trap applied or
        /// launched, a status scheduled, a Blind direction rolled, a collapse, an elimination, or a die the host rolled).
        /// Read from the step's own before and after tables, so a step made of several parts is judged as a whole.
        /// </summary>
        internal bool IsRulesResultStep(ICartridgeUndoState before, ICartridgeUndoState after, CommandId stepId)
        {
            if (!AssistRules.Enforces(AssistRule.RulesResultsStand)) return false;
            if (!stepId.IsEmpty && hostRolledSteps.Contains(stepId)) return true;
            if (!(before is TrapFloorUndoState a) || !(after is TrapFloorUndoState b)) return false;
            return TrapFloorUndoEligibility.IsRulesResult(a.Snapshot, b.Snapshot);
        }

        // COLLAPSE-ONCE (s143): one collapse per logical floor turn, remembered outside the Undo history.
        private readonly TrapFloorFloorTurnLedger floorTurnLedger = new TrapFloorFloorTurnLedger();
        private MatchId floorTurnLedgerMatch;

        private long FloorTurnLedgerKey()
        {
            if (host.matchState != null && host.matchState.Id != floorTurnLedgerMatch)
            {
                floorTurnLedger.Clear(); // a new floor (or a new table) starts its rounds again
                floorTurnLedgerMatch = host.matchState.Id;
            }

            return TrapFloorHostDice.TurnKeyOf(host.trapFloorTurnState);
        }

        internal bool FloorTurnMayCollapse() =>
            floorTurnLedger.MayCollapse(FloorTurnLedgerKey(), TrapFloorFloorTurnLedger.CollapseHoles(host.trapFloorCollapseState));

        /// <summary>
        /// P7 Gate 0 (s153): Full only. The floor turn still owes its collapse when the game's own arming would still watch
        /// the dice for it (ArmFloorCollapseForFloorTurn's conditions, nothing new): a floor turn, the floor not ended, no
        /// collapse yet this floor turn (COLLAPSE-3 flag and the COLLAPSE-ONCE ledger), the board not exhausted, a tile
        /// left that may collapse (Survival keeps the Grand Exit), or a collapse waiting for a re-roll. Free never owes one
        /// (owner decision C); Reminders keeps the B02 warning only.
        /// </summary>
        internal bool FloorTurnCollapseOwed(bool anyLevel = false)
        {
            // anyLevel (P8A, owner 2026-11-12): the same conditions, asked by Reminders to warn (never to refuse).
            if (!anyLevel && !AssistRules.Enforces(AssistRule.FloorCollapseOwed)) return false;
            if (anyLevel && !AssistRules.Watches(AssistRule.FloorCollapseOwed)) return false;
            if (host.trapFloorTurnState == null || host.trapFloorCollapseState == null || host.trapFloorTemplate == null) return false;
            if (host.trapFloorTurnState.Phase != TrapFloorTurnPhase.FloorTurn || host.trapFloorTurnState.IsCurrentFloorFailed) return false;
            if (host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsWon) return false;
            if (host.trapFloorCollapseState.IsCollapsePending) return true; // a roll that must be thrown again (beyond the floor, a hole)
            if (floorTurnCollapseDone || !FloorTurnMayCollapse()) return false;
            if (host.trapFloorCollapseState.IsBoardExhausted) return false;
            if (host.trapFloorCollapseUseCase != null && host.trapFloorCollapseUseCase.NothingLeftToCollapse) return false;
            return true;
        }

        internal void RecordFloorTurnCollapse() =>
            floorTurnLedger.RecordCollapse(FloorTurnLedgerKey(), TrapFloorFloorTurnLedger.CollapseHoles(host.trapFloorCollapseState));

        // ---------- AUTH-DICE ----------

        private readonly TrapFloorHostDice hostDice = new TrapFloorHostDice();

        /// <summary>
        /// Full: the dice a rule reads now. The two floor dice (a collapse, a Crane), and a d4 while the turn player's
        /// Blind direction waits for its roll. Read from this table only.
        /// </summary>
        internal bool IsRulesDie(TabletopObjectId dieId)
        {
            if (!AssistRules.Enforces(AssistRule.RulesDice) || host.trapFloorTemplate == null || host.matchState == null) return false;
            if (dieId == host.trapFloorTemplate.FloorfallXAxisDieId || dieId == host.trapFloorTemplate.FloorfallYAxisDieId) return true;
            return host.matchState.Dice.TryGetValue(dieId, out DieState die)
                && die.SideCount == 4
                && TryGetActiveBlindStatus(out TrapFloorBlindStatusState blind)
                && !blind.IsDirectionResolved;
        }

        /// <summary>
        /// Host, Full: a joined computer's die came to rest with a face a rule reads. The host draws the result itself
        /// and turns the die to show it; the command sent on (to everyone, the thrower too) carries the host's result.
        /// False: not a rules die, or the die cannot be turned to the host's face here (then nothing is replaced).
        /// </summary>
        internal bool TryHostRulesDie(CommitPhysicalObjectCommand commit, out CommitPhysicalObjectCommand rewritten)
        {
            rewritten = null;
            if (commit == null
                || !commit.SettledDieValue.HasValue
                || commit.State == null
                || commit.State.Mode != PhysicalObjectMode.Sleeping
                || !IsRulesDie(commit.ObjectId)
                || !host.matchState.Dice.TryGetValue(commit.ObjectId, out DieState die)
                || !host.Registry.TryGetDieView(commit.ObjectId, out DieView dieView))
            {
                return false;
            }

            // P8A (owner, 2026-11-13: "Dice will roll independently, but numbers will be collapsed, either if there's a
            // tile to be collapsed. If not, then the system will tell the player … roll again."): the face the die came to
            // rest on IS the result, on every computer. The host no longer draws its own number and turns the die to it;
            // a value beyond the floor or on a hole is answered by the floor's own rules ("… — ROLL AGAIN"). The roll is
            // still a rules result that Undo cannot take back in Full.
            if (commit.RecordMode == AuthoritativeActionRecordMode.Transaction) hostRolledSteps.Add(commit.Context.Id);
            return false;
        }

        // The host's random face for a rules die. In the Editor only, a scenario may queue the next face for a die (the
        // host-side RNG seam); the rules (re-roll beyond the floor, the Grand Exit's protection) still decide the result.
        private static int HostRandomFace(TabletopObjectId dieId, int sides)
        {
#if UNITY_EDITOR
            if (TrapFloorDevFixtures.TryTakeQueuedFace(dieId, sides, out int queued)) return queued;
#endif
            return System.Security.Cryptography.RandomNumberGenerator.GetInt32(1, sides + 1);
        }

        /// <summary>
        /// P7 Gate 1 (s153): a die a private guest threw came to rest at <paramref name="at"/> showing <paramref name="thrown"/>
        /// on its computer. On this table (the authority) it rests there; in Full a rules die (the floor dice, a Blind d4)
        /// shows the host's result (AUTH-DICE: decided once per die and turn, re-rolled only where the rules ask), and the
        /// step is a rules result (it cannot be undone in Full). Free and Reminders keep the face thrown.
        /// </summary>
        internal bool TryHostThrowDie(PlayerId sender, TabletopObjectId dieId, TabletopPose at, int thrown, out int value, out string refusal)
        {
            value = thrown;
            refusal = null;
            if (host.matchState == null || !host.matchState.Dice.TryGetValue(dieId, out DieState die) || !host.Registry.TryGetDieView(dieId, out DieView view)
                || view.PhysicalObject == null || host.physicalAuthority == null)
            {
                refusal = "That die cannot be thrown here.";
                return false;
            }

            if (thrown < 1 || thrown > die.SideCount) { refusal = "Not a face of that die."; return false; }
            TabletopObjectState state = host.matchState.GetObject(dieId);
            if (!host.physicalAuthority.Surfaces.TryResolveAuthoredLooseObject(at, sender, view.PhysicalObject.PhysicalCollider, state.IsUserLocked, out PhysicalObjectState placed))
            {
                refusal = "That place is not on the table.";
                return false;
            }

            bool rules = PlayAssist.Level == PlayAssistLevel.Full && host.trapFloorTemplate != null && IsRulesDie(dieId);
            // P8A (owner, 2026-11-13): the face thrown is the result here too (private sessions); the rules answer a value
            // beyond the floor or on a hole with "roll again".

            if (!view.TryGetValueRotation(value, at.RotationDegrees, out Quaternion shown)) { refusal = "That face cannot be shown."; return false; }
            CommitPhysicalObjectCommand commit = new CommitPhysicalObjectCommand(
                host.CreateCommandContext(sender),
                dieId,
                // At rest with the face shown (live finding: the resolver's place is Dynamic, and a die's face is only
                // accepted for a die at rest).
                // P7 PHYS-DEDUP (2026-11-08): on the table, not the resolver's 6 cm settling clearance above it (each
                // host-decided d6 fell those 6 cm after its throw: one more revision for every guest).
                view.PhysicalObject.RestingOnTable(placed.WithRotation(new PhysicalRotation(shown.x, shown.y, shown.z, shown.w))),
                state.PhysicalRevision,
                value,
                AuthoritativeActionRecordMode.Transaction);
            if (rules) hostRolledSteps.Add(commit.Context.Id);
            bool done = host.TableAuthority.Submit<CommitPhysicalObjectCommand, CommandResult>(commit).Succeeded;
            if (!done) { refusal = "The table refused the throw."; return false; }
            view.ApplyAcceptedState();
            // A real roll by that player (the floor's own wait for a roll counts rolls made on this computer only).
            view.PhysicalObject.CountAcceptedRemoteRoll();
            Debug.Log($"[Authority] Private die (d{die.SideCount}) thrown by another computer: {(rules ? $"the host's result is {value} (it showed {thrown})" : $"{value} as thrown")}.");
            return true;
        }

        // ---------- AUTH-MOVE ----------

        /// <summary>P7 (s159) scenario seam (Editor fixtures only call it): this turn's move counts again from where the pawn now stands.</summary>
        internal void ForgetMoveStartForScenario(TabletopObjectId pawnId, TrapFloorCoordinate stagedTile)
        {
            hostMoveRound = -1;
            moveTurnRound = -1;
            EnsureMoveTurn();
            // The landing scan and the turn's straight-line check both count from the staged tile, not the tile the
            // pawn stood on before setup (setup is not a move; it ran no rules and spent nothing).
            landingPawnTiles[pawnId] = stagedTile;
            moveStartTile = stagedTile;
            moveStartFromWaiting = false;
        }

        // A joined computer's pawn move, on the host, in Full only. True when it may run; else HostRefusal says why.
        private bool HostAllowsPawnMove(PlayerId sender, TabletopObjectId objectId, TableCoordinate? targetPosition)
        {
            if (!AssistRules.Enforces(AssistRule.PawnMoveRules)) return true; // Free / Reminders: tabletop freedom
            if (host.trapFloorTemplate == null || host.matchState == null || host.trapFloorTurnState == null) return true;
            if (!TryGetPawnOwner(objectId, out PlayerId owner, out TrapFloorPlayerSetupDefinition ownerSetup)) return true; // not a player's pawn
            if (IsFloorEnded()) return true; // nothing more is played on this floor

            TrapFloorTurnState turn = host.trapFloorTurnState;
            bool playerTurn = !turn.IsCurrentFloorFailed && turn.Phase == TrapFloorTurnPhase.PlayerTurn;
            if (!ReferenceEquals(hostMoveMatch, host.matchState))
            {
                // A table put back (Undo, a push, a new floor): where pawns rest is read again from the host's table.
                hostMoveMatch = host.matchState;
                hostRestTiles.Clear();
            }

            if (hostMoveRound != turn.CurrentRound || hostMovePlayer != turn.ActivePlayerId || hostMoveMatchId != host.matchState.Id.Value)
            {
                hostMoveMatchId = host.matchState.Id.Value;
                hostMoveRound = turn.CurrentRound;
                hostMovePlayer = turn.ActivePlayerId;
                hostMoveStart = null;
                hostMoveStartRevision = host.matchState.Revision;
                hostGuidedMoveDone = false;
                hostRestTiles.Clear();
                hostMoveFromWaiting = false;
                if (playerTurn && TryGetTrapFloorPlayerSetup(turn.ActivePlayerId, out TrapFloorPlayerSetupDefinition active))
                {
                    if (TryReadPawnTile(active.PawnId, out TrapFloorCoordinate activeTile)) hostMoveStart = activeTile;
                    else hostMoveFromWaiting = IsPawnWaiting(active);
                }
            }

            if (!hostRestTiles.TryGetValue(objectId, out TrapFloorCoordinate? current))
            {
                current = RestingTile(objectId);
                hostRestTiles[objectId] = current;
            }

            TrapFloorCoordinate? target = null;
            if (targetPosition.HasValue
                && host.trapFloorTemplate.TryGetFloorCoordinateAt(host.matchState, targetPosition.Value, out TrapFloorCoordinate targetTile))
            {
                target = targetTile;
            }

            bool owned = owner == sender;
            int allowance = owned && playerTurn && turn.ActivePlayerId == sender ? MoveAllowance(out _) : 0;
            TrapFloorBlindStatusState blind = null;
            bool blindActive = owned && playerTurn && turn.ActivePlayerId == sender && TryGetActiveBlindStatus(out blind);
            TrapFloorHostMoveFacts facts = new TrapFloorHostMoveFacts
            {
                FullRules = true, // only reached in Full (above)
                Sender = sender,
                PawnOwner = owner,
                PawnOwnerOut = turn.GetPlayerState(owner) == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound
                    || (host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsPlayerEscaped(owner)),
                PawnOwnerEscaped = host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsPlayerEscaped(owner),
                IsPlayerTurn = playerTurn,
                ActivePlayer = turn.ActivePlayerId,
                Current = current,
                TurnStart = owned && turn.ActivePlayerId == sender ? hostMoveStart : current,
                Entry = owned && turn.ActivePlayerId == sender && hostMoveFromWaiting && !hostMoveStart.HasValue
                    ? ownerSetup.StartingCorner
                    : (TrapFloorCoordinate?)null,
                Target = target,
                Columns = host.trapFloorTemplate.GridColumns,
                Rows = host.trapFloorTemplate.GridRows,
                Walkable = (x, y) => IsWalkableTile(x, y),
                Allowance = allowance,
                Stuck = owned && playerTurn && turn.ActivePlayerId == sender && TryGetActiveStickyStatus(out _),
                BlindUnrolled = blindActive && !blind.IsDirectionResolved,
                BlindDirection = blindActive && blind.IsDirectionResolved ? blind.MovementDirection : null,
                LitTiles = LitTilesFor(sender),
                GuidedMoveDone = hostGuidedMoveDone,
                RuleMoveExpected = RuleMoveExpected(sender, ownerSetup, current, target),
            };

            TrapFloorHostMoveVerdict verdict = TrapFloorHostMoveRules.Check(facts);
            if (verdict == TrapFloorHostMoveVerdict.Allowed)
            {
                if (target.HasValue && facts.LitTiles != null && facts.LitTiles.Contains(target.Value)) hostGuidedMoveDone = true;
                hostRestTiles[objectId] = target;
                return true;
            }

            hostRefusal = $"The host refused that move: {TrapFloorHostMoveRules.Describe(verdict, allowance)}";
            if (verdict == TrapFloorHostMoveVerdict.NotYourTurn && host.trapFloorTurnState != null) // TURN-CUE: whose turn it is
                hostRefusal += host.trapFloorTurnState.IsBuyPhase
                    ? " The Buy Phase is still on: everyone must press Done Buying first."
                    : $" It is {FormatPlayerName(host.trapFloorTurnState.ActivePlayerId)}'s turn.";
            Debug.Log($"[Authority] Pawn move refused (Full, {verdict}).");
            return false;
        }

        /// <summary>
        /// Owner decision 2026-11-14 ("of course, if someone is doing wrong in the game, host can correct it"): the host
        /// is the table's referee and may move another player's pawn in every assist level (drag or right-click Move).
        /// True when <paramref name="command"/> moves or holds a pawn another seated player owns. held: a new hold;
        /// placed: a Move or a placement that names its table pose (LayoutPose).
        /// </summary>
        internal bool TouchesOtherPlayersPawn(object command, PlayerId mover, out TabletopObjectId pawnId, out PlayerId owner,
            out bool held, out bool placed)
        {
            pawnId = default;
            owner = PlayerId.Empty;
            held = false;
            placed = false;
            if (host.trapFloorTemplate == null || host.matchState == null || mover.IsEmpty) return false;
            if (command is MoveObjectCommand move)
            {
                pawnId = move.ObjectId;
                placed = true;
            }
            else if (command is CommitPhysicalObjectCommand commit)
            {
                pawnId = commit.ObjectId;
                placed = commit.LayoutPose.HasValue;
                held = !placed && commit.State != null && commit.State.Mode == PhysicalObjectMode.Held;
            }
            else
            {
                return false;
            }

            return TryGetPawnOwner(pawnId, out owner, out _) && owner != mover;
        }

        /// <summary>Full: the pawn move rules are enforced, so a host correction is announced to every computer.</summary>
        internal bool PawnRulesEnforced => AssistRules.Enforces(AssistRule.PawnMoveRules);

        private bool TryGetPawnOwner(TabletopObjectId pawnId, out PlayerId owner, out TrapFloorPlayerSetupDefinition setup)
        {
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition player = host.trapFloorTemplate.Players[i];
                if (player.PawnId != pawnId) continue;
                if (host.matchState.Seats.TryGetValue(player.SeatId, out var seat) && !seat.OccupantPlayerId.IsEmpty)
                {
                    owner = seat.OccupantPlayerId;
                    setup = player;
                    return InTurnOrder(owner);
                }
            }

            owner = PlayerId.Empty;
            setup = null;
            return false;
        }

        // Where a pawn rests on the host's table: its physics place, or, while it is held in a hand, where it was placed.
        private TrapFloorCoordinate? RestingTile(TabletopObjectId pawnId)
        {
            if (!host.matchState.Pawns.TryGetValue(pawnId, out PawnState pawn)) return null;
            PhysicalObjectState physical = pawn.BaseState.PhysicalState;
            if (physical != null && physical.Mode == PhysicalObjectMode.Held)
            {
                return host.trapFloorTemplate.TryGetFloorCoordinateAt(host.matchState, pawn.BaseState.Pose.Position, out TrapFloorCoordinate placed)
                    ? placed
                    : (TrapFloorCoordinate?)null;
            }

            return TryReadPawnTile(pawnId, out TrapFloorCoordinate tile) ? tile : (TrapFloorCoordinate?)null;
        }

        private bool InTurnOrder(PlayerId player)
        {
            IReadOnlyList<PlayerId> order = host.trapFloorTurnState.PlayerOrder;
            for (int i = 0; i < order.Count; i++)
            {
                if (order[i] == player) return true;
            }

            return false;
        }

        // Dodge / Rush / Spring / Crane: the tiles lit for this player on the host's table, or null.
        private ICollection<TrapFloorCoordinate> LitTilesFor(PlayerId player)
        {
            TrapFloorAbilityResolutionState state = host.trapFloorAbilityResolutionState;
            if (state == null) return null;
            IReadOnlyList<TabletopObjectId> targets = null;
            if (state.ActiveRushAssistance != null && state.ActiveRushAssistance.PlayerId == player)
                targets = state.ActiveRushAssistance.TargetFloorCardIds;
            else if (state.ActiveDodgeAssistance != null && state.ActiveDodgeAssistance.PlayerId == player)
                targets = state.ActiveDodgeAssistance.TargetFloorCardIds;
            if (targets == null || targets.Count == 0) return null;
            HashSet<TrapFloorCoordinate> tiles = new HashSet<TrapFloorCoordinate>();
            for (int i = 0; i < targets.Count; i++)
            {
                if (host.trapFloorTemplate.TryGetFloorCoordinate(targets[i], out TrapFloorCoordinate tile)) tiles.Add(tile);
            }

            return tiles;
        }

        // The rules move the pawn on their own this turn: a Spring or Crane the player revealed this turn (its target
        // comes from the Trap and the dice), or the way back to the move origin after a Key or a prize was taken.
        private bool RuleMoveExpected(PlayerId sender, TrapFloorPlayerSetupDefinition setup, TrapFloorCoordinate? current, TrapFloorCoordinate? target)
        {
            TrapFloorAbilityResolutionState state = host.trapFloorAbilityResolutionState;
            if (state != null)
            {
                IReadOnlyList<TrapFloorTrapResolutionRecord> traps = state.TrapRecords;
                for (int i = 0; i < traps.Count; i++)
                {
                    TrapFloorTrapResolutionRecord trap = traps[i];
                    if (trap.AffectedPlayerId == sender && trap.Content.IsLaunchTrap && trap.RevealedRevision > hostMoveStartRevision)
                        return true;
                }
            }

            // The way back after a Key or prize: one step back (after a turning move, either tile it may have crossed:
            // the player picks), or to where the move began (rules v1.151126).
            if (setup == null || !target.HasValue || !current.HasValue || !IsPickupReturnTarget(sender, current.Value, target.Value)) return false;
            if (!host.trapFloorTemplate.TryGetFloorCardId(current.Value, out TabletopObjectId onId)) return false;
            bool keyTaken = host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.HasPlayerClaimedKey(onId, sender);
            bool prizeTaken = host.trapFloorCollapseState != null
                && host.trapFloorCollapseState.TryGetCollapsedFloor(onId, out TrapFloorCollapsedFloorState taken)
                && taken.IsTakenPrize;
            return keyTaken || prizeTaken;
        }

        // The resting place a physics commit names, as a table position (null: none).
        private TableCoordinate? CommitTablePosition(CommitPhysicalObjectCommand commit)
        {
            if (commit.State == null || host.coordinateConverter == null) return null;
            return host.coordinateConverter.ToTableCoordinate(
                new Vector3(commit.State.Position.X, commit.State.Position.Y, commit.State.Position.Z));
        }

        // Called by HostAllowsCommand for moves (MoveObject, and physics releases and resting places; not a pawn held in the hand).
        private bool HostAllowsMoveCommand(object command, PlayerId sender)
        {
            if (command is MoveObjectCommand move)
                return HostAllowsPawnMove(sender, move.ObjectId, move.TargetPose.Position);
            // A pawn held in the hand is not placed anywhere yet; its release and its resting place are checked.
            if (command is CommitPhysicalObjectCommand commit && (commit.State == null || commit.State.Mode != PhysicalObjectMode.Held))
            {
                if (!LayoutPoseAgrees(commit)) return false;
                return HostAllowsPawnMove(sender, commit.ObjectId, CommitTablePosition(commit));
            }

            return true;
        }

        // P8A STAGE-A PHY-3: one canonical destination. A game placement's table pose (LayoutPose) must name the same
        // floor tile as its resting place, so a pawn can never rest on one tile while the table's pose says another.
        private bool LayoutPoseAgrees(CommitPhysicalObjectCommand commit)
        {
            if (!commit.LayoutPose.HasValue || host.trapFloorTemplate == null || host.matchState == null) return true;
            if (!TryGetPawnOwner(commit.ObjectId, out _, out _)) return true; // only a player's pawn is read by tile
            TableCoordinate? resting = CommitTablePosition(commit);
            if (!resting.HasValue) return true; // no converter here: the move rules decide alone
            TrapFloorCoordinate? layoutTile = host.trapFloorTemplate.TryGetFloorCoordinateAt(
                host.matchState, commit.LayoutPose.Value.Position, out TrapFloorCoordinate a) ? a : (TrapFloorCoordinate?)null;
            TrapFloorCoordinate? restingTile = host.trapFloorTemplate.TryGetFloorCoordinateAt(
                host.matchState, resting.Value, out TrapFloorCoordinate b) ? b : (TrapFloorCoordinate?)null;
            if (layoutTile == restingTile) return true;
            hostRefusal = "The host refused that: the pawn's resting place and its tile disagree.";
            Debug.Log("[Authority] Pawn placement refused: its resting place and its table pose name different tiles (PHY-3).");
            return false;
        }

        // ---------- HOST-FORCE (owner, 2026-11-26): No soft-locks: timeouts, host force/skip, checkpoints ----------
        // The host (offline: anyone) can get a stuck table moving: skip the turn of a seat that plays elsewhere (a guest who
        // left or hangs), finish buying for a seat that has not pressed Done Buying, and force the floor turn (throw the
        // floor dice, collapse the marked tile, or end it for an operator who plays elsewhere). Each entry asks nothing,
        // logs one "[Phase] Host forced: ..." line (names of seats only, nothing hidden), shows a notice on every computer,
        // and runs through the same code the player's own button uses. A joined computer never sees these entries and has
        // no message to ask for them; OnlinePlayPresenter.RunHostForced is false unless this computer hosts.

        // Offline, or the host of a normal shared room (a private development session keeps its own pipeline).
        private bool HostMayForce => !host.IsOnlineTable || (host.HasOnline && host.Online.IsHosting && !host.Online.IsPrivateHost);

        internal List<PopupActionOption> BuildTrapFloorTurnActions()
        {
            List<PopupActionOption> actions = BuildTrapFloorTurnActionsCore();
            AddHostForceActions(actions);
            return actions;
        }

        // Menu build time only (not per frame).
        private void AddHostForceActions(List<PopupActionOption> actions)
        {
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (turn == null || host.matchState == null || !HostMayForce || turn.IsCurrentFloorFailed
                || (host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsWon))
            {
                return;
            }

            if (turn.Phase == TrapFloorTurnPhase.PlayerTurn)
            {
                PlayerId seat = turn.ActivePlayerId;
                if (!seat.IsEmpty && !host.IsPlayerOnThisComputer(seat)) // a seat that plays here ends its own turn with End Turn
                    actions.Add(new PopupActionOption($"Skip {FormatPlayerName(seat)}'s turn", true, () => HostForceSkipTurn(seat)));
            }
            else if (turn.IsBuyPhase)
            {
                PlayerId buyerHere = BuyerId; // this one has the plain Done Buying entry
                for (int i = 0; i < turn.PlayerOrder.Count; i++)
                {
                    PlayerId seat = turn.PlayerOrder[i];
                    if (seat == buyerHere || !turn.IsBuyingPlayer(seat)) continue;
                    actions.Add(new PopupActionOption($"Finish buying for {FormatPlayerName(seat)}", true, () => HostForceFinishBuying(seat)));
                }
            }
            else if (turn.Phase == TrapFloorTurnPhase.FloorTurn)
            {
                PlayerId operatorSeat = turn.FloorOperatorPlayerId;
                bool markedTile = !collapsePreviewId.IsEmpty && host.physicalFloorCollapsePending;
                bool diceOwed = !markedTile && FloorTurnCollapseOwed(anyLevel: true);
                if (markedTile) actions.Add(new PopupActionOption("Force the floor turn (collapse the marked tile)", true, HostForceFloorTurn));
                else if (diceOwed) actions.Add(new PopupActionOption("Force the floor turn (throw the floor dice)", true, HostForceFloorTurn));
                else if (!operatorSeat.IsEmpty && !host.IsPlayerOnThisComputer(operatorSeat))
                    actions.Add(new PopupActionOption($"Force the floor turn (end it for {FormatPlayerName(operatorSeat)})", true, HostForceFloorTurn));
            }
        }

        // R4 fix 2: true only while the host of a shared table runs a forced step for a seat (HostForceRun).
        private bool hostForcedStep;

        // Runs one forced step as the seat (the host acts for it as for a joined computer's End Turn), then tells everyone.
        // The notice and the log line say what the host did; a step the game refused says why instead.
        private void HostForceRun(PlayerId seat, string logLine, string notice, Action step)
        {
            TrapFloorTurnState before = host.trapFloorTurnState;
            string key = HostForceTurnKey(before);
            Debug.Log($"[Phase] Host forced: {logLine}.");
            lastFloorTurnRefusal = null;
            if (host.IsOnlineTable)
            {
                bool ran;
                hostForcedStep = true; // R4 fix 2: Reminders does not ask the host to press again for a forced step
                try
                {
                    ran = host.Online.RunHostForced(seat, step);
                }
                finally
                {
                    hostForcedStep = false;
                }

                if (!ran) { host.ShowMessage("Only the host can do that."); return; }
            }
            else
            {
                step();
            }

            if (HostForceTurnKey(host.trapFloorTurnState) == key)
            {
                host.ShowMessage(lastFloorTurnRefusal ?? "The host could not force that yet: a step is still waiting (see the table).");
                return;
            }

            AnnounceHostForced(notice);
        }

        private static string HostForceTurnKey(TrapFloorTurnState turn) => turn == null
            ? string.Empty
            : $"{turn.CurrentRound}|{turn.Phase}|{turn.ActivePlayerId.Value}|{turn.FloorOperatorPlayerId.Value}|{turn.IsCurrentFloorFailed}|{turn.IsBuyPhase}";

        private void AnnounceHostForced(string notice)
        {
            if (host.IsOnlineTable) host.Online.AnnounceHostForced(notice);
            else host.ShowNotice(notice);
        }

        // (a) End the turn of the seat whose turn it is, as if it pressed End Turn (a waiting Trap is applied or stopped by
        // the same rules; an unfinished payment is dropped), through AdvanceTrapFloorTurn.
        private void HostForceSkipTurn(PlayerId seat)
        {
            host.ContextMenus.CloseContextMenu();
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (!HostMayForce) { host.ShowMessage("Only the host can skip a turn."); return; }
            if (turn == null || turn.IsCurrentFloorFailed || turn.Phase != TrapFloorTurnPhase.PlayerTurn || turn.ActivePlayerId != seat) return; // the turn moved on
            string name = FormatPlayerName(seat);
            HostForceRun(seat, $"skipped the turn of {name} (round {turn.CurrentRound})", $"The host skipped {name}'s turn.", () => AdvanceTrapFloorTurn(false));
        }

        // (b) Mark a seat that has not pressed Done Buying as done: the same command its own Done Buying sends. What is left of
        // its draw goes back into the Ability deck when the next turn ends (END-TURN-RETURN finds a draw lying out).
        private void HostForceFinishBuying(PlayerId seat)
        {
            host.ContextMenus.CloseContextMenu();
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (!HostMayForce) { host.ShowMessage("Only the host can finish buying for a player."); return; }
            if (turn == null || !turn.IsBuyingPlayer(seat)) return; // it finished meanwhile
            if (AvatarChoicePending())
            {
                host.ShowMessage("Avatars are still being chosen: the Buy Phase starts once every player has chosen (or pressed Later).");
                return;
            }

            string name = FormatPlayerName(seat);
            TrapFloorTurnAdvanceResult result = default;
            Action step = () =>
            {
                host.SessionService.BeginUndoBatch();
                try
                {
                    result = host.TableAuthority.Submit<TrapFloorFinishBuyingCommand, TrapFloorTurnAdvanceResult>(
                        new TrapFloorFinishBuyingCommand(host.CreateCommandContext(seat)));
                }
                finally
                {
                    host.SessionService.EndUndoBatch();
                }
            };
            Debug.Log($"[Phase] Host forced: finished buying for {name} (round {turn.CurrentRound}).");
            if (host.IsOnlineTable)
            {
                if (!host.Online.RunHostForced(seat, step)) { host.ShowMessage("Only the host can do that."); return; }
            }
            else
            {
                step();
            }

            if (!result.Succeeded)
            {
                host.ShowMessage($"Finish buying for {name} was refused: {result.Error}.");
                RefreshTrapFloorStatusUi();
                return;
            }

            AnnounceHostForced($"The host finished buying for {name}.");
            ShowBuyPhaseProgress(seat);
            RefreshTrapFloorStatusUi();
        }

        // (c) The floor turn waits on the floor dice, on a marked tile's Collapse, or on an operator who plays elsewhere.
        // One press does the next thing that is missing: confirm the marked tile, else throw both floor dice (the game
        // watches them and marks the tile; press again to collapse it), else end the floor turn for its operator.
        private void HostForceFloorTurn()
        {
            host.ContextMenus.CloseContextMenu();
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (!HostMayForce) { host.ShowMessage("Only the host can force the floor turn."); return; }
            if (turn == null || turn.IsCurrentFloorFailed || turn.Phase != TrapFloorTurnPhase.FloorTurn) return; // it moved on
            if (!collapsePreviewId.IsEmpty && host.physicalFloorCollapsePending)
            {
                Debug.Log($"[Phase] Host forced: collapsed the marked tile (round {turn.CurrentRound}).");
                ConfirmFloorCollapse(); // the Collapse button's own handler
                AnnounceHostForced("The host collapsed the marked tile.");
                if (FloorTurnCollapseOwed(anyLevel: true)) return; // a die beyond the floor or on a hole: the dice are owed again
                turn = host.trapFloorTurnState;
                if (turn == null || turn.IsCurrentFloorFailed || turn.Phase != TrapFloorTurnPhase.FloorTurn) return;
            }
            else if (FloorTurnCollapseOwed(anyLevel: true))
            {
                if (!collapseWatching && !host.physicalFloorCollapsePending)
                {
                    host.ShowMessage("The floor is not waiting for its dice yet: try again in a moment.");
                    return;
                }

                if (!TryGetOfficialFloorfallDieViews(out DieView xDie, out _) || xDie.PhysicalObject == null || !xDie.PhysicalObject.Roll())
                {
                    host.ShowMessage("The floor dice cannot be thrown right now: wait for them to come to rest.");
                    return;
                }

                host.RollFloorDiePartner(xDie.ObjectId); // the other floor die goes with it (COLLAPSE-ROLL)
                Debug.Log($"[Phase] Host forced: threw the floor dice (round {turn.CurrentRound}).");
                AnnounceHostForced("The host threw the floor dice.");
                return;
            }

            PlayerId operatorSeat = turn.FloorOperatorPlayerId;
            if (operatorSeat.IsEmpty) return;
            HostForceRun(operatorSeat, $"ended the floor turn (round {turn.CurrentRound})", "The host ended the floor turn.", () => AdvanceTrapFloorTurn(false));
        }
    }
}
