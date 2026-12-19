using System.Collections.Generic;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Events;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Definitions;
using ConsoleCards.Games.TrapFloor;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.Views;
using static ConsoleCards.Presentation.Composition.TabletopComposition;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// Friends played from the Console (owner, 2026-12-20: "friends card be played when the player use them in the
    /// console, like just like how action and reactions were being used"): Mystery Box draws 3 Console Cards now (the
    /// hand may go past 10); Call-A-Friend gives up to 3 Console Cards to another player; The Bargain brings one collapsed
    /// tile back face down; Buddy Boots, an Action, moves the pawn to another player's tile. On the player's own turn,
    /// once (the card goes on the Ability discard pile in Full, never back into the Ability deck). The choices are asked
    /// here; the use goes to the table as one command (TrapFloorUseAbilityCommand). Event-time only.
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        // ---------- Can it work now? ----------

        // Called by CanUseAbilityNow once the turn rules passed. What the Friend would do now, or why not.
        private bool CanUseFriendNow(TrapFloorAbilityEffect effect, PlayerId player, out string what)
        {
            if (!TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup))
            {
                what = "Your seat was not found.";
                return false;
            }

            switch (effect)
            {
                case TrapFloorAbilityEffect.MysteryBox:
                    if (!host.matchState.Containers.TryGetValue(setup.ControllerDeckId, out ContainerState deck) || deck.Count == 0)
                    {
                        what = "The Console Card deck is empty: keep Mystery Box for later.";
                        return false;
                    }

                    what = $"Draw {TrapFloorAbilityResolutionService.MysteryBoxDraw} Console Cards now (your hand may go past 10).";
                    return true;
                case TrapFloorAbilityEffect.CallAFriend:
                    if (ConsoleCardsInHand(player).Count == 0)
                    {
                        what = "You have no Console Cards in your hand to give.";
                        return false;
                    }

                    what = $"Pick another player, then up to {TrapFloorAbilityResolutionService.CallAFriendMaxCards} of your Console "
                        + "Cards to give them.";
                    return true;
                case TrapFloorAbilityEffect.Bargain:
                    if (BargainTiles().Count == 0)
                    {
                        what = "No tile has collapsed yet: keep The Bargain for later.";
                        return false;
                    }

                    what = "Pick a collapsed tile: it comes back to the floor face down (a Trap on it triggers again).";
                    return true;
                default: // Buddy Boots
                    if (!TryReadPawnTile(setup.PawnId, out _))
                    {
                        what = "Buddy Boots is used from a floor tile: put your pawn on the floor first.";
                        return false;
                    }

                    what = "Instead of moving: go to another player's tile (their tiles light up).";
                    return true;
            }
        }

        // The Console Cards in the player's hand (not Abilities, not floor tiles), in hand order.
        private List<TabletopObjectId> ConsoleCardsInHand(PlayerId player)
        {
            List<TabletopObjectId> cards = new List<TabletopObjectId>(12);
            if (!TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !host.matchState.Containers.TryGetValue(setup.HandContainerId, out ContainerState hand))
                return cards;
            for (int i = 0; i < hand.Count; i++)
            {
                TabletopObjectId id = hand.GetObjectAt(i);
                if (TrapFloorTemplateFactory.IsAbilityDeckCardId(id)
                    || host.trapFloorTemplate.TryGetFloorCardState(host.matchState, id, out _))
                    continue;
                cards.Add(id);
            }

            return cards;
        }

        // The collapsed tiles The Bargain may bring back (a taken Key or prize is not one).
        private List<TabletopObjectId> BargainTiles()
        {
            List<TabletopObjectId> tiles = new List<TabletopObjectId>(4);
            if (host.trapFloorCollapseState == null) return tiles;
            IReadOnlyList<TrapFloorCollapsedFloorState> collapsed = host.trapFloorCollapseState.CollapsedFloors;
            for (int i = 0; i < collapsed.Count; i++)
                if (!collapsed[i].IsTakenPrize) tiles.Add(collapsed[i].FloorCardId);
            return tiles;
        }

        // ---------- The choices ----------

        private void AskBargainTile(ConsoleCardInserted insertion, CardDefinition definition)
        {
            PlayerId user = insertion.ActorPlayerId;
            List<TabletopObjectId> holes = BargainTiles();
            List<FocusedCardOptionModel> options = new List<FocusedCardOptionModel>(holes.Count);
            for (int i = 0; i < holes.Count; i++)
            {
                if (!host.trapFloorTemplate.TryGetFloorCardState(host.matchState, holes[i], out TrapFloorFloorCardState floor)) continue;
                options.Add(new FocusedCardOptionModel(holes[i], floor.Content.DisplayName, $"Floor {floor.Coordinate}", FloorArt(holes[i]), true));
            }

            if (options.Count == 0)
            {
                host.FeedbackLine("The Bargain — no tile has collapsed yet. It stays in your Console.", FeedbackSeverity.Warning);
                return;
            }

            ShowSelectionFor(user, new FocusedCardSelectionModel(
                "THE BARGAIN — WHICH TILE COMES BACK?",
                "Pick one collapsed tile. It goes back into its place on the floor, face down.",
                "A Trap on it triggers again when a pawn lands on it.",
                "Bring it back",
                options,
                1,
                selected => selected.Count == 1,
                selected =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    SubmitAbilityUse(insertion, definition, TrapFloorAbilityEffect.Bargain,
                        new[] { selected[0] }, null, PlayerId.Empty, null);
                },
                () =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    host.FeedbackLine("The Bargain stays in your Console; nothing was used.", FeedbackSeverity.Info);
                },
                "Not now"));
        }

        private void AskCallAFriendPlayer(ConsoleCardInserted insertion, CardDefinition definition)
        {
            PlayerId user = insertion.ActorPlayerId;
            List<FocusedCardOptionModel> options = new List<FocusedCardOptionModel>(3);
            List<PlayerId> players = new List<PlayerId>(3);
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition setup = host.trapFloorTemplate.Players[i];
                if (!host.matchState.Seats.TryGetValue(setup.SeatId, out var seat)
                    || seat.OccupantPlayerId.IsEmpty
                    || seat.OccupantPlayerId == user)
                    continue;
                // The option's ID is the player's pawn (an option needs an object ID; it maps back to the player).
                options.Add(new FocusedCardOptionModel(setup.PawnId, FormatPlayerShortName(seat.OccupantPlayerId),
                    WinMode == TrapFloorWinMode.TeamPlay ? TeamWithPartner(seat.OccupantPlayerId) : "Player", null, true));
                players.Add(seat.OccupantPlayerId);
            }

            if (options.Count == 0)
            {
                host.FeedbackLine("Call-A-Friend — there is no other player. It stays in your Console.", FeedbackSeverity.Warning);
                return;
            }

            ShowSelectionFor(user, new FocusedCardSelectionModel(
                "CALL-A-FRIEND — WHO GETS THE CARDS?",
                $"Pick the player. Next you pick up to {TrapFloorAbilityResolutionService.CallAFriendMaxCards} of your Console Cards.",
                "The cards go into their hand.",
                "Next",
                options,
                1,
                selected => selected.Count == 1,
                selected =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    PlayerId target = PlayerId.Empty;
                    for (int i = 0; i < options.Count; i++)
                        if (options[i].CardId == selected[0]) target = players[i];
                    AskCallAFriendCards(insertion, definition, target);
                },
                () =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    host.FeedbackLine("Call-A-Friend stays in your Console; nothing was used.", FeedbackSeverity.Info);
                },
                "Not now"));
        }

        private void AskCallAFriendCards(ConsoleCardInserted insertion, CardDefinition definition, PlayerId target)
        {
            PlayerId user = insertion.ActorPlayerId;
            List<TabletopObjectId> cards = ConsoleCardsInHand(user);
            List<FocusedCardOptionModel> options = new List<FocusedCardOptionModel>(cards.Count);
            for (int i = 0; i < cards.Count; i++)
            {
                if (!host.matchState.Cards.TryGetValue(cards[i], out CardInstanceState card)
                    || !host.TryGetAuthoredCardDefinition(card.BaseState.DefinitionId, out CardDefinition cardDefinition))
                    continue;
                options.Add(new FocusedCardOptionModel(cards[i], cardDefinition.DisplayName, "Console Card", host.FrontArt(cardDefinition), true));
            }

            int most = System.Math.Min(TrapFloorAbilityResolutionService.CallAFriendMaxCards, options.Count);
            if (most == 0)
            {
                host.FeedbackLine("Call-A-Friend — you have no Console Cards to give. It stays in your Console.", FeedbackSeverity.Warning);
                return;
            }

            ShowSelectionFor(user, new FocusedCardSelectionModel(
                $"CALL-A-FRIEND — GIVE TO {FormatPlayerShortName(target).ToUpperInvariant()}",
                $"Pick 1 to {most} of your Console Cards.",
                "They go into that player's hand.",
                "Give",
                options,
                most,
                selected => selected.Count >= 1 && selected.Count <= most,
                selected =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    SubmitAbilityUse(insertion, definition, TrapFloorAbilityEffect.CallAFriend,
                        null, null, target, new List<TabletopObjectId>(selected).ToArray());
                },
                () =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    host.FeedbackLine("Call-A-Friend stays in your Console; nothing was used.", FeedbackSeverity.Info);
                },
                "Not now"));
        }

        // ---------- The result (the user's computer, and every other one through OnAbilityUsed) ----------

        // here: the user's own computer (it also moves a Bargain tile back into its cell; that move goes to the others).
        private void ShowFriendResult(PlayerId user, TrapFloorAbilityEffect effect, TrapFloorAbilityTileChanges tiles, PlayerId target, bool here)
        {
            string who = FormatPlayerShortName(user);
            if (effect == TrapFloorAbilityEffect.BuddyBoots)
            {
                RefreshMovementAssistancePresentation();
                ShowPickLine($"BUDDY BOOTS — {who}: move your pawn to a lit tile (another player's tile).");
                return;
            }

            if (tiles == null) return;
            if (effect == TrapFloorAbilityEffect.MysteryBox || effect == TrapFloorAbilityEffect.CallAFriend)
            {
                if (TryGetTrapFloorPlayerSetup(user, out TrapFloorPlayerSetupDefinition from))
                {
                    host.ViewSync.SyncContainer(from.ControllerDeckId);
                    host.ViewSync.SyncContainer(from.HandContainerId);
                }

                if (!target.IsEmpty && TryGetTrapFloorPlayerSetup(target, out TrapFloorPlayerSetupDefinition to))
                    host.ViewSync.SyncContainer(to.HandContainerId);
                host.RefreshAcceptedCardFaces();
                ShowPickLine(effect == TrapFloorAbilityEffect.MysteryBox
                    ? $"{who} used Mystery Box: drew {tiles.Cards.Count} Console Card{(tiles.Cards.Count == 1 ? string.Empty : "s")}."
                    : $"{who} used Call-A-Friend: gave {tiles.Cards.Count} Console Card{(tiles.Cards.Count == 1 ? string.Empty : "s")} "
                        + $"to {FormatPlayerShortName(target)}.");
                return;
            }

            // The Bargain: the tile turns face down and, on the user's computer, goes back into its cell.
            for (int i = 0; i < tiles.Restored.Count; i++)
            {
                TabletopObjectId tile = tiles.Restored[i];
                if (!host.Registry.TryGetCardView(tile, out CardView view) || !view.IsBound) continue;
                view.ApplyAcceptedState();
                host.BeginCardFlipTurn(view);
                if (here
                    && host.trapFloorTemplate.TryGetFloorCardState(host.matchState, tile, out TrapFloorFloorCardState floor)
                    && host.trapFloorTemplate.TryGetHomeCellPose(floor.Coordinate, out TabletopPose home)
                    && view.BoundState != null
                    && view.BoundState.ContainerId.IsEmpty)
                {
                    UnityEngine.Vector3 fromPosition = view.transform.position;
                    UnityEngine.Quaternion fromRotation = view.transform.rotation;
                    if (host.MoveLoosePiece(view, view.BoundState, home))
                        view.PhysicalObject?.GlideFrom(fromPosition, fromRotation, CollapsedGlideSeconds, 0f);
                }

                string at = host.trapFloorTemplate.TryGetFloorCardState(host.matchState, tile, out TrapFloorFloorCardState back)
                    ? back.Coordinate.ToString()
                    : "its place";
                ShowPickLine($"{who} used The Bargain: the tile at {at} is back on the floor, face down.");
            }

            host.RefreshCardContentVisibility();
            RefreshMovementAssistancePresentation();
        }
    }
}
