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
    /// Rules v1.151126 Buy Phase (owner's choices, 2026-11-16):
    /// <list type="bullet">
    /// <item>Before round 1 of every floor and after every collapse, every player still in buys at the same time. The
    /// player who plays next is kept; nobody has the turn until everyone has pressed Done Buying.</item>
    /// <item>The computer that deals (offline, or the host) collects every Console Card (spent and unspent), shuffles
    /// the shared deck, deals 10 to each player still in and shuffles the used Abilities back into the Ability deck.
    /// In Free nothing is done for the players: they do it by hand.</item>
    /// <item>Each player draws 3 Abilities, buys what they can pay for, and presses Done Buying: the rest of their draw
    /// goes back into the Ability deck. Online each player buys on their own computer; a computer that plays several
    /// seats has them buy one after another, in turn order (<see cref="BuyerId"/>).</item>
    /// <item>During player turns nothing is drawn (Full refuses a hand draw from the Console deck).</item>
    /// </list>
    /// Event-time; the tick costs a few field checks on idle frames and allocates nothing.
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        internal bool IsBuyPhase => host.trapFloorTurnState != null && host.trapFloorTurnState.IsBuyPhase;

        /// <summary>
        /// The player buying on this computer now: in the Buy Phase the first player in turn order who plays here and has
        /// not finished buying (empty when none); outside it the turn player.
        /// </summary>
        internal PlayerId BuyerId
        {
            get
            {
                TrapFloorTurnState turn = host.trapFloorTurnState;
                if (turn == null) return PlayerId.Empty;
                if (!turn.IsBuyPhase) return turn.ActivePlayerId;
                for (int i = 0; i < turn.PlayerOrder.Count; i++)
                {
                    PlayerId player = turn.PlayerOrder[i];
                    if (turn.IsBuyingPlayer(player) && host.IsPlayerOnThisComputer(player)) return player;
                }

                return PlayerId.Empty;
            }
        }

        // A step in which the buyer here may pay for something: their own turn, or the Buy Phase.
        internal bool IsBuyingStep =>
            host.trapFloorTurnState != null
            && !host.trapFloorTurnState.IsCurrentFloorFailed
            && (host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                || host.trapFloorTurnState.Phase == TrapFloorTurnPhase.BuyPhase);

        // The player the status card shows in the Buy Phase: the buyer here, else the player who plays next.
        private PlayerId BuyPhaseCardPlayer()
        {
            PlayerId buyer = BuyerId;
            return buyer.IsEmpty ? host.trapFloorTurnState.NextPlayerId : buyer;
        }

        private string BuyPhaseText()
        {
            if (AvatarChoicePending()) return "BUY PHASE - CHOOSE AVATARS FIRST"; // AVATAR-FIRST
            PlayerId buyer = BuyerId;
            if (buyer.IsEmpty) return "BUY PHASE - WAITING FOR THE OTHERS";
            return host.TryGetSeatIndex(buyer, out int seatIndex)
                ? $"BUY PHASE - {PlayerColorName(seatIndex)} BUYING"
                : $"BUY PHASE - {FormatPlayerName(buyer).ToUpperInvariant()} BUYING";
        }

        // The status card's step line (its first word names the HUD's step: "Buy" → SHOP PHASE).
        private string BuyPhaseGuidanceText()
        {
            if (AvatarChoicePending()) return "Choose your Avatar first (or Later); the Buy Phase starts when every player has chosen."; // AVATAR-FIRST
            if (IsFloorSetupOpen) return FloorSetupStatusText(); // stage 2
            PlayerId buyer = BuyerId;
            if (buyer.IsEmpty)
                return $"Buy Phase: you are done. Waiting for the others to finish buying; then {FormatPlayerName(host.trapFloorTurnState.NextPlayerId)} plays.";

            PendingControllerPurchaseState payment = host.pendingControllerPurchaseState;
            if (payment != null && payment.IsActive && payment.PlayerId == buyer)
            {
                if (payment.IsPaymentComplete) return "PAYMENT READY — Confirm Payment";
                return $"{PaymentVerb(payment)} {FindPurchaseDisplayName(payment.PurchasedCardDefinitionStableId).ToUpperInvariant()} — Place the chosen cards in your Console";
            }

            string name = FormatPlayerName(buyer);
            return IsAbilityBuyingOpen()
                ? $"Buy a drawn Ability you can pay for, then Done Buying\n{name} is buying"
                : $"Buy Phase: draw {AbilityOfferSize} Abilities (turn menu, or right-click the Ability deck), buy any you can pay for, then Done Buying\n{name} is buying";
        }

        // The turn menu in the Buy Phase.
        private void AddBuyPhaseActions(List<PopupActionOption> actions)
        {
            AddFloorSetupActions(actions); // stage 2: the players lay the floor out first
            PlayerId buyer = BuyerId;
            PendingControllerPurchaseState payment = host.pendingControllerPurchaseState;
            bool purchasePending = !buyer.IsEmpty && payment != null && payment.IsActive && payment.PlayerId == buyer;
            if (purchasePending)
            {
                actions.Add(new PopupActionOption("Confirm Payment", payment.IsPaymentComplete, ConfirmPendingActionAbilityPurchase));
                actions.Add(new PopupActionOption("Cancel Payment", true, CancelPendingActionAbilityPurchase));
            }
            else if (!buyer.IsEmpty && AvatarChoicePending())
            {
                actions.Add(new PopupActionOption("Choose your Avatar first (or Later)", false, () => { })); // AVATAR-FIRST
            }
            else if (!buyer.IsEmpty)
            {
                // Designer feedback 08 (2026-12-26): DRAW 3 ABILITY CARDS sits beside Done Buying: one press draws and opens
                // the purchase window. Once drawn it reopens the same draw while some is left, then stays greyed for the
                // rest of this Buy Phase (no second draw).
                if (TryGetAbilityOfferAction(out string drawLabel)) actions.Add(new PopupActionOption(drawLabel, true, OpenAbilityOffer));
                else if (!PlayAssist.IsFree) actions.Add(new PopupActionOption(AbilityDrawButtonLabel, false, () => { }));
                actions.Add(new PopupActionOption(BuyersHereCount() > 1 ? $"Done Buying ({FormatPlayerName(buyer)})" : "Done Buying", true, FinishBuying));
            }
            else
            {
                actions.Add(new PopupActionOption("Waiting for the others to buy", false, () => { }));
            }

            AddManualEndFloor(actions); // Free: the players end the floor by hand (owner, 2026-11-05)
        }

        internal string AbilityDrawButtonLabel => $"Draw {AbilityOfferSize} Ability Cards";

        private int BuyersHereCount()
        {
            TrapFloorTurnState turn = host.trapFloorTurnState;
            int count = 0;
            for (int i = 0; turn != null && i < turn.PlayerOrder.Count; i++)
            {
                if (turn.IsBuyingPlayer(turn.PlayerOrder[i]) && host.IsPlayerOnThisComputer(turn.PlayerOrder[i])) count++;
            }

            return count;
        }

        // ---------- Done Buying ----------

        // The buyer here is done: what is left of their own draw goes back into the Ability deck, then every computer
        // marks them done (the host replays it). The last one done starts the coming player's turn.
        internal void FinishBuying()
        {
            host.ContextMenus.CloseContextMenu();
            PlayerId buyer = BuyerId;
            if (!IsBuyPhase || buyer.IsEmpty) return;
            if (AvatarChoicePending())
            {
                host.ShowMessage("Choose your Avatar first (or Later)."); // AVATAR-FIRST
                return;
            }

            if (IsPaymentBlocking())
            {
                host.ShowMessage("Finish or cancel the current payment first.");
                return;
            }

            host.runtimeUi?.CloseActionAbilityPurchase();
            SyncDrawWithTable();
            bool ownDraw = IsAbilityOfferTurn() && abilityOfferPlayer == buyer && dealtOffer.Count > 0;
            TrapFloorTurnAdvanceResult result;
            bool askedOfHost;
            host.SessionService.BeginUndoBatch();
            try
            {
                // Rules v1.151126: "Immediately return all unbought Ability Cards from the offer to the Ability Deck."
                if (ownDraw) ReturnDealtOffer(buyer, false);
                result = host.TableAuthority.Submit<TrapFloorFinishBuyingCommand, TrapFloorTurnAdvanceResult>(
                    new TrapFloorFinishBuyingCommand(host.CreateCommandContext(buyer)));
                askedOfHost = SentToHost; // R4 (doc 78): a joined computer's Done Buying is the host's to run
            }
            finally
            {
                host.SessionService.EndUndoBatch();
            }

            ForgetAbilityOffer();
            if (askedOfHost)
            {
                RefreshTrapFloorStatusUi(); // what it means for the table is said when it comes back (OnBuyingFinished)
                return;
            }

            if (!result.Succeeded && result.Error == TrapFloorTurnAdvanceError.FloorSetupPending)
            {
                host.ShowMessage("Done Buying cannot end the Buy Phase yet: set up the floor first (lay every tile, then Floor set up — Done).");
                RefreshTrapFloorStatusUi();
                return;
            }

            if (!result.Succeeded && result.Error != TrapFloorTurnAdvanceError.None)
            {
                host.ShowMessage($"Done Buying was refused: {result.Error}.");
                RefreshTrapFloorStatusUi();
                return;
            }

            ShowBuyPhaseProgress(buyer);
            RefreshTrapFloorStatusUi();
        }

        // To-do 26 (owner, 2026-12-19), changed by BLINDUI (owner, 2026-12-21): once the Buy Phase is dealt, the computer
        // that plays a Blind buyer says once that they get no Console Cards but may still Draw 3 Abilities and buy (Full
        // and Reminders; Free leaves it to the players). Each frame: a few field checks, no allocation.
        private PlayerId blindBuyerHandled;
        private int blindBuyerHandledRound = -1;
        private MatchId blindBuyerHandledMatch;

        internal void TickBlindBuyer()
        {
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (turn == null
                || host.matchState == null
                || PlayAssist.IsFree
                || !turn.IsBuyPhase
                || !turn.IsBuyPhaseDealt
                || host.trapFloorAbilityResolutionState == null
                || host.undoTransactionInProgress
                || host.rebuildingFromUndo
                || (host.ReplicatedIfMade != null && host.ReplicatedIfMade.Replaying))
            {
                return;
            }

            PlayerId buyer = BuyerId;
            if (buyer.IsEmpty
                || (buyer == blindBuyerHandled
                    && turn.CurrentRound == blindBuyerHandledRound
                    && host.matchState.Id.Equals(blindBuyerHandledMatch))
                || !host.trapFloorAbilityResolutionState.TryGetBlindStatus(buyer, turn.CurrentRound, out _)
                || AvatarChoicePending()
                || IsPaymentBlocking())
            {
                return;
            }

            blindBuyerHandled = buyer;
            blindBuyerHandledRound = turn.CurrentRound;
            blindBuyerHandledMatch = host.matchState.Id;
            // BLINDUI (owner, 2026-12-21: "a Blind player cannot Draw 3 Abilities" is a bug): Done Buying is no longer
            // pressed for them. The Blind rule stops only the Console Cards (the deal skips them); Draw 3 Abilities and
            // its buy window work as for anyone, they pay with Console Cards they still hold, if any.
            if (PlayAssist.Level == PlayAssistLevel.Full)
            {
                host.FeedbackLine($"BLIND — {FormatPlayerName(buyer)} is dealt no Console Cards this round, but may still Draw 3 Abilities and buy with Console Cards already held.", FeedbackSeverity.Warning);
                return;
            }

            host.FeedbackLine($"Reminder: BLIND — the Blind Trap says {FormatPlayerName(buyer)} gets no Console Cards this round (Reminders deals them anyway). Draw 3 Abilities works as usual.", FeedbackSeverity.Warning);
        }

        // Every computer: what the last Done Buying means for the table (the next buyer here, or the turn that begins).
        private void ShowBuyPhaseProgress(PlayerId finished)
        {
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (turn == null) return;
            if (!turn.IsBuyPhase)
            {
                PlayerId next = turn.ActivePlayerId;
                UnityEngine.Debug.Log($"[Phase] Buy Phase over: round {turn.CurrentRound}, {FormatPlayerName(next)}'s turn."); // DIAG-1
                // TURN-CUE: a notice on every computer (an Info line can be hidden by the Feel settings), so nobody misses
                // that the turns began and whose turn it is.
                host.ShowNotice($"Everyone has bought. {FormatPlayerName(next).ToUpperInvariant()}'S TURN{PlayerEffectChips(next)}: move or use an Ability.");
                return;
            }

            PlayerId buyerHere = BuyerId;
            host.ShowMessage(buyerHere.IsEmpty
                ? $"{FormatPlayerName(finished)} finished buying. Waiting for the others."
                : $"{FormatPlayerName(finished)} finished buying. {FormatPlayerName(buyerHere)}: draw {AbilityOfferSize} Abilities, buy, then Done Buying.");
        }

        // A Done Buying made on another computer (replayed here).
        private void OnBuyingFinished(TrapFloorFinishBuyingCommand command, TrapFloorTurnAdvanceResult result)
        {
            if (!host.ViewSync.Ready || !host.Replicated.Replaying) return;
            ShowBuyPhaseProgress(command.Context.RequestedByPlayerId);
            RefreshTrapFloorStatusUi();
        }

        // Host check: a joined computer finishes buying, and buys, only for its own player.
        private bool HostAllowsBuyPhaseCommand(object command, PlayerId sender)
        {
            PlayerId requester;
            switch (command)
            {
                case TrapFloorFinishBuyingCommand finish:
                    requester = finish.Context.RequestedByPlayerId;
                    if (requester == sender && AvatarChoicePending())
                    {
                        hostRefusal = "The host refused that: Avatars are still being chosen."; // AVATAR-FIRST
                        return false;
                    }

                    break;
                case TrapFloorAvatarLaterCommand later: requester = later.Context.RequestedByPlayerId; break; // AVATAR-FIRST
                case TrapFloorBuyFromShopCommand buy: requester = buy.Context.RequestedByPlayerId; break;
                case TrapFloorArrangeFloorCommand _:
                    // Stage 2: the host's own player passes (the host's commands meet this same check, audit A2).
                    if (host.IsPlayerOnThisComputer(sender)) return true;
                    hostRefusal = "The host refused that: only the host sets up the floor."; // stage 2
                    return false;
                default: return true;
            }

            if (requester == sender) return true;
            hostRefusal = "The host refused that: you can only buy for yourself.";
            return false;
        }

        // ---------- opening and dealing ----------

        // After a collapse (End Floor Turn ran here: offline, or on the host), in the same Undo step as the turn change.
        // R4 (doc 78): a command of the table's stream (TrapFloorTurnStepKind.OpenBuyPhase), made in the name of the
        // seat that ended the floor turn.
        private void OpenBuyPhaseAfterCollapse(PlayerId inTheNameOf)
        {
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (turn == null || turn.IsCurrentFloorFailed || turn.Phase != TrapFloorTurnPhase.PlayerTurn) return;
            TurnStep(TrapFloorTurnStepKind.OpenBuyPhase, inTheNameOf);
        }

        // The computer that collects and deals: offline, or the host (a joined computer gets the result as commands).
        private bool IsDealingComputer =>
            !(host.HasOnline && (host.Online.IsJoinedSharedClient || host.Online.IsPrivateGuest));

        private MatchId buyPhaseSeenMatch;
        private int buyPhaseSeenRound = -1;
        private PlayerId buyPhaseSeenNext;
        private bool buyPhaseSeen;
        private bool buyPhaseNoticeWaitsForAvatars; // AVATAR-FIRST
        private bool buyPhaseAvatarsPendingShown; // AVATAR-BAR
        private bool buyPhaseDealLogged; // QA F2

        // TickEarly: notices a Buy Phase that just opened (here or on the host), and deals it once on the dealing computer.
        internal void TickBuyPhase()
        {
            TrapFloorTurnState turn = host.trapFloorTurnState;
            if (turn == null || host.matchState == null || !turn.IsBuyPhase)
            {
                buyPhaseDealLogged = false;
                buyPhaseSeen = false;
                buyPhaseNoticeWaitsForAvatars = false;
                buyPhaseAvatarsPendingShown = false;
                return;
            }

            if (!buyPhaseSeen
                || buyPhaseSeenRound != turn.CurrentRound
                || buyPhaseSeenNext != turn.NextPlayerId
                || !buyPhaseSeenMatch.Equals(host.matchState.Id))
            {
                buyPhaseSeen = true;
                buyPhaseSeenRound = turn.CurrentRound;
                buyPhaseSeenNext = turn.NextPlayerId;
                buyPhaseSeenMatch = host.matchState.Id;
                buyPhaseDealLogged = false; // QA F2: a new Buy Phase is logged again
                OnBuyPhaseOpened();
            }

            // AVATAR-FIRST (owner, 2026-11-26): the notice, then the deal, wait until every seat has locked an Avatar or pressed Later.
            // AVATAR-BAR (two-copy test, 2026-11-27): the round bar is refreshed whenever the wait for the Avatars starts or ends
            // (a joined computer is released by the host's deal, which arrives with the table, not through this flag); it
            // kept "CHOOSE AVATARS FIRST" with the cards dealt.
            bool avatarsPending = AvatarChoicePending();
            if (avatarsPending != buyPhaseAvatarsPendingShown)
            {
                buyPhaseAvatarsPendingShown = avatarsPending;
                if (!avatarsPending && buyPhaseNoticeWaitsForAvatars)
                {
                    buyPhaseNoticeWaitsForAvatars = false;
                    AnnounceBuyPhase();
                }

                RefreshTrapFloorStatusUi();
            }

            // QA F2 (2026-12-22: the guest's log missed the Buy Phase line): every computer writes the deal into its own log
            // once the table says it was dealt (it was written only on the dealing computer).
            if (turn.IsBuyPhaseDealt && !buyPhaseDealLogged && !PlayAssist.IsFree && host.trapFloorTemplate != null)
            {
                buyPhaseDealLogged = true;
                host.GameplayLog($"Buy Phase: each player's Console deck was shuffled and {host.trapFloorTemplate.GameDefinition.ControllerConfiguration.MaximumHandSize} cards were dealt to each player from it.");
            }

            if (turn.IsBuyPhaseDealt
                || avatarsPending
                || !IsDealingComputer
                || host.undoTransactionInProgress
                || host.rebuildingFromUndo
                || host.trapFloorTemplate == null
                || !host.ViewSync.Ready)
            {
                return;
            }

            DealBuyPhase(turn);
        }

        // On every computer: a new Buy Phase. Nothing of an earlier draw is this phase's (the offer is forgotten here; the
        // dealing computer puts any card still lying out back into the deck).
        private void OnBuyPhaseOpened()
        {
            ForgetAbilityOffer();
            if (AvatarChoicePending())
            {
                buyPhaseNoticeWaitsForAvatars = true; // AVATAR-FIRST: announced once the Avatars are chosen
                RefreshTrapFloorStatusUi();
                return;
            }

            AnnounceBuyPhase();
        }

        private void AnnounceBuyPhase()
        {
            PlayerId buyer = BuyerId;
            if (buyer.IsEmpty) return;
            host.FeedbackLine(
                $"BUY PHASE — {FormatPlayerName(buyer)}: draw {AbilityOfferSize} Abilities (turn menu, or right-click the Ability deck), "
                    + "buy any you can pay for, then Done Buying.",
                FeedbackSeverity.Info);
            RefreshTrapFloorStatusUi();
        }

        private void ForgetAbilityOffer()
        {
            abilityOffer.Clear();
            dealtOffer.Clear();
            abilityOfferTurnState = null;
            abilityOfferRound = -1;
            abilityOfferPlayer = PlayerId.Empty;
            pendingDeckCardId = TabletopObjectId.Empty;
        }

        // Once per Buy Phase, on the dealing computer, folded into the step that opened the phase (one Undo step).
        private void DealBuyPhase(TrapFloorTurnState turn)
        {
            TurnStep(TrapFloorTurnStepKind.MarkBuyPhaseDealt, PlayerId.Empty); // first: nothing below runs twice (R4: a command)
            if (host.IsOnlineTable && !turn.IsBuyPhaseDealt) return; // a shared table's door did not take it: nothing is dealt
            if (PlayAssist.IsFree)
            {
                KeepBuyPhaseInUndoStep();
                host.FeedbackLine(
                    "BUY PHASE (Free): collect every Console Card into its own player's Console deck, shuffle each deck and deal 10 to each player from their own; put the "
                        + "used Abilities back into the Ability deck. Then each player draws 3 Abilities, buys, and presses Done Buying.",
                    FeedbackSeverity.Info);
                return;
            }

            int usedBack = 0;
            int collected = 0;
            int dealtPlayers = 0;
            host.SessionService.BeginUndoAmend();
            try
            {
                ReturnDealtOffer(host.localPlayerId); // a draw still lying out goes back (the Ability deck is then shuffled)
                ForgetAbilityOffer();
                usedBack = ReturnUsedAbilitiesToDeck();
                // Owner, 2026-12-26: every player has their own Console deck; each card goes back into its own deck.
                collected = CollectConsoleCards();
                for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
                {
                    ContainerId deckId = host.trapFloorTemplate.Players[i].ControllerDeckId;
                    if (host.matchState.Containers.TryGetValue(deckId, out ContainerState consoleDeck) && consoleDeck.Count > 1)
                        host.ShuffleDeckWithoutShow(deckId); // DEAL-SHUFFLE: no riffle mid-table
                }

                dealtPlayers = DealConsoleHands(turn);

                BeginFloorSetupIfChosen(turn); // stage 2: the players lay the floor out themselves (FloorSetup.cs)
            }
            finally
            {
                host.SessionService.EndUndoAmend();
            }

            KeepBuyPhaseInUndoStep();
            int handSize = host.trapFloorTemplate.GameDefinition.ControllerConfiguration.MaximumHandSize;
            string used = usedBack > 0 ? $" {usedBack} used Abilit{(usedBack == 1 ? "y" : "ies")} went back into the Ability deck." : string.Empty;
            host.FeedbackLine(
                $"BUY PHASE — {collected} Console Card{(collected == 1 ? string.Empty : "s")} collected into their players' decks and shuffled; "
                    + $"{handSize} dealt to {dealtPlayers} player{(dealtPlayers == 1 ? string.Empty : "s")} from their own deck.{used}",
                FeedbackSeverity.Info);
            RefreshTrapFloorStatusUi(); // QA F2: the log line is written on every computer (TickBuyPhase)
        }

        // The dealt flag (and anything else) is kept in the Undo step that opened the phase.
        private void KeepBuyPhaseInUndoStep()
        {
            if (!host.undoBatchActive && host.undoTrackedMatch == host.matchState && host.undoHistory.CurrentStateIndex >= 0
                && !host.undoTransactionInProgress)
                host.undoHistory.ReplaceCurrentState(host.SessionService.CaptureUndoSnapshot());
        }

        // Rules v1.151126: "Return used/discarded Ability Cards to the eligible Ability Deck and reshuffle."
        private int ReturnUsedAbilitiesToDeck()
        {
            ContainerId discardId = host.trapFloorTemplate.AbilityDiscardId;
            if (discardId.IsEmpty
                || !TryGetAbilityDeck(out ContainerState deck)
                || !host.matchState.Containers.TryGetValue(discardId, out ContainerState discard)
                || discard.Count == 0)
            {
                return 0;
            }

            // Owner, 2026-12-20 (DRAW3-AUDIT, "Draw 3 lists 2 of 3"): this used to move EVERY used card back, with its last
            // owner: an Avatar's starting Ability, a taken floor Ability, a used Friend and a bought copy went into the deck,
            // and a draw that dealt one of them could not list it (not the deck's own, or "already bought"). One command,
            // the same on every table, returns only the deck's own cards, nobody's and face down, and moves any other card
            // found in the deck to the discard pile (TrapFloorAbilityDeckRefill).
            List<TabletopObjectId> cards = new List<TabletopObjectId>(discard.Count);
            for (int i = 0; i < discard.Count; i++)
                if (TrapFloorTemplateFactory.IsAbilityDeckCardId(discard.GetObjectAt(i))) cards.Add(discard.GetObjectAt(i));
            var starts = host.CaptureCardTransforms(cards);
            CommandResult restocked = host.TableAuthority.Submit<TrapFloorRefillAbilityDeckCommand, CommandResult>(
                new TrapFloorRefillAbilityDeckCommand(host.CreateCommandContext()));
            int moved = restocked.Succeeded ? cards.Count : 0;
            UnityEngine.Debug.Log($"[Abilities] DRAW3-AUDIT: Buy Phase restock {(restocked.Succeeded ? "done" : "not needed")}: {moved} used deck card(s) back; deck {deck.Count}, discard {discard.Count}.");

            host.ViewSync.SyncContainer(deck.Id);
            host.ViewSync.SyncContainer(discardId);
            host.RefreshAcceptedCardFaces();
            host.AnimateCardsQueued(starts, 0.03f);
            if (moved > 0 && deck.Count > 1) host.ShuffleDeck(deck.Id);
            return moved;
        }

        // Rules v1.151126: "collect all spent and unspent Console Cards from all players" (hands, Consoles, the table).
        // Owner, 2026-12-26: into each card's own player's deck (the card's id names the seat).
        private ContainerId ConsoleDeckOf(TabletopObjectId cardId)
        {
            int seat = TrapFloorTemplateFactory.ConsoleCardSeatIndex(cardId);
            IReadOnlyList<TrapFloorPlayerSetupDefinition> players = host.trapFloorTemplate.Players;
            for (int i = 0; i < players.Count; i++)
                if (players[i].LayoutSeatIndex == seat) return players[i].ControllerDeckId;
            return players.Count > 0 ? players[0].ControllerDeckId : ContainerId.Empty;
        }

        private int CollectConsoleCards()
        {
            List<TabletopObjectId> cards = new List<TabletopObjectId>();
            foreach (KeyValuePair<TabletopObjectId, CardInstanceState> pair in host.matchState.Cards)
            {
                if (TrapFloorTemplateFactory.IsConsoleCardId(pair.Key) && pair.Value.BaseState.ContainerId != ConsoleDeckOf(pair.Key))
                    cards.Add(pair.Key);
            }

            if (cards.Count == 0) return 0;
            var starts = host.CaptureCardTransforms(cards);
            HashSet<ContainerId> emptied = new HashSet<ContainerId>();
            int moved = 0;
            for (int i = 0; i < cards.Count; i++)
            {
                if (!host.matchState.Cards.TryGetValue(cards[i], out CardInstanceState card)) continue;
                ContainerId from = card.BaseState.ContainerId;
                ContainerId consoleDeckId = ConsoleDeckOf(cards[i]);
                if (!host.matchState.Containers.ContainsKey(consoleDeckId)) continue;
                if (card.BaseState.IsUserLocked)
                    host.TableAuthority.Submit<SetObjectLockedCommand, CommandResult>(new SetObjectLockedCommand(host.CreateCommandContext(), cards[i], false));
                if (card.Face != CardFace.FaceDown)
                    host.TableAuthority.Submit<FlipCardCommand, FlipCardResult>(new FlipCardCommand(host.CreateCommandContext(), cards[i], CardFace.FaceDown));
                TransferCardResult back = host.TableAuthority.Submit<TransferCardCommand, TransferCardResult>(
                    TransferCardCommand.ToContainer(host.CreateCommandContext(), cards[i], from, consoleDeckId));
                if (!back.Succeeded) continue;
                moved++;
                if (!from.IsEmpty) emptied.Add(from);
            }

            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
                host.ViewSync.SyncContainer(host.trapFloorTemplate.Players[i].ControllerDeckId);
            foreach (ContainerId from in emptied) host.ViewSync.SyncContainer(from);
            host.RefreshAcceptedCardFaces();
            host.AnimateCardsQueued(starts, 0.02f);
            return moved;
        }

        // Rules v1.151126: "deal 10 Console Cards to each player" (each player still in, in turn order), each from their
        // own Console deck (owner, 2026-12-26). Blind in Full: the Blind Trap's "no Controller Cards this round" still
        // holds, so that player is dealt nothing.
        private int DealConsoleHands(TrapFloorTurnState turn)
        {
            int limit = host.trapFloorTemplate.GameDefinition.ControllerConfiguration.MaximumHandSize;
            int dealt = 0;
            for (int i = 0; i < turn.PlayerOrder.Count; i++)
            {
                PlayerId player = turn.PlayerOrder[i];
                if (turn.GetPlayerState(player) == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound) continue;
                if (!TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                    || !host.matchState.Containers.TryGetValue(setup.HandContainerId, out ContainerState hand)
                    || !host.matchState.Containers.TryGetValue(setup.ControllerDeckId, out ContainerState deck))
                {
                    continue;
                }

                ContainerId consoleDeckId = setup.ControllerDeckId;

                if (PlayAssist.Level == PlayAssistLevel.Full
                    && host.trapFloorAbilityResolutionState != null
                    && host.trapFloorAbilityResolutionState.TryGetBlindStatus(player, turn.CurrentRound, out _))
                {
                    host.FeedbackLine($"BLIND — {FormatPlayerName(player)} is dealt no Console Cards this round.", FeedbackSeverity.Warning);
                    continue;
                }

                int need = Math.Min(limit - hand.Count, deck.Count);
                if (need <= 0) continue;
                var starts = host.CaptureContainerCardTransforms(consoleDeckId, setup.HandContainerId);
                DrawCardsResult result = host.TableAuthority.Submit<DrawCardsCommand, DrawCardsResult>(new DrawCardsCommand(
                    host.CreateCommandContext(), // the dealing computer's own player deals (a seat played here, so it runs here)
                    consoleDeckId,
                    setup.HandContainerId,
                    need));
                if (!result.Succeeded)
                {
                    host.ApplyLayout(consoleDeckId);
                    host.ApplyLayout(setup.HandContainerId);
                    UnityEngine.Debug.LogWarning($"[BuyPhase] Dealing to {FormatPlayerName(player)} was refused: {result.Error}.");
                }
                else
                {
                    dealt++;
                }

                host.presentationTransitions.AnimateCardsFromCurrentResults(
                    starts,
                    result.Succeeded ? host.handReflowDuration : host.returnDuration,
                    result.Succeeded ? 0.035f : 0f);
            }

            return dealt;
        }

        // Full (rules v1.151126): a player's own draw from the Console deck during turns is refused; the Buy Phase deals
        // the hands.
        internal bool RefusesTurnDraw(PlayerId drawer, ContainerId source)
        {
            if (PlayAssist.Level != PlayAssistLevel.Full || drawer.IsEmpty || host.trapFloorTemplate == null || !IsControllerDeck(source))
                return false;
            bool here = host.IsPlayerOnThisComputer(drawer) && (host.ReplicatedIfMade == null || !host.ReplicatedIfMade.Replaying);
            if (here) host.FeedbackLine("Full: Console Cards are dealt in the Buy Phase (10 each); nothing is drawn during turns.", FeedbackSeverity.Warning);
            return true;
        }
    }
}
