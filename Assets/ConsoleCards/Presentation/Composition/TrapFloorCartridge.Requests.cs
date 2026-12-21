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
    /// R4 (doc 78, "one writer for rules: guest requests"). On a computer that joined a normal shared table a rule
    /// command of this game is not run when it is made: it is sent to the host as a request, and it runs here when the
    /// host's ordered copy of it arrives. This file holds what the game needs for that:
    /// <list type="bullet">
    /// <item><see cref="WaitForHost"/>: a player's action that submitted a rule command keeps the rest of what it does
    /// (closing its menu, its messages, stepping the pawn back, the card slide) for the moment the command comes back.
    /// That rest then runs on this screen exactly as it ran right after the command when the command ran here at once;
    /// meanwhile the observers that show another player's command leave this one alone
    /// (<see cref="ReplayedFromElsewhere"/>). If the host says no, nothing more happens here (the host's notice says
    /// why) unless the action gave something to do then.</item>
    /// <item><see cref="MakesRuleSteps"/>: the game's own reactions that change the rules (a landing's reveal, an exit
    /// taken, a knock-out, a prize coming off the floor) are made by the computer that holds the rules: offline and
    /// hot-seat this one, online the host, for every seat. A joined computer still follows its own pawn on its own
    /// screen (where it stands, how far it moved, its popups), but makes none of those steps.</item>
    /// <item><see cref="HostReactsToReplayedCommand"/> / <see cref="RunHostReaction"/>: on the host, the rule steps that
    /// follow from a joined computer's command are made inside that command's replay and sent after it, in order.</item>
    /// </list>
    /// Offline, in hot-seat and on the host nothing here changes anything: no command is ever a request there.
    /// A private development session does not use any of it. Event-time only; nothing runs per frame.
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        private readonly Dictionary<CommandId, Action<object>> waitingTails = new Dictionary<CommandId, Action<object>>();
        private readonly List<Action> readyTails = new List<Action>(2);
        private bool runningTails;

        /// <summary>True when the command this computer submitted last was sent to the host as a request (not run here).</summary>
        private bool SentToHost => host.LastCommandWasSentToHost;

        /// <summary>
        /// True on the computer that makes the game's rule steps: offline, hot-seat, the host; and a private
        /// development session's computers, as before. False only on a computer that joined a normal shared table.
        /// </summary>
        private bool MakesRuleSteps => !host.IsOnlineTable || host.IsRulesAuthority;

        /// <summary>
        /// For an observer that shows a command made on another computer: true while a command from another computer is
        /// replayed, except this computer's own request coming back whose action waits to go on by itself
        /// (<see cref="WaitForHost"/>): that one is shown by the action, as it was when it ran here at once.
        /// </summary>
        private bool ReplayedFromElsewhere
        {
            get
            {
                ReplicatedTableAuthority door = host.Replicated;
                if (!door.Replaying) return false;
                return !(door.LastReplayWasOwnRequest && waitingTails.ContainsKey(door.LastReplayId));
            }
        }

        /// <summary>
        /// True inside an observer on the host while the command being accepted is a joined computer's own, replayed
        /// here: the rule steps that follow from it are made here (<see cref="RunHostReaction"/>).
        /// </summary>
        private bool HostReactsToReplayedCommand =>
            host.IsOnlineTable && host.IsRulesAuthority && host.Replicated.InHostReplay && host.Replicated.Replaying;

        /// <summary>
        /// The host's reaction to the joined computer's command it is replaying: its commands are made here, in that
        /// player's name, and sent to everyone after the command.
        /// </summary>
        private void RunHostReaction(PlayerId seat, Action reaction)
        {
            host.Replicated.RunFollowUps(() => host.RunAsRulesAuthorityFor(seat, reaction));
        }

        /// <summary>
        /// A line meant for one player's own eyes (why their pawn's landing did nothing). Offline, in hot-seat and for a
        /// seat played on this screen it is the usual feedback line, as before. On the host, while it makes a joined
        /// player's rule steps, it goes to that player's computer as a notice instead of showing here.
        /// </summary>
        private void TellPlayer(PlayerId player, string text, FeedbackSeverity severity)
        {
            if (host.IsOnlineTable && host.IsRulesAuthority && !player.IsEmpty && !host.PlaysOnThisScreen(player) && host.HasOnline)
            {
                host.Online.SendNoticeToSeat(player, text);
                return;
            }

            host.FeedbackLine(text, severity);
        }

        /// <summary>
        /// Call right after submitting a rule command. False (nothing kept): the command ran here, go on as before.
        /// True: it was sent to the host; <paramref name="whenBack"/> runs with the command's real result once the
        /// host's copy has been run here, and <paramref name="whenRefused"/> (optional) if the host says no.
        /// </summary>
        private bool WaitForHost(CommandId id, Action<object> whenBack, Action whenRefused = null)
        {
            if (!SentToHost) return false;
            if (id.IsEmpty || whenBack == null) return true;
            waitingTails[id] = whenBack;
            host.Replicated.WhenLastRequestRefused(() =>
            {
                waitingTails.Remove(id);
                whenRefused?.Invoke();
            });
            return true;
        }

        // Last observer of every rule command: this computer's own request came back with its result.
        private void NoteRequestBack(object command, object result)
        {
            if (waitingTails.Count == 0 || !host.IsOnlineTable) return;
            ReplicatedTableAuthority door = host.Replicated;
            if (!door.Replaying || !door.LastReplayWasOwnRequest) return;
            CommandId id = door.LastReplayId;
            if (!waitingTails.TryGetValue(id, out Action<object> tail)) return;
            waitingTails.Remove(id);
            readyTails.Add(() => tail(result));
        }

        private void ObserveRequestBack<TCommand, TResult>(LocalTableAuthority authority) where TCommand : class
        {
            authority.Observe<TCommand, TResult>((command, result) => NoteRequestBack(command, result));
        }

        /// <summary>After a command from the host was run here: the actions that waited for it go on (outside the replay).</summary>
        internal void RunRequestTails()
        {
            if (readyTails.Count == 0 || runningTails) return;
            runningTails = true;
            try
            {
                for (int i = 0; i < readyTails.Count; i++)
                {
                    try
                    {
                        readyTails[i]();
                    }
                    catch (Exception exception)
                    {
                        Debug.LogException(exception);
                    }
                }
            }
            finally
            {
                readyTails.Clear();
                runningTails = false;
            }
        }

        /// <summary>The host's whole table is here: nothing asked before it is waited for any more.</summary>
        /// R4 fix 3: the screen's own "asked of the host" marks go with them (sharing started or ended, too), so nothing
        /// stays waiting for an answer that will not come: a Collapse, a tile turned by hand, a kept landing.
        internal void ForgetRequestTails()
        {
            waitingTails.Clear();
            readyTails.Clear();
            collapseAskedOfHost = false;
            flipAskedOfHost = false;
            keptLandingAskedOfHost = TabletopObjectId.Empty;
            endTurnKeptByHost = false; // R4 fix 8
        }

        /// <summary>
        /// R4 fix 3, a joined computer, after the host's whole table was put here: this screen's note that the floor
        /// turn has made its collapse is read again from the table that is here now (the COLLAPSE-ONCE record against
        /// the holes the host's table has), so a collapse the host's table does not hold is not remembered as made.
        /// Offline, in hot-seat and on the host nothing is touched.
        /// </summary>
        internal void MirrorTurnFieldsAfterHostTable()
        {
            if (!host.IsOnlineTable || host.IsRulesAuthority) return;
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (turn == null || host.matchState == null || host.trapFloorCollapseState == null) return;
            bool floorTurn = turn.Phase == TrapFloorTurnPhase.FloorTurn && !turn.IsCurrentFloorFailed;
            floorTurnCollapseDone = floorTurn && !FloorTurnMayCollapse();
        }

        // ---------- observers ----------

        // Registered after every other observer of the game (AttachToAuthority).
        private void AttachRequestObservers(LocalTableAuthority authority)
        {
            authority.Observe<TrapFloorResolveCollapseCommand, TrapFloorCollapseResult>(OnJoinedCollapseResolved);
            authority.Observe<TrapFloorClaimKeyCommand, TrapFloorObjectiveResult>(OnKeyClaimed);
            authority.Observe<TrapFloorCollectPrizeCommand, TrapFloorTakePrizeResult>(OnPrizeCollected);
            authority.Observe<TrapFloorAttemptEscapeCommand, TrapFloorObjectiveResult>(OnEscapeAttempted);
            authority.Observe<TrapFloorRetriggerTrapCommand, TrapFloorEffectResult>(OnTrapRetriggered);
            authority.Observe<TrapFloorRefillAbilityDeckCommand, CommandResult>(OnAbilityDeckRefilled);
            authority.Observe<TrapFloorRevealFloorCommand, TrapFloorRevealFloorResult>(OnJoinedFloorRevealed);
            AttachTurnFlowObservers(authority);

            // Last of all: this computer's own requests coming back (the actions that wait for them go on afterwards).
            ObserveRequestBack<TrapFloorBuyFromShopCommand, TrapFloorBuyFromShopResult>(authority);
            ObserveRequestBack<TrapFloorResolveCollapseCommand, TrapFloorCollapseResult>(authority);
            ObserveRequestBack<TrapFloorApplyTrapCommand, TrapFloorTurnAdvanceResult>(authority);
            ObserveRequestBack<TrapFloorLaunchTrapCommand, TrapFloorLaunchResult>(authority);
            ObserveRequestBack<TrapFloorClaimKeyCommand, TrapFloorObjectiveResult>(authority);
            ObserveRequestBack<TrapFloorTakePrizeCommand, TrapFloorTakePrizeResult>(authority);
            ObserveRequestBack<TrapFloorUseAbilityCommand, TrapFloorAbilityActivationResult>(authority);
        }

        // The host, for a joined computer's Collapse: the falls, the saves and the floor's standing after it are made
        // here (the joined computer's own screen shows the collapse itself when it comes back).
        private void OnJoinedCollapseResolved(TrapFloorResolveCollapseCommand command, TrapFloorCollapseResult result)
        {
            if (!HostReactsToReplayedCommand || !result.Succeeded || result.RerollRequired || result.CollapsedFloor == null) return;
            TrapFloorCoordinate tile = result.Roll.Coordinate;
            RunHostReaction(command.Context.RequestedByPlayerId, () =>
            {
                if (!PlayAssist.IsFree) KnockOutPawnsOnCollapsedTile(tile); // FALL-1; decision C: not in Free
                else RemindPawnsOnCollapsedTile(tile);
                ReviewFloorStanding($"collapse {tile}");
            });
        }

        // A Key claimed on another computer is shown here; the host makes the rule steps that follow a joined
        // computer's claim (a prize coming off the floor, players left without any Key to take).
        private void OnKeyClaimed(TrapFloorClaimKeyCommand command, TrapFloorObjectiveResult result)
        {
            if (!result.Succeeded || !host.ViewSync.Ready || host.trapFloorTemplate == null) return;
            if (ReplayedFromElsewhere)
            {
                RefreshTrapFloorFloorCardPresentation(command.FloorCardId);
                RefreshTrapFloorStatusUi();
                host.FeedbackLine(
                    $"{FormatPlayerName(result.Activity.ActorPlayerId)} took {result.FloorCard.Content.DisplayName}.",
                    FeedbackSeverity.Info);
            }

            if (!HostReactsToReplayedCommand) return;
            RunHostReaction(command.Context.RequestedByPlayerId, () =>
            {
                CollectTakenPrizesOffPawns();
                EliminateStuckPlayers();
            });
        }

        // A taken prize that came off the floor on another computer's say (the host's, for every seat): its card goes
        // to its taker's hand or beside their Console here too.
        private void OnPrizeCollected(TrapFloorCollectPrizeCommand command, TrapFloorTakePrizeResult result)
        {
            if (!result.Succeeded || !host.ViewSync.Ready || !host.Replicated.Replaying || host.trapFloorTemplate == null) return;
            if (!result.DestinationContainerId.IsEmpty) host.ViewSync.SyncContainer(result.DestinationContainerId);
            else host.PresentAcceptedObject(command.FloorCardId); // loose beside the Console
            ApplyCollapsedFloorPresentation(command.FloorCardId); // its look as an ordinary card
            host.RefreshAcceptedCardFaces();
            host.RefreshCardContentVisibility();
            host.RefreshSelectionPresenterAfterRuntimeProjection();
            RefreshTrapFloorStatusUi();
        }

        // An escape made on another computer's say (the host's, for every seat) is said here too.
        private void OnEscapeAttempted(TrapFloorAttemptEscapeCommand command, TrapFloorObjectiveResult result)
        {
            if (!result.Succeeded || !host.ViewSync.Ready || !host.Replicated.Replaying || host.trapFloorTemplate == null) return;
            RefreshTrapFloorStatusUi();
            if (!result.IsWon) return;
            bool grand = TrapFloorObjectiveUseCase.IsGrandExit(result.FloorCard.Content);
            host.FeedbackLine(
                $"{FormatPlayerName(result.EscapedActivity.ActorPlayerId)} escaped through the {(grand ? "Grand" : "Secret")} Exit. FLOOR WON.",
                FeedbackSeverity.Info);
        }

        // Survival's endgame: the host triggered a face-up Trap again for this screen's turn player.
        private void OnTrapRetriggered(TrapFloorRetriggerTrapCommand command, TrapFloorEffectResult result)
        {
            if (!result.Succeeded || !host.ViewSync.Ready || !host.Replicated.Replaying || host.trapFloorTemplate == null) return;
            if (!host.PlaysOnThisScreen(command.Context.RequestedByPlayerId)) return;
            if (!host.trapFloorTemplate.TryGetFloorCardState(host.matchState, command.FloorCardId, out TrapFloorFloorCardState floor)) return;
            FloorPopupArt(floor, out Texture backArtwork, out Texture frontArtwork);
            ShowTrapPopup(floor, "TRIGGERED AGAIN", backArtwork, frontArtwork);
        }

        // The used Abilities went back into the Ability deck on another computer's say. The host shuffles the deck after a
        // joined computer's refill (that computer asked for it because its player's draw found the deck short).
        private void OnAbilityDeckRefilled(TrapFloorRefillAbilityDeckCommand command, CommandResult result)
        {
            if (!result.Succeeded || !host.ViewSync.Ready || host.trapFloorTemplate == null) return;
            if (host.Replicated.Replaying)
            {
                host.ViewSync.SyncContainer(host.trapFloorTemplate.AbilityDiscardId);
                host.ViewSync.SyncContainer(host.trapFloorTemplate.AbilityDeckId);
                host.RefreshAcceptedCardFaces();
            }

            if (!HostReactsToReplayedCommand) return;
            RunHostReaction(command.Context.RequestedByPlayerId, () =>
            {
                if (TryGetAbilityDeck(out ContainerState deck) && deck.Count > 1) host.ShuffleDeck(deck.Id);
            });
        }

        // The host, for a tile a joined computer's turn player turned over by hand under their own pawn: the exits are
        // checked as after a landing (not in Free).
        private void OnJoinedFloorRevealed(TrapFloorRevealFloorCommand command, TrapFloorRevealFloorResult result)
        {
            if (!HostReactsToReplayedCommand || !result.Succeeded || PlayAssist.IsFree || host.trapFloorTurnState == null) return;
            PlayerId player = command.Context.RequestedByPlayerId;
            if (host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn || host.trapFloorTurnState.ActivePlayerId != player) return;
            if (!TryGetActivePawnTile(out _, out TrapFloorCoordinate pawnTile)
                || !host.trapFloorTemplate.TryGetFloorCardId(pawnTile, out TabletopObjectId underPawn)
                || underPawn != command.FloorCardId)
            {
                return;
            }

            TabletopObjectId floorCardId = command.FloorCardId;
            RunHostReaction(player, () => TryTakeExitsAfterMove(floorCardId));
        }

        /// <summary>The host did not run a request made here: the table's own marks and menus are drawn again as they are.</summary>
        internal void RefreshAfterRefusedRequest()
        {
            if (host.trapFloorTemplate == null || !host.ViewSync.Ready) return;
            RefreshMovementAssistancePresentation();
            RefreshTrapFloorStatusUi();
        }
    }
}
