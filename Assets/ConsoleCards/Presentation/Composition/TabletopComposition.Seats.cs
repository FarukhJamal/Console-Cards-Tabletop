using System;
using System.Collections.Generic;
using System.Text;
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

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>Seats on this screen, hot-seat handover and the activity log. (R1a: moved here unchanged from TabletopComposition.cs.)</summary>
    public sealed partial class TabletopComposition
    {
        // Seats (H1b): this screen plays one seat. The screen hand is that seat's hand and every other hand lies
        // face down at its owner's table edge. Switching rebuilds the Presentation for the new seat through the
        // same path Undo uses (the camera turns to that seat); game state and the Undo history are not changed.
        private bool SwitchScreenSeat(PlayerId target, bool announceTurn)
        {
            string blocked = !IsInitialized ? "the table is not ready"
                : rebuildingFromUndo ? "the table is rebuilding"
                : activeSession == null ? "there is no active session"
                : templateContext == null || ActiveCartridge.Seats.Count == 0
                    ? "this table has no seats"
                : target.IsEmpty ? "no player was chosen"
                : target == localPlayerId ? "this screen already plays that seat"
                : null;
            if (blocked != null)
            {
                SeatSwitchFailed(target, blocked);
                return false;
            }

            TemplateContext next;
            try
            {
                next = templateContext.Cartridge.CreateTemplateContext(
                    templateContext.Session,
                    templateContext.GameSetup,
                    target);
            }
            catch (InvalidOperationException exception)
            {
                handSeatSyncFailedFor = target; // not retried every frame
                SeatSwitchFailed(target, exception.Message);
                return false;
            }

            RememberSeatLeaving(localPlayerId);
            return RebuildPresentationFor(next, target, announceTurn, "Seat switch");
        }

        // Rebuilds the whole Presentation for a template context (a seat, or new view settings) through the path
        // Undo uses. Game state and the Undo history do not change.
        private bool RebuildPresentationFor(
            TemplateContext next,
            PlayerId failedFor,
            bool announceTurn,
            string operationName)
        {
            TemplateContext previousContext = templateContext;
            MatchState previousMatch = activeSession.CurrentMatch;
            SessionUndoSnapshot current = SessionService.CaptureUndoSnapshot();
            rebuildingFromUndo = true;
            try
            {
                Shutdown(true);
                templateContext = next;
                pendingRestoredGameState = current.GameState?.Restore();
                pendingRestoredControllerPurchaseState = current.PendingControllerPurchase?.Restore();
                InitializeActiveSession(false);
                undoHistory.ReplaceCurrentState(SessionService.CaptureUndoSnapshot());
                SessionService.ShowActiveSessionUi();
                announceTurnAfterRebuild = announceTurn;
                return true;
            }
            catch (Exception exception)
            {
                templateContext = previousContext;
                if (!failedFor.IsEmpty) handSeatSyncFailedFor = failedFor;
                RestorePresentationAfterFailedRebuild(previousMatch, current, operationName);
                Debug.LogError($"[Seat] {operationName}: Presentation rebuild failed: {exception}", this);
                ShowMessage($"{operationName} failed: {exception.Message}");
                return false;
            }
            finally
            {
                pendingRestoredGameState = null;
                pendingRestoredControllerPurchaseState = null;
                rebuildingFromUndo = false;
                SessionService.RefreshUndoUi();
            }
        }

        // Table menu: Hands on table (F3). Rebuilds the table view so the hand moves between tray and table.
        internal void SetHandsOnTable(bool on)
        {
            bool before = handsOnTable;
            handsOnTable = on;
            if (!IsInitialized || activeSession == null || templateContext == null) return;
            if (seatSwitchPending || rebuildingFromUndo)
            {
                handsOnTable = before;
                ShowMessage("The table is busy; try again in a moment.");
                SessionService.ShowActiveSessionUi();
                return;
            }

            if (!RebuildPresentationFor(templateContext, PlayerId.Empty, false, "Hands on table"))
            {
                handsOnTable = before;
                SessionService.ShowActiveSessionUi(); // the switch shows what stayed (MENU-1)
                return;
            }

            ShowMessage(on
                ? "Hands on table: your hand lies face up at your table edge."
                : "Your hand is back on screen.");
        }

        internal void SetFullFeedback(bool on)
        {
            fullFeedback = on;
            ShowMessage(on
                ? "Full feedback: banners, sounds and camera nudges."
                : "Minimal feedback: the turn banner, messages and board markers.");
        }

        // Table menu Seat row: this screen plays the next seated player (not in hot-seat mode).
        internal void NextScreenSeat()
        {
            Debug.Log("[Seat] Seat row clicked.", this);
            IReadOnlyList<CartridgeSeat> seats = ActiveCartridge.Seats;
            if (!IsInitialized || seats.Count == 0 || matchState == null)
            {
                SeatSwitchFailed(PlayerId.Empty, "this table has no seats");
                return;
            }

            if (hotSeatMode)
            {
                ShowMessage("Hot-seat is on: the screen follows the turn.");
                return;
            }

            int count = seats.Count;
            int localIndex = -1;
            for (int i = 0; i < count; i++)
            {
                if (matchState.GetSeat(seats[i].SeatId).OccupantPlayerId == localPlayerId)
                {
                    localIndex = i;
                    break;
                }
            }

            for (int step = 1; step < count; step++)
            {
                PlayerId candidate = matchState.GetSeat(
                    seats[(localIndex + step + count) % count].SeatId).OccupantPlayerId;
                if (candidate.IsEmpty || candidate == localPlayerId || !IsPlayerOnThisComputer(candidate)) continue; // MP-2: only seats played here
                BeginSeatSwitch(candidate, false);
                return;
            }

            ShowMessage("There is no other seated player.");
        }

        // Slides the screen hand away, then (next frames) switches the screen to the target seat.
        private void SeatSwitchFailed(PlayerId target, string reason)
        {
            Debug.LogWarning($"[Seat] Could not switch this screen to {PlayerLabel(target)}: {reason}.", this);
            ShowMessage($"Could not switch seat: {reason}.");
        }

        private bool BeginSeatSwitch(PlayerId target, bool fromHandover)
        {
            if (seatSwitchPending)
            {
                Debug.LogWarning("[Seat] A seat switch is already running.", this);
                return false;
            }

            if (target.IsEmpty || target == localPlayerId)
            {
                SeatSwitchFailed(target, target.IsEmpty ? "no player was chosen" : "this screen already plays that seat");
                return false;
            }

            Debug.Log($"[Seat] Switching this screen from {PlayerLabel(localPlayerId)} to {PlayerLabel(target)}.", this);
            seatSwitchPending = true;
            seatSwitchTarget = target;
            seatSwitchFromHandover = fromHandover;
            seatSwitchDeadline = Time.unscaledTime + HandTrayRig.ClearSeconds + 0.3f;
            seatRevealAt = -1f;
            handTrayRig?.SetCleared(true);
            return true;
        }

        private void CompleteSeatSwitch()
        {
            seatSwitchPending = false;
            PlayerId target = seatSwitchTarget;
            bool fromHandover = seatSwitchFromHandover;
            if (fromHandover
                && ActiveCartridge.TurnPlayerId != target)
            {
                handTrayRig?.SetCleared(false);
                runtimeUi?.FadeOutHotSeatHandover();
                return; // the turn moved meanwhile; hot-seat opens a new handover if needed
            }

            string gained = fromHandover ? HandGainText(target) : string.Empty;
            bool switched = SwitchScreenSeat(target, fromHandover);
            if (fromHandover) runtimeUi?.FadeOutHotSeatHandover(); // the cover lifts while the camera travels
            if (!switched)
            {
                handTrayRig?.SetCleared(false);
                return;
            }

            MoveCameraToScreenSeat();
            seatRevealAt = Time.unscaledTime + (seatSwitchCameraSeconds * 0.65f);
            if (fromHandover)
            {
                if (gained.Length > 0) ShowMessage(gained.TrimStart());
            }
            else
            {
                ShowMessage($"This screen now plays {PlayerLabel(target)}.");
            }
        }

        // The camera travels to the seat this screen now plays (its console and the board, from behind it).
        private void MoveCameraToScreenSeat()
        {
            TabletopCameraController cameraController = cameraInputAdapter != null ? cameraInputAdapter.CameraController : null;
            if (cameraController == null) return;
            bool moved = cameraController.ShowPreset(seatSwitchCameraView, seatSwitchCameraSeconds)
                || cameraController.ShowMidView()
                || cameraController.ShowCloseView();
            if (!moved) ProjectTemplateCameraBookmark();
            Debug.Log(
                $"[Seat] Screen seat is now {PlayerLabel(localPlayerId)} (layout seat {localPlayerLayoutSeatIndex + 1}, "
                + $"facing {(localSeatLayout != null ? localSeatLayout.FacingRotationDegrees : 0f)}°); camera view "
                + (moved ? seatSwitchCameraView.ToString() : "bookmark") + ".",
                this);
        }

        internal void SetHotSeatMode(bool on)
        {
            if (on && IsOnlineTable)
            {
                ShowMessage("Hot-seat is off in online play: each computer plays its own seat.");
                SessionService.ShowActiveSessionUi(); // the switch goes back to off (MENU-1)
                return;
            }

            hotSeatMode = on;
            handSeatSyncFailedFor = PlayerId.Empty;
            ShowMessage(on
                ? "Hot-seat on: at each turn the screen passes to that player after a handover."
                : "Hot-seat off: this screen keeps its seat.");
        }

        // H2: opens the handover when the turn belongs to someone else, keeps it on the right player, and closes
        // it when it is no longer needed (mode off, the turn came back, or a Floor turn).
        private void UpdateHotSeat()
        {
            if (seatSwitchPending) return;
            if (!hotSeatMode || !ScreenHandBehindTurn())
            {
                if (hotSeatHandoverOpen) CloseHotSeatHandover();
                return;
            }

            PlayerId active = ActiveCartridge.TurnPlayerId;
            if (hotSeatHandoverOpen && hotSeatHandoverFor == active) return;
            OpenHotSeatHandover(active);
        }

        private void OpenHotSeatHandover(PlayerId player)
        {
            hotSeatHandoverFor = player;
            runtimeUi?.ClearActiveSessionTransientUi();
            string label = PlayerLabel(player);
            HotSeatHandoverModel model = new HotSeatHandoverModel(
                "PASS THE SCREEN",
                label.ToUpperInvariant(),
                BuildHandoverSummary(player),
                $"I'm {FormatPlayerName(player)} — show my hand",
                FeedbackColour(player));
            if (runtimeUi != null && runtimeUi.ShowHotSeatHandover(model, ConfirmHotSeatHandover))
            {
                hotSeatHandoverOpen = true;
                handTrayRig?.SetCleared(true); // the previous hand slides away as the cover fades in
                return;
            }

            // No handover prefab: pass the screen straight away so the mode still works.
            hotSeatHandoverOpen = false;
            ShowMessage($"Screen passing to {label}.");
            BeginSeatSwitch(player, true);
        }

        private void ConfirmHotSeatHandover()
        {
            PlayerId target = hotSeatHandoverFor;
            hotSeatHandoverOpen = false; // the cover stays up until the new seat is ready, then fades
            if (!IsInitialized
                || ActiveCartridge.TurnPlayerId != target)
            {
                // The turn moved while the cover was up: lift it; the next frame opens a new handover if needed.
                runtimeUi?.FadeOutHotSeatHandover();
                handTrayRig?.SetCleared(false);
                return;
            }

            if (!BeginSeatSwitch(target, true))
            {
                runtimeUi?.FadeOutHotSeatHandover();
                handTrayRig?.SetCleared(false);
            }
        }

        // SETTINGS-EXIT (owner, 2026-11-26: the Settings exit is hidden behind the Console): the screen hand is a 3D tray 0.75 in
        // front of the camera over the bottom of the screen, so it draws over the Settings board's BACK button. While the board
        // is open the tray slides away (as for a hot-seat handover), and returns when it closes. Presentation only.
        private bool settingsClearedTray;

        private void UpdateSettingsTray()
        {
            bool open = runtimeUi != null && runtimeUi.IsTableSettingsOpen;
            if (open == settingsClearedTray) return;
            if (open)
            {
                if (handTrayRig == null || !handTrayRig.isActiveAndEnabled || seatSwitchPending || hotSeatHandoverOpen) return;
                settingsClearedTray = true;
                handTrayRig.SetCleared(true);
                return;
            }

            settingsClearedTray = false;
            if (!seatSwitchPending && !hotSeatHandoverOpen && seatRevealAt < 0f) handTrayRig?.SetCleared(false);
        }

        private void CloseHotSeatHandover()
        {
            hotSeatHandoverOpen = false;
            runtimeUi?.FadeOutHotSeatHandover();
            handTrayRig?.SetCleared(false);
        }

        // What happened since this player last had the screen: the latest lines of the shared log, and their hand.
        private string BuildHandoverSummary(PlayerId player)
        {
            handoverSummary.Clear();
            bool seenBefore = seatLeftAtLog.TryGetValue(player, out long from);
            if (!seenBefore) from = Math.Max(0L, handoverLogCount - 4);
            long start = Math.Max(Math.Max(from, handoverLogCount - HandoverSummaryLines), handoverLogCount - HandoverLogSize);
            if (handoverLogCount > from)
            {
                handoverSummary.Append(seenBefore ? "Since your last turn:" : "Lately:");
                if (start > from) handoverSummary.Append("\n• …");
                for (long i = start; i < handoverLogCount; i++)
                {
                    handoverSummary.Append("\n• ").Append(handoverLog[i % HandoverLogSize]);
                }
            }
            else
            {
                handoverSummary.Append(seenBefore ? "Nothing new since your last turn." : "Your first turn on this screen.");
            }

            string gained = HandGainText(player);
            if (gained.Length > 0) handoverSummary.Append("\n\n").Append(gained.TrimStart());
            return handoverSummary.ToString();
        }

        // " Your hand: +2 cards since your last turn." or empty.
        private string HandGainText(PlayerId player)
        {
            if (!seatLeftHandCount.TryGetValue(player, out int before)) return string.Empty;
            int gained = PlayerHandCount(player) - before;
            return gained > 0
                ? $" Your hand: +{gained} card{(gained == 1 ? string.Empty : "s")} since your last turn."
                : string.Empty;
        }

        private int PlayerHandCount(PlayerId player)
        {
            return TryGetGameSeat(player, out CartridgeSeat seat)
                && matchState.Containers.TryGetValue(seat.HandContainerId, out ContainerState hand)
                ? hand.Count
                : 0;
        }

        private void RememberSeatLeaving(PlayerId player)
        {
            if (player.IsEmpty) return;
            seatLeftAtLog[player] = handoverLogCount;
            seatLeftHandCount[player] = PlayerHandCount(player);
        }

        // Every message and banner goes into a short shared log the handover summarises.
        private void RecordHandoverLine(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            handoverLog[handoverLogCount % HandoverLogSize] = line;
            handoverLogRound[handoverLogCount % HandoverLogSize] = ActiveCartridge.CurrentRound;
            handoverLogCount++;
        }

        // Owner, 2026-10-26: the on-screen log shows only what happened in play ("Player 2 took Rush."), never table
        // or setup messages ("The table grew…"); those stay in the hot-seat summary. Games write here (GameplayLog).
        private readonly string[] gameplayLog = new string[HandoverLogSize];
        private readonly int[] gameplayLogRound = new int[HandoverLogSize];
        private long gameplayLogCount;

        /// <summary>A line for the on-screen log: one thing that happened in play, with what it means.</summary>
        internal void GameplayLog(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            // QA F2: a line written here and again for the same event replayed from the host is kept once.
            if (gameplayLogCount > 0 && string.Equals(gameplayLog[(gameplayLogCount - 1) % HandoverLogSize], line, StringComparison.Ordinal)) return;
            gameplayLog[gameplayLogCount % HandoverLogSize] = line;
            gameplayLogRound[gameplayLogCount % HandoverLogSize] = ActiveCartridge.CurrentRound;
            gameplayLogCount++;
            shownActivityLogCount = -1; // redrawn on the next frame
            ShowNews(line);
        }

        // Boards 7B and 14v2: the newest line also shows at the top centre for a few seconds (names in their colour).
        private readonly StringBuilder newsText = new StringBuilder(128);

        private void ShowNews(string line)
        {
            if (runtimeUi == null) return;
            newsText.Clear();
            AppendColourNames(newsText, line);
            Color dot = new Color(0.024f, 0.937f, 0.941f, 1f);
            int player = line.IndexOf("Player", StringComparison.Ordinal);
            if (player >= 0)
            {
                int seat = SeatNumberAfter(line, player + 6, out _);
                if (seat >= 0) dot = PlayerSeatColor(seat);
            }

            runtimeUi.ShowTableNews(newsText.ToString(), dot);
            // N1: a soft high tick with it, so news is heard as well as seen.
            EnsureCardSounds();
            if (tablePingClip != null && Time.unscaledTime - lastNewsSoundAt > NewsSoundGap)
            {
                lastNewsSoundAt = Time.unscaledTime;
                PlayTableSound(tablePingClip, NewsSoundVolume, NewsSoundPitch);
            }
        }

        private const float NewsSoundVolume = 0.35f;
        private const float NewsSoundPitch = 1.5f;
        private const float NewsSoundGap = 0.5f;
        private float lastNewsSoundAt = -10f;

        // F4: the "What happened" text, newest first, with the round each line happened in. Built only when the
        // log changes.
        private void RefreshActivityLog()
        {
            shownActivityLogCount = handoverLogCount;
            if (activityLogUnavailable || runtimeUi == null) return;
            activityLogText.Clear();
            long oldest = Math.Max(0L, gameplayLogCount - Math.Min(ActivityLogLines, HandoverLogSize));
            for (long i = gameplayLogCount - 1; i >= oldest; i--)
            {
                int slot = (int)(i % HandoverLogSize);
                if (activityLogText.Length > 0) activityLogText.Append('\n');
                int round = gameplayLogRound[slot];
                if (round > 0) activityLogText.Append("<color=#e0531f><b>R").Append(round).Append("</b></color>  ");
                // Owner, 2026-10-26 (V5 reference "Blue found a Key."): a player's name is written in their colour.
                AppendColourNames(activityLogText, gameplayLog[slot]);
            }

            if (activityLogText.Length == 0) activityLogText.Append("Nothing yet.");
            EnsureChatBound(); // CHAT-1: the Log's Chat tab sends here
            if (!runtimeUi.ShowActivityLog(activityLogText.ToString()))
            {
                activityLogUnavailable = true;
            }
        }

        // "Player 2 found a Key." -> "Player 2" in that seat's colour (the colour the player chose); a colour word
        // ("Blue", "RED") in its colour too. Whole words only, so "Redo" stays as it is.
        private static void AppendColourNames(StringBuilder text, string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            int start = 0;
            for (int i = 0; i <= line.Length; i++)
            {
                if (i < line.Length && char.IsLetter(line[i])) continue;
                int end = i;
                int seat = i - start == 6 && string.CompareOrdinal(line, start, "Player", 0, 6) == 0 ? SeatNumberAfter(line, i, out end) : -1;
                if (seat >= 0)
                {
                    text.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(PlayerSeatColor(seat))).Append('>')
                        .Append(line, start, end - start).Append("</color>");
                    i = end;
                    if (i < line.Length) text.Append(line[i]);
                    start = i + 1;
                    continue;
                }

                if (i > start)
                {
                    int colour = ColourWordIndex(line, start, i - start);
                    if (colour >= 0)
                    {
                        text.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(ColourByIndex(colour))).Append('>')
                            .Append(line, start, i - start).Append("</color>");
                    }
                    else
                    {
                        text.Append(line, start, i - start);
                    }
                }

                if (i < line.Length) text.Append(line[i]);
                start = i + 1;
            }
        }

        // "Player 3": the seat index (2) when a space and a number follow the word; end = just after the number.
        private static int SeatNumberAfter(string line, int wordEnd, out int end)
        {
            end = wordEnd;
            if (wordEnd + 1 >= line.Length || line[wordEnd] != ' ' || !char.IsDigit(line[wordEnd + 1])) return -1;
            int number = 0;
            int i = wordEnd + 1;
            while (i < line.Length && char.IsDigit(line[i]) && number < 100) number = (number * 10) + (line[i++] - '0');
            if (i < line.Length && char.IsLetter(line[i])) return -1;
            // QA F3 (2026-12-22): "Player 1 (2)" is a second player who also chose the name "Player 1", not seat 1: it
            // takes no seat's colour from its number.
            if (i + 1 < line.Length && line[i] == ' ' && line[i + 1] == '(') return -1;
            end = i;
            return number - 1;
        }

        private static int ColourWordIndex(string line, int start, int length)
        {
            for (int c = 0; c < SeatColourCount; c++)
            {
                string name = ColourNameByIndex(c);
                if (name.Length == length && string.Compare(line, start, name, 0, length, StringComparison.OrdinalIgnoreCase) == 0
                    && char.IsUpper(line[start]))
                {
                    return c;
                }
            }

            return -1;
        }

        internal void FeedbackLine(string message, FeedbackSeverity severity)
        {
            RecordHandoverLine(message);
            // Owner, 2026-10-24: the Log already shows the line; only warnings also pop up as a message.
            // B05/U05 (playtest: eliminated players got too little feedback): a loss (a player eliminated, a floor
            // lost) pops up too; routine lines stay in the log.
            if (severity == FeedbackSeverity.Warning || severity == FeedbackSeverity.Loss)
                runtimeUi.ShowFeedbackMessage(message, severity);
        }

        internal string PlayerLabel(PlayerId player)
        {
            string colour = TryGetSeatIndex(player, out int seat) ? $" ({PlayerColorName(seat)})" : string.Empty;
            return $"{FormatPlayerName(player)}{colour}";
        }

        // CART-1b: the seats of the game in play, from its cartridge (an Empty Table has none). A seat's number is
        // its place in the table's player layout.
        internal bool TryGetGameSeat(PlayerId player, out CartridgeSeat seat)
        {
            IReadOnlyList<CartridgeSeat> seats = TableSeats;
            if (!player.IsEmpty && matchState != null)
            {
                for (int i = 0; i < seats.Count; i++)
                {
                    if (matchState.Seats.TryGetValue(seats[i].SeatId, out SeatState state) && state.OccupantPlayerId == player)
                    {
                        seat = seats[i];
                        return true;
                    }
                }
            }

            seat = default;
            return false;
        }

        // "Player 2": the seat a player sits in; a player without a seat is a participating player.
        // MP-2: online, the name the seat's player plays under.
        internal string FormatPlayerName(PlayerId player) =>
            TryGetGameSeat(player, out CartridgeSeat seat)
                ? OnlinePlayerName(player) ?? $"Player {seat.LayoutSeatIndex + 1}"
                : "Participating Player";

        // How many cards a draw from this deck can take: the deck's cards, up to the room in the hand it fills.
        internal int AvailableDrawableCount(ContainerId sourceDeckContainerId)
        {
            if (matchState == null
                || !matchState.Containers.TryGetValue(sourceDeckContainerId, out ContainerState deck)
                || !matchState.Containers.TryGetValue(DrawTargetHandFor(sourceDeckContainerId), out ContainerState hand))
            {
                return 0;
            }

            int handSpace = hand.Capacity == 0
                ? deck.Count
                : Math.Max(0, hand.Capacity - hand.Count);
            return Math.Min(deck.Count, handSpace);
        }

        // The cards left in a deck the game deals from itself (0 for any other deck).
        internal int AvailableAssistedDeckCount(ContainerId deckId) =>
            ActiveCartridge.IsAssistedControllerDeck(deckId) && matchState != null
                ? matchState.GetContainer(deckId).Count
                : 0;

        // Any pawn held or dragged (for the hint's console note when it is not the turn player's). Polled each
        // frame; no allocation.
        internal bool IsAnyPawnHeld(out TabletopObjectId pawnId)
        {
            pawnId = TabletopObjectId.Empty;
            if (interactionStateMachine != null
                && interactionStateMachine.Phase == TabletopInteractionPhase.DraggingObject
                && matchState != null
                && matchState.Pawns.ContainsKey(interactionStateMachine.ActiveObjectId))
            {
                pawnId = interactionStateMachine.ActiveObjectId;
                return true;
            }

            for (int i = 0; i < Registry.pawnViews.Count; i++)
            {
                PawnView view = Registry.pawnViews[i];
                if (view != null && view.IsBound && view.PhysicalObject != null && view.PhysicalObject.IsHeld)
                {
                    pawnId = view.ObjectId;
                    return true;
                }
            }

            return false;
        }

        // True while the turn player holds their own seat's pawn (dragged or lifted). Polled each frame; no allocation.
        internal bool IsTurnPawnHeld()
        {
            if (!ActiveCartridge.IsPlayerTurnOpen
                || !TryGetGameSeat(ActiveCartridge.TurnPlayerId, out CartridgeSeat seat)
                || seat.PawnId.IsEmpty)
            {
                return false;
            }

            if (interactionStateMachine != null
                && interactionStateMachine.Phase == TabletopInteractionPhase.DraggingObject
                && interactionStateMachine.ActiveObjectId == seat.PawnId)
            {
                return true;
            }

            for (int i = 0; i < Registry.pawnViews.Count; i++)
            {
                PawnView view = Registry.pawnViews[i];
                if (view == null || !view.IsBound || view.ObjectId != seat.PawnId) continue;
                if (view.PhysicalObject != null && view.PhysicalObject.IsHeld) return true;
            }

            return false;
        }

        // True while a Player turn belongs to someone whose hand is not the screen hand.
        private bool ScreenHandBehindTurn()
        {
            PlayerId turn = ActiveCartridge.TurnPlayerId;
            return templateContext != null
                && !turn.IsEmpty // rules v1.151126: a player turn, or the Buy Phase's buyer (empty in a Floor turn)
                && turn != localPlayerId
                && turn != handSeatSyncFailedFor;
        }

        // The hand a draw from this deck fills: the deck owner's hand (a Console's Controller Deck belongs to
        // its seat), otherwise the screen hand.
        internal ContainerId DrawTargetHandFor(ContainerId deckId)
        {
            IReadOnlyList<CartridgeSeat> seats = ActiveCartridge.Seats;
            if (seats.Count > 0
                && matchState != null
                && matchState.Containers.TryGetValue(deckId, out ContainerState deck))
            {
                for (int i = 0; i < seats.Count; i++)
                {
                    CartridgeSeat seat = seats[i];
                    // A deck shared by every seat (TABLE-1) fills this screen's hand.
                    if (!deck.OwnerSeatId.IsEmpty
                        && (seat.ControllerDeckId == deckId || deck.OwnerSeatId == seat.SeatId))
                    {
                        return seat.HandContainerId;
                    }
                }
            }

            return handContainerId;
        }

        // " to Player 2 (RED)'s hand" when the hand is not this screen's hand; empty otherwise.
        internal string ToHandSuffix(ContainerId handId)
        {
            return handId == handContainerId ? string.Empty : $" to {HandOwnerName(handId)}'s hand";
        }

        internal string HandOwnerName(ContainerId handId)
        {
            IReadOnlyList<CartridgeSeat> seats = ActiveCartridge.Seats;
            if (matchState != null)
            {
                for (int i = 0; i < seats.Count; i++)
                {
                    if (seats[i].HandContainerId == handId)
                    {
                        PlayerId owner = matchState.GetSeat(seats[i].SeatId).OccupantPlayerId;
                        string colour = TryGetSeatIndex(owner, out int seat) ? $" ({PlayerColorName(seat)})" : string.Empty;
                        return $"{FormatPlayerName(owner)}{colour}";
                    }
                }
            }

            return "the";
        }
    }
}
