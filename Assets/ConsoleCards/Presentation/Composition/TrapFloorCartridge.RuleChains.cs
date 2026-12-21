using System;
using System.Collections.Generic;
using ConsoleCards.Application.Results;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Games.TrapFloor;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.Views;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// R2/R3 (doc 78, "rule chains on the host"). A rule chain is a rule that takes several steps: a Crane (ask for the
    /// roll, read it, launch, move the pawn, land it), a Spring (launch, move, land), a Trap's owed move, the floor
    /// collapse roll, the Blind d4 roll. These used to run on the acting player's computer and keep their progress in
    /// fields of that screen; online, when that computer lagged, was resynchronised or was a guest whose follow-ups the
    /// host dropped, the chain stopped half-way.
    /// <list type="bullet">
    /// <item>What a chain waits for is rules state now (TrapFloorPendingRolls.cs): it is sent, hashed, snapshotted and
    /// restored by Undo with the rest of the rules.</item>
    /// <item>Only the computer that holds the rules advances a chain (<see cref="TabletopComposition.IsRulesAuthority"/>:
    /// offline and hot-seat this computer, online the host). For a seat that plays on a joined computer the host acts in
    /// that player's name (<see cref="TabletopComposition.RunAsRulesAuthorityFor"/>), or, for the reaction to that
    /// player's own command, inside its replay (ReplicatedTableAuthority.RunFollowUps), so the command and what follows
    /// go to everyone in one order.</item>
    /// <item>A joined computer draws what the rules state says, throws its own dice and sends its player's own actions.</item>
    /// </list>
    /// What is in this file is event-time, plus a few field checks and dictionary lookups per frame while a chain waits.
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        // ---------- which resting dice are a player's roll ----------

        // The accepted table tells that a die lies still with a newer state than the ask (its physical revision), but
        // not whether a player threw it or it only settled again after a knock (MP-2: "collapsing floor is happening
        // automatically"). That is in the accepted command itself: a rest committed as a player's action. Every computer
        // notes it from the commands it runs or replays, by die id and physical revision (never by a view or a body), so
        // a rebuilt table keeps it. Only the computer that holds the rules acts on it.
        // A die has an entry only while the last command accepted for it was such a rest; the entry counts only while the
        // die's physical revision is still that rest's (a table put back by Undo, or replaced, is not that roll). Each
        // noted roll has its own number, so a read tried for one roll is not tried again for it and is for the next.
        private readonly Dictionary<TabletopObjectId, long> playerRollRests = new Dictionary<TabletopObjectId, long>(4);
        private readonly Dictionary<TabletopObjectId, long> playerRollNumbers = new Dictionary<TabletopObjectId, long>(4);
        private long playerRollCount;
        private Guid playerRollMatch;

        private void OnRuleChainCommit(CommitPhysicalObjectCommand command, CommandResult result)
        {
            if (command == null || command.State == null || host.matchState == null || host.trapFloorTemplate == null) return;
            if (host.matchState.Dice.TryGetValue(command.ObjectId, out DieState die))
            {
                if (playerRollMatch != host.matchState.Id.Value)
                {
                    playerRollRests.Clear();
                    playerRollNumbers.Clear();
                    playerRollMatch = host.matchState.Id.Value;
                }

                bool rest = command.State.Mode == PhysicalObjectMode.Sleeping || command.State.Mode == PhysicalObjectMode.SleepingUnresolved;
                if (!rest || command.RecordMode == AuthoritativeActionRecordMode.None)
                {
                    playerRollRests.Remove(command.ObjectId); // moving again, or settled on its own: not a roll at rest
                    return;
                }

                playerRollRests[command.ObjectId] = die.BaseState.PhysicalRevision;
                playerRollNumbers[command.ObjectId] = ++playerRollCount;
                if (command.State.Mode == PhysicalObjectMode.SleepingUnresolved) AnnounceCockedRulesDie(command.ObjectId, command.Context.RequestedByPlayerId);
                return;
            }

            NoteForcedMoveArrived(command);
        }

        // True when the die's accepted state, as it lies now, is the rest of a player's roll.
        private bool IsPlayerRollRest(DieState die) =>
            die != null && host.matchState != null
            && playerRollMatch == host.matchState.Id.Value
            && playerRollRests.TryGetValue(die.BaseState.Id, out long revision)
            && revision == die.BaseState.PhysicalRevision;

        // Which noted roll the die's rest is (meaningful only while IsPlayerRollRest).
        private long PlayerRollNumber(DieState die) =>
            die != null && playerRollNumbers.TryGetValue(die.BaseState.Id, out long number) ? number : 0;

        // DICE-2: a cocked die a rule waits for is said on the thrower's own screen (the rule keeps waiting: it reads a
        // die only at rest on a face).
        private void AnnounceCockedRulesDie(TabletopObjectId dieId, PlayerId thrower)
        {
            if (UsesLegacyRuleChains) return; // a private development session says it itself, as before
            if (!host.ViewSync.Ready || host.Replicated.Replaying || !host.PlaysOnThisScreen(thrower)) return;
            bool floorDie = dieId == host.trapFloorTemplate.FloorfallXAxisDieId || dieId == host.trapFloorTemplate.FloorfallYAxisDieId;
            if (floorDie && (IsCraneRollAsked || WaitsForFloorDiceRoll))
            {
                host.FeedbackLine(
                    $"The {(dieId == host.trapFloorTemplate.FloorfallXAxisDieId ? "column" : "row")} die is cocked: roll it again.",
                    FeedbackSeverity.Warning);
            }
            else if (!floorDie && host.physicalBlindDirectionPending && host.physicalBlindDirectionDieId == dieId)
            {
                host.FeedbackLine("The d4 is cocked: roll it again.", FeedbackSeverity.Warning);
            }
        }

        // SMOOTH-1 (owner, 2026-10-31): a result waits a moment after the dice come to rest, so the player sees the faces
        // before the floor answers. Keyed by the dice's physical revisions: a new rest starts the moment again.
        private long floorDicePauseX = -1;
        private long floorDicePauseY = -1;
        private float floorDicePauseSince = -1f;

        private bool FloorDiceReadPauseOver(long xRevision, long yRevision)
        {
            if (floorDicePauseSince < 0f || floorDicePauseX != xRevision || floorDicePauseY != yRevision)
            {
                floorDicePauseX = xRevision;
                floorDicePauseY = yRevision;
                floorDicePauseSince = Time.unscaledTime;
                return false;
            }

            return Time.unscaledTime - floorDicePauseSince >= DiceResultPauseSeconds;
        }

        // ---------- Spring / Crane: the forced move and its landing ----------

        // A Spring or Crane was launched on this table. On the host, for a joined computer's own Apply (its command being
        // replayed): Full's forced move and landing are made here, as follow-ups sent to everyone after that command.
        // On a joined computer, for a launch the host made in this screen's player's name: what it did is said here.
        private void OnTrapLaunched(TrapFloorLaunchTrapCommand command, TrapFloorLaunchResult result)
        {
            if (!result.Succeeded || !host.ViewSync.Ready || host.trapFloorTemplate == null) return;
            PlayerId player = command.Context.RequestedByPlayerId;
            if (result.IsEliminated && result.TargetOnGrid) ShowLaunchHoleTarget(player, result); // CRANEARROW: every computer
            if (UsesLegacyRuleChains) return;
            bool moves = !result.IsEliminated && result.SavedByCardId.IsEmpty
                && !result.TargetFloorCardId.IsEmpty && result.TargetFloorCardId != command.FloorCardId;
            if (host.IsOnlineTable && host.IsRulesAuthority && host.Replicated.InHostReplay)
            {
                if (moves && PlayAssist.Level == PlayAssistLevel.Full) RunForcedMoveAsFollowUp(player, command.FloorCardId, result);
                return;
            }

            if (!ReplayedFromElsewhere || !host.PlaysOnThisScreen(player)) return; // R4: this screen's own Apply says it itself
            string trapName = LaunchTrapName(command.FloorCardId);
            if (result.IsEliminated) return; // NOTICE-REMOTE says it on every computer
            if (!result.SavedByCardId.IsEmpty)
            {
                AnnounceFallSaved(player, result.SavedByCardId, $"{trapName} would drop them onto a hole");
                return;
            }

            host.FeedbackLine(
                !moves
                    ? $"{trapName} — the dice point at the tile you stand on ({result.TargetX},{result.TargetY}): your pawn stays."
                    : PlayAssist.Level == PlayAssistLevel.Full
                    ? $"{trapName} — your pawn is sent to the lit tile ({result.TargetX},{result.TargetY})."
                    : $"{trapName} — move your pawn to the lit tile ({result.TargetX},{result.TargetY}). A face-down tile there flips when you land.",
                FeedbackSeverity.Info);
        }

        // CRANEARROW: a launch onto a hole eliminates at once, so no lit tile or arrow was ever begun (it is begun only for
        // a tile to move to). Show the arrow from the pawn to the hole's cell, as for any other drop, on every computer
        // (this runs for each accepted launch: offline, the host, and a joined computer's replay).
        private void ShowLaunchHoleTarget(PlayerId player, TrapFloorLaunchResult result)
        {
            if (host.coordinateConverter == null
                || !host.EnsureBoardFeedback()
                || !TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !host.trapFloorTemplate.TryGetCellPosition(
                    host.matchState, new TrapFloorCoordinate(result.TargetX, result.TargetY), out TableCoordinate cell))
            {
                return;
            }

            Vector3 from = Vector3.zero;
            bool pawnFound = false;
            for (int i = 0; i < host.Registry.pawnViews.Count && !pawnFound; i++)
            {
                PawnView pawnView = host.Registry.pawnViews[i];
                if (pawnView != null && pawnView.IsBound && pawnView.ObjectId == setup.PawnId)
                {
                    from = pawnView.transform.position;
                    pawnFound = true;
                }
            }

            if (!pawnFound) return;
            Vector3 at = host.coordinateConverter.ToWorldPosition(cell);
            at.y = from.y; // the pawn stands on the tiles' surface
            host.ShowCraneHoleTarget(from, at, host.FeedbackColour(player));
        }

        private string LaunchTrapName(TabletopObjectId trapId) =>
            host.trapFloorTemplate.TryGetFloorCardState(host.matchState, trapId, out TrapFloorFloorCardState tile)
                && tile.Content.TrapEffect == TrapFloorTrapEffectCategory.SpringLaunch
                    ? "SPRING"
                    : "CRANE";

        // Event-time: the host's follow-ups to a joined computer's launch (the pawn move, the end of the guidance, the
        // landing reveal), inside that command's replay.
        private void RunForcedMoveAsFollowUp(PlayerId player, TabletopObjectId trapId, TrapFloorLaunchResult result)
        {
            string trapName = LaunchTrapName(trapId);
            host.Replicated.RunFollowUps(() =>
            {
                if (!RunForcedMove(player, result.TargetFloorCardId, trapName, result.TargetX, result.TargetY))
                    Debug.LogWarning($"[Crane] The host could not make {trapName}'s forced move for a joined player; they move the pawn to the lit tile by hand.");
            });
        }

        // The host made a Trap's forced move for a joined computer's player: the host's own record of that player's
        // moves this turn counts it as the guided move it is (HostAllowsPawnMove counts from where the pawn now rests).
        private void NoteHostForcedMove(PlayerId player, TrapFloorCoordinate tile)
        {
            if (!host.IsOnlineTable || host.trapFloorTurnState == null || host.matchState == null
                || host.PlaysOnThisScreen(player)
                || !TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup))
            {
                return;
            }

            if (hostMoveRound != host.trapFloorTurnState.CurrentRound
                || hostMovePlayer != player
                || hostMoveMatchId != host.matchState.Id.Value
                || !ReferenceEquals(hostMoveMatch, host.matchState))
            {
                return; // not counting this turn yet: the first move checked reads the table as it then is
            }

            hostRestTiles[setup.PawnId] = tile;
            hostGuidedMoveDone = true;
        }

        // A joined computer: the host moved this screen's turn player's pawn to the tile their Trap sends it to. This
        // screen's own count of the turn's move takes it as the rule's move it is (R4), from where the pawn now stands.
        private void NoteForcedMoveArrived(CommitPhysicalObjectCommand command)
        {
            if (!command.LayoutPose.HasValue
                || !host.Replicated.Replaying
                || host.trapFloorAbilityResolutionState == null
                || host.trapFloorTurnState == null
                || !host.matchState.Pawns.ContainsKey(command.ObjectId)
                || !TryGetPawnOwner(command.ObjectId, out PlayerId owner, out _)
                || owner != host.trapFloorTurnState.ActivePlayerId
                || !host.PlaysOnThisScreen(owner)
                || !host.trapFloorAbilityResolutionState.TryGetOwedMove(owner, out TrapFloorTrapResolutionRecord owed)
                || owed.LaunchTargetFloorCardId.IsEmpty
                || !host.trapFloorTemplate.TryGetFloorCoordinate(owed.LaunchTargetFloorCardId, out TrapFloorCoordinate targetCell)
                || !host.trapFloorTemplate.TryGetFloorCoordinateAt(host.matchState, command.LayoutPose.Value.Position, out TrapFloorCoordinate placedCell)
                || !placedCell.Equals(targetCell))
            {
                return;
            }

            EnsureMoveTurn();
            guidedMoveThisTurn = true;
            landingPawnTiles[command.ObjectId] = targetCell;
        }

        // ---------- a Trap's owed move made by hand ----------

        private long owedMoveTriedRevision = -1;

        // The host, for a turn player on a joined computer: their pawn rests on the tile their Spring or Crane sends it
        // to (they moved it there by hand, or a forced move could not be made), so that move is made: the guidance ends
        // and the occurrence is done, through the table's own command. (For this computer's own players the landing
        // check does it, as before: CheckGuidedMove.) Level-triggered from the accepted table, so nothing is lost when
        // the player's computer lags or is resynchronised.
        private void CompleteRemoteOwedMoveIfReached()
        {
            if (!host.IsOnlineTable || !host.IsRulesAuthority
                || host.matchState == null || host.trapFloorTurnState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn)
            {
                return;
            }

            PlayerId player = host.trapFloorTurnState.ActivePlayerId;
            if (player.IsEmpty || host.IsPlayerOnThisComputer(player)
                || owedMoveTriedRevision == host.matchState.Revision
                || !TryGetPendingLaunchTarget(player, out TabletopObjectId target)
                || !TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !host.matchState.Pawns.TryGetValue(setup.PawnId, out PawnState pawn)
                || (pawn.BaseState.PhysicalState != null && pawn.BaseState.PhysicalState.Mode != PhysicalObjectMode.Sleeping)
                || !HostSeesPawnOnTile(player, target))
            {
                return;
            }

            owedMoveTriedRevision = host.matchState.Revision; // once per table state: a refusal is not tried every frame
            CompleteOwedMoveFor(player);
        }

        private void CompleteOwedMoveFor(PlayerId player)
        {
            host.RunAsRulesAuthorityFor(player, () =>
            {
                TrapFloorEffectResult cleared = host.TableAuthority.Submit<TrapFloorClearGuidanceCommand, TrapFloorEffectResult>(
                    new TrapFloorClearGuidanceCommand(host.CreateCommandContext(player)));
                if (cleared.Succeeded) host.abilityTargetPresenter?.ClearCurrent();
                else Debug.Log($"[Crane] The owed move of a joined player was not marked done yet ({cleared.Error}).");
                RefreshMovementAssistancePresentation();
                RefreshTrapFloorStatusUi();
                owedMoveTriedRevision = host.matchState != null ? host.matchState.Revision : -1;
            });
        }

        // ---------- the floor collapse roll ----------

        // The dice's physical revisions when the floor turn began to watch them (the host's own start of the watch: the
        // collapse has not begun, so there is no rules state for it yet; a throw from now on begins it).
        private long collapseWatchX = -1;
        private long collapseWatchY = -1;

        private void NoteCollapseWatchStart()
        {
            collapseWatchX = FloorDieRevision(host.trapFloorTemplate.FloorfallXAxisDieId);
            collapseWatchY = FloorDieRevision(host.trapFloorTemplate.FloorfallYAxisDieId);
        }

        // The floor turn's watch (the computer that holds the rules only): both floor dice lie still after a player's
        // throw made since the watch began. thrower: who threw (the column die's player).
        private bool CollapseWatchRollMade(out PlayerId thrower)
        {
            thrower = PlayerId.Empty;
            if (!TryGetFloorDice(out DieState x, out DieState y)) return false;
            // The table was put back (Undo, a whole table) to before the watch began: the watch counts from the dice as
            // they lie now.
            if (x.BaseState.PhysicalRevision < collapseWatchX || y.BaseState.PhysicalRevision < collapseWatchY) NoteCollapseWatchStart();
            if (!TrapFloorPendingRollRules.RolledSince(x, collapseWatchX)
                || !TrapFloorPendingRollRules.RolledSince(y, collapseWatchY)
                || !IsPlayerRollRest(x)
                || !IsPlayerRollRest(y)
                || !FloorDiceReadPauseOver(x.BaseState.PhysicalRevision, y.BaseState.PhysicalRevision))
            {
                return false;
            }

            thrower = x.BaseState.PhysicalState != null ? x.BaseState.PhysicalState.ControllingPlayerId : PlayerId.Empty;
            return true;
        }

        // A collapse that waits for its roll (rules state): the roll asked for it lies on the table. Read on the computer
        // of the collapse's actor (they confirm the tile) from the accepted dice: each die asked for lies still with a
        // state newer than the ask, and that state is the rest of a player's roll (MP-2: a die that was only knocked and
        // settled again is not a roll), on every computer alike (review W3).
        private bool CollapseRollMadeByAPlayer(out DieState x, out DieState y)
        {
            TrapFloorCollapseState collapse = host.trapFloorCollapseState;
            x = y = null;
            return collapse != null
                && TryGetFloorDice(out x, out y)
                && TrapFloorPendingRollRules.IsCollapseRollMade(collapse, x, y)
                && (collapse.PendingXAxisRevision < 0 || IsPlayerRollRest(x))
                && (collapse.PendingYAxisRevision < 0 || IsPlayerRollRest(y));
        }

        private bool CollapseRollLiesStill() =>
            CollapseRollMadeByAPlayer(out DieState x, out DieState y)
            && FloorDiceReadPauseOver(x.BaseState.PhysicalRevision, y.BaseState.PhysicalRevision);

        // BLINDUI (owner, 2026-12-21: rolled twice on A, then on B, and the Collapse popup came up on A): online, the
        // popup of a waiting collapse is on the computer whose player threw the roll it reads (the rules let that player
        // press Collapse, TrapFloorCollapseUseCase), so a roll again by another player moves it there. Before that roll,
        // and offline / hot-seat / a private session, it stays with the collapse's actor as before. Every computer gives
        // the same answer (accepted dice and rules state). Per frame: a few dictionary lookups, no allocation.
        private PlayerId CollapsePopupActor()
        {
            PlayerId actor = host.physicalFloorCollapseActor;
            if (!host.IsOnlineTable || UsesLegacyRuleChains || !CollapseRollMadeByAPlayer(out DieState x, out DieState y)) return actor;
            PlayerId thrower = TrapFloorPendingRollRules.CollapseRollThrower(host.trapFloorCollapseState, x, y);
            return !thrower.IsEmpty && IsTurnParticipant(thrower) ? thrower : actor;
        }

        // End Floor Turn waits for a rolled tile's Collapse only while that button is really there (review W3).
        // On the screen of the collapse's actor: this screen's own popup, exactly as before. On another computer (the
        // host ending the floor turn while a joined player is the actor): what that player's screen shows is worked out
        // the way that screen does it (the asked roll, made by a player, points at a tile still on the floor).
        private bool CollapseTileWaitsForItsButton(out TrapFloorCoordinate tile)
        {
            tile = default;
            TrapFloorCollapseState collapse = host.trapFloorCollapseState;
            if (collapse == null || !collapse.IsCollapsePending || host.PlaysOnThisScreen(CollapsePopupActor()) // BLINDUI
                || UsesLegacyRuleChains)
            {
                if (collapsePreviewId.IsEmpty || !host.physicalFloorCollapsePending) return false;
                tile = collapsePreviewTile;
                return true;
            }

            return host.matchState != null && host.trapFloorTemplate != null
                && CollapseRollMadeByAPlayer(out _, out _)
                && TryPreviewCollapseTarget(out _, out tile);
        }

        // Online: this screen's wait for a collapse's roll follows the rules state (a collapse the host began for a throw
        // made here, or one begun on another computer), whatever else is in progress.
        private void MirrorCollapsePendingFromRules()
        {
            TrapFloorCollapseState collapse = host.trapFloorCollapseState;
            if (collapse == null || !collapse.IsCollapsePending) return;
            if (host.physicalFloorCollapsePending && host.physicalFloorCollapseActor == collapse.PendingActorPlayerId) return;
            bool newlyPending = !host.physicalFloorCollapsePending;
            host.physicalFloorCollapsePending = true;
            host.physicalFloorCollapseActor = collapse.PendingActorPlayerId;
            collapseWatching = false;
            if (newlyPending) ResetCollapsePreview();
            RefreshTrapFloorStatusUi();
        }

        // After a throw the floor turn watched (the host for every seat): the collapse begins in the thrower's name when
        // they play on a joined computer (their screen then shows the tile and its Collapse button), else as before.
        private PlayerId CollapseActorAfterThrow(PlayerId thrower)
        {
            if (host.IsOnlineTable && host.IsRulesAuthority && !thrower.IsEmpty && !host.IsPlayerOnThisComputer(thrower)
                && IsTurnParticipant(thrower))
            {
                return thrower;
            }

            return CollapseActorHere();
        }

        // ---------- the Blind direction roll ----------

        private long blindAskTriedRevision = -1;
        private long blindReadTriedRoll = -1;

        // The d4 roll for the turn player's Blind direction was asked (on every computer, in order): this screen's wait
        // follows it, and the player is told (again, when the last roll mapped to a way with no step).
        private void OnBlindRollAsked(TrapFloorAskBlindRollCommand command, TrapFloorEffectResult result)
        {
            PlayerId actor = command.Context.RequestedByPlayerId;
            host.physicalBlindDirectionPending = true;
            host.physicalBlindDirectionActor = actor;
            host.physicalBlindDirectionDieId = command.DieId;
            if (!host.ViewSync.Ready) return;
            RefreshTrapFloorStatusUi();
            if (command.BlockedValue <= 0)
            {
                host.FeedbackLine(
                    $"BLIND — {FormatPlayerName(actor)}, roll the d4: it sets the only direction you may move this turn.",
                    FeedbackSeverity.Info);
                return;
            }

            if (!host.PlaysOnThisScreen(actor)
                || !TryGetActiveBlindStatus(out TrapFloorBlindStatusState status)
                || status.DirectionMapping == null
                || command.BlockedValue > 4)
            {
                return;
            }

            // P8A (owner, 2026-11-13): the d4 maps to a way the pawn cannot step while another way is open: roll again.
            host.FeedbackLine(
                $"BLIND — d4 {command.BlockedValue} means {TrapFloorBlindRules.Describe(status.DirectionMapping.Resolve(command.BlockedValue))}, but your pawn has no step that way "
                + $"(the floor's edge or a hole). Roll the d4 again. ({BlindMapText(status)})",
                FeedbackSeverity.Warning);
        }

        // The Blind direction was read (on every computer, in order): the wait ends; the player's own screen says it.
        private void OnBlindDirectionRolled(TrapFloorRollBlindDirectionCommand command, TrapFloorBlindDirectionRollResult result)
        {
            if (UsesLegacyRuleChains) return; // a private development session ends its own wait, as before
            host.physicalBlindDirectionPending = false;
            host.physicalBlindDirectionActor = PlayerId.Empty;
            host.physicalBlindDirectionDieId = TabletopObjectId.Empty;
            if (!host.ViewSync.Ready) return;
            RefreshTrapFloorStatusUi();
            if (!host.PlaysOnThisScreen(command.Context.RequestedByPlayerId)) return;
            TryGetActiveBlindStatus(out TrapFloorBlindStatusState status);
            host.FeedbackLine( // DICE-2: always shown; P8A: the d4's value, its direction in board words, and the map
                result.NoLegalDirection
                    ? $"BLIND — d4 {result.RolledValue}: {TrapFloorBlindRules.Describe(result.Direction)}. No way has a step for your pawn: you cannot move this turn."
                    : $"BLIND — d4 {result.RolledValue} = {TrapFloorBlindRules.Describe(result.Direction)}: move only that way this turn. ({BlindMapText(status)})",
                FeedbackSeverity.Info);
        }

        // Event-time: the roll is asked through the table's command, in the turn player's name.
        private bool AskBlindRoll(PlayerId actor, TabletopObjectId dieId, int blockedValue)
        {
            bool asked = false;
            host.RunAsRulesAuthorityFor(actor, () =>
            {
                asked = host.TableAuthority.Submit<TrapFloorAskBlindRollCommand, TrapFloorEffectResult>(
                    new TrapFloorAskBlindRollCommand(host.CreateCommandContext(actor), dieId, blockedValue)).Succeeded;
            });
            return asked;
        }

        // Event-time: the settled d4 is read as the direction (the computer that holds the rules, in the player's name).
        private void ReadBlindRoll(PlayerId actor, TabletopObjectId dieId)
        {
            host.RunAsRulesAuthorityFor(actor, () =>
            {
                TrapFloorBlindDirectionRollResult result = // AUTH-EFFECTS: the d4 on the table that runs it
                    host.TableAuthority.Submit<TrapFloorRollBlindDirectionCommand, TrapFloorBlindDirectionRollResult>(
                        new TrapFloorRollBlindDirectionCommand(host.CreateCommandContext(actor), dieId));
                if (result.Succeeded) return; // OnBlindDirectionRolled ends the wait and says the direction
                if (result.Error == TrapFloorBlindDirectionRollError.DirectionBlocked)
                {
                    // Asked again from the die as it lies now: only a new throw is read (OnBlindRollAsked says why).
                    if (!AskBlindRoll(actor, dieId, result.RolledValue))
                        Debug.LogWarning("[Blind] The d4 could not be asked for again after a blocked direction.");
                    return;
                }

                CancelPhysicalBlindDirection($"Blind direction rejected: {result.Error}.");
            });
        }
    }
}
