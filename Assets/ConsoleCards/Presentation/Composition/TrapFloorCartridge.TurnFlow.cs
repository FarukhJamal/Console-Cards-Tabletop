using System;
using System.Collections.Generic;
using System.Text;
using ConsoleCards.Application.Authority;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.Random;
using ConsoleCards.Application.Results;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Boards;
using ConsoleCards.Core.Domain.Cards;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.Consoles;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Domain.PlayAreas;
using ConsoleCards.Core.Domain.PlayerLayouts;
using ConsoleCards.Core.Domain.Seats;
using ConsoleCards.Core.Events;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Definitions;
using ConsoleCards.GameTemplates;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.GameTemplates.Definitions;
using ConsoleCards.Games.TrapFloor;
using ConsoleCards.Presentation.Art;
using ConsoleCards.Presentation.Camera;
using ConsoleCards.Presentation.Content;
using ConsoleCards.Presentation.Catalog;
using ConsoleCards.Presentation.Coordinates;
using ConsoleCards.Presentation.Feedback;
using ConsoleCards.Presentation.Hints;
using ConsoleCards.Presentation.Input;
using ConsoleCards.Presentation.Interaction;
using ConsoleCards.Presentation.Saving;
using ConsoleCards.Presentation.Settings;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.UI.Toolbox;
using ConsoleCards.Presentation.Views;
using ConsoleCards.Presentation.Views.Containers;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityCamera = UnityEngine.Camera;
using static ConsoleCards.Presentation.Composition.TabletopComposition;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// R4 (doc 78, "turn flow as host commands"). Ending a turn, opening and dealing the Buy Phase and handing the floor
    /// to the players changed the rules state by direct calls and reached joined computers as one table change or a
    /// whole table. Each of those changes is now a <see cref="TrapFloorTurnStepCommand"/>: the computer that holds the
    /// rules (offline and hot-seat this one, online the host) submits it through the table's door, and every computer
    /// runs it with the same rules service, in order. A joined computer's End Turn is a request
    /// (<see cref="TrapFloorEndTurnCommand"/>): the host checks it and then ends the turn exactly as it ends its own,
    /// in that player's name. Offline the same service calls run in the same order as before, through the door.
    /// A private development session keeps its direct calls (TrapFloorCartridge.PrivateLegacy.cs).
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        private void AttachTurnFlowObservers(LocalTableAuthority authority)
        {
            authority.Register<TrapFloorTurnStepCommand, TrapFloorTurnStepResult>(RunTurnStep, result => result.Succeeded);
            authority.Register<TrapFloorEndTurnCommand, TrapFloorEndTurnResult>(
                command => TrapFloorTurnFlow.Check(
                    host.trapFloorTurnState,
                    command,
                    host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsWon),
                result => result.Succeeded);
            authority.Register<TrapFloorDealNextCommand, TrapFloorEffectResult>(
                command => host.trapFloorTemplate != null && IsFloorEnded()
                    ? TrapFloorEffectResult.Accepted(host.matchState != null ? host.matchState.Revision : 0)
                    : default,
                result => result.Succeeded);
            authority.Observe<TrapFloorTurnStepCommand, TrapFloorTurnStepResult>(OnTurnStep);
            authority.Observe<TrapFloorEndTurnCommand, TrapFloorEndTurnResult>(OnEndTurnRequested);
            authority.Observe<TrapFloorDealNextCommand, TrapFloorEffectResult>(OnDealNextRequested);
        }

        // One rules step of the turn flow, on this table (the same on every computer).
        private TrapFloorTurnStepResult RunTurnStep(TrapFloorTurnStepCommand command)
        {
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (turn == null || host.matchState == null) return TrapFloorTurnStepResult.NotRun;
            switch (command.Kind)
            {
                case TrapFloorTurnStepKind.SkipUnresolved:
                    return host.trapFloorAbilityResolutionService == null
                        ? TrapFloorTurnStepResult.NotRun
                        : TrapFloorTurnStepResult.Done(host.trapFloorAbilityResolutionService.SkipUnresolved(command.PlayerId));
                case TrapFloorTurnStepKind.ClearAssistance:
                    return host.trapFloorAbilityResolutionService == null
                        ? TrapFloorTurnStepResult.NotRun
                        : TrapFloorTurnStepResult.Done(host.trapFloorAbilityResolutionService.ClearMovementAssistance() ? 1 : 0);
                case TrapFloorTurnStepKind.CompleteOwedMove:
                    return host.trapFloorAbilityResolutionService == null
                        ? TrapFloorTurnStepResult.NotRun
                        : TrapFloorTurnStepResult.Done(
                            host.trapFloorAbilityResolutionService.CompleteOwedMove(command.PlayerId, command.FloorCardId) ? 1 : 0);
                case TrapFloorTurnStepKind.LaunchTrap:
                    // Step 5: through the effect executor, so Insurance saves a player the Spring drops onto a hole
                    // here too (the executor gives the rules this table's save card).
                    return TrapFloorTurnStepResult.OfLaunch(EffectExecutor().LaunchTrap(
                        host.matchState,
                        new TrapFloorLaunchTrapCommand(command.Context, command.FloorCardId)));
                case TrapFloorTurnStepKind.ApplyTrap:
                    if (host.trapFloorAbilityResolutionService == null || host.trapFloorTurnService == null) return TrapFloorTurnStepResult.NotRun;
                    // Owner, 2026-12-23: through this table's save card, so Insurance keeps a player off a Fall Trap here too.
                    TrapFloorEffectExecutor executor = EffectExecutor();
                    host.trapFloorAbilityResolutionService.FallSaver = p => executor.UndeclinedSaveCard(host.matchState, p, command.FloorCardId);
                    try
                    {
                        return TrapFloorTurnStepResult.OfTurn(host.trapFloorAbilityResolutionService.ResolveSupportedTrap(
                            host.matchState,
                            command.Context,
                            command.FloorCardId,
                            host.trapFloorTurnService));
                    }
                    finally
                    {
                        host.trapFloorAbilityResolutionService.FallSaver = null;
                    }
                case TrapFloorTurnStepKind.Advance:
                    return host.trapFloorTurnService == null
                        ? TrapFloorTurnStepResult.NotRun
                        : TrapFloorTurnStepResult.OfTurn(host.trapFloorTurnService.Advance(host.matchState, command.Context));
                case TrapFloorTurnStepKind.Skip:
                    return host.trapFloorTurnService == null
                        ? TrapFloorTurnStepResult.NotRun
                        : TrapFloorTurnStepResult.OfTurn(host.trapFloorTurnService.Skip(host.matchState, command.Context));
                case TrapFloorTurnStepKind.OpenBuyPhase:
                    if (turn.IsCurrentFloorFailed || turn.Phase != TrapFloorTurnPhase.PlayerTurn) return TrapFloorTurnStepResult.Done(0);
                    turn.OpenBuyPhase();
                    return TrapFloorTurnStepResult.Done(1);
                case TrapFloorTurnStepKind.MarkBuyPhaseDealt:
                    turn.MarkBuyPhaseDealt();
                    return TrapFloorTurnStepResult.Done(1);
                case TrapFloorTurnStepKind.BeginFloorSetup:
                    turn.BeginFloorSetup();
                    return TrapFloorTurnStepResult.Done(1);
                default:
                    return TrapFloorTurnStepResult.NotRun;
            }
        }

        /// <summary>
        /// Makes one rules step of the turn flow, in <paramref name="inTheNameOf"/>'s name (the turn's owner; a seat
        /// played here, or the seat the host is acting for). Through the table's door, so a shared table sends it to
        /// every computer in order; a private development session calls the service directly, as before.
        /// </summary>
        private TrapFloorTurnStepResult TurnStep(
            TrapFloorTurnStepKind kind,
            PlayerId inTheNameOf,
            PlayerId about = default,
            TabletopObjectId floorCardId = default)
        {
            TrapFloorTurnStepCommand command = new TrapFloorTurnStepCommand(
                inTheNameOf.IsEmpty ? host.CreateCommandContext() : host.CreateCommandContext(inTheNameOf),
                kind,
                about,
                floorCardId);
            return UsesLegacyRuleChains
                ? RunTurnStep(command)
                : host.TableAuthority.Submit<TrapFloorTurnStepCommand, TrapFloorTurnStepResult>(command);
        }

        // True while a Dodge's or Rush's lit move is shown (exactly what ClearAssistance ends), so a turn's end sends
        // that step only when there is something to end.
        private bool HasMovementAssistance() =>
            host.trapFloorAbilityResolutionState != null
            && (host.trapFloorAbilityResolutionState.ActiveDodgeAssistance != null
                || host.trapFloorAbilityResolutionState.ActiveRushAssistance != null);

        // A turn step made on another computer (the host's) was run here: this screen follows it.
        private void OnTurnStep(TrapFloorTurnStepCommand command, TrapFloorTurnStepResult result)
        {
            if (!result.Succeeded || !host.ViewSync.Ready || !host.Replicated.Replaying || host.trapFloorTurnState == null) return;
            TrapFloorTurnState turn = host.trapFloorTurnState;
            switch (command.Kind)
            {
                case TrapFloorTurnStepKind.Advance:
                case TrapFloorTurnStepKind.Skip:
                    AfterHostTurnOutcome(CollapsedFloorIds(), true); // what a turn outcome from the host did here
                    lastTurnAdvanceFrame = Time.frameCount; // ROUND-1
                    if (turn.IsCurrentFloorFailed || turn.Phase != TrapFloorTurnPhase.PlayerTurn) break;
                    PlayerId next = turn.ActivePlayerId;
                    host.FeedbackLine(
                        $"{FormatPlayerName(next).ToUpperInvariant()}'S TURN{PlayerEffectChips(next)}: move or use an Ability.",
                        FeedbackSeverity.Info);
                    break;
                case TrapFloorTurnStepKind.OpenBuyPhase:
                    if (result.Count > 0 && turn.IsBuyPhase)
                    {
                        host.ShowMessage(
                            $"ROUND {turn.CurrentRound} — BUY PHASE: everyone draws 3 Abilities, buys, then Done Buying. "
                                + $"{FormatPlayerName(turn.NextPlayerId)} plays next.");
                    }

                    RefreshTrapFloorStatusUi();
                    break;
                case TrapFloorTurnStepKind.ClearAssistance:
                case TrapFloorTurnStepKind.CompleteOwedMove:
                case TrapFloorTurnStepKind.SkipUnresolved:
                    host.abilityTargetPresenter?.ClearCurrent();
                    RefreshMovementAssistancePresentation();
                    RefreshTrapFloorStatusUi();
                    break;
                default:
                    RefreshNeutralizedTrapPresentation();
                    RefreshMovementAssistancePresentation();
                    RefreshTrapFloorStatusUi();
                    break;
            }

            RevalidateHintsAfterHostTable(); // R4 fix 9: as after the host's turn outcome (REFUSAL-CORRECTION); one check when no collapse hint shows
        }

        // ---------- End Turn asked by a joined computer ----------

        // True while the host ends a turn for a joined computer whose player pressed End Turn again past the Reminders
        // warning on their own screen (the acknowledgement travels with the request, per seat).
        private bool joinedEndTurnAcknowledged;

        // Set by this screen's own Reminders check when the second press let the turn end (sent with the request).
        private bool remindersOverrideUsed;

        // R4 fix 8, a joined computer: the turn (TrapFloorHostDice.TurnKeyOf) for which the host has already taken an
        // End Turn request from this screen. Forgotten with the request tails (a whole table, sharing started or ended).
        private bool endTurnKeptByHost;
        private long endTurnKeptKey;

        /// <summary>A joined computer: End Turn is asked of the host. True when it was sent.</summary>
        private bool AskHostToEndTurn(bool skipped, bool remindersAcknowledged)
        {
            TrapFloorTurnState turn = host.trapFloorTurnState;
            PlayerId owner = TrapFloorEndTurnAuthority.TurnOwnerOf(turn);
            if (owner.IsEmpty || !host.TableAuthority.CanSubmit<TrapFloorEndTurnCommand>()) return false;
            // R4 fix 8: the host kept this same turn after an End Turn from here (its notice said what is left and
            // "press End Turn again"): this press is that second press, whatever this screen's own check found.
            if (PlayAssist.Level == PlayAssistLevel.Reminders && endTurnKeptByHost
                && endTurnKeptKey == TrapFloorHostDice.TurnKeyOf(turn))
            {
                remindersAcknowledged = true;
            }

            host.TableAuthority.Submit<TrapFloorEndTurnCommand, TrapFloorEndTurnResult>(
                TrapFloorEndTurnCommand.For(host.CreateCommandContext(owner), turn, skipped, remindersAcknowledged));
            if (!SentToHost) return false;
            Debug.Log($"[Authority] End Turn requested (round {turn.CurrentRound}, {turn.Phase}).");
            return true;
        }

        // The host: a joined computer's End Turn was checked and accepted. The turn is ended here, in that player's
        // name, exactly as the host ends its own: every rules step is a command sent to everyone after the request.
        // A step that still waits (a Crane's roll, a collapse owed, a pickup offered) keeps the turn: the player is told.
        private void OnEndTurnRequested(TrapFloorEndTurnCommand command, TrapFloorEndTurnResult result)
        {
            if (result.Succeeded && host.IsOnlineTable && !host.IsRulesAuthority
                && host.Replicated.Replaying && host.Replicated.LastReplayWasOwnRequest)
            {
                // R4 fix 8, the joined computer that asked: the host has taken the request. If it ends the turn, its
                // steps follow and the turn's key changes; if it keeps the turn, the next press here is the second one.
                endTurnKeptByHost = true;
                endTurnKeptKey = TrapFloorHostDice.TurnKeyOf(host.trapFloorTurnState);
            }

            if (!result.Succeeded || !HostReactsToReplayedCommand) return;
            PlayerId seat = command.Context.RequestedByPlayerId;
            bool skipped = command.Skipped;
            bool acknowledged = command.RemindersAcknowledged;
            RunHostReaction(seat, () =>
            {
                if (host.landingCheckPending && command.Phase == TrapFloorTurnPhase.PlayerTurn)
                {
                    // R4 fix 7: the player's pawn came to rest and their End Turn arrived in the same frame's messages:
                    // the landing is checked first (the tile turns, an exit is taken, a fall), as it would have been on
                    // the next frame, and the turn is ended only if it is still the one that was asked about.
                    CompletePendingLandingFlipHere();
                    if (TrapFloorTurnFlow.Check(
                            host.trapFloorTurnState,
                            command,
                            host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsWon).Verdict != TrapFloorEndTurnVerdict.Accepted)
                    {
                        Debug.Log($"[Authority] End Turn from {FormatPlayerName(seat)}: the landing checked first already ended that turn.");
                        return;
                    }
                }

                TrapFloorTurnState before = host.trapFloorTurnState;
                int round = before.CurrentRound;
                TrapFloorTurnPhase phase = before.Phase;
                PlayerId owner = TrapFloorEndTurnAuthority.TurnOwnerOf(before);
                joinedEndTurnAcknowledged = acknowledged;
                try
                {
                    AdvanceTrapFloorTurnHere(skipped);
                }
                finally
                {
                    joinedEndTurnAcknowledged = false;
                }

                TrapFloorTurnState after = host.trapFloorTurnState;
                bool moved = after == null
                    || after.CurrentRound != round
                    || after.Phase != phase
                    || after.IsCurrentFloorFailed
                    || TrapFloorEndTurnAuthority.TurnOwnerOf(after) != owner;
                Debug.Log($"[Authority] End Turn from {FormatPlayerName(seat)}: accepted, {(moved ? "turn ended" : "the turn did not end (a step is still waiting)")}.");
                if (!moved && host.HasOnline)
                {
                    host.Online.SendNoticeToSeat(
                        seat,
                        lastFloorTurnRefusal ?? "The host could not end the turn yet: a step is still waiting (see the table).");
                }
            });
        }

        /// <summary>The host's words for a rule request it did not run (null: the general notice).</summary>
        internal string RefusedRequestText(object command)
        {
            if (command is TrapFloorDealNextCommand) return "The host deals the next floor once this one has ended.";
            if (!(command is TrapFloorEndTurnCommand endTurn)) return null;
            TrapFloorTurnState turn = host.trapFloorTurnState;
            TrapFloorEndTurnVerdict verdict = TrapFloorTurnFlow.Check(
                turn,
                endTurn,
                host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsWon).Verdict;
            switch (verdict)
            {
                case TrapFloorEndTurnVerdict.NotTurnOwner:
                    if (turn == null) return "The host refused: it is not your turn.";
                    if (turn.IsBuyPhase) return "The host refused: it is not your turn. The Buy Phase is still on: everyone must press Done Buying first.";
                    return turn.ActivePlayerId.IsEmpty
                        ? "The host refused: it is not your turn."
                        : $"The host refused: it is not your turn. It is {FormatPlayerName(turn.ActivePlayerId)}'s turn.";
                case TrapFloorEndTurnVerdict.StaleTurn: return "The host refused: the turn had already moved on.";
                case TrapFloorEndTurnVerdict.FloorEnded: return "The host refused: the floor has ended.";
                case TrapFloorEndTurnVerdict.NotSeated: return "The host refused: you have no seat at this table.";
                default: return "The host refused to end the turn.";
            }
        }

        // ---------- the next deal asked by a joined computer ----------

        private bool dealAskedByJoined;

        /// <summary>A joined computer asks the host to deal what follows the ended floor. True when it was sent.</summary>
        internal bool AskHostForNextDeal(int floorIndex)
        {
            if (host.trapFloorTemplate == null || MakesRuleSteps || !host.TableAuthority.CanSubmit<TrapFloorDealNextCommand>()) return false;
            host.TableAuthority.Submit<TrapFloorDealNextCommand, TrapFloorEffectResult>(
                new TrapFloorDealNextCommand(host.CreateCommandContext(), floorIndex));
            return SentToHost;
        }

        // The host: the request was accepted (the floor has ended). The deal makes a new table, so it is made after the
        // command has finished (TickTurnFlow), not inside it.
        private void OnDealNextRequested(TrapFloorDealNextCommand command, TrapFloorEffectResult result)
        {
            if (!result.Succeeded || !HostReactsToReplayedCommand) return;
            Debug.Log($"[Online] {FormatPlayerName(command.Context.RequestedByPlayerId)} asked for the next deal (their floor {command.FloorIndex + 1}); the host deals what its rules say.");
            dealAskedByJoined = true;
        }

        // Each frame on the computer that holds the rules: one field check.
        private void TickTurnFlow()
        {
            if (!dealAskedByJoined) return;
            if (host.Replicated.InsideCommand || host.rebuildingFromUndo) return;
            dealAskedByJoined = false;
            if (host.trapFloorTemplate != null && MakesRuleSteps) DealAfterFloorEnd();
        }
    }
}
