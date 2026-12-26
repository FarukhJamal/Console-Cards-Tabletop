using System;
using System.Collections.Generic;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.Results;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Events;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Definitions;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.GameTemplates.Definitions;
using ConsoleCards.Games.TrapFloor;
using ConsoleCards.Presentation.Interaction;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.Views;
using static ConsoleCards.Presentation.Composition.TabletopComposition;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// Using Abilities is the player's choice, with help (owner's choices 2026-10-20):
    /// <list type="bullet">
    /// <item>Putting an Ability card into the Console asks first: what it would do right now (or why it cannot, and
    /// when it can), its cost, and <b>Use</b> / <b>Not now</b>. The card stays in the slot either way.</item>
    /// <item>When a trap the player revealed is waiting and the player holds a Reaction that can stop it (Check, Dodge,
    /// Shield; in the hand, beside the Console or in a Console slot), the game offers it: on the reveal, in the turn
    /// menu and before End Turn applies the trap. The player can always let it happen.</item>
    /// <item>Using an Ability the player owns is free (owner, 2026-10-21, as in the playtest: buying it is the payment).
    /// It is used from a Console slot; a card in the hand goes into a free slot of the player's Console first.</item>
    /// </list>
    /// Event-time only; nothing here runs per frame.
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        // A card the player chose to use: when it lands in a Console slot it is used at once (no question).
        private TabletopObjectId abilityUseOnInsertCardId;

        private static bool IsAssistedAbility(TrapFloorAbilityEffect effect) =>
            effect == TrapFloorAbilityEffect.Disarm
            || effect == TrapFloorAbilityEffect.Shield
            || effect == TrapFloorAbilityEffect.Dodge
            || effect == TrapFloorAbilityEffect.Rush
            || effect == TrapFloorAbilityEffect.Check
            || effect == TrapFloorAbilityEffect.Jump // rules v1.151126, step 5
            || effect == TrapFloorAbilityEffect.SafeSearch
            || effect == TrapFloorAbilityEffect.Insurance
            || effect == TrapFloorAbilityEffect.Lasso
            || TrapFloorAbilityResolutionService.IsFriendEffect(effect); // Friends (owner, 2026-12-20)

        // An Ability the game helps to use: one activated in a Console slot, or Insurance, which acts by itself (its card
        // is not activated on insert, so the Fall Trap's Reaction offer never listed it: owner's test, 2026-12-23).
        private static bool IsHeldAbility(CardDefinition definition, TrapFloorAbilityEffect effect) =>
            IsAssistedAbility(effect)
            && (definition.ConsoleBehavior == ConsoleCardBehavior.ActivateOnInsert || effect == TrapFloorAbilityEffect.Insurance);

        private static bool IsReaction(TrapFloorAbilityEffect effect) =>
            effect == TrapFloorAbilityEffect.Check
            || effect == TrapFloorAbilityEffect.Dodge
            || effect == TrapFloorAbilityEffect.Shield
            || effect == TrapFloorAbilityEffect.Insurance; // owner, 2026-12-23: offered on a waiting Fall Trap

        // ---------- Can it work now? ----------

        // Whether this Ability would do something now for the player, and what (or why not, and when it will).
        private bool CanUseAbilityNow(
            TrapFloorAbilityEffect effect,
            TabletopObjectId cardId,
            PlayerId player,
            out string what)
        {
            // Step 5: Insurance acts by itself; a Lasso is a teammate's, on the turn player's waiting Trap.
            if (effect == TrapFloorAbilityEffect.Insurance)
            {
                // Owner, 2026-12-23: a Fall Trap makes the tile collapse, so Insurance saves the player from it too.
                if (host.trapFloorTurnState != null
                    && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                    && host.trapFloorTurnState.ActivePlayerId == player
                    && host.trapFloorAbilityResolutionState != null
                    && !host.trapFloorAbilityResolutionState.IsSpentSaveCard(cardId)
                    && TryGetWaitingFallTrap(player, out TrapFloorTrapResolutionRecord fall)
                    && !host.trapFloorAbilityResolutionState.IsFallSaveDeclined(player, fall.FloorCardId, cardId))
                {
                    what = $"{fall.Content.DisplayName} would drop you through the floor. Insurance saves you: you stay on the "
                        + "tile and the Insurance is used.";
                    return true;
                }

                what = "Insurance is used by itself: when you would fall (a Fall Trap, your tile collapses, or a Spring or "
                    + "Crane drops you onto a hole), you are saved and it is discarded.";
                return false;
            }

            if (effect == TrapFloorAbilityEffect.Lasso) return CanUseLassoNow(cardId, player, out what);

            if (host.trapFloorTurnState == null
                || host.trapFloorAbilityResolutionState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || host.trapFloorTurnState.ActivePlayerId != player)
            {
                what = "Abilities are used on your own turn.";
                return false;
            }

            if (host.trapFloorAbilityResolutionState.HasAbilityActivatedThisTurn(
                    cardId,
                    player,
                    host.trapFloorTurnState.CurrentRound))
            {
                what = "This card was already used this turn.";
                return false;
            }

            // Rules v1.151126: a turn is a move or an Action; no Reaction after an Action (Full refuses, Reminders reminds).
            string turnRule = MoveOrActionProblem(cardId, player);
            if (turnRule != null && AssistRules.Enforces(AssistRule.PawnMoveRules))
            {
                what = turnRule;
                return false;
            }

            if (TrapFloorAbilityResolutionService.IsFriendEffect(effect)) return CanUseFriendNow(effect, player, out what);

            if (effect == TrapFloorAbilityEffect.Rush)
            {
                what = "Move exactly 3 tiles in a straight line (they light up), never over a hole, instead of your normal move.";
                return true;
            }

            // Rules v1.151126, step 5.
            if (effect == TrapFloorAbilityEffect.Jump || effect == TrapFloorAbilityEffect.SafeSearch)
                return CanUseFloorActionNow(effect, player, out what);
            if (effect == TrapFloorAbilityEffect.Disarm)
            {
                bool engineer = TrapFloorAbilityRules.SpecialOf(host.matchState, host.trapFloorTemplate, player)
                    == TrapFloorAvatarSpecial.Engineer;
                what = engineer
                    ? "Pick 1 or 2 floor tiles next to each other to disarm. Then click a triggered (face-up) Trap next to them "
                        + "to rearm it (up to 2, one for each Trap disarmed). A tile that is not a Trap: no effect, and the turn is used."
                    : "Pick any floor tile to disarm. Then click a triggered (face-up) Trap next to it to rearm it (it turns "
                        + "back face down). A tile that is not a Trap: no effect, and the turn is used.";
                return true;
            }

            // SHIELD-ALL (owner, 2026-11-26): Shield stops ANY triggered trap (the Fall Trap too), not only one with an applied effect.
            bool needsConsequence = false;
            if (!TryGetWaitingTrap(player, needsConsequence, out TrapFloorTrapResolutionRecord trap))
            {
                what = effect == TrapFloorAbilityEffect.Shield
                    ? "Shield stops what a trap you revealed would do to you. Keep it until a trap is waiting; "
                        + "the game will offer it then."
                    : $"{effect} works on a trap you revealed that is still waiting. Keep it until then; "
                        + "the game will offer it.";
                return false;
            }

            string name = trap.Content.DisplayName;
            switch (effect)
            {
                case TrapFloorAbilityEffect.Check:
                    what = $"{name} becomes harmless: it hurts no one.";
                    break;
                case TrapFloorAbilityEffect.Dodge:
                    what = $"Step off {name} to an adjacent tile (they light up), so it does not hit you.";
                    break;
                case TrapFloorAbilityEffect.Shield:
                    what = $"Blocks what {name} would do to you ({TrapEffectText(trap.Content.TrapEffect)}).";
                    break;
                default:
                    what = $"Disarms {name}.";
                    break;
            }

            return true;
        }

        // The newest Fall Trap waiting for this player (owner, 2026-12-23: Insurance saves from it).
        private bool TryGetWaitingFallTrap(PlayerId player, out TrapFloorTrapResolutionRecord trap)
        {
            return TryGetWaitingTrap(player, true, out trap)
                && trap.Content.TrapEffect == TrapFloorTrapEffectCategory.EliminateForCurrentRound;
        }

        // The newest trap waiting for this player (with an effect the game applies, when asked).
        private bool TryGetWaitingTrap(PlayerId player, bool needsConsequence, out TrapFloorTrapResolutionRecord trap)
        {
            trap = null;
            if (host.trapFloorAbilityResolutionState == null) return false;
            IReadOnlyList<TrapFloorTrapResolutionRecord> records = host.trapFloorAbilityResolutionState.TrapRecords;
            for (int i = records.Count - 1; i >= 0; i--)
            {
                TrapFloorTrapResolutionRecord record = records[i];
                if (record.AffectedPlayerId == player
                    && record.IsPending
                    && (!needsConsequence || record.Content.HasSupportedAssistedTrapEffect))
                {
                    trap = record;
                    return true;
                }
            }

            return false;
        }

        // ---------- The question when a card goes into the Console ----------

        private void OfferAbilityOnInsert(ConsoleCardInserted insertion, CardDefinition definition)
        {
            if (host.runtimeUi == null) return;
            TrapFloorAbilityEffect effect = TrapFloorAbilityResolutionService.ResolveEffect(definition.EffectMetadata);
            // USE-1 (owner, 2026-10-22: "why can't I use my Ability when I didn't move"): the turn is judged by the
            // Console's owner, not by the seat shown on screen (one screen plays every seat).
            PlayerId player = insertion.ConsoleOwnerPlayerId.IsEmpty ? insertion.ActorPlayerId : insertion.ConsoleOwnerPlayerId;
            bool usable = CanUseAbilityNow(effect, insertion.CardInstanceId, player, out string what);
            string name = definition.DisplayName;
            string title = $"USE {name.ToUpperInvariant()}?";
            string status = usable ? "You own it, so using it costs nothing." : "It stays in your Console.";
            TabletopObjectId cardId = insertion.CardInstanceId;
            List<FocusedCardOptionModel> options = new List<FocusedCardOptionModel>(1)
            {
                new FocusedCardOptionModel(
                    cardId,
                    name,
                    usable ? "Ready" : "Not now",
                    host.FrontArt(definition),
                    usable,
                    true),
            };
            ShowSelectionFor(player, new FocusedCardSelectionModel(
                title,
                what,
                status,
                "Use",
                options,
                1,
                selected => usable && selected.Count == 1,
                selected =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    BeginAbilityUse(cardId, definition);
                },
                () =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    host.ShowMessage(usable
                        ? $"{name} stays in your Console; nothing was used."
                        : $"{name} stays in your Console. The game offers it when it can help.");
                },
                usable ? "Not now" : "OK"));
        }

        // ---------- The offer when a trap is waiting ----------

        // How many Reactions the player holds that would stop the waiting trap now.
        internal int CountUsableReactions(PlayerId player)
        {
            List<TabletopObjectId> cards = new List<TabletopObjectId>(4);
            List<CardDefinition> definitions = new List<CardDefinition>(4);
            CollectHeldAbilities(player, true, cards, definitions);
            int count = 0;
            for (int i = 0; i < cards.Count; i++)
            {
                TrapFloorAbilityEffect effect = TrapFloorAbilityResolutionService.ResolveEffect(definitions[i].EffectMetadata);
                if (CanUseAbilityNow(effect, cards[i], player, out _))
                {
                    count++;
                }
            }

            return count;
        }

        // The Reactions the player holds, each with what it would do and its cost; pick one, or let the trap happen.
        internal void ShowReactionOffer(PlayerId player)
        {
            if (host.runtimeUi == null) return;
            List<TabletopObjectId> cards = new List<TabletopObjectId>(4);
            List<CardDefinition> definitions = new List<CardDefinition>(4);
            CollectHeldAbilities(player, true, cards, definitions);
            TryGetWaitingTrap(player, false, out TrapFloorTrapResolutionRecord trap);
            List<FocusedCardOptionModel> options = new List<FocusedCardOptionModel>(cards.Count);
            Dictionary<TabletopObjectId, CardDefinition> byCard = new Dictionary<TabletopObjectId, CardDefinition>();
            for (int i = 0; i < cards.Count; i++)
            {
                CardDefinition definition = definitions[i];
                TrapFloorAbilityEffect effect = TrapFloorAbilityResolutionService.ResolveEffect(definition.EffectMetadata);
                bool usable = CanUseAbilityNow(effect, cards[i], player, out _);
                options.Add(new FocusedCardOptionModel(
                    cards[i],
                    definition.DisplayName,
                    usable ? "Can stop it" : "Cannot help now",
                    host.FrontArt(definition),
                    usable));
                byCard[cards[i]] = definition;
            }

            if (options.Count == 0)
            {
                host.ShowMessage("You hold no Reaction (Check, Dodge, Shield, Insurance) right now.");
                return;
            }

            string trapName = trap != null ? trap.Content.DisplayName : "The trap";
            string effectText = trap != null ? TrapEffectText(trap.Content.TrapEffect) : string.Empty;
            ShowSelectionFor(player, new FocusedCardSelectionModel(
                $"{trapName.ToUpperInvariant()} IS WAITING",
                $"If it applies: {effectText} Pick a Reaction to stop it: Check makes it harmless, Dodge steps you "
                    + "off it, Shield blocks what it does, Insurance saves you from a Fall Trap.",
                PlayAssist.Level == PlayAssistLevel.Full
                    ? "Or let it happen: End Turn applies it."
                    : "Or let it happen: choose Apply (its popup, the turn menu or the tile's menu).",
                "Use",
                options,
                1,
                selected => selected.Count == 1 && IsOfferOptionUsable(player, selected[0], byCard),
                selected =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    if (selected.Count == 1 && byCard.TryGetValue(selected[0], out CardDefinition chosen))
                    {
                        BeginAbilityUse(selected[0], chosen);
                    }
                },
                () =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    DeclineFallTrapInsurance(player); // owner, 2026-12-23: "Let it happen" does not use the Insurance
                    host.ShowMessage(PlayAssist.Level == PlayAssistLevel.Full // P8A batch 4 (RM-2)
                        ? $"{trapName} still waits; End Turn applies it. Use a Reaction from the turn menu until then."
                        : $"{trapName} still waits. Choose Apply in the turn menu or the tile's menu; End Turn does not apply it.");
                },
                "Let it happen"));
        }

        private bool IsOfferOptionUsable(
            PlayerId player,
            TabletopObjectId cardId,
            Dictionary<TabletopObjectId, CardDefinition> byCard)
        {
            if (!byCard.TryGetValue(cardId, out CardDefinition definition)) return false;
            TrapFloorAbilityEffect effect = TrapFloorAbilityResolutionService.ResolveEffect(definition.EffectMetadata);
            return CanUseAbilityNow(effect, cardId, player, out _);
        }

        // The Ability cards the player holds: in the hand, beside the Console, in the Console's slots.
        private void CollectHeldAbilities(
            PlayerId player,
            bool reactionsOnly,
            List<TabletopObjectId> cards,
            List<CardDefinition> definitions)
        {
            if (host.matchState == null || !TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)) return;
            CollectAbilitiesIn(setup.HandContainerId, reactionsOnly, cards, definitions);
            CollectAbilitiesIn(setup.ActionAbilityAreaContainerId, reactionsOnly, cards, definitions);
            CollectAbilitiesIn(setup.MainSlotContainerId, reactionsOnly, cards, definitions);
            for (int i = 0; i < setup.SideSlotContainerIds.Count; i++)
            {
                CollectAbilitiesIn(setup.SideSlotContainerIds[i], reactionsOnly, cards, definitions);
            }

            // LOOSE-REACTION: an Ability bought from the Buy Phase draw stays lying beside its buyer's Console, out of any
            // pile (P8A); it is held too, so a bought Shield, Dodge or Check is offered when a trap is waiting.
            foreach (KeyValuePair<TabletopObjectId, CardInstanceState> pair in host.matchState.Cards)
            {
                if (!TrapFloorAbilityRules.IsLooseAbilityOf(host.matchState, host.trapFloorTemplate, player, pair.Key, pair.Value)
                    || !host.TryGetAuthoredCardDefinition(pair.Value.BaseState.DefinitionId, out CardDefinition definition))
                {
                    continue;
                }

                TrapFloorAbilityEffect effect = TrapFloorAbilityResolutionService.ResolveEffect(definition.EffectMetadata);
                if (!IsHeldAbility(definition, effect) || (reactionsOnly && !IsReaction(effect))) continue;
                cards.Add(pair.Key);
                definitions.Add(definition);
            }
        }

        private void CollectAbilitiesIn(
            ContainerId containerId,
            bool reactionsOnly,
            List<TabletopObjectId> cards,
            List<CardDefinition> definitions)
        {
            if (containerId.IsEmpty || !host.matchState.Containers.TryGetValue(containerId, out ContainerState container)) return;
            for (int i = 0; i < container.Count; i++)
            {
                TabletopObjectId cardId = container.GetObjectAt(i);
                if (!host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card)
                    || !host.TryGetAuthoredCardDefinition(card.BaseState.DefinitionId, out CardDefinition definition))
                {
                    continue;
                }

                TrapFloorAbilityEffect effect = TrapFloorAbilityResolutionService.ResolveEffect(definition.EffectMetadata);
                if (!IsHeldAbility(definition, effect) || (reactionsOnly && !IsReaction(effect))) continue;
                cards.Add(cardId);
                definitions.Add(definition);
            }
        }

        // ---------- Using ----------

        // The player chose to use this card: it is used now (owning it is enough; buying was the payment).
        private void BeginAbilityUse(TabletopObjectId cardId, CardDefinition definition)
        {
            // Owner, 2026-12-23: Insurance on a waiting Fall Trap applies the Trap now, and the rules save the player with it.
            if (TrapFloorAbilityResolutionService.ResolveEffect(definition.EffectMetadata) == TrapFloorAbilityEffect.Insurance
                && host.trapFloorTurnState != null
                && TryGetWaitingFallTrap(host.trapFloorTurnState.ActivePlayerId, out TrapFloorTrapResolutionRecord fall))
            {
                ResolveTrapFloorTrap(fall.FloorCardId);
                return;
            }

            UseAbilityCard(cardId, definition);
        }

        // Uses the card from a Console slot: where it already is, or a free slot it is put into first.
        private void UseAbilityCard(TabletopObjectId cardId, CardDefinition definition)
        {
            TrapFloorAbilityEffect effect = TrapFloorAbilityResolutionService.ResolveEffect(definition.EffectMetadata);
            // Step 5: a Lasso is used by the teammate who holds it, not by the turn player.
            PlayerId player = effect == TrapFloorAbilityEffect.Lasso
                ? HolderOf(cardId)
                : host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty;
            if (!TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card))
            {
                host.ShowMessage("That Ability cannot be used now.");
                return;
            }

            ContainerId slot = card.BaseState.ContainerId;
            if (IsConsoleSlotOf(setup, slot))
            {
                ActivateAbility(
                    new ConsoleCardInserted(
                        new DomainEventContext(host.matchState.Id, host.matchState.Revision),
                        player,
                        cardId,
                        card.BaseState.DefinitionId,
                        player,
                        slot),
                    definition,
                    effect);
                return;
            }

            // In the hand or beside the Console: into a free slot of the Console, where it is used as it lands.
            ContainerId free = FreeConsoleSlot(setup);
            abilityUseOnInsertCardId = cardId;
            if (free.IsEmpty
                || host.TransferCoordinator == null
                || !host.Registry.TryGetCardView(cardId, out CardView view)
                || (!host.TransferCoordinator.Transfer(view, CardDropTarget.ForContainer(free)).Succeeded
                    && !MoveCardAs(player, cardId, card.BaseState.ContainerId, free)))
            {
                // Could not place it: the player puts it in; it is used as it lands.
                host.ShowMessage($"Put {definition.DisplayName} into your Console to use it.");
                return;
            }

            if (abilityUseOnInsertCardId == cardId)
            {
                // It landed without being used (no Console event): use it from there.
                abilityUseOnInsertCardId = TabletopObjectId.Empty;
                if (host.matchState.Cards.TryGetValue(cardId, out CardInstanceState placed)
                    && IsConsoleSlotOf(setup, placed.BaseState.ContainerId))
                {
                    UseAbilityCard(cardId, definition);
                }
            }
        }

        private static bool IsConsoleSlotOf(TrapFloorPlayerSetupDefinition setup, ContainerId containerId)
        {
            if (containerId.IsEmpty) return false;
            if (containerId == setup.MainSlotContainerId) return true;
            for (int i = 0; i < setup.SideSlotContainerIds.Count; i++)
            {
                if (setup.SideSlotContainerIds[i] == containerId) return true;
            }

            return false;
        }

        // The first empty side slot, then the Main slot (D3: it is kept for the Avatar the player chooses); empty when
        // every slot is taken.
        // The transfer coordinator moves cards as this screen's seat, so a card held by another seat played on this computer
        // (a teammate's Lasso, a used Insurance) would not move. It is moved as its holder instead.
        private bool MoveCardAs(PlayerId player, TabletopObjectId cardId, ContainerId from, ContainerId to)
        {
            if (player.IsEmpty || !host.IsPlayerOnThisComputer(player)) return false;
            TransferCardResult moved = host.TableAuthority.Submit<TransferCardCommand, TransferCardResult>(
                new TransferCardCommand(host.CreateCommandContext(player), cardId, from, to, null));
            if (!moved.Succeeded) return false;
            if (!from.IsEmpty) host.ViewSync.SyncContainer(from);
            host.ViewSync.SyncContainer(to);
            host.RefreshAcceptedCardFaces();
            return true;
        }

        private ContainerId FreeConsoleSlot(TrapFloorPlayerSetupDefinition setup)
        {
            for (int i = 0; i < setup.SideSlotContainerIds.Count; i++)
            {
                if (IsEmptySlot(setup.SideSlotContainerIds[i])) return setup.SideSlotContainerIds[i];
            }

            if (IsEmptySlot(setup.MainSlotContainerId)) return setup.MainSlotContainerId;
            return ContainerId.Empty;
        }

        private bool IsEmptySlot(ContainerId containerId) =>
            !containerId.IsEmpty
            && host.matchState.Containers.TryGetValue(containerId, out ContainerState slot)
            && slot.Count == 0;

        // ---------- ABIL-DECK: buying from the table (owner, 2026-10-21) ----------
        // On their turn a player draws 3 from the shared Ability deck (shown in a popup; the cards stay in the deck
        // until bought), pays for any they want (the usual Hand → Console payment, then Confirm Payment) and keeps
        // those; the rest go back and the deck is shuffled when the turn ends. One draw per turn. Event-time only.
        internal const int AbilityOfferSize = 3;
        private readonly List<TabletopObjectId> abilityOffer = new List<TabletopObjectId>(AbilityOfferSize);
        // P8A (owner, 2026-11-08, as at the real table): this turn's draw lies dealt face up beside the buyer's Console,
        // locked (it is bought, never picked up into a hand); what is not bought goes back into the deck at End Turn.
        private readonly HashSet<TabletopObjectId> dealtOffer = new HashSet<TabletopObjectId>();
        private bool dealingAbilityOffer; // DRAW3-DEAL: true while DealAbilityOffer moves the cards out

        // A card of this turn's draw that can still be bought: still in the deck, or dealt and still lying out.
        // R4: a dealt card is for sale only while nobody owns it (the purchase gives it its owner).
        private bool IsOfferCardAvailable(ContainerState deck, TabletopObjectId cardId) =>
            deck.Contains(cardId)
            || (dealtOffer.Contains(cardId) && host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card)
                && card.BaseState.ContainerId.IsEmpty && card.BaseState.OwnerPlayerId.IsEmpty)
            || IsUnboughtInOwnConsole(cardId);

        // Owner, 2026-11-12 (Free): a drawn Ability deck card nobody has bought, put by the turn player into one of
        // their own Console slots: that is how a player chooses it by hand.
        internal bool IsUnboughtInOwnConsole(TabletopObjectId cardId)
        {
            if (!TrapFloorTemplateFactory.IsAbilityDeckCardId(cardId) || host.trapFloorTurnState == null
                || !host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card) || !card.BaseState.OwnerPlayerId.IsEmpty
                || card.BaseState.ContainerId.IsEmpty
                || !TryGetTrapFloorPlayerSetup(BuyerId, out TrapFloorPlayerSetupDefinition setup)) // Buy Phase: the buyer here
            {
                return false;
            }

            for (int i = 0; i < setup.SideSlotContainerIds.Count; i++)
                if (setup.SideSlotContainerIds[i] == card.BaseState.ContainerId) return true;
            return false;
        }

        // Deals this turn's draw out of the deck: face up, locked, in a row beside the buyer's Console (one Undo step).
        private void DealAbilityOffer(ContainerState deck, PlayerId buyer)
        {
            if (!TryGetTrapFloorPlayerSetup(buyer, out TrapFloorPlayerSetupDefinition setup)) return;
            TabletopPose basePose = setup.AbilityOverflowPose;
            double radians = basePose.RotationDegrees * Math.PI / 180d;
            double acrossX = Math.Sin(radians), acrossY = Math.Cos(radians);
            double alongX = Math.Cos(radians), alongY = -Math.Sin(radians);
            // Owner, 2026-11-10: separate cards clear of the Console and the turn cartridge, sliding out of the deck.
            List<TableCoordinate> spots = new List<TableCoordinate>(abilityOffer.Count);
            bool placed = host.TryAbilityDealSpots(buyer, abilityOffer.Count, spots);
            var starts = host.CaptureCardTransforms(new List<TabletopObjectId>(abilityOffer)); // only the dealt cards slide
            List<TabletopObjectId> notDealt = null; // DRAW3-SYNC (2026-11-26): ids of the pick that did not land (event-time, made only on a refusal)
            bool batch = !host.undoBatchActive;
            if (batch) host.SessionService.BeginUndoBatch();
            dealingAbilityOffer = true; // DRAW3-DEAL: see SyncDrawWithTable
            // DRAWFIX (owner test, 2026-12-21): a joined computer sends the whole deal to the host as one step. Sent one
            // command at a time, the host's physics committed a first place for each card before its lock arrived, and
            // that commit did not fit this computer's table, where the card was already locked (a whole table every draw).
            host.BeginCommandGroup();
            try
            {
                for (int i = 0; i < abilityOffer.Count; i++)
                {
                    TabletopObjectId cardId = abilityOffer[i];
                    if (!deck.Contains(cardId))
                    {
                        (notDealt ?? (notDealt = new List<TabletopObjectId>(AbilityOfferSize))).Add(cardId); // DRAW3-SYNC: taken before this deal
                        continue;
                    }

                    TableCoordinate at = placed
                        ? spots[i]
                        : new TableCoordinate(
                            basePose.Position.X - (acrossX * 1.3d) + (alongX * i * 0.6d),
                            basePose.Position.Y - (acrossY * 1.3d) + (alongY * i * 0.6d));
                    TabletopPose pose = new TabletopPose(at, basePose.RotationDegrees, basePose.Layer, basePose.LocalOrder + i);
                    TransferCardResult moved = host.TableAuthority.Submit<TransferCardCommand, TransferCardResult>(
                        new TransferCardCommand(host.CreateCommandContext(buyer), cardId, deck.Id, ContainerId.Empty, pose));
                    if (!moved.Succeeded)
                    {
                        (notDealt ?? (notDealt = new List<TabletopObjectId>(AbilityOfferSize))).Add(cardId); // DRAW3-SYNC: refused
                        continue;
                    }

                    host.TableAuthority.Submit<FlipCardCommand, FlipCardResult>(new FlipCardCommand(host.CreateCommandContext(buyer), cardId, CardFace.FaceUp));
                    // Full keeps the draw where it was dealt (locked); Reminders and Free leave the cards in the players' hands
                    // to handle (owner, 2026-11-12: "players retain control over physical card handling").
                    if (PlayAssist.Level == PlayAssistLevel.Full)
                        host.TableAuthority.Submit<SetObjectLockedCommand, CommandResult>(new SetObjectLockedCommand(host.CreateCommandContext(buyer), cardId, true));
                    dealtOffer.Add(cardId);
                    host.PresentAcceptedObject(cardId);
                }
            }
            finally
            {
                host.EndCommandGroup();
                dealingAbilityOffer = false;
                if (batch) host.SessionService.EndUndoBatch();
            }

            // DRAW3-SYNC (2026-11-26, online: "Draw 3 showed only 2 choices"): a card that was refused (or already taken) is not
            // part of this buyer's draw; the panel lists only what landed. Counts only: never a hidden card's name.
            if (notDealt != null)
            {
                for (int i = 0; i < notDealt.Count; i++) abilityOffer.Remove(notDealt[i]);
                UnityEngine.Debug.Log($"[Abilities] DRAW3-SYNC: {notDealt.Count} of the draw's cards could not be dealt (taken or refused); {abilityOffer.Count} are listed.");
            }

            UnityEngine.Debug.Log($"[Abilities] DRAW3-AUDIT: dealt {abilityOffer.Count} for {buyer} (online {host.IsOnlineTable}, Buy Phase {IsBuyPhase}); deck now {deck.Count}.");
            host.ViewSync.SyncContainer(deck.Id);
            host.RefreshAcceptedCardFaces();
            host.SlideCards(starts, AbilityDealSlideSeconds, AbilityDealStagger);
        }

        private const float AbilityDealSlideSeconds = 0.45f;
        private const float AbilityDealStagger = 0.12f;

        internal bool HasDrawLyingOut() => !PlayAssist.IsFree && FindDrawLyingOut().Count > 0;

        // P8A audit (reconnect / rebuild): the draw is known from the table, not only from this computer's memory.
        private List<TabletopObjectId> FindDrawLyingOut()
        {
            List<TabletopObjectId> found = new List<TabletopObjectId>();
            if (host.matchState == null || host.trapFloorTemplate == null || !host.IsAbilityDeck(host.trapFloorTemplate.AbilityDeckId)) return found;
            foreach (KeyValuePair<TabletopObjectId, CardInstanceState> pair in host.matchState.Cards)
            {
                CardInstanceState card = pair.Value;
                // R4 (owner, 2026-11-12): by the table's own state, never by place or lock: a card of the Ability deck, out of
                // every pile, face up, that nobody owns (a bought card has its buyer as owner; starting Abilities, prizes
                // and Shop copies are not Ability deck cards).
                if (!TrapFloorTemplateFactory.IsAbilityDeckCardId(pair.Key)) continue;
                if (!card.BaseState.ContainerId.IsEmpty || !card.BaseState.OwnerPlayerId.IsEmpty || card.Face != CardFace.FaceUp) continue;
                if (TryGetDeckCardDefinition(pair.Key, out _)) found.Add(pair.Key);
            }

            return found;
        }

        private bool SyncedDraw()
        {
            SyncDrawWithTable();
            return true;
        }

        // P8A audit (Undo): the turn's draw as the table now shows it. Undo of the deal puts the cards back in the deck:
        // the draw is then forgotten, so Draw 3 deals again (the same cards, the deck order is restored). Undo of End
        // Buying puts them back out: they are this turn's draw again.
        private void SyncDrawWithTable()
        {
            // DRAW3-DEAL (owner, 2026-12-20, online guest: "drew 3 on the table, shows only one"; log "3 -> 1 cards"): the
            // deal itself refreshes the status UI after each card, and that refresh synced the draw with the table while the
            // other picks were still in the deck: they were dropped from the list (and from the deal loop). No sync mid-deal.
            if (dealingAbilityOffer) return;
            if (!IsAbilityOfferTurn() || !TryGetAbilityDeck(out ContainerState deck)) return;
            List<TabletopObjectId> lying = FindDrawLyingOut();
            // Rules v1.151126: online, every player's Buy Phase draw lies out at once; only this computer's own counts here.
            // DRAW3-SYNC (2026-11-26): this buyer's own draw is what lies beside THEIR Console (or what this computer dealt), not
            // only the ids this computer picked from its deck: the panel lists the cards that really landed (a card another
            // computer's step moved, or one this computer's pick missed, is listed; another buyer's is not).
            bool online = IsBuyPhase && host.IsOnlineTable;
            if (online)
            {
                TryGetTrapFloorPlayerSetup(abilityOfferPlayer, out TrapFloorPlayerSetupDefinition buyerSetup);
                lying.RemoveAll(cardId => !IsDrawBesideBuyer(cardId, buyerSetup));
            }

            if (lying.Count > 0)
            {
                foreach (TabletopObjectId cardId in lying) dealtOffer.Add(cardId);
                if (online) RebuildOfferFromLanded(deck, lying);
                return;
            }

            if (dealtOffer.Count == 0) return;
            foreach (TabletopObjectId cardId in dealtOffer)
                if (!deck.Contains(cardId)) return;
            dealtOffer.Clear();
            abilityOffer.Clear();
            abilityOfferTurnState = null;
            abilityOfferRound = -1;
            abilityOfferPlayer = PlayerId.Empty;
        }

        // DRAW3-SYNC (2026-11-26): a card of the draw lying out is this buyer's when this computer dealt it, or when it lies
        // nearer to this buyer's Console than to any other player's (the deal puts each draw beside its buyer's Console).
        // Event-time only.
        private bool IsDrawBesideBuyer(TabletopObjectId cardId, TrapFloorPlayerSetupDefinition buyerSetup)
        {
            if (dealtOffer.Contains(cardId)) return true;
            if (buyerSetup == null || host.trapFloorTemplate == null
                || !host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card))
            {
                return false;
            }

            TableCoordinate at = card.BaseState.Pose.Position;
            double nearest = double.MaxValue;
            double own = double.MaxValue;
            IReadOnlyList<TrapFloorPlayerSetupDefinition> players = host.trapFloorTemplate.Players;
            for (int i = 0; i < players.Count; i++)
            {
                TableCoordinate console = players[i].AbilityOverflowPose.Position;
                double dx = at.X - console.X;
                double dy = at.Y - console.Y;
                double distance = (dx * dx) + (dy * dy);
                if (distance < nearest) nearest = distance;
                if (players[i].PawnId == buyerSetup.PawnId) own = distance;
            }

            return own <= nearest + 1e-6d; // a tie (consoles not placed apart) keeps the old "every draw lying out" reading
        }

        // DRAW3-SYNC (2026-11-26): the draw this buyer's panel lists = what landed beside their Console. A pick still in the
        // deck never landed; a pick lying out that is not this buyer's went to another buyer. A pick that left the deck for a
        // Console slot or the buyer (bought) stays, so DRAW3-ONCE still knows the draw was made. Event-time only.
        private void RebuildOfferFromLanded(ContainerState deck, List<TabletopObjectId> landed)
        {
            int listedBefore = abilityOffer.Count;
            for (int i = abilityOffer.Count - 1; i >= 0; i--)
            {
                TabletopObjectId id = abilityOffer[i];
                bool lyingElsewhere = !landed.Contains(id)
                    && host.matchState.Cards.TryGetValue(id, out CardInstanceState card)
                    && card.BaseState.ContainerId.IsEmpty
                    && card.BaseState.OwnerPlayerId.IsEmpty;
                if (deck.Contains(id) || lyingElsewhere)
                {
                    UnityEngine.Debug.Log($"[Abilities] DRAW3-AUDIT: list drops card {ShortId(id)}: {DescribeDrawCard(id, deck)}.");
                    abilityOffer.RemoveAt(i);
                }
            }

            for (int i = 0; i < landed.Count; i++)
            {
                if (!abilityOffer.Contains(landed[i])) abilityOffer.Add(landed[i]);
            }

            if (abilityOffer.Count != listedBefore)
                UnityEngine.Debug.Log($"[Abilities] DRAW3-SYNC: the draw's list now follows the table ({listedBefore} -> {abilityOffer.Count} cards).");
        }

        // DRAW3-AUDIT (owner, 2026-12-20: "Draw 3 still lists 2"): why a card of the draw is not listed. Reasons only and a
        // short id: a drawn card lies face up (public), and a card still in the deck is never named. Event-time only.
        private string DescribeDrawCard(TabletopObjectId cardId, ContainerState deck)
        {
            if (deck != null && deck.Contains(cardId)) return "still in the Ability deck";
            if (!host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card)) return "not on this table";
            string why = string.Empty;
            if (!TrapFloorTemplateFactory.IsAbilityDeckCardId(cardId)) why += "not an Ability deck card (starting Ability, Shop copy or floor card); ";
            if (!card.BaseState.ContainerId.IsEmpty) why += "in a container; ";
            if (!card.BaseState.OwnerPlayerId.IsEmpty) why += $"owned by {card.BaseState.OwnerPlayerId}; ";
            if (card.Face != CardFace.FaceUp) why += "face down; ";
            if (!TryGetDeckCardDefinition(cardId, out _)) why += "not for sale; ";
            if (!dealtOffer.Contains(cardId)) why += "not dealt by this computer; ";
            return why.Length == 0 ? "no reason found (lies out, face up, nobody's)" : why.TrimEnd(' ', ';');
        }

        private static string ShortId(TabletopObjectId id) => id.Value.ToString("N").Substring(0, 8);

        // Takes a draw that lies out as this turn's (so a reconnected player can still buy from it or End Buying, and
        // Draw 3 never deals a second row).
        private bool AdoptDrawLyingOut()
        {
            if (host.trapFloorTurnState == null) return false;
            List<TabletopObjectId> lying = FindDrawLyingOut();
            if (lying.Count == 0) return false;
            abilityOffer.Clear();
            dealtOffer.Clear();
            foreach (TabletopObjectId cardId in lying)
            {
                abilityOffer.Add(cardId);
                dealtOffer.Add(cardId);
            }

            abilityOfferTurnState = host.trapFloorTurnState;
            abilityOfferRound = host.trapFloorTurnState.CurrentRound;
            abilityOfferPlayer = BuyerId;
            return true;
        }

        // End Turn: what was not bought goes back into the deck (the deck is then shuffled).
        private void ReturnDealtOffer(PlayerId owner, bool alsoOthersLyingOut = true)
        {
            // P8A audit: what this computer dealt, and any draw it did not deal that still lies out (dealt by the turn
            // player's computer before a reconnect, or held only there), so nothing stays locked on the table.
            // Rules v1.151126: a player's Done Buying returns only their own draw (the others may still be buying).
            if (alsoOthersLyingOut) foreach (TabletopObjectId lying in FindDrawLyingOut()) dealtOffer.Add(lying);
            if (dealtOffer.Count == 0 || !TryGetAbilityDeck(out ContainerState deck)) return;
            // END-TURN-RETURN: End Turn with no draw this turn (abilityOfferPlayer empty) can still find a draw lying out
            // (a guest's, left after a rejoin); the clean-up then runs as this computer's player, like End Buying does.
            if (owner.IsEmpty) owner = host.localPlayerId;
            if (owner.IsEmpty) return;
            var starts = host.CaptureCardTransforms(dealtOffer);
            int returned = 0;
            bool batch = !host.undoBatchActive;
            if (batch) host.SessionService.BeginUndoBatch();
            // DRAWFIX (owner test, 2026-12-21): one step for the host too (see DealAbilityOffer): freed, face down and back
            // in the deck with no physics step of the host's between them (its rest for the freed card did not fit this
            // computer's table, where the card was already in the deck: a whole table at every Skip Buy Phase).
            host.BeginCommandGroup();
            try
            {
                foreach (TabletopObjectId cardId in dealtOffer)
                {
                    if (!host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card) || !card.BaseState.ContainerId.IsEmpty) continue;
                    if (!card.BaseState.OwnerPlayerId.IsEmpty) continue; // R4: bought (it has an owner): it stays the buyer's
                    CommandContext context = host.CreateCommandContext(owner);
                    if (card.BaseState.IsUserLocked) host.TableAuthority.Submit<SetObjectLockedCommand, CommandResult>(new SetObjectLockedCommand(context, cardId, false));
                    // Owner, 2026-11-12: face down before it goes back into the deck (the deck is hidden).
                    if (card.Face != CardFace.FaceDown)
                        host.TableAuthority.Submit<FlipCardCommand, FlipCardResult>(new FlipCardCommand(host.CreateCommandContext(owner), cardId, CardFace.FaceDown));
                    TransferCardResult back = host.TableAuthority.Submit<TransferCardCommand, TransferCardResult>(TransferCardCommand.ToContainer(host.CreateCommandContext(owner), cardId, ContainerId.Empty, deck.Id));
                    if (back.Succeeded) returned++;
                }
            }
            finally
            {
                host.EndCommandGroup();
                if (batch) host.SessionService.EndUndoBatch();
            }

            dealtOffer.Clear();
            host.ViewSync.SyncContainer(deck.Id);
            host.RefreshAcceptedCardFaces();
            host.AnimateCardsQueued(starts, 0.06f); // into the deck (not a loose body); P-3: one after another
            // The deck is shuffled once, after what was returned (End Buying, or End Turn when buying was not ended; a
            // second call finds nothing to return and does not shuffle again).
            if (returned > 0 && deck.Count > 1) host.ShuffleDeck(deck.Id);
        }
        private TrapFloorTurnState abilityOfferTurnState;
        private int abilityOfferRound = -1;
        private PlayerId abilityOfferPlayer;

        // The deck card being paid for (the Shop's payment flow then buys that card out of the deck).
        internal TabletopObjectId pendingDeckCardId;

        // The same turn: the same turn state, or (owner, 2026-11-10: a client's draw never opened its window) the copy
        // of it a table rebuild hands back (an Undo step, a table received from the host) for the same game.
        private bool IsAbilityOfferTurn() =>
            host.trapFloorTurnState != null
            && abilityOfferTurnState != null
            && (ReferenceEquals(abilityOfferTurnState, host.trapFloorTurnState) || abilityOfferTurnState.MatchId.Equals(host.trapFloorTurnState.MatchId))
            && abilityOfferRound == host.trapFloorTurnState.CurrentRound
            && abilityOfferPlayer == BuyerId; // Buy Phase: the player buying on this computer

        private bool TryGetAbilityDeck(out ContainerState deck)
        {
            deck = null;
            return host.trapFloorTemplate != null
                && !host.trapFloorTemplate.AbilityDeckId.IsEmpty
                && host.matchState != null
                && host.matchState.Containers.TryGetValue(host.trapFloorTemplate.AbilityDeckId, out deck);
        }

        // The turn menu's entry: draw 3, or reopen this turn's draw while some of it is left.
        internal bool TryGetAbilityOfferAction(out string label)
        {
            label = null;
            // Rules v1.151126 (owner, 2026-11-16): Abilities are drawn only in the Buy Phase, by the player buying here.
            if (host.trapFloorTurnState == null
                || !IsBuyPhase
                || BuyerId.IsEmpty
                || !TryGetAbilityDeck(out ContainerState deck))
            {
                return false;
            }

            if (IsAbilityOfferTurn())
            {
                int left = CountOfferStillInDeck(deck);
                if (left == 0) return false;
                label = $"Ability Draw ({left} to buy)";
                return true;
            }

            if (deck.Count == 0 && AbilityDiscardCount() == 0) return false;
            label = AbilityDrawButtonLabel; // designer feedback 08: the blue button beside Done Buying
            return true;
        }

        private int CountOfferStillInDeck(ContainerState deck)
        {
            int count = 0;
            for (int i = 0; i < abilityOffer.Count; i++)
            {
                if (IsOfferCardAvailable(deck, abilityOffer[i])) count++;
            }

            return count;
        }

        // P8A (owner, 2026-11-08): the same draw of 3 for a player on another computer (a private guest). Fills this
        // turn's offer from the top of the Ability deck as OpenAbilityOffer does and names what was drawn (for sale only).
        internal bool TryPrepareAbilityOfferFor(PlayerId player, out List<string> drawnStableIds)
        {
            drawnStableIds = new List<string>(AbilityOfferSize);
            if (PlayAssist.IsFree) return false; // owner, 2026-11-12: Free draws by hand
            if (player.IsEmpty || host.trapFloorTurnState == null || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || host.trapFloorTurnState.ActivePlayerId != player
                || IsPaymentBlocking()
                || !TryGetAbilityDeck(out ContainerState deck))
            {
                return false;
            }

            if (!IsAbilityOfferTurn())
            {
                if (deck.Count < AbilityOfferSize && AbilityDiscardCount() > 0 && RefillAbilityDeckFromDiscard(deck)) return false; // R4: asked of the host
                PickTopOfAbilityDeck(deck);
                abilityOfferTurnState = host.trapFloorTurnState;
                abilityOfferRound = host.trapFloorTurnState.CurrentRound;
                abilityOfferPlayer = host.trapFloorTurnState.ActivePlayerId;
                DealAbilityOffer(deck, player);
            }

            for (int i = 0; i < abilityOffer.Count; i++)
            {
                if (IsOfferCardAvailable(deck, abilityOffer[i]) && TryGetDeckCardDefinition(abilityOffer[i], out CardDefinitionData definition))
                    drawnStableIds.Add(definition.StableId);
            }

            return drawnStableIds.Count > 0;
        }

        // A card of this turn's draw (still in the Ability deck) that the turn player buys: its id, else empty.
        internal TabletopObjectId PeekAbilityOfferCard(PlayerId player, string cardDefinitionStableId)
        {
            if (player.IsEmpty || !IsAbilityOfferTurn() || abilityOfferPlayer != player || !TryGetAbilityDeck(out ContainerState deck)) return TabletopObjectId.Empty;
            for (int i = 0; i < abilityOffer.Count; i++)
            {
                if (IsOfferCardAvailable(deck, abilityOffer[i]) && TryGetDeckCardDefinition(abilityOffer[i], out CardDefinitionData definition)
                    && string.Equals(definition.StableId, cardDefinitionStableId, StringComparison.Ordinal))
                    return abilityOffer[i];
            }

            return TabletopObjectId.Empty;
        }

        internal void OpenAbilityOffer()
        {
            host.ContextMenus.CloseContextMenu();
            if (IsPaymentBlocking())
            {
                host.ShowMessage("Finish or cancel the current payment first.");
                return;
            }

            if (host.trapFloorTurnState != null && !IsBuyPhase)
            {
                host.ShowMessage("Abilities are drawn and bought in the Buy Phase (before round 1 and after every collapse).");
                return;
            }

            if (host.trapFloorTurnState != null && AvatarChoicePending())
            {
                host.ShowMessage("Choose your Avatar first (or Later)."); // AVATAR-FIRST
                return;
            }

            if (host.trapFloorTurnState != null && BuyerId.IsEmpty)
            {
                host.ShowMessage("You have finished buying: the others are still buying."); // Buy Phase
                return;
            }

            if (host.trapFloorTurnState != null && host.HasOnline && host.Online.IsPrivateHost
                && host.Online.IsPlayerOnAnotherComputer(host.trapFloorTurnState.ActivePlayerId))
            {
                host.ShowMessage("It is another player's turn: they draw their Abilities on their own computer.");
                return;
            }

            if (!TryGetAbilityDeck(out ContainerState deck)) return;
            if (PlayAssist.IsFree)
            {
                // Owner, 2026-11-12: in Free nothing is drawn for the player.
                host.ShowMessage("Free: draw Ability cards by hand. To buy one, put it in your Console with its payment, then CONFIRM PAYMENT.");
                return;
            }

            SyncDrawWithTable();
            // DRAW3-ONCE (owner, 2026-11-26): a buyer draws their 3 Abilities once per Buy Phase. Asking again once the whole
            // draw is bought (nothing left to open) draws nothing and says so; a draw with cards left still reopens.
            if (IsBuyPhase && IsAbilityOfferTurn() && abilityOffer.Count > 0 && CountOfferStillInDeck(deck) == 0)
            {
                host.ShowMessage("You already drew your 3 Ability Cards this Buy Phase.");
                return;
            }

            // Online, several players' draws lie out in the Buy Phase: one lying out is not necessarily this player's.
            if (!IsAbilityOfferTurn() && !(IsBuyPhase && host.IsOnlineTable) && AdoptDrawLyingOut())
            {
                ShowAbilityOffer(deck); // P8A: this turn's draw already lies out (dealt before a reconnect, a rebuild)
                return;
            }

            if (!IsAbilityOfferTurn())
            {
                // TABLE-1: when the Ability deck runs out, the discard pile is shuffled into it.
                if (deck.Count < AbilityOfferSize && AbilityDiscardCount() > 0 && RefillAbilityDeckFromDiscard(deck)) return; // R4: asked of the host

                PickTopOfAbilityDeck(deck);

                abilityOfferTurnState = host.trapFloorTurnState;
                abilityOfferRound = host.trapFloorTurnState.CurrentRound;
                abilityOfferPlayer = BuyerId;
                DealAbilityOffer(deck, abilityOfferPlayer);
                // Owner, 2026-11-10: the cards slide out first; the window opens once they lie in front of the player.
                host.StartCoroutine(ShowAbilityOfferAfterDeal());
                return;
            }

            ShowAbilityOffer(deck);
        }

        // The top 3 of the deck (the top is the last card). DRAW3-AUDIT (owner, 2026-12-20): only the deck's own cards that
        // nobody owns; a stray card left in the deck (by hand, or by an older build) is skipped, as the window could not
        // list it.
        private void PickTopOfAbilityDeck(ContainerState deck)
        {
            abilityOffer.Clear();
            for (int i = deck.Count - 1; i >= 0 && abilityOffer.Count < AbilityOfferSize; i--)
            {
                TabletopObjectId top = deck.GetObjectAt(i);
                if (!TrapFloorTemplateFactory.IsAbilityDeckCardId(top)
                    || !host.matchState.Cards.TryGetValue(top, out CardInstanceState topCard)
                    || !topCard.BaseState.OwnerPlayerId.IsEmpty)
                {
                    UnityEngine.Debug.Log($"[Abilities] DRAW3-AUDIT: skipped a card in the Ability deck that is not one of its own ({ShortId(top)}).");
                    continue;
                }

                abilityOffer.Add(top);
            }
        }

        private System.Collections.IEnumerator ShowAbilityOfferAfterDeal()
        {
            // P-3: the window opens once the queued deal slides have ended.
            yield return new UnityEngine.WaitForSecondsRealtime(UnityEngine.Mathf.Max(host.CardSlidesDoneIn(), AbilityDealSlideSeconds) + 0.1f);
            bool turn = IsAbilityOfferTurn();
            bool deckFound = TryGetAbilityDeck(out ContainerState deck);
            if (turn && deckFound && IsBuyPhase && host.IsOnlineTable) SyncDrawWithTable(); // DRAW3-SYNC: list what really landed
            int left = deckFound ? CountOfferStillInDeck(deck) : 0;
            bool paying = IsPaymentBlocking();
            if (turn && !paying && left > 0) ShowAbilityOffer(deck);
            else UnityEngine.Debug.Log($"[Abilities] The draw's window did not open: same turn {turn}, payment open {paying}, cards to buy {left} of {abilityOffer.Count}.");
        }

        // P8A (owner, 2026-11-10: "a way to end the buying phase"): the turn player is done buying; what is left of this
        // turn's draw slides back into the deck now (no second draw this turn; the deck is shuffled at End Turn).
        internal bool CanEndAbilityBuying() =>
            !PlayAssist.IsFree
            && SyncedDraw()
            && IsAbilityOfferTurn()
            && dealtOffer.Count > 0
            && TryGetAbilityDeck(out ContainerState deck)
            && CountOfferStillInDeck(deck) > 0
            && host.IsPlayerOnThisComputer(abilityOfferPlayer)
            && !(host.HasOnline && host.Online.IsPrivateGuest);

        internal void EndAbilityBuying()
        {
            host.ContextMenus.CloseContextMenu();
            if (!CanEndAbilityBuying()) return;
            if (IsPaymentBlocking())
            {
                host.ShowMessage("Finish or cancel the current payment first.");
                return;
            }

            host.runtimeUi?.CloseActionAbilityPurchase();
            ReturnDealtOffer(abilityOfferPlayer);
            host.ShowMessage("Buying is over for this turn: the rest went back into the Ability deck. Move, then End Turn.");
            RefreshTrapFloorStatusUi();
        }

        // The buying step's line for the turn guidance (the HUD names it SHOP PHASE), while this turn's draw lies out.
        internal bool IsAbilityBuyingOpen() =>
            !PlayAssist.IsFree
            && SyncedDraw()
            && IsAbilityOfferTurn() && dealtOffer.Count > 0 && TryGetAbilityDeck(out ContainerState deck) && CountOfferStillInDeck(deck) > 0;

        // P8A (owner, 2026-11-08): this turn's draw shows in the Shop window, on every computer the same way: only the
        // drawn Abilities, each with its cost and whether the Hand can pay; Buy runs the Shop's own payment for that card.
        private void ShowAbilityOffer(ContainerState deck)
        {
            PlayerId buyer = BuyerId;
            if (host.runtimeUi == null) return;
            List<ActionAbilityPurchaseOption> catalog = BuildActionAbilityPurchaseOptions();
            var options = new List<ActionAbilityPurchaseOption>(AbilityOfferSize);
            var drawn = new List<TabletopObjectId>(AbilityOfferSize);
            foreach (TabletopObjectId card in abilityOffer)
            {
                if (!IsOfferCardAvailable(deck, card) || !TryGetDeckCardDefinition(card, out CardDefinitionData definition))
                {
                    UnityEngine.Debug.Log($"[Abilities] DRAW3-AUDIT: window leaves out card {ShortId(card)}: {DescribeDrawCard(card, deck)}.");
                    continue;
                }
                ActionAbilityPurchaseOption option = catalog.Find(entry => entry.CardDefinitionStableId == definition.StableId);
                if (option == null)
                {
                    UnityEngine.Debug.Log($"[Abilities] DRAW3-AUDIT: window leaves out card {ShortId(card)}: not in the Shop list.");
                    continue;
                }
                options.Add(option);
                drawn.Add(card);
            }

            if (drawn.Count == 0)
            {
                host.ShowMessage("Nothing left in this turn's Ability draw.");
                RefreshTrapFloorStatusUi();
                return;
            }

            host.runtimeUi.ShowAbilityDraw(
                options,
                index =>
                {
                    TabletopObjectId card = drawn[index];
                    if (buyer != BuyerId || !IsAbilityOfferTurn() || !abilityOffer.Contains(card)
                        || !TryGetAbilityDeck(out ContainerState currentDeck) || !IsOfferCardAvailable(currentDeck, card))
                    {
                        host.runtimeUi?.SetActionAbilityPurchaseStatus("That card is no longer in this turn's draw.");
                        return;
                    }

                    BeginDeckPurchase(card);
                },
                IsBuyPhase ? FinishBuying : CanEndAbilityBuying() ? EndAbilityBuying : null,
                IsBuyPhase ? "Skip Buy Phase" : "Done Buying");
        }

        // The game's card behind a deck card (its cost and name).
        private bool TryGetDeckCardDefinition(TabletopObjectId cardId, out CardDefinitionData definition)
        {
            definition = null;
            if (!host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card)) return false;
            IReadOnlyList<CardDefinitionData> cards = host.trapFloorTemplate.GameDefinition.Cards;
            for (int i = 0; i < cards.Count; i++)
            {
                if (Guid.TryParse(cards[i].StableId, out Guid id)
                    && new ObjectDefinitionId(id) == card.BaseState.DefinitionId)
                {
                    definition = cards[i];
                    return TrapFloorShop.IsForSale(definition);
                }
            }

            return false;
        }

        // Owner, 2026-11-12 (Free, and any level where a drawn card is not locked): a drawn Ability put into the turn
        // player's own Console is chosen for buying; the existing payment then asks for its price (cards in the Console,
        // CONFIRM PAYMENT). An unbought card is never used as an Ability.
        internal bool BeginPurchaseOfInsertedCard(TabletopObjectId cardId, PlayerId actor)
        {
            if (!IsUnboughtInOwnConsole(cardId)) return false;
            if (host.trapFloorTurnState == null || actor != BuyerId || !host.IsPlayerOnThisComputer(actor))
            {
                host.ShowMessage("That Ability is not bought yet: only the player buying now can buy it.");
                return true;
            }

            if (IsPaymentBlocking())
            {
                if (pendingDeckCardId != cardId) host.ShowMessage("Finish or cancel the current payment first.");
                return true;
            }

            BeginDeckPurchase(cardId);
            return true;
        }

        private void BeginDeckPurchase(TabletopObjectId cardId)
        {
            if (!TryGetDeckCardDefinition(cardId, out CardDefinitionData definition)) return;
            host.runtimeUi?.CloseFocusedCardSelection();
            pendingDeckCardId = cardId;
            TryPurchaseActionAbilityFromPopup(definition.StableId); // the Shop's payment picker, for this card
        }

        // The card to buy out of the deck for this payment, if it is still there; cleared either way.
        internal TabletopObjectId TakePendingDeckCard(string cardDefinitionStableId)
        {
            TabletopObjectId cardId = PeekPendingDeckCard(cardDefinitionStableId);
            pendingDeckCardId = TabletopObjectId.Empty;
            return cardId;
        }

        // B01: the same card without forgetting it, so a rejected purchase can be confirmed again for the same card.
        internal TabletopObjectId PeekPendingDeckCard(string cardDefinitionStableId)
        {
            TabletopObjectId cardId = pendingDeckCardId;
            return !cardId.IsEmpty
                && TryGetAbilityDeck(out ContainerState deck)
                && IsOfferCardAvailable(deck, cardId) // P8A: a dealt card is bought itself, not a Shop copy (owner, 2026-11-10)
                && TryGetDeckCardDefinition(cardId, out CardDefinitionData definition)
                && string.Equals(definition.StableId, cardDefinitionStableId, StringComparison.OrdinalIgnoreCase)
                    ? cardId
                    : TabletopObjectId.Empty;
        }

        private int AbilityDiscardCount() =>
            host.trapFloorTemplate != null
            && !host.trapFloorTemplate.AbilityDiscardId.IsEmpty
            && host.matchState.Containers.TryGetValue(host.trapFloorTemplate.AbilityDiscardId, out ContainerState discard)
                ? discard.Count
                : 0;

        // Every card of the Ability discard pile back into the Ability deck, then the deck is shuffled (one Undo step).
        // R4 (doc 78): true when the refill was asked of the host (a joined computer): nothing is drawn until the host
        // has refilled and shuffled the deck; the player draws again.
        private bool RefillAbilityDeckFromDiscard(ContainerState deck)
        {
            // Owner, 2026-12-20 (Draw 3 listed 2 of the 3 drawn cards): one command clears the cards' last owner and keeps
            // the cards that are not the deck's own on the discard pile (TrapFloorAbilityDeckRefill).
            ContainerId discardId = host.trapFloorTemplate.AbilityDiscardId;
            int before = deck.Count;
            host.SessionService.BeginUndoBatch();
            try
            {
                CommandResult refilled = host.TableAuthority.Submit<TrapFloorRefillAbilityDeckCommand, CommandResult>(
                    new TrapFloorRefillAbilityDeckCommand(host.CreateCommandContext()));
                if (!refilled.Succeeded && SentToHost)
                {
                    host.ShowMessage("The Ability deck ran out: the host shuffles the used Abilities back into it. Draw again in a moment.");
                    return true;
                }

                if (!refilled.Succeeded) return false;
                host.ViewSync.SyncContainer(discardId);
                host.ViewSync.SyncContainer(deck.Id);
                if (deck.Count > 1) host.ShuffleDeck(deck.Id);
            }
            finally
            {
                host.SessionService.EndUndoBatch();
            }

            host.ShowMessage($"The Ability deck ran out: {deck.Count - before} used Abilities were shuffled back into it.");
            return false;
        }

        // TABLE-1 (owner, 2026-10-21): a used Ability goes on the Ability discard pile, a moment after it was used
        // (the next frame, so the Console insertion that used it has finished). Event-time; idle frames do nothing.
        // Step 5: several can wait at once (one collapse can save two players, each with their own Insurance or a Lasso).
        private readonly TrapFloorUsedAbilityDiscards usedAbilitiesToDiscard = new TrapFloorUsedAbilityDiscards();

        internal void QueueUsedAbilityDiscard(TabletopObjectId cardId)
        {
            if (host.matchState == null || host.trapFloorTemplate == null) return;
            usedAbilitiesToDiscard.Queue(cardId, host.matchState.Id, host.trapFloorTemplate.FloorIndex);
        }

        internal void DiscardUsedAbility()
        {
            if (usedAbilitiesToDiscard.Count == 0 || host.undoTransactionInProgress) return;
            // Only in the match and floor it was used in, while the rules still record the use (never after an Undo of it).
            while (host.matchState != null && host.trapFloorTemplate != null && usedAbilitiesToDiscard.TryTake(
                       host.matchState.Id, host.trapFloorTemplate.FloorIndex, host.trapFloorAbilityResolutionState, out TabletopObjectId cardId))
            {
                if (host.trapFloorTemplate.AbilityDiscardId.IsEmpty
                    || host.TransferCoordinator == null
                    || !host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card)
                    || card.BaseState.ContainerId == host.trapFloorTemplate.AbilityDiscardId
                    || !host.Registry.TryGetCardView(cardId, out CardView view))
                {
                    continue;
                }

                ContainerId discard = host.trapFloorTemplate.AbilityDiscardId;
                if (!host.TransferCoordinator.Transfer(view, CardDropTarget.ForContainer(discard)).Succeeded)
                    MoveCardAs(HolderOf(cardId), cardId, card.BaseState.ContainerId, discard);
            }
        }

        // As the turn ends: the draw is over; the deck is shuffled when cards were drawn from it this turn.
        // R1 (owner, 2026-11-12): only Full cleans up by itself. Reminders says what is left; Free leaves it to the players.
        internal void EndAbilityOffer()
        {
            if (PlayAssist.Level != PlayAssistLevel.Full)
            {
                int left = FindDrawLyingOut().Count;
                if (left > 0 && PlayAssist.Level == PlayAssistLevel.Reminders)
                    host.FeedbackLine($"Reminder: {left} drawn Abilit{(left == 1 ? "y is" : "ies are")} still on the table: put back what was not bought (or End Buying), then shuffle the Ability deck.", FeedbackSeverity.Info);
                dealtOffer.Clear();
                abilityOffer.Clear();
                abilityOfferTurnState = null;
                abilityOfferRound = -1;
                abilityOfferPlayer = PlayerId.Empty;
                pendingDeckCardId = TabletopObjectId.Empty;
                return;
            }

            ReturnDealtOffer(abilityOfferPlayer); // the same clean-up as End Buying (it shuffles once, when it returned cards)
            abilityOffer.Clear();
            abilityOfferTurnState = null;
            abilityOfferRound = -1;
            abilityOfferPlayer = PlayerId.Empty;
            pendingDeckCardId = TabletopObjectId.Empty;
        }
    }
}
