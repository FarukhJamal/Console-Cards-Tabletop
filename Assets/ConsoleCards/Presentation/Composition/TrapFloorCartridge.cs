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
    /// The Trap Floor game, the first cartridge (doc 30 A4): turns, dice, waiting Traps, landing, prizes, Keys, escape, its status texts and turn menu, the Shop and its hint helpers.
    /// (R1e: moved out of TabletopComposition; the table reaches it as <c>TrapFloorGame</c> and it
    /// reaches the table through <c>host</c>.)
    /// </summary>
    internal sealed partial class TrapFloorCartridge : IGameCartridge
    {
        private readonly TabletopComposition host;

        internal TrapFloorCartridge(TabletopComposition host)
        {
            this.host = host;
        }

        // ---------- from TabletopComposition.Shop.cs ----------

        // ---------- the Shop (doc 18 §15.4) ----------

        // Open while the rule in play says so (shop.enabled, a Toggle); read live, so a change applies at once.
        internal bool IsShopOpen()
        {
            RuleSetDefinition rules = host.RulesCardPanel.ActiveRuleSet;
            if (rules == null
                || host.trapFloorTemplate == null
                || host.activeSession == null
                || host.activeSession.Selection.Kind == TabletopSessionKind.EmptyCustom)
            {
                return false;
            }

            string modeStableId = host.trapFloorTemplate.ActiveMode.StableId;
            for (int s = 0; s < rules.Sections.Count; s++)
            {
                RuleSection section = rules.Sections[s];
                if (section == null) continue;
                for (int e = 0; e < section.Entries.Count; e++)
                {
                    RuleEntry entry = section.Entries[e];
                    if (entry != null
                        && string.Equals(entry.SettingKey, RuleSettingKeys.ShopEnabled, StringComparison.Ordinal)
                        && entry.AppliesToMode(modeStableId))
                    {
                        return RuleSettingKeys.IsToggleOn(entry.Value);
                    }
                }
            }

            return false; // no Shop rule: no Shop
        }

        // The Shop entry on the session bar: the shop icon and the word Shop, shown while the Shop is open.
        internal void RefreshShopEntry()
        {
            if (host.runtimeUi == null) return;
            bool open = IsShopOpen();
            if (open)
            {
                // TABLE-1 check (owner, 2026-10-21: the Shop still showed): which rules opened it.
                RuleSetDefinition rules = host.RulesCardPanel.ActiveRuleSet;
                Debug.Log($"[Shop] Open: the rules in play ('{(rules != null ? rules.DisplayName : "none")}') set the Shop on.");
            }

            host.runtimeUi.ShowShopEntry(open ? (Action)OpenActionAbilityPurchase : null);
        }

        // B01 (playtest, 2026-11-05): only the computer that plays the turn player's seat buys for them; a player who
        // is not on turn could otherwise start a payment for someone else and block their own Shop for the session.
        // Rules v1.151126: in the Buy Phase the player buying on this computer buys (BuyerId).
        internal bool IsShopBuyingTurn() =>
            IsBuyingStep
            && !BuyerId.IsEmpty
            && host.IsPlayerOnThisComputer(BuyerId);

        // B01: a payment belongs to the turn player who started it, on this computer. One left over from another turn,
        // another phase, or a seat played elsewhere never blocks anything: it is dropped (its cards stay where they
        // were placed, as with Cancel Payment).
        internal bool IsPaymentBlocking()
        {
            PendingControllerPurchaseState state = host.pendingControllerPurchaseState;
            if (state == null || !state.IsActive) return false;
            if (IsBuyingStep // rules v1.151126: the player's own turn, or the Buy Phase
                && state.PlayerId == BuyerId
                && host.IsPlayerOnThisComputer(state.PlayerId))
            {
                return true;
            }

            DropPendingPayment("The unfinished payment was cancelled.");
            return false;
        }

        // B01: ends a payment without buying (turn over, stale, or cancelled). Nothing was reserved, so nothing moves back.
        internal void DropPendingPayment(string message)
        {
            host.pendingPurchaseDefinitionStableId = string.Empty;
            pendingDeckCardId = TabletopObjectId.Empty;
            PendingControllerPurchaseState state = host.pendingControllerPurchaseState;
            if (state == null || !state.IsActive)
            {
                paymentOrigins.Clear();
                return;
            }

            int restored = RestorePaymentCards(state);
            state.Clear();
            ReplaceCurrentUndoStateForPurchaseAssistance();
            RefreshTrapFloorStatusUi();
            if (!string.IsNullOrEmpty(message))
            {
                host.ShowMessage(restored > 0
                    ? $"{message} {restored} payment card{(restored == 1 ? " is" : "s are")} back where {(restored == 1 ? "it was" : "they were")}."
                    : message);
            }
        }

        // Owner decision D (2026-11-05): "Cancel Payment must restore the pre-transaction state." Where each chosen
        // payment card was when the payment began: its pile and place in it (or its spot on the table), its face and
        // its owner. Kept on this computer, like the payment itself.
        private struct PaymentOrigin
        {
            public ContainerId Container;
            public int Index;
            public TabletopPose Pose;
            public CardFace Face;
            public PlayerId Owner;
        }

        private readonly Dictionary<TabletopObjectId, PaymentOrigin> paymentOrigins =
            new Dictionary<TabletopObjectId, PaymentOrigin>();

        // Every card on the table is noted, not only the chosen ones: a card with the same button may be put in
        // instead of a chosen one (BUY-1, TryUseMatchingPaymentCard), and it must go back to where it came from too.
        private void RecordPaymentOrigins(IReadOnlyList<TabletopObjectId> cardIds)
        {
            paymentOrigins.Clear();
            if (host.matchState == null) return;
            foreach (KeyValuePair<TabletopObjectId, CardInstanceState> entry in host.matchState.Cards)
            {
                CardInstanceState card = entry.Value;
                if (card == null) continue;
                TabletopObjectState state = card.BaseState;
                int index = -1;
                if (!state.ContainerId.IsEmpty && host.matchState.Containers.TryGetValue(state.ContainerId, out ContainerState pile))
                    index = pile.IndexOf(entry.Key);
                paymentOrigins[entry.Key] = new PaymentOrigin
                {
                    Container = state.ContainerId,
                    Index = index,
                    Pose = state.Pose,
                    Face = card.Face,
                    Owner = state.OwnerPlayerId,
                };
            }
        }

        // Puts every chosen payment card (reserved for this payment, wherever it was moved since) back where it was when the payment
        // began, through the table's commands (so it is one Undo step and reaches the other computers). A card that is
        // gone, or already back, is left alone; nothing is created or destroyed. The count put back.
        private int RestorePaymentCards(PendingControllerPurchaseState state)
        {
            if (paymentOrigins.Count == 0 || host.matchState == null || !host.IsPlayerOnThisComputer(state.PlayerId))
            {
                Debug.Log($"[Payment] Cancel: nothing put back here (origins {paymentOrigins.Count}, payer here {host.IsPlayerOnThisComputer(state.PlayerId)}).", host);
                paymentOrigins.Clear();
                return 0;
            }

            List<KeyValuePair<TabletopObjectId, PaymentOrigin>> toRestore = new List<KeyValuePair<TabletopObjectId, PaymentOrigin>>();
            HashSet<ContainerId> leftFrom = new HashSet<ContainerId>();
            for (int i = 0; i < state.SelectedCardIds.Count; i++)
            {
                TabletopObjectId cardId = state.SelectedCardIds[i];
                // Decision D: "every staged or reserved card": a chosen card is reserved for the payment, so it goes back
                // wherever it was moved to (a Console slot, the table, another pile); not only once it is in a slot.
                if (!paymentOrigins.TryGetValue(cardId, out PaymentOrigin origin)) continue;
                if (!host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card)) continue;
                if (card.BaseState.ContainerId == origin.Container) continue; // already back
                toRestore.Add(new KeyValuePair<TabletopObjectId, PaymentOrigin>(cardId, origin));
            }

            {
                // Stabilization evidence (decision D): what the cancel saw, one line in the log.
                StringBuilder seen = new StringBuilder();
                for (int i = 0; i < state.SelectedCardIds.Count; i++)
                {
                    TabletopObjectId id = state.SelectedCardIds[i];
                    string where = host.matchState.Cards.TryGetValue(id, out CardInstanceState c) ? c.BaseState.ContainerId.ToString() : "gone";
                    string from = paymentOrigins.TryGetValue(id, out PaymentOrigin o) ? o.Container.ToString() : "?";
                    seen.Append($" [{id} inserted={state.IsInserted(id)} now={where} was={from}]");
                }
                Debug.Log($"[Payment] Cancel: {toRestore.Count} of {state.SelectedCardIds.Count} chosen card(s) to put back.{seen}", host);
            }

            toRestore.Sort((a, b) => a.Value.Index.CompareTo(b.Value.Index)); // lowest place first keeps the order
            int restored = 0;
            // PRIVACY-P6C: on a private host the cancel is one transaction: every guest gets its result once.
            bool privateTransaction = host.HasOnline && host.Online.IsPrivateHost;
            if (privateTransaction) host.Online.BeginPrivateTransaction();
            host.SessionService.BeginUndoBatch();
            try
            {
                for (int i = 0; i < toRestore.Count; i++)
                {
                    TabletopObjectId cardId = toRestore[i].Key;
                    PaymentOrigin origin = toRestore[i].Value;
                    CardInstanceState card = host.matchState.Cards[cardId];
                    ContainerId from = card.BaseState.ContainerId;
                    if (!from.IsEmpty) leftFrom.Add(from);
                    CommandContext context = host.CreateCommandContext(state.PlayerId);
                    TransferCardResult moved = origin.Container.IsEmpty
                        ? host.TableAuthority.Submit<TransferCardCommand, TransferCardResult>(
                            TransferCardCommand.ToTabletop(context, cardId, from, origin.Pose))
                        : host.TableAuthority.Submit<TransferCardCommand, TransferCardResult>(
                            TransferCardCommand.ToContainer(context, cardId, from, origin.Container));
                    if (!moved.Succeeded)
                    {
                        Debug.Log($"[Payment] Cancel: {cardId} could not go back to {origin.Container}: {moved.Error}.", host);
                        continue;
                    }

                    restored++;
                    if (!origin.Container.IsEmpty
                        && origin.Index >= 0
                        && host.matchState.Containers.TryGetValue(origin.Container, out ContainerState pile))
                    {
                        int now = pile.IndexOf(cardId);
                        int wanted = Math.Min(origin.Index, pile.Count - 1);
                        if (now >= 0 && now != wanted)
                        {
                            host.TableAuthority.Submit<ReorderContainerCommand, ReorderContainerResult>(
                                new ReorderContainerCommand(host.CreateCommandContext(state.PlayerId), origin.Container, cardId, now, wanted));
                        }
                    }

                    if (card.Face != origin.Face)
                    {
                        host.TableAuthority.Submit<FlipCardCommand, FlipCardResult>(
                            new FlipCardCommand(host.CreateCommandContext(state.PlayerId), cardId, origin.Face));
                    }
                }
            }
            finally
            {
                host.SessionService.EndUndoBatch();
                paymentOrigins.Clear();
                if (privateTransaction) host.Online.EndPrivateTransaction("Cancel Payment (the host's own)");
            }

            for (int i = 0; i < toRestore.Count; i++)
            {
                if (!toRestore[i].Value.Container.IsEmpty) host.ApplyLayout(toRestore[i].Value.Container);
                if (host.Registry.TryGetCardView(toRestore[i].Key, out CardView view) && view.IsBound) view.ApplyAcceptedState();
            }

            foreach (ContainerId slot in leftFrom) host.ApplyLayout(slot);
            host.RefreshCardContentVisibility();
            Debug.Log($"[Payment] Cancel: {restored} of {toRestore.Count} card(s) put back.", host);
            return restored;
        }

        internal void OpenActionAbilityPurchase()
        {
            host.ContextMenus.CloseContextMenu();
            if (!IsShopOpen())
            {
                host.ShowMessage("The Shop is closed in the rules in play.");
                return;
            }

            if (IsPaymentBlocking())
            {
                host.ShowMessage("Finish or cancel the current payment first.");
                return;
            }

            pendingDeckCardId = TabletopObjectId.Empty; // a Shop purchase, not a card from the Ability deck
            ShowActionAbilityPurchase(IsShopBuyingTurn()
                ? $"{FormatPlayerName(BuyerId)} is buying."
                : "You can look; buying is on a player's own turn.");
        }

        internal void ShowActionAbilityPurchase(string statusMessage)
        {
            if (host.runtimeUi == null || host.trapFloorTemplate == null)
            {
                return;
            }

            host.runtimeUi.ShowActionAbilityPurchase(
                BuildActionAbilityPurchaseOptions(),
                TryPurchaseActionAbilityFromPopup,
                host.runtimeUi.CloseActionAbilityPurchase,
                statusMessage,
                "SHOP",
                "ABILITIES");
        }

        internal void TryPurchaseActionAbilityFromPopup(string cardDefinitionStableId)
        {
            if (IsPaymentBlocking())
            {
                host.runtimeUi?.SetActionAbilityPurchaseStatus(
                    "Finish or cancel the current payment first.");
                return;
            }

            if (!IsShopBuyingTurn())
            {
                host.runtimeUi?.SetActionAbilityPurchaseStatus(
                    host.trapFloorTurnState != null && !BuyerId.IsEmpty && !host.IsPlayerOnThisComputer(BuyerId)
                        ? "Only the player whose turn it is can buy."
                        : "Buying is on a player's own turn.");
                return;
            }

            if (!host.trapFloorTemplate.GameDefinition.TryGetCard(cardDefinitionStableId, out CardDefinitionData shopCard)
                || !TrapFloorShop.IsForSale(shopCard))
            {
                host.runtimeUi?.SetActionAbilityPurchaseStatus("Not for sale until the rules give it a price.");
                return;
            }

            if (!TryBuildPurchasePaymentOptions(
                    cardDefinitionStableId,
                    out CardDefinitionData purchasedDefinition,
                    out List<PurchasePaymentCardOption> options,
                    out string missing))
            {
                host.runtimeUi?.SetActionAbilityPurchaseStatus(
                    "This price could not be read.");
                return;
            }

            host.pendingPurchaseDefinitionStableId = cardDefinitionStableId;
            pendingPurchaseSource = PendingPurchaseSource.Shop;
            List<FocusedCardOptionModel> cards =
                new List<FocusedCardOptionModel>(options.Count);
            for (int i = 0; i < options.Count; i++)
            {
                PurchasePaymentCardOption option = options[i];
                cards.Add(new FocusedCardOptionModel(
                    option.CardId,
                    option.DisplayName,
                    option.Input.HasValue ? option.Input.Value.ToString() : "Not eligible",
                    option.Artwork,
                    option.Eligible));
            }

            int requiredCardCount = purchasedDefinition.InputCost.CardCount;
            string status = string.IsNullOrEmpty(missing)
                ? "Pick the cards that pay the cost."
                : $"Missing: {missing}";
            ShowSelectionFor(BuyerId, new FocusedCardSelectionModel(
                $"BUY {purchasedDefinition.DisplayName.ToUpperInvariant()} — HAND",
                $"Choose {FormatPurchaseInputCost(purchasedDefinition.InputCost)} from your Hand.",
                status,
                "Confirm Cards",
                cards,
                requiredCardCount,
                IsPurchasePaymentReady,
                ConfirmFocusedPurchasePayment,
                CancelFocusedPurchaseSelection)
            {
                Purchase = new FocusedCardSelectionModel.PurchaseSummary
                {
                    Name = purchasedDefinition.DisplayName,
                    Cost = FormatPurchaseInputCost(purchasedDefinition.InputCost),
                    Requirements = purchasedDefinition.InputCost,
                    Artwork = Guid.TryParse(purchasedDefinition.StableId, out Guid definitionGuid)
                        && host.TryGetAuthoredCardDefinition(new ObjectDefinitionId(definitionGuid), out CardDefinition authored)
                        ? host.FrontArt(authored) : null
                }
            });
        }

        internal bool TryBuildPurchasePaymentOptions(
            string cardDefinitionStableId,
            out CardDefinitionData purchasedDefinition,
            out List<PurchasePaymentCardOption> options,
            out string missingRequirements)
        {
            purchasedDefinition = null;
            options = new List<PurchasePaymentCardOption>();
            missingRequirements = string.Empty;
            if (host.trapFloorTemplate == null
                || !host.trapFloorTemplate.GameDefinition.TryGetCard(
                    cardDefinitionStableId,
                    out purchasedDefinition)
                || purchasedDefinition.InputCost == null
                || purchasedDefinition.InputCost.IsEmpty
                || !ControllerInputCardCatalog.TryCreate(
                    host.trapFloorTemplate.GameDefinition,
                    out ControllerInputCardCatalog catalog))
                return false;

            TrapFloorPlayerSetupDefinition player = GetAssistedTrapFloorPlayerSetup();
            if (!host.matchState.Containers.TryGetValue(player.HandContainerId, out ContainerState hand)
                || hand.Kind != ContainerKind.Hand)
                return false;

            InputCostData cost = purchasedDefinition.InputCost;
            for (int i = 0; i < hand.Count; i++)
            {
                TabletopObjectId cardId = hand.GetObjectAt(i);
                if (!host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card)) return false;
                ControllerInput? input = catalog.TryGetInput(
                    card.BaseState.DefinitionId,
                    out ControllerInput resolvedInput)
                    ? resolvedInput
                    : (ControllerInput?)null;
                bool eligible = input.HasValue && cost.Accepts(input.Value);

                CardDefinition authoredDefinition = null;
                string displayName = host.TryGetAuthoredCardDefinition(
                        card.BaseState.DefinitionId,
                        out authoredDefinition)
                    ? authoredDefinition.DisplayName
                    : "Controller Card";
                options.Add(new PurchasePaymentCardOption(
                    cardId,
                    input,
                    displayName,
                    host.FrontArt(authoredDefinition),
                    eligible));
            }

            // With "any one of" costs there is no single missing input, so the whole cost is named.
            missingRequirements = new ControllerInputCostEvaluator().Evaluate(
                    host.matchState,
                    hand,
                    cost,
                    host.trapFloorTemplate.GameDefinition).CanPay
                ? string.Empty
                : $"your Hand cannot pay {InputCostNotation.Format(cost)}";
            return true;
        }

        internal bool IsPurchasePaymentReady(IReadOnlyList<TabletopObjectId> selectedCardIds)
        {
            if (string.IsNullOrWhiteSpace(host.pendingPurchaseDefinitionStableId)
                || host.trapFloorTemplate == null
                || !host.trapFloorTemplate.GameDefinition.TryGetCard(
                    host.pendingPurchaseDefinitionStableId,
                    out CardDefinitionData purchasedDefinition))
                return DiagPaymentNotReady(selectedCardIds, "no card is being bought here any more (the pick was cleared)");

            TrapFloorPlayerSetupDefinition player = GetAssistedTrapFloorPlayerSetup();
            if (!host.matchState.Containers.TryGetValue(player.HandContainerId, out ContainerState hand))
                return DiagPaymentNotReady(selectedCardIds, "the buyer's hand was not found");
            for (int i = 0; i < selectedCardIds.Count; i++)
                if (!hand.Contains(selectedCardIds[i])) return DiagPaymentNotReady(selectedCardIds, "a chosen card is not in that hand any more");
            bool canPay = new ControllerInputCostEvaluator().EvaluateExact(
                host.matchState,
                selectedCardIds,
                purchasedDefinition.InputCost,
                host.trapFloorTemplate.GameDefinition).CanPay;
            return canPay || DiagPaymentNotReady(selectedCardIds, "the chosen cards do not pay that cost exactly");
        }

        // M0 NET-DIAG (doc 37 §11 C): why the payment button stays off, once a full selection is made. Always false.
        private static bool DiagPaymentNotReady(IReadOnlyList<TabletopObjectId> selectedCardIds, string why)
        {
            if (ConsoleCards.Application.Authority.NetDiagnosticsSwitch.Enabled && selectedCardIds != null && selectedCardIds.Count > 0)
                Debug.Log($"[NetDiag] payment not ready with {selectedCardIds.Count} card(s) chosen: {why}.");
            return false;
        }

        internal void ConfirmFocusedPurchasePayment(
            IReadOnlyList<TabletopObjectId> selectedCardIds)
        {
            if (!IsPurchasePaymentReady(selectedCardIds))
            {
                host.ShowMessage("Choose exactly the cards the cost asks for.");
                return;
            }

            string definitionId = host.pendingPurchaseDefinitionStableId;
            PlayerId playerId = BuyerId; // rules v1.151126: the turn player, or the Buy Phase buyer here
            host.pendingControllerPurchaseState.Begin(playerId, definitionId, selectedCardIds, pendingPurchaseSource);
            RecordPaymentOrigins(selectedCardIds); // owner decision D: Cancel puts every staged card back where it was
            {
                TrapFloorPlayerSetupDefinition payerSetup = GetAssistedTrapFloorPlayerSetup();
                int handCount = host.matchState.Containers.TryGetValue(payerSetup.HandContainerId, out ContainerState payerHand) ? payerHand.Count : -1;
                Debug.Log($"[Payment] Began: {selectedCardIds.Count} chosen card(s); the Hand holds {handCount}.", host);
            }
            host.pendingPurchaseDefinitionStableId = string.Empty;
            host.runtimeUi?.CloseFocusedCardSelection();
            ReplaceCurrentUndoStateForPurchaseAssistance();
            RefreshTrapFloorStatusUi();
            host.ShowMessage(
                $"{PaymentVerb(host.pendingControllerPurchaseState)} {FindPurchaseDisplayName(definitionId).ToUpperInvariant()} — "
                + "Place the chosen cards in your Console, then Confirm Payment");
        }


        internal void CancelFocusedPurchaseSelection()
        {
            host.pendingPurchaseDefinitionStableId = string.Empty;
            pendingDeckCardId = TabletopObjectId.Empty;
            host.runtimeUi?.CloseFocusedCardSelection();
            host.ShowMessage("Payment cancelled.");
        }

        internal void ConfirmPendingActionAbilityPurchase()
        {
            if (host.pendingControllerPurchaseState == null
                || !host.pendingControllerPurchaseState.IsActive
                || !host.pendingControllerPurchaseState.IsPaymentComplete
                || host.trapFloorTurnState == null
                || host.pendingControllerPurchaseState.PlayerId != BuyerId)
            {
                host.ShowMessage("Place the chosen cards in your Console first.");
                return;
            }

            if (host.pendingControllerPurchaseState.Source == PendingPurchaseSource.Shop)
            {
                CompleteShopPurchase(
                    host.pendingControllerPurchaseState.PurchasedCardDefinitionStableId,
                    host.pendingControllerPurchaseState.SelectedCardIds);
                RefreshTrapFloorStatusUi();
                return;
            }

            if (!TryGetActivePawnPrizeTile(out TrapFloorFloorCardState prizeTile)
                || prizeTile.Content.AuthoredCard == null
                || !string.Equals(
                    prizeTile.Content.AuthoredCard.StableId,
                    host.pendingControllerPurchaseState.PurchasedCardDefinitionStableId,
                    StringComparison.OrdinalIgnoreCase))
            {
                host.ShowMessage("Stand on the Ability you are paying for, then confirm.");
                return;
            }

            CompleteTakeFloorPrize(prizeTile.ObjectId, host.pendingControllerPurchaseState.SelectedCardIds);
            RefreshTrapFloorStatusUi();
        }

        internal void CancelPendingActionAbilityPurchase()
        {
            host.pendingPurchaseDefinitionStableId = string.Empty;
            pendingDeckCardId = TabletopObjectId.Empty;
            host.runtimeUi?.CloseFocusedCardSelection();
            host.runtimeUi?.CloseActionAbilityPurchase();
            DropPendingPayment("Payment cancelled.");
        }

        internal string FindPurchaseDisplayName(string cardDefinitionStableId)
        {
            return host.trapFloorTemplate != null
                && host.trapFloorTemplate.GameDefinition.TryGetCard(
                    cardDefinitionStableId,
                    out CardDefinitionData definition)
                ? definition.DisplayName
                : "ABILITY";
        }

        // The Shop's list (doc 18 §15.4): every Ability of the game, Actions first, then Reactions. One without a
        // price is listed but not for sale. Affordability is for the player whose turn it is.
        internal List<ActionAbilityPurchaseOption> BuildActionAbilityPurchaseOptions()
        {
            List<ActionAbilityPurchaseOption> options =
                new List<ActionAbilityPurchaseOption>();
            GameDefinitionData gameDefinition = host.trapFloorTemplate.GameDefinition;
            ContainerState hand = null;
            if (IsShopBuyingTurn())
            {
                TrapFloorPlayerSetupDefinition player = GetAssistedTrapFloorPlayerSetup();
                hand = host.matchState.GetContainer(player.HandContainerId);
            }

            ControllerInputCostEvaluator evaluator = new ControllerInputCostEvaluator();
            List<CardDefinitionData> catalog = TrapFloorShop.Catalog(gameDefinition);
            for (int i = 0; i < catalog.Count; i++)
            {
                CardDefinitionData definition = catalog[i];
                bool forSale = TrapFloorShop.IsForSale(definition);
                string cost = forSale ? FormatPurchaseInputCost(definition.InputCost) : "not set yet";
                bool canPay = false;
                string affordability;
                if (!forSale)
                {
                    affordability = "Not for sale until the rules give it a price.";
                }
                else if (hand == null)
                {
                    affordability = "Buying is on a player's own turn.";
                }
                else
                {
                    ControllerInputCostEvaluation evaluation = evaluator.Evaluate(
                        host.matchState,
                        hand,
                        definition.InputCost,
                        gameDefinition);
                    canPay = evaluation.CanPay;
                    affordability = evaluation.CanPay
                        ? "Your Hand can pay this."
                        : evaluation.Error == ControllerInputCostEvaluationError.InsufficientInput
                            ? $"Your Hand cannot pay {cost} yet."
                            : $"Unavailable: {evaluation.Error}";
                }
                Texture artwork = null;
                if (Guid.TryParse(definition.StableId, out Guid definitionGuid)
                    && host.TryGetAuthoredCardDefinition(
                        new ObjectDefinitionId(definitionGuid),
                        out CardDefinition authoredDefinition))
                {
                    artwork = host.FrontArt(authoredDefinition);
                }
                options.Add(new ActionAbilityPurchaseOption(
                    definition.StableId,
                    definition.DisplayName,
                    definition.Description,
                    cost,
                    artwork,
                    canPay,
                    affordability,
                    forSale,
                    TrapFloorShop.IsAction(definition) ? "Action" : TrapFloorShop.IsReaction(definition) ? "Reaction" : string.Empty));
            }

            return options;
        }

        internal static string FormatPurchaseInputCost(InputCostData cost)
        {
            return InputCostNotation.Format(cost);
        }

        // B08 (playtest): a rejected purchase says why in plain words, not as an error name.
        internal static string PurchaseErrorText(TrapFloorShopError error)
        {
            switch (error)
            {
                case TrapFloorShopError.None: return "this computer does not play the turn player's seat.";
                case TrapFloorShopError.ActorIsNotActivePlayer: return "it is not this player's turn.";
                case TrapFloorShopError.NotInShop:
                case TrapFloorShopError.NotForSale: return "that card is not for sale.";
                case TrapFloorShopError.PaymentInvalid: return "the cards in your Console do not pay the cost exactly.";
                case TrapFloorShopError.PaymentCardNotInConsole: return "a payment card is not in your Console.";
                case TrapFloorShopError.PaymentCardLocked: return "a payment card is locked.";
                case TrapFloorShopError.SourceCardNotInAbilityDeck: return "that card is no longer in the Ability deck.";
                case TrapFloorShopError.MatchRevisionConflict: return "the table changed at the same moment. Try again.";
                default: return $"the table refused it ({error}).";
            }
        }

        internal static string TakeErrorText(TrapFloorTakePrizeError error)
        {
            switch (error)
            {
                case TrapFloorTakePrizeError.None: return "this computer does not play the turn player's seat.";
                case TrapFloorTakePrizeError.ActorIsNotActivePlayer: return "it is not this player's turn.";
                case TrapFloorTakePrizeError.FloorNotRevealed: return "the tile is still face down.";
                case TrapFloorTakePrizeError.FloorIsHole: return "that tile has collapsed or was already taken.";
                case TrapFloorTakePrizeError.NotAPrize: return "that tile is not an Ability or Friend.";
                case TrapFloorTakePrizeError.PawnNotOnTile: return "your pawn is not on that tile.";
                case TrapFloorTakePrizeError.PaymentInvalid: return "the cards in your Console do not pay the cost exactly.";
                case TrapFloorTakePrizeError.PaymentCardNotInConsole: return "a payment card is not in your Console.";
                case TrapFloorTakePrizeError.PaymentCardLocked: return "a payment card is locked.";
                case TrapFloorTakePrizeError.MatchRevisionConflict: return "the table changed at the same moment. Try again.";
                default: return $"the table refused it ({error}).";
            }
        }

        internal static string PaymentVerb(PendingControllerPurchaseState state) =>
            state != null && state.Source == PendingPurchaseSource.Shop ? "BUY" : "TAKE";

        // Confirm Payment for a Shop card: the card goes to the Hand, or beside the Console when the Hand is full.
        internal void CompleteShopPurchase(string cardDefinitionStableId, IReadOnlyList<TabletopObjectId> paymentCardIds)
        {
            if (host.trapFloorShopUseCase == null || host.trapFloorTurnState == null)
            {
                host.ShowMessage("The Shop is unavailable.");
                return;
            }

            // ABIL-DECK: a card drawn from the Ability deck is bought out of the deck itself.
            TabletopObjectId deckCardId = PeekPendingDeckCard(cardDefinitionStableId); // B01: kept until it succeeds
            var boughtStarts = host.CaptureCardTransforms(deckCardId.IsEmpty ? Array.Empty<TabletopObjectId>() : new[] { deckCardId });
            TrapFloorBuyFromShopCommand buy = new TrapFloorBuyFromShopCommand(
                host.CreateCommandContext(BuyerId),
                cardDefinitionStableId,
                deckCardId.IsEmpty ? TabletopObjectId.New() : deckCardId,
                paymentCardIds,
                deckCardId);
            TrapFloorBuyFromShopResult submitted = host.TableAuthority.Submit<TrapFloorBuyFromShopCommand, TrapFloorBuyFromShopResult>(buy);
            // R4 (doc 78): on a joined computer the purchase is the host's to make; the rest runs when it comes back.
            if (WaitForHost(buy.Context.Id, back => AfterPurchase((TrapFloorBuyFromShopResult)back))) return;
            AfterPurchase(submitted);

            void AfterPurchase(TrapFloorBuyFromShopResult result)
            {
            if (!result.Succeeded)
            {
                host.ShowMessage($"Could not buy it: {PurchaseErrorText(result.Error)}");
                return;
            }

            pendingDeckCardId = TabletopObjectId.Empty;
            host.pendingControllerPurchaseState.Clear();
            host.pendingPurchaseDefinitionStableId = string.Empty;
            ReplaceCurrentUndoStateForPurchaseAssistance();

            string name = result.Card.DisplayName;
            if (!deckCardId.IsEmpty)
            {
                // The deck card already has a view: lay out the deck and the card's new place, and show its face.
                host.ViewSync.SyncContainer(host.trapFloorTemplate.AbilityDeckId);
                host.ViewSync.SyncContainer(result.DestinationContainerId);
                if (result.DestinationContainerId.IsEmpty) host.PresentAcceptedObject(deckCardId); // loose beside the Console
                host.RefreshCardContentVisibility();
                host.RefreshSelectionPresenterAfterRuntimeProjection();
                if (result.DestinationContainerId.IsEmpty) host.SlideCards(boughtStarts, 0.35f, 0f); // loose beside the Console
                else host.AnimateCardsQueued(boughtStarts, 0f); // into the hand (P-3: in the slide queue) // P8A: it slides from where it lay
            }

            ShowPaymentReturned();

            // R2: the bought card got its view from the table's view sync (PresentGrantedCard).
            if (host.Registry.TryGetCardView(result.GrantedCardId, out CardView boughtView))
            {
                host.presentationTransitions.Appear(boughtView.transform, host.settleDuration);
            }
            PlayerId buyerId = BuyerId;
            if (TryGetTrapFloorPlayerSetup(buyerId, out TrapFloorPlayerSetupDefinition buyer))
            {
                string buyerName = host.HandOwnerName(buyer.HandContainerId);
                string from = deckCardId.IsEmpty ? "the Shop" : "the Ability deck";
                host.ShowMessage(result.PlacedInHand
                    ? $"Bought {name} from {from} into {buyerName}'s hand."
                    : $"{buyerName} bought {name}. It is by their Console.");
                host.GameplayLog($"{FormatPlayerName(buyerId)} bought the {name} ability card.");
                if (!deckCardId.IsEmpty && IsAbilityBuyingOpen())
                    host.FeedbackLine(IsBuyPhase
                        ? "Buy another from your draw, or press Done Buying."
                        : "Buy another from your draw, or End Buying (turn menu, or right-click the Ability deck).", FeedbackSeverity.Info);
            }
            } // AfterPurchase
        }
        // ---------- from TabletopComposition.TrapFloor.cs ----------

        public TrapFloorRoundActionResult CompleteTrapFloorStart()
        {
            host.EnsureInitialized();
            if (host.trapFloorRoundOrchestrationService == null)
            {
                throw new InvalidOperationException("Round progression is available only in the active Trap Floor session.");
            }

            TrapFloorRoundActionResult result = host.trapFloorRoundOrchestrationService.CompleteStart(
                new TrapFloorRoundActionRequest(host.CreateCommandContext()));
            host.ShowMessage(result.Succeeded
                ? host.trapFloorRoundState.CurrentRoundNumber == 1
                    ? "Round 1 Start complete. Each participating Player may now Search once."
                    : $"Round {host.trapFloorRoundState.CurrentRoundNumber} started. Move your pawns by hand if the round asks for it."
                : $"Start progression rejected: {result.Error}.");
            return result;
        }

        public TrapFloorRoundFloorfallResult TriggerFloorfall()
        {
            host.EnsureInitialized();
            if (host.trapFloorRoundOrchestrationService == null || host.floorfallTargetPresenter == null)
            {
                throw new InvalidOperationException("Floorfall is available only in the active Trap Floor session.");
            }

            TrapFloorRoundFloorfallResult result = host.trapFloorRoundOrchestrationService.RollFloorfall(
                new TrapFloorRoundActionRequest(host.CreateCommandContext(
                    host.physicalFloorfallActor.IsEmpty ? host.localPlayerId : host.physicalFloorfallActor)));
            if (!result.Succeeded)
            {
                host.ShowMessage($"Official Floorfall rejected: {result.Error}.");
                return result;
            }

            TrapFloorFloorfallTarget target = result.Target.Value;
            AnimateAcceptedDieResult(host.trapFloorTemplate.FloorfallXAxisDieId);
            AnimateAcceptedDieResult(host.trapFloorTemplate.FloorfallYAxisDieId);
            ShowFloorfallTarget(target.FloorCardId); // a board feedback marker (H3), not a tint on the tile
            host.ShowMessage(
                $"Floorfall {host.trapFloorRoundState.AcceptedFloorfallCount}: X {target.XAxisRoll.Value}, Y {target.YAxisRoll.Value} -> {target.Coordinate}.");
            return result;
        }

        internal bool BeginPhysicalFloorfall()
        {
            if (host.physicalFloorfallPending || host.trapFloorRoundState == null
                || host.trapFloorRoundState.Phase != TrapFloorRoundPhase.Floorfall
                || !host.Registry.TryGetDieView(host.trapFloorTemplate.FloorfallXAxisDieId, out DieView x)
                || !host.Registry.TryGetDieView(host.trapFloorTemplate.FloorfallYAxisDieId, out DieView y)
                || x.PhysicalObject == null || y.PhysicalObject == null) return false;
            if (host.physicalFloorfallActor.IsEmpty) host.physicalFloorfallActor = host.localPlayerId;
            // DICE-1 (owner, 2026-10-21): the game never rolls; it asks, and reads the dice once the player has rolled them.
            AskForFloorDiceRoll(true, true);
            host.physicalFloorfallPending = true;
            host.ShowMessage("FLOORFALL — roll both floor dice (pick them up and throw them).");
            return true;
        }

        // ---------- DICE-1: the players roll the dice themselves (owner, 2026-10-21) ----------
        // When a roll is needed the game only asks for it and remembers each die's state at that moment; a die counts
        // as rolled once it has moved since (a new accepted state) and lies still. A cocked die is asked again.
        // Event-time only.
        private PhysicalObjectState askedXDieState;
        private PhysicalObjectState askedYDieState;
        private bool askedXDie;
        private bool askedYDie;

        // MP-2: each asked die's body and its player-roll count when the roll was asked (PhysicalLooseObject.PlayerRolls).
        private PhysicalLooseObject askedXDieBody;
        private PhysicalLooseObject askedYDieBody;
        private int askedXDieRolls;
        private int askedYDieRolls;

        private PhysicalObjectState DiePhysicalState(TabletopObjectId dieId) =>
            host.matchState != null && host.matchState.Dice.TryGetValue(dieId, out DieState die)
                ? die.BaseState.PhysicalState
                : null;

        private void AskForFloorDiceRoll(bool xDie, bool yDie)
        {
            askedXDie = xDie;
            askedYDie = yDie;
            askedXDieState = DiePhysicalState(host.trapFloorTemplate.FloorfallXAxisDieId);
            askedYDieState = DiePhysicalState(host.trapFloorTemplate.FloorfallYAxisDieId);
            MarkPlayerRolls(host.trapFloorTemplate.FloorfallXAxisDieId, ref askedXDieBody, ref askedXDieRolls);
            MarkPlayerRolls(host.trapFloorTemplate.FloorfallYAxisDieId, ref askedYDieBody, ref askedYDieRolls);
            floorDiceStillSince = -1f;
        }

        // MP-2: remembers how many player rolls the die has had, so only a later one counts.
        private void MarkPlayerRolls(TabletopObjectId dieId, ref PhysicalLooseObject body, ref int rolls)
        {
            body = host.Registry.TryGetDieView(dieId, out DieView view) ? view.PhysicalObject : null;
            rolls = body != null ? body.PlayerRolls : 0;
        }

        // MP-2 (owner, 2026-10-27: "collapsing floor is happening automatically… maybe the already placed dice"): true
        // only when a player on this computer rolled, threw or let go of the die since it was asked for. A die that just
        // settled again (the table rebuilt from another computer's update, physics waking it) is not a roll. A rebuilt
        // die (a new body) starts counting from now.
        private bool PlayerRolledSince(TabletopObjectId dieId, ref PhysicalLooseObject body, ref int rolls)
        {
            PhysicalLooseObject now = host.Registry.TryGetDieView(dieId, out DieView view) ? view.PhysicalObject : null;
            if (now == null) return false;
            if (!ReferenceEquals(now, body))
            {
                body = now;
                rolls = now.PlayerRolls;
                return false;
            }

            return now.PlayerRolls != rolls;
        }

        // SMOOTH-1 (owner, 2026-10-31: "smooth or amplify that"): the result waits a moment after the dice come to
        // rest, so the player sees the faces before the floor answers.
        private const float DiceResultPauseSeconds = 0.5f;
        private float floorDiceStillSince = -1f;

        private bool FloorDiceRolledAsAsked()
        {
            if (!FloorDiceStill())
            {
                floorDiceStillSince = -1f;
                return false;
            }

            if (floorDiceStillSince < 0f)
            {
                floorDiceStillSince = Time.unscaledTime;
                return false;
            }

            return Time.unscaledTime - floorDiceStillSince >= DiceResultPauseSeconds;
        }

        // True once every asked floor die was rolled and lies still (the others only need to lie still).
        private bool FloorDiceStill()
        {
            return DieRolledAsAsked(host.trapFloorTemplate.FloorfallXAxisDieId, askedXDie, ref askedXDieState,
                    ref askedXDieBody, ref askedXDieRolls, "column")
                & DieRolledAsAsked(host.trapFloorTemplate.FloorfallYAxisDieId, askedYDie, ref askedYDieState,
                    ref askedYDieBody, ref askedYDieRolls, "row");
        }

        private bool DieRolledAsAsked(TabletopObjectId dieId, bool asked, ref PhysicalObjectState askedState,
            ref PhysicalLooseObject askedBody, ref int askedRolls, string name)
        {
            PhysicalObjectState state = DiePhysicalState(dieId);
            if (state == null) return false;
            if (!asked) return state.Mode == PhysicalObjectMode.Sleeping;
            // P7 (s158) DICE-EVENT: the explicit roll count decides, never a change of pose (live run s157: a host-decided
            // result equal to the face already shown, at the same resting place, was not counted and the collapse never began).
            bool rolled = PlayerRolledSince(dieId, ref askedBody, ref askedRolls);
            TrapFloorDieRollStep step = TrapFloorDiceRollGate.Next(rolled, state.Mode);
            if (!rolled)
            {
                // Moved without a player's roll here: that resting place is the new starting point.
                if (state.Mode == PhysicalObjectMode.Sleeping || state.Mode == PhysicalObjectMode.SleepingUnresolved) askedState = state;
                return false;
            }

            if (step == TrapFloorDieRollStep.Cocked)
            {
                askedState = state;
                MarkPlayerRolls(dieId, ref askedBody, ref askedRolls); // the next roll counts
                host.FeedbackLine($"The {name} die is cocked: roll it again.", FeedbackSeverity.Warning); // DICE-2: always shown
                return false;
            }

            return step == TrapFloorDieRollStep.Read;
        }

        internal void CompletePhysicalFloorfallIfSettled()
        {
            if (!host.physicalFloorfallPending) return;
            if (host.trapFloorRoundState == null || host.trapFloorRoundState.Phase != TrapFloorRoundPhase.Floorfall)
            { host.physicalFloorfallPending = false; host.physicalFloorfallActor = PlayerId.Empty; return; }
            if (!FloorDiceRolledAsAsked()) return;
            host.physicalFloorfallPending = false;
            if (host.floorfallService.IsProtectedPhysicalResult(new TrapFloorFloorfallContext(host.trapFloorRoundState.CurrentRoundNumber)))
            { BeginPhysicalFloorfall(); return; }
            TriggerFloorfall();
            host.physicalFloorfallActor = PlayerId.Empty;
        }

        // While a collapse waits for its roll, the turn menu's entry reminds the player instead of being greyed out;
        // after an Undo or a rebuild it picks the wait up again for the player who began it.
        internal void RemindFloorCollapseRoll()
        {
            if (host.trapFloorCollapseState == null || !host.trapFloorCollapseState.IsCollapsePending) return;
            if (!host.physicalFloorCollapsePending)
            {
                host.physicalFloorCollapsePending = true;
                host.physicalFloorCollapseActor = host.trapFloorCollapseState.PendingActorPlayerId;
                AskForFloorDiceRoll(true, true);
                RefreshTrapFloorStatusUi();
            }

            host.FeedbackLine( // COLLAPSE-3: always shown
                "FLOOR TURN — any player: roll the two floor dice (column and row): "
                + "the tile they point at collapses.",
                FeedbackSeverity.Info);
        }

        // COLLAPSE-3 (owner, 2026-10-21: "why we need to click a button and then roll"): during a floor turn the game
        // watches the two floor dice by itself, so throwing them collapses the floor (Collapse Floor still works and
        // reminds). A collapse waiting for its roll after an Undo or a rebuild is picked up again too. Watching costs a
        // few field checks per frame; it never submits a command until the dice were thrown.
        private bool collapseWatching;

        // COLLAPSE-ROLL: the floor waits for a throw of its two dice (watched at a floor turn, or a collapse asked for).
        internal bool WaitsForFloorDiceRoll =>
            collapseWatching || host.physicalFloorCollapsePending
            || (!PlayAssist.IsFree && !floorTurnCollapseDone && host.trapFloorTurnState != null
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn && !host.trapFloorTurnState.IsCurrentFloorFailed);
        private bool floorTurnCollapseDone;

        /// <summary>P7: why the last End Floor Turn was refused here (null when it was not), for the host's answer to a guest.</summary>
        internal string lastFloorTurnRefusal;

        // AUTH-5: Trap Floor's public state (no hands, no face-down contents) as one number, the same on every computer
        // whose game state agrees. Collections are summed so their order does not matter.
        internal ulong PublicStateHash()
        {
            unchecked
            {
                ulong hash = 1469598103934665603UL;
                TrapFloorTurnState turn = host.trapFloorTurnState;
                if (turn != null)
                {
                    hash = Mix(hash, (ulong)turn.CurrentRound);
                    hash = Mix(hash, (ulong)turn.Phase);
                    hash = Mix(hash, turn.IsCurrentFloorFailed ? 1UL : 0UL);
                    hash = Mix(hash, IdHash(turn.ActivePlayerId.Value));
                    hash = Mix(hash, IdHash(turn.FloorOperatorPlayerId.Value));
                    ulong players = 0UL;
                    for (int i = 0; i < turn.PlayerOrder.Count; i++)
                    {
                        PlayerId player = turn.PlayerOrder[i];
                        players += Mix(IdHash(player.Value), (ulong)turn.GetPlayerState(player) + (turn.HasFinishedBuying(player) ? 4UL : 0UL));
                    }

                    hash = Mix(hash, players);
                    // Stage 2: the floor setup (open or not, and the layout the players laid), so a table that missed it
                    // is noticed and sent again.
                    hash = Mix(hash, turn.IsFloorSetupPending ? 1UL : 0UL);
                    ulong laid = 0UL;
                    for (int i = 0; i < turn.FloorArrangement.Count; i++)
                        laid += Mix(IdHash(turn.FloorArrangement[i].Value), (ulong)(i + 1));
                    hash = Mix(hash, laid);
                }

                TrapFloorCollapseState collapse = host.trapFloorCollapseState;
                if (collapse != null)
                {
                    ulong floors = 0UL;
                    for (int i = 0; i < collapse.CollapsedFloors.Count; i++)
                    {
                        TrapFloorCollapsedFloorState floor = collapse.CollapsedFloors[i];
                        floors += Mix(IdHash(floor.FloorCardId.Value), floor.IsTakenPrize ? 2UL : 1UL);
                    }

                    hash = Mix(hash, floors);
                    hash = Mix(hash, collapse.IsCollapsePending ? 1UL : 0UL);
                    if (collapse.IsCollapsePending)
                    {
                        // R2/R3: who the collapse waits for (rules state).
                        // Not the dice revisions it waits from: tables that agree can hold them at different numbers.
                        hash = Mix(hash, IdHash(collapse.PendingActorPlayerId.Value));
                    }
                }

                if (host.trapFloorObjectiveState != null)
                {
                    hash = Mix(hash, host.trapFloorObjectiveState.IsWon ? 1UL : 0UL);
                    hash = Mix(hash, (ulong)host.trapFloorObjectiveState.CollectedKeyCount);
                }

                // Owner, 2026-12-15: spent Insurance. It changes only in commands every computer replays and in the turn
                // outcomes' rules state, so the tables that agree on the rest agree on it too.
                if (host.trapFloorAbilityResolutionState != null)
                    hash = Mix(hash, host.trapFloorAbilityResolutionState.SpentSaveCardsHash());

                // R2/R3 (doc 78): what the rule chains wait for (waiting Traps, owed Spring/Crane moves, asked and
                // recorded Crane rolls, an asked Blind roll). It changes only in commands every computer replays and in
                // the turn outcomes' rules state; a table that missed a step of a chain is noticed and sent again.
                if (host.trapFloorAbilityResolutionState != null)
                    hash = Mix(hash, host.trapFloorAbilityResolutionState.PendingStateHash());

                return hash;
            }
        }

        private static ulong IdHash(Guid id)
        {
            byte[] bytes = id.ToByteArray();
            return BitConverter.ToUInt64(bytes, 0) ^ (BitConverter.ToUInt64(bytes, 8) * 31UL);
        }

        private static ulong Mix(ulong hash, ulong value)
        {
            unchecked
            {
                hash ^= value + 0x9E3779B97F4A7C15UL + (hash << 6) + (hash >> 2);
                hash ^= hash >> 33;
                hash *= 0xFF51AFD7ED558CCDUL;
                return hash ^ (hash >> 33);
            }
        }

        internal void MarkFloorTurnCollapseDone()
        {
            floorTurnCollapseDone = true;
            RecordFloorTurnCollapse(); // COLLAPSE-ONCE
            collapseWatching = false;
        }

        private void ArmFloorCollapseForFloorTurn()
        {
            if (host.trapFloorTurnState == null
                || host.trapFloorCollapseState == null
                || host.trapFloorTemplate == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.FloorTurn)
            {
                collapseWatching = false;
                floorTurnCollapseDone = false;
                return;
            }

            TrackFloorDiceForCollapseMark(); // COLLAPSE-MARK
            // R2/R3: online, this screen's wait follows the rules state at once (the host began the collapse for a throw
            // made here, or another computer began it); offline it is armed below, as before.
            if (host.IsOnlineTable) MirrorCollapsePendingFromRules();
            if (host.physicalFloorCollapsePending || host.undoTransactionInProgress) return;
            if (host.trapFloorCollapseState.IsCollapsePending)
            {
                // Waiting for its roll but not armed (after an Undo or a rebuild): wait for the dice again, silently.
                collapseWatching = false;
                ResetCollapsePreview();
                host.physicalFloorCollapsePending = true;
                host.physicalFloorCollapseActor = host.trapFloorCollapseState.PendingActorPlayerId;
                AskForFloorDiceRoll(true, true);
                RefreshTrapFloorStatusUi();
                return;
            }

            // Owner decision C (2026-11-05): in Free the dice are never watched; a collapse happens only when a player asks for
            // it (Collapse Floor), or by hand.
            if (PlayAssist.IsFree) { collapseWatching = false; return; }
            if (floorTurnCollapseDone
                || !FloorTurnMayCollapse() // COLLAPSE-ONCE: survives an Undo of End Floor Turn
                || host.trapFloorCollapseState.IsBoardExhausted
                || (host.trapFloorCollapseUseCase != null && host.trapFloorCollapseUseCase.NothingLeftToCollapse)) return;
            if (!collapseWatching)
            {
                collapseWatching = true;
                AskForFloorDiceRoll(true, true); // the next throw of both floor dice collapses the floor
                NoteCollapseWatchStart(); // R2/R3: read from the accepted dice (their revisions from now on)
                host.FeedbackLine(
                    (host.trapFloorTurnState.IsFloorTurnBetweenPlayers
                        ? "FLOOR TURN — "
                        : $"ROUND {host.trapFloorTurnState.CurrentRound} ENDED — ")
                        + "any player: roll the two floor dice (column and row) to collapse a tile.",
                    FeedbackSeverity.Info);
                return;
            }

            // R2/R3: only the computer that holds the rules reads the throw and begins the collapse (online the host, for
            // a throw from any computer); a joined computer waits for the collapse to appear in the rules state.
            if (UsesLegacyRuleChains ? !FloorDiceRolledAsAsked() : (!host.IsRulesAuthority || !CollapseWatchRollMade(out collapseWatchThrower))) return;
            collapseWatching = false;
            if (BeginPhysicalFloorCollapse(true)) CompletePhysicalFloorCollapseIfSettled();
        }

        private PlayerId collapseWatchThrower;

        internal bool BeginPhysicalFloorCollapse() => BeginPhysicalFloorCollapse(false);

        // afterThrow (COLLAPSE-3): the dice were already thrown while the floor turn watched them; that throw resolves it.
        private bool BeginPhysicalFloorCollapse(bool afterThrow)
        {
            if (host.physicalFloorCollapsePending
                || host.trapFloorCollapseState == null
                || host.trapFloorCollapseUseCase == null
                || host.trapFloorTurnState == null
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.FloorTurn)
            {
                return false;
            }

            if (host.trapFloorCollapseState.IsBoardExhausted)
            {
                host.ShowMessage("Collapse Floor rejected: the Board has no usable Floors remaining.");
                return false;
            }

            if (!TryGetOfficialFloorfallDieViews(out DieView xAxisDieView, out DieView yAxisDieView))
            {
                host.ShowMessage("Collapse Floor rejected: the two official physical d6 are unavailable.");
                return false;
            }

            if (host.trapFloorCollapseUseCase.NothingLeftToCollapse)
            {
                host.ShowMessage("No tile is left that can collapse."); // B02: Survival's Grand Exit never collapses
                return false;
            }

            // R2/R3: after a watched throw the host begins it for whoever threw (a joined computer's player included).
            PlayerId actor = afterThrow && !UsesLegacyRuleChains ? CollapseActorAfterThrow(collapseWatchThrower) : CollapseActorHere();
            TrapFloorCollapseResult begin = default;
            host.RunAsRulesAuthorityFor(actor, () =>
                begin = host.TableAuthority.Submit<TrapFloorBeginCollapseCommand, TrapFloorCollapseResult>(
                    afterThrow
                        ? new TrapFloorBeginCollapseCommand(host.CreateCommandContext(actor), askedXDieState, askedYDieState)
                        : new TrapFloorBeginCollapseCommand(host.CreateCommandContext(actor))));
            // R4 (doc 78): asked of the host (a joined computer's Collapse Floor): the collapse appears in the rules
            // state when the host has begun it, and this screen follows it from there.
            if (!begin.Succeeded && SentToHost) return false;
            if (!begin.Succeeded)
            {
                host.ShowMessage($"Collapse Floor rejected: {begin.Error}.");
                return false;
            }

            host.physicalFloorCollapsePending = true;
            host.physicalFloorCollapseActor = actor;
            collapseWatching = false;
            ResetCollapsePreview(); // ROUND-1: a new collapse starts with no tile marked
            if (afterThrow) return true; // the throw already made is read now (the asked states are from before it)
            AskForFloorDiceRoll(true, true); // DICE-1: the player rolls them
            RefreshTrapFloorStatusUi();
            host.FeedbackLine( // COLLAPSE-3: an instruction, always shown
                "FLOOR TURN — any player: roll the two floor dice (column and row): the tile they point at collapses.",
                FeedbackSeverity.Info);
            return true;
        }

        // B02 (playtest: "collapse sometimes fails"): the collapse is run by the computer whose player threw the dice
        // (another computer ignores that throw). Online, when the floor operator plays elsewhere, the player here acts.
        private PlayerId CollapseActorHere()
        {
            PlayerId operatorId = host.trapFloorTurnState.FloorOperatorPlayerId;
            if (operatorId.IsEmpty || host.IsPlayerOnThisComputer(operatorId)) return operatorId;
            if (TryGetOfficialFloorfallDieViews(out DieView xDie, out _)
                && xDie.DieState?.BaseState.PhysicalState != null
                && !xDie.DieState.BaseState.PhysicalState.ControllingPlayerId.IsEmpty
                && host.IsPlayerOnThisComputer(xDie.DieState.BaseState.PhysicalState.ControllingPlayerId))
            {
                return xDie.DieState.BaseState.PhysicalState.ControllingPlayerId;
            }

            return host.IsPlayerOnThisComputer(host.localPlayerId) && !host.localPlayerId.IsEmpty ? host.localPlayerId : operatorId;
        }

        internal void CompletePhysicalFloorCollapseIfSettled()
        {
            if (!host.physicalFloorCollapsePending)
            {
                return;
            }

            // DICE-1 fix (owner, 2026-10-21): a die the player is holding to roll does not end the wait (it used to,
            // leaving the collapse pending with no way to finish it and Collapse Floor greyed out).
            if (host.trapFloorCollapseState == null
                || host.trapFloorCollapseUseCase == null
                || !host.trapFloorCollapseState.IsCollapsePending)
            {
                host.physicalFloorCollapsePending = false;
                host.physicalFloorCollapseActor = PlayerId.Empty;
                ResetCollapsePreview(); // ROUND-1
                return;
            }

            // AUTH-4 (authority audit, 2026-11-05): a collapse begun on another computer is finished there; a throw here
            // would be sent for a player this computer does not play and never run.
            PlayerId popupActor = CollapsePopupActor(); // BLINDUI: online, the player who threw this roll
            if (!host.IsPlayerOnThisComputer(popupActor))
            {
                // BLINDUI: another player threw again: this screen's popup of the earlier roll closes; the mark stays.
                if (!collapsePreviewId.IsEmpty && !collapseAskedOfHost) ResetCollapsePreview();
                MarkCollapseTargetForSpectator(); // COLLAPSE-MARK: every other computer shows the marked tile too
                return;
            }

            // R4 (doc 78): this screen's Collapse was sent to the host and has no answer yet: nothing is asked twice.
            if (collapseAskedOfHost) return;

            // R2/R3: the asked roll is read from the rules state and the accepted dice (the collapse's own baseline), so
            // a rebuilt or resynchronised table still knows the roll was made.
            if (UsesLegacyRuleChains ? !FloorDiceRolledAsAsked() : !CollapseRollLiesStill()) return; // DICE-1: wait for the player's roll

            // ROUND-1 (owner, 2026-10-22: "after rolling the game records the tile and highlights it and gives a button to
            // collapse"): a tile on the floor waits for Collapse; dice beyond the floor or on a hole go on to the reroll.
            if (!collapseConfirmed && TryPreviewCollapseTarget(out TabletopObjectId previewId, out TrapFloorCoordinate previewTile))
            {
                // COLLAPSE-POPUP (owner playtest, 2026-12-22: "there's no pop-up… you lagged"): a whole table from the host
                // (or another popup) can close this screen's Collapse popup while the same tile stays marked; it comes back.
                bool popupLost = previewId == collapsePreviewId && host.runtimeUi != null && !host.runtimeUi.IsFocusedRevealOpen;
                if (previewId != collapsePreviewId || popupLost)
                {
                    collapsePreviewId = previewId;
                    collapsePreviewTile = previewTile;
                    ShowFloorfallTarget(previewId);
                    ShowCollapsePopup(previewId, previewTile);
                    RefreshTrapFloorStatusUi();
                }

                return;
            }

            if (!PlayAssist.IsFree && !FloorTurnMayCollapse()) // COLLAPSE-ONCE
            {
                host.physicalFloorCollapsePending = false;
                host.physicalFloorCollapseActor = PlayerId.Empty;
                ResetCollapsePreview();
                floorTurnCollapseDone = true;
                host.FeedbackLine("This floor turn has already collapsed a tile: one collapse per floor turn.", FeedbackSeverity.Warning);
                RefreshTrapFloorStatusUi();
                return;
            }

            ResetCollapsePreview();
            TrapFloorResolveCollapseCommand resolve = new TrapFloorResolveCollapseCommand(
                host.CreateCommandContext(popupActor)); // BLINDUI: the collapse's actor, or online the player who threw
            TrapFloorCollapseResult submitted = host.TableAuthority.Submit<TrapFloorResolveCollapseCommand, TrapFloorCollapseResult>(resolve);
            // R4 (doc 78): a joined computer's Collapse is the host's to make. What follows on this screen (the tile's
            // look, the messages) runs when it comes back; the falls and saves are made by the host after it.
            if (WaitForHost(
                    resolve.Context.Id,
                    back =>
                    {
                        collapseAskedOfHost = false;
                        AfterCollapseResolved((TrapFloorCollapseResult)back);
                    },
                    () =>
                    {
                        collapseAskedOfHost = false;
                        collapseConfirmed = false; // the rolled tile is offered again (or the dice are rolled again)
                    }))
            {
                collapseAskedOfHost = true;
                return;
            }

            AfterCollapseResolved(submitted);
        }

        // R4: true while this screen's Collapse waits for the host's answer.
        private bool collapseAskedOfHost;

        // What follows a Collapse that was run on this table (here at once, or the host's copy of this screen's request).
        private void AfterCollapseResolved(TrapFloorCollapseResult result)
        {
            if (!result.Succeeded)
            {
                host.physicalFloorCollapsePending = false;
                host.physicalFloorCollapseActor = PlayerId.Empty;
                host.ShowMessage($"Collapse Floor rejected: {result.Error}.");
                return;
            }

            if (result.RerollRequired)
            {
                // FLOORS-1: a die beyond a smaller floor is rolled again on its own.
                bool beyond = result.Roll.FloorCardId.IsEmpty;
                bool rerollX = !beyond || result.Roll.XAxisResult > host.trapFloorTemplate.GridColumns;
                bool rerollY = !beyond || result.Roll.YAxisResult > host.trapFloorTemplate.GridRows;
                host.FeedbackLine(beyond // COLLAPSE-3: always shown
                    ? $"Floorfall rolled {result.Roll.XAxisResult}/{result.Roll.YAxisResult}: beyond the "
                        + $"{host.trapFloorTemplate.GridColumns}×{host.trapFloorTemplate.GridRows} floor: roll "
                        + (rerollX && rerollY ? "both dice" : rerollX ? "the column die" : "the row die") + " again."
                    : host.trapFloorCollapseState != null && host.trapFloorCollapseState.IsCollapsed(result.Roll.FloorCardId)
                        ? $"Floor {result.Roll.Coordinate} is already collapsed: roll both floor dice again."
                        // Owner, 2026-11-08: the Grand Exit never collapses. The line does not name the tile.
                        : $"Floor {result.Roll.Coordinate} cannot collapse: roll both floor dice again.",
                    FeedbackSeverity.Warning);
                // DICE-1: the player rolls again (R2/R3: the collapse's rules state now waits for that throw).
                if (UsesLegacyRuleChains) AskForFloorDiceRoll(rerollX, rerollY); // a private development session: as before

                RefreshTrapFloorStatusUi();
                return;
            }

            host.physicalFloorCollapsePending = false;
            host.physicalFloorCollapseActor = PlayerId.Empty;
            floorTurnCollapseDone = true; // COLLAPSE-3: one collapse per floor turn
            RecordFloorTurnCollapse(); // COLLAPSE-ONCE
            ApplyCollapsedFloorPresentation(result.CollapsedFloor.FloorCardId);
            if (!PlayAssist.IsFree) KnockOutPawnsOnCollapsedTile(result.Roll.Coordinate); // FALL-1; decision C: not in Free
            else RemindPawnsOnCollapsedTile(result.Roll.Coordinate); // Free: says who fell, the players act by hand
            ReviewFloorStanding($"collapse {result.Roll.Coordinate}"); // P7: Grand Exit invariant; no-escape (after falls)
            host.selectionState?.ClearAll();
            host.selectionPresenter?.Refresh();
            RefreshTrapFloorStatusUi();
            host.FeedbackLine( // COLLAPSE-3: always shown
                $"Floorfall rolled {result.Roll.XAxisResult}/{result.Roll.YAxisResult}; "
                + $"Floor {result.Roll.Coordinate} collapsed: lift the tile off and set it beside the board, then End Floor Turn "
                + "(it sets the tile aside otherwise)."
                + (result.BoardExhausted ? " The Board is exhausted." : string.Empty),
                FeedbackSeverity.Info);
        }

        // Owner, 2026-12-20 ("a tile collapsed under the player, but he was not eliminated"): Free never puts a player out
        // by itself (decision C), and said nothing, so a pawn on the collapsed tile seemed to survive. It now says who
        // stood there; the players take the pawn off by hand (or a card saves them). Event-time only, no state change.
        private void RemindPawnsOnCollapsedTile(TrapFloorCoordinate collapsedTile)
        {
            if (host.trapFloorTemplate == null || host.matchState == null) return;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition setup = host.trapFloorTemplate.Players[i];
                if (!host.matchState.Seats.TryGetValue(setup.SeatId, out var seat)
                    || seat.OccupantPlayerId.IsEmpty
                    || !TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate tile)
                    || tile != collapsedTile)
                {
                    continue;
                }

                host.FeedbackLine(
                    $"Free: {FormatPlayerName(seat.OccupantPlayerId).ToUpperInvariant()} stood on the collapsed tile at {collapsedTile}. "
                        + "By the rules they fall and are out for this floor, unless a card saves them: do it by hand.",
                    FeedbackSeverity.Warning);
            }
        }

        // FALL-1 (owner, 2026-10-22: "if a floor tile under a player collapses the player gets eliminated"): every
        // player still in whose pawn stands on the collapsed tile is out for the rest of this floor (one Undo step right
        // after the collapse's own). Event-time only.
        private void KnockOutPawnsOnCollapsedTile(TrapFloorCoordinate collapsedTile)
        {
            if (host.trapFloorTurnState == null || host.trapFloorTurnService == null || host.trapFloorTemplate == null) return;
            if (!MakesRuleSteps) return; // R4 (doc 78): falls and saves are rule steps: the host makes them (OnCollapseResolved there)
            bool anyOut = false;
            int stoodThere = 0; // COLLAPSEOUT: what the collapse did to who stood there is written to the log (event-time)
            host.SessionService.BeginUndoBatch();
            try
            {
                for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
                {
                    if (host.trapFloorTurnState.IsCurrentFloorFailed) break;
                    TrapFloorPlayerSetupDefinition setup = host.trapFloorTemplate.Players[i];
                    if (!host.matchState.Seats.TryGetValue(setup.SeatId, out var seat)
                        || seat.OccupantPlayerId.IsEmpty
                        || !IsTurnParticipant(seat.OccupantPlayerId)
                        || host.trapFloorTurnState.GetPlayerState(seat.OccupantPlayerId)
                            == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound
                        || !TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate tile)
                        || tile != collapsedTile)
                    {
                        continue;
                    }

                    PlayerId player = seat.OccupantPlayerId;
                    PlayerId actor = host.physicalFloorCollapseActor.IsEmpty
                        ? host.trapFloorTurnState.FloorOperatorPlayerId
                        : host.physicalFloorCollapseActor;
                    stoodThere++;
                    // Owner, 2026-12-23 ("it should ask the player"): Full and Reminders ask the player (or the teammate with
                    // the Lasso) first; the answer saves them or lets them fall (FollowUpDeclinedFallSaves), and the turn
                    // waits for it. (Free never gets here: the players knock out by hand.)
                    if (!PlayAssist.IsFree && TryAskFallSave(player, collapsedTile, actor.IsEmpty ? player : actor))
                    {
                        Debug.Log($"[Collapse] Tile {collapsedTile}: {FormatPlayerName(player)} stood on it; a card could save them: "
                            + "asked first.", host);
                        continue;
                    }

                    if (TrySaveFromCollapse(player, collapsedTile, actor.IsEmpty ? player : actor)) // step 5
                    {
                        // Never which card (the players are told on screen): only that a save kept the player in.
                        Debug.Log($"[Collapse] Tile {collapsedTile}: {FormatPlayerName(player)} stood on it and is SAVED by an "
                            + "Ability (stays in).", host);
                        continue;
                    }

                    TrapFloorTurnAdvanceResult knocked = SubmitElimination( // AUTH-EFFECTS: every table sees the hole itself
                        player,
                        TrapFloorEliminationReason.Fell,
                        actor.IsEmpty ? player : actor);
                    if (!knocked.Succeeded)
                    {
                        Debug.LogWarning($"[Collapse] Tile {collapsedTile}: {FormatPlayerName(player)} stood on it, but the fall "
                            + $"was refused ({knocked.Error}): the player stays in.", host);
                        continue;
                    }

                    anyOut = true;
                    Debug.Log($"[Collapse] Tile {collapsedTile}: {FormatPlayerName(player)} stood on it and is OUT for this floor"
                        + (host.trapFloorTurnState.IsCurrentFloorFailed ? "; nobody is left: the floor ends." : "."), host);
                    host.FeedbackLine(
                        $"{FormatPlayerName(player).ToUpperInvariant()} fell with the collapsing floor at {collapsedTile}: ELIMINATED for this floor.",
                        FeedbackSeverity.Loss);
                }
            }
            finally
            {
                host.SessionService.EndUndoBatch();
            }

            if (stoodThere == 0) Debug.Log($"[Collapse] Tile {collapsedTile}: no pawn of a player still in stood on it.", host);
            if (!anyOut) return;
            if (host.trapFloorTurnState.IsCurrentFloorFailed)
            {
                host.FeedbackLine(FloorFailedCountsAsWin()
                    ? $"Everyone left has escaped or is out: the floor is won. {FloorEndedChoiceText(true)}"
                    : $"Everyone is out: the floor is lost. {FloorEndedChoiceText()}", FeedbackSeverity.Loss);
                ShowFloorEnded(FloorFailedCountsAsWin()); // FLOOR-2
            }
            else
            {
                TryTakeExitsAfterMove(TabletopObjectId.Empty); // KEYS-1: the players left may all be on the Grand Exit
            }
        }

        // DICE-2 (owner, 2026-10-22: "roll d4 should also record same as d6"): while the turn player is Blind and has no
        // direction yet, the game watches the d4 by itself, so throwing it records the direction (Roll Blind Direction
        // still works and reminds). Per frame: a few field checks; the d4 lookup runs only while it waits to be armed.
        private void ArmBlindDirectionForTurn()
        {
            if (UsesLegacyRuleChains)
            {
                LegacyArmBlindDirectionForTurn(); // a private development session: as before (review R8)
                return;
            }

            if (host.physicalBlindDirectionPending
                || host.undoTransactionInProgress
                || host.trapFloorTurnState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || host.trapFloorAbilityResolutionService == null
                || !TryGetActiveBlindStatus(out TrapFloorBlindStatusState blindStatus)
                || blindStatus.IsDirectionResolved)
            {
                return;
            }

            PlayerId actor = host.trapFloorTurnState.ActivePlayerId;
            if (blindStatus.IsRollAsked)
            {
                // R2/R3: the roll is already asked for in the rules state (after an Undo, a rebuild, a rejoin or a
                // whole table): this screen waits for it again, silently.
                host.physicalBlindDirectionPending = true;
                host.physicalBlindDirectionActor = actor;
                host.physicalBlindDirectionDieId = blindStatus.RollDieId;
                RefreshTrapFloorStatusUi();
                return;
            }

            // R2/R3 (doc 78): the roll is asked for through the table's command by the computer that holds the rules
            // (in the turn player's name), so the d4 as it lies now is the baseline on every computer. The wait and the
            // line to the player follow from the accepted command (OnBlindRollAsked).
            if (!host.IsRulesAuthority
                || host.matchState == null
                || blindAskTriedRevision == host.matchState.Revision
                || !TryGetAvailableBlindD4(out TabletopObjectId dieId, out _))
            {
                return;
            }

            blindAskTriedRevision = host.matchState.Revision; // once per table state: a refusal is not tried every frame
            AskBlindRoll(actor, dieId, 0);
        }

        // ---------- ROUND-1: the rolled tile waits for Collapse ----------

        private TabletopObjectId collapsePreviewId;
        private TrapFloorCoordinate collapsePreviewTile;
        private bool collapseConfirmed;

        // The tile the two floor dice point at, when it is on this floor and still there. Per frame while waiting:
        // two dictionary lookups, no allocation.
        private bool TryPreviewCollapseTarget(out TabletopObjectId floorCardId, out TrapFloorCoordinate tile)
        {
            floorCardId = TabletopObjectId.Empty;
            tile = default;
            if (!host.matchState.Dice.TryGetValue(host.trapFloorTemplate.FloorfallXAxisDieId, out DieState xDie)
                || !host.matchState.Dice.TryGetValue(host.trapFloorTemplate.FloorfallYAxisDieId, out DieState yDie))
            {
                return false;
            }

            int x = xDie.CurrentValue;
            int y = yDie.CurrentValue;
            if (x < TrapFloorCoordinate.MinimumAxisValue || y < TrapFloorCoordinate.MinimumAxisValue
                || x > host.trapFloorTemplate.GridColumns || y > host.trapFloorTemplate.GridRows)
            {
                return false;
            }

            tile = new TrapFloorCoordinate(x, y);
            return host.trapFloorTemplate.TryGetFloorCardId(tile, out floorCardId)
                && !host.trapFloorCollapseState.IsCollapsed(floorCardId);
        }

        private string CollapsePreviewLabel() => $"Collapse tile {collapsePreviewTile}";

        // COLLAPSE-MARK (owner, 2026-11-26: "the collapse highlighter is only appearing on the player who is collapsing. It
        // should appear on every screen"): the computers that do not run the collapse mark the tile the settled floor dice
        // point at from the table's own dice (no popup, no buttons: only the acting player presses Collapse). The dice are
        // watched through their physical revision, so a throw made before the collapse was begun is known too. A few field
        // checks and two dictionary lookups per frame; no allocation.
        private TabletopObjectId collapseSpectatorMarkId;
        private long spectatorDiceRevisionX = -1;
        private long spectatorDiceRevisionY = -1;
        private float spectatorDiceChangedAt = -100f;
        private bool spectatorDiceTracked;
        private bool spectatorPendingSeen;
        private bool spectatorDiceThrown;

        private long FloorDieRevision(TabletopObjectId dieId) =>
            host.matchState != null && host.matchState.Dice.TryGetValue(dieId, out DieState die) ? die.BaseState.PhysicalRevision : -1;

        private void TrackFloorDiceForCollapseMark()
        {
            if (host.trapFloorTemplate == null || host.matchState == null) return;
            long revisionX = FloorDieRevision(host.trapFloorTemplate.FloorfallXAxisDieId);
            long revisionY = FloorDieRevision(host.trapFloorTemplate.FloorfallYAxisDieId);
            if (spectatorDiceTracked && revisionX == spectatorDiceRevisionX && revisionY == spectatorDiceRevisionY) return;
            if (spectatorDiceTracked)
            {
                spectatorDiceChangedAt = Time.unscaledTime;
                if (spectatorPendingSeen) spectatorDiceThrown = true; // thrown while this collapse waits
            }

            spectatorDiceTracked = true;
            spectatorDiceRevisionX = revisionX;
            spectatorDiceRevisionY = revisionY;
        }

        private void MarkCollapseTargetForSpectator()
        {
            if (host.trapFloorTemplate == null || host.matchState == null || host.trapFloorCollapseState == null) return;
            TrackFloorDiceForCollapseMark();
            if (!spectatorPendingSeen)
            {
                spectatorPendingSeen = true;
                // The collapse began right after the throw that settled (the acting computer reads it at once): that throw counts.
                spectatorDiceThrown = Time.unscaledTime - spectatorDiceChangedAt < 6f;
            }

            PhysicalObjectState dieX = DiePhysicalState(host.trapFloorTemplate.FloorfallXAxisDieId);
            PhysicalObjectState dieY = DiePhysicalState(host.trapFloorTemplate.FloorfallYAxisDieId);
            TabletopObjectId mark = TabletopObjectId.Empty;
            TrapFloorCoordinate tile = default;
            bool pointing = spectatorDiceThrown
                && dieX != null && dieY != null
                && dieX.Mode == PhysicalObjectMode.Sleeping && dieY.Mode == PhysicalObjectMode.Sleeping
                && Time.unscaledTime - spectatorDiceChangedAt >= DiceResultPauseSeconds
                && TryPreviewCollapseTarget(out mark, out tile);
            if (!pointing) mark = TabletopObjectId.Empty;
            if (mark == collapseSpectatorMarkId) return;
            collapseSpectatorMarkId = mark;
            if (mark.IsEmpty)
            {
                host.floorfallTargetPresenter?.Clear();
                return;
            }

            ShowFloorfallTarget(mark);
            host.FeedbackLine($"The floor dice point at tile {tile}: it is marked on the board.", FeedbackSeverity.Info);
        }

        /// <summary>Editor scenarios (2026-11-17): the tile the floor dice point at, waiting for Collapse (null: none).</summary>
        internal TrapFloorCoordinate? CollapsePreviewTileForScenario => collapsePreviewId.IsEmpty ? null : collapsePreviewTile;

        // ROUND-1: forgets the marked tile and closes its popup.
        private void ResetCollapsePreview()
        {
            bool wasShown = !collapsePreviewId.IsEmpty;
            collapsePreviewId = TabletopObjectId.Empty;
            collapseConfirmed = false;
            collapseSpectatorMarkId = TabletopObjectId.Empty; // COLLAPSE-MARK
            spectatorPendingSeen = false;
            spectatorDiceThrown = false;
            host.floorfallTargetPresenter?.Clear();
            if (wasShown) CloseFocusedSearchReveal();
        }

        private void ConfirmFloorCollapse()
        {
            if (collapsePreviewId.IsEmpty
                || !host.physicalFloorCollapsePending
                || host.trapFloorTurnState == null
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.FloorTurn)
            {
                return;
            }

            CloseFocusedSearchReveal();
            collapseConfirmed = true;
            CompletePhysicalFloorCollapseIfSettled();
        }

        private void ShowCollapsePopup(TabletopObjectId floorCardId, TrapFloorCoordinate tile)
        {
            if (host.runtimeUi == null) return;
            Texture front = null;
            if (host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out TrapFloorFloorCardState floor)
                && floor.IsRevealed)
            {
                FloorPopupArt(floor, out _, out front);
            }

            ShowRevealFor(CollapsePopupActor(), new FocusedCardRevealModel( // BLINDUI
                floorCardId,
                host.CurrentBoardCardBack(),
                front,
                "THE FLOOR COLLAPSES",
                $"TILE {tile}",
                $"Tile {tile}",
                "The dice point at this tile.",
                $"The two floor dice point at tile {tile} (it is marked on the board). Press Collapse: a player standing "
                    + "on it falls. Throw the dice again to choose another roll.",
                "Collapse",
                ConfirmFloorCollapse));
        }

        // TURN-2: how many Controller Cards the turn player may draw up to the hand limit (Blind: none this turn).
        private bool TryGetHandDrawNeed(out int need, out bool blindNoDraw)
        {
            need = 0;
            blindNoDraw = TryGetActiveBlindStatus(out _);
            if (host.trapFloorTemplate == null
                || !TryGetTrapFloorPlayerSetup(host.trapFloorTurnState.ActivePlayerId, out TrapFloorPlayerSetupDefinition player)
                || !host.matchState.Containers.TryGetValue(player.HandContainerId, out ContainerState hand)
                || !host.matchState.Containers.TryGetValue(player.ControllerDeckId, out ContainerState deck))
            {
                return false;
            }

            int limit = host.trapFloorTemplate.GameDefinition.ControllerConfiguration.MaximumHandSize;
            need = Math.Min(limit - hand.Count, deck.Count);
            return need > 0;
        }

        private void DrawUpToHandLimitForTurn()
        {
            host.ContextMenus.CloseContextMenu();
            if (!TryGetHandDrawNeed(out int need, out bool blindNoDraw) || blindNoDraw) return;
            PlayerId active = host.trapFloorTurnState.ActivePlayerId;
            if (!TryGetTrapFloorPlayerSetup(active, out TrapFloorPlayerSetupDefinition player)) return;
            IReadOnlyDictionary<Transform, TabletopTransformSnapshot> starts =
                host.CaptureContainerCardTransforms(player.ControllerDeckId, player.HandContainerId);
            DrawCardsResult result = host.TableAuthority.Submit<DrawCardsCommand, DrawCardsResult>(new DrawCardsCommand(
                host.CreateCommandContext(active),
                player.ControllerDeckId,
                player.HandContainerId,
                need));
            if (!result.Succeeded)
            {
                host.ApplyLayout(player.ControllerDeckId);
                host.ApplyLayout(player.HandContainerId);
            }

            host.presentationTransitions.AnimateCardsFromCurrentResults(
                starts,
                result.Succeeded ? host.handReflowDuration : host.returnDuration,
                result.Succeeded ? 0.035f : 0f);
            host.FeedbackLine(
                result.Succeeded
                    ? $"{FormatPlayerName(active)} drew {need} Controller Card{(need == 1 ? string.Empty : "s")}."
                    : $"Could not draw: {DrawErrorText(result.Error)}",
                result.Succeeded ? FeedbackSeverity.Info : FeedbackSeverity.Warning);
            RefreshTrapFloorStatusUi();
        }

        internal bool BeginPhysicalBlindDirection()
        {
            if (UsesLegacyRuleChains) return LegacyBeginPhysicalBlindDirection(); // a private development session: as before
            if (host.physicalBlindDirectionPending
                || host.trapFloorAbilityResolutionService == null
                || !TryGetActiveBlindStatus(out TrapFloorBlindStatusState blindStatus)
                || blindStatus.IsDirectionResolved)
            {
                host.ShowMessage("Roll Blind Direction is unavailable.");
                return false;
            }

            if (!TryGetAvailableBlindD4(out TabletopObjectId dieId, out DieView dieView))
            {
                host.ShowMessage("Roll Blind Direction requires an available loose physical d4.");
                return false;
            }

            PlayerId actor = host.trapFloorTurnState.ActivePlayerId;
            // R2/R3: asked through the table's command (the player's own; the wait follows it: OnBlindRollAsked).
            if (!AskBlindRoll(actor, dieId, 0)) // DICE-1: the player rolls it
            {
                if (SentToHost) return true; // R4 (doc 78): asked of the host; this screen says so when the ask arrives (OnBlindRollAsked)
                host.ShowMessage("Roll Blind Direction is unavailable.");
                return false;
            }

            host.ShowMessage($"BLIND — {FormatPlayerName(actor)}, roll the d4 for your direction.");
            return true;
        }

        internal void CompletePhysicalBlindDirectionIfSettled()
        {
            if (UsesLegacyRuleChains)
            {
                LegacyCompletePhysicalBlindDirectionIfSettled(); // a private development session: as before (review R8)
                return;
            }

            if (!host.physicalBlindDirectionPending) return;
            if (host.matchState == null
                || host.trapFloorAbilityResolutionService == null
                || !TryGetActiveBlindStatus(out TrapFloorBlindStatusState blindStatus)
                || blindStatus.IsDirectionResolved
                || host.physicalBlindDirectionActor != host.trapFloorTurnState.ActivePlayerId
                || !host.matchState.Dice.TryGetValue(host.physicalBlindDirectionDieId, out DieState die))
            {
                if (host.IsRulesAuthority)
                {
                    CancelPhysicalBlindDirection("Blind direction roll cancelled because its active status changed.");
                }
                else
                {
                    // R2/R3: a joined computer only stops showing the wait; the host holds the rules.
                    host.physicalBlindDirectionPending = false;
                    host.physicalBlindDirectionActor = PlayerId.Empty;
                    host.physicalBlindDirectionDieId = TabletopObjectId.Empty;
                    RefreshTrapFloorStatusUi();
                }

                return;
            }

            // R2/R3 (doc 78): only the computer that holds the rules reads the d4 (offline: this one; online: the host,
            // for every seat), from the accepted table: the die asked for lies still with a state accepted after the ask
            // (P7 DICE-EVENT: an accepted roll counts even when the d4 rests where it was with the same face), and that
            // state is the rest of a player's roll (MP-2: not a die that only settled again). A cocked d4 is not at
            // rest on a face: the wait goes on (the thrower's screen says so).
            if (!host.IsRulesAuthority
                || !blindStatus.IsRollAsked
                || blindStatus.RollDieId != host.physicalBlindDirectionDieId
                || !TrapFloorPendingRollRules.IsBlindRollMade(blindStatus, die)
                || !IsPlayerRollRest(die)
                || blindReadTriedRoll == PlayerRollNumber(die))
            {
                return;
            }

            blindReadTriedRoll = PlayerRollNumber(die); // each roll is read once (a read taken back by Undo waits for a new roll)
            ReadBlindRoll(host.physicalBlindDirectionActor, host.physicalBlindDirectionDieId);
        }

        // P8A: the card's d4 map in words ("1 Left · 2 Down · 3 Right · 4 Up").
        private static string BlindMapText(TrapFloorBlindStatusState status)
        {
            if (status == null || status.DirectionMapping == null) return string.Empty;
            string[] parts = new string[4];
            for (int i = 1; i <= 4; i++) parts[i - 1] = $"{i} {status.DirectionMapping.Resolve(i)}";
            return string.Join(" · ", parts);
        }

        internal void CancelPhysicalBlindDirection(string message)
        {
            PlayerId actor = host.physicalBlindDirectionActor;
            host.physicalBlindDirectionPending = false;
            host.physicalBlindDirectionActor = PlayerId.Empty;
            host.physicalBlindDirectionDieId = TabletopObjectId.Empty;
            // R4 fix 10: never on a joined computer of a shared table (its revision follows the host's commands only).
            if (host.undoTransactionInProgress && host.matchState != null && !actor.IsEmpty && MakesRuleSteps)
            {
                host.matchState.AdvanceRevision(
                    CommandId.New(),
                    actor,
                    AuthoritativeActionKind.Unspecified,
                    AuthoritativeActionRecordMode.CancelTransaction);
            }
            host.ShowMessage(message);
        }

        internal bool TryGetAvailableBlindD4(
            out TabletopObjectId dieId,
            out DieView dieView)
        {
            if (host.matchState != null)
            {
                foreach (KeyValuePair<TabletopObjectId, DieState> pair in host.matchState.Dice)
                {
                    if (pair.Value.SideCount == 4
                        && host.Registry.TryGetDieView(pair.Key, out DieView candidate)
                        && candidate.PhysicalObject != null
                        && candidate.PhysicalObject.OwnsLooseTransform
                        && !candidate.PhysicalObject.IsHeld)
                    {
                        dieId = pair.Key;
                        dieView = candidate;
                        return true;
                    }
                }
            }

            dieId = TabletopObjectId.Empty;
            dieView = null;
            return false;
        }

        internal bool TryGetOfficialFloorfallDieViews(
            out DieView xAxisDieView,
            out DieView yAxisDieView)
        {
            xAxisDieView = null;
            yAxisDieView = null;
            return host.trapFloorTemplate != null
                && host.Registry.TryGetDieView(host.trapFloorTemplate.FloorfallXAxisDieId, out xAxisDieView)
                && host.Registry.TryGetDieView(host.trapFloorTemplate.FloorfallYAxisDieId, out yAxisDieView)
                && xAxisDieView.PhysicalObject != null
                && yAxisDieView.PhysicalObject != null
                && !xAxisDieView.PhysicalObject.IsHeld
                && !yAxisDieView.PhysicalObject.IsHeld
                && xAxisDieView.PhysicalObject.OwnsLooseTransform
                && yAxisDieView.PhysicalObject.OwnsLooseTransform
                && !xAxisDieView.BoundState.IsUserLocked
                && !yAxisDieView.BoundState.IsUserLocked;
        }

        public TrapFloorRoundSearchResult SearchFloormasterDeck()
        {
            return SearchFloormasterDeck(host.localPlayerId);
        }

        public TrapFloorRoundSearchResult SearchFloormasterDeck(PlayerId searchingPlayerId)
        {
            host.EnsureInitialized();
            if (host.trapFloorRoundOrchestrationService == null || host.floormasterLifecycleState == null)
            {
                throw new InvalidOperationException("Floormaster Search is available only in the active Trap Floor session.");
            }

            TrapFloorRoundSearchResult result = host.trapFloorRoundOrchestrationService.Search(
                new TrapFloorFloormasterSearchRequest(host.CreateCommandContext(searchingPlayerId)));
            if (!result.Succeeded)
            {
                string detail = result.Error == TrapFloorRoundOrchestrationError.FloormasterLifecycleRejected
                    ? result.LifecycleError.ToString()
                    : result.Error.ToString();
                host.ShowMessage($"Floormaster Search rejected: {detail}.");
                return result;
            }

            host.ApplyLayout(host.trapFloorTemplate.FloormasterDeckId);
            if (result.ReshuffledDiscard)
            {
                host.ApplyLayout(host.trapFloorTemplate.FloormasterDiscardId);
            }

            CardView pendingCardView = FindCardView(result.PendingCard.CardId);
            pendingCardView.ApplyAcceptedState();
            host.RefreshCardContentVisibility();
            string reshuffleStatus = result.ReshuffledDiscard ? " Discard reshuffled first." : string.Empty;
            host.ShowMessage(
                $"{FormatPlayerName(result.PendingCard.SearchingPlayerId)} searched: {result.PendingCard.Category} pending.{reshuffleStatus}");
            return result;
        }

        public TrapFloorRoundTriggerResult CompletePendingFloormasterTrigger()
        {
            host.EnsureInitialized();
            if (host.trapFloorRoundOrchestrationService == null || host.floormasterLifecycleState == null)
            {
                throw new InvalidOperationException("Floormaster Trigger completion is available only in the active Trap Floor session.");
            }

            TrapFloorPendingFloormasterCard pendingCard = host.floormasterLifecycleState.PendingCard;
            if (pendingCard == null)
            {
                host.ShowMessage("There is no searched card waiting to be resolved.");
                return TrapFloorRoundTriggerResult.Failure(
                    CommandResultStatus.Rejected,
                    TrapFloorRoundOrchestrationError.PendingCardStateMismatch);
            }

            TrapFloorRoundTriggerResult result = host.trapFloorRoundOrchestrationService.CompleteTrigger(
                new CompletePendingFloormasterCardRequest(host.CreateCommandContext(), pendingCard.CardId));
            if (!result.Succeeded)
            {
                string detail = result.Error == TrapFloorRoundOrchestrationError.FloormasterLifecycleRejected
                    ? result.LifecycleError.ToString()
                    : result.Error.ToString();
                host.ShowMessage($"The searched card could not be marked done: {detail}.");
                return result;
            }

            host.ApplyLayout(host.trapFloorTemplate.FloormasterDiscardId);
            host.RefreshCardContentVisibility();
            host.ShowMessage("Searched card discarded. Its effect is carried out by the players at the table.");
            return result;
        }

        public TrapFloorRoundActionResult CompleteFloorfallPhase()
        {
            host.EnsureInitialized();
            if (host.trapFloorRoundOrchestrationService == null)
            {
                throw new InvalidOperationException("Floorfall phase progression is available only in the active Trap Floor session.");
            }

            TrapFloorRoundActionResult result = host.trapFloorRoundOrchestrationService.CompleteFloorfallPhase(
                new TrapFloorRoundActionRequest(host.CreateCommandContext()));
            host.ShowMessage(result.Succeeded
                ? "Floorfall done. Check together that your mode's Floorfalls were all rolled."
                : $"Floorfall phase completion rejected: {result.Error}.");
            return result;
        }

        public TrapFloorRoundActionResult CompleteEndPhase()
        {
            host.EnsureInitialized();
            if (host.trapFloorRoundOrchestrationService == null)
            {
                throw new InvalidOperationException("End phase progression is available only in the active Trap Floor session.");
            }

            int completedRound = host.trapFloorRoundState.CurrentRoundNumber;
            TrapFloorRoundActionResult result = host.trapFloorRoundOrchestrationService.CompleteEnd(
                new TrapFloorRoundActionRequest(host.CreateCommandContext()));
            if (!result.Succeeded)
            {
                host.ShowMessage($"End completion rejected: {result.Error}.");
            }
            else if (host.trapFloorRoundState.IsScheduleCompleted)
            {
                host.ShowMessage("Round 10 schedule complete. Win/loss remains unresolved.");
            }
            else
            {
                host.ShowMessage($"Round {completedRound} End acknowledged. Round {host.trapFloorRoundState.CurrentRoundNumber} begins at Start.");
            }

            return result;
        }

        internal void AnimateAcceptedDieResult(TabletopObjectId dieId)
        {
            for (int i = 0; i < host.Registry.dieViews.Count; i++)
            {
                DieView view = host.Registry.dieViews[i];
                if (view == null || !view.IsBound || view.ObjectId != dieId)
                {
                    continue;
                }

                view.ApplyAcceptedState();
                TabletopTransformSnapshot destination = host.presentationTransitions.Capture(view.transform);
                host.presentationTransitions.AnimateFromCurrentResult(
                    view.transform,
                    new TabletopTransformSnapshot(
                        destination.Position + (Vector3.up * 0.18f),
                        destination.Rotation * Quaternion.Euler(30f, 210f, 20f),
                        destination.LocalScale),
                    host.settleDuration,
                    0.12f);
                return;
            }
        }

        // F3: before a turn ends, list what End Turn will apply (waiting Traps, a launch move) and ask.
        internal void RequestEndTurn(bool skipped)
        {
            if (host.trapFloorTurnState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || host.runtimeUi == null)
            {
                AdvanceTrapFloorTurn(skipped);
                return;
            }

            PlayerId actor = host.trapFloorTurnState.ActivePlayerId;
            if (!host.IsPlayerOnThisComputer(actor))
            {
                AdvanceTrapFloorTurn(skipped); // AUTH-2: says whose computer ends it, changes nothing here
                return;
            }

            FlushCraneLanding(true); // a Crane's pawn still in the air lands first
            RevealWaitingLandingTile(true); // the tile under the pawn turns over first, then the turn ends
            List<string> lines = new List<string>(4);
            if (PendingEndTurnEffects(actor, lines) == 0)
            {
                AdvanceTrapFloorTurn(skipped);
                return;
            }

            if (PlayAssist.IsQuiet)
            {
                // Doc 57: no "apply and end turn?" question; the turn passes and the referee says what came with it.
                host.Whisper($"{host.PlayerLabel(actor)} still has to do: {string.Join("; ", lines)} (by hand)");
                AdvanceTrapFloorTurn(skipped);
                return;
            }

            int reactions = CountUsableReactions(actor);
            string body = $"{(skipped ? "Skipping" : "Ending")} {host.PlayerLabel(actor)}'s turn applies:\n• "
                + string.Join("\n• ", lines)
                + (reactions > 0
                    ? $"\n\nYou hold {reactions} Reaction{(reactions == 1 ? string.Empty : "s")} that can stop it."
                    : "\n\nPlay a Reaction (Dodge, Shield) first if you want to stop it.");
            Action close = () => host.runtimeUi?.CloseTabletopPopup();
            List<PopupActionOption> options = new List<PopupActionOption>(3);
            if (reactions > 0)
            {
                // Owner, 2026-10-20: the player is helped to stop the trap before it applies.
                options.Add(new PopupActionOption("Use a Reaction…", true, () =>
                {
                    close();
                    ShowReactionOffer(actor);
                }));
            }

            options.Add(new PopupActionOption(
                skipped ? "Apply and Skip" : "Apply and End Turn",
                true,
                () =>
                {
                    close();
                    AdvanceTrapFloorTurn(skipped);
                }));
            options.Add(new PopupActionOption("Not yet", true, close));
            host.runtimeUi.ShowContextMenu(
                TurnPromptPosition(),
                skipped ? "SKIP TURN?" : "END TURN?",
                body,
                options.ToArray(),
                close,
                _ => close());
        }

        // What End Turn would apply for this player now; fills lines when given. No game state changes.
        internal int PendingEndTurnEffects(PlayerId player, List<string> lines)
        {
            if (host.trapFloorAbilityResolutionState == null || player.IsEmpty)
            {
                return 0;
            }

            int count = 0;
            if (HasPendingLaunchMove(player))
            {
                count++;
                lines?.Add("Your pawn moves onto the lit tile, and that tile flips.");
            }

            IReadOnlyList<TrapFloorTrapResolutionRecord> records = host.trapFloorAbilityResolutionState.TrapRecords;
            for (int i = 0; i < records.Count; i++)
            {
                TrapFloorTrapResolutionRecord record = records[i];
                if (!record.IsPending
                    || record.AffectedPlayerId != player
                    || !record.Content.HasSupportedAssistedTrapEffect)
                {
                    continue;
                }

                count++;
                lines?.Add($"{record.Content.DisplayName}: {TrapEffectText(record.Content.TrapEffect)}");
            }

            return count;
        }

        internal static string TrapEffectText(TrapFloorTrapEffectCategory effect)
        {
            switch (effect)
            {
                case TrapFloorTrapEffectCategory.EliminateForCurrentRound: return "you are OUT for the rest of this floor.";
                case TrapFloorTrapEffectCategory.BlindNextRound: return "BLIND next round (no draw, random direction).";
                case TrapFloorTrapEffectCategory.SlowNextRound: return "SLOW next round (less movement).";
                case TrapFloorTrapEffectCategory.StickyNextRound: return "STUCK next round.";
                case TrapFloorTrapEffectCategory.SpringLaunch: return "your pawn is launched across the board (off the edge, you fall).";
                case TrapFloorTrapEffectCategory.CraneDrop: return "the Crane drops your pawn where the dice say (roll them first).";
                default: return "applied.";
            }
        }

        private string remindersOverrideKey;
        private float remindersOverrideAt = -100f;

        // Reminders: what a Full turn would still do before it ends (a collapse owed in a floor turn; a Trap or a Trap's
        // move still waiting on the turn player). The first press warns; a second press within 15 s ends the turn, and
        // what was left is recorded as skipped (P8A batch 4, RM-1: never applied later, never warned about again).
        private bool RemindersAllowsEnd(bool floorTurn, PlayerId actorForReminder)
        {
            remindersOverrideUsed = false;
            // A private room's host running a joined computer's End Turn: that computer already warned and its player
            // pressed again (the warning is theirs to see, not the host's), as before.
            // R4 fix 2: the same for the host's own forced step (HOST-FORCE, "no soft-locks"): Skip turn / end the floor turn
            // from the host menu is no End Turn request of that player, so nothing waits for their second press.
            if (hostForcedStep || (host.IsActingForAnotherComputer && !host.IsOnlineTable)) return true; // a forced step also covers a seat whose player has left
            string left = null;
            if (floorTurn && FloorTurnCollapseOwed(anyLevel: true))
                left = "this floor turn has not collapsed a tile yet. Roll the two floor dice to collapse one";
            else if (!floorTurn && !actorForReminder.IsEmpty && host.trapFloorAbilityResolutionState != null)
                left = RemindersLeftOnTurn(actorForReminder);

            if (left == null) return true;
            if (host.IsActingForAnotherComputer)
            {
                // R4 (doc 78): the host ending a joined computer's turn. The warning was that player's to see, on their
                // own screen; that they pressed End Turn again came with their request (per seat). Without it the turn
                // is kept and they are told what is left.
                if (joinedEndTurnAcknowledged)
                {
                    host.FeedbackLine($"Ended anyway (Reminders): {left.Split('.')[0]}.", FeedbackSeverity.Info);
                    return true;
                }

                lastFloorTurnRefusal = floorTurn
                    ? $"Reminder: {left}, or press End Floor Turn again to end anyway."
                    : $"Reminder: {left}. Or press End Turn again to skip it: it will not be applied later.";
                return false;
            }

            string key = $"{(floorTurn ? "floor" : "turn")}|{host.trapFloorTurnState.CurrentRound}|{actorForReminder.Value}|{left}";
            if (remindersOverrideKey == key && Time.unscaledTime - remindersOverrideAt < 15f)
            {
                remindersOverrideKey = null;
                remindersOverrideUsed = true; // R4: travels with a joined computer's End Turn request
                host.FeedbackLine($"Ended anyway (Reminders): {left.Split('.')[0]}.", FeedbackSeverity.Info);
                return true;
            }

            remindersOverrideKey = key;
            remindersOverrideAt = Time.unscaledTime;
            host.FeedbackLine(floorTurn
                ? $"Reminder: {left}, or press End Floor Turn again to end anyway."
                : $"Reminder: {left}. Or press End Turn again to skip it: it will not be applied later.", FeedbackSeverity.Warning);
            return false;
        }

        // P8A batch 4 (RM-2): what the turn player still has to do, in the words of the action itself. Null: nothing.
        private string RemindersLeftOnTurn(PlayerId player)
        {
            if (TryGetPendingLaunchTarget(player, out TabletopObjectId target))
            {
                string where = host.trapFloorTemplate.TryGetFloorCardState(host.matchState, target, out TrapFloorFloorCardState tile)
                    ? $" ({tile.Coordinate.X},{tile.Coordinate.Y})"
                    : string.Empty;
                return $"a Trap sends {FormatPlayerName(player)}'s pawn to the lit tile{where}. Move the pawn there";
            }

            if (!TryGetOldestPendingTrap(player, out TrapFloorTrapResolutionRecord trap)) return null;
            if (trap.Content.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop)
            {
                return IsCraneRollReady(trap.FloorCardId)
                    ? $"{trap.Content.DisplayName} waits on {FormatPlayerName(player)}: the dice are rolled. Choose Apply (turn menu or the Crane tile's menu)"
                    : $"{trap.Content.DisplayName} waits on {FormatPlayerName(player)}: roll the two floor dice (first die = column, second = row), then choose Apply";
            }

            // QA F4 (2026-12-22): Free and Reminders show no Trap popup, and the pawn covers the tile: the turn menu first.
            return PlayAssist.IsQuiet
                ? $"{trap.Content.DisplayName} waits on {FormatPlayerName(player)}. Choose Apply in the turn menu (or the Trap tile's menu)"
                : $"{trap.Content.DisplayName} waits on {FormatPlayerName(player)}. Choose Apply in its popup, in the turn menu, or in the Trap tile's menu";
        }

        internal void AdvanceTrapFloorTurn()
        {
            AdvanceTrapFloorTurn(false);
        }

        internal void SkipTrapFloorTurn()
        {
            AdvanceTrapFloorTurn(true);
        }

        internal void AdvanceTrapFloorTurn(bool skipped)
        {
            // R4 (doc 78, "turn flow as host commands"): every rules step of a turn's end is a command in the table's
            // one ordered stream (TrapFloorCartridge.TurnFlow.cs), so the host's own End Turn needs no outcome message
            // (N3b's one-change path was removed in R6).
            AdvanceTrapFloorTurnHere(skipped);
        }

        private void AdvanceTrapFloorTurnHere(bool skipped)
        {
            lastFloorTurnRefusal = null; // P7: set again below only when the game's rule refuses this one
            host.EnsureInitialized();
            if (host.trapFloorTurnState == null || host.trapFloorTurnService == null)
            {
                host.ShowMessage("Turn tracking is unavailable outside Trap Floor.");
                return;
            }
            if (host.trapFloorTurnState.IsCurrentFloorFailed)
            {
                ShowFloorEnded(FloorFailedCountsAsWin()); // FLOORS-1: everyone out loses the floor (Survival: won if someone escaped)
                return;
            }

            if (host.trapFloorTurnState.IsBuyPhase)
            {
                // Rules v1.151126: the Buy Phase ends when every player still in has pressed Done Buying.
                lastFloorTurnRefusal = "Buy Phase: every player finishes buying first (Done Buying).";
                host.ShowMessage(lastFloorTurnRefusal);
                return;
            }

            bool wasFloorTurn = host.trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn;
            // AUTH-2 (authority audit, 2026-11-05): a turn is ended only on the computer that plays the player (or floor
            // operator) whose turn it is. Elsewhere it would change this table alone and the tables would drift apart.
            PlayerId turnOwner = wasFloorTurn
                ? host.trapFloorTurnState.FloorOperatorPlayerId
                : host.trapFloorTurnState.ActivePlayerId;
            if (!turnOwner.IsEmpty && !host.IsPlayerOnThisComputer(turnOwner))
            {
                host.ShowMessage($"It's {FormatPlayerName(turnOwner)}'s turn: their computer ends it.");
                return;
            }

            // R2/R3: on the collapse actor's own screen this is its popup, as before; the host ending the floor turn while
            // a joined player is the actor works out whether that player's screen has the button (CollapseTileWaitsForItsButton).
            if (wasFloorTurn && CollapseTileWaitsForItsButton(out TrapFloorCoordinate waitingCollapseTile))
            {
                // ROUND-1: the dice already point at a tile; it collapses first (Undo takes the roll back instead).
                string pressCollapseFirst = $"Press Collapse tile {waitingCollapseTile} first (or Undo the roll), then End Floor Turn.";
                if (host.IsActingForAnotherComputer) lastFloorTurnRefusal = pressCollapseFirst; // the host's answer to the joined computer
                host.FeedbackLine(pressCollapseFirst, FeedbackSeverity.Warning);
                return;
            }

            // P7 Gate 0 (s153): in Full the floor turn may not end while its collapse is still owed (the same conditions
            // the game arms the dice with). Decided where the turn is ended for real: offline, on a host, on a private
            // host (a joined legacy computer asks its host, which decides with its own state).
            if (wasFloorTurn && !(host.HasOnline && host.Online.IsJoinedSharedClient) && FloorTurnCollapseOwed())
            {
                lastFloorTurnRefusal = "Full: the floor must collapse first. Roll the two floor dice, then End Floor Turn.";
                host.FeedbackLine(lastFloorTurnRefusal, FeedbackSeverity.Warning);
                RefreshTrapFloorStatusUi();
                return;
            }

            // Owner, 2026-12-23: Full asked whether a card saves a player from a fall; the turn waits for the answer.
            if (host.trapFloorAbilityResolutionState != null
                && host.trapFloorAbilityResolutionState.TryGetOpenCollapseAsk(out TrapFloorFallChoice fallAsk))
            {
                lastFloorTurnRefusal = $"Wait: {FormatPlayerName(fallAsk.Answerer)} chooses first whether "
                    + $"{SaveCardName(fallAsk.CardInstanceId, "a card")} saves {FormatPlayerName(fallAsk.PlayerId)} from the fall.";
                host.FeedbackLine(lastFloorTurnRefusal, FeedbackSeverity.Warning);
                fallAskShown = false; // the question shows again on the answerer's screen
                return;
            }

            // P8A (owner, 2026-11-12): Reminders enforces nothing, but never ends a turn silently past a rule it would
            // have applied: it says what is left and the same button pressed again ends the turn anyway.
            remindersOverrideUsed = false;
            if (PlayAssist.Level == PlayAssistLevel.Reminders && !RemindersAllowsEnd(wasFloorTurn, actorForReminder: wasFloorTurn
                    ? host.trapFloorTurnState.FloorOperatorPlayerId
                    : host.trapFloorTurnState.ActivePlayerId))
            {
                RefreshTrapFloorStatusUi();
                return;
            }

            bool pressedPastReminder = remindersOverrideUsed;
            remindersOverrideUsed = false;

            if (wasFloorTurn && host.physicalFloorCollapsePending)
            {
                // B02 (playtest): a collapse still waiting for its roll stops waiting when the floor turn ends, so a
                // later throw in a player turn never resolves it. The next floor turn picks it up again.
                host.physicalFloorCollapsePending = false;
                host.physicalFloorCollapseActor = PlayerId.Empty;
                ResetCollapsePreview();
                host.FeedbackLine("The floor turn ended before the dice were rolled: no tile collapsed.", FeedbackSeverity.Warning);
            }

            // AUTH-ET (owner approval, 2026-11-06): a joined computer no longer ends the turn on its own copy and pushes the
            // whole table. It asks the host, which checks that this connection plays the turn's seat and that the turn is
            // still the one asked about, ends it once, and sends everyone the resulting table. Offline and on the host the
            // turn ends here as before.
            // R2/R3 (doc 78): a joined computer no longer starts the Crane's roll itself at End Turn. The request goes to
            // the host, which finds the waiting Crane in the rules state, asks for its roll there (this screen then throws
            // the dice) and keeps the turn until the pawn has landed.
            // R4 (doc 78): on a joined computer of a normal shared table that request is a command of the table's own
            // stream (TrapFloorEndTurnCommand, with this seat's Reminders acknowledgement); the host ends the turn with
            // the same steps it uses for its own. Nothing of the turn's end runs here.
            if (host.IsOnlineTable && !host.IsRulesAuthority)
            {
                if (AskHostToEndTurn(skipped, pressedPastReminder)) host.ShowMessage("Ending the turn: the host confirms it.");
                else host.ShowMessage("The turn could not be ended from this computer now.");
                return;
            }

            if (host.TrySendEndTurnToHost(TrapFloorEndTurnRequest.For(host.trapFloorTurnState, skipped))) // a private room's host
            {
                host.ShowMessage("Ending the turn: the host confirms it.");
                return;
            }

            bool reactivatesPlayers = wasFloorTurn && host.trapFloorTurnState.IsCurrentFloorFailed; // knocked out = out for the floor
            PlayerId actor = host.trapFloorTurnState.IsCurrentFloorFailed
                ? host.trapFloorTurnState.PlayerOrder[0]
                : host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                ? host.trapFloorTurnState.ActivePlayerId
                : host.trapFloorTurnState.FloorOperatorPlayerId;
            TrapFloorTurnAdvanceResult result = default;
            bool knockedOut = false;
            string trapSummary = string.Empty;
            int tilesSetAside = 0;
            host.SessionService.BeginUndoBatch();
            try
            {
                // Owner, 2026-10-21: a collapsed tile nobody lifted off is set beside the board as the floor turn ends.
                if (wasFloorTurn) tilesSetAside = SetCollapsedTilesAside();

                if (host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn)
                {
                    RevealWaitingLandingTile(true); // a tile still waiting turns over before the turn passes
                }

                // A Trap left waiting is applied before the turn passes (G2c); only a Reaction prevents it.
                // Doc 58 (owner, 2026-11-03: "applying the effect is still there in the no-assist mode"): with Assist FREE
                // or REMINDERS nothing is applied for the players; the referee has already said what waits.
                if (!PlayAssist.IsQuiet
                    && !host.trapFloorTurnState.IsCurrentFloorFailed
                    && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                    && !ApplyPendingTrapsBeforeTurnEnds(actor, out trapSummary))
                {
                    return;
                }

                // P8A batch 4 (RM-1): Reminders applies nothing; a turn ended with an occurrence still open was ended on
                // purpose (the warning was pressed through, here or on the player's own computer). It is recorded as
                // skipped: never applied later (a later Apply would schedule it for the wrong round), never warned again.
                if (PlayAssist.Level == PlayAssistLevel.Reminders
                    && !host.trapFloorTurnState.IsCurrentFloorFailed
                    && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                    && host.trapFloorAbilityResolutionService != null)
                {
                    int skippedCount = TurnStep(TrapFloorTurnStepKind.SkipUnresolved, actor, actor).Count; // R4: a command
                    if (skippedCount > 0)
                    {
                        LegacyForgetCraneRoll(true);
                        host.abilityTargetPresenter?.ClearCurrent();
                        trapSummary += $"Skipped (Reminders): {skippedCount} Trap effect{(skippedCount == 1 ? string.Empty : "s")} not applied; "
                            + $"{(skippedCount == 1 ? "it" : "they")} will not be applied later. ";
                    }
                }

                // A waiting Trap knocked the player out: the turn has already passed on, so it is not ended twice.
                knockedOut = !wasFloorTurn
                    && (host.trapFloorTurnState.IsCurrentFloorFailed
                        || host.trapFloorTurnState.GetPlayerState(actor)
                            == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound);
                if (!knockedOut && !wasFloorTurn) RememberPrizeLeft(actor);
                if (!wasFloorTurn) EndAbilityOffer(); // ABIL-DECK: what was not bought goes back; the deck is shuffled
                // B01 (playtest): an unfinished payment ends with the turn, so it never blocks the next player.
                if (!wasFloorTurn) DropPendingPayment("The unfinished payment ended with the turn.");
                if (!knockedOut)
                {
                    // R4 (doc 78): the turn passing and the Buy Phase opening are commands of the table's stream.
                    result = TurnStep(skipped ? TrapFloorTurnStepKind.Skip : TrapFloorTurnStepKind.Advance, actor, actor).Turn;
                    if (result.Succeeded && wasFloorTurn) OpenBuyPhaseAfterCollapse(actor); // rules v1.151126: buy after every collapse
                }
            }
            finally
            {
                host.SessionService.EndUndoBatch();
            }

            if (!knockedOut && !result.Succeeded)
            {
                string action = skipped ? "Skip Turn" : "End Turn";
                host.ShowMessage($"{trapSummary}{action} rejected: {result.Error}.");
                return;
            }

            // P8A batch 4: a roll never carries into another turn (R2/R3: a Crane's roll belongs to the round it was asked in).
            LegacyForgetCraneRoll(false);

            if (host.trapFloorAbilityResolutionService != null
                && HasMovementAssistance()
                && TurnStep(TrapFloorTurnStepKind.ClearAssistance, actor).Count > 0) // R4: a command
            {
                host.abilityTargetPresenter?.ClearCurrent();
                if (host.undoTrackedMatch == host.matchState && host.undoHistory.CurrentStateIndex >= 0)
                    host.undoHistory.ReplaceCurrentState(host.SessionService.CaptureUndoSnapshot());
            }

            RefreshTrapFloorStatusUi();
            string skip = (skipped ? $"{FormatPlayerName(actor)} skipped. " : string.Empty) + trapSummary;
            if (wasFloorTurn)
            {
                string reactivated = reactivatesPlayers ? " All Players reactivated." : string.Empty;
                string setAside = tilesSetAside == 0
                    ? string.Empty
                    : $" {(tilesSetAside == 1 ? "The collapsed tile was" : $"{tilesSetAside} collapsed tiles were")} set beside the board.";
                host.ShowMessage(host.trapFloorTurnState.IsBuyPhase
                    ? $"ROUND {host.trapFloorTurnState.CurrentRound} — BUY PHASE: everyone draws 3 Abilities, buys, then Done Buying. "
                        + $"{FormatPlayerName(host.trapFloorTurnState.NextPlayerId)} plays next.{reactivated}{setAside}"
                    : $"ROUND {host.trapFloorTurnState.CurrentRound} — "
                        + $"{FormatPlayerName(host.trapFloorTurnState.ActivePlayerId)} turn.{reactivated}{setAside}");
                // NEXT-1 popup off (owner, 2026-10-24): the effects show on the player card's Status chip.
            }
            else if (host.trapFloorTurnState.IsCurrentFloorFailed)
            {
                host.FeedbackLine(FloorFailedCountsAsWin() // MODE-1
                    ? $"{skip}Everyone left has escaped or is out: the floor is won. {FloorEndedChoiceText(true)}"
                    : $"{skip}Everyone is out: the floor is lost. {FloorEndedChoiceText()}", FeedbackSeverity.Loss);
                ShowFloorEnded(FloorFailedCountsAsWin()); // FLOOR-2: the next phase popup at once
            }
            else if (host.trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn)
            {
                // ROUND-1: the floor turn's own message ("ROUND n ENDED — any player: roll…") comes from the dice watcher.
                if (!string.IsNullOrEmpty(skip)) host.ShowMessage(skip);
            }
            else
            {
                PlayerId next = host.trapFloorTurnState.ActivePlayerId;
                string effects = PlayerEffectChips(next);
                host.FeedbackLine( // TURN-2: always shown; rules v1.151126: cards are dealt and bought in the Buy Phase
                    $"{skip}{FormatPlayerName(next).ToUpperInvariant()}'S TURN{effects}: move or use an Ability.",
                    FeedbackSeverity.Info);
                // NEXT-1 popup off (owner, 2026-10-24): the effects show on the player card's Status chip.
            }

            // KEYS-1: a player knocked out may leave everyone still in on the Grand Exit (not only a move wins).
            TryTakeExitsAfterMove(TabletopObjectId.Empty);
            lastTurnAdvanceFrame = Time.frameCount; // ROUND-1
        }

        private int lastTurnAdvanceFrame = -100;

        // Applies every Trap still waiting on the player, in order, before their turn passes (G2c).
        // Spring/Crane onto a real tile move the Pawn through the move/physical-commit command; a face-down
        // target flips at once and any Trap there is applied too. False keeps the turn (message shown).
        internal bool ApplyPendingTrapsBeforeTurnEnds(PlayerId player, out string summary)
        {
            summary = string.Empty;
            if (host.trapFloorAbilityResolutionState == null
                || host.trapFloorAbilityResolutionService == null
                || host.trapFloorTurnService == null)
            {
                return true;
            }

            for (int guard = 0; guard < 64; guard++)
            {
                if (host.trapFloorTurnState.IsCurrentFloorFailed
                    || host.trapFloorTurnState.GetPlayerState(player)
                        == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound)
                {
                    break;
                }

                // P8A batch 4 (CR-1, CR-4): the owed move is read from the rules state, so the host finds a joined
                // computer's Spring/Crane move too.
                if (TryGetPendingLaunchTarget(player, out TabletopObjectId target))
                {
                    TrapFloorCoordinate? thrownFrom = TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition thrownSetup)
                        && TryReadPawnTile(thrownSetup.PawnId, out TrapFloorCoordinate fromTile)
                            ? fromTile
                            : (TrapFloorCoordinate?)null;
                    if (!TryAutoMovePawnToFloor(player, target, out TrapFloorCoordinate targetTile))
                    {
                        host.ShowMessage("A Trap still has to move your pawn, but the move was rejected. Move it by hand, then End Turn.");
                        return false;
                    }

                    if (HasMovementAssistance() && TurnStep(TrapFloorTurnStepKind.ClearAssistance, player).Count > 0) // R4: a command
                        host.abilityTargetPresenter?.ClearCurrent();
                    summary += $"Pawn moved to {targetTile}. ";
                    bool flippedNow = TryLandingFlipNow(player, target, out string flipped);
                    if (flippedNow)
                        summary += $"Flipped {flipped}. ";
                    // The Spring/Crane occurrence is done only now (its new tile is turned over; a Trap there waits
                    // and is applied by this loop).
                    TurnStep(TrapFloorTurnStepKind.CompleteOwedMove, player, player, target); // R4: a command
                    if (OfferPickupAfterForcedMove(player, target, thrownFrom, flippedNow)) return false;
                    continue;
                }

                if (!TryGetOldestPendingTrap(player, out TrapFloorTrapResolutionRecord trap))
                    break;

                if (trap.Content.IsLaunchTrap)
                {
                    if (trap.Content.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop)
                    {
                        // P8A batch 4 (CR-2): End Turn never reads the dice as they lie. The Crane waits for its own roll,
                        // thrown on the turn player's computer (Full throws it there by itself).
                        // R2/R3: the roll is asked for in the rules state (a command), also when the host runs a joined
                        // computer's End Turn: that computer sees the ask and throws; the host reads the roll, launches
                        // the Crane and moves the pawn.
                        if (host.IsActingForAnotherComputer && !host.IsOnlineTable)
                        {
                            // A private room's host, for a joined player: as before, it rolls on that player's computer.
                            lastFloorTurnRefusal = $"Full: the Crane still waits for {FormatPlayerName(player)}'s roll. "
                                + "It rolls on that player's computer; End Turn again once the pawn has landed.";
                            Debug.Log("[Crane] End Turn of a joined computer's player waits: the Crane has not been rolled on that computer.");
                            return false;
                        }

                        BeginCraneRoll(trap.FloorCardId); // CRANE-1: End Turn waits for the roll too
                        if (host.IsActingForAnotherComputer)
                        {
                            lastFloorTurnRefusal = $"Full: the Crane moves {FormatPlayerName(player)}'s pawn first (its dice are rolled on their computer). "
                                + "End Turn again once the pawn has landed.";
                            Debug.Log("[Crane] End Turn of a joined computer's player waits: the Crane's roll is asked for in the rules state.");
                            return false;
                        }

                        host.FeedbackLine("Full: the Crane moves your pawn first. End Turn again once it has landed.", FeedbackSeverity.Warning);
                        return false;
                    }

                    // Step 5: through the effect executor, so Insurance saves a player the Spring or Crane drops onto a
                    // hole here too (the executor gives the rules this table's save card; the direct call had none).
                    // R4 (doc 78): a command of the table's stream (the same executor call, on every computer).
                    TrapFloorLaunchResult launch = TurnStep(TrapFloorTurnStepKind.LaunchTrap, player, player, trap.FloorCardId).Launch;
                    if (!launch.Succeeded)
                    {
                        host.ShowMessage(launch.Error == TrapFloorLaunchError.DieBeyondGrid
                            ? "CRANE — a die shows more than this floor has: roll that die again, then End Turn again."
                            : launch.Error == TrapFloorLaunchError.DiceNotSettled
                            ? "CRANE — roll both dice and let them settle, then End Turn again."
                            : $"End Turn: {trap.Content.DisplayName} could not be applied ({launch.Error}).");
                        return false;
                    }

                    if (launch.IsEliminated)
                    {
                        summary += $"{trap.Content.DisplayName}: {FormatPlayerName(player).ToUpperInvariant()} ELIMINATED. ";
                        continue;
                    }

                    if (!launch.SavedByCardId.IsEmpty)
                    {
                        AnnounceFallSaved(player, launch.SavedByCardId, $"{trap.Content.DisplayName} would drop them onto a hole");
                        summary += $"{trap.Content.DisplayName}: {FormatPlayerName(player).ToUpperInvariant()} saved by Insurance. ";
                        continue;
                    }

                    continue; // the Spring's owed move is in the rules state now; the loop makes it
                }

                // R4 (doc 78): a command of the table's stream (the same service call, on every computer).
                TabletopObjectId fallSaver = FallTrapSaver(trap.Content, player, trap.FloorCardId); // owner, 2026-12-23
                TrapFloorTurnAdvanceResult applied = TurnStep(TrapFloorTurnStepKind.ApplyTrap, player, player, trap.FloorCardId).Turn;
                if (!applied.Succeeded)
                {
                    host.ShowMessage($"End Turn: {trap.Content.DisplayName} could not be applied ({applied.Error}).");
                    return false;
                }

                if (SavedFromFallTrap(player, fallSaver, trap.FloorCardId, trap.Content))
                {
                    summary += $"{trap.Content.DisplayName}: {FormatPlayerName(player).ToUpperInvariant()} saved by Insurance. ";
                    continue;
                }

                summary += trap.Content.TrapEffect == TrapFloorTrapEffectCategory.EliminateForCurrentRound
                    ? $"{trap.Content.DisplayName}: {FormatPlayerName(player).ToUpperInvariant()} ELIMINATED. "
                    : $"{trap.Content.DisplayName} applied. ";
            }

            RefreshMovementAssistancePresentation();
            return true;
        }

        // Owner, 2026-12-20 ("the Spring pushed me onto a revealed Ability card and did not offer it; when I move there
        // myself it does"): a Spring or Crane that puts the pawn on an Ability, Friend or Key offers it as a walk does. End
        // Turn stops there (the turn is still the player's, so Take it works); the player presses End Turn again. A tile
        // turned over by this move offers itself through its own reveal popup. A pickup steps back one tile toward
        // where the pawn was thrown from (Crane: to the move's origin).
        private bool OfferPickupAfterForcedMove(PlayerId player, TabletopObjectId target, TrapFloorCoordinate? thrownFrom, bool flippedNow)
        {
            if (host.trapFloorTurnState == null || host.trapFloorTurnState.ActivePlayerId != player
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || !host.trapFloorTemplate.TryGetFloorCardState(host.matchState, target, out TrapFloorFloorCardState floor)
                || !floor.IsRevealed
                || (host.trapFloorCollapseState != null && host.trapFloorCollapseState.IsCollapsed(target)))
            {
                return false;
            }

            bool key = IsUnclaimedKeyForTurnPlayer(target, out _);
            bool prize = !IsSurvivalEndgame()
                && TrapFloorTakePrizeUseCase.IsPrize(floor.Content)
                && TryGetActivePawnPrizeTile(out TrapFloorFloorCardState pawnPrize)
                && pawnPrize.ObjectId == target;
            if (!key && !prize) return false;
            NoteStepBack(thrownFrom, floor.Coordinate);
            if (!flippedNow)
            {
                keyRevealedThisLanding = TabletopObjectId.Empty;
                OfferRevealedKeyOnLanding(target);
            }

            host.FeedbackLine(
                $"{FormatPlayerName(player)} landed on {floor.Content.DisplayName}: take it or leave it, then End Turn again.",
                FeedbackSeverity.Warning);
            RefreshMovementAssistancePresentation();
            return true;
        }

        internal bool HasPendingLaunchMove(PlayerId player) => TryGetPendingLaunchTarget(player, out _);

        // P8A batch 4 (CR-1, CR-4): a Spring/Crane move still owed by the player, from the rules state (the same on every
        // computer, kept by Undo, the network and a rebuilt table), never from this screen's memory.
        internal bool TryGetPendingLaunchTarget(PlayerId player, out TabletopObjectId target)
        {
            target = TabletopObjectId.Empty;
            if (host.trapFloorAbilityResolutionState == null || player.IsEmpty
                || !host.trapFloorAbilityResolutionState.TryGetOwedMove(player, out TrapFloorTrapResolutionRecord owed))
            {
                return false;
            }

            target = owed.LaunchTargetFloorCardId;
            return !target.IsEmpty;
        }

        internal bool TryGetOldestPendingTrap(PlayerId player, out TrapFloorTrapResolutionRecord trap)
        {
            IReadOnlyList<TrapFloorTrapResolutionRecord> records = host.trapFloorAbilityResolutionState.TrapRecords;
            for (int i = 0; i < records.Count; i++)
            {
                TrapFloorTrapResolutionRecord candidate = records[i];
                if (candidate.IsPending
                    && candidate.AffectedPlayerId == player
                    && candidate.Content.HasSupportedAssistedTrapEffect)
                {
                    trap = candidate;
                    return true;
                }
            }

            trap = null;
            return false;
        }

        // Moves the player's Pawn onto a Floor tile through the authority: a physical Pawn by a physical
        // commit resolved on the table surface, otherwise by MoveObject. Never a direct transform write.
        internal bool TryAutoMovePawnToFloor(
            PlayerId player,
            TabletopObjectId floorCardId,
            out TrapFloorCoordinate targetTile)
        {
            targetTile = default;
            if (!TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !host.matchState.Pawns.TryGetValue(setup.PawnId, out PawnState pawn)
                || !host.matchState.Cards.TryGetValue(floorCardId, out CardInstanceState floor)
                || !host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out TrapFloorFloorCardState floorState))
            {
                return false;
            }

            targetTile = floorState.Coordinate;
            TabletopPose currentPose = pawn.BaseState.Pose;
            TabletopPose targetPose = new TabletopPose(
                floor.BaseState.Pose.Position,
                currentPose.RotationDegrees,
                currentPose.Layer,
                currentPose.LocalOrder);
            PawnView pawnView = null;
            for (int i = 0; i < host.Registry.pawnViews.Count; i++)
            {
                if (host.Registry.pawnViews[i] != null && host.Registry.pawnViews[i].IsBound && host.Registry.pawnViews[i].ObjectId == pawn.BaseState.Id)
                {
                    pawnView = host.Registry.pawnViews[i];
                    break;
                }
            }

            // F4: remember where the pawn was seen, so it can hop from there to the tile.
            Transform hopVisual = pawnView != null ? pawnView.transform.Find("VisualRoot") : null;
            Vector3 hopStart = hopVisual != null
                ? hopVisual.position
                : pawnView != null ? pawnView.transform.position : Vector3.zero;
            TabletopTransformSnapshot hopRootStart = pawnView != null
                ? host.presentationTransitions.Capture(pawnView.transform)
                : default;
            Vector3 rootBefore = pawnView != null ? pawnView.transform.position : Vector3.zero;
            bool moved;
            if (pawn.BaseState.PhysicalState != null
                && host.physicalAuthority != null
                && pawnView != null
                && pawnView.PhysicalObject != null)
            {
                if (!host.physicalAuthority.Surfaces.TryResolveAuthoredLooseObject(
                        targetPose,
                        player,
                        pawnView.PhysicalObject.PhysicalCollider,
                        pawn.BaseState.IsUserLocked,
                        out PhysicalObjectState placed))
                {
                    return false;
                }

                // P7 PHYS-DEDUP (found live, 2026-11-08): the resolver's place is Dynamic, so a Trap's or End Turn's
                // move went out with the turn as "still moving" and the pawn reached every guest one revision later,
                // when the host's physics put it to sleep. The pawn is put down at rest on its tile instead (as a
                // player's own pawn step is): one logical move, one revision.
                PhysicalObjectState resting = pawnView.PhysicalObject.RestingOnTable(placed); // on what is under it (a floor card)
                // P7 (s158) UNDO-POSE: the table's pose is part of the same accepted move, so the Undo snapshot recorded
                // when it is accepted holds the pawn on its new tile (live run s157: after a Key's return to start, Undo of
                // the next move put the pawn back on the Key tile).
                // P8A STAGE-A PHY-3 (owner, 2026-11-13): the pose now travels INSIDE the command (LayoutPose), so the host
                // and every guest that replays it set the same pose. It was set beside the command, on this computer only,
                // and the tables' record hashes then differed ("this table differed from the host's").
                TabletopPose autoPoseBefore = pawn.BaseState.Pose;
                moved = host.TableAuthority.Submit<CommitPhysicalObjectCommand, CommandResult>(
                    new CommitPhysicalObjectCommand(
                        host.CreateCommandContext(player),
                        pawn.BaseState.Id,
                        resting,
                        pawn.BaseState.PhysicalRevision,
                        null,
                        AuthoritativeActionRecordMode.Transaction,
                        new TabletopPose(targetPose.Position, autoPoseBefore.RotationDegrees, autoPoseBefore.Layer, autoPoseBefore.LocalOrder))).Succeeded;
            }
            else
            {
                moved = host.TableAuthority.Submit<MoveObjectCommand, MoveObjectResult>(
                    new MoveObjectCommand(host.CreateCommandContext(player), pawn.BaseState.Id, targetPose)).Succeeded;
            }

            if (!moved) return false;
            pawnView?.ApplyAcceptedState();
            landingPawnTiles[pawn.BaseState.Id] = targetTile;
            // P8A polish: a Spring's move already started its spring when the move was accepted (OnPawnCommitted, on
            // every computer); the plain hop would replace it.
            if (craneForcedHop && pawnView != null && !IsSpringHopRunning(hopVisual))
            {
                // Owner, 2026-12-23 ("the Crane moves so fast you can't see where it points"): the lit tile and the arrow
                // from the pawn show first; then the pawn is lifted over the floor to it, slower and higher than a step.
                Vector3 at = pawnView.transform.position;
                at.y = rootBefore.y;
                host.ShowCraneHoleTarget(rootBefore, at, host.FeedbackColour(player), CraneHopDelaySeconds + CraneHopSeconds);
                StartPawnHop(pawnView, hopVisual, hopStart, hopRootStart, CraneHopSeconds, CraneHopDelaySeconds, host.pawnHopHeight * 2.5f);
                craneForcedHopStarted = true;
            }
            else if (!IsSpringHopRunning(hopVisual)) StartPawnHop(pawnView, hopVisual, hopStart, hopRootStart);
            return true;
        }

        // Owner, 2026-12-23: the Crane's forced move (Full): a pause with the arrow on its tile, then a slow lift there.
        private const float CraneHopDelaySeconds = 1.1f;
        private const float CraneHopSeconds = 1.3f;
        private bool craneForcedHop;
        private bool craneForcedHopStarted;
        private TabletopObjectId craneLandingTile;
        private PlayerId craneLandingPlayer;
        private float craneLandingAt;

        // The Crane's landing waits for its pawn (offline and hot-seat only; online every step stays in the table's order).
        // Done once the hop has ended, or at once when the turn is ended first. Event-time check: one field when nothing waits.
        private void FlushCraneLanding(bool now)
        {
            if (craneLandingTile.IsEmpty || (!now && Time.unscaledTime < craneLandingAt)) return;
            TabletopObjectId tile = craneLandingTile;
            PlayerId player = craneLandingPlayer;
            craneLandingTile = TabletopObjectId.Empty;
            if (host.trapFloorTurnState == null
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || host.trapFloorTurnState.ActivePlayerId != player
                || host.trapFloorTemplate == null
                || !host.trapFloorTemplate.TryGetFloorCardState(host.matchState, tile, out TrapFloorFloorCardState landed)
                || landed.IsRevealed
                || (host.trapFloorCollapseState != null && host.trapFloorCollapseState.IsCollapsed(tile)))
            {
                return;
            }

            host.landedFloorCards.Add(tile);
            TriggerLandedTile(tile, player);
        }

        // OUT-PAWN-OFF (owner, 2026-11-26: "Eliminated pawn: in Full the game moves it off the board if safe; otherwise the host or
        // the pawn's owner removes it"): in Full, once a player is out for this floor (eliminated, not escaped: an escape has its
        // own move) their pawn is put to rest beside their Console, on the spot a bought Ability uses. Level-triggered from the
        // table's own state, so it covers every way of being eliminated and every computer; it is done only by the computer that
        // plays that seat (offline: this one; online: the seat's own computer, or the host for a seat nobody else plays), so it
        // happens once and the command replicates like any pawn move (TrapFloorHostMoveRules: an out player's pawn may go off
        // the floor). Not in Free or Reminders; not once the floor has ended (the next floor is dealt fresh, pawns start over).
        // No per-frame allocation: the sets only grow when a player goes out.
        private const float OutPawnOffDelaySeconds = 1f; // the elimination shows first; any hop or settle has ended
        private readonly HashSet<PlayerId> outPawnOffDone = new HashSet<PlayerId>();
        private readonly Dictionary<PlayerId, float> outPawnOffSeen = new Dictionary<PlayerId, float>();
        private TrapFloorTemplateDefinition outPawnOffFloor;

        private void TickOutPawnsOffBoard()
        {
            if (PlayAssist.Level != PlayAssistLevel.Full
                || host.trapFloorTemplate == null
                || host.trapFloorTurnState == null
                || host.matchState == null
                || host.undoTransactionInProgress
                || host.undoBatchActive
                || host.rebuildingFromUndo
                || host.landingCheckPending
                || (host.HasOnline && (host.Online.TableIsStale || host.Online.ApplyingTable)))
            {
                return;
            }

            if (!ReferenceEquals(outPawnOffFloor, host.trapFloorTemplate))
            {
                outPawnOffFloor = host.trapFloorTemplate; // a new floor: nothing is done or seen yet
                outPawnOffDone.Clear();
                outPawnOffSeen.Clear();
            }

            IReadOnlyList<PlayerId> order = host.trapFloorTurnState.PlayerOrder;
            for (int i = 0; i < order.Count; i++)
            {
                PlayerId player = order[i];
                bool isOut = host.trapFloorTurnState.GetPlayerState(player) == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound
                    && !(host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsPlayerEscaped(player));
                if (!isOut)
                {
                    outPawnOffSeen.Remove(player); // back in (Undo): a new elimination is a new move
                    outPawnOffDone.Remove(player);
                    continue;
                }

                if (outPawnOffDone.Contains(player)
                    || IsFloorEnded()
                    || !host.IsPlayerOnThisComputer(player)
                    || host.IsActingForAnotherComputer)
                {
                    continue;
                }

                if (!outPawnOffSeen.TryGetValue(player, out float seenAt))
                {
                    outPawnOffSeen[player] = Time.unscaledTime;
                    continue;
                }

                if (Time.unscaledTime - seenAt < OutPawnOffDelaySeconds) continue;
                if (MoveOutPawnBesideConsole(player)) outPawnOffDone.Add(player); // false: held now, looked at again next frame
            }
        }

        // True when this player's pawn is dealt with for this floor (moved, already there, or not safe to move: it stays and
        // the host or its owner removes it by hand); false while somebody holds it (tried again once it is let go).
        private bool MoveOutPawnBesideConsole(PlayerId player)
        {
            if (!TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !host.matchState.Pawns.TryGetValue(setup.PawnId, out PawnState pawn))
            {
                return true;
            }

            PawnView pawnView = null;
            for (int i = 0; i < host.Registry.pawnViews.Count; i++)
            {
                if (host.Registry.pawnViews[i] != null && host.Registry.pawnViews[i].IsBound && host.Registry.pawnViews[i].ObjectId == pawn.BaseState.Id)
                {
                    pawnView = host.Registry.pawnViews[i];
                    break;
                }
            }

            PhysicalObjectState physical = pawn.BaseState.PhysicalState;
            if ((physical != null && physical.Mode == PhysicalObjectMode.Held)
                || (pawnView != null && pawnView.PhysicalObject != null && pawnView.PhysicalObject.IsHeld))
            {
                return false; // held by someone: not safe now
            }

            if (!pawn.BaseState.ContainerId.IsEmpty || pawn.BaseState.IsUserLocked) return true; // in a container, or locked: it stays

            TabletopPose consolePose = setup.AbilityOverflowPose;
            TableCoordinate now = PawnTablePosition(pawn);
            const double Near = 2.5d; // as TrapFloorTakePrizeUseCase.FreeOverflowPose: already beside the Console
            if (((now.X - consolePose.Position.X) * (now.X - consolePose.Position.X))
                + ((now.Y - consolePose.Position.Y) * (now.Y - consolePose.Position.Y)) <= Near * Near)
            {
                return true;
            }

            // A free spot beside the Console: the same row of spots a bought Ability uses, skipping what already lies there.
            List<TableCoordinate> loose = new List<TableCoordinate>();
            foreach (CardInstanceState lying in host.matchState.Cards.Values)
            {
                if (lying.BaseState.ContainerId.IsEmpty) loose.Add(lying.BaseState.Pose.Position);
            }

            foreach (PawnState other in host.matchState.Pawns.Values)
            {
                if (other.BaseState.Id != pawn.BaseState.Id && other.BaseState.ContainerId.IsEmpty) loose.Add(PawnTablePosition(other));
            }

            TabletopPose spot = TrapFloorTakePrizeUseCase.NextFreeOverflowPose(consolePose, loose);
            TabletopPose currentPose = pawn.BaseState.Pose;
            TabletopPose targetPose = new TabletopPose(spot.Position, currentPose.RotationDegrees, currentPose.Layer, currentPose.LocalOrder);

            Transform hopVisual = pawnView != null ? pawnView.transform.Find("VisualRoot") : null;
            Vector3 hopStart = hopVisual != null
                ? hopVisual.position
                : pawnView != null ? pawnView.transform.position : Vector3.zero;
            TabletopTransformSnapshot hopRootStart = pawnView != null
                ? host.presentationTransitions.Capture(pawnView.transform)
                : default;
            bool moved = false;
            // Through the authority, never a transform write: a physical pawn by a physical commit resolved on the table
            // surface (put down at rest, one logical move, one revision), otherwise by MoveObject.
            if (physical != null
                && host.physicalAuthority != null
                && pawnView != null
                && pawnView.PhysicalObject != null)
            {
                if (host.physicalAuthority.Surfaces.TryResolveAuthoredLooseObject(
                        targetPose,
                        player,
                        pawnView.PhysicalObject.PhysicalCollider,
                        pawn.BaseState.IsUserLocked,
                        out PhysicalObjectState placed))
                {
                    PhysicalObjectState resting = pawnView.PhysicalObject.RestingOnTable(placed);
                    moved = host.TableAuthority.Submit<CommitPhysicalObjectCommand, CommandResult>(
                        new CommitPhysicalObjectCommand(
                            host.CreateCommandContext(player),
                            pawn.BaseState.Id,
                            resting,
                            pawn.BaseState.PhysicalRevision,
                            null,
                            AuthoritativeActionRecordMode.Transaction,
                            targetPose)).Succeeded; // the pose travels inside the command (PHY-3), as every game move
                }
            }
            else
            {
                moved = host.TableAuthority.Submit<MoveObjectCommand, MoveObjectResult>(
                    new MoveObjectCommand(host.CreateCommandContext(player), pawn.BaseState.Id, targetPose)).Succeeded;
            }

            if (!moved)
            {
                // Not safe after all (refused): the pawn stays; the host or its owner removes it by hand. One line, once.
                Debug.Log($"[Floor] OUT-PAWN-OFF: the move of {FormatPlayerName(player)}'s pawn beside their Console was refused; it stays.");
                return true;
            }

            pawnView?.ApplyAcceptedState();
            landingPawnTiles[pawn.BaseState.Id] = null; // the pawn left the grid: no landing to check
            if (!IsSpringHopRunning(hopVisual)) StartPawnHop(pawnView, hopVisual, hopStart, hopRootStart);
            CollectTakenPrizesOffPawns(); // a prize the pawn stood on goes by its taker's Console now
            return true;
        }

        // F4: a pawn moved for the player hops from where it was to where it now stands. A physical pawn hops its
        // VisualRoot child only (the body is already placed); otherwise the whole pawn is animated by the
        // Presentation transitions. Never changes game state.
        internal void StartPawnHop(
            PawnView pawnView,
            Transform visual,
            Vector3 startWorld,
            TabletopTransformSnapshot rootStart,
            float seconds = 0f,
            float delay = 0f,
            float height = 0f)
        {
            if (pawnView == null) return;
            if (visual == null)
            {
                host.presentationTransitions?.AnimateFromCurrentResult(
                    pawnView.transform,
                    rootStart,
                    seconds > 0f ? seconds : host.pawnHopSeconds,
                    height > 0f ? height : host.pawnHopHeight);
                return;
            }

            Vector3 restLocal = visual.localPosition;
            for (int i = host.pawnHops.Count - 1; i >= 0; i--)
            {
                if (host.pawnHops[i].Visual == visual)
                {
                    restLocal = host.pawnHops[i].RestLocal; // a hop already running keeps the true rest place
                    host.pawnHops.RemoveAt(i);
                }
            }

            host.pawnHops.Add(new PawnHop
            {
                Visual = visual,
                RestLocal = restLocal,
                StartWorld = startWorld,
                Started = Time.unscaledTime,
                Seconds = seconds,
                Delay = delay,
                Height = height,
            });
        }

        // ---------- P8A polish: the Spring's forced move springs ----------

        // Owner, 2026-11-13: "in Full, the Spring trap's automated forced move should be animated as a spring: the pawn
        // arcs from its tile, lands on the target and bounces once or twice before settling. Animation only." The move
        // itself is the replicated CommitPhysicalObjectCommand with its LayoutPose (unchanged). Every computer that
        // accepts it (the one that made it, the host replaying a guest's, a guest replaying the host's) sees the same
        // rules state at that moment: the player still owes the Spring's move to that tile (the occurrence is completed
        // by a later command). That is what starts the spring here, from the Spring's own tile to the target, so it
        // plays the same everywhere and needs nothing new on the wire. Nothing in the table changes.
        private void OnPawnCommitted(CommitPhysicalObjectCommand command, CommandResult result)
        {
            if (PlayAssist.Level != PlayAssistLevel.Full
                || command == null
                || !command.LayoutPose.HasValue
                || host.trapFloorTemplate == null
                || host.matchState == null
                || host.trapFloorAbilityResolutionState == null
                || !host.matchState.Pawns.ContainsKey(command.ObjectId)
                || !TryGetPawnOwner(command.ObjectId, out PlayerId owner, out _)
                || !host.trapFloorAbilityResolutionState.TryGetOwedMove(owner, out TrapFloorTrapResolutionRecord owed)
                || owed.Content == null
                || owed.Content.TrapEffect != TrapFloorTrapEffectCategory.SpringLaunch
                || owed.LaunchTargetFloorCardId.IsEmpty
                || !host.trapFloorTemplate.TryGetFloorCoordinate(owed.LaunchTargetFloorCardId, out TrapFloorCoordinate targetCell)
                || !host.trapFloorTemplate.TryGetFloorCoordinateAt(host.matchState, command.LayoutPose.Value.Position, out TrapFloorCoordinate placedCell)
                || !placedCell.Equals(targetCell)
                || !host.Registry.TryGetCardView(owed.FloorCardId, out CardView springTile)
                || !host.Registry.TryGetCardView(owed.LaunchTargetFloorCardId, out CardView targetTile))
            {
                return;
            }

            for (int i = 0; i < host.Registry.pawnViews.Count; i++)
            {
                PawnView view = host.Registry.pawnViews[i];
                if (view == null || !view.IsBound || view.ObjectId != command.ObjectId) continue;
                Transform visual = view.transform.Find("VisualRoot");
                if (visual == null || visual.parent == null) return; // no visual child: the plain hop stays
                StartSpringHop(visual, springTile.transform.position - targetTile.transform.position);
                return;
            }
        }

        // The spring starts where the pawn's visual would rest on the Spring's tile (its rest on the target, moved back
        // by the step between the two tiles) and ends at its rest on the target.
        private void StartSpringHop(Transform visual, Vector3 backToSpring)
        {
            Vector3 restLocal = visual.localPosition;
            for (int i = host.pawnHops.Count - 1; i >= 0; i--)
            {
                if (host.pawnHops[i].Visual != visual) continue;
                restLocal = host.pawnHops[i].RestLocal; // a hop already running keeps the true rest place
                host.pawnHops.RemoveAt(i);
            }

            Vector3 restWorld = visual.parent.TransformPoint(restLocal);
            host.pawnHops.Add(new PawnHop
            {
                Visual = visual,
                RestLocal = restLocal,
                StartWorld = restWorld + new Vector3(backToSpring.x, 0f, backToSpring.z),
                Started = Time.unscaledTime,
                Spring = true,
            });
        }

        private bool IsSpringHopRunning(Transform visual)
        {
            if (visual == null) return false;
            for (int i = 0; i < host.pawnHops.Count; i++)
            {
                if (host.pawnHops[i].Visual == visual && host.pawnHops[i].Spring) return true;
            }

            return false;
        }

        internal void FinishPawnHops()
        {
            for (int i = 0; i < host.pawnHops.Count; i++)
            {
                if (host.pawnHops[i].Visual != null) host.pawnHops[i].Visual.localPosition = host.pawnHops[i].RestLocal;
            }

            host.pawnHops.Clear();
        }

        // R4 (doc 78): the last TryLandingFlipNow on a joined computer was sent to the host (false was returned, but
        // nothing was refused): the tile turns over here when the host's copy arrives (OnFloorRevealed).
        private bool flipAskedOfHost;

        // Flips a face-down, usable target at once for the player (same Landing reveal as a hand move).
        internal bool TryLandingFlipNow(PlayerId player, TabletopObjectId floorCardId, out string flippedName,
            TrapFloorSearchKind kind = TrapFloorSearchKind.Landing)
        {
            flippedName = string.Empty;
            flipAskedOfHost = false;
            if (host.trapFloorRevealFloorUseCase == null
                || !host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out TrapFloorFloorCardState floorCard)
                || floorCard.IsRevealed
                || host.trapFloorCollapseState.IsCollapsed(floorCardId))
            {
                return false;
            }

            TrapFloorRevealFloorResult result = host.TableAuthority.Submit<TrapFloorRevealFloorCommand, TrapFloorRevealFloorResult>(
                new TrapFloorRevealFloorCommand(
                    host.CreateCommandContext(player),
                    floorCardId,
                    kind,
                    Array.Empty<TabletopObjectId>()));
            flipAskedOfHost = !result.Succeeded && SentToHost; // R4: the caller says nothing; the tile turns when it comes back
            if (!result.Succeeded) return false;
            if (host.Registry.TryGetCardView(floorCardId, out CardView floorCardView))
                RevealFloorCardView(floorCardView);
            host.StartCoroutine(EnsureRevealShownSoon(floorCardId)); // P8A: the screen shows what the table says
            host.RefreshCardContentVisibility();
            host.activeFloorRevealActivity = result.RevealedActivity;
            flippedName = result.FloorCard.Content.DisplayName;
            return true;
        }

        internal string TrapFloorActionHelpText()
        {
            switch (host.trapFloorRoundState.Phase)
            {
                case TrapFloorRoundPhase.Start:
                    return host.trapFloorRoundState.CurrentRoundNumber == 1
                        ? string.Empty
                        : "Move your pawns by hand as the round starts, then continue.";
                case TrapFloorRoundPhase.Search:
                    return "Choose the player who searches next.";
                case TrapFloorRoundPhase.Trigger:
                    return "Carry out the card's effect at the table, then mark it done.";
                case TrapFloorRoundPhase.Floorfall:
                    return "Roll as many Floorfalls as your mode asks for, then continue.";
                case TrapFloorRoundPhase.End:
                    return "Check together who survived and whether you won, then continue.";
                case TrapFloorRoundPhase.Completed:
                    return "All 10 rounds are played. Decide the result together.";
                default:
                    return string.Empty;
            }
        }

        internal void ShowPendingFloormasterCardContextMenu()
        {
            TrapFloorPendingFloormasterCard pendingCard = host.floormasterLifecycleState.PendingCard;
            bool canComplete = host.trapFloorRoundState != null
                && host.trapFloorRoundState.Phase == TrapFloorRoundPhase.Trigger;
            TabletopObjectId targetCardId = pendingCard.CardId;
            host.runtimeUi.ShowContextMenu(
                host.contextMenuAnchorScreenPosition,
                "PENDING FLOORMASTER CARD",
                $"Category: {pendingCard.Category}\nCarry out its effect at the table, then mark it done.",
                new[]
                {
                    new PopupActionOption(
                        "Inspect",
                        true,
                        () => host.CardInspectPanel.OpenCardInspect(targetCardId)),
                    new PopupActionOption(
                        "Card effect done",
                        canComplete,
                        () =>
                        {
                            TrapFloorRoundTriggerResult result = CompletePendingFloormasterTrigger();
                            if (result.Succeeded)
                            {
                                host.ContextMenus.CloseContextMenu();
                            }
                        }),
                    new PopupActionOption(
                        "Duplicate as Generic Card",
                        true,
                        () => host.BeginDuplicatePlacement(targetCardId)),
                },
                host.ContextMenus.CloseContextMenu,
                host.ContextMenus.DismissPopupFromSecondary);
        }

        internal void ShowFloorCardContextMenu()
        {
            if (!host.trapFloorTemplate.TryGetFloorCardState(
                    host.matchState,
                    host.contextMenuCardId,
                    out TrapFloorFloorCardState floorCard))
            {
                host.ContextMenus.CloseContextMenu();
                return;
            }

            TabletopObjectId targetCardId = host.contextMenuCardId;
            List<PopupActionOption> actions = new List<PopupActionOption>();
            if (IsArrangingTable)
            {
                actions.Add(new PopupActionOption("Move board", true, BeginArrangeBoardMove)); // LAYOUT-1
            }

            bool isCollapsed = host.trapFloorCollapseState != null
                && host.trapFloorCollapseState.IsCollapsed(targetCardId);
            if (floorCard.IsRevealed
                && floorCard.Content.HasSupportedAssistedTrapEffect
                && IsTrapFloorTrapPending(targetCardId))
            {
                actions.Add(new PopupActionOption(
                    "Resolve Trap",
                    CanResolveTrapFloorTrap(targetCardId),
                    () => ResolveTrapFloorTrap(targetCardId)));
            }
            else if (host.trapFloorObjectiveState != null && host.trapFloorObjectiveUseCase != null)
            {
                // HIDDEN-KEY (online test, 2026-11-18): only a revealed Key. The entry used to show on a face-down tile
                // too, so right-clicking the floor named which hidden tiles were Keys (and let one be claimed unseen).
                if (floorCard.IsRevealed
                    && floorCard.Content.Category == TrapFloorFloorContentCategory.Key
                    && host.trapFloorTurnState != null
                    && !host.trapFloorObjectiveState.HasPlayerClaimedKey(targetCardId, host.trapFloorTurnState.ActivePlayerId)) // KEYS-3
                {
                    // Owner, 2026-12-19, every level: only from the Key's own tile (a Key Safe Search turned over is taken by
                    // moving onto it on a later turn) and one Key each; a claim that may not happen says why (KeyClaimProblem).
                    actions.Add(new PopupActionOption(
                        "Claim Key",
                        !host.trapFloorObjectiveState.IsWon,
                        () => ClaimTrapFloorKey(targetCardId)));
                }
                // Owner, 2026-10-21: exits are taken by landing on them (no Attempt Escape button).
            }

            AddLassoActions(targetCardId, actions); // step 5: a teammate pulls the turn player off this Trap

            // Owner, 2026-11-05: a floor card flips like any card (menu Flip or F).
            if (!floorCard.IsRevealed && !isCollapsed)
            {
                actions.Insert(0, new PopupActionOption("Flip", true, () => FlipFloorTileByHand(targetCardId)));
            }

            // Step 5: Arm and Disarm, Safe Search. Added after Flip so the pick's entry is first (owner, 2026-12-19).
            AddTilePickActions(targetCardId, actions);

            actions.Add(new PopupActionOption(
                "Inspect",
                true,
                () => host.CardInspectPanel.OpenCardInspect(targetCardId)));
            actions.Add(new PopupActionOption(
                "Duplicate as Generic Card",
                true,
                () => host.BeginDuplicatePlacement(targetCardId)));
            host.runtimeUi.ShowContextMenu(
                host.contextMenuAnchorScreenPosition,
                $"FLOOR {floorCard.Coordinate}",
                isCollapsed
                    ? $"COLLAPSED HOLE — Floor {floorCard.Coordinate} is permanently unusable."
                    : floorCard.IsRevealed
                    ? FloorCardContextDescription(floorCard)
                    : "Face down. Flip it when a pawn lands on it.",
                actions,
                host.ContextMenus.CloseContextMenu,
                host.ContextMenus.DismissPopupFromSecondary);
        }

        // Owner, 2026-11-05: turning a face-down floor tile by hand (menu Flip or F). It is revealed for everyone, with
        // no popup; the turn player counts as the one who turned it.
        internal bool FlipFloorTileByHand(TabletopObjectId floorCardId)
        {
            host.ContextMenus.CloseContextMenu();
            if (host.trapFloorTemplate == null || host.matchState == null) return false;
            PlayerId player = host.trapFloorTurnState != null && !host.trapFloorTurnState.ActivePlayerId.IsEmpty
                ? host.trapFloorTurnState.ActivePlayerId
                : host.localPlayerId;
            // B03 (playtest: "cards sometimes fail to flip"): a flip that cannot happen says why.
            if (IsFloorEnded())
            {
                host.ShowMessage("This floor has ended: its tiles stay as they are.");
                return false;
            }

            if (!host.IsPlayerOnThisComputer(player))
            {
                host.ShowMessage($"It's {FormatPlayerName(player)}'s turn: their computer turns the tiles.");
                return false;
            }

            if (host.trapFloorTurnState != null && host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn)
            {
                host.ShowMessage("Tiles turn over during a player's turn, not the floor turn.");
                return false;
            }

            // R1 (owner, 2026-11-14): with no pawn on the tile it is only revealed (no Trap, nothing owed) and can be undone.
            bool nobodyOnIt = !AnyPawnOnFloorCard(floorCardId);
            bool flipped = TryLandingFlipNow(player, floorCardId, out _,
                nobodyOnIt ? TrapFloorSearchKind.HandReveal : TrapFloorSearchKind.Landing);
            if (!flipped && flipAskedOfHost) return true; // R4: asked of the host; it turns when the host's copy arrives
            if (!flipped)
            {
                host.ShowMessage("That tile can't be turned over now.");
                return false;
            }

            RefreshTrapFloorStatusUi();
            // B03: the turn player's pawn standing on the tile just turned is checked as a landing (not in Free: owner
            // decision C, 2026-11-05, Free never takes exits by itself).
            if (!PlayAssist.IsFree
                && TryGetActivePawnTile(out _, out TrapFloorCoordinate pawnTile)
                && host.trapFloorTemplate.TryGetFloorCardId(pawnTile, out TabletopObjectId underPawn)
                && underPawn == floorCardId)
            {
                TryTakeExitsAfterMove(floorCardId);
            }

            return true;
        }

        // R1: does any player's pawn stand on this floor tile?
        internal bool AnyPawnOnFloorCard(TabletopObjectId floorCardId)
        {
            if (host.trapFloorTemplate == null || host.matchState == null) return false;
            var players = host.trapFloorTemplate.Players;
            for (int i = 0; i < players.Count; i++)
            {
                if (TryReadPawnTile(players[i].PawnId, out TrapFloorCoordinate tile)
                    && host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId under)
                    && under == floorCardId)
                    return true;
            }

            return false;
        }

        // A face-down, standing floor tile of this table (F turns it like any card).
        internal bool IsFlippableFloorTile(TabletopObjectId cardId)
        {
            return host.trapFloorTemplate != null
                && host.matchState != null
                && host.trapFloorTemplate.TryGetFloorCardState(host.matchState, cardId, out TrapFloorFloorCardState floorCard)
                && !floorCard.IsRevealed
                && (host.trapFloorCollapseState == null || !host.trapFloorCollapseState.IsCollapsed(cardId));
        }

        internal string FloorCardContextDescription(TrapFloorFloorCardState floorCard)
        {
            string description =
                $"Revealed: {floorCard.Content.Category} — {floorCard.Content.DisplayName}";
            if (floorCard.Content.Category == TrapFloorFloorContentCategory.Trap)
            {
                if (WasTrapSafelyRevealed(floorCard.ObjectId))
                {
                    return $"{description}\nTURNED OVER WITH NOBODY ON IT — this reveal did not trigger the Trap.";
                }
                if (IsTrapFloorTrapNeutralized(floorCard.ObjectId))
                {
                    return $"{description}\nTRAP NEUTRALIZED — this Floor is safe from assisted Trap consequences.";
                }
                if (IsTrapFloorTrapResolved(floorCard.ObjectId))
                {
                    return $"{description}\nTRAP RESOLVED — its assisted consequence has already been applied or prevented.";
                }
                return $"{description}\n{TrapFloorTrapEffectDescription(floorCard.Content)}";
            }
            if (host.trapFloorObjectiveState == null)
            {
                return description;
            }

            if (floorCard.Content.Category == TrapFloorFloorContentCategory.Key)
            {
                return host.trapFloorObjectiveState.TryGetClaim(
                        floorCard.ObjectId,
                        out TrapFloorCollectedKeyState claim)
                    ? $"{description}\nKEY STATUS: taken by {FormatPlayerName(claim.ClaimedByPlayerId)}." // KEYS-LEAVE: one player takes each Key
                    : $"{description}\nKEY STATUS: UNCLAIMED — use Claim Key to collect it.";
            }

            if (floorCard.Content.Category == TrapFloorFloorContentCategory.SecretExit)
            {
                return TrapFloorObjectiveUseCase.IsGrandExit(floorCard.Content)
                    ? $"{description}\nEvery player still in stands here with the team's Keys to win the floor. "
                        + $"KEYS {host.trapFloorObjectiveState.CollectedKeyCount} / {host.trapFloorObjectiveState.RequiredKeyCount}"
                    : $"{description}\nYou escape here with a Key you claimed (it is used up); the floor ends when every player still in has escaped.";
            }

            return description;
        }

        // Owner, 2026-12-23: the Insurance that will keep this player off a Fall Trap (empty: none, or not a Fall Trap).
        private TabletopObjectId FallTrapSaver(TrapFloorFloorContentDefinition content, PlayerId player, TabletopObjectId trapTile) =>
            content != null && content.TrapEffect == TrapFloorTrapEffectCategory.EliminateForCurrentRound
                ? EffectExecutor().UndeclinedSaveCard(host.matchState, player, trapTile)
                : TabletopObjectId.Empty;

        // After a Fall Trap was applied: the player is still in, so their Insurance saved them (said, popped up, discarded).
        private bool SavedFromFallTrap(PlayerId player, TabletopObjectId saver, TabletopObjectId trapTile, TrapFloorFloorContentDefinition content)
        {
            if (saver.IsEmpty
                || host.trapFloorTurnState == null
                || host.trapFloorTurnState.GetPlayerState(player) == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound)
            {
                return false;
            }

            AnnounceFallSaved(player, saver, $"{content.DisplayName} would drop them through the floor; they stay on the tile");
            ShowSavedPopup(player, saver, trapTile, false, PlayerId.Empty,
                $"{content.DisplayName} would have dropped {FormatPlayerName(player)} through the floor.");
            return true;
        }

        internal bool CanResolveTrapFloorTrap(TabletopObjectId floorCardId)
        {
            return host.trapFloorTurnState != null
                && host.trapFloorTurnService != null
                && host.trapFloorAbilityResolutionService != null
                && host.trapFloorAbilityResolutionState != null
                && !host.trapFloorTurnState.IsCurrentFloorFailed
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && host.trapFloorAbilityResolutionState.TryGetTrap(
                    floorCardId,
                    out TrapFloorTrapResolutionRecord trap)
                && trap.IsPending
                && trap.AffectedPlayerId == host.trapFloorTurnState.ActivePlayerId;
        }

        internal static string TrapFloorTrapEffectDescription(
            TrapFloorFloorContentDefinition content)
        {
            switch (content.TrapEffect)
            {
                case TrapFloorTrapEffectCategory.EliminateForCurrentRound:
                    return "Assisted consequence: the resolving Player is out for the rest of this floor.";
                case TrapFloorTrapEffectCategory.BlindNextRound:
                    return "Assisted consequence: no Controller Card draw next Round; roll a d4 for movement direction.";
                case TrapFloorTrapEffectCategory.SlowNextRound:
                    return $"Assisted consequence: movement {FormatSignedModifier(content.MovementModifier.Value)} next Round.";
                case TrapFloorTrapEffectCategory.StickyNextRound:
                    return "Assisted consequence: stay in place during the next Round.";
                case TrapFloorTrapEffectCategory.SpringLaunch:
                    return $"Assisted consequence: launched 1 tile {content.LaunchDirection.ToString().ToLowerInvariant()}; off the grid or onto a hole, out for this floor.";
                case TrapFloorTrapEffectCategory.CraneDrop:
                    return "Assisted consequence: roll both dice (column, row) and move there; onto a hole, out for this floor.";
                default:
                    return "Manual consequence: follow the authored Trap text.";
            }
        }

        internal void ResolveTrapFloorTrap(TabletopObjectId floorCardId)
        {
            if (!CanResolveTrapFloorTrap(floorCardId)
                || !host.trapFloorTemplate.TryGetFloorCardState(
                    host.matchState,
                    floorCardId,
                    out TrapFloorFloorCardState floorCard)
                || !floorCard.IsRevealed
                || !floorCard.Content.HasSupportedAssistedTrapEffect)
            {
                host.ShowMessage("Resolve Trap is unavailable for this Trap or assistance state.");
                return;
            }

            if (floorCard.Content.IsLaunchTrap)
            {
                // CRANE-1 (owner, 2026-10-30) / P8A batch 4: the Crane reads only the roll made for this occurrence. Full
                // reads it the moment it settles (CompleteCraneRollIfSettled); elsewhere Apply uses the roll the dice
                // still show, or asks for one.
                if (floorCard.Content.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop
                    && (PlayAssist.Level == PlayAssistLevel.Full || !IsCraneRollReady(floorCardId)))
                {
                    BeginCraneRoll(floorCardId);
                    return;
                }

                ResolveTrapFloorLaunchTrap(floorCardId, floorCard.Content);
                return;
            }

            PlayerId affectedPlayerId = host.trapFloorTurnState.ActivePlayerId;
            TabletopObjectId fallSaver = FallTrapSaver(floorCard.Content, affectedPlayerId, floorCardId); // owner, 2026-12-23
            // AUTH-EFFECTS: a command the host replays against its own table (the effect is decided there too).
            TrapFloorApplyTrapCommand apply = new TrapFloorApplyTrapCommand(host.CreateCommandContext(affectedPlayerId), floorCardId);
            TrapFloorTurnAdvanceResult submitted = host.TableAuthority.Submit<TrapFloorApplyTrapCommand, TrapFloorTurnAdvanceResult>(apply);
            // R4 (doc 78): on a joined computer the host applies it; this screen says so when it comes back.
            if (WaitForHost(apply.Context.Id, back => AfterTrapApplied((TrapFloorTurnAdvanceResult)back)))
            {
                host.ContextMenus.CloseContextMenu();
                return;
            }

            AfterTrapApplied(submitted);

            void AfterTrapApplied(TrapFloorTurnAdvanceResult result)
            {
            if (!result.Succeeded)
            {
                host.ShowMessage($"Resolve Trap rejected: {result.Error}.");
                return;
            }

            host.ContextMenus.CloseContextMenu();
            host.CardInspectPanel.CloseCardInspect();
            RefreshTrapFloorStatusUi();
            if (floorCard.Content.TrapEffect == TrapFloorTrapEffectCategory.BlindNextRound)
            {
                host.ShowMessage(
                    $"{FormatPlayerShortName(affectedPlayerId)} will be BLIND during "
                    + $"Round {host.trapFloorTurnState.CurrentRound + 1}.");
            }
            else if (floorCard.Content.TrapEffect == TrapFloorTrapEffectCategory.SlowNextRound)
            {
                host.ShowMessage(
                    $"{FormatPlayerShortName(affectedPlayerId)} will be SLOWED "
                    + $"during Round {host.trapFloorTurnState.CurrentRound + 1}.");
            }
            else if (floorCard.Content.TrapEffect == TrapFloorTrapEffectCategory.StickyNextRound)
            {
                host.ShowMessage(
                    $"{FormatPlayerShortName(affectedPlayerId)} will be STICKY "
                    + $"during Round {host.trapFloorTurnState.CurrentRound + 1}.");
            }
            else if (!SavedFromFallTrap(affectedPlayerId, fallSaver, floorCardId, floorCard.Content))
            {
                host.ShowMessage($"{FormatPlayerName(affectedPlayerId).ToUpperInvariant()} ELIMINATED");
            }
            } // AfterTrapApplied
        }

        // Spring / Crane (G2b): eliminate, or highlight the tile the player must move their Pawn to.
        internal void ResolveTrapFloorLaunchTrap(
            TabletopObjectId floorCardId,
            TrapFloorFloorContentDefinition content)
        {
            PlayerId affectedPlayerId = host.trapFloorTurnState.ActivePlayerId;
            bool spring = content.TrapEffect == TrapFloorTrapEffectCategory.SpringLaunch;
            string trapName = spring ? "SPRING" : "CRANE";
            bool full = PlayAssist.Level == PlayAssistLevel.Full;
            // R2/R3: the host runs this for a joined computer's player too (their Crane, once its roll is read); what is
            // meant for that player's own eyes is then said on their screen (OnTrapLaunched there), not here.
            bool mine = host.PlaysOnThisScreen(affectedPlayerId);
            // Owner, 2026-12-23: Full and Reminders ask before Insurance keeps a player the Spring or Crane drops onto a hole.
            if (!PlayAssist.IsFree && mine && AskBeforeLaunchFall(floorCardId, content, affectedPlayerId)) return;
            TrapFloorLaunchTrapCommand launchCommand = new TrapFloorLaunchTrapCommand(host.CreateCommandContext(affectedPlayerId), floorCardId);
            TrapFloorLaunchResult submitted = host.TableAuthority.Submit<TrapFloorLaunchTrapCommand, TrapFloorLaunchResult>(launchCommand); // AUTH-EFFECTS
            // R4 (doc 78): a joined computer's Apply is the host's to run. What this screen says and closes runs when the
            // launch comes back (the host makes Full's forced move after it). A launch the host's table refuses (the
            // dice lie otherwise there): the roll is used up, as when it was refused here; Apply asks for a new one.
            if (WaitForHost(
                    launchCommand.Context.Id,
                    back => AfterLaunch((TrapFloorLaunchResult)back),
                    () =>
                    {
                        if (spring || UsesLegacyRuleChains) return;
                        if (TryGetWaitingCrane(floorCardId, out TrapFloorTrapResolutionRecord stale) && stale.IsRollAsked)
                        {
                            host.TableAuthority.Submit<TrapFloorAskCraneRollCommand, TrapFloorEffectResult>(
                                new TrapFloorAskCraneRollCommand(host.CreateCommandContext(affectedPlayerId), floorCardId, true));
                        }

                        host.ShowMessage("CRANE — roll the two floor dice again, then choose Apply.");
                    }))
            {
                host.ContextMenus.CloseContextMenu();
                return;
            }

            AfterLaunch(submitted);

            void AfterLaunch(TrapFloorLaunchResult result)
            {
            if (!result.Succeeded)
            {
                if (!spring && full && (result.Error == TrapFloorLaunchError.DieBeyondGrid || result.Error == TrapFloorLaunchError.DiceNotSettled))
                {
                    // FLOORS-1: a die beyond the floor is rolled again; Full throws again by itself (R2/R3: the roll is
                    // asked for again in the rules state; the turn player's own computer throws).
                    LegacyForgetCraneRoll(false);
                    if (mine) host.FeedbackLine("CRANE — a die shows more than this floor has: the dice are rolled again.", FeedbackSeverity.Info);
                    BeginCraneRoll(floorCardId);
                    return;
                }

                // That roll is used up: the next Apply asks for a new one (both dice), as before. R2/R3: the roll is
                // rules state, so it is withdrawn through the table's command, on every computer.
                if (!spring) LegacyForgetCraneRoll(false);
                if (!spring && !UsesLegacyRuleChains && TryGetWaitingCrane(floorCardId, out TrapFloorTrapResolutionRecord usedUp) && usedUp.IsRollAsked)
                {
                    host.TableAuthority.Submit<TrapFloorAskCraneRollCommand, TrapFloorEffectResult>(
                        new TrapFloorAskCraneRollCommand(host.CreateCommandContext(affectedPlayerId), floorCardId, true));
                }

                if (mine) host.ShowMessage(result.Error == TrapFloorLaunchError.DieBeyondGrid
                    ? "CRANE — a die shows more than this floor has: roll the two floor dice again, then choose Apply."
                    : result.Error == TrapFloorLaunchError.DiceNotSettled
                    ? "CRANE — roll both dice and let them settle, then choose Apply."
                    : $"Resolve Trap rejected: {result.Error}.");
                return;
            }

            // P8A batch 4: one roll, one Crane (R2/R3: the roll is on the Crane's record, which is no longer waiting).
            if (!spring) LegacyForgetCraneRoll(false);
            if (mine)
            {
                host.ContextMenus.CloseContextMenu();
                host.CardInspectPanel.CloseCardInspect();
            }

            RefreshMovementAssistancePresentation();
            RefreshTrapFloorStatusUi();
            if (result.IsEliminated)
            {
                string where = result.TargetOnGrid
                    ? $"onto a hole at ({result.TargetX},{result.TargetY})"
                    : "off the floor";
                host.ShowMessage($"{trapName} — {FormatPlayerName(affectedPlayerId).ToUpperInvariant()} launched {where}. ELIMINATED");
                return;
            }

            if (!result.SavedByCardId.IsEmpty)
            {
                AnnounceFallSaved(affectedPlayerId, result.SavedByCardId, $"{trapName} would drop them onto a hole");
                return;
            }

            if (result.TargetFloorCardId == floorCardId)
            {
                if (mine) host.FeedbackLine($"{trapName} — the dice point at the tile you stand on ({result.TargetX},{result.TargetY}): your pawn stays.", FeedbackSeverity.Info);
                return;
            }

            // P8A batch 4 (owner: "Full: execute the forced pawn movement, resolve the destination's landing"): Full
            // moves the pawn itself.
            // R2/R3 (doc 78): on the computer that holds the rules (offline: this one; online: the host, for every seat).
            // A joined computer's own Apply only sends the launch: the host makes the move and the landing as that
            // command's follow-ups (OnTrapLaunched there) and they arrive here in order.
            if (full && host.IsOnlineTable && !host.IsRulesAuthority)
            {
                host.FeedbackLine(
                    $"{trapName} — your pawn is sent to the lit tile ({result.TargetX},{result.TargetY}).",
                    FeedbackSeverity.Info);
                return;
            }

            // Offline, hot-seat and a private room: on the turn player's own computer, exactly as before.
            bool movesHere = host.IsOnlineTable
                ? host.IsRulesAuthority
                : host.IsPlayerOnThisComputer(affectedPlayerId) && !host.IsActingForAnotherComputer;
            if (full && movesHere
                && RunForcedMove(affectedPlayerId, result.TargetFloorCardId, trapName, result.TargetX, result.TargetY,
                    !spring && !host.IsOnlineTable)) // owner, 2026-12-23: the Crane lands when its pawn arrives (one computer)
            {
                return;
            }

            if (!mine) return; // the joined player's own screen says where to move (OnTrapLaunched there)

            // TRAP-1: an instruction, shown even with action messages off. RM-2: only Full moves the pawn at End Turn.
            host.FeedbackLine(
                $"{trapName} — move your pawn to the lit tile ({result.TargetX},{result.TargetY}). "
                + "A face-down tile there flips when you land."
                + (full ? " End Turn moves it for you." : string.Empty),
                FeedbackSeverity.Info);
            } // AfterLaunch
        }

        // P8A batch 4 (Full): the Spring/Crane moves the turn player's pawn to its tile through the table's own move,
        // ends the lit guidance through the table's command (the host replays it and marks the occurrence done), then the
        // new tile lands like any landing: it turns over and its own effect (an active Fall Trap) waits with its popup.
        // A tile already face up does nothing again. False: the pawn could not be moved (the player moves it by hand).
        private bool RunForcedMove(PlayerId player, TabletopObjectId target, string trapName, int x, int y, bool landWhenArrived = false)
        {
            bool moveWasGuided = guidedMoveThisTurn;
            guidedMoveThisTurn = true; // R4: a rule's move, not the turn's move
            craneForcedHop = string.Equals(trapName, "CRANE", StringComparison.Ordinal); // owner, 2026-12-23
            craneForcedHopStarted = false;
            bool forcedMoved = TryAutoMovePawnToFloor(player, target, out TrapFloorCoordinate tile);
            craneForcedHop = false;
            if (!forcedMoved)
            {
                guidedMoveThisTurn = moveWasGuided;
                Debug.LogWarning($"[Crane] The forced move to ({x},{y}) was refused; the player moves the pawn by hand.");
                return false;
            }

            if (host.trapFloorAbilityResolutionState.ActiveDodgeAssistance != null
                && host.TableAuthority.Submit<TrapFloorClearGuidanceCommand, TrapFloorEffectResult>( // AUTH-EFFECTS
                    new TrapFloorClearGuidanceCommand(host.CreateCommandContext(player))).Succeeded)
            {
                host.abilityTargetPresenter?.ClearCurrent();
            }

            RefreshMovementAssistancePresentation();
            RefreshTrapFloorStatusUi();
            NoteHostForcedMove(player, tile); // R2/R3: the host's own count of a joined player's moves this turn
            bool mine = host.PlaysOnThisScreen(player); // R2/R3: the host makes this move for a joined player too
            if (host.trapFloorTemplate.TryGetFloorCardState(host.matchState, target, out TrapFloorFloorCardState landed)
                && !landed.IsRevealed
                && (host.trapFloorCollapseState == null || !host.trapFloorCollapseState.IsCollapsed(target)))
            {
                if (mine) host.FeedbackLine($"{trapName} — your pawn is dropped on ({tile.X},{tile.Y}); that tile turns over.", FeedbackSeverity.Info);
                if (landWhenArrived && craneForcedHopStarted)
                {
                    // Owner, 2026-12-23: the tile turns over (and its popup shows) once the Crane's pawn has arrived, not
                    // while it is still in the air. End Turn before then lands it at once (FlushCraneLanding).
                    craneLandingTile = target;
                    craneLandingPlayer = player;
                    craneLandingAt = Time.unscaledTime + CraneHopDelaySeconds + CraneHopSeconds;
                    return true;
                }

                host.landedFloorCards.Add(target);
                TriggerLandedTile(target, player);
            }
            else if (mine)
            {
                host.FeedbackLine($"{trapName} — your pawn is dropped on ({tile.X},{tile.Y}).", FeedbackSeverity.Info);
            }

            return true;
        }

        internal void ShowFocusedSearchReveal(TrapFloorRevealFloorResult result)
        {
            if (host.runtimeUi == null
                || host.matchState == null
                || host.trapFloorTemplate == null
                || !host.matchState.Cards.TryGetValue(
                    result.FloorCard.ObjectId,
                    out CardInstanceState card)
                || card.Face != CardFace.FaceUp
                || !host.trapFloorTemplate.TryGetFloorCardState(
                    host.matchState,
                    result.FloorCard.ObjectId,
                    out TrapFloorFloorCardState revealedFloor)
                || !revealedFloor.IsRevealed)
            {
                host.ShowMessage("The tile was revealed, but its card could not be shown.");
                return;
            }

            // The tile's own picture is its content's art; its back is the round's floor back (A1).
            Texture backArtwork = host.CurrentBoardCardBack();
            Texture frontArtwork = null;
            if (host.TryGetAuthoredCardDefinition(revealedFloor.Content.Id, out CardDefinition contentDefinition))
            {
                frontArtwork = host.FrontArt(contentDefinition);
            }
            else if (host.TryGetAuthoredCardDefinition(card.BaseState.DefinitionId, out CardDefinition definition))
            {
                Texture2D definitionBack = host.BackArt(definition);
                backArtwork = definitionBack != null ? definitionBack : backArtwork;
                frontArtwork = host.FrontArt(definition);
            }

            TabletopObjectId revealedId = revealedFloor.ObjectId;
            bool trapWaiting = !result.TrapSuppressed
                && revealedFloor.Content.HasSupportedAssistedTrapEffect
                && IsTrapFloorTrapPending(revealedId)
                && CanResolveTrapFloorTrap(revealedId);
            string body = result.TrapSuppressed
                ? $"{revealedFloor.Content.DisplayText}\n\nREVEALED SAFELY"
                : trapWaiting
                ? $"{revealedFloor.Content.DisplayText}\n\nResolve it now, or return to play a Reaction first. "
                    + (PlayAssist.Level == PlayAssistLevel.Full
                        ? "End Turn applies it if you leave it."
                        : "Reminders: End Turn does not apply it. Choose Apply (here, in the turn menu or the tile's menu).")
                : revealedFloor.Content.DisplayText;
            // SHIELD-ALL (owner, 2026-11-26): a trap with no assisted effect still waits for a Reaction (Shield stops any
            // trap), so the same offer shows for it.
            bool trapWaitsForReaction = !result.TrapSuppressed && !trapWaiting
                && revealedFloor.Content.Category == TrapFloorFloorContentCategory.Trap
                && IsTrapFloorTrapPending(revealedId);
            // Owner, 2026-10-20: a player holding a Reaction that can stop this trap is offered it right here.
            int usableReactions = trapWaiting || trapWaitsForReaction ? CountUsableReactions(host.trapFloorTurnState.ActivePlayerId) : 0;
            if (usableReactions > 0)
            {
                body = $"{revealedFloor.Content.DisplayText}\n\nYou hold {usableReactions} Reaction"
                    + $"{(usableReactions == 1 ? string.Empty : "s")} that can stop it. Use one now, or let it happen.";
            }

            const string header = "YOU LANDED ON";
            if (revealedFloor.Content.Category == TrapFloorFloorContentCategory.Key
                && IsUnclaimedKeyForTurnPlayer(revealedId, out TrapFloorFloorCardState keyFloor))
            {
                ShowKeyPopup(keyFloor, header);
                return;
            }

            // TRAP-2 / PRIZE-3 (owner, 2026-10-22, gameplay reference): a Trap shows its effect and when it happens,
            // with Apply; an Ability or Friend offers Take it or Reject.
            if (trapWaiting)
            {
                ShowTrapPopup(revealedFloor, header, backArtwork, frontArtwork);
                return;
            }

            if (TryOfferPrizePopup(revealedFloor, header, backArtwork, frontArtwork)) return;

            // P7 (s160): every exit card is of the SecretExit category (the Grand Exit carries a tag), so the badge read
            // "SECRETEXIT" over the Grand Exit. The badge names the card's kind as players know it.
            string state = $"{RevealBadgeKind(revealedFloor.Content)} • REVEALED";
            FocusedCardRevealModel model = new FocusedCardRevealModel(
                revealedId,
                backArtwork,
                frontArtwork,
                header,
                state,
                revealedFloor.Content.DisplayName,
                revealedFloor.Content.DisplayText,
                body,
                "OK",
                CloseFocusedSearchReveal,
                usableReactions > 0 ? "Use a Reaction…" : null, // SHIELD-ALL: the same offer as a waiting trap's popup
                usableReactions > 0 ? (Action)(() => ShowReactionOffer(host.trapFloorTurnState.ActivePlayerId)) : null);
            ShowRevealFor(host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty, model);
        }

        // ---------- TRAP-2 / PRIZE-3 popups (owner, 2026-10-22, gameplay reference, doc 34) ----------

        // When a Trap's effect happens: now, or on the player's next turn.
        internal static string TrapTimingTag(TrapFloorFloorContentDefinition content)
        {
            switch (content.TrapEffect)
            {
                case TrapFloorTrapEffectCategory.EliminateForCurrentRound:
                case TrapFloorTrapEffectCategory.SpringLaunch:
                case TrapFloorTrapEffectCategory.CraneDrop:
                    return "NOW";
                case TrapFloorTrapEffectCategory.BlindNextRound:
                case TrapFloorTrapEffectCategory.SlowNextRound:
                case TrapFloorTrapEffectCategory.StickyNextRound:
                    return "NEXT ROUND";
                default:
                    return "FOLLOW THE CARD";
            }
        }

        internal static string TrapTimingText(TrapFloorFloorContentDefinition content)
        {
            switch (content.TrapEffect)
            {
                case TrapFloorTrapEffectCategory.EliminateForCurrentRound:
                    return "NOW: you fall and are out for the rest of this floor.";
                case TrapFloorTrapEffectCategory.SpringLaunch:
                    return $"NOW: you are launched 1 tile {content.LaunchDirection.ToString().ToLowerInvariant()}; "
                        + "off the floor or onto a hole, you are out for this floor.";
                case TrapFloorTrapEffectCategory.CraneDrop:
                    return "NOW: roll the two floor dice (column, row). The Crane drops your pawn on the tile they show; "
                        + "onto a hole, you are out for this floor.";
                case TrapFloorTrapEffectCategory.BlindNextRound:
                    return "NEXT ROUND: you draw no Controller Cards, and you roll the d4 for the only direction you may move.";
                case TrapFloorTrapEffectCategory.SlowNextRound:
                    return content.MovementModifier.HasValue
                        ? $"NEXT ROUND: movement {FormatSignedModifier(content.MovementModifier.Value)}."
                        : "NEXT ROUND: you move less.";
                case TrapFloorTrapEffectCategory.StickyNextRound:
                    return "NEXT ROUND: you stay where you are.";
                default:
                    return "Do what the card says.";
            }
        }

        // The Trap popup: its effect, NOW or NEXT ROUND, and Apply (a held Reaction may stop it instead).
        /// <summary>
        /// P7 Gate 2 (s153): the game's own "you landed on…", Trap, prize, Key and collapse popups belong to one player. On a
        /// private host, when that player plays on another computer, the popup goes to that computer (its text and
        /// buttons; the choice comes back and runs here, on the authority, exactly as the button would). Everywhere else,
        /// and for this computer's own players, it shows here as before.
        /// </summary>
        private void ShowRevealFor(PlayerId actor, FocusedCardRevealModel model)
        {
            if (model == null || host.runtimeUi == null) return;
            model = AsOneRevision(model);
            // Free and Reminders turn most of these into a line here (TableUiController): only what would ask is relayed.
            // Live finding (s154): a guest's own move runs here for that guest (the host acts for it), so "not on this
            // computer" is asked of the room, not of who is acting now.
            if (host.HasOnline && host.Online.IsPrivateHost && !actor.IsEmpty && host.Online.IsPlayerOnAnotherComputer(actor)
                && (!PlayAssist.IsQuiet || model.CompletionLabel == "Take it" || model.CompletionLabel == "Collapse" || model.CompletionLabel == "Roll the dice")
                && host.Online.TrySendPrivatePrompt(actor, model))
            {
                host.FeedbackLine($"{FormatPlayerName(actor)} decides on their computer: {model.CardTitle}.", FeedbackSeverity.Info);
                return;
            }

            host.runtimeUi.ShowFocusedCardReveal(model);
        }

        /// <summary>
        /// P7 (s155): the game's own card choices (use an Ability, which Reaction, which drawn Ability, which Hand cards
        /// pay) belong to one player. On a private host, when that player plays on another computer, the choice goes to
        /// that computer and its picks come back to run here, checked by the same rule; otherwise it shows here.
        /// </summary>
        /// <summary>
        /// P7 PHYS-DEDUP (found live, 2026-11-08): a popup's button is one logical action, but it can be several rule
        /// steps plus the cartridge's own follow-up (Take Key: the claim, then the pawn back to its start). On a private
        /// host each step reached every guest as its own revision, and the follow-up one more after it. The button now
        /// runs as one private transaction: one revision for every guest when it is done.
        /// </summary>
        private FocusedCardRevealModel AsOneRevision(FocusedCardRevealModel model)
        {
            if (!host.HasOnline || !host.Online.IsPrivateHost) return model;
            Action completed = model.Completed, secondary = model.Secondary;
            string what = "Popup \"" + model.CardTitle + "\"";
            Action Wrap(Action run, string label) => run == null ? null : () =>
            {
                host.Online.BeginPrivateTransaction();
                try { run(); }
                finally { host.Online.EndPrivateTransaction(what + ": " + label); }
            };
            return new FocusedCardRevealModel(model.CardId, model.BackArtwork, model.FrontArtwork, model.HeaderTitle, model.ResultState,
                model.CardTitle, model.CardSubtitle, model.Body, model.CompletionLabel, Wrap(completed, model.CompletionLabel),
                model.SecondaryLabel, Wrap(secondary, model.SecondaryLabel)) { AlwaysAsk = model.AlwaysAsk };
        }

        private void ShowSelectionFor(PlayerId actor, FocusedCardSelectionModel model)
        {
            if (model == null || host.runtimeUi == null) return;
            if (host.HasOnline && host.Online.IsPrivateHost && !actor.IsEmpty && host.Online.IsPlayerOnAnotherComputer(actor)
                && host.Online.TrySendPrivateSelection(actor, model))
            {
                host.FeedbackLine($"{FormatPlayerName(actor)} chooses on their computer: {model.Title}.", FeedbackSeverity.Info);
                return;
            }

            host.runtimeUi.ShowFocusedCardSelection(model);
        }

        private void ShowTrapPopup(TrapFloorFloorCardState floor, string header, Texture backArtwork, Texture frontArtwork)
        {
            if (host.runtimeUi == null || host.trapFloorTurnState == null) return;
            TabletopObjectId trapId = floor.ObjectId;
            PlayerId active = host.trapFloorTurnState.ActivePlayerId;
            // Owner, 2026-12-23: a teammate's Lasso on this screen is asked about first (Use / Not now).
            if (AskLassoBeforeTrapPopup(floor, () => ShowTrapPopup(floor, header, backArtwork, frontArtwork))) return;
            int usableReactions = CountUsableReactions(active);
            bool autoCrane = floor.Content.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop
                && PlayAssist.Level == PlayAssistLevel.Full
                && usableReactions == 0
                && CanResolveTrapFloorTrap(trapId)
                && !IsCraneRollAsked;
            // To-do 20 (playtest 2026-12-07, owner 2026-12-19): players pressed Apply while holding a Shield. With a Reaction
            // that can stop the Trap, using it is the main button and comes first in the text; Apply stays beside it.
            bool offerReaction = usableReactions > 0;
            string body = (offerReaction
                    ? $"You hold {usableReactions} Reaction{(usableReactions == 1 ? string.Empty : "s")} that can stop this Trap: "
                        + "USE A REACTION first, or it happens to you.\n\n"
                    : string.Empty)
                + TeammateLassoText(active) // QA 2026-12-20: a teammate's Lasso is said here too
                + $"{floor.Content.DisplayText}\n\n{TrapTimingText(floor.Content)}"
                + (autoCrane ? "\n\nOK rolls the two floor dice for you; the Crane then shows where it drops you." : string.Empty);
            string applyLabel = autoCrane ? "OK" : NeedsCraneRoll(trapId, floor.Content) ? "Roll the dice" : "Apply";
            Action apply = () =>
            {
                CloseFocusedSearchReveal();
                if (offerReaction) DeclineFallTrapInsurance(active); // "Apply (no Reaction)": Insurance not used (2026-12-23)
                if (!autoCrane) ResolveTrapFloorTrap(trapId);
                // Owner, 2026-12-23 ("the Crane moves so fast"): the dice are thrown once the popup is closed, so the roll,
                // the arrow and the pawn's lift are seen, not hidden behind it.
                else if (!IsCraneRollAsked && CanResolveTrapFloorTrap(trapId)) BeginCraneRoll(trapId);
            };
            ShowRevealFor(host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty, new FocusedCardRevealModel(
                trapId,
                backArtwork,
                frontArtwork,
                header,
                $"TRAP • {TrapTimingTag(floor.Content)}",
                floor.Content.DisplayName,
                floor.Content.DisplayText,
                body,
                offerReaction ? "USE A REACTION" : applyLabel,
                offerReaction ? (Action)(() => ShowReactionOffer(active)) : apply,
                offerReaction ? $"{applyLabel} (no Reaction)" : null,
                offerReaction ? apply : null)
            {
                // Owner's test, 23 Dec evening: in Reminders the Trap only showed a line, and the player holding Insurance
                // had to find Resolve Trap in the tile's menu. A card that can stop the Trap is a real choice: it is asked.
                AlwaysAsk = offerReaction && !PlayAssist.IsFree,
            });
            HintLasso(trapId); // step 5: a teammate on this computer may pull them off it
            // P8A batch 4 (owner: "Full: Crane must automatically roll"): with no Reaction to offer first, the dice are
            // thrown for the turn player (on their own computer; the host decides the faces) when its popup is closed (OK).
            // Reminders: the roll is asked for this Crane as it shows, so the player's next throw counts (not only one
            // made after pressing the button); a roll already made for it keeps its Apply.
            if (!autoCrane
                && floor.Content.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop
                && PlayAssist.Level == PlayAssistLevel.Reminders
                && CanResolveTrapFloorTrap(trapId)
                && !IsCraneRollAsked
                && !IsCraneRollReady(trapId)
                && host.IsPlayerOnThisComputer(active))
            {
                BeginCraneRoll(trapId);
            }
        }

        // The Ability or Friend popup for the turn player standing on it: Take it (an Ability's cost is paid) or Reject.
        // Survival's endgame turns prizes off. False when the tile is not a prize on offer.
        private bool TryOfferPrizePopup(TrapFloorFloorCardState floor, string header, Texture backArtwork, Texture frontArtwork)
        {
            if (host.runtimeUi == null || !TrapFloorTakePrizeUseCase.IsPrize(floor.Content)) return false;
            if (IsSurvivalEndgame())
            {
                ShowRevealFor(host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty, new FocusedCardRevealModel(
                    floor.ObjectId,
                    backArtwork,
                    frontArtwork,
                    header,
                    $"{floor.Content.Category.ToString().ToUpperInvariant()} • OFF",
                    floor.Content.DisplayName,
                    floor.Content.DisplayText,
                    $"{floor.Content.DisplayText}\n\nSurvival: the Grand Exit is open, so prizes can no longer be taken.",
                    "OK",
                    CloseFocusedSearchReveal));
                return true;
            }

            if (!TryGetActivePawnPrizeTile(out TrapFloorFloorCardState prize) || prize.ObjectId != floor.ObjectId) return false;
            InputCostData cost = TrapFloorTakePrizeUseCase.CostOf(floor.Content);
            string costLine = cost.IsEmpty
                ? "It is free."
                : $"Cost {InputCostNotation.Format(cost)}: pay it from your Hand through your Console.";
            PlayerId active = host.trapFloorTurnState.ActivePlayerId;
            ShowRevealFor(host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty, new FocusedCardRevealModel(
                floor.ObjectId,
                backArtwork,
                frontArtwork,
                header,
                $"{floor.Content.Category.ToString().ToUpperInvariant()} • PRIZE",
                floor.Content.DisplayName,
                floor.Content.DisplayText,
                $"{floor.Content.DisplayText}\n\nTake it? {costLine} It goes by your Console when you move off.",
                "Take it",
                () =>
                {
                    CloseFocusedSearchReveal();
                    BeginTakeFloorPrize();
                },
                "Reject",
                () =>
                {
                    CloseFocusedSearchReveal();
                    RememberPrizeLeft(active);
                    RefreshTrapFloorStatusUi();
                    host.FeedbackLine(
                        $"{FormatPlayerName(active)} left {floor.Content.DisplayName}. The next player to land here may take it.",
                        FeedbackSeverity.Info);
                }));
            return true;
        }

        // A face-up tile's pictures for a popup: its content's front, the floor's back.
        private void FloorPopupArt(TrapFloorFloorCardState floor, out Texture backArtwork, out Texture frontArtwork)
        {
            backArtwork = host.CurrentBoardCardBack();
            frontArtwork = host.TryGetAuthoredCardDefinition(floor.Content.Id, out CardDefinition definition)
                ? host.FrontArt(definition)
                : null;
        }

        internal void CloseFocusedSearchReveal()
        {
            host.runtimeUi?.CloseFocusedCardSelection();
        }

        internal void ReplaceCurrentUndoStateForPurchaseAssistance()
        {
            // P7 closure (2026-11-08, live: taking a free floor Ability threw "The Undo transaction Before state is not the
            // current authoritative history state"): inside an Undo batch (the prize take, its payment and the return to
            // the move origin are one step) the batch records the whole step when it ends; replacing the current state
            // here would swap out the batch's Before state.
            if (host.undoBatchActive) return;
            if (host.undoTrackedMatch != host.matchState || host.undoHistory.CurrentStateIndex < 0) return;
            host.undoHistory.ReplaceCurrentState(host.SessionService.CaptureUndoSnapshot());
            host.SessionService.RefreshUndoUi();
        }

        // PRIZE-2 (owner, 2026-10-22: "the card from the floor is removed when the player moves next, otherwise that
        // player will fall"): every taken prize still on the floor that no pawn stands on goes to its taker's hand (or
        // beside their Console), amending the move that took the pawn off. Event-time only.
        private void CollectTakenPrizesOffPawns()
        {
            if (host.trapFloorCollapseState == null || host.trapFloorTakePrizeUseCase == null) return;
            if (!MakesRuleSteps) return; // R4 (doc 78): a rule step; the host makes it (OnPrizeCollected shows it here)
            IReadOnlyList<TrapFloorCollapsedFloorState> floors = host.trapFloorCollapseState.CollapsedFloors;
            for (int i = 0; i < floors.Count; i++)
            {
                TrapFloorCollapsedFloorState taken = floors[i];
                if (!taken.IsTakenPrize
                    || !IsTakenPrizeOnFloor(taken.FloorCardId)
                    || IsAnyPawnOnFloorCard(taken.FloorCardId))
                {
                    continue;
                }

                // R4 (doc 78): on the host this is made for a joined computer's player too, in the taker's name.
                TrapFloorTakePrizeResult result = default;
                host.RunAsRulesAuthorityFor(taken.CollapsedByPlayerId, () =>
                    result = host.TableAuthority.Submit<TrapFloorCollectPrizeCommand, TrapFloorTakePrizeResult>(
                        new TrapFloorCollectPrizeCommand(host.CreateCommandContext(taken.CollapsedByPlayerId), taken.FloorCardId)));
                if (!result.Succeeded) continue;
                if (!result.DestinationContainerId.IsEmpty) host.ViewSync.SyncContainer(result.DestinationContainerId);
                else host.PresentAcceptedObject(taken.FloorCardId); // loose beside the Console
                ApplyCollapsedFloorPresentation(taken.FloorCardId); // its look as an ordinary card
                host.RefreshAcceptedCardFaces();
                host.RefreshCardContentVisibility();
                host.RefreshSelectionPresenterAfterRuntimeProjection();
                host.FeedbackLine(
                    result.PlacedInHand
                        ? $"{result.FloorCard.Content.DisplayName} came off the floor into {FormatPlayerName(taken.CollapsedByPlayerId)}'s hand. Its space is now empty."
                        : $"{result.FloorCard.Content.DisplayName} is by {FormatPlayerName(taken.CollapsedByPlayerId)}'s Console.",
                    FeedbackSeverity.Info);
            }
        }

        // KEYS-2 (owner, 2026-10-22, gameplay reference: "if a key then show the key and give option in popup to take
        // key and no other option"): the active player's pawn landing on an unclaimed Key that was already face up
        // (another player revealed it) shows the Key popup; a Key this landing revealed gets it from the reveal popup.
        // Claiming straight away (KEYS-1) closed that popup. Event-time only.
        private TabletopObjectId keyRevealedThisLanding;

        private void OfferRevealedKeyOnLanding(TabletopObjectId floorCardId)
        {
            TabletopObjectId revealedNow = keyRevealedThisLanding;
            keyRevealedThisLanding = TabletopObjectId.Empty;
            if (floorCardId.IsEmpty || floorCardId == revealedNow) return; // the reveal popup already offers it
            if (IsUnclaimedKeyForTurnPlayer(floorCardId, out TrapFloorFloorCardState floorCard))
            {
                // R4 (doc 78): the host follows a joined player's pawn too; the popup is for that player's own screen.
                if (host.trapFloorTurnState != null && host.PlaysOnThisScreen(host.trapFloorTurnState.ActivePlayerId))
                    ShowKeyPopup(floorCard, "YOU LANDED ON");
                return;
            }

            // PRIZE-3 / MODE-2: a face-up Ability or Friend offers itself again; in Survival's endgame a face-up Trap
            // triggers again.
            if (host.trapFloorTurnState == null
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || !host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out TrapFloorFloorCardState floor)
                || !floor.IsRevealed
                || (host.trapFloorCollapseState != null && host.trapFloorCollapseState.IsCollapsed(floorCardId)))
            {
                return;
            }

            FloorPopupArt(floor, out Texture backArtwork, out Texture frontArtwork);
            if (floor.Content.Category == TrapFloorFloorContentCategory.Trap)
            {
                PlayerId active = host.trapFloorTurnState.ActivePlayerId;
                // R4 (doc 78): the Trap triggering again is a rule step: made by the computer that holds the rules, for a
                // joined computer's player too; that player's screen shows the popup when it arrives (OnTrapRetriggered).
                if (IsSurvivalEndgame()
                    && floor.Content.HasSupportedAssistedTrapEffect
                    && host.trapFloorAbilityResolutionService != null
                    && MakesRuleSteps
                    && host.TableAuthority.Submit<TrapFloorRetriggerTrapCommand, TrapFloorEffectResult>( // AUTH-EFFECTS
                        new TrapFloorRetriggerTrapCommand(host.CreateCommandContext(active), floorCardId)).Succeeded)
                {
                    RefreshTrapFloorStatusUi();
                    if (host.PlaysOnThisScreen(active)) ShowTrapPopup(floor, "TRIGGERED AGAIN", backArtwork, frontArtwork);
                }

                return;
            }

            if (host.PlaysOnThisScreen(host.trapFloorTurnState.ActivePlayerId)) // R4: the offer is for the player's own screen
                TryOfferPrizePopup(floor, "YOU LANDED ON", backArtwork, frontArtwork);
        }

        // FIX-3: the unclaimed, face-up Key under the turn player's pawn, if any.
        private bool TryGetActivePawnUnclaimedKey(out TrapFloorFloorCardState floorCard)
        {
            floorCard = null;
            return host.trapFloorTemplate != null
                && host.trapFloorTurnState != null
                && TryGetTrapFloorPlayerSetup(host.trapFloorTurnState.ActivePlayerId, out TrapFloorPlayerSetupDefinition player)
                && TryReadPawnTile(player.PawnId, out TrapFloorCoordinate tile)
                && host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId floorCardId)
                && IsUnclaimedKeyForTurnPlayer(floorCardId, out floorCard);
        }

        private bool IsUnclaimedKeyForTurnPlayer(TabletopObjectId floorCardId, out TrapFloorFloorCardState floorCard)
        {
            floorCard = null;
            return !floorCardId.IsEmpty
                && host.trapFloorObjectiveState != null
                && !host.trapFloorObjectiveState.IsWon
                && host.trapFloorTurnState != null
                && !host.trapFloorTurnState.IsCurrentFloorFailed
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out floorCard)
                && floorCard.IsRevealed
                && floorCard.Content.Category == TrapFloorFloorContentCategory.Key
                && !host.trapFloorObjectiveState.HasPlayerClaimedKey(floorCardId, host.trapFloorTurnState.ActivePlayerId); // KEYS-3
        }

        // The Key popup: the Key's card and one button, Take Key (it claims the Key for the turn player).
        private void ShowKeyPopup(TrapFloorFloorCardState floorCard, string header)
        {
            if (host.runtimeUi == null) return;
            Texture frontArtwork = host.TryGetAuthoredCardDefinition(floorCard.Content.Id, out CardDefinition keyDefinition)
                ? host.FrontArt(keyDefinition)
                : null;
            TabletopObjectId keyId = floorCard.ObjectId;
            // Owner, 2026-12-19: one Key each in every mode; a player who holds one is told so and leaves this Key.
            bool holdsKey = HoldsKeyAlready(host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty);
            ShowRevealFor(host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty, new FocusedCardRevealModel(
                keyId,
                host.CurrentBoardCardBack(),
                frontArtwork,
                header,
                "KEY • REVEALED",
                floorCard.Content.DisplayName,
                floorCard.Content.DisplayText,
                holdsKey
                    ? $"{floorCard.Content.DisplayText}\n\nYou already hold a Key (one Key each): this one stays for another player."
                    : $"{floorCard.Content.DisplayText}\n\nTake the Key: it is yours to carry to an Exit.",
                holdsKey ? "OK" : "Take Key",
                () =>
                {
                    CloseFocusedSearchReveal();
                    if (!holdsKey) ClaimTrapFloorKey(keyId);
                }));
        }

        // Owner, 2026-12-19: a player holds one Key at most, in every mode.
        private bool HoldsKeyAlready(PlayerId player) =>
            !player.IsEmpty
            && host.trapFloorObjectiveState != null
            && host.trapFloorObjectiveUseCase != null
            && host.trapFloorObjectiveState.OneKeyPerPlayer
            && host.trapFloorObjectiveUseCase.HasClaimedKey(player);

        // Owner, 2026-12-19, every level: a Key is taken by the turn player whose pawn stands on it ("the pawn sits on the
        // Key and takes it"; Safe Search only turns it over), one Key each. Why this claim may not happen, or null.
        private string KeyClaimProblem(TabletopObjectId floorCardId)
        {
            PlayerId player = host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty;
            if (HoldsKeyAlready(player)) return "You already hold a Key: one Key each. This one stays for another player.";
            if (!TryGetActivePawnUnclaimedKey(out TrapFloorFloorCardState underPawn) || underPawn.ObjectId != floorCardId)
                return "Stand on the Key to take it: move your pawn onto that tile.";
            return null;
        }

        // P7 (s158) UNDO-KEY root cause (live run s157/s158: a guest's Undo after a Key claim put its pawn back on the Key
        // tile with the Key still claimed): the claim and the rules' return to the starting tile were two Undo steps, so
        // one Undo took back only the forced move. A claim, with everything the rules do because of it, is one Undo step:
        // an allowed Undo restores the table as it was before the claim (pawn on the Key tile, Key not taken).
        internal void ClaimTrapFloorKey(TabletopObjectId floorCardId)
        {
            bool batch = !host.undoBatchActive;
            if (batch) host.SessionService.BeginUndoBatch();
            try { ClaimTrapFloorKeyOnce(floorCardId); }
            finally { if (batch) host.SessionService.EndUndoBatch(); }
        }

        private void ClaimTrapFloorKeyOnce(TabletopObjectId floorCardId)
        {
            if (host.trapFloorObjectiveUseCase == null)
            {
                host.ShowMessage("Claim Key unavailable outside Trap Floor.");
                return;
            }

            string problem = KeyClaimProblem(floorCardId);
            if (problem != null)
            {
                host.FeedbackLine(problem, FeedbackSeverity.Warning);
                return;
            }

            TrapFloorClaimKeyCommand claim = new TrapFloorClaimKeyCommand(ClaimContext(), floorCardId);
            TrapFloorObjectiveResult submitted = host.TableAuthority.Submit<TrapFloorClaimKeyCommand, TrapFloorObjectiveResult>(claim);
            // R4 (doc 78): on a joined computer the host claims it; the rest (the step back of this screen's own pawn,
            // the messages) runs when it comes back. The rule steps after it are the host's (OnKeyClaimed there).
            if (WaitForHost(claim.Context.Id, back => AfterKeyClaim((TrapFloorObjectiveResult)back))) return;
            AfterKeyClaim(submitted);

            void AfterKeyClaim(TrapFloorObjectiveResult result)
            {
            if (!result.Succeeded)
            {
                host.FeedbackLine(result.Error == TrapFloorObjectiveError.PlayerAlreadyHoldsKey
                    ? "You already hold a Key: one Key each."
                    : result.Error == TrapFloorObjectiveError.KeyAlreadyClaimed
                        ? "Another player already has this Key."
                        : $"Claim Key rejected: {result.Error}.", FeedbackSeverity.Warning);
                return;
            }

            bool keepInspectOpen = host.inspectedCardId == floorCardId;
            if (!keepInspectOpen)
            {
                host.ContextMenus.CloseContextMenu();
            }

            RefreshTrapFloorFloorCardPresentation(floorCardId);
            RefreshTrapFloorStatusUi();
            if (keepInspectOpen)
            {
                host.CardInspectPanel.RefreshCardInspectPopup();
            }

            host.FeedbackLine( // KEYS-1: always shown
                $"{FormatPlayerName(result.Activity.ActorPlayerId)} took {result.FloorCard.Content.DisplayName}.",
                FeedbackSeverity.Info);
            ReturnPawnToMoveOrigin(result.Activity.ActorPlayerId, floorCardId); // rules v1.151126: one step back
            CollectTakenPrizesOffPawns(); // KEYS-LEAVE (owner, 2026-11-26): the Key tile goes beside its taker's Console like a taken Friend
            EliminateStuckPlayers();
            } // AfterKeyClaim
        }

        // Rules v1.151126 (owner, 2026-11-17): after a Key or a prize (Ability, Friend) is taken from a floor tile, the pawn
        // steps back to the tile it stood on just before (PickupReturnTile); a face-down tile there turns over and takes
        // effect; after a 2-tile move that turned, the player picks the tile crossed (AskStepBackTile). Owner, 2026-11-08 (P7 rule correction, replaces 2026-11-04 "back to your default starting
        // card"): C3 → C5 takes a Key → back to C3, not to the spawn corner (unless the move began there).
        // Positions kept apart: spawn = setup.StartingCorner; turn start = hostMoveStart (HostRules); move origin =
        // moveStartTile (captured by the landing scan from the tile the pawn left, before the move's landing rules
        // run); pawn = TryReadPawnTile. Only when the pawn still stands on the tile. Event-time only. The move count
        // is not reset and no move is given back (moveSpentByRule).
        internal void ReturnPawnToMoveOrigin(PlayerId player, TabletopObjectId fromFloorCardId)
        {
            if (player.IsEmpty
                || host.trapFloorTemplate == null
                || !TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate tile)
                || !host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId onId)
                || onId != fromFloorCardId)
            {
                return;
            }

            TrapFloorCoordinate? origin = PickupReturnTile(player, tile);
            // Owner, 2026-11-17: after a 2-tile move that turned, the player says which tile in between they crossed.
            List<TrapFloorCoordinate> crossed = new List<TrapFloorCoordinate>(2);
            if (origin.HasValue && TurnedStepBackTiles(tile, crossed) == 2)
            {
                AskStepBackTile(player, fromFloorCardId, tile, crossed);
                return;
            }

            TrapFloorCoordinate? destination = TrapFloorPickupReturn.Destination(origin, tile, c => IsWalkableTile(c.X, c.Y));
            if (!destination.HasValue)
            {
                if (origin.HasValue && origin.Value != tile)
                    host.FeedbackLine($"{FormatPlayerName(player)}'s tile to step back to is gone, so the pawn stays here.", FeedbackSeverity.Info);
                return;
            }

            StepBackTo(player, destination.Value);
        }

        // The pawn steps back to the tile (the move count is not reset; a face-down tile there turns over).
        private void StepBackTo(PlayerId player, TrapFloorCoordinate destination)
        {
            if (!host.trapFloorTemplate.TryGetFloorCardId(destination, out TabletopObjectId originId)) return;
            if (TryAutoMovePawnToFloor(player, originId, out _))
            {
                if (host.trapFloorTurnState != null && host.trapFloorTurnState.ActivePlayerId == player)
                {
                    EnsureMoveTurn();
                    moveStartTile = destination; // the pawn's coordinate; the move count is not reset
                    moveStartFromWaiting = false;
                    moveSpentByRule = true;
                    stepBackTile = null;
                    stepBackTurnA = null;
                    stepBackTurnB = null;
                }

                CollectTakenPrizesOffPawns(); // the prize the pawn just left goes by the Console now
                host.FeedbackLine($"{FormatPlayerName(player)} steps back to the tile they stood on before.", FeedbackSeverity.Info);
                RevealSteppedBackTile(player, originId); // rules v1.151126: a face-down tile there turns over
                // EXIT-STEPBACK (owner, 2026-11-27: "he gets the key and moves back to the Grand Exit: he should win"): the
                // step back is a landing too, so the exits are checked on the tile the pawn is set back on (the pawn that
                // left the Grand Exit for a Key escapes once it stands on it again with the Key).
                if (!PlayAssist.IsFree
                    && host.trapFloorTurnState != null
                    && host.trapFloorTurnState.ActivePlayerId == player)
                {
                    TryTakeExitsAfterMove(originId);
                }
            }
        }

        // The tile the turn player's current move began on (null: no move this turn, or not the turn player).
        internal TrapFloorCoordinate? CurrentMoveOrigin(PlayerId player)
        {
            if (host.trapFloorTurnState == null || host.trapFloorTurnState.ActivePlayerId != player) return null;
            EnsureMoveTurn();
            return moveStartTile;
        }

        // The Keys a player holds now (a Key used at the Secret Exit is gone).
        internal int KeysHeldBy(PlayerId playerId)
        {
            if (host.trapFloorObjectiveState == null || playerId.IsEmpty) return 0;
            int held = 0;
            IReadOnlyList<TrapFloorCollectedKeyState> keys = host.trapFloorObjectiveState.CollectedKeys;
            for (int i = 0; i < keys.Count; i++)
            {
                if (keys[i].ClaimedByPlayerId == playerId && !keys[i].IsUsed) held++;
            }

            return held;
        }

        // KEYS-1 (audit B1): on a player turn a Key is claimed for the turn player, not for this screen's seat.
        private CommandContext ClaimContext() =>
            host.trapFloorTurnState != null
            && !host.trapFloorTurnState.IsCurrentFloorFailed
            && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                ? host.CreateCommandContext(host.trapFloorTurnState.ActivePlayerId)
                : host.CreateCommandContext();

        // MODE-1: winsFloor false records one player's escape only (Survival). True when the escape was accepted.
        internal bool AttemptTrapFloorEscape(TabletopObjectId floorCardId, PlayerId actor, bool winsFloor = true, bool usesKey = false)
        {
            if (host.trapFloorObjectiveUseCase == null)
            {
                host.ShowMessage("Attempt Escape unavailable outside Trap Floor.");
                return false;
            }

            TrapFloorObjectiveResult result = host.TableAuthority.Submit<TrapFloorAttemptEscapeCommand, TrapFloorObjectiveResult>(
                new TrapFloorAttemptEscapeCommand(host.CreateCommandContext(actor), floorCardId, winsFloor, usesKey));
            if (!result.Succeeded)
            {
                if (result.Error == TrapFloorObjectiveError.EscaperHasNoKey)
                {
                    host.ShowMessage("SECRET EXIT — claim a Key first, then land here to escape.");
                }
                else if (result.Error == TrapFloorObjectiveError.RequiredKeysMissing)
                {
                    host.ShowMessage(
                        $"Attempt Escape rejected: Need {result.RequiredKeyCount} Keys — "
                        + $"{result.CollectedKeyCount} claimed.");
                }
                else if (result.Error == TrapFloorObjectiveError.PlayerAlreadyEscaped)
                {
                    host.ShowMessage("Attempt Escape rejected: This Player has already escaped.");
                }
                else
                {
                    host.ShowMessage($"Attempt Escape rejected: {result.Error}.");
                }

                return false;
            }

            if (result.IsWon)
            {
                CloseFocusedSearchReveal(); // the exit was just turned over: the win is the news
                ShowTrapFloorVictory(result);
            }
            else
            {
                host.ContextMenus.CloseContextMenu();
            }
            RefreshTrapFloorStatusUi();
            string escapedPlayer = FormatPlayerName(result.EscapedActivity.ActorPlayerId);
            bool grand = TrapFloorObjectiveUseCase.IsGrandExit(result.FloorCard.Content);
            if (result.IsWon)
            {
                host.FeedbackLine( // always shown
                    grand
                        ? $"{escapedPlayer} escaped through the Grand Exit. FLOOR WON."
                        : $"{escapedPlayer} escaped through the Secret Exit. FLOOR WON.",
                    FeedbackSeverity.Info);
            }

            return true;
        }

        internal void ShowTrapFloorVictory(TrapFloorObjectiveResult result)
        {
            host.ContextMenus.CloseContextMenu();
            ShowFloorEnded(
                true,
                (TrapFloorObjectiveUseCase.IsGrandExit(result.FloorCard.Content)
                    ? $"Every player still in escaped; {FormatPlayerName(result.EscapedActivity.ActorPlayerId)} was the last, through the Grand Exit"
                    : $"{FormatPlayerName(result.EscapedActivity.ActorPlayerId)} escaped through the Secret Exit")
                    + $" at {result.FloorCard.Coordinate}.");
        }

        internal void ShowTrapFloorReveal(TrapFloorRevealFloorResult result)
        {
            host.ContextMenus.CloseContextMenu();
            host.CardInspectPanel.CloseCardInspect();
            host.activeFloorRevealActivity = result.RevealedActivity;
            host.inspectedCardId = result.FloorCard.ObjectId;
            host.inspectedCardRenderedRevision = result.Revision;
            if (!host.CardInspectPanel.TryBuildCardInspectModel(host.inspectedCardId, out CardInspectModel model))
            {
                host.activeFloorRevealActivity = null;
                host.inspectedCardId = TabletopObjectId.Empty;
                host.inspectedCardRenderedRevision = -1;
                return;
            }

            host.runtimeUi.ShowCardInspect(model, host.CardInspectPanel.CloseCardInspect);
        }

        // G2a: the face-up Ability or Friend tile under the active Player's pawn, if it can still be taken.
        internal bool TryGetActivePawnPrizeTile(out TrapFloorFloorCardState prizeTile)
        {
            prizeTile = null;
            if (host.trapFloorTemplate == null
                || host.matchState == null
                || host.trapFloorTurnState == null
                || host.trapFloorCollapseState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || !TryGetTrapFloorPlayerSetup(
                    host.trapFloorTurnState.ActivePlayerId,
                    out TrapFloorPlayerSetupDefinition player)
                || !TryReadPawnTile(player.PawnId, out TrapFloorCoordinate tile)
                || !host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId floorCardId)
                || WasPrizeLeft(host.trapFloorTurnState.ActivePlayerId, floorCardId)
                || !host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out TrapFloorFloorCardState floorCard)
                || !floorCard.IsRevealed
                || host.trapFloorCollapseState.IsCollapsed(floorCardId)
                || !TrapFloorTakePrizeUseCase.IsPrize(floorCard.Content)
                || IsSurvivalEndgame()) // MODE-2: Survival's endgame turns prizes off
            {
                return false;
            }

            prizeTile = floorCard;
            return true;
        }

        // Owner, 2026-10-21: a prize the player left when their turn ended is not offered to them again while they
        // stay on it ("you are safe there and walk off next turn"); the next player to land there may take it.
        // Presentation-only memory: one entry per player, dropped once they stand anywhere else.
        private struct PrizeLeft
        {
            public TabletopObjectId FloorCardId;
            public int Round;
        }

        private readonly Dictionary<PlayerId, PrizeLeft> prizesLeft = new Dictionary<PlayerId, PrizeLeft>(4);
        private TrapFloorTurnState prizesLeftTurnState;

        private void RememberPrizeLeft(PlayerId player)
        {
            if (TryGetActivePawnPrizeTile(out TrapFloorFloorCardState prize))
            {
                prizesLeft[player] = new PrizeLeft
                {
                    FloorCardId = prize.ObjectId,
                    Round = host.trapFloorTurnState.CurrentRound,
                };
            }
        }

        // True while the player still stands on the prize they left in an earlier round (an Undo back into that
        // round offers it again).
        private bool WasPrizeLeft(PlayerId player, TabletopObjectId floorCardId)
        {
            if (!ReferenceEquals(prizesLeftTurnState, host.trapFloorTurnState))
            {
                prizesLeft.Clear();
                prizesLeftTurnState = host.trapFloorTurnState;
            }

            if (!prizesLeft.TryGetValue(player, out PrizeLeft left)) return false;
            if (left.FloorCardId != floorCardId)
            {
                prizesLeft.Remove(player); // they walked off; landing there again later is a new visit
                return false;
            }

            return left.Round < host.trapFloorTurnState.CurrentRound;
        }

        internal static string TakePrizeLabel(TrapFloorFloorCardState prizeTile)
        {
            InputCostData cost = TrapFloorTakePrizeUseCase.CostOf(prizeTile.Content);
            return cost.IsEmpty
                ? $"Take {prizeTile.Content.DisplayName}"
                : $"Take {prizeTile.Content.DisplayName} ({InputCostNotation.Format(cost)})";
        }

        // Take Ability / Take Friend (doc 18 §15.4). A free prize is taken at once; a cost opens the Hand picker
        // and then the usual Console payment, confirmed from the turn menu.
        internal void BeginTakeFloorPrize()
        {
            host.ContextMenus.CloseContextMenu();
            // UX-HOST-CHIP (2026-11-06): online, only the computer that plays the turn seat takes its prize; say so
            // instead of doing nothing (the chip is greyed out there; the floor card's "Take it" ends here too).
            if (host.trapFloorTurnState != null
                && !host.IsPlayerOnThisComputer(host.trapFloorTurnState.ActivePlayerId))
            {
                host.ShowMessage($"It is {FormatPlayerName(host.trapFloorTurnState.ActivePlayerId)}'s turn: only their computer can take this.");
                return;
            }

            if (IsPaymentBlocking())
            {
                host.ShowMessage("Finish or cancel the current payment first.");
                return;
            }

            if (!TryGetActivePawnPrizeTile(out TrapFloorFloorCardState prizeTile)
                || prizeTile.Content.AuthoredCard == null)
            {
                host.ShowMessage("Stand on a face-up Ability or Friend to take it.");
                return;
            }

            InputCostData cost = TrapFloorTakePrizeUseCase.CostOf(prizeTile.Content);
            if (cost.IsEmpty)
            {
                CompleteTakeFloorPrize(prizeTile.ObjectId, Array.Empty<TabletopObjectId>());
                RefreshTrapFloorStatusUi();
                return;
            }

            string cardDefinitionStableId = prizeTile.Content.AuthoredCard.StableId;
            if (!TryBuildPurchasePaymentOptions(
                    cardDefinitionStableId,
                    out CardDefinitionData prizeDefinition,
                    out List<PurchasePaymentCardOption> options,
                    out string missing))
            {
                host.ShowMessage($"{prizeTile.Content.DisplayName} cannot be taken: its cost could not be read.");
                return;
            }

            host.pendingPurchaseDefinitionStableId = cardDefinitionStableId;
            pendingPurchaseSource = PendingPurchaseSource.Table;
            List<FocusedCardOptionModel> cards =
                new List<FocusedCardOptionModel>(options.Count);
            for (int i = 0; i < options.Count; i++)
            {
                PurchasePaymentCardOption option = options[i];
                cards.Add(new FocusedCardOptionModel(
                    option.CardId,
                    option.DisplayName,
                    option.Input.HasValue ? option.Input.Value.ToString() : "Not eligible",
                    option.Artwork,
                    option.Eligible));
            }

            string costText = InputCostNotation.Format(prizeDefinition.InputCost);
            ShowSelectionFor(host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty, new FocusedCardSelectionModel(
                $"TAKE {prizeDefinition.DisplayName.ToUpperInvariant()} — HAND",
                $"Choose {costText} from your Hand.",
                string.IsNullOrEmpty(missing)
                    ? "Pick the cards that pay the cost."
                    : $"Missing: {missing}",
                "Confirm Cards",
                cards,
                prizeDefinition.InputCost.CardCount,
                IsPurchasePaymentReady,
                ConfirmFocusedPurchasePayment,
                CancelFocusedPurchaseSelection)
            {
                // Owner, 2026-12-26: taking a card from the floor uses the same panel as buying one.
                Purchase = new FocusedCardSelectionModel.PurchaseSummary
                {
                    Name = prizeDefinition.DisplayName,
                    Cost = costText,
                    Requirements = prizeDefinition.InputCost,
                    Artwork = Guid.TryParse(prizeDefinition.StableId, out Guid prizeGuid)
                        && host.TryGetAuthoredCardDefinition(new ObjectDefinitionId(prizeGuid), out CardDefinition prizeAuthored)
                        ? host.FrontArt(prizeAuthored) : null,
                    Verb = "take"
                }
            });
        }

        // P7 (s158) UNDO-KEY: a prize taken, its payment and the rules' return to the starting tile are one Undo step.
        internal void CompleteTakeFloorPrize(
            TabletopObjectId floorCardId,
            IReadOnlyList<TabletopObjectId> paymentCardIds)
        {
            bool batch = !host.undoBatchActive;
            if (batch) host.SessionService.BeginUndoBatch();
            try { CompleteTakeFloorPrizeOnce(floorCardId, paymentCardIds); }
            finally { if (batch) host.SessionService.EndUndoBatch(); }
        }

        private void CompleteTakeFloorPrizeOnce(
            TabletopObjectId floorCardId,
            IReadOnlyList<TabletopObjectId> paymentCardIds)
        {
            if (host.trapFloorTakePrizeUseCase == null
                || host.trapFloorTurnState == null
                || !TryGetTrapFloorPlayerSetup(
                    host.trapFloorTurnState.ActivePlayerId,
                    out TrapFloorPlayerSetupDefinition taker)
                || !host.matchState.Pawns.TryGetValue(taker.PawnId, out PawnState takerPawn))
            {
                host.ShowMessage("Taking prizes is unavailable.");
                return;
            }

            TrapFloorTakePrizeCommand take = new TrapFloorTakePrizeCommand(
                host.CreateCommandContext(host.trapFloorTurnState.ActivePlayerId),
                floorCardId,
                TabletopObjectId.New(),
                paymentCardIds,
                PawnTablePosition(takerPawn));
            TrapFloorTakePrizeResult submitted = host.TableAuthority.Submit<TrapFloorTakePrizeCommand, TrapFloorTakePrizeResult>(take);
            // R4 (doc 78): on a joined computer the host takes it; the rest (this screen's payment window, the step back
            // of its own pawn, the messages) runs when it comes back.
            if (WaitForHost(take.Context.Id, back => AfterPrizeTaken((TrapFloorTakePrizeResult)back))) return;
            AfterPrizeTaken(submitted);

            void AfterPrizeTaken(TrapFloorTakePrizeResult result)
            {
            if (!result.Succeeded)
            {
                host.ShowMessage($"Could not take it: {TakeErrorText(result.Error)}");
                return;
            }

            if (host.pendingControllerPurchaseState != null && host.pendingControllerPurchaseState.IsActive)
            {
                host.pendingControllerPurchaseState.Clear();
            }

            host.pendingPurchaseDefinitionStableId = string.Empty;
            ReplaceCurrentUndoStateForPurchaseAssistance();

            string prizeName = result.FloorCard.Content.DisplayName;
            ShowPaymentReturned();
            // PRIZE-2 (owner, 2026-10-22): the tile stays under the pawn, face up, until the taker moves off it; then it
            // comes to their hand (CollectTakenPrizesOffPawns).
            if (host.waitingLandingFloorCardId == floorCardId)
            {
                host.waitingLandingFloorCardId = TabletopObjectId.Empty;
                host.waitingLandingActor = PlayerId.Empty;
            }

            if (host.Registry.TryGetCardView(floorCardId, out CardView takenView) && takenView.HoldsFaceDown)
            {
                RevealFloorCardView(takenView);
            }

            host.RefreshCardContentVisibility();
            host.GameplayLog($"{FormatPlayerName(host.trapFloorTurnState.ActivePlayerId)} took {prizeName}.");
            host.FeedbackLine( // always shown
                $"{FormatPlayerName(host.trapFloorTurnState.ActivePlayerId)} took {prizeName}. "
                    + "It goes by their Console when the pawn moves off.",
                FeedbackSeverity.Info);
            ReturnPawnToMoveOrigin(host.trapFloorTurnState.ActivePlayerId, floorCardId); // rules v1.151126: one step back, prize in hand
            } // AfterPrizeTaken
        }

        // TABLE-1: the Controller Cards that paid went back into the Controller deck: lay out the deck and the
        // active player's Console slots again.
        internal void ShowPaymentReturned()
        {
            if (host.trapFloorTurnState != null) ShowPaymentReturned(BuyerId); // rules v1.151126: the turn player, or the Buy Phase buyer
        }

        // CONSOLE-2: also run on the computers that replay another player's purchase (OnPrizeTaken, OnShopCardBought).
        internal void ShowPaymentReturned(PlayerId payer)
        {
            if (payer.IsEmpty || !TryGetTrapFloorPlayerSetup(payer, out TrapFloorPlayerSetupDefinition player))
            {
                return;
            }

            host.ViewSync.SyncContainer(player.ControllerDeckId);
            for (int i = 0; i < player.SideSlotContainerIds.Count; i++)
            {
                host.ViewSync.SyncContainer(player.SideSlotContainerIds[i]);
            }

            host.RefreshAcceptedCardFaces();
            host.RefreshCardContentVisibility();
        }

        // R2: a card the Shop or a prize hands out gets its view, named after the card, in the pile or hand it went to.
        internal void PresentGrantedCard(TabletopObjectId cardId, string name, ContainerId destinationContainerId)
        {
            if (host.Registry.TryGetCardView(cardId, out _)
                || !host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card))
            {
                return;
            }

            host.labelsByCardId[cardId] = name;
            CardView view = host.Spawner.CreateCardView(card, name, out TabletopSelectionVisual selectionVisual);
            host.Registry.cardViews.Add(view);
            host.Registry.cardSelectionVisuals.Add(selectionVisual);
            host.physicalAuthority?.Register(view);
            host.RefreshContainerCardViewSources();
            host.ViewSync.SyncContainer(destinationContainerId);
            host.RefreshSelectionPresenterAfterRuntimeProjection();
        }

        // Owner, 2026-10-21 (team game): exits are taken by landing. The Secret Exit wins the floor for the turn
        // player whose pawn lands on it holding a Key they claimed. The Grand Exit wins it once every player still in
        // stands on it and the team has the mode's Keys. Event-time only (after a pawn move).
        private void TryTakeExitsAfterMove(TabletopObjectId activeLandedFloorCardId)
        {
            if (!MakesRuleSteps) return; // R4 (doc 78): exits and stuck players are rule steps: the host makes them
            if (host.trapFloorObjectiveState == null
                || host.trapFloorObjectiveUseCase == null
                || host.trapFloorTurnState == null
                || host.trapFloorObjectiveState.IsWon
                || host.trapFloorTurnState.IsCurrentFloorFailed)
            {
                return;
            }

            PlayerId active = host.trapFloorTurnState.ActivePlayerId;
            TryTakeExitsForMode(activeLandedFloorCardId, active); // owner, 2026-11-04: every mode escapes one by one
            EliminateStuckPlayers();
        }

        // EXIT-2 (owner, 2026-10-22: "both landed on grand exit but no popup for win"; the Grand Exit needs every player
        // still in on it): landing on the Grand Exit before that says who is still missing and how many Keys the team
        // has, so a wait is never silent. Event-time only.
        private void ExplainGrandExitWait(TabletopObjectId landedFloorCardId)
        {
            if (landedFloorCardId.IsEmpty || !IsOpenExit(landedFloorCardId, out bool isGrand) || !isGrand) return;
            StringBuilder missing = new StringBuilder();
            int onIt = 0;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition setup = host.trapFloorTemplate.Players[i];
                if (!host.matchState.Seats.TryGetValue(setup.SeatId, out var seat)
                    || seat.OccupantPlayerId.IsEmpty
                    || !IsTurnParticipant(seat.OccupantPlayerId)
                    || host.trapFloorTurnState.GetPlayerState(seat.OccupantPlayerId)
                        == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound)
                {
                    continue;
                }

                if (TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate tile)
                    && host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId floorCardId)
                    && floorCardId == landedFloorCardId)
                {
                    onIt++;
                    continue;
                }

                if (missing.Length > 0) missing.Append(", ");
                missing.Append(FormatPlayerName(seat.OccupantPlayerId));
            }

            string keys = $"Keys {host.trapFloorObjectiveState.CollectedKeyCount} / {host.trapFloorObjectiveState.RequiredKeyCount}";
            host.FeedbackLine(
                missing.Length > 0
                    ? $"GRAND EXIT — {onIt} here. Every player still in must stand here to win the floor: waiting for {missing}. {keys}."
                    : $"GRAND EXIT — everyone still in is here. {keys}.",
                FeedbackSeverity.Warning);
        }

        // A revealed exit tile still in play (not collapsed).
        private bool IsOpenExit(TabletopObjectId floorCardId, out bool isGrandExit)
        {
            isGrandExit = false;
            if (!host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out TrapFloorFloorCardState floorCard)
                || !floorCard.IsRevealed
                || floorCard.Content.Category != TrapFloorFloorContentCategory.SecretExit
                || (host.trapFloorCollapseState != null && host.trapFloorCollapseState.IsCollapsed(floorCardId)))
            {
                return false;
            }

            isGrandExit = TrapFloorObjectiveUseCase.IsGrandExit(floorCard.Content);
            return true;
        }

        // True when every seated player who is not knocked out has their pawn on the same revealed Grand Exit.
        private bool TryGetGrandExitWithEveryoneOn(out TabletopObjectId grandExitId, out PlayerId anyoneOn)
        {
            grandExitId = TabletopObjectId.Empty;
            anyoneOn = PlayerId.Empty;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition setup = host.trapFloorTemplate.Players[i];
                if (!host.matchState.Seats.TryGetValue(setup.SeatId, out var seat)
                    || seat.OccupantPlayerId.IsEmpty
                    || !IsTurnParticipant(seat.OccupantPlayerId)
                    || host.trapFloorTurnState.GetPlayerState(seat.OccupantPlayerId)
                        == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound)
                {
                    continue;
                }

                if (!TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate tile)
                    || !host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId floorCardId)
                    || (!grandExitId.IsEmpty && floorCardId != grandExitId))
                {
                    return false;
                }

                grandExitId = floorCardId;
                anyoneOn = seat.OccupantPlayerId;
            }

            return !grandExitId.IsEmpty && IsOpenExit(grandExitId, out bool isGrand) && isGrand;
        }

        private bool IsTurnParticipant(PlayerId playerId)
        {
            IReadOnlyList<PlayerId> order = host.trapFloorTurnState.PlayerOrder;
            for (int i = 0; i < order.Count; i++)
            {
                if (order[i] == playerId) return true;
            }

            return false;
        }

        // G2a: remembers the tile under every pawn, so only a real move onto a new tile flips it.
        internal void SyncLandingPawnTiles()
        {
            landingPawnTiles.Clear();
            host.landingCheckPending = false;
            if (host.trapFloorTemplate == null || host.matchState == null) return;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TabletopObjectId pawnId = host.trapFloorTemplate.Players[i].PawnId;
                landingPawnTiles[pawnId] = TryReadPawnTile(pawnId, out TrapFloorCoordinate tile)
                    ? tile
                    : (TrapFloorCoordinate?)null;
            }

            // After Undo, Redo or a seat switch: a landed tile already triggered but still under a pawn keeps
            // waiting to turn over; its new view is held face down again. A tile Undo turned back is no longer waiting.
            TabletopObjectId waitingId = host.waitingLandingFloorCardId;
            host.waitingLandingFloorCardId = TabletopObjectId.Empty;
            host.waitingLandingActor = PlayerId.Empty;
            if (!waitingId.IsEmpty
                && host.trapFloorTurnState != null
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && host.landedFloorCards.Contains(waitingId)
                && host.trapFloorTemplate.TryGetFloorCardState(host.matchState, waitingId, out TrapFloorFloorCardState waitingCard)
                && waitingCard.IsRevealed
                && (host.trapFloorCollapseState == null || !host.trapFloorCollapseState.IsCollapsed(waitingId))
                && IsAnyPawnOnFloorCard(waitingId))
            {
                host.waitingLandingFloorCardId = waitingId;
                host.waitingLandingActor = host.trapFloorTurnState.ActivePlayerId;
                if (host.Registry.TryGetCardView(waitingId, out CardView waitingView)) waitingView.SetHoldFaceDown(true);
            }
        }

        // A landed tile still under a pawn shows face down on its (re)bound view until it turns over.
        internal void HoldWaitingLandingTileView()
        {
            if (!host.waitingLandingFloorCardId.IsEmpty && host.Registry.TryGetCardView(host.waitingLandingFloorCardId, out CardView view))
            {
                view.SetHoldFaceDown(true);
            }
        }

        internal void RevealFloorCardView(CardView floorCardView)
        {
            floorCardView.SetHoldFaceDown(false);
            floorCardView.ApplyAcceptedState();
            host.BeginCardFlipTurn(floorCardView); // the same turn-over as any card flip
        }

        internal bool IsAnyPawnOnFloorCard(TabletopObjectId floorCardId)
        {
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                if (TryReadPawnTile(host.trapFloorTemplate.Players[i].PawnId, out TrapFloorCoordinate tile)
                    && host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId id)
                    && id == floorCardId)
                {
                    return true;
                }
            }

            return false;
        }

        // Physical part of a landing (owner, 2026-10-15): the tile, already triggered when the pawn landed, turns
        // over on the table once no pawn is on it. At the end of a turn a pawn still on it hops up while it turns
        // (the automatic flip).
        internal void RevealWaitingLandingTile(bool turnEnds)
        {
            if (host.waitingLandingFloorCardId.IsEmpty || host.trapFloorTemplate == null || host.matchState == null)
            {
                return;
            }

            TabletopObjectId floorCardId = host.waitingLandingFloorCardId;
            if (!turnEnds && IsAnyPawnOnFloorCard(floorCardId)) return;
            host.waitingLandingFloorCardId = TabletopObjectId.Empty;
            host.waitingLandingActor = PlayerId.Empty;
            if (!host.Registry.TryGetCardView(floorCardId, out CardView floorCardView) || !floorCardView.HoldsFaceDown) return;
            if (turnEnds) HopPawnsOffFloorCard(floorCardId);
            RevealFloorCardView(floorCardView);
        }

        // Trigger part of a landing: the reveal runs at once for the player who landed (the "YOU LANDED ON" popup,
        // effects and messages), while the tile on the table stays face down until the pawn is off it.
        internal void TriggerLandedTile(TabletopObjectId floorCardId, PlayerId actor)
        {
            if (host.trapFloorRevealFloorUseCase == null) return;
            // R4 (doc 78): a landing's reveal is a rule step: the host makes it for a joined computer's pawn too (its own
            // landing check sees the pawn rest there). That player's screen gets the tile, the "you landed on" popup
            // and its offers when the reveal arrives (OnFloorRevealed), as R2/R3 did for a Trap's forced move.
            if (!MakesRuleSteps && !landingKeptByTable) return;
            TrapFloorRevealFloorResult result = host.TableAuthority.Submit<TrapFloorRevealFloorCommand, TrapFloorRevealFloorResult>(
                new TrapFloorRevealFloorCommand(
                    host.CreateCommandContext(actor),
                    floorCardId,
                    TrapFloorSearchKind.Landing,
                    Array.Empty<TabletopObjectId>()));
            if (!result.Succeeded && SentToHost)
            {
                keptLandingAskedOfHost = floorCardId; // R4: Keep move on a joined computer: its popup opens when it comes back
                return;
            }

            if (!result.Succeeded)
            {
                if (host.PlaysOnThisScreen(actor)) host.ShowMessage($"Landing flip rejected: {result.Error}.");
                else Debug.Log($"[Crane] The landing reveal made for a joined player was refused ({result.Error}).");
                return;
            }

            // R2/R3: the host turns a tile over for a joined computer's player too (the landing of a Trap's forced move):
            // the tile turns on this table, but the "you landed on" popup, its offers and its messages belong to that
            // player's own screen (OnFloorRevealed there shows them when this reveal arrives).
            bool mine = host.PlaysOnThisScreen(actor);
            // KEYS-2 / PRIZE-3: this landing's popup comes from the reveal. R4: also noted on the host for a joined
            // player's landing, so the landing check that follows does not take the tile just turned as one found face up.
            keyRevealedThisLanding = floorCardId;
            bool waits = IsAnyPawnOnFloorCard(floorCardId);
            // P8A (owner, 2026-11-12): an automatic landing reveal (Full and Reminders; Free reveals by hand and never
            // comes here) turns the tile over the moment the pawn lands (the pawn hops while it turns), and only then
            // shows what it is: the popup, the message and the coloured ring follow the turn-over.
            if (waits && PlayAssist.Level != PlayAssistLevel.Free)
            {
                HopPawnsOffFloorCard(floorCardId);
                waits = false;
            }

            if (host.Registry.TryGetCardView(floorCardId, out CardView floorCardView))
            {
                if (waits) floorCardView.SetHoldFaceDown(true); // the card is revealed; the tile turns later
                else RevealFloorCardView(floorCardView);
            }

            if (waits)
            {
                host.waitingLandingFloorCardId = floorCardId;
                host.waitingLandingActor = actor;
            }

            host.RefreshCardContentVisibility();
            host.selectionPresenter?.Refresh();
            if (!mine)
            {
                RefreshTrapFloorStatusUi();
                host.StartCoroutine(EnsureRevealShownSoon(floorCardId)); // P8A: the screen shows what the table says
                return;
            }

            host.activeFloorRevealActivity = result.RevealedActivity;
            RefreshTrapFloorStatusUi();
            if (waits) AnnounceLanding(result, floorCardId, true);
            else host.StartCoroutine(AnnounceLandingAfterTurnOver(result, floorCardId));
        }

        private const float LandingTurnOverSeconds = 0.45f;

        // The notification after the tile has turned (owner, 2026-11-12: flip, then the popup and its effect). The
        // reveal itself is already the table's (accepted above), so nothing waits in the rules; only the showing does.
        private System.Collections.IEnumerator AnnounceLandingAfterTurnOver(TrapFloorRevealFloorResult result, TabletopObjectId floorCardId)
        {
            int round = host.trapFloorTurnState != null ? host.trapFloorTurnState.CurrentRound : -1;
            PlayerId active = host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty;
            yield return new WaitForSecondsRealtime(LandingTurnOverSeconds);
            EnsureRevealShown(floorCardId);
            if (host.trapFloorTurnState == null || host.trapFloorTurnState.CurrentRound != round || host.trapFloorTurnState.ActivePlayerId != active)
                yield break; // the turn has moved on meanwhile (Undo, End Turn): its popup is no longer this turn's
            AnnounceLanding(result, floorCardId, false);
        }

        private void AnnounceLanding(TrapFloorRevealFloorResult result, TabletopObjectId floorCardId, bool waits)
        {
            host.ReactToRevealedTile(floorCardId, result.FloorCard.Content.Category.ToString()); // doc 57: a ring in its colour
            ShowFocusedSearchReveal(result);
            RefreshTrapFloorStatusUi();
            host.ShowMessage(
                $"{FormatPlayerShortName(result.RevealedActivity.ActorPlayerId)} landed on "
                + $"{result.FloorCard.Content.DisplayName}."
                + (waits ? " The tile turns over when the pawn moves off it, or when the turn ends." : string.Empty));
        }

        /// <summary>
        /// P8A (owner, 2026-11-12: "the Crane flipped on the guest but not on the moving host's screen"): the table says
        /// the tile is face up; this screen must show it so. Checked after the turn-over on every computer that turns a
        /// tile (the landing one and the ones replaying it). A view still showing the back is turned over again; one
        /// bound to an older copy of the card's state is bound to the table's own first. One [Reveal] warning says which.
        /// </summary>
        internal void EnsureRevealShown(TabletopObjectId floorCardId)
        {
            if (host.matchState == null || !host.matchState.Cards.TryGetValue(floorCardId, out CardInstanceState state)
                || state.Face != CardFace.FaceUp
                || !host.Registry.TryGetCardView(floorCardId, out CardView view) || view == null || !view.IsBound
                || view.HoldsFaceDown || !view.IsFacePresentationConfigured
                || view.DisplayedFace == CardFace.FaceUp)
            {
                return;
            }

            bool stale = !ReferenceEquals(view.CardState, state);
            Debug.LogWarning($"[Reveal] A revealed floor tile still showed its back on this screen ({(stale ? "its view held an older copy of the card" : "its face was not applied")}); turned over now.");
            if (stale) view.Bind(state, host.coordinateConverter);
            RevealFloorCardView(view);
        }

        internal System.Collections.IEnumerator EnsureRevealShownSoon(TabletopObjectId floorCardId)
        {
            yield return new WaitForSecondsRealtime(LandingTurnOverSeconds + 0.15f);
            EnsureRevealShown(floorCardId);
        }

        // The pawn on a tile turning at the end of a turn lifts and lands again in place (Presentation only).
        internal void HopPawnsOffFloorCard(TabletopObjectId floorCardId)
        {
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TabletopObjectId pawnId = host.trapFloorTemplate.Players[i].PawnId;
                if (!TryReadPawnTile(pawnId, out TrapFloorCoordinate tile)
                    || !host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId id)
                    || id != floorCardId)
                {
                    continue;
                }

                for (int v = 0; v < host.Registry.pawnViews.Count; v++)
                {
                    PawnView pawnView = host.Registry.pawnViews[v];
                    if (pawnView == null || !pawnView.IsBound || pawnView.ObjectId != pawnId) continue;
                    Transform hopVisual = pawnView.transform.Find("VisualRoot");
                    StartPawnHop(
                        pawnView,
                        hopVisual,
                        hopVisual != null ? hopVisual.position : pawnView.transform.position,
                        host.presentationTransitions.Capture(pawnView.transform));
                    break;
                }
            }
        }

        internal bool IsHiddenUsableTile(TrapFloorCoordinate tile)
        {
            return host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId floorCardId)
                && host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out TrapFloorFloorCardState floorCard)
                && !floorCard.IsRevealed
                && (host.trapFloorCollapseState == null || !host.trapFloorCollapseState.IsCollapsed(floorCardId));
        }

        // Owner, 2026-11-14: each pawn starts beside the board, one cell outside its seat's starting corner along that
        // corner's row (TrapFloorTemplateFactory.CreateWaitingPose), and enters onto the corner (1 step). Where that spot
        // is on this table, measured from the grid like every tile.
        internal bool TryGetWaitingSpot(TrapFloorPlayerSetupDefinition setup, out TableCoordinate spot)
        {
            spot = default;
            if (setup == null || host.trapFloorTemplate == null || host.matchState == null
                || !host.trapFloorTemplate.TryGetCellPosition(host.matchState, setup.StartingCorner, out TableCoordinate corner))
            {
                return false;
            }

            double pitch = host.trapFloorTemplate.Grid.ColumnPitch;
            spot = new TableCoordinate(corner.X + (setup.StartingCorner.X <= 1 ? -pitch : pitch), corner.Y);
            return true;
        }

        // The player's pawn stands (or is held) over its waiting spot beside the board.
        internal bool IsPawnWaiting(TrapFloorPlayerSetupDefinition setup)
        {
            if (setup == null || host.matchState == null || !host.matchState.Pawns.TryGetValue(setup.PawnId, out PawnState pawn)
                || !pawn.BaseState.ContainerId.IsEmpty || !TryGetWaitingSpot(setup, out TableCoordinate spot))
            {
                return false;
            }

            TableCoordinate at = PawnTablePosition(pawn);
            return Math.Abs(at.X - spot.X) <= host.trapFloorTemplate.Grid.CellWidth * 0.5d
                && Math.Abs(at.Y - spot.Y) <= host.trapFloorTemplate.Grid.CellHeight * 0.5d;
        }

        // The active player's pawn waits beside the board: the corner it enters by.
        internal bool TryGetActiveWaitingEntry(out TrapFloorCoordinate entry)
        {
            entry = default;
            if (host.trapFloorTurnState == null
                || !TryGetTrapFloorPlayerSetup(host.trapFloorTurnState.ActivePlayerId, out TrapFloorPlayerSetupDefinition setup)
                || !IsPawnWaiting(setup))
            {
                return false;
            }

            entry = setup.StartingCorner;
            return true;
        }

        internal bool TryReadPawnTile(TabletopObjectId pawnId, out TrapFloorCoordinate tile)
        {
            tile = default;
            return host.matchState != null
                && host.trapFloorTemplate != null
                && host.matchState.Pawns.TryGetValue(pawnId, out PawnState pawn)
                && host.trapFloorTemplate.TryGetFloorCoordinateAt(host.matchState, PawnTablePosition(pawn), out tile);
        }

        // Where a pawn stands on the table. A dragged pawn keeps its position in its physics state (world space);
        // its pose only holds the position it was placed at, so the physics state wins when there is one.
        internal TableCoordinate PawnTablePosition(PawnState pawn)
        {
            PhysicalObjectState physical = pawn.BaseState.PhysicalState;
            if (physical != null && host.coordinateConverter != null)
            {
                return host.coordinateConverter.ToTableCoordinate(
                    new Vector3(physical.Position.X, physical.Position.Y, physical.Position.Z));
            }

            return pawn.BaseState.Pose.Position;
        }

        // Flip on landing (doc 18 §15.2): when the active Player's pawn has moved onto a new face-down tile, that
        // tile flips for free through the reveal use case. The flip amends the move's Undo step.
        internal void CompletePendingLandingFlip()
        {
            if (!host.landingCheckPending || host.undoTransactionInProgress) return;
            // R4 (doc 78, "one writer for rules"): on the host, the landing of a joined computer's turn player is checked
            // here too, and what follows from it by the rules (the tile turning over, an exit taken, a fall, a prize
            // coming off the floor) is made here in that player's name, like a seat played on this computer. What is for
            // that player's own eyes (popups, offers) is shown on their screen.
            PlayerId turnPlayer = host.trapFloorTurnState != null
                && !host.trapFloorTurnState.IsCurrentFloorFailed
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                    ? host.trapFloorTurnState.ActivePlayerId
                    : PlayerId.Empty;
            if (host.IsOnlineTable && host.IsRulesAuthority && !turnPlayer.IsEmpty && !host.IsPlayerOnThisComputer(turnPlayer))
            {
                host.RunAsRulesAuthorityFor(turnPlayer, landingCheckStep ??= CompletePendingLandingFlipHere);
                return;
            }

            CompletePendingLandingFlipHere();
        }

        private Action landingCheckStep;

        private void CompletePendingLandingFlipHere()
        {
            if (!host.landingCheckPending || host.undoTransactionInProgress) return;
            host.landingCheckPending = false;
            activePawnLeftGrid = false;
            try
            {
                RunLandingCheck(out TabletopObjectId activeLandedFloorCardId, out bool anyPawnMoved);
                AfterLandingCheck(activeLandedFloorCardId, anyPawnMoved);
            }
            finally
            {
                landingMoveMadeHere = false;
            }
        }

        private void AfterLandingCheck(TabletopObjectId activeLandedFloorCardId, bool anyPawnMoved)
        {
            // B05 (playtest: "gameplay may continue after a terminal condition"): once the floor is won or lost, moving
            // pawns triggers nothing more (the positions above are still recorded).
            if (IsFloorEnded()) return;
            // Owner decision C (2026-11-05): Free never eliminates, takes exits or ends the floor by itself.
            if (activePawnLeftGrid && !PlayAssist.IsFree) KnockOutIfOffTheFloor(); // FIX-3
            if (!anyPawnMoved)
            {
                // R4 (doc 78): a pawn that left the board (an out player's pawn set beside their Console) may have stood
                // on a taken prize. Its owner's computer used to collect that prize right after moving the pawn; on a
                // shared table that rule step is the host's, so the host looks here.
                if (host.IsOnlineTable && host.IsRulesAuthority) CollectTakenPrizesOffPawns();
                return;
            }
            if (host.trapFloorTurnState != null
                && !host.trapFloorTurnState.IsCurrentFloorFailed
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn
                && !floorTurnCollapseDone
                && !PlayAssist.IsFree // owner, 2026-11-05 (decision 3): no game reminders in Free
                && Time.frameCount - lastTurnAdvanceFrame > 5) // a Trap's own move at End Turn is not a turn taken
            {
                // ROUND-1 (owner, 2026-10-22: "if someone tries to take a turn, notify all players and ask that player to
                // undo; no forcing"): nothing is blocked.
                host.FeedbackLine(
                    "The round is over: roll the two floor dice to collapse a tile first. Press Undo to take that move back.",
                    FeedbackSeverity.Warning);
            }

            CollectTakenPrizesOffPawns(); // PRIZE-2
            if (!PlayAssist.IsFree) OfferRevealedKeyOnLanding(activeLandedFloorCardId); // KEYS-2; Free offers nothing
            if (!PlayAssist.IsFree) TryTakeExitsAfterMove(activeLandedFloorCardId); // decision C: exits and stuck players
        }

        private void RunLandingCheck(out TabletopObjectId activeLandedFloorCardId, out bool anyPawnMoved)
        {
            activeLandedFloorCardId = TabletopObjectId.Empty;
            anyPawnMoved = false;
            if (host.trapFloorTemplate == null
                || host.matchState == null
                || host.trapFloorTurnState == null
                || host.trapFloorRevealFloorUseCase == null
                || host.trapFloorCollapseState == null)
            {
                return;
            }

            TabletopObjectId activePawnId = TabletopObjectId.Empty;
            if (!host.trapFloorTurnState.IsCurrentFloorFailed
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && TryGetTrapFloorPlayerSetup(host.trapFloorTurnState.ActivePlayerId, out TrapFloorPlayerSetupDefinition player))
            {
                activePawnId = player.PawnId;
            }

            TrapFloorCoordinate? landedTile = null;
            TrapFloorCoordinate? landedFrom = null;
            bool otherPawnOnHiddenTile = false;
            bool otherPawnMoved = false;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TabletopObjectId pawnId = host.trapFloorTemplate.Players[i].PawnId;
                TrapFloorCoordinate? tile = TryReadPawnTile(pawnId, out TrapFloorCoordinate readTile)
                    ? readTile
                    : (TrapFloorCoordinate?)null;
                bool known = landingPawnTiles.TryGetValue(pawnId, out TrapFloorCoordinate? previous);
                if (pawnId == activePawnId && known && previous.HasValue && !tile.HasValue) activePawnLeftGrid = true; // FIX-3
                if (known && tile.HasValue && !Nullable.Equals(previous, tile))
                {
                    if (pawnId == activePawnId)
                    {
                        landedTile = tile;
                        landedFrom = previous;
                    }
                    else
                    {
                        otherPawnMoved = true;
                        if (!activePawnId.IsEmpty && IsHiddenUsableTile(tile.Value)) otherPawnOnHiddenTile = true;
                    }
                }

                landingPawnTiles[pawnId] = tile;
            }

            anyPawnMoved = landedTile.HasValue || otherPawnMoved;

            // Owner, 2026-10-15 (H3): a landing the rules do not allow is a rule check, hints on or off. It does
            // not flip its tile; a warning says why and points at the Undo button; the turn menu offers Keep move.
            string moveProblem = null;
            if (landedTile.HasValue)
            {
                // R4 (doc 78): the host follows a joined player's pawn for the rule steps only. That player's own move
                // count (and the step back after a pickup, which does not count) is kept on their computer, which says
                // what looks off there; in Full the host has already checked the move before taking it (HostAllowsPawnMove).
                string guidedProblem = CheckGuidedMove(landedTile.Value);
                moveProblem = guidedProblem
                    ?? (host.PlaysOnThisScreen(host.trapFloorTurnState.ActivePlayerId)
                        ? CheckActivePawnMove(landedFrom, landedTile.Value)
                        : null);
                NoteStepBack(landedFrom, landedTile.Value); // rules v1.151126: where a pickup here steps back to
                if (moveProblem != null && guidedProblem == null && !MakesRuleSteps)
                {
                    // R4 fix 6: a joined computer. The host does not judge this player's own move count, took the move
                    // and makes its landing (the tile turns from the host's reveal). So this screen only says what looks
                    // off: no Keep move entry in the turn menu and no reveal asked from here (the host would refuse a
                    // tile it has turned). Reminders keeps its whisper below; Full says it in a line of its own.
                    tooFarStateIndex = -1;
                    if (!PlayAssist.IsQuiet)
                    {
                        host.FeedbackLine(
                            $"That move looks off: {moveProblem} The host's table decides; the host can Undo it.",
                            FeedbackSeverity.Warning);
                        moveProblem = null;
                    }
                }

                if (moveProblem != null && PlayAssist.IsQuiet)
                {
                    // Doc 57 (Assist FREE / REMINDERS): the referee only whispers; the move stands and the tile flips.
                    // Free says nothing (owner, 2026-11-05).
                    if (!PlayAssist.IsFree) host.Whisper($"that move looks off: {moveProblem}");
                    moveProblem = null;
                }

                if (moveProblem != null)
                {
                    host.FeedbackLine(
                        $"Move not allowed: {moveProblem} The tile does not flip. Press the Undo button to take the "
                        + "move back, or choose Keep move in the turn menu if the table agrees.",
                        FeedbackSeverity.Warning);
                    RefreshTrapFloorStatusUi();
                }

                host.RulesCardPanel.RaiseHint(
                    HintTriggers.PawnMoved,
                    host.PlaysOnThisScreen(host.trapFloorTurnState.ActivePlayerId) ? "own" : "other"); // R4: the host follows joined pawns too
                if (moveProblem == null
                    && host.trapFloorTemplate.TryGetFloorCardId(landedTile.Value, out TabletopObjectId landedId))
                {
                    activeLandedFloorCardId = landedId; // an allowed landing can take an exit
                }
            }
            else if (otherPawnMoved)
            {
                host.RulesCardPanel.RaiseHint(HintTriggers.PawnMoved, "other");
            }

            // The tile waiting from an earlier landing turns once no pawn stands on it.
            if (!host.waitingLandingFloorCardId.IsEmpty)
            {
                RevealWaitingLandingTile(false);
            }

            if (!landedTile.HasValue && otherPawnOnHiddenTile)
            {
                // UX-1 hint: moving another player's pawn never flips; say whose pawn does.
                string colour = host.TryGetSeatIndex(host.trapFloorTurnState.ActivePlayerId, out int seatIndex)
                    ? $" ({PlayerColorName(seatIndex).ToLowerInvariant()})"
                    : string.Empty;
                if (landingMoveMadeHere) // R4: said on the screen the pawn was moved on (the host checks every move now)
                    host.ShowMessage(
                        $"It's {FormatPlayerName(host.trapFloorTurnState.ActivePlayerId)}'s turn{colour}. "
                        + "Only their pawn flips tiles.");
                return;
            }

            if (!landedTile.HasValue
                || !host.trapFloorTemplate.TryGetFloorCardId(landedTile.Value, out TabletopObjectId floorCardId)
                || !host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out TrapFloorFloorCardState floorCard)
                || floorCard.IsRevealed
                || host.trapFloorCollapseState.IsCollapsed(floorCardId))
            {
                return;
            }

            if (moveProblem != null)
            {
                notAllowedLandingFloorCardId = floorCardId; // flips only if the table keeps the move
                RefreshTrapFloorStatusUi();
                return;
            }

            // Owner, 2026-11-05: in the default mode (Free) the table does nothing by itself; the player flips the
            // tile (F or the menu's Flip). B05: nothing flips once the floor has ended.
            if (PlayAssist.IsFree || IsFloorEnded()) return;

            // The landing triggers now (popup and effects); the tile on the table turns once the pawn is off it
            // (aside or ahead), or when the turn ends.
            host.landedFloorCards.Add(floorCardId);
            TriggerLandedTile(floorCardId, host.trapFloorTurnState.ActivePlayerId);
        }

        // FIX-3 (owner, 2026-10-22: on a smaller floor "the row and column removed… stepping there = fall"): the turn
        // player's pawn put down where the floor was removed (up to as many cells past the edge as the floors have shrunk)
        // falls and is out for this floor. Further away (beside the board, at a Console) nothing happens. Event-time only.
        private bool activePawnLeftGrid;

        private void KnockOutIfOffTheFloor()
        {
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            if (template == null
                || template.FloorIndex <= 0
                || host.trapFloorTurnState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || host.trapFloorTurnService == null)
            {
                return;
            }

            if (!MakesRuleSteps) return; // R4 (doc 78): a fall is a rule step: the host makes it
            PlayerId active = host.trapFloorTurnState.ActivePlayerId;
            if (host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsPlayerEscaped(active)) return;
            if (!TryGetTrapFloorPlayerSetup(active, out TrapFloorPlayerSetupDefinition player)
                || !host.matchState.Pawns.TryGetValue(player.PawnId, out PawnState pawn)
                || !template.TryGetCellPosition(host.matchState, new TrapFloorCoordinate(1, 1), out TableCoordinate firstCell))
            {
                return;
            }

            TableCoordinate position = PawnTablePosition(pawn);
            int x = 1 + (int)Math.Round((position.X - firstCell.X) / template.Grid.ColumnPitch);
            int y = 1 + (int)Math.Round((position.Y - firstCell.Y) / template.Grid.RowPitch);
            int removed = BoardRemovedSpaces; // each floor is one row and one column smaller (FLOORDECK-1: down to the smallest)
            bool onRemovedEdge = x >= 1 - removed && y >= 1 - removed
                && x <= template.GridColumns + removed && y <= template.GridRows + removed
                && (x < 1 || y < 1 || x > template.GridColumns || y > template.GridRows);
            if (!onRemovedEdge) return;

            host.SessionService.BeginUndoBatch();
            try
            {
                SubmitElimination(active, TrapFloorEliminationReason.Fell, active); // AUTH-EFFECTS: off the floor on every table
            }
            finally
            {
                host.SessionService.EndUndoBatch();
            }

            RefreshTrapFloorStatusUi();
            host.FeedbackLine(
                $"{FormatPlayerName(active).ToUpperInvariant()} stepped off the floor where it was removed and fell: "
                    + "ELIMINATED for this floor. Press Undo to take the move back.",
                FeedbackSeverity.Loss);
            if (host.trapFloorTurnState.IsCurrentFloorFailed) ShowFloorEnded(FloorFailedCountsAsWin());
            else TryTakeExitsAfterMove(TabletopObjectId.Empty);
        }

        internal bool IsAssistedTrapFloorConsoleSlot(ContainerId slotContainerId)
        {
            if (host.trapFloorTemplate == null || slotContainerId.IsEmpty)
            {
                return false;
            }

            if (host.trapFloorTurnState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn)
            {
                return false;
            }

            TrapFloorPlayerSetupDefinition player = GetAssistedTrapFloorPlayerSetup();
            if (player.MainSlotContainerId == slotContainerId)
            {
                return true;
            }

            for (int i = 0; i < player.SideSlotContainerIds.Count; i++)
            {
                if (player.SideSlotContainerIds[i] == slotContainerId)
                {
                    return true;
                }
            }

            return false;
        }

        internal bool IsAssistedControllerDeck(ContainerId containerId)
        {
            if (host.trapFloorTemplate == null || containerId.IsEmpty)
            {
                return false;
            }

            if (host.trapFloorTurnState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn)
            {
                return false;
            }

            TrapFloorPlayerSetupDefinition player = GetAssistedTrapFloorPlayerSetup();
            return player.ControllerDeckId == containerId
                && host.matchState.Containers.TryGetValue(containerId, out ContainerState container)
                && container.Kind == ContainerKind.Deck
                && (container.OwnerSeatId.IsEmpty || container.OwnerSeatId == player.SeatId) // TABLE-1: shared deck
                && host.matchState.Seats.TryGetValue(player.SeatId, out SeatState seat)
                && seat.OccupantPlayerId == host.trapFloorTurnState.ActivePlayerId;
        }

        // The game's cards as played on this computer (doc 27 L2-1): the active pack's and your own card changes and
        // new cards applied to the built-in cards. Problems are skipped with a console warning, never stopping play.
        internal GameContent BuildTrapFloorContent(bool useChosenDeck)
        {
            host.EnsureContentArt();
            // MP-2: in an online room every computer deals from the game's own cards (yours are not shared yet).
            bool stock = host.UseStockContent;
            GameContent content = new GameContent(host.trapFloorGameDefinition,
                stock ? new PlayerCardsFile() : host.contentArt.LoadPlayerCards(),
                stock ? new PlayerDecksFile() : host.contentArt.LoadPlayerDecks(),
                useChosenDeck && !stock ? host.GameSelectPanel.ChosenDeckIdOf(Game) : null);
            for (int i = 0; i < content.Warnings.Count; i++)
            {
                Debug.LogWarning($"[Your cards] {content.Warnings[i]}", host);
            }

            if (content.ChangedCount > 0 || content.NewCards.Count > 0)
            {
                Debug.Log(
                    $"[Your cards] {host.trapFloorGameDefinition.DisplayName}: {content.ChangedCount} changed, {content.NewCards.Count} new"
                    + (content.PlayDeckName.Length > 0 ? $", playing with your deck '{content.PlayDeckName}'." : "."),
                    host);
            }

            return content;
        }

        internal void HandleTrapFloorConsoleCardInteractionAccepted(
            IConsoleCardInteraction interaction,
            ConsoleCardBehavior behavior)
        {
            HandlePendingPurchaseConsoleInteraction(interaction);

            // Owner, 2026-11-12: a drawn Ability nobody has bought is never used as an Ability. Put into the turn player's
            // own Console it is chosen for buying (Free's way; the existing payment asks for its price).
            if (interaction is ConsoleCardInserted drawn
                && TrapFloorTemplateFactory.IsAbilityDeckCardId(drawn.CardInstanceId)
                && host.matchState != null
                && host.matchState.Cards.TryGetValue(drawn.CardInstanceId, out CardInstanceState drawnCard)
                && drawnCard.BaseState.OwnerPlayerId.IsEmpty)
            {
                if (host.HasOnline && host.Online.IsPrivateHost && host.Online.IsPlayerOnAnotherComputer(drawn.ActorPlayerId)) return;
                if (!BeginPurchaseOfInsertedCard(drawn.CardInstanceId, drawn.ActorPlayerId))
                    host.ShowMessage("That Ability is not bought yet: it can be used once its buyer owns it.");
                return;
            }

            if (!(interaction is ConsoleCardInserted insertion)
                || host.trapFloorAbilityResolutionService == null
                || !host.TryGetAuthoredCardDefinition(
                    interaction.CardDefinitionId,
                    out CardDefinition definition))
            {
                return;
            }

            // Owner's test, 23 Dec evening ("I put the Insurance into the slot, no popup"): the Insurance card is not one
            // that activates on insert, so its USE popup never came. It is offered like the others (IsHeldAbility).
            TrapFloorAbilityEffect effect =
                TrapFloorAbilityResolutionService.ResolveEffect(definition.EffectMetadata);
            if (!IsHeldAbility(definition, effect))
            {
                return;
            }

            // Owner, 2026-10-20: putting an Ability into the Console no longer uses it behind the scenes. The player
            // is asked (what it would do now, its cost, Use / Not now); a card the player already chose to use (from a
            // prompt, after paying) is used at once when it lands.
            if (insertion.CardInstanceId == abilityUseOnInsertCardId)
            {
                abilityUseOnInsertCardId = TabletopObjectId.Empty;
                ActivateAbility(insertion, definition, effect);
                return;
            }

            OfferAbilityOnInsert(insertion, definition);
        }

        // Uses an Ability for real (the player chose it, and paid when it has a cost): the trap it answers is marked,
        // Dodge and Rush light their tiles, and the result is said.
        private void ActivateAbility(
            ConsoleCardInserted insertion,
            CardDefinition definition,
            TrapFloorAbilityEffect effect,
            TabletopObjectId[] tiles = null,
            TabletopObjectId[] rearmChoices = null)
        {
            // Step 5: Arm and Disarm and Safe Search act on tiles the player picks first.
            if (NeedsTilePick(effect) && tiles == null)
            {
                BeginTilePick(insertion, definition, effect);
                return;
            }

            // Friends (owner, 2026-12-20): The Bargain asks which collapsed tile comes back; Call-A-Friend asks who and which
            // cards. The answer comes back here through ActivateFriendWithChoice.
            if (effect == TrapFloorAbilityEffect.Bargain && tiles == null)
            {
                AskBargainTile(insertion, definition);
                return;
            }

            if (effect == TrapFloorAbilityEffect.CallAFriend && tiles == null)
            {
                AskCallAFriendPlayer(insertion, definition);
                return;
            }

            SubmitAbilityUse(insertion, definition, effect, tiles, rearmChoices, PlayerId.Empty, null);
        }

        // The use itself (after any picks): one command; every table works the result out for itself.
        private void SubmitAbilityUse(
            ConsoleCardInserted insertion,
            CardDefinition definition,
            TrapFloorAbilityEffect effect,
            TabletopObjectId[] tiles,
            TabletopObjectId[] rearmChoices,
            PlayerId targetPlayer,
            TabletopObjectId[] giveCards)
        {

            IConsoleCardInteraction interaction = insertion;
            // Step 5: a Lasso is used by its holder, a teammate of the turn player.
            PlayerId user = effect == TrapFloorAbilityEffect.Lasso && !insertion.ConsoleOwnerPlayerId.IsEmpty
                ? insertion.ConsoleOwnerPlayerId
                : insertion.ActorPlayerId;
            // Rules v1.151126: Reminders reminds about "a move or an Action; no Reaction after an Action" (Full refuses).
            string turnReminder = AssistRules.Warns(AssistRule.PawnMoveRules)
                ? MoveOrActionProblem(insertion.CardInstanceId, user)
                : null;
            // AUTH-EFFECTS: the card in the slot is used through a command; every table (the host's first) reads the card
            // and the waiting Trap from its own state.
            TrapFloorUseAbilityCommand use = new TrapFloorUseAbilityCommand(
                host.CreateCommandContext(user),
                insertion.CardInstanceId,
                insertion.SlotContainerId,
                tiles,
                rearmChoices,
                targetPlayer,
                giveCards);
            TrapFloorAbilityActivationResult submitted = host.TableAuthority.Submit<TrapFloorUseAbilityCommand, TrapFloorAbilityActivationResult>(use);
            // R4 (doc 78): on a joined computer the host uses the card; what this screen shows and says, and the used
            // card going to the discard pile, run when the use comes back.
            if (WaitForHost(use.Context.Id, back => AfterAbilityUse((TrapFloorAbilityActivationResult)back))) return;
            AfterAbilityUse(submitted);

            void AfterAbilityUse(TrapFloorAbilityActivationResult result)
            {
            if (!result.Succeeded)
            {
                // Owner, 2026-12-19: a refused use says why (most of these texts were hidden as plain messages).
                host.FeedbackLine(TrapFloorAbilityRejectionMessage(effect, result.Error), FeedbackSeverity.Warning);
                return;
            }

            if (!host.undoBatchActive && host.undoTrackedMatch == host.matchState && host.undoHistory.CurrentStateIndex >= 0)
            {
                // The accepted transfer already owns this transaction. Replace its After snapshot
                // with the Trap Floor interpretation instead of creating a second history entry.
                host.undoHistory.ReplaceCurrentState(host.SessionService.CaptureUndoSnapshot());
                host.SessionService.RefreshUndoUi();
            }

            host.ContextMenus.CloseContextMenu();
            host.CardInspectPanel.CloseCardInspect();
            if (turnReminder != null) host.FeedbackLine($"Reminder: {turnReminder}", FeedbackSeverity.Warning);
            // TABLE-1 / R4 (owner, 2026-11-12): in Full the used card goes on the Ability discard pile by itself (the use
            // command has recorded it as used, so it is never used twice). Reminders says so; Free leaves it to the player.
            if (PlayAssist.Level == PlayAssistLevel.Full) QueueUsedAbilityDiscard(insertion.CardInstanceId);
            else if (PlayAssist.Level == PlayAssistLevel.Reminders)
                host.FeedbackLine("Reminder: that Ability is used now: put it on the ABILITY DISCARD pile.", FeedbackSeverity.Info);
            RefreshTrapFloorStatusUi();
            if (effect == TrapFloorAbilityEffect.Dodge)
            {
                RefreshMovementAssistancePresentation();
                host.FeedbackLine("DODGE — move to a lit tile next to you.", FeedbackSeverity.Info); // TRAP-1: always shown
            }
            else if (effect == TrapFloorAbilityEffect.Rush)
            {
                RefreshMovementAssistancePresentation();
                host.FeedbackLine("RUN — move 3 tiles in a straight line, to a lit tile.", FeedbackSeverity.Info); // TRAP-1: always shown
            }
            else if (effect == TrapFloorAbilityEffect.Jump)
            {
                RefreshMovementAssistancePresentation();
                host.FeedbackLine("JUMP — jump over the hole to a lit tile.", FeedbackSeverity.Info); // always shown
            }
            else if (TrapFloorAbilityResolutionService.IsFriendEffect(effect))
            {
                ShowFriendResult(user, effect, result.Tiles, targetPlayer, true);
            }
            else if (effect == TrapFloorAbilityEffect.Lasso)
            {
                RefreshMovementAssistancePresentation();
                host.FeedbackLine(
                    $"LASSO — {FormatPlayerShortName(user)} pulls {FormatPlayerShortName(result.Trap.AffectedPlayerId)}: "
                    + $"{result.Trap.Content.DisplayName} does not apply. Move that pawn to the lit tile.",
                    FeedbackSeverity.Info);
            }
            else if (NeedsTilePick(effect))
            {
                ShowAbilityTileChanges(result.Tiles);
                RefreshMovementAssistancePresentation();
                RefreshNeutralizedTrapPresentation();
                ShowPickLine(TileChangesText(user, effect, result.Tiles));
            }
            else if (effect == TrapFloorAbilityEffect.Check)
            {
                RefreshNeutralizedTrapPresentation();
                host.ShowMessage(
                    $"{FormatPlayerShortName(interaction.ActorPlayerId)} checked "
                    + $"{result.Trap.Content.DisplayName} — Trap neutralized");
            }
            else
            {
                string action = effect == TrapFloorAbilityEffect.Disarm
                    ? "used Disarm on"
                    : "used Shield against";
                host.ShowMessage(
                    $"{FormatPlayerShortName(interaction.ActorPlayerId)} {action} "
                    + result.Trap.Content.DisplayName);
            }
            } // AfterAbilityUse
        }

        internal void HandlePendingPurchaseConsoleInteraction(
            IConsoleCardInteraction interaction)
        {
            if (interaction == null
                || host.pendingControllerPurchaseState == null
                || !host.pendingControllerPurchaseState.IsActive
                || !TryGetTrapFloorPlayerSetup(
                    host.pendingControllerPurchaseState.PlayerId,
                    out TrapFloorPlayerSetupDefinition player))
            {
                return;
            }

            // BUY-1 (owner, 2026-10-21: "I am unable to buy an ability"): on one screen whoever moves the cards does
            // it for the payer (the screen seat need not be the turn player's), and any card giving the same input as
            // a chosen one pays too. The cards must still go into the payer's own Console.
            PlayerId payer = host.pendingControllerPurchaseState.PlayerId;
            bool inserted = interaction is ConsoleCardInserted;
            if (inserted && interaction.ConsoleOwnerPlayerId == payer && IsPayerItemSlot(player, interaction.SlotContainerId))
            {
                TryUseMatchingPaymentCard(interaction.CardInstanceId);
            }

            bool changed = inserted
                ? host.pendingControllerPurchaseState.RecordConsoleInsertion(
                    payer,
                    interaction.ConsoleOwnerPlayerId,
                    interaction.SlotContainerId,
                    interaction.CardInstanceId,
                    player.SideSlotContainerIds)
                : interaction is ConsoleCardRemoved
                    && host.pendingControllerPurchaseState.RecordConsoleRemoval(
                        interaction.ActorPlayerId,
                        interaction.ConsoleOwnerPlayerId,
                        interaction.SlotContainerId,
                        interaction.CardInstanceId,
                        player.SideSlotContainerIds);
            if (!changed)
            {
                // A card put into the payer's Console that cannot pay this cost: say so (a warning, always shown).
                if (inserted
                    && interaction.ConsoleOwnerPlayerId == payer
                    && IsPayerItemSlot(player, interaction.SlotContainerId)
                    && !host.pendingControllerPurchaseState.IsInserted(interaction.CardInstanceId))
                {
                    host.ShowMessage(
                        $"That card cannot pay for {FindPurchaseDisplayName(host.pendingControllerPurchaseState.PurchasedCardDefinitionStableId)}: "
                        + "put in the highlighted cards from the Hand (or cards with the same buttons).");
                }

                return;
            }

            ReplaceCurrentUndoStateForPurchaseAssistance();
            RefreshTrapFloorStatusUi();
            string abilityName = FindPurchaseDisplayName(
                host.pendingControllerPurchaseState.PurchasedCardDefinitionStableId).ToUpperInvariant();
            host.ShowMessage(host.pendingControllerPurchaseState.IsPaymentComplete
                ? "PAYMENT READY — Confirm Purchase"
                : $"BUY {abilityName} — Place the selected Cards in your Console");
        }

        // BUY-1: a slot of the payer's Console that payment cards go into (every slot but Main).
        private static bool IsPayerItemSlot(TrapFloorPlayerSetupDefinition player, ContainerId slotContainerId)
        {
            for (int i = 0; i < player.SideSlotContainerIds.Count; i++)
            {
                if (player.SideSlotContainerIds[i] == slotContainerId) return true;
            }

            return false;
        }

        // BUY-1: a card put into the payer's Console that is not one of the chosen cards takes the place of a chosen
        // card giving the same input that is not in the Console yet. Event-time only.
        private void TryUseMatchingPaymentCard(TabletopObjectId cardId)
        {
            PendingControllerPurchaseState purchase = host.pendingControllerPurchaseState;
            IReadOnlyList<TabletopObjectId> chosen = purchase.SelectedCardIds;
            if (cardId.IsEmpty || purchase.IsInserted(cardId)) return;
            for (int i = 0; i < chosen.Count; i++)
            {
                if (chosen[i] == cardId) return; // already one of the chosen cards
            }

            if (host.trapFloorTemplate == null
                || !ControllerInputCardCatalog.TryCreate(host.trapFloorTemplate.GameDefinition, out ControllerInputCardCatalog catalog)
                || !TryGetControllerInput(catalog, cardId, out ControllerInput input))
            {
                return;
            }

            for (int i = 0; i < chosen.Count; i++)
            {
                if (purchase.IsInserted(chosen[i])
                    || !TryGetControllerInput(catalog, chosen[i], out ControllerInput chosenInput)
                    || chosenInput != input)
                {
                    continue;
                }

                purchase.ReplaceSelected(chosen[i], cardId);
                return;
            }
        }

        private bool TryGetControllerInput(ControllerInputCardCatalog catalog, TabletopObjectId cardId, out ControllerInput input)
        {
            input = default;
            return host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card)
                && catalog.TryGetInput(card.BaseState.DefinitionId, out input);
        }

        internal static string TrapFloorAbilityRejectionMessage(
            TrapFloorAbilityEffect effect,
            TrapFloorAbilityActivationError error)
        {
            switch (error)
            {
                case TrapFloorAbilityActivationError.NoUnresolvedTrap:
                    return effect == TrapFloorAbilityEffect.Check
                        ? "Check unavailable — no unresolved Trap."
                        : $"{effect} has no revealed unresolved Trap for the active Player.";
                case TrapFloorAbilityActivationError.NoPendingTrapConsequence:
                    return "Shield has no pending assisted Trap consequence for the active Player.";
                case TrapFloorAbilityActivationError.AbilityAlreadyUsed:
                    return $"This {effect} Card has already activated.";
                case TrapFloorAbilityActivationError.ActorIsNotActivePlayer:
                    return $"{effect} assistance activates only for the active Player.";
                case TrapFloorAbilityActivationError.PawnFloorUnavailable:
                    return "Your pawn must stand on a floor tile to use this."; // QA F12: no internal names
                case TrapFloorAbilityActivationError.NoValidDodgeDestination:
                    return "Dodge unavailable — no adjacent Floor.";
                case TrapFloorAbilityActivationError.NoValidRushDestination:
                    return effect == TrapFloorAbilityEffect.BuddyBoots
                        ? "Buddy Boots — no other player stands on a tile you can go to."
                        : "Run unavailable — no straight line of 3 tiles without a hole.";
                case TrapFloorAbilityActivationError.NothingToDraw:
                    return "Mystery Box — the Console Card deck is empty.";
                case TrapFloorAbilityActivationError.NoJumpDestination:
                    return "Jump unavailable — no hole next to you with a tile to land on behind it.";
                case TrapFloorAbilityActivationError.NoTargetChosen:
                    return effect == TrapFloorAbilityEffect.CallAFriend
                        ? "Call-A-Friend — pick another player and 1 to 3 of your Console Cards."
                        : effect == TrapFloorAbilityEffect.Bargain
                            ? "The Bargain — pick a tile that collapsed."
                            : $"{effect} — that tile cannot be picked.";
                case TrapFloorAbilityActivationError.LassoNotAllowed:
                    return "Lasso — only a teammate who played no Action Ability this round can pull the turn player.";
                case TrapFloorAbilityActivationError.UsedOnlyWhenFalling:
                    return "Insurance is used by itself when you would fall.";
                case TrapFloorAbilityActivationError.ActionAfterMove:
                    return "A turn is a move or one Action: you have moved, or used an Action, this turn.";
                case TrapFloorAbilityActivationError.ReactionAfterAction:
                    return "No Reaction after an Action: a Reaction goes only with a move.";
                default:
                    return $"{effect} assistance could not resolve ({error}).";
            }
        }

        internal void RefreshMovementAssistancePresentation()
        {
            if (host.abilityTargetPresenter == null) return;
            if (RefreshTilePickPresentation()) return; // step 5: the tiles a pick may choose stay lit
            IReadOnlyList<TabletopObjectId> targetFloorCardIds =
                host.trapFloorAbilityResolutionState?.ActiveRushAssistance?.TargetFloorCardIds
                ?? host.trapFloorAbilityResolutionState?.ActiveDodgeAssistance?.TargetFloorCardIds;
            if (targetFloorCardIds == null)
            {
                host.abilityTargetPresenter.ClearCurrent();
                return;
            }

            host.abilityTargetPresenter.Show(targetFloorCardIds);
        }

        internal void RefreshNeutralizedTrapPresentation()
        {
            if (host.abilityTargetPresenter == null) return;
            List<TabletopObjectId> neutralizedFloorCardIds = new List<TabletopObjectId>();
            if (host.trapFloorAbilityResolutionState != null)
            {
                for (int i = 0; i < host.trapFloorAbilityResolutionState.TrapRecords.Count; i++)
                {
                    TrapFloorTrapResolutionRecord trap =
                        host.trapFloorAbilityResolutionState.TrapRecords[i];
                    if (trap.Disposition == TrapFloorTrapResolutionDisposition.Neutralized
                        && !host.trapFloorAbilityResolutionState.IsRearmed(trap.FloorCardId)) // rearmed: live again
                        neutralizedFloorCardIds.Add(trap.FloorCardId);
                }

                // Step 5: a disarmed Trap is harmless too.
                foreach (TabletopObjectId disarmed in host.trapFloorAbilityResolutionState.DisarmedFloors)
                {
                    if (!neutralizedFloorCardIds.Contains(disarmed)) neutralizedFloorCardIds.Add(disarmed);
                }
            }
            host.abilityTargetPresenter.ShowNeutralized(neutralizedFloorCardIds);
        }

        internal bool IsTrapFloorTrapNeutralized(TabletopObjectId floorCardId)
        {
            return host.trapFloorAbilityResolutionState != null
                && (host.trapFloorAbilityResolutionState.IsDisarmed(floorCardId) // step 5
                    || (!host.trapFloorAbilityResolutionState.IsRearmed(floorCardId) // rearmed: the old record is history
                    && host.trapFloorAbilityResolutionState.TryGetTrap(
                        floorCardId,
                        out TrapFloorTrapResolutionRecord trap)
                    && trap.Disposition == TrapFloorTrapResolutionDisposition.Neutralized));
        }

        internal bool WasTrapSafelyRevealed(TabletopObjectId floorCardId)
        {
            if (host.trapFloorAbilityResolutionState != null
                && host.trapFloorAbilityResolutionState.TryGetTrap(floorCardId, out _))
                return false;
            if (host.trapFloorActivityFeed == null) return false;
            for (int i = host.trapFloorActivityFeed.Entries.Count - 1; i >= 0; i--)
            {
                TrapFloorActivityEntry entry = host.trapFloorActivityFeed.Entries[i];
                if (entry.FloorCardId == floorCardId
                    && (entry.Kind == TrapFloorActivityKind.SafelyRevealedTrap || entry.Kind == TrapFloorActivityKind.RevealedByHand))
                    return true;
            }
            return false;
        }

        internal bool IsTrapFloorTrapPending(TabletopObjectId floorCardId)
        {
            return host.trapFloorAbilityResolutionState != null
                && host.trapFloorAbilityResolutionState.TryGetTrap(
                    floorCardId,
                    out TrapFloorTrapResolutionRecord trap)
                && trap.IsPending;
        }

        internal bool IsTrapFloorTrapResolved(TabletopObjectId floorCardId)
        {
            return host.trapFloorAbilityResolutionState != null
                && !host.trapFloorAbilityResolutionState.IsRearmed(floorCardId) // rearmed: live again
                && host.trapFloorAbilityResolutionState.TryGetTrap(
                    floorCardId,
                    out TrapFloorTrapResolutionRecord trap)
                && !trap.IsPending;
        }

        // The cost line on inspect text, in card notation (C1). The active game data wins, so a cost set by the
        // rules shows; without a loaded game the card's authored cost is shown.
        internal string FormatInputCost(CardDefinition definition)
        {
            if (definition == null)
            {
                return string.Empty;
            }

            string cost;
            if (host.trapFloorTemplate != null
                && host.trapFloorTemplate.GameDefinition.TryGetCard(definition.StableId, out CardDefinitionData data))
            {
                cost = InputCostNotation.Format(data.InputCost);
            }
            else
            {
                cost = FormatAuthoredInputCost(definition.InputCost);
            }

            return CartridgeText.CostLine(cost);
        }

        internal static string FormatAuthoredInputCost(InputCostDefinition inputCost) => CartridgeText.FormatAuthoredInputCost(inputCost);
        // ---------- from TabletopComposition.TrapFloorHints.cs ----------

        // R4 hints (doc 23 §9), behind the hint helper "trapfloor.reach" since H3: the tiles in reach light while
        // the active player holds their pawn, with a RULE reminder over a tile the rules do not allow. A landing the
        // rules do not allow does not flip its tile; a warning points at the Undo button and the turn menu offers
        // Keep move. Nothing is blocked.
        internal bool reachHintShown;
        internal bool reachHintHeld;
        internal int moveTurnRound = -1;
        internal PlayerId moveTurnPlayer;
        internal TrapFloorCoordinate? moveStartTile;
        // Owner, 2026-11-14: the move began beside the board; moveStartTile is then the entry corner, 1 step in.
        internal bool moveStartFromWaiting;
        // P7 (s157, owner decision 2: "separate the pawn's current coordinate from its remaining movement allowance"):
        // a rule that puts the pawn back on its starting tile (a Key or prize taken) moves the pawn, not the turn's move
        // count. The pawn's tile is now the start, and the move it made this turn (one straight line, doc 18 §15.2) is
        // spent: no approved rule gives a new move from there, so none is invented (nothing is blocked; Undo / Keep move
        // as for every move the rules do not allow).
        internal bool moveSpentByRule;
        internal bool guidedMoveThisTurn;
        internal int tooFarStateIndex = -1;
        internal readonly List<TabletopObjectId> reachTileIds = new List<TabletopObjectId>();
        internal readonly List<Vector3> reachPositions = new List<Vector3>();
        internal static readonly Color ReachMarkerColour = new Color(0.55f, 0.95f, 0.4f, 0.9f);
        internal int[,] reachSteps;
        private int[] reachQueue; // ComputeMoveSteps' search queue, reused
        // H3 (owner, 2026-10-15): the face-down tile of a landing the rules do not allow (it does not flip unless
        // the table keeps the move), and the tile under the held pawn for the RULE reminder while holding.
        internal TabletopObjectId notAllowedLandingFloorCardId;
        internal bool holdStartKnown;
        internal TrapFloorCoordinate holdStart;
        internal bool holdTileKnown;
        internal TrapFloorCoordinate holdTile;

        // ---------- R4 hints: reach and "why" (doc 23 §9), run by the hint helpers below (H3) ----------

        // A move destination from an Ability or a Trap (Rush, Dodge, Spring, Crane) is being shown.
        internal bool IsGuidedMoveShown() =>
            host.trapFloorAbilityResolutionState != null
            && (host.trapFloorAbilityResolutionState.ActiveRushAssistance != null
                || host.trapFloorAbilityResolutionState.ActiveDodgeAssistance != null);

        // Each player turn starts its own move count (the round and the active player name the turn).
        internal void EnsureMoveTurn()
        {
            if (host.trapFloorTurnState == null) return;
            if (moveTurnRound == host.trapFloorTurnState.CurrentRound && moveTurnPlayer == host.trapFloorTurnState.ActivePlayerId) return;
            moveTurnRound = host.trapFloorTurnState.CurrentRound;
            moveTurnPlayer = host.trapFloorTurnState.ActivePlayerId;
            moveStartTile = null;
            moveStartFromWaiting = false;
            moveSpentByRule = false;
            guidedMoveThisTurn = false;
            tooFarStateIndex = -1;
            stepBackTile = null;
            stepBackTurnA = null;
            stepBackTurnB = null;
        }

        internal bool TryGetActivePawnTile(out TabletopObjectId pawnId, out TrapFloorCoordinate tile)
        {
            pawnId = TabletopObjectId.Empty;
            tile = default;
            return host.trapFloorTemplate != null
                && host.trapFloorTurnState != null
                && !host.trapFloorTurnState.IsCurrentFloorFailed
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && TryGetTrapFloorPlayerSetup(host.trapFloorTurnState.ActivePlayerId, out TrapFloorPlayerSetupDefinition player)
                && (pawnId = player.PawnId) != TabletopObjectId.Empty
                && TryReadPawnTile(pawnId, out tile);
        }

        // True while the active player holds their own pawn (dragged or lifted). Polled each frame; no allocation.
        internal bool IsActivePawnHeld() => host.IsTurnPawnHeld(); // CART-1b: the table's seat pawns

        // Any pawn held or dragged (for the hint's console note when it is not the active player's).
        internal bool IsAnyPawnHeld(out TabletopObjectId pawnId) => host.IsAnyPawnHeld(out pawnId);

        // Called once a frame by the reach helper while a rule in play names it.
        internal void UpdateReachHint(bool hintsOn)
        {
            TabletopObjectId heldPawnId = TabletopObjectId.Empty;
            bool anyHeld = host.trapFloorTemplate != null && IsAnyPawnHeld(out heldPawnId);
            bool show = anyHeld
                && hintsOn
                && !IsGuidedMoveShown()
                && IsActivePawnHeld();
            if (anyHeld != reachHintHeld)
            {
                reachHintHeld = anyHeld;
                if (anyHeld && !show) LogReachSkipped(heldPawnId, hintsOn);
            }

            if (show == reachHintShown)
            {
                if (show) UpdateStepsChip(); // CHIP-1
                return;
            }

            reachHintShown = show;
            stepsChipReady = false;
            if (!show)
            {
                host.boardFeedback?.HideReach();
                return;
            }

            EnsureMoveTurn();
            if (guidedMoveThisTurn)
            {
                Debug.Log("[Hints] No reach lights: this turn already used an Ability or Trap move.", host);
                return;
            }

            if (!TryGetActivePawnTile(out _, out TrapFloorCoordinate current))
            {
                if (moveStartTile.HasValue || !TryGetActiveWaitingEntry(out current))
                {
                    Debug.Log("[Hints] No reach lights: the active pawn is not over a floor tile.", host);
                    return;
                }

                moveStartTile = current; // entering from beside the board: counted from the corner, 1 step in
                moveStartFromWaiting = true;
            }

            TrapFloorBlindMovementDirection? onlyDirection = null;
            if (TryGetActiveBlindStatus(out TrapFloorBlindStatusState blind))
            {
                if (!blind.IsDirectionResolved)
                {
                    Debug.Log("[Hints] No reach lights: roll the Blind direction first.", host);
                    return;
                }

                onlyDirection = blind.MovementDirection;
            }

            if (moveSpentByRule)
            {
                Debug.Log("[Hints] No reach lights: this turn's move ended when the pawn stepped back after a pickup.", host);
                return;
            }

            TrapFloorCoordinate start = moveStartTile ?? current;
            int allowance = MoveAllowance(out _);
            stepsChipAllowance = allowance;
            ComputeMoveSteps(start, onlyDirection, StartExtraSteps(start));
            stepsChipReady = true;
            reachTileIds.Clear();
            for (int x = TrapFloorCoordinate.MinimumAxisValue; x <= host.trapFloorTemplate.GridColumns; x++)
            {
                for (int y = TrapFloorCoordinate.MinimumAxisValue; y <= host.trapFloorTemplate.GridRows; y++)
                {
                    int steps = reachSteps[x, y];
                    if (steps <= 0 || steps > allowance) continue;
                    if (host.trapFloorTemplate.TryGetFloorCardId(new TrapFloorCoordinate(x, y), out TabletopObjectId id))
                        reachTileIds.Add(id);
                }
            }

            reachPositions.Clear();
            for (int i = 0; i < reachTileIds.Count; i++)
            {
                if (host.Registry.TryGetCardView(reachTileIds[i], out CardView tileView)) reachPositions.Add(tileView.transform.position);
            }

            if (host.EnsureBoardFeedback()) host.boardFeedback.ShowReach(reachPositions, ReachMarkerColour);
            // REACH-LOG (owner, 2026-11-27: "move highlighter not showing on floor 2 for the guest"): once per pick-up, so the
            // next run shows whether the lights were placed (and how many) or skipped.
            Debug.Log($"[Hints] Reach lights: {reachPositions.Count} tile(s), {allowance} step(s) from "
                + $"{start.X},{start.Y} (round {host.trapFloorTurnState.CurrentRound}).", host);
            UpdateStepsChip();
        }

        // CHIP-1 (board 18, owner 2026-11-02): while the pawn is carried over a tile in reach, a small chip on that
        // tile's near edge says what dropping there costs ("2 STEPS · DROP"). Out of reach: no chip (the RULE
        // reminder says why). The words are made once.
        private static readonly string[] StepsChipWords =
        {
            string.Empty, "1 STEP · DROP", "2 STEPS · DROP", "3 STEPS · DROP", "4 STEPS · DROP", "5 STEPS · DROP",
            "6 STEPS · DROP",
        };

        private int stepsChipAllowance;
        private bool stepsChipReady; // the steps were worked out for this pick-up (not an earlier one)

        private void UpdateStepsChip()
        {
            if (host.boardFeedback == null) return;
            if (!stepsChipReady)
            {
                host.boardFeedback.HideChip(BoardChip.Steps);
                return;
            }

            int steps = -1;
            CardView tileView = null;
            if (reachSteps != null
                && TryGetActivePawnTile(out _, out TrapFloorCoordinate tile)
                && tile.X >= 0 && tile.X < reachSteps.GetLength(0) && tile.Y >= 0 && tile.Y < reachSteps.GetLength(1)
                && host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId tileId)
                && host.Registry.TryGetCardView(tileId, out tileView))
            {
                steps = reachSteps[tile.X, tile.Y];
            }

            if (tileView == null || steps <= 0 || steps >= StepsChipWords.Length || steps > stepsChipAllowance)
            {
                host.boardFeedback.HideChip(BoardChip.Steps);
                return;
            }

            host.boardFeedback.ShowStepsChip(tileView.transform.position, StepsChipWords[steps]);
        }

        // Console note (once per pick-up) for why a held pawn shows no reach.
        internal void LogReachSkipped(TabletopObjectId heldPawnId, bool hintsOn)
        {
            string reason;
            if (!hintsOn) reason = "Hints are off in the Table menu";
            else if (IsGuidedMoveShown()) reason = "an Ability or Trap destination is shown";
            else if (host.trapFloorTurnState == null || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn)
                reason = "it is not a player turn";
            else if (host.trapFloorTurnState.IsCurrentFloorFailed) reason = "this round failed";
            else reason = $"this pawn is not the turn player's ({FormatPlayerName(host.trapFloorTurnState.ActivePlayerId)})";
            Debug.Log($"[Hints] No reach lights: {reason}.", host);
        }

        // The stable ID of the active player's Avatar (the card in their Main slot at setup); empty if unknown.
        internal string ActiveAvatarStableId()
        {
            if (host.trapFloorTurnState == null
                || host.matchState == null
                || !TryGetTrapFloorPlayerSetup(host.trapFloorTurnState.ActivePlayerId, out TrapFloorPlayerSetupDefinition player)
                || !TryGetSeatAvatar(player, out CardInstanceState avatarCard) // D3: the Avatar in the Main slot
                || !host.TryGetAvatarLook(avatarCard.BaseState.DefinitionId, out AvatarDefinition avatar))
            {
                return string.Empty;
            }

            return avatar.StableId;
        }

        // Tiles the active player may move this turn: the rules' "move.tiles" (default 2) or their Avatar's own
        // count (move.tiles.avatar.<id>, the Athlete), plus Overcharged or
        // minus Slow; Stuck allows none. <paramref name="why"/> names the changes, empty when there are none.
        internal int MoveAllowance(out string why)
        {
            int tiles = 2;
            string modeId = host.trapFloorTemplate.ActiveMode.StableId;
            if (host.trapFloorTemplate.GameDefinition.TryGetRuleSetting(RuleSettingKeys.MoveTiles, modeId, out string raw)
                && int.TryParse(raw, out int parsed)
                && parsed >= 0)
            {
                tiles = parsed;
            }

            // An Avatar with its own count (the Athlete) uses it instead.
            string avatarId = ActiveAvatarStableId();
            if (!string.IsNullOrEmpty(avatarId)
                && host.trapFloorTemplate.GameDefinition.TryGetRuleSetting(
                    RuleSettingKeys.MoveTilesAvatarPrefix + avatarId, modeId, out string avatarRaw)
                && int.TryParse(avatarRaw, out int avatarTiles)
                && avatarTiles >= 0)
            {
                tiles = avatarTiles;
            }

            why = string.Empty;
            // Rules v1.151126 (owner, 2026-11-15): a turn is a move or an Action; after an Action there is no move.
            if (host.trapFloorTurnState != null && UsedActionThisTurn(host.trapFloorTurnState.ActivePlayerId))
            {
                why = "ACTION";
                return 0;
            }

            if (TryGetActiveStickyStatus(out _))
            {
                why = "STUCK";
                return 0;
            }

            if (TryGetActiveSlowStatus(out TrapFloorSlowStatusState slow) && slow.MovementModifier != 0)
            {
                why = $"{tiles}, {(slow.MovementModifier > 0 ? "OVERCHARGED" : "SLOW")} {FormatSignedModifier(slow.MovementModifier)}";
                tiles += slow.MovementModifier;
            }

            return Mathf.Max(0, tiles);
        }

        // Fewest single steps from the start to each tile, up, down, left or right, turning allowed (owner, 2026-11-14:
        // "first step horizontal and the next a vertical one; never directly diagonal"), never over a hole or off the
        // grid (-1: not reachable). With a Blind direction only that one straight line counts. Fills reachSteps (and a
        // reused queue); allocates only when the grid size changes.
        internal void ComputeMoveSteps(TrapFloorCoordinate start, TrapFloorBlindMovementDirection? onlyDirection, int extraSteps)
        {
            ComputeMoveSteps(start, onlyDirection);
            if (extraSteps <= 0) return;
            // From beside the board (owner, 2026-11-14): every count is extraSteps more; under BLIND only when the rolled
            // direction points onto the board.
            bool blocked = onlyDirection.HasValue && onlyDirection.Value != TrapFloorHostMoveRules.InwardFrom(start);
            for (int x = 0; x < reachSteps.GetLength(0); x++)
            {
                for (int y = 0; y < reachSteps.GetLength(1); y++)
                {
                    if (reachSteps[x, y] < 0) continue;
                    reachSteps[x, y] = blocked ? -1 : reachSteps[x, y] + extraSteps;
                }
            }

            if (!blocked && !IsWalkableTile(start.X, start.Y)) // a hole at the corner: no way onto the board
            {
                for (int x = 0; x < reachSteps.GetLength(0); x++)
                {
                    for (int y = 0; y < reachSteps.GetLength(1); y++) reachSteps[x, y] = -1;
                }
            }
        }

        // 1 when the move began beside the board and start is its entry corner, else 0.
        internal int StartExtraSteps(TrapFloorCoordinate start) =>
            moveStartFromWaiting && moveStartTile.HasValue && moveStartTile.Value.Equals(start) ? 1 : 0;

        internal void ComputeMoveSteps(TrapFloorCoordinate start, TrapFloorBlindMovementDirection? onlyDirection)
        {
            int columns = host.trapFloorTemplate.GridColumns;
            int rows = host.trapFloorTemplate.GridRows;
            if (reachSteps == null || reachSteps.GetLength(0) != columns + 1 || reachSteps.GetLength(1) != rows + 1)
                reachSteps = new int[columns + 1, rows + 1];
            for (int x = 0; x <= columns; x++)
            {
                for (int y = 0; y <= rows; y++) reachSteps[x, y] = -1;
            }

            if (start.X < 1 || start.Y < 1 || start.X > columns || start.Y > rows) return;
            reachSteps[start.X, start.Y] = 0;
            if (!onlyDirection.HasValue)
            {
                int cells = columns * rows;
                if (reachQueue == null || reachQueue.Length < cells) reachQueue = new int[cells];
                int head = 0, tail = 0;
                reachQueue[tail++] = (start.X - 1) + ((start.Y - 1) * columns);
                while (head < tail)
                {
                    int cell = reachQueue[head++];
                    int cx = (cell % columns) + 1, cy = (cell / columns) + 1;
                    int next = reachSteps[cx, cy] + 1;
                    for (int d = 0; d < 4; d++)
                    {
                        int nx = cx + (d == 0 ? 1 : d == 1 ? -1 : 0);
                        int ny = cy + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        if (!IsWalkableTile(nx, ny) || reachSteps[nx, ny] >= 0) continue;
                        reachSteps[nx, ny] = next;
                        reachQueue[tail++] = (nx - 1) + ((ny - 1) * columns);
                    }
                }

                return;
            }

            for (int d = 0; d < 4; d++)
            {
                TrapFloorBlindMovementDirection direction = (TrapFloorBlindMovementDirection)d;
                if (onlyDirection.HasValue && onlyDirection.Value != direction) continue;
                int dx = direction == TrapFloorBlindMovementDirection.Right ? 1 : direction == TrapFloorBlindMovementDirection.Left ? -1 : 0;
                int dy = direction == TrapFloorBlindMovementDirection.Up ? 1 : direction == TrapFloorBlindMovementDirection.Down ? -1 : 0;
                int x = start.X + dx, y = start.Y + dy, step = 1;
                while (IsWalkableTile(x, y))
                {
                    reachSteps[x, y] = step++;
                    x += dx;
                    y += dy;
                }
            }
        }

        // On the grid and not a hole.
        internal bool IsWalkableTile(int x, int y)
        {
            return x >= TrapFloorCoordinate.MinimumAxisValue
                && y >= TrapFloorCoordinate.MinimumAxisValue
                && x <= host.trapFloorTemplate.GridColumns
                && y <= host.trapFloorTemplate.GridRows
                && host.trapFloorTemplate.TryGetFloorCardId(new TrapFloorCoordinate(x, y), out TabletopObjectId id)
                && (host.trapFloorCollapseState == null || !host.trapFloorCollapseState.IsCollapsed(id));
        }

        // After the active pawn lands on another tile (owner, 2026-10-15, H3): a rule check, not a hint, so it runs
        // with hints off too. The count runs from where the pawn stood when the turn started (moving 2 then 2 is a
        // 4-tile move). Returns why the rules do not allow the move, or null; a move not allowed does not flip its
        // tile; the Undo button takes it back or the turn menu's Keep move keeps it (nothing is blocked).
        // TRAP-1: while an Ability or a Trap shows where to go (Spring, Crane, Dodge, Rush), a landing on a lit tile
        // finishes that move (the lights go out); a landing anywhere else keeps the lights and says why. Null when
        // nothing is shown or the pawn landed on a lit tile. Event-time only.
        internal string CheckGuidedMove(TrapFloorCoordinate to)
        {
            if (!IsGuidedMoveShown()) return null;
            EnsureMoveTurn();
            IReadOnlyList<TabletopObjectId> targets =
                host.trapFloorAbilityResolutionState.ActiveRushAssistance?.TargetFloorCardIds
                ?? host.trapFloorAbilityResolutionState.ActiveDodgeAssistance.TargetFloorCardIds;
            if (host.trapFloorTemplate.TryGetFloorCardId(to, out TabletopObjectId landedId))
            {
                for (int i = 0; i < targets.Count; i++)
                {
                    if (targets[i] != landedId) continue;
                    guidedMoveThisTurn = true; // R4: not a regular move

                    // R2/R3 (doc 78): a Trap's owed move reached by hand is marked done by the computer that holds the
                    // rules. On a joined computer the host sees the pawn rest on the lit tile and ends the guidance
                    // (CompleteRemoteOwedMoveIfReached); an Ability's own lit move (Dodge, Rush) ends here, as before.
                    // R4 (doc 78): the end of any lit move is a rule step: made by the computer that holds the rules (the
                    // host's own landing check sees a joined player's pawn rest on the lit tile).
                    if (host.trapFloorAbilityResolutionService != null
                        && MakesRuleSteps
                        && host.TableAuthority.Submit<TrapFloorClearGuidanceCommand, TrapFloorEffectResult>( // AUTH-EFFECTS
                            new TrapFloorClearGuidanceCommand(host.CreateCommandContext(host.trapFloorTurnState.ActivePlayerId))).Succeeded)
                        host.abilityTargetPresenter?.ClearCurrent();
                    return null;
                }
            }

            notAllowedLandingFloorCardId = TabletopObjectId.Empty;
            tooFarStateIndex = host.undoHistory.CurrentStateIndex;
            return HasPendingLaunchMove(host.trapFloorTurnState.ActivePlayerId)
                ? (PlayAssist.Level == PlayAssistLevel.Full
                    ? "the Trap sends your pawn to the lit tile. Move it there, or End Turn moves it for you."
                    : "the Trap sends your pawn to the lit tile. Move it there.")
                : "the Ability moves your pawn to a lit tile only.";
        }

        internal string CheckActivePawnMove(TrapFloorCoordinate? from, TrapFloorCoordinate to)
        {
            EnsureMoveTurn();
            notAllowedLandingFloorCardId = TabletopObjectId.Empty;
            if (!moveStartTile.HasValue)
            {
                if (!from.HasValue)
                {
                    // Owner, 2026-11-14: a pawn comes onto the floor from its waiting spot beside the board; the
                    // count starts at the entry corner, 1 step in.
                    if (host.trapFloorTurnState == null
                        || !TryGetTrapFloorPlayerSetup(host.trapFloorTurnState.ActivePlayerId, out TrapFloorPlayerSetupDefinition entering))
                        return null; // nothing to count from
                    moveStartTile = entering.StartingCorner;
                    moveStartFromWaiting = true;
                }
                else
                {
                    moveStartTile = from;
                    moveStartFromWaiting = false;
                }
            }

            tooFarStateIndex = -1;
            if (guidedMoveThisTurn) return null;
            // RULE-HOLE (2026-11-06): a hand move onto a collapsed hole is a move the rules do not allow (doc 18:
            // collapsed floor is "permanently unusable"; moves cannot cross holes). Like every other move the rules do
            // not allow, it is reported (Full: a warning with Undo / Keep move; Reminders: a whisper; Free: nothing),
            // never blocked, and it eliminates no one: no approved rule says a walk onto a hole is a fall.
            if (!IsWalkableTile(to.X, to.Y))
            {
                bool inGrid = to.X >= TrapFloorCoordinate.MinimumAxisValue && to.Y >= TrapFloorCoordinate.MinimumAxisValue
                    && to.X <= host.trapFloorTemplate.GridColumns && to.Y <= host.trapFloorTemplate.GridRows;
                if (!inGrid) return null;
                tooFarStateIndex = host.undoHistory.CurrentStateIndex;
                return "That tile is a hole (collapsed floor cannot be stood on).";
            }

            string problem = DescribeMoveProblem(moveStartTile.Value, to);
            if (problem == null) return null;
            tooFarStateIndex = host.undoHistory.CurrentStateIndex;
            return problem;
        }

        // Why the rules do not allow a move from start to a tile this turn, or null. Reuses reachSteps; call it on
        // an event or when the held pawn's tile changes, not every frame.
        internal string DescribeMoveProblem(TrapFloorCoordinate start, TrapFloorCoordinate to)
        {
            if (to.Equals(start) && StartExtraSteps(start) == 0) return null;
            if (moveSpentByRule) return "This turn's move ended when your pawn stepped back after a pickup; the rules give no further move this turn.";
            TrapFloorBlindMovementDirection? onlyDirection = null;
            if (TryGetActiveBlindStatus(out TrapFloorBlindStatusState blind))
            {
                if (!blind.IsDirectionResolved) return "BLIND: roll the Blind direction before moving.";
                onlyDirection = blind.MovementDirection;
            }

            int allowance = MoveAllowance(out string why);
            if (allowance == 0 && why == "STUCK") return "STUCK: this turn you stay where you are.";
            if (allowance == 0 && why == "ACTION") return "A turn is a move or an Action: you used an Action this turn, so no move.";
            if (!IsWalkableTile(to.X, to.Y)) return "That tile is a hole.";
            ComputeMoveSteps(start, onlyDirection, StartExtraSteps(start));
            int steps = reachSteps[to.X, to.Y];
            if (steps < 0)
            {
                return onlyDirection.HasValue
                    ? $"BLIND: this turn you move {onlyDirection.Value.ToString().ToLowerInvariant()} only."
                    : "Holes block every way to that tile (moves go one tile at a time up, down, left or right; never diagonally).";
            }

            return steps > allowance
                ? $"That is {steps} tiles from where the turn started; the rules allow {allowance}"
                    + (string.IsNullOrEmpty(why) ? "." : $" ({why}).")
                : null;
        }

        // While the active player holds their pawn (hints on), the tile under it is checked whenever it changes;
        // over a tile the rules do not allow, a RULE reminder in the hint strip says why. Per frame: a position
        // lookup only; text is made only when the tile changes.
        internal void UpdateHoldReminder(bool hintsOn)
        {
            bool held = hintsOn && host.trapFloorTemplate != null && !IsGuidedMoveShown() && IsActivePawnHeld();
            if (!held)
            {
                holdStartKnown = false;
                holdTileKnown = false;
                if (IsShownHint(HoldHintId)) host.RulesCardPanel.HideShownHint();
                return;
            }

            if (!holdStartKnown)
            {
                EnsureMoveTurn();
                if (guidedMoveThisTurn) return;
                if (!TryGetActivePawnTile(out _, out TrapFloorCoordinate pickedUpFrom))
                {
                    if (moveStartTile.HasValue || !TryGetActiveWaitingEntry(out pickedUpFrom)) return;
                    moveStartTile = pickedUpFrom; // picked up beside the board: counted from the corner, 1 step in
                    moveStartFromWaiting = true;
                }

                holdStart = moveStartTile ?? pickedUpFrom;
                holdStartKnown = true;
                holdTileKnown = false;
            }

            if (!TryGetHeldPawnTile(out TrapFloorCoordinate over))
            {
                holdTileKnown = false;
                if (IsShownHint(HoldHintId)) host.RulesCardPanel.HideShownHint(); // off the board
                return;
            }

            if (holdTileKnown && over.Equals(holdTile)) return;
            holdTile = over;
            holdTileKnown = true;
            string problem = DescribeMoveProblem(holdStart, over);
            if (problem == null)
            {
                if (IsShownHint(HoldHintId)) host.RulesCardPanel.HideShownHint();
                return;
            }

            ShowHelperHint(HelperReminder(HoldHintId, HintTriggers.PawnDragged, "own",
                $"Not allowed here: {problem} Put the pawn on a lit tile.", HoldHintPriority));
        }

        // The tile under the active player's pawn view right now (it moves while held; the match state does not).
        internal bool TryGetHeldPawnTile(out TrapFloorCoordinate tile)
        {
            tile = default;
            if (host.coordinateConverter == null
                || host.matchState == null
                || !TryGetTrapFloorPlayerSetup(host.trapFloorTurnState.ActivePlayerId, out TrapFloorPlayerSetupDefinition player))
            {
                return false;
            }

            for (int i = 0; i < host.Registry.pawnViews.Count; i++)
            {
                PawnView view = host.Registry.pawnViews[i];
                if (view == null || !view.IsBound || view.ObjectId != player.PawnId) continue;
                return host.trapFloorTemplate.TryGetFloorCoordinateAt(
                    host.matchState,
                    host.coordinateConverter.ToTableCoordinate(view.transform.position),
                    out tile);
            }

            return false;
        }

        // Shows a helper's reminder in the hint strip now (not tied to an event). Reminders show with hints on.
        internal void ShowHelperHint(HintEntry hint)
        {
            if (host.runtimeUi == null || host.hintService == null || host.hintService.Level == HintLevel.Off || hint == null) return;
            if (host.shownHint != null
                && host.runtimeUi.IsHintShown
                && host.shownHint.Priority > hint.Priority
                && !string.Equals(host.shownHint.StableId, hint.StableId, StringComparison.Ordinal))
            {
                return;
            }

            if (!host.runtimeUi.ShowHint("RULE", hint.Text, host.RulesCardPanel.DismissShownHint, host.RulesCardPanel.HideShownHint)) return;
            host.shownHint = hint;
        }

        // Keep move: the table agrees to a move the rules do not allow, so its face-down tile flips now.
        internal void KeepNotAllowedMove()
        {
            TabletopObjectId floorCardId = notAllowedLandingFloorCardId;
            notAllowedLandingFloorCardId = TabletopObjectId.Empty;
            tooFarStateIndex = -1;
            if (!floorCardId.IsEmpty
                && host.trapFloorTurnState != null
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && host.trapFloorTemplate.TryGetFloorCardState(host.matchState, floorCardId, out TrapFloorFloorCardState floorCard)
                && !floorCard.IsRevealed
                && (host.trapFloorCollapseState == null || !host.trapFloorCollapseState.IsCollapsed(floorCardId)))
            {
                host.landedFloorCards.Add(floorCardId);
                landingKeptByTable = true; // R4: the player's own choice (a request on a joined computer), not a reaction
                try
                {
                    TriggerLandedTile(floorCardId, host.trapFloorTurnState.ActivePlayerId);
                }
                finally
                {
                    landingKeptByTable = false;
                }
            }

            RefreshTrapFloorStatusUi();
        }

        private bool landingKeptByTable;
        private TabletopObjectId keptLandingAskedOfHost;

        // "Keep move" is offered only while the move is still the latest step in the history.
        internal bool IsTooFarMoveUndoable()
        {
            return tooFarStateIndex >= 0
                && moveTurnRound == host.trapFloorTurnState.CurrentRound
                && moveTurnPlayer == host.trapFloorTurnState.ActivePlayerId
                && host.undoHistory.CurrentStateIndex == tooFarStateIndex;
        }

        // ---------- H3: Trap Floor hint helpers (doc 23 §10) ----------

        internal const string HoldHintId = "helper.trapfloor.reach.hold";
        internal const string PrizeHintId = "helper.trapfloor.prize";
        internal const string TrapsWaitingHintId = "helper.trapfloor.traps-waiting";
        internal const string CollapseHintId = "helper.trapfloor.collapse";

        internal static string CollapseHintText(TrapFloorCollapseRollState roll) =>
            TrapFloorCollapseHint.Text(roll.XAxisResult, roll.YAxisResult);

        /// <summary>
        /// REFUSAL-CORRECTION (s145): after this computer takes the host's table (for example when the host refused a
        /// collapse made here first), a collapse reminder that no longer matches the host's last roll is taken down, so
        /// the screen does not keep announcing a hole the host never made.
        /// </summary>
        internal void RevalidateHintsAfterHostTable()
        {
            if (!IsShownHint(CollapseHintId)) return;
            TrapFloorCollapseRollState roll = host.trapFloorCollapseState?.LastRoll;
            bool keep = TrapFloorCollapseHint.KeepAfterHostTable(
                host.shownHint?.Text, roll != null, roll?.XAxisResult ?? 0, roll?.YAxisResult ?? 0,
                roll != null && host.trapFloorCollapseState.IsCollapsed(roll.FloorCardId));
            if (!keep) host.RulesCardPanel.HideShownHint();
        }
        // The holding reminder outranks every tip; the other reminders let a rule's own tip show first (twice at most).
        internal const int HoldHintPriority = 8;
        internal const int HelperHintPriority = 5;

        // Added once with the hint service; each runs only while a rule in play names it.
        internal void AddTrapFloorHintHelpers()
        {
            host.hintService.AddHelper(new ReachHintHelper(host));
            host.hintService.AddHelper(new PrizeHintHelper(host));
            host.hintService.AddHelper(new TrapsWaitingHintHelper(host));
            host.hintService.AddHelper(new CollapseTargetHintHelper(host));
        }

        internal bool IsShownHint(string stableId) =>
            host.shownHint != null && string.Equals(host.shownHint.StableId, stableId, StringComparison.Ordinal);

        internal static HintEntry HelperReminder(string stableId, string trigger, string context, string text, int priority) =>
            new HintEntry(stableId, trigger, context, text, HintKind.Reminder, priority, 0);

        // Marks the Floorfall collapse target with the board feedback marker (the tile's art is never recoloured).
        internal void ShowFloorfallTarget(TabletopObjectId floorCardId)
        {
            if (host.floorfallTargetPresenter == null || floorCardId.IsEmpty) return;
            if (host.EnsureBoardFeedback() && host.Registry.TryGetCardView(floorCardId, out CardView tileView))
                host.floorfallTargetPresenter.Show(floorCardId, tileView.transform.position, host.boardFeedback);
            else
                host.floorfallTargetPresenter.Clear();
        }
        // ---------- from TabletopComposition.TrapFloorStatus.cs ----------

        // R2c: asks for a redraw at the end of the frame (the status card is no longer rebuilt every frame).
        internal void RefreshTrapFloorStatusUi()
        {
            host.MarkTableUiDirty();
        }

        // R2c: the turn, round, waiting and pending states the status card shows, folded into one number each frame
        // (no garbage), so a change made without an announcement still redraws it.
        internal int StatusUiSignature()
        {
            unchecked
            {
                int hash = 17;
                TrapFloorTurnState turn = host.trapFloorTurnState;
                if (turn != null)
                {
                    hash = (hash * 31) + (int)turn.Phase;
                    hash = (hash * 31) + turn.CurrentRound;
                    hash = (hash * 31) + turn.ActivePlayerId.GetHashCode();
                    hash = (hash * 31) + turn.FloorOperatorPlayerId.GetHashCode();
                    hash = (hash * 31) + (turn.IsCurrentFloorFailed ? 1 : 0);
                }

                if (host.trapFloorObjectiveState != null) hash = (hash * 31) + (host.trapFloorObjectiveState.IsWon ? 1 : 0);
                if (host.trapFloorRoundState != null)
                {
                    hash = (hash * 31) + (int)host.trapFloorRoundState.Phase;
                    hash = (hash * 31) + host.trapFloorRoundState.CurrentRoundNumber;
                    hash = (hash * 31) + host.trapFloorRoundState.AcceptedFloorfallCount;
                    hash = (hash * 31) + (host.trapFloorRoundState.IsScheduleCompleted ? 1 : 0);
                }

                hash = (hash * 31) + (host.floormasterLifecycleState?.PendingCard != null ? 1 : 0);
                hash = (hash * 31) + (host.physicalFloorfallPending ? 1 : 0);
                hash = (hash * 31) + (host.physicalFloorCollapsePending ? 1 : 0);
                hash = (hash * 31) + (host.physicalBlindDirectionPending ? 1 : 0);
                hash = (hash * 31) + (host.pendingPurchaseDefinitionStableId?.Length ?? 0);
                hash = (hash * 31) + host.waitingLandingFloorCardId.GetHashCode();
                hash = (hash * 31) + (host.trapFloorActivityFeed?.Entries.Count ?? 0);
                hash = (hash * 31) + host.localPlayerId.GetHashCode();
                // V5: the player card's In hand and Keys redraw when they change.
                if (turn != null && TryGetTrapFloorPlayerSetup(turn.ActivePlayerId, out TrapFloorPlayerSetupDefinition handOwner))
                {
                    hash = (hash * 31) + ContainerCount(handOwner.HandContainerId);
                }

                if (host.trapFloorObjectiveState != null) hash = (hash * 31) + host.trapFloorObjectiveState.CollectedKeyCount;
                return hash;
            }
        }

        // R2c: builds and shows the status card and turn strip (called by the composition when something changed).
        internal void RenderTrapFloorStatusUi()
        {
            if (host.runtimeUi == null || !host.IsInitialized)
            {
                return;
            }

            // PRIVACY-P6B: a private guest's table holds no turn state of its own (only its package); its status card is
            // the host's public HUD, so the table's own refresh shows that rather than clearing the card.
            if (host.HasOnline && host.Online.IsPrivateGuest)
            {
                host.Online.ShowPrivateGuestHud();
                return;
            }

            if (host.trapFloorObjectiveState != null && host.trapFloorTurnState != null)
            {
                // UX-1: the turn names the player's colour, and the strip's chip shows it.
                PlayerId turnPlayerId = host.trapFloorTurnState.IsCurrentFloorFailed
                    ? PlayerId.Empty
                    : host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                        ? host.trapFloorTurnState.ActivePlayerId
                        : IsBuyPhase ? BuyPhaseCardPlayer() : host.trapFloorTurnState.FloorOperatorPlayerId;
                Color? turnColor = host.TryGetSeatIndex(turnPlayerId, out int turnSeatIndex)
                    ? PlayerSeatColor(turnSeatIndex)
                    : (Color?)null;
                // V5 (owner, 2026-10-24: follow the Figma): "RED'S TURN - 2 MOVES"; the effects are on the player card.
                string phase = EndedFloorPhaseText() ?? (host.trapFloorTurnState.IsCurrentFloorFailed
                    ? "ALL PLAYERS ELIMINATED"
                    : host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                        ? $"{(turnColor.HasValue ? PlayerColorName(turnSeatIndex) : FormatPlayerName(turnPlayerId).ToUpperInvariant())}'S TURN"
                            + TurnMovesText()
                        : IsBuyPhase ? BuyPhaseText() : "FLOOR TURN");
                string turnDetail = CurrentTrapFloorCollapseStatusText();
                if (!host.trapFloorTurnState.IsCurrentFloorFailed
                    && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn)
                {
                    turnDetail += $"\nOperator: {FormatPlayerName(host.trapFloorTurnState.FloorOperatorPlayerId)}";
                }

                // The player list lives on the status card; the one-line turn strip keeps only the Keys.
                turnDetail += $"\n{CurrentTrapFloorPlayerStatesText()}";
                TrapFloorStatusModel turnStatus = new TrapFloorStatusModel(
                    $"ROUND {host.trapFloorTurnState.CurrentRound}", // the floor is on the player card (V5)
                    phase,
                    CurrentTrapFloorObjectiveProgressText(),
                    turnDetail,
                    host.trapFloorTurnState.IsCurrentFloorFailed
                        ? "ALL PLAYERS ELIMINATED"
                        : host.trapFloorObjectiveState.IsWon ? "VICTORY" : string.Empty,
                    host.RulesCardPanel.HintText(TrapFloorTurnGuidanceText()),
                    turnColor,
                    BuildHudPlayers(turnPlayerId),
                    BuildPlayerCard(turnPlayerId));
                host.runtimeUi.ShowTrapFloorStatus(
                    turnStatus,
                    BuildFloorfallStatusModel(),
                    host.AddHandTrayToggleAction(BuildTrapFloorTurnActions()));
                return;
            }

            if (host.trapFloorRoundState == null)
            {
                host.runtimeUi.HideTrapFloorStatus();
                return;
            }

            TrapFloorPendingFloormasterCard pendingCard = host.floormasterLifecycleState?.PendingCard;
            string detail = string.Empty;
            if (pendingCard != null)
            {
                detail =
                    $"Pending Trigger: {FormatPlayerName(pendingCard.SearchingPlayerId)} / {pendingCard.Category}\n"
                    + "Resolve the card's effect at the table, then continue.";
            }
            else if (host.trapFloorRoundState.Phase == TrapFloorRoundPhase.Floorfall)
            {
                detail =
                    $"Floorfalls performed this phase: {host.trapFloorRoundState.AcceptedFloorfallCount}\n"
                    + "Roll as many Floorfalls as your mode asks for.";
            }
            else if (host.trapFloorRoundState.IsScheduleCompleted)
            {
                detail = "All 10 rounds are played. Decide the result together.";
            }

            TrapFloorStatusModel status = new TrapFloorStatusModel(
                $"Round: {host.trapFloorRoundState.CurrentRoundNumber} / {TrapFloorRoundState.FinalRoundNumber}",
                $"Phase: {host.trapFloorRoundState.Phase}",
                $"Search + Trigger: {host.trapFloorRoundState.CompletedSearchTriggerCount} / "
                    + $"{host.trapFloorRoundState.ParticipatingPlayerIds.Count} Players complete",
                detail,
                $"Hand: {ContainerCount(host.handContainerId)}",
                host.RulesCardPanel.HintText(TrapFloorActionHelpText()));

            FloorfallStatusModel floorfall = BuildFloorfallStatusModel();
            host.runtimeUi.ShowTrapFloorStatus(status, floorfall, host.AddHandTrayToggleAction(BuildTrapFloorAssistedActions()));
        }

        // PRIVACY-P6B (s151): the public part of the status card, built from the host's own game state for a private
        // guest's HUD: the round, the turn line, the players' colours and the turn player's card (Keys, effects, hand
        // count, floor). Everything here is shown to every player at the table; no card identity is in it.
        internal bool TryBuildPublicHud(out string round, out string phase, out Color? turnColor, out List<TrapFloorHudPlayer> players, out TrapFloorPlayerCardModel card)
        {
            round = phase = null;
            turnColor = null;
            players = null;
            card = null;
            if (host.trapFloorObjectiveState == null || host.trapFloorTurnState == null) return false;
            PlayerId turnPlayerId = host.trapFloorTurnState.IsCurrentFloorFailed
                ? PlayerId.Empty
                : host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                    ? host.trapFloorTurnState.ActivePlayerId
                    : IsBuyPhase ? BuyPhaseCardPlayer() : host.trapFloorTurnState.FloorOperatorPlayerId;
            turnColor = host.TryGetSeatIndex(turnPlayerId, out int turnSeatIndex) ? PlayerSeatColor(turnSeatIndex) : (Color?)null;
            phase = EndedFloorPhaseText() ?? (host.trapFloorTurnState.IsCurrentFloorFailed
                ? "ALL PLAYERS ELIMINATED"
                : host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                    ? $"{(turnColor.HasValue ? PlayerColorName(turnSeatIndex) : FormatPlayerName(turnPlayerId).ToUpperInvariant())}'S TURN" + TurnMovesText()
                    : IsBuyPhase ? BuyPhaseText() : "FLOOR TURN");
            round = $"ROUND {host.trapFloorTurnState.CurrentRound}";
            players = BuildHudPlayers(turnPlayerId);
            card = BuildPlayerCard(turnPlayerId);
            return true;
        }

        // The kind a revealed tile's badge names (the Grand Exit is a SecretExit-category card with a tag).
        internal static string RevealBadgeKind(TrapFloorFloorContentDefinition content)
        {
            if (content == null) return "TILE";
            switch (content.Category)
            {
                case TrapFloorFloorContentCategory.SecretExit:
                    return TrapFloorObjectiveUseCase.IsGrandExit(content) ? "GRAND EXIT" : "SECRET EXIT";
                default:
                    return content.Category.ToString().ToUpperInvariant();
            }
        }

        // P7 (s159, three-process run): once the floor is won the strip said the last turn player's turn ("GREEN'S TURN
        // - 2 MOVES") on the host and, through the public HUD, on every joined computer, so no screen but the host's
        // own banner named the result. The result is public; the strip now says it (null: the floor is still played).
        internal string EndedFloorPhaseText()
        {
            if (host.trapFloorObjectiveState == null || !host.trapFloorObjectiveState.IsWon) return null;
            bool lastFloor = host.trapFloorTemplate != null && host.trapFloorTemplate.FloorIndex + 1 >= host.trapFloorTemplate.FloorCount;
            return lastFloor ? "GAME WON" : "FLOOR WON";
        }

        // V5: " - 2 MOVES" after the turn player's name (nothing outside a player turn).
        private string TurnMovesText()
        {
            if (host.trapFloorTemplate == null || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn) return string.Empty;
            int moves = MoveAllowance(out _);
            return moves == 1 ? " - 1 MOVE" : $" - {moves} MOVES";
        }

        // V5: the players in turn order for the round bar ("Blue", "Red", ...), the turn player ringed.
        private List<TrapFloorHudPlayer> BuildHudPlayers(PlayerId turnPlayerId)
        {
            List<TrapFloorHudPlayer> players = new List<TrapFloorHudPlayer>(host.trapFloorTurnState.PlayerOrder.Count);
            for (int i = 0; i < host.trapFloorTurnState.PlayerOrder.Count; i++)
            {
                PlayerId playerId = host.trapFloorTurnState.PlayerOrder[i];
                bool seated = host.TryGetSeatIndex(playerId, out int seatIndex);
                // Designer feedback 02 (2026-12-26): the row's dot already shows the colour; the row names the player
                // (online, the name they play under; offline, "Player 2").
                string name = FormatPlayerName(playerId);
                Color color = PlayerSeatColor(seated ? seatIndex : -1);
                bool gone = host.trapFloorTurnState.GetPlayerState(playerId) == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound
                    || (host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsPlayerEscaped(playerId));
                if (gone) color.a = 0.35f;
                players.Add(new TrapFloorHudPlayer(name, color, playerId == turnPlayerId, playerId, seated ? PlayerColourWord(seatIndex) : null));
            }

            return players;
        }

        // V5: the turn player's card: RED PLAYER, Avatar, Keys, Status, In hand, Floor.
        private TrapFloorPlayerCardModel BuildPlayerCard(PlayerId playerId)
        {
            if (playerId.IsEmpty) return null;
            string title = host.TryGetSeatIndex(playerId, out int seatIndex)
                ? $"{PlayerColorName(seatIndex)} PLAYER"
                : FormatPlayerName(playerId).ToUpperInvariant();
            string avatar = "—";
            string inHand = "—";
            if (TryGetTrapFloorPlayerSetup(playerId, out TrapFloorPlayerSetupDefinition setup))
            {
                if (TryGetSeatAvatar(setup, out CardInstanceState avatarCard) // D3: the Avatar in the Main slot
                    && host.TryGetAvatarLook(avatarCard.BaseState.DefinitionId, out AvatarDefinition look))
                {
                    avatar = look.DisplayName;
                }

                int cards = ContainerCount(setup.HandContainerId);
                inHand = cards == 1 ? "1 CARD" : $"{cards} CARDS";
            }

            // Owner, 2026-11-15: Survival is one Key each too, so it shows the player's own Keys like Free for all.
            string keys = host.trapFloorObjectiveState != null
                ? $"{KeysHeldBy(playerId)}{(WinMode == TrapFloorWinMode.TeamPlay ? $" · {TeamWithPartner(playerId)}" : string.Empty)}"
                : "—";
            string floor = host.trapFloorTemplate != null
                ? (host.TrapFloorStageCount > 1 ? $"Stage {host.trapFloorStageIndex + 1} · " : string.Empty) // STAGES-1
                + (host.trapFloorTemplate.FloorCount > 1
                    ? $"{host.trapFloorTemplate.FloorIndex + 1}/{host.trapFloorTemplate.FloorCount} · {host.trapFloorTemplate.ActiveMode.DisplayName}"
                    : $"{host.trapFloorTemplate.FloorIndex + 1} · {host.trapFloorTemplate.ActiveMode.DisplayName}")
                : "—";
            return new TrapFloorPlayerCardModel(title, avatar, keys, PlayerStatusText(playerId), inHand, floor);
        }

        // V5: the effects on a player this round, as the card's Status chip ("OVERCHARGED +1"); empty when none.
        private string PlayerStatusText(PlayerId playerId)
        {
            if (host.trapFloorAbilityResolutionState == null || host.trapFloorTurnState == null) return string.Empty;
            int round = host.trapFloorTurnState.CurrentRound;
            string status = string.Empty;
            if (host.trapFloorAbilityResolutionState.TryGetSlowStatus(playerId, round, out TrapFloorSlowStatusState slow)
                && slow.MovementModifier != 0)
            {
                status = $"{(slow.MovementModifier > 0 ? "OVERCHARGED" : "SLOW")} {FormatSignedModifier(slow.MovementModifier)}";
            }

            if (host.trapFloorAbilityResolutionState.TryGetBlindStatus(playerId, round, out _)) status = JoinStatus(status, "BLIND");
            if (host.trapFloorAbilityResolutionState.TryGetStickyStatus(playerId, round, out _)) status = JoinStatus(status, "STUCK");
            // Owner, 2026-11-05 (decision 3): Free shows no game reminders such as "1 TRAP TO DO".
            int pending = PlayAssist.IsFree ? 0 : PendingEndTurnEffects(playerId, null);
            if (pending > 0)
            {
                status = JoinStatus(status, PlayAssist.IsQuiet
                    ? pending == 1 ? "1 TRAP TO DO" : $"{pending} TRAPS TO DO" // doc 58: by hand in FREE
                    : pending == 1 ? "1 TRAP WAITING" : $"{pending} TRAPS WAITING");
            }
            return status;
        }

        private static string JoinStatus(string status, string more) => status.Length == 0 ? more : status + " · " + more;

        private static string TitleCase(string word) =>
            string.IsNullOrEmpty(word) ? string.Empty : word.Substring(0, 1) + word.Substring(1).ToLowerInvariant();

        internal FloorfallStatusModel BuildFloorfallStatusModel()
        {
            if (host.floorfallState == null || !host.floorfallState.CurrentTarget.HasValue)
            {
                return new FloorfallStatusModel(false, string.Empty, string.Empty, string.Empty);
            }

            TrapFloorFloorfallTarget target = host.floorfallState.CurrentTarget.Value;
            return new FloorfallStatusModel(
                true,
                $"Die 1 / X: {target.XAxisRoll.Value}   Die 2 / Y: {target.YAxisRoll.Value}",
                $"Coordinate: {target.Coordinate}",
                $"Current target: Floor Card {target.Coordinate}");
        }

        internal List<PopupActionOption> BuildTrapFloorAssistedActions()
        {
            List<PopupActionOption> actions = new List<PopupActionOption>();
            switch (host.trapFloorRoundState.Phase)
            {
                case TrapFloorRoundPhase.Start:
                    actions.Add(new PopupActionOption(
                        host.trapFloorRoundState.CurrentRoundNumber == 1
                            ? "Begin Round / Continue to Search"
                            : "Movement done / Continue",
                        true,
                        () => CompleteTrapFloorStart()));
                    break;
                case TrapFloorRoundPhase.Search:
                    for (int i = 0; i < host.trapFloorRoundState.ParticipatingPlayerIds.Count; i++)
                    {
                        PlayerId playerId = host.trapFloorRoundState.ParticipatingPlayerIds[i];
                        if (host.trapFloorRoundState.HasCompletedSearchTrigger(playerId))
                        {
                            continue;
                        }

                        PlayerId searchingPlayerId = playerId;
                        actions.Add(new PopupActionOption(
                            $"Search - {FormatPlayerName(searchingPlayerId)}",
                            true,
                            () => SearchFloormasterDeck(searchingPlayerId)));
                    }

                    break;
                case TrapFloorRoundPhase.Trigger:
                    actions.Add(new PopupActionOption(
                        "Card effect done",
                        true,
                        () => CompletePendingFloormasterTrigger()));
                    break;
                case TrapFloorRoundPhase.Floorfall:
                    actions.Add(new PopupActionOption(
                        host.physicalFloorfallPending ? "Floorfall: roll the dice" : "Roll Floorfall",
                        true,
                        () =>
                        {
                            // While waiting it only reminds the player (DICE-1).
                            if (host.physicalFloorfallPending) host.ShowMessage("FLOORFALL — roll both floor dice (pick them up and throw them).");
                            else BeginPhysicalFloorfall();
                        }));
                    actions.Add(new PopupActionOption(
                        "Floorfall done",
                        host.trapFloorRoundState.AcceptedFloorfallCount > 0,
                        () => CompleteFloorfallPhase()));
                    break;
                case TrapFloorRoundPhase.End:
                    actions.Add(new PopupActionOption(
                        "End round",
                        true,
                        () => CompleteEndPhase()));
                    break;
            }

            return actions;
        }

        private static void GreyOut(List<PopupActionOption> actions)
        {
            for (int i = 0; i < actions.Count; i++)
            {
                PopupActionOption action = actions[i];
                if (action.Enabled) actions[i] = new PopupActionOption(action.Label, false, action.Selected);
            }
        }

        private List<PopupActionOption> BuildTrapFloorTurnActionsCore() // HOST-FORCE (owner, 2026-11-26): BuildTrapFloorTurnActions (HostRules.cs) adds the host's entries
        {
            List<PopupActionOption> actions = new List<PopupActionOption>();
            if (host.trapFloorTurnState == null)
            {
                return actions;
            }

            if (host.trapFloorTurnState.IsCurrentFloorFailed
                || (host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsWon))
            {
                // FLOORS-1: a won or lost floor goes on to the next, smaller floor (or ends the game on the last).
                bool won = !host.trapFloorTurnState.IsCurrentFloorFailed || FloorFailedCountsAsWin(); // MODE-1
                actions.Add(new PopupActionOption(
                    FloorEndedActionLabel(won),
                    true,
                    () => ShowFloorEnded(won)));
                return actions;
            }

            if (host.trapFloorTurnState.Phase == TrapFloorTurnPhase.BuyPhase)
            {
                AddBuyPhaseActions(actions); // rules v1.151126
                return actions;
            }

            if (host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn)
            {
                if (TryGetActiveBlindStatus(out TrapFloorBlindStatusState blindStatus)
                    && !blindStatus.IsDirectionResolved)
                {
                    actions.Add(new PopupActionOption(
                        host.physicalBlindDirectionPending ? "Blind: roll the d4" : "Roll Blind Direction",
                        true,
                        () =>
                        {
                            // While waiting it only reminds the player (DICE-1).
                            if (host.physicalBlindDirectionPending) host.ShowMessage("BLIND — roll the d4 for your direction.");
                            else BeginPhysicalBlindDirection();
                        }));
                }
                // Search and Careful Search are gone (doc 18 §15.2, G2d): landing on a tile flips it for free.
                bool purchasePending = host.pendingControllerPurchaseState != null
                    && host.pendingControllerPurchaseState.IsActive
                    && host.pendingControllerPurchaseState.PlayerId == host.trapFloorTurnState.ActivePlayerId;
                if (purchasePending)
                {
                    actions.Add(new PopupActionOption(
                        "Confirm Payment",
                        host.pendingControllerPurchaseState.IsPaymentComplete,
                        ConfirmPendingActionAbilityPurchase));
                    actions.Add(new PopupActionOption(
                        "Cancel Payment",
                        true,
                        CancelPendingActionAbilityPurchase));
                }
                else if (TryGetActivePawnPrizeTile(out TrapFloorFloorCardState prizeTile))
                {
                    // The Buy Ability market is retired (doc 18 §15.4); prizes are taken from the floor.
                    actions.Add(new PopupActionOption(
                        TakePrizeLabel(prizeTile),
                        true,
                        BeginTakeFloorPrize));
                }
                // After a move the rules do not allow: the Undo button takes it back (owner, 2026-10-15: no Undo
                // entry here); the table may keep it instead (nothing is blocked).
                if (IsTooFarMoveUndoable())
                {
                    actions.Add(new PopupActionOption(
                        notAllowedLandingFloorCardId.IsEmpty ? "Keep move" : "Keep move (flip the tile)",
                        true,
                        KeepNotAllowedMove));
                }

                // ABIL-DECK: the turn menu no longer offers "Draw 3 Abilities" (owner, 2026-10-21): players draw
                // from the Ability deck themselves, as the rules card (tf-turn-draw) says.
                // FIX-3 (owner, 2026-10-22: "other player can take an already revealed key… it's not working"): a Key under
                // the turn player's pawn can always be taken from the turn panel too.
                if (!purchasePending
                    && TryGetActivePawnUnclaimedKey(out TrapFloorFloorCardState keyTile)
                    && !HoldsKeyAlready(host.trapFloorTurnState.ActivePlayerId)) // one Key each (owner, 2026-12-19)
                {
                    TabletopObjectId keyId = keyTile.ObjectId;
                    actions.Add(new PopupActionOption(
                        $"Take Key ({keyTile.Content.DisplayName})",
                        true,
                        () =>
                        {
                            host.ContextMenus.CloseContextMenu();
                            ClaimTrapFloorKey(keyId);
                        }));
                }

                // TURN-2's "Draw up to 10 (+n)" row is gone (owner, 2026-10-30): players draw from the deck's own
                // hover menu (Draw 1–9), as at a real table.

                // Owner, 2026-10-20: a waiting trap and a Reaction that can stop it: offered in the turn menu too.
                if (!purchasePending && CountUsableReactions(host.trapFloorTurnState.ActivePlayerId) > 0)
                {
                    actions.Add(new PopupActionOption(
                        "Use a Reaction…",
                        true,
                        () => ShowReactionOffer(host.trapFloorTurnState.ActivePlayerId)));
                }

                // P8A batch 4 (Reminders Crane / RM-1): a Trap still waiting on the turn player can always be applied from
                // here, also after its popup was closed (a Crane: roll first, then Apply with that roll).
                if (!purchasePending && !PlayAssist.IsFree
                    && TryGetOldestPendingTrap(host.trapFloorTurnState.ActivePlayerId, out TrapFloorTrapResolutionRecord waitingTrap)
                    && CanResolveTrapFloorTrap(waitingTrap.FloorCardId))
                {
                    TabletopObjectId waitingId = waitingTrap.FloorCardId;
                    bool craneWaiting = waitingTrap.Content.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop;
                    string label = !craneWaiting
                        ? $"Apply {waitingTrap.Content.DisplayName}"
                        : IsCraneRollReady(waitingId)
                        ? $"Apply {waitingTrap.Content.DisplayName} (dice rolled)"
                        : IsCraneRollAsked
                        ? $"{waitingTrap.Content.DisplayName}: waiting for the dice"
                        : $"Roll for {waitingTrap.Content.DisplayName}";
                    actions.Add(new PopupActionOption(label, true, () =>
                    {
                        host.ContextMenus.CloseContextMenu();
                        ResolveTrapFloorTrap(waitingId);
                    }));
                }

                // P8A (owner, 2026-11-10): the buying step ends when the player says so (what is left goes back).
                if (!purchasePending && CanEndAbilityBuying())
                {
                    if (TryGetAbilityOfferAction(out string buyLabel))
                        actions.Add(new PopupActionOption(buyLabel, true, OpenAbilityOffer));
                    actions.Add(new PopupActionOption("End Buying", true, EndAbilityBuying));
                }

                // F3: End Turn says when it will apply waiting Traps, and asks first.
                int waiting = PendingEndTurnEffects(host.trapFloorTurnState.ActivePlayerId, null);
                string applies = waiting > 0 && !PlayAssist.IsQuiet ? $" (applies {waiting})" : string.Empty; // doc 58: FREE applies nothing
                // Owner, 2026-10-30: Skip Turn did the same as End Turn, so only End Turn is offered.
                actions.Add(new PopupActionOption(
                    "End Turn" + applies,
                    true,
                    () => RequestEndTurn(false)));
                // MP-P (owner, 2026-10-27: "why the button text is being changed?"): online, the turn's buttons belong
                // to the computer that plays the seat; here they keep their words and are greyed out.
                if (!host.IsPlayerOnThisComputer(host.trapFloorTurnState.ActivePlayerId)) GreyOut(actions);
                AddManualEndFloor(actions); // Free: the players end the floor by hand (owner, 2026-11-05)
                return actions;
            }

            if (host.trapFloorCollapseState != null && !collapsePreviewId.IsEmpty && host.physicalFloorCollapsePending)
            {
                actions.Add(new PopupActionOption(CollapsePreviewLabel(), true, ConfirmFloorCollapse)); // ROUND-1
            }
            else if (host.trapFloorCollapseState != null)
            {
                bool collapseWaiting = host.trapFloorCollapseState.IsCollapsePending;
                actions.Add(new PopupActionOption(
                    collapseWaiting ? "Roll the 2 floor dice" : "Collapse Floor",
                    collapseWaiting || !host.trapFloorCollapseState.IsBoardExhausted,
                    collapseWaiting ? (Action)RemindFloorCollapseRoll : () => BeginPhysicalFloorCollapse()));
            }

            // AUTH-2 (authority audit, 2026-11-05): online, the floor turn is ended by the computer that plays its
            // operator, like a player turn's buttons.
            actions.Add(new PopupActionOption(
                "End Floor Turn",
                host.IsPlayerOnThisComputer(host.trapFloorTurnState.FloorOperatorPlayerId),
                AdvanceTrapFloorTurn));
            AddManualEndFloor(actions); // Free: the players end the floor by hand (owner, 2026-11-05)
            return actions;
        }

        internal string TrapFloorTurnGuidanceText()
        {
            if (host.trapFloorTurnState.IsCurrentFloorFailed)
            {
                return FloorFailedCountsAsWin() // MODE-1
                    ? $"Everyone left has escaped or is out: the floor is won. {FloorEndedChoiceText(true)}"
                    : $"Everyone is out: the floor is lost. {FloorEndedChoiceText()}";
            }

            // QA F9 (2026-12-22): once the floor or the game is won the hint says so, not "YOUR TURN …" / "MOVE PHASE …".
            if (host.trapFloorObjectiveState != null && host.trapFloorObjectiveState.IsWon)
            {
                return $"{(EndedFloorPhaseText() == "GAME WON" ? "Game won" : "Floor won")}: {FloorEndedChoiceText(true)}";
            }

            if (host.trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn)
            {
                return "Roll 2d6 to resolve Collapse\nEnd Floor Turn when complete";
            }

            if (host.trapFloorTurnState.Phase == TrapFloorTurnPhase.BuyPhase) return BuyPhaseGuidanceText(); // rules v1.151126

            if (host.pendingControllerPurchaseState != null
                && host.pendingControllerPurchaseState.IsActive
                && host.pendingControllerPurchaseState.PlayerId == host.trapFloorTurnState.ActivePlayerId)
            {
                if (host.pendingControllerPurchaseState.IsPaymentComplete)
                    return "PAYMENT READY — Confirm Payment";
                string abilityName = FindPurchaseDisplayName(
                    host.pendingControllerPurchaseState.PurchasedCardDefinitionStableId)
                    .ToUpperInvariant();
                return $"{PaymentVerb(host.pendingControllerPurchaseState)} {abilityName} — Place the chosen cards in your Console";
            }

            int moveTiles = MoveAllowance(out _);
            // P8A (owner, 2026-11-10): while this turn's Ability draw lies out, buying is the step in front of the player.
            string buyingStep = IsAbilityBuyingOpen()
                ? "Buy a drawn Ability you can pay for, then End Buying (turn menu or right-click the Ability deck)\n"
                : string.Empty;
            string standardGuidance =
                buyingStep // rules v1.151126: Console Cards and Abilities come in the Buy Phase, not on the turn
                + $"Move up to {moveTiles} tile{(moveTiles == 1 ? string.Empty : "s")} "
                + "up, down, left or right, turning allowed but never diagonally (they light while you hold your pawn); landing flips a tile. "
                + "Take a prize you stand on, then End Turn";
            bool isBlind = TryGetActiveBlindStatus(out TrapFloorBlindStatusState blindStatus);
            bool isSlow = TryGetActiveSlowStatus(out TrapFloorSlowStatusState slowStatus);
            bool isSticky = TryGetActiveStickyStatus(out _);
            string slowGuidance = isSlow
                ? $"{(slowStatus.MovementModifier > 0 ? "OVERCHARGED" : "SLOW")} — Movement {FormatSignedModifier(slowStatus.MovementModifier)} this round"
                : string.Empty;
            string movementGuidance = isSticky
                ? "STICKY — Stay in place this round"
                : string.Empty;
            if (isSlow)
                movementGuidance = string.IsNullOrEmpty(movementGuidance)
                    ? slowGuidance
                    : $"{movementGuidance}\n{slowGuidance}";
            // G2d: the old Search / Buy words are gone; the Shop is named only while it is open.
            string shopWord = IsShopOpen() ? "Shop / " : string.Empty;
            if (!isBlind)
            {
                string availableActions = isSticky
                    ? $"Action ability / {shopWord}End Turn"
                    : standardGuidance;
                return string.IsNullOrEmpty(movementGuidance)
                    ? availableActions
                    : $"{movementGuidance}\n{availableActions}";
            }
            string directionGuidance = blindStatus.IsDirectionResolved
                ? $"BLIND DIRECTION: {blindStatus.MovementDirection.Value.ToString().ToUpperInvariant()}"
                : "BLIND — Roll d4 for movement direction";
            string blindActions = isSticky ? $"Action ability / {shopWord}Skip" : $"Move / Action ability / {shopWord}Skip";
            return string.IsNullOrEmpty(movementGuidance)
                ? $"BLIND — No draw this round\n{directionGuidance}\n{blindActions}"
                : $"BLIND — No draw this round\n{directionGuidance}\n{movementGuidance}\n{blindActions}";
        }

        internal bool TryGetActiveBlindStatus(out TrapFloorBlindStatusState status)
        {
            if (host.trapFloorAbilityResolutionState != null
                && host.trapFloorTurnState != null
                && !host.trapFloorTurnState.IsCurrentFloorFailed
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && host.trapFloorAbilityResolutionState.TryGetBlindStatus(
                    host.trapFloorTurnState.ActivePlayerId,
                    host.trapFloorTurnState.CurrentRound,
                    out status))
            {
                return true;
            }

            status = null;
            return false;
        }

        internal bool TryGetActiveSlowStatus(out TrapFloorSlowStatusState status)
        {
            if (host.trapFloorAbilityResolutionState != null
                && host.trapFloorTurnState != null
                && !host.trapFloorTurnState.IsCurrentFloorFailed
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && host.trapFloorAbilityResolutionState.TryGetSlowStatus(
                    host.trapFloorTurnState.ActivePlayerId,
                    host.trapFloorTurnState.CurrentRound,
                    out status))
            {
                return true;
            }

            status = null;
            return false;
        }

        internal bool TryGetActiveStickyStatus(out TrapFloorStickyStatusState status)
        {
            if (host.trapFloorAbilityResolutionState != null
                && host.trapFloorTurnState != null
                && !host.trapFloorTurnState.IsCurrentFloorFailed
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && host.trapFloorAbilityResolutionState.TryGetStickyStatus(
                    host.trapFloorTurnState.ActivePlayerId,
                    host.trapFloorTurnState.CurrentRound,
                    out status))
            {
                return true;
            }

            status = null;
            return false;
        }

        internal static string FormatSignedModifier(int modifier) =>
            modifier > 0 ? $"+{modifier}" : modifier.ToString();

        internal bool HasEliminatedTrapFloorPlayers()
        {
            for (int i = 0; i < host.trapFloorTurnState.PlayerOrder.Count; i++)
            {
                if (host.trapFloorTurnState.GetPlayerState(host.trapFloorTurnState.PlayerOrder[i])
                    == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound)
                {
                    return true;
                }
            }

            return false;
        }

        internal string CurrentStatusText()
        {
            if (host.activeSession != null
                && host.activeSession.Selection.Kind == TabletopSessionKind.EmptyCustom)
            {
                if (Time.unscaledTime <= host.operationMessageUntil)
                {
                    return host.operationMessage;
                }

                return $"Empty Table | Objects {host.matchState?.ObjectCount ?? 0}";
            }

            string counts = $"Trap Floor | Floor Cards {CurrentFloorCardCount()}";
            string objective = CurrentTrapFloorObjectiveText();
            string activity = CurrentTrapFloorActivityText();
            string persistentStatus = string.IsNullOrEmpty(objective)
                ? counts
                : $"{counts}\n{objective}";
            if (!string.IsNullOrEmpty(activity))
            {
                persistentStatus = $"{persistentStatus}\n{activity}";
            }

            return Time.unscaledTime <= host.operationMessageUntil
                ? $"{host.operationMessage}\n{persistentStatus}"
                : persistentStatus;
        }

        internal string CurrentTrapFloorActivityText()
        {
            if (host.trapFloorActivityFeed == null || host.trapFloorActivityFeed.Entries.Count == 0)
            {
                return string.Empty;
            }

            int firstIndex = Math.Max(0, host.trapFloorActivityFeed.Entries.Count - 2);
            string text = string.Empty;
            for (int i = firstIndex; i < host.trapFloorActivityFeed.Entries.Count; i++)
            {
                TrapFloorActivityEntry entry = host.trapFloorActivityFeed.Entries[i];
                string line;
                switch (entry.Kind)
                {
                    case TrapFloorActivityKind.RevealedFloorContent:
                        line = $"{FormatPlayerName(entry.ActorPlayerId)} revealed "
                            + $"{entry.ContentName} [{entry.ContentCategory}]";
                        break;
                    case TrapFloorActivityKind.SafelyRevealedTrap:
                        line = $"{FormatPlayerName(entry.ActorPlayerId)} revealed {entry.ContentName} safely";
                        break;
                    case TrapFloorActivityKind.RevealedByHand:
                        line = $"{FormatPlayerName(entry.ActorPlayerId)} turned over {entry.ContentName} (nobody on it: no effect)";
                        break;
                    case TrapFloorActivityKind.ClaimedKey:
                        line = $"{FormatPlayerName(entry.ActorPlayerId)} claimed {entry.ContentName}";
                        break;
                    case TrapFloorActivityKind.WonGame:
                        line = "TRAP FLOOR VICTORY";
                        break;
                    case TrapFloorActivityKind.PlayerEscaped:
                        line = $"{FormatPlayerName(entry.ActorPlayerId).ToUpperInvariant()} ESCAPED";
                        break;
                    case TrapFloorActivityKind.TriggeredFloorfall:
                        line = $"{FormatPlayerName(entry.ActorPlayerId)} triggered Floorfall";
                        break;
                    case TrapFloorActivityKind.RolledFloorfall:
                        line = $"{FormatPlayerName(entry.ActorPlayerId)} rolled "
                            + $"{entry.XAxisResult}/{entry.YAxisResult} for Floor {entry.Coordinate}";
                        break;
                    case TrapFloorActivityKind.CollapsedFloor:
                        line = $"Floor {entry.Coordinate} collapsed";
                        break;
                    case TrapFloorActivityKind.SkippedTurn:
                        line = $"{FormatPlayerName(entry.ActorPlayerId)} skipped their turn";
                        break;
                    case TrapFloorActivityKind.PlayerEliminated:
                        line = entry.ContentDefinitionId.IsEmpty
                            ? $"{FormatPlayerName(entry.ActorPlayerId).ToUpperInvariant()} ELIMINATED"
                            : $"{FormatPlayerShortName(entry.ActorPlayerId)} was eliminated by {entry.ContentName}";
                        break;
                    case TrapFloorActivityKind.AllPlayersEliminated:
                        line = "ALL PLAYERS ELIMINATED";
                        break;
                    case TrapFloorActivityKind.PlayersReactivated:
                        line = "ALL PLAYERS REACTIVATED";
                        break;
                    case TrapFloorActivityKind.UsedDisarm:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Disarm on {entry.ContentName}";
                        break;
                    case TrapFloorActivityKind.UsedShield:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Shield against {entry.ContentName}";
                        break;
                    case TrapFloorActivityKind.UsedDodge:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Dodge on {entry.ContentName}";
                        break;
                    case TrapFloorActivityKind.UsedRush:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} activated Run";
                        break;
                    case TrapFloorActivityKind.UsedJump: // step 5
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Jump";
                        break;
                    case TrapFloorActivityKind.UsedSafeSearch:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Safe Search";
                        break;
                    case TrapFloorActivityKind.UsedArmAndDisarm:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Arm and Disarm";
                        break;
                    case TrapFloorActivityKind.UsedMysteryBox: // Friends (owner, 2026-12-20)
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Mystery Box";
                        break;
                    case TrapFloorActivityKind.UsedCallAFriend:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Call-A-Friend";
                        break;
                    case TrapFloorActivityKind.UsedBargain:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used The Bargain";
                        break;
                    case TrapFloorActivityKind.UsedBuddyBoots:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Buddy Boots";
                        break;
                    case TrapFloorActivityKind.UsedLasso:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} used Lasso";
                        break;
                    case TrapFloorActivityKind.SavedFromFall:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} was saved from falling";
                        break;
                    case TrapFloorActivityKind.UsedCheck:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} checked "
                            + $"{entry.ContentName} — Trap neutralized";
                        break;
                    case TrapFloorActivityKind.BlindApplied:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} resolved "
                            + $"{entry.ContentName} — Blind applies next Round";
                        break;
                    case TrapFloorActivityKind.BlindDirectionRolled:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} rolled "
                            + $"{entry.BlindDirectionResult} for Blind direction";
                        break;
                    case TrapFloorActivityKind.SlowApplied:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} resolved "
                            + $"{entry.ContentName} — Slow applies next Round";
                        break;
                    case TrapFloorActivityKind.StickyApplied:
                        line = $"{FormatPlayerShortName(entry.ActorPlayerId)} resolved "
                            + $"{entry.ContentName} — Sticky applies next Round";
                        break;
                    default:
                        line = string.Empty;
                        break;
                }

                text = string.IsNullOrEmpty(text) ? line : $"{text}\n{line}";
            }

            return text;
        }

        internal string CurrentTrapFloorObjectiveText()
        {
            if (host.trapFloorObjectiveState == null)
            {
                return string.Empty;
            }

            string progress = CurrentTrapFloorObjectiveProgressText();
            if (host.trapFloorTurnState != null && host.trapFloorTurnState.IsCurrentFloorFailed)
            {
                return $"{progress} | ALL PLAYERS ELIMINATED";
            }
            return host.trapFloorObjectiveState.IsWon ? $"{progress} | VICTORY" : progress;
        }

        internal string CurrentTrapFloorObjectiveProgressText()
        {
            string keys = $"KEYS {host.trapFloorObjectiveState.CollectedKeyCount} TAKEN"; // every mode: one Key per player or team
            return $"{keys}\nESCAPED {host.trapFloorObjectiveState.EscapedPlayerCount} / "
                + $"{host.activeSession.Request.ActivePlayerIds.Count}";
        }

        // F3: the effects on a player this round, as chips after their name on the turn strip.
        internal string PlayerEffectChips(PlayerId playerId)
        {
            if (host.trapFloorAbilityResolutionState == null || host.trapFloorTurnState == null || playerId.IsEmpty)
            {
                return string.Empty;
            }

            int round = host.trapFloorTurnState.CurrentRound;
            string chips = string.Empty;
            if (host.trapFloorAbilityResolutionState.TryGetBlindStatus(playerId, round, out _)) chips += "  · BLIND";
            if (host.trapFloorAbilityResolutionState.TryGetSlowStatus(playerId, round, out TrapFloorSlowStatusState slow))
            {
                chips += slow.MovementModifier > 0 ? "  · OVERCHARGED" : "  · SLOW";
            }

            if (host.trapFloorAbilityResolutionState.TryGetStickyStatus(playerId, round, out _)) chips += "  · STUCK";
            int pending = PlayAssist.IsFree ? 0 : PendingEndTurnEffects(playerId, null); // decision 3
            if (pending > 0) chips += $"  · {pending} TRAP{(pending == 1 ? string.Empty : "S")} WAITING";
            return chips;
        }

        // NEXT-1 (owner, 2026-10-23: the next-round effect popup): a Blind, Slow, Stuck or Overcharged effect on the turn
        // player shows again at their turn start, as a centre popup with OK. Event-time only.
        private void ShowNextRoundEffectsPopup(PlayerId player)
        {
            if (host.runtimeUi == null
                || host.trapFloorAbilityResolutionState == null
                || host.trapFloorTurnState == null
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || player.IsEmpty)
            {
                return;
            }

            int round = host.trapFloorTurnState.CurrentRound;
            List<string> lines = new List<string>(3);
            if (host.trapFloorAbilityResolutionState.TryGetBlindStatus(player, round, out _))
            {
                lines.Add("BLIND — no Controller Cards drawn this turn. Throw the d4: you may move only in the direction it "
                    + "shows (the lit tiles).");
            }

            if (host.trapFloorAbilityResolutionState.TryGetSlowStatus(player, round, out TrapFloorSlowStatusState slow)
                && slow.MovementModifier != 0)
            {
                int tiles = Math.Abs(slow.MovementModifier);
                string tileWord = tiles == 1 ? "tile" : "tiles";
                lines.Add(slow.MovementModifier > 0
                    ? $"OVERCHARGED — you may move {tiles} {tileWord} more this turn."
                    : $"SLOW — you move {tiles} {tileWord} less this turn.");
            }

            if (host.trapFloorAbilityResolutionState.TryGetStickyStatus(player, round, out _))
            {
                lines.Add("STUCK — your pawn cannot move this turn. You may still use an Ability, then End Turn.");
            }

            if (lines.Count == 0) return;
            Action close = () => host.runtimeUi?.CloseTabletopPopup();
            host.runtimeUi.ShowContextMenu(
                new Vector2((Screen.width * 0.5f) - 200f, Screen.height * 0.66f),
                $"{FormatPlayerName(player).ToUpperInvariant()} — THIS TURN",
                string.Join("\n", lines),
                new[] { new PopupActionOption("OK", true, close) },
                close,
                _ => close());
        }

        // Owner, 2026-10-30: with the colour-B HUD the END TURN? check opens on the right, above END TURN, so the table
        // stays in view (the popup keeps itself on screen); the V5 HUD keeps it in the middle.
        private Vector2 TurnPromptPosition()
        {
            return host.runtimeUi != null && host.runtimeUi.IsTableHudShown
                ? new Vector2(Screen.width * 0.70f, Screen.height * 0.58f)
                : new Vector2((Screen.width * 0.5f) - 200f, Screen.height * 0.66f);
        }

        internal string CurrentTrapFloorPlayerStatesText()
        {
            if (host.trapFloorTurnState == null) return string.Empty;

            string text = "PLAYERS ";
            for (int i = 0; i < host.trapFloorTurnState.PlayerOrder.Count; i++)
            {
                PlayerId playerId = host.trapFloorTurnState.PlayerOrder[i];
                string state = host.trapFloorObjectiveState != null
                    && host.trapFloorObjectiveState.IsPlayerEscaped(playerId)
                        ? "ESCAPED"
                        : host.trapFloorTurnState.GetPlayerState(playerId)
                            == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound
                            ? "ELIMINATED"
                            : "ACTIVE";
                if (host.trapFloorAbilityResolutionState != null
                    && host.trapFloorAbilityResolutionState.TryGetBlindStatus(
                        playerId,
                        host.trapFloorTurnState.CurrentRound,
                        out _))
                {
                    state += " / BLIND";
                }
                if (host.trapFloorAbilityResolutionState != null
                    && host.trapFloorAbilityResolutionState.TryGetSlowStatus(
                        playerId,
                        host.trapFloorTurnState.CurrentRound,
                        out TrapFloorSlowStatusState movementStatus))
                {
                    state += movementStatus.MovementModifier > 0 ? " / OVERCHARGED" : " / SLOW";
                }
                if (host.trapFloorAbilityResolutionState != null
                    && host.trapFloorAbilityResolutionState.TryGetStickyStatus(
                        playerId,
                        host.trapFloorTurnState.CurrentRound,
                        out _))
                {
                    state += " / STICKY";
                }
                if (i > 0) text += " | ";
                text += $"{FormatPlayerName(playerId)} {state}";
            }
            return text;
        }

        internal string CurrentTrapFloorCollapseStatusText()
        {
            if (host.trapFloorCollapseState == null)
            {
                return string.Empty;
            }

            TrapFloorCollapseRollState roll = host.trapFloorCollapseState.LastRoll;
            if (host.trapFloorCollapseState.IsBoardExhausted)
            {
                return $"USABLE FLOORS 0 / {host.trapFloorCollapseState.TotalFloorCount} | BOARD EXHAUSTED";
            }

            if (host.trapFloorCollapseState.IsCollapsePending)
            {
                return roll != null && roll.RequiredReroll
                    ? roll.FloorCardId.IsEmpty
                        ? $"FLOORFALL {roll.XAxisResult}/{roll.YAxisResult}: BEYOND THE FLOOR — ROLL AGAIN"
                        : host.trapFloorCollapseState.IsCollapsed(roll.FloorCardId)
                            ? $"FLOORFALL {roll.XAxisResult}/{roll.YAxisResult}: ALREADY A HOLE — ROLL AGAIN"
                            // To-do 05 (2026-12-19): the protected tile is not a hole (it is not named, as the warning line).
                            : $"FLOORFALL {roll.XAxisResult}/{roll.YAxisResult}: THAT TILE CANNOT COLLAPSE — ROLL AGAIN"
                    : "FLOORFALL: ROLL THE 2 FLOOR DICE";
            }

            string usable = $"USABLE FLOORS {host.trapFloorCollapseState.UsableFloorCount}"
                + $" / {host.trapFloorCollapseState.TotalFloorCount}";
            string collapse = roll == null
                ? usable
                : $"{usable} | LAST {roll.XAxisResult}/{roll.YAxisResult} → {roll.Coordinate}";
            if (host.trapFloorTemplate == null) return collapse;
            return $"{host.trapFloorTemplate.ActiveMode.DisplayName} · {WinModeName(WinMode)} game · "
                + $"{FormatCollapseSchedule(host.trapFloorTemplate.ActiveMode.Collapse.ScheduleKind)}\n{collapse}";
        }

        internal static string FormatCollapseSchedule(CollapseScheduleKind schedule)
        {
            switch (schedule)
            {
                case CollapseScheduleKind.RoundBased:
                    return "floor collapses each round";
                case CollapseScheduleKind.RealTime:
                    return "floor collapses in real time";
                default:
                    return "no collapse";
            }
        }

        internal void ApplyCollapsedFloorPresentation(TabletopObjectId floorCardId)
        {
            if (!host.matchState.Cards.TryGetValue(floorCardId, out CardInstanceState card)
                || !host.CardInspectPanel.TryGetCardVisualReferences(floorCardId, out CardVisualReferences visualReferences))
            {
                return;
            }

            string label = host.labelsByCardId.TryGetValue(floorCardId, out string configuredLabel)
                ? configuredLabel
                : "FLOOR";
            host.Spawner.ConfigureCardVisuals(visualReferences, card, label);
            // Owner, 2026-10-21: a lifted collapsed tile keeps its own face and back, so its content shows as usual.
            visualReferences.SetCardContentVisible(
                IsHoleMarker(floorCardId) || host.ShouldShowCardContent(card));
            visualReferences.CardView.ApplyAcceptedState();
            if (host.inspectedCardId == floorCardId)
            {
                host.CardInspectPanel.CloseCardInspect();
            }
        }

        internal void RefreshTrapFloorFloorCardPresentation(TabletopObjectId floorCardId)
        {
            if (!host.matchState.Cards.TryGetValue(floorCardId, out CardInstanceState card)
                || !host.CardInspectPanel.TryGetCardVisualReferences(floorCardId, out CardVisualReferences visualReferences))
            {
                return;
            }

            string label = host.labelsByCardId.TryGetValue(floorCardId, out string configuredLabel)
                ? configuredLabel
                : "FLOOR";
            host.Spawner.ConfigureCardVisuals(visualReferences, card, label);
            visualReferences.SetCardContentVisible(host.ShouldShowCardContent(card));
        }

        internal int CurrentFloorCardCount()
        {
            if (host.trapFloorTemplate == null || host.matchState == null)
            {
                return 0;
            }

            int count = 0;
            foreach (TabletopObjectId objectId in host.trapFloorTemplate.FloorCardIds.Values)
            {
                if (host.matchState.Cards.ContainsKey(objectId))
                {
                    count++;
                }
            }

            return count;
        }

        internal int ContainerCount(ContainerId containerId)
        {
            return host.matchState != null && host.matchState.Containers.TryGetValue(containerId, out ContainerState container)
                ? container.Count
                : 0;
        }

        internal CardView FindCardView(TabletopObjectId objectId)
        {
            for (int i = 0; i < host.Registry.cardViews.Count; i++)
            {
                CardView candidate = host.Registry.cardViews[i];
                if (candidate != null && candidate.IsBound && candidate.ObjectId == objectId)
                {
                    return candidate;
                }
            }

            throw new InvalidOperationException("Authoritative Card has no bound Presentation View.");
        }

        internal string FormatPlayerName(PlayerId playerId) => host.FormatPlayerName(playerId); // CART-1b: the table's seat names

        internal string FormatPlayerShortName(PlayerId playerId)
        {
            if (host.trapFloorTemplate != null && host.matchState != null)
            {
                for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
                {
                    TrapFloorPlayerSetupDefinition player = host.trapFloorTemplate.Players[i];
                    if (host.matchState.GetSeat(player.SeatId).OccupantPlayerId == playerId)
                    {
                        return $"P{player.LayoutSeatIndex + 1}";
                    }
                }
            }

            return "Player";
        }

        internal int AvailableDrawableCount(ContainerId sourceDeckContainerId) => host.AvailableDrawableCount(sourceDeckContainerId);

        internal int AvailableControllerDeckCount(ContainerId sourceDeckContainerId) => host.AvailableAssistedDeckCount(sourceDeckContainerId);

        internal TrapFloorPlayerSetupDefinition GetAssistedTrapFloorPlayerSetup()
        {
            if (host.trapFloorTemplate == null
                || host.trapFloorTurnState == null
                || !IsBuyingStep) // rules v1.151126: a player turn, or the Buy Phase (the buyer here)
            {
                throw new InvalidOperationException(
                    "Controller assistance requires an active Trap Floor Player turn.");
            }

            if (TryGetTrapFloorPlayerSetup(
                    BuyerId,
                    out TrapFloorPlayerSetupDefinition player))
                return player;

            throw new InvalidOperationException("The active Player has no authored Controller Hand setup.");
        }

        /// <summary>AUTH-DRAW: true for a seat's Controller deck (draws from it go only into the sender's own Hand).</summary>
        internal bool IsControllerDeck(ContainerId containerId)
        {
            if (host.trapFloorTemplate == null || containerId.IsEmpty) return false;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                if (host.trapFloorTemplate.Players[i].ControllerDeckId == containerId) return true;
            }

            return false;
        }

        /// <summary>
        /// AUTH-PRIZE (2026-11-06): the host's check of a joined computer's command against the host's own table,
        /// before it is replayed. A prize may be taken only when, on the host's table, the sender's own pawn stands on
        /// that prize's tile; the position written in the request is not trusted. Other commands: true.
        /// </summary>
        internal bool HostAllowsCommand(object command, PlayerId sender)
        {
            hostRefusal = null;
            // R4 (doc 78): the turn's rules steps are made by the computer that holds the rules only (the host, also in
            // a joined player's name while it ends that player's turn). A joined computer asks with its End Turn request.
            if (command is TrapFloorTurnStepCommand)
            {
                if (host.IsPlayerOnThisComputer(sender)) return true;
                hostRefusal = "The host refused that: only the host makes the steps of a turn's end.";
                return false;
            }

            // Owner, 2026-12-23: the host asks before a fall save and ends the ask; a joined computer only answers for its
            // own player (or offers its own Lasso).
            if (command is TrapFloorFallChoiceCommand fallChoice)
            {
                bool hostsStep = fallChoice.Kind == TrapFloorFallChoiceKind.Ask || fallChoice.Kind == TrapFloorFallChoiceKind.Clear;
                if (hostsStep ? host.IsPlayerOnThisComputer(sender) : fallChoice.Answerer == sender) return true;
                hostRefusal = "The host refused that: only the host asks about a save, and only its player answers it.";
                return false;
            }

            if (!HostAllowsMainSlotMove(command, sender)) return false; // R3 (owner, 2026-11-12), every assist level
            if (!HostAllowsBuyPhaseCommand(command, sender)) return false; // rules v1.151126: each player buys for themselves
            if (command is TrapFloorRevealFloorCommand || command is TrapFloorClaimKeyCommand || command is TrapFloorAttemptEscapeCommand)
                return HostAllowsTileCommand(command, sender); // AUTH-TILE
            if (command is TrapFloorResolveCollapseCommand && !PlayAssist.IsFree && !FloorTurnMayCollapse()) // COLLAPSE-ONCE: Reminders too (owner, 2026-11-12: never the same floor turn twice)
            {
                hostRefusal = "The host refused that: this floor turn has already collapsed a tile."; // COLLAPSE-ONCE
                return false;
            }
            if (!(command is TrapFloorTakePrizeCommand take)) return HostAllowsMoveCommand(command, sender); // AUTH-MOVE
            if (host.trapFloorTemplate == null || host.matchState == null) return false;
            if (take.Context.RequestedByPlayerId != sender) return false;
            bool onTile = HostSeesPawnOnTile(sender, take.FloorCardId);
            if (!onTile) hostRefusal = "The host refused that: on the host's table your pawn is not on that prize's tile.";
            return onTile;
        }

        /// <summary>
        /// R3 (owner, 2026-11-12: first come, first served): a seat's Main slot (its Avatar) is only that seat's. The host
        /// refuses another player's move of a card into it, and of its Avatar out of it, in every assist level. The first
        /// Lock In the host runs takes the card out of the Avatar pile, so a second player's Lock In of the same Avatar
        /// asks to take it from the winner's Main slot and is refused here (nothing changes; their table is set right).
        /// </summary>
        internal bool HostAllowsMainSlotMove(object command, PlayerId sender)
        {
            if (!(command is TransferCardCommand transfer) || host.trapFloorTemplate == null || host.matchState == null) return true;
            if (!host.matchState.Cards.TryGetValue(transfer.CardObjectId, out CardInstanceState card)) return true;
            ContainerId from = card.BaseState.ContainerId;
            ContainerId to = transfer.DestinationContainerId;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition setup = host.trapFloorTemplate.Players[i];
                if (setup.MainSlotContainerId.IsEmpty || (setup.MainSlotContainerId != from && setup.MainSlotContainerId != to)) continue;
                if (!host.matchState.Seats.TryGetValue(setup.SeatId, out SeatState seat) || seat.OccupantPlayerId.IsEmpty
                    || seat.OccupantPlayerId == sender)
                {
                    continue;
                }

                bool avatar = TrapFloorTemplateFactory.AvatarIndexOf(host.trapFloorTemplate.GameDefinition, card.BaseState.DefinitionId, out _) >= 0;
                hostRefusal = setup.MainSlotContainerId == from && avatar
                    ? $"That Avatar is already {FormatPlayerName(seat.OccupantPlayerId)}'s: choose another one."
                    : $"That Main slot is {FormatPlayerName(seat.OccupantPlayerId)}'s.";
                return false;
            }

            return true;
        }

        /// <summary>AUTH-PRIZE: true when, in this computer's table, the player's pawn stands on that floor tile.</summary>
        internal bool HostSeesPawnOnTile(PlayerId player, TabletopObjectId floorCardId)
        {
            if (host.trapFloorTemplate == null
                || !TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !host.trapFloorTemplate.TryGetFloorCoordinate(floorCardId, out TrapFloorCoordinate cell))
            {
                return false;
            }

            return TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate tile) && tile.Equals(cell);
        }

        internal bool TryGetTrapFloorPlayerSetup(
            PlayerId playerId,
            out TrapFloorPlayerSetupDefinition resolvedPlayer)
        {
            if (host.trapFloorTemplate != null && host.matchState != null && !playerId.IsEmpty)
            {
                for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
                {
                    TrapFloorPlayerSetupDefinition player = host.trapFloorTemplate.Players[i];
                    if (host.matchState.Seats.TryGetValue(player.SeatId, out SeatState seat)
                        && seat.OccupantPlayerId == playerId)
                    {
                        resolvedPlayer = player;
                        return true;
                    }
                }
            }

            resolvedPlayer = null;
            return false;
        }
        // ---------- from TabletopComposition.cs ----------

        internal PendingPurchaseSource pendingPurchaseSource;
        // G2a landing flips: the tile each pawn stood on when last checked, and whether an accepted move is
        // waiting to be checked. Checked once per accepted move, never per frame.
        internal readonly Dictionary<TabletopObjectId, TrapFloorCoordinate?> landingPawnTiles =
            new Dictionary<TabletopObjectId, TrapFloorCoordinate?>();
        // Spring/Crane target the active player still has to move to (G2c); applied by End Turn if left.

        // ---------- the cartridge contract (CART-1a, doc 30 §A4) ----------

        public string StableId => host.trapFloorGameDefinition != null ? host.trapFloorGameDefinition.StableId ?? string.Empty : "trap-floor";
        public string DisplayName => host.trapFloorGameDefinition != null ? host.trapFloorGameDefinition.DisplayName : "Trap Floor";
        public GameDefinition Game => host.trapFloorGameDefinition;

        // SETUP-1 / SEAT-1: the game's Table Setup asset as the factory's data; null (the built-in places) without one.
        internal TrapFloorTableSetup TableSetup()
        {
            TrapFloorSeatPiecesDefinition definition = Game != null ? Game.TableSetup : null;
            if (definition == null) return null;
            setupFrame = SetupFrame(); // SETUP-2: the asset's places are scene positions; the table turns them into its own
            try
            {
                TrapFloorSeatPiecesLayout seatPieces = new TrapFloorSeatPiecesLayout(
                    definition.StartingAbilitiesSide,
                    definition.StartingAbilitiesTowardBoard,
                    definition.StartingAbilitiesOutward,
                    definition.StartingAbilitiesGap,
                    definition.StartingAbilitiesTurn,
                    definition.HandZoneTowardBoard,
                    definition.HandZoneOutward,
                    definition.ActionStackTowardBoard,
                    definition.ActionStackOutward);
                return new TrapFloorTableSetup(
                    definition.BoardMatSize.x,
                    definition.BoardMatSize.y,
                    SetupPoint(definition.BoardCentre),
                    new[]
                    {
                        SetupPose(definition.Player1Console),
                        SetupPose(definition.Player2Console),
                        SetupPose(definition.Player3Console),
                        SetupPose(definition.Player4Console),
                    },
                    SetupPose(definition.ControllerDeck),
                    SetupPose(definition.AbilityDeck),
                    SetupPose(definition.AbilityDiscard),
                    SetupPoint(definition.XAxisDie),
                    SetupPoint(definition.YAxisDie),
                    SetupPoint(definition.DirectionDie),
                    seatPieces);
            }
            catch (ArgumentException exception)
            {
                Debug.LogWarning($"[Layout] The table setup '{definition.name}' could not be read ({exception.Message}); the built-in places are used.");
                return null;
            }
        }

        // SETUP-2 (owner, 2026-10-30: "give all the three axes"): a scene position (X, Y, Z) as a place on the table.
        // Without the table's frame (no table in the scene yet) X and Z are taken as they are.
        private TabletopCoordinateConverter setupFrame;

        private TabletopCoordinateConverter SetupFrame()
        {
            if (host.targetCamera == null) return null;
            try
            {
                return PhysicalTabletopSurfaces.CreateTemplateLayoutConverter(
                    host.targetCamera,
                    host.worldUnitsPerTableUnit,
                    host.tabletopLayerHeight,
                    host.tabletopLocalOrderHeight);
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }

        private TableCoordinate SetupPoint(Vector3 point) =>
            setupFrame != null ? setupFrame.ToTableCoordinate(point) : new TableCoordinate(point.x, point.z);

        private TabletopPose SetupPose(TrapFloorTablePlace place) =>
            place != null
                ? new TabletopPose(SetupPoint(place.Position), place.Turn, 0, 0)
                : throw new ArgumentException("A table setup place is missing.");
        public bool HasCode => true;

        // One table setup per mode, from the rule set in play and your cards. With a deck of yours chosen (L2-5) that
        // cannot set up the game, the game's own deck is used instead: a choice never stops play.
        public void RegisterTemplates(List<GameTemplateRegistration> registrations)
        {
            if (registrations == null) throw new ArgumentNullException(nameof(registrations));
            List<GameTemplateRegistration> mine;
            try
            {
                mine = BuildTemplates(true);
            }
            catch (Exception exception) when (!string.IsNullOrEmpty(host.GameSelectPanel.ChosenDeckIdOf(Game)))
            {
                string message = $"Your deck cannot set up Trap Floor ({exception.Message}); the game's own deck is used.";
                Debug.LogWarning("[Your decks] " + message, host);
                host.ShowMessage(message);
                mine = BuildTemplates(false);
            }

            registrations.AddRange(mine);
        }

        // STAGES-1: the stages (decks with a stage number) as a plan: each stage's name, back and front pictures,
        // in stage order. Null when there are none. Made when the setups are made, not every frame.
        internal static TrapFloorFloorPlan StagePlanOf(PlayerDecksFile decks)
        {
            if (decks == null || decks.decks == null) return null;
            int count = 0;
            for (int i = 0; i < decks.decks.Count; i++)
            {
                PlayerDeckRecord deck = decks.decks[i];
                if (deck != null && deck.stage > count) count = deck.stage;
            }

            if (count == 0) return null;
            List<TrapFloorStage> stages = new List<TrapFloorStage>(count);
            for (int number = 1; number <= count; number++)
            {
                PlayerDeckRecord deck = null;
                for (int i = 0; i < decks.decks.Count && deck == null; i++)
                {
                    if (decks.decks[i] != null && decks.decks[i].stage == number) deck = decks.decks[i];
                }

                Dictionary<string, string> fronts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int f = 0; deck != null && deck.fronts != null && f < deck.fronts.Count; f++)
                {
                    PlayerDeckFront front = deck.fronts[f];
                    if (front != null && !string.IsNullOrWhiteSpace(front.cardId) && !string.IsNullOrWhiteSpace(front.frontArtKey))
                        fronts[front.cardId] = front.frontArtKey;
                }

                stages.Add(new TrapFloorStage(number, deck?.name, deck?.backArtKey, fronts));
            }

            return new TrapFloorFloorPlan(stages);
        }

        // (Moved from TableSessionService.RegisterTrapFloorTemplates.)
        private List<GameTemplateRegistration> BuildTemplates(bool useChosenDeck)
        {
            if (host.trapFloorGameDefinition == null)
            {
                throw new InvalidOperationException("TabletopComposition requires trapFloorGameDefinition.");
            }

            if (host.authoritativeRandomValueSource == null)
            {
                host.authoritativeRandomValueSource = new SystemRandomValueSource();
            }

            // Rules drive play (doc 23, R2a): the rule set in play (the default or agreed house rules, R3) feeds the
            // game data the template uses.
            host.RulesCardPanel.EnsureHouseRulesLoaded();
            RuleSetDefinition rules = host.RulesCardPanel.PlayRuleSet; // STAGE-3: with the game's own default counts
            // Your cards (doc 27 L2-1) come first: changed default cards and new cards; house-rule costs win on top.
            GameContent content = BuildTrapFloorContent(useChosenDeck);
            GameDefinitionData gameDefinition;
            try
            {
                gameDefinition = content.ToData(rules);
            }
            catch
            {
                content.Destroy();
                throw;
            }

            GameContent previousContent = host.tableContent;
            host.tableContent = content;
            previousContent?.Destroy();
            if (gameDefinition.Modes.Count == 0)
                throw new InvalidOperationException("Trap Floor requires at least one authored Mode.");

            host.availableTrapFloorTemplates.Clear();
            List<GameTemplateRegistration> registrations = new List<GameTemplateRegistration>(gameDefinition.Modes.Count);
            // Owner, 2026-11-04: stages are gone (not in the rules); a floor deck of the players' sets a floor's mix.
            host.trapFloorFloorPlan = null;
            // FLOORS-1: while the next floor is being dealt, every mode's setup is that smaller floor.
            int floorIndex = Math.Min(
                Math.Max(0, host.trapFloorNextFloorIndex),
                Math.Min(TrapFloorTemplateFactory.FloorCountFor(gameDefinition.Grid), DealRecipe(0).FloorCount) - 1);

            // LAYOUT-1: dealt with the players' table layout (the one being arranged, else the saved one).
            TrapFloorTableLayout tableLayout = LayoutForDeal();
            // SETUP-1: the game's default table setup (its Table Setup asset), else the built-in places.
            TrapFloorTableSetup tableSetup = TableSetup();
            for (int i = 0; i < gameDefinition.Modes.Count; i++)
            {
                // Owner, 2026-11-04: the mode's Keys and exits, the difficulty's mix, or the players' floor deck.
                TrapFloorFloorRecipe recipe = DealRecipe(floorIndex, gameDefinition.Modes[i].StableId, content.PlayerDecks);
                host.trapFloorDealtAvatars = host.trapFloorCarriedAvatars; // P8A: what joined computers deal with too
                TrapFloorTemplateDefinition template;
                try
                {
                    template = TrapFloorTemplateFactory.CreateStandardFourPlayer(
                        host.authoritativeRandomValueSource,
                        gameDefinition,
                        gameDefinition.Modes[i].StableId,
                        host.GetConsoleLayout(),
                        floorIndex,
                        tableLayout,
                        DealPlayerCount,
                        tableSetup,
                        host.trapFloorCarriedAvatars, // D3
                        recipe);
                }
                catch (Exception exception) when (tableLayout != null || tableSetup != null)
                {
                    // A layout that no longer fits never stops a deal: the default places are used.
                    Debug.LogWarning($"[Layout] The table layout or the table setup could not be used ({exception.Message}); the built-in places are used.");
                    host.ShowMessage(tableLayout != null
                        ? "The saved table layout could not be used here, so the default layout is used."
                        : "The table setup does not fit, so the built-in places are used.");
                    tableLayout = null;
                    tableSetup = null;
                    template = TrapFloorTemplateFactory.CreateStandardFourPlayer(
                        host.authoritativeRandomValueSource,
                        gameDefinition,
                        gameDefinition.Modes[i].StableId,
                        host.GetConsoleLayout(),
                        floorIndex,
                        null,
                        DealPlayerCount,
                        null,
                        host.trapFloorCarriedAvatars, // D3
                        recipe);
                }

                host.availableTrapFloorTemplates.Add(template.Template.Id, template);
                registrations.Add(new GameTemplateRegistration(template.Template, template.ContentCatalog));
            }

            host.templatesRuleSet = rules;
            return registrations;
        }

        public void OnTableReady()
        {
            RefreshNeutralizedTrapPresentation();
            RefreshMovementAssistancePresentation();
        }

        public void TickEarly()
        {
            UpdateTurnOrderRule(); // IMP-1
            CompletePendingLandingFlip();
            ShowFloorEndReachedElsewhere(); // FLOOREND-GUEST
            TickOutPawnsOffBoard(); // OUT-PAWN-OFF
            DiscardUsedAbility();
            TickBuyPhase(); // rules v1.151126: the deal of each Buy Phase (offline, or the host)
            TickBlindBuyer(); // to-do 26: a Blind buyer's Done Buying (Full), or a reminder
            TickTilePickClick(); // Safe Search, Arm and Disarm: a click on a lit tile picks it
            GiveChosenAvatarsTheirAbilities(); // D2/D3
            TickAvatarDraft(); // P8A: Full, each player picks an Avatar from a popup
            DealArrangedBoardIfPlaced();
        }

        public void TickLate()
        {
            TickTurnFlow(); // R4: a next deal a joined computer asked for (one field check)
            host.RefreshBoardCardBacksIfRoundChanged(); // the floor's backs change with the round
            // CRANE-1 first: while the Crane waits for its roll, the floor dice belong to it (owner, 2026-10-30: the
            // Crane roll was taken as a collapse roll and showed the collapse popup).
            TickAskedCraneOnThisScreen(); // R2/R3: a roll asked for this screen's player by the host
            CompleteCraneRollIfSettled();
            FlushCraneLanding(false); // owner, 2026-12-23: the Crane's tile turns over once its pawn has arrived
            CompleteRemoteOwedMoveIfReached(); // R2/R3: the host, for a joined player's owed move made by hand
            TickFallAsks(); // owner, 2026-12-23: Full's "use your Insurance / Lasso?" and its answer
            if (IsCraneRollAsked) return;
            CompletePhysicalFloorfallIfSettled();
            ArmFloorCollapseForFloorTurn(); // COLLAPSE-3
            ArmBlindDirectionForTurn(); // DICE-2
            CompletePhysicalFloorCollapseIfSettled();
            CompletePhysicalBlindDirectionIfSettled();
        }

        public string StatusText() => CurrentStatusText();

        int IGameCartridge.StatusUiSignature() => StatusUiSignature();

        public void RenderStatusUi() => RenderTrapFloorStatusUi();

        public void RefreshStatusUi() => RefreshTrapFloorStatusUi();

        void IGameCartridge.RefreshShopEntry() => RefreshShopEntry();

        public void AddHintHelpers() => AddTrapFloorHintHelpers();

        public void OnConsoleCardInteraction(IConsoleCardInteraction interaction, ConsoleCardBehavior behavior) =>
            HandleTrapFloorConsoleCardInteractionAccepted(interaction, behavior);

        public bool TryShowContextMenu(ContextMenuMode mode)
        {
            switch (mode)
            {
                case ContextMenuMode.BoardPiece:
                    ShowFloorCardContextMenu();
                    return true;
                case ContextMenuMode.GamePendingCard:
                    ShowPendingFloormasterCardContextMenu();
                    return true;
                default:
                    return false;
            }
        }

        bool IGameCartridge.IsAssistedControllerDeck(ContainerId containerId) => IsAssistedControllerDeck(containerId);
    }
}
