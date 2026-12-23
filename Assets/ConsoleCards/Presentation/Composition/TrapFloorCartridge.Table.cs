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
    /// The Trap Floor cartridge's side of the contract added in CART-1b (doc 30 §A4): its templates and seat
    /// context, building and clearing its state on the table, its commands, its seats and turns, its floor tiles
    /// (look, menu, inspect text) and its Undo state. The code moved here from the table's own files.
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        // The seats of the table in play, made once when the table is built from a template (never per frame).
        private readonly List<CartridgeSeat> seats = new List<CartridgeSeat>(4);

        // ---------- templates and seat context ----------

        public bool TryGetTemplateSetup(GameTemplateId templateId, out object setup)
        {
            if (host.availableTrapFloorTemplates.TryGetValue(templateId, out TrapFloorTemplateDefinition template))
            {
                setup = template;
                return true;
            }

            setup = null;
            return false;
        }

        // Each template is one mode ("Trap Floor — Easy").
        public void ListTemplates(List<GameTemplateId> templates, List<string> modeNames)
        {
            foreach (KeyValuePair<GameTemplateId, TrapFloorTemplateDefinition> pair in host.availableTrapFloorTemplates)
            {
                templates.Add(pair.Key);
                string mode = pair.Value.ActiveMode != null ? pair.Value.ActiveMode.DisplayName : string.Empty;
                modeNames.Add(string.IsNullOrWhiteSpace(mode) ? pair.Value.Template.DisplayName : mode);
            }
        }

        public void ForgetTemplates() => host.availableTrapFloorTemplates.Clear();

        public TemplateContext CreateTemplateContext(TabletopSession session, object setup, PlayerId requestingPlayerId)
        {
            if (!(setup is TrapFloorTemplateDefinition template))
            {
                throw new ArgumentException("The setup is not a Trap Floor template.", nameof(setup));
            }

            return host.CreateTrapFloorTemplateContext(session, template, requestingPlayerId);
        }

        // A changed setting or a deck of yours must still fill the floor: the game is set up once, off the table.
        public void CheckSetUp(GameDefinitionData data, string modeStableId)
        {
            // Owner, 2026-11-17: a floor deck rule must fit every floor size it names (up to 4 Keys and 2 Exits), and
            // every floor is set up once with this difficulty's deck (so a rule asking for more cards than exist is refused).
            TrapFloorTemplateFactory.CheckFloorDeckRules(data, modeStableId, FreeForAllKeyCount);
            TrapFloorTemplateFactory.CreateStandardFourPlayer(
                new SystemRandomValueSource(), data, modeStableId, host.GetConsoleLayout(), 0, null, DealPlayerCount,
                recipe: DealRecipe(0));
            int floors = Math.Min(TrapFloorTemplateFactory.FloorCountFor(data.Grid), DealRecipe(0).FloorCount);
            TrapFloorTemplateFactory.CheckFloorDeckDeal(() =>
            {
                for (int floor = 0; floor < floors; floor++)
                {
                    TrapFloorTemplateFactory.CreateStandardFourPlayer(
                        new SystemRandomValueSource(), data, modeStableId, host.GetConsoleLayout(), floor, null, DealPlayerCount,
                        recipe: DealRecipe(floor, modeStableId));
                }
            });
        }

        // ---------- how many players (PLACE-1) ----------

        // 0: not chosen yet, the game's most players (4).
        private int dealPlayerCount;

        public int MinimumDealPlayers =>
            Math.Max(1, Math.Min(Game != null ? Game.MinimumPlayers : TrapFloorTemplateFactory.StandardPlayerCount, TrapFloorTemplateFactory.StandardPlayerCount));

        public int MaximumDealPlayers =>
            Math.Max(MinimumDealPlayers, Math.Min(Game != null ? Game.MaximumPlayers : TrapFloorTemplateFactory.StandardPlayerCount, TrapFloorTemplateFactory.StandardPlayerCount));

        public int DealPlayerCount =>
            dealPlayerCount <= 0 ? MaximumDealPlayers : Math.Max(MinimumDealPlayers, Math.Min(dealPlayerCount, MaximumDealPlayers));

        public void ChooseDealPlayerCount(int count)
        {
            dealPlayerCount = Math.Max(MinimumDealPlayers, Math.Min(count, MaximumDealPlayers));
        }

        // Sets the game up once, off the table, with the chosen deck. Null when it works, else what went wrong.
        public string TrialChosenDeck(GameTemplateId templateId)
        {
            if (!host.availableTrapFloorTemplates.TryGetValue(templateId, out TrapFloorTemplateDefinition template)) return null;
            host.RulesCardPanel.EnsureHouseRulesLoaded();
            GameContent content = BuildTrapFloorContent(true);
            try
            {
                GameDefinitionData data = content.ToData(host.RulesCardPanel.PlayRuleSet); // STAGE-3
                TrapFloorTemplateFactory.CreateStandardFourPlayer(
                    new SystemRandomValueSource(), data, template.ActiveMode.StableId, host.GetConsoleLayout(), 0, null, DealPlayerCount,
                    recipe: DealRecipe(0));
                return null;
            }
            catch (Exception exception)
            {
                return exception.Message;
            }
            finally
            {
                content.Destroy();
            }
        }

        // ---------- building and clearing the table ----------

        public void UseTemplate(TemplateContext context)
        {
            host.trapFloorTemplate = context.GameSetup as TrapFloorTemplateDefinition
                ?? throw new InvalidOperationException("The table's setup is not a Trap Floor template.");
            // STAGES-1: a first floor starts the stage asked for (a new game: Stage 1); later floors keep the stage.
            if (host.trapFloorTemplate.FloorIndex == 0) host.trapFloorStageIndex = Math.Max(0, host.trapFloorNextStageIndex);
            seats.Clear();
            IReadOnlyList<TrapFloorPlayerSetupDefinition> players = host.trapFloorTemplate.Players;
            for (int i = 0; i < players.Count; i++)
            {
                seats.Add(SeatFor(players[i]));
            }
        }

        // A player's seat as the table sees it; its Console's home is where the template puts it (CART-1c).
        private CartridgeSeat SeatFor(TrapFloorPlayerSetupDefinition player)
        {
            TabletopPose home = host.trapFloorTemplate != null
                && host.trapFloorTemplate.PlayerLayout.TryGetSeat(player.LayoutSeatIndex, out PlayerSeatLayoutEntry layoutSeat)
                    ? TrapFloorTemplateFactory.ConsolePoseFor(layoutSeat, TableSetup())
                    : TabletopPose.Default;
            return new CartridgeSeat(
                player.LayoutSeatIndex,
                player.SeatId,
                player.HandContainerId,
                player.ControllerDeckId,
                player.ActionAbilityAreaContainerId,
                player.PawnId,
                home);
        }

        public void ValidateConfiguration() =>
            RequireReference(host.trapFloorGameDefinition, nameof(host.trapFloorGameDefinition));

        public void BuildRules() => host.BuildTrapFloorRevealRuntime();

        public void BuildServices() => host.BuildFloorfallRuntime();

        public void OnObjectViewsBound() => HoldWaitingLandingTileView();

        // Trap Floor's commands at the table's door, and the views that follow the ones that grant a card.
        public void AttachToAuthority(LocalTableAuthority authority)
        {
            authority.Register<TrapFloorBeginCollapseCommand, TrapFloorCollapseResult>(
                command => host.trapFloorCollapseUseCase.Begin(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorResolveCollapseCommand, TrapFloorCollapseResult>(
                command => host.trapFloorCollapseUseCase.ResolveSettled(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorRevealFloorCommand, TrapFloorRevealFloorResult>(
                command => host.trapFloorRevealFloorUseCase.Execute(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorClaimKeyCommand, TrapFloorObjectiveResult>(
                command => host.trapFloorObjectiveUseCase.ClaimKey(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorAttemptEscapeCommand, TrapFloorObjectiveResult>(
                command => host.trapFloorObjectiveUseCase.AttemptEscape(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorTakePrizeCommand, TrapFloorTakePrizeResult>(
                command => host.trapFloorTakePrizeUseCase.Execute(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorCollectPrizeCommand, TrapFloorTakePrizeResult>( // PRIZE-2
                command => host.trapFloorTakePrizeUseCase.CollectTakenPrize(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorRefillAbilityDeckCommand, CommandResult>( // TABLE-1: used Abilities back, nobody's
                command => TrapFloorAbilityDeckRefill.Execute(host.matchState, host.trapFloorTemplate, command), result => result.Succeeded);
            authority.Register<TrapFloorBuyFromShopCommand, TrapFloorBuyFromShopResult>(
                command =>
                {
                    TrapFloorBuyFromShopResult bought = host.trapFloorShopUseCase.Execute(host.matchState, command);
                    // Owner, 2026-12-15: a spent Insurance bought again (after the discard pile and the deck) is usable again.
                    if (bought.Succeeded) host.trapFloorAbilityResolutionState?.NoteCardBought(command.SourceCardId);
                    return bought;
                },
                result => result.Succeeded);

            // AUTH-EFFECTS (owner, 2026-11-06): the Trap and Ability steps a player's own computer used to run on its copy
            // of the rules state and push. Each is a command now: it runs here at once, and the host replays it against
            // its own table (TrapFloorCartridge.HostRules.cs) before anyone else gets it.
            authority.Register<TrapFloorApplyTrapCommand, TrapFloorTurnAdvanceResult>(
                command => EffectExecutor().ApplyTrap(host.matchState, command), result => result.Succeeded);
            // R2/R3 (doc 78): a Crane launches only with the roll recorded for it while the dice still lie as recorded; the
            // Blind direction is read only from the d4 asked for, once it lies still with a state newer than the ask.
            authority.Register<TrapFloorLaunchTrapCommand, TrapFloorLaunchResult>(
                command => UsesLegacyRuleChains // a private development session: as before (review R8)
                    ? EffectExecutor().LaunchTrap(host.matchState, command)
                    : EffectExecutor().LaunchTrapWithRecordedRoll(host.matchState, command),
                result => result.Succeeded);
            authority.Register<TrapFloorRollBlindDirectionCommand, TrapFloorBlindDirectionRollResult>(
                command => UsesLegacyRuleChains
                    ? EffectExecutor().RollBlindDirection(host.matchState, command)
                    : EffectExecutor().RollBlindDirectionAsAsked(host.matchState, command),
                result => result.Succeeded);
            // R2/R3 (doc 78, "rule chains on the host"): the rolls a rule chain waits for are rules state, changed only
            // by these commands (TrapFloorPendingRolls.cs), so every computer gets the same change in the same order.
            authority.Register<TrapFloorAskCraneRollCommand, TrapFloorEffectResult>(
                command => EffectExecutor().AskCraneRoll(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorRecordCraneRollCommand, TrapFloorEffectResult>(
                command => EffectExecutor().RecordCraneRoll(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorAskBlindRollCommand, TrapFloorEffectResult>(
                command => EffectExecutor().AskBlindRoll(host.matchState, command), result => result.Succeeded);
            authority.Observe<TrapFloorAskCraneRollCommand, TrapFloorEffectResult>((c, r) => { if (host.ViewSync.Ready) RefreshTrapFloorStatusUi(); });
            authority.Observe<TrapFloorRecordCraneRollCommand, TrapFloorEffectResult>(OnCraneRollRecorded);
            authority.Observe<TrapFloorAskBlindRollCommand, TrapFloorEffectResult>(OnBlindRollAsked);
            authority.Observe<TrapFloorRollBlindDirectionCommand, TrapFloorBlindDirectionRollResult>(OnBlindDirectionRolled);
            authority.Observe<TrapFloorLaunchTrapCommand, TrapFloorLaunchResult>(OnTrapLaunched);
            authority.Observe<CommitPhysicalObjectCommand, CommandResult>(OnRuleChainCommit);
            authority.Register<TrapFloorRetriggerTrapCommand, TrapFloorEffectResult>(
                command => EffectExecutor().RetriggerTrap(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorUseAbilityCommand, TrapFloorAbilityActivationResult>(
                command => EffectExecutor().UseAbility(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorClearGuidanceCommand, TrapFloorEffectResult>(
                command => EffectExecutor().ClearGuidance(host.matchState, command), result => result.Succeeded);
            authority.Register<TrapFloorEliminatePlayerCommand, TrapFloorTurnAdvanceResult>(
                command => EffectExecutor().Eliminate(host.matchState, command), result => result.Succeeded);
            // Rules v1.151126, step 5: Insurance keeps a player whose tile collapsed (SHIELD-ALL, 2026-11-26: not Shield).
            authority.Register<TrapFloorSaveFromFallCommand, TrapFloorEffectResult>(
                command => EffectExecutor().SaveFromFall(host.matchState, command), result => result.Succeeded);
            authority.Observe<TrapFloorSaveFromFallCommand, TrapFloorEffectResult>(OnFallSaved);
            // Owner, 2026-12-23: Full asks before a fall save (the ask, the answer and its end are rules state).
            authority.Register<TrapFloorFallChoiceCommand, TrapFloorEffectResult>(
                command => EffectExecutor().FallChoice(host.matchState, command), result => result.Succeeded);
            authority.Observe<TrapFloorFallChoiceCommand, TrapFloorEffectResult>(OnFallChoice);
            // Rules v1.151126 Buy Phase: a player's Done Buying runs on every table (the host replays a joined computer's).
            authority.Register<TrapFloorFinishBuyingCommand, TrapFloorTurnAdvanceResult>(
                command => host.trapFloorTurnService.FinishBuying(host.matchState, command.Context), result => result.Succeeded);
            authority.Observe<TrapFloorFinishBuyingCommand, TrapFloorTurnAdvanceResult>(OnBuyingFinished);
            // AVATAR-FIRST (owner, 2026-11-26): "Later" on the Avatar question, told to every computer (the host deals on it).
            authority.Register<TrapFloorAvatarLaterCommand, TrapFloorEffectResult>(
                command => NoteAvatarLater(command), result => result.Succeeded);
            // Stage 2: the floor as the players laid it out, on every table (only the host, or one computer offline, sends it).
            authority.Register<TrapFloorArrangeFloorCommand, TrapFloorTurnAdvanceResult>(
                command => host.trapFloorTurnService.ArrangeFloor(host.matchState, command), result => result.Succeeded);
            authority.Observe<TrapFloorArrangeFloorCommand, TrapFloorTurnAdvanceResult>(OnFloorArranged);
            authority.Observe<TrapFloorApplyTrapCommand, TrapFloorTurnAdvanceResult>((c, r) => OnEffectAccepted());
            authority.Observe<TrapFloorLaunchTrapCommand, TrapFloorLaunchResult>((c, r) => OnEffectAccepted());
            authority.Observe<TrapFloorRollBlindDirectionCommand, TrapFloorBlindDirectionRollResult>((c, r) => OnEffectAccepted());
            authority.Observe<TrapFloorRetriggerTrapCommand, TrapFloorEffectResult>((c, r) => OnEffectAccepted());
            authority.Observe<TrapFloorUseAbilityCommand, TrapFloorAbilityActivationResult>(OnAbilityUsed); // step 5: tiles turned
            authority.Observe<TrapFloorClearGuidanceCommand, TrapFloorEffectResult>((c, r) => OnEffectAccepted());
            authority.Observe<TrapFloorEliminatePlayerCommand, TrapFloorTurnAdvanceResult>((c, r) => OnEffectAccepted());
            authority.Observe<CommitPhysicalObjectCommand, CommandResult>(OnPawnCommitted); // P8A polish: the Spring springs

            authority.Observe<TrapFloorBuyFromShopCommand, TrapFloorBuyFromShopResult>(OnShopCardBought);
            authority.Observe<TrapFloorTakePrizeCommand, TrapFloorTakePrizeResult>(OnPrizeTaken);
            authority.Observe<TrapFloorResolveCollapseCommand, TrapFloorCollapseResult>(OnCollapseResolved);
            authority.Observe<TrapFloorRevealFloorCommand, TrapFloorRevealFloorResult>(OnFloorRevealed);
            AttachRequestObservers(authority); // R4 (doc 78): last, after everything above has seen the command
        }

        // B02 (playtest): a collapse another computer resolved. Here too it counts as this floor turn's collapse (so this
        // computer does not ask for a second one) and the tile shows as collapsed. The computer that resolved it has
        // already done both.
        private void OnCollapseResolved(TrapFloorResolveCollapseCommand command, TrapFloorCollapseResult result)
        {
            if (!host.ViewSync.Ready || !ReplayedFromElsewhere || !result.Succeeded || result.RerollRequired) return; // R4: not this screen's own request with its own follow-up
            if (result.CollapsedFloor == null) return;
            if (host.trapFloorTurnState != null && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn)
                MarkFloorTurnCollapseDone();
            ApplyCollapsedFloorPresentation(result.CollapsedFloor.FloorCardId);
            RefreshTrapFloorStatusUi();
        }

        // B03 (playtest: "cards sometimes fail to flip"): a tile another computer revealed turns over here too.
        private void OnFloorRevealed(TrapFloorRevealFloorCommand command, TrapFloorRevealFloorResult result)
        {
            // The floor's recap (Game over line; 2026-12-21 online test: "Revealed: 1 trap" on the host, "3 traps" on the
            // guest): every computer counts every landing here, its own and those replayed from another computer, not only
            // the landings its own player was shown.
            if (result.Succeeded && command.SearchKind == TrapFloorSearchKind.Landing && result.FloorCard != null)
                host.CountRevealForRecap(result.FloorCard.Content.Category.ToString());
            // Owner's online test, 24 Dec: the host runs a joined player's landing itself (it is not a replay there), so a
            // Lasso holder on the host was never asked. A computer where the landing player does not sit checks its own
            // Lasso holders, next frame (outside this command).
            if (result.Succeeded && host.ViewSync.Ready && host.trapFloorTurnState != null
                && !host.IsPlayerOnThisComputer(host.trapFloorTurnState.ActivePlayerId))
                QueueLassoHint(command.FloorCardId);
            if (!host.ViewSync.Ready || !ReplayedFromElsewhere || !result.Succeeded) return;
            if (host.Registry.TryGetCardView(command.FloorCardId, out CardView floorCardView)) RevealFloorCardView(floorCardView);
            host.RefreshCardContentVisibility();
            RefreshTrapFloorStatusUi();
            host.StartCoroutine(EnsureRevealShownSoon(command.FloorCardId)); // P8A: the screen shows what the table says
            // R2/R3 (doc 78): the host turned this tile over in this screen's turn player's name (the landing of a Trap's
            // forced move it made for them): the "you landed on" popup, its offers and its messages are shown here, on
            // the player's own screen, as after a landing of their own (TriggerLandedTile).
            PlayerId landed = command.Context.RequestedByPlayerId;
            if (command.SearchKind == TrapFloorSearchKind.Landing
                && host.trapFloorTurnState != null
                && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
                && host.trapFloorTurnState.ActivePlayerId == landed
                && host.IsOnlineTable && !host.IsRulesAuthority
                && host.PlaysOnThisScreen(landed)
                // R4: the host's own reveal for this player's landing, or this screen's Keep move coming back; not a tile
                // this player turned over by hand (that shows no landing popup, as before).
                && (!host.Replicated.LastReplayWasOwnRequest || keptLandingAskedOfHost == command.FloorCardId))
            {
                keptLandingAskedOfHost = TabletopObjectId.Empty;
                keyRevealedThisLanding = command.FloorCardId; // KEYS-2 / PRIZE-3: this landing's popup comes from the reveal
                host.landedFloorCards.Add(command.FloorCardId);
                host.activeFloorRevealActivity = result.RevealedActivity;
                host.StartCoroutine(AnnounceLandingAfterTurnOver(result, command.FloorCardId));
            }
        }

        private void OnShopCardBought(TrapFloorBuyFromShopCommand command, TrapFloorBuyFromShopResult result)
        {
            if (!host.ViewSync.Ready) return;
            PresentGrantedCard(result.GrantedCardId, result.Card.DisplayName, result.DestinationContainerId);
            if (result.Succeeded && command.PaymentCardIds.Count > 0) ShowPaymentReturned(command.Context.RequestedByPlayerId);
        }

        private void OnPrizeTaken(TrapFloorTakePrizeCommand command, TrapFloorTakePrizeResult result)
        {
            if (!host.ViewSync.Ready) return;
            PresentGrantedCard(
                result.GrantedCardId,
                result.FloorCard.Content.DisplayName,
                result.DestinationContainerId);
            // CONSOLE-2 (2026-11-06, two-client test): on the other computers the Controller Cards that paid stayed
            // drawn in the payer's Console slots although the state had put them back in the Controller deck (the
            // deck count was right). Lay out the payer's slots and the deck here too.
            if (result.Succeeded && command.PaymentCardIds.Count > 0) ShowPaymentReturned(command.Context.RequestedByPlayerId);
            // QA F2 (2026-12-22: the guest's log missed "took Call-A-Friend"): a prize taken on another computer is
            // written into this computer's log too.
            if (result.Succeeded && ReplayedFromElsewhere && result.FloorCard != null)
                host.GameplayLog($"{FormatPlayerName(command.Context.RequestedByPlayerId)} took {result.FloorCard.Content.DisplayName}.");
        }

        public void OnTableShutdown() => FinishPawnHops();

        // Before the views go: landing tiles (a new or reset table only), physical dice in progress, floor markers.
        public void ClearTableMarkers()
        {
            if (!host.rebuildingFromUndo)
            {
                host.landedFloorCards.Clear();
                host.waitingLandingFloorCardId = TabletopObjectId.Empty;
                host.waitingLandingActor = PlayerId.Empty;
            }

            host.physicalFloorfallPending = false;
            host.physicalFloorfallActor = PlayerId.Empty;
            host.physicalFloorCollapsePending = false;
            host.physicalFloorCollapseActor = PlayerId.Empty;
            host.physicalBlindDirectionPending = false;
            host.physicalBlindDirectionActor = PlayerId.Empty;
            host.physicalBlindDirectionDieId = TabletopObjectId.Empty;
            host.floorfallTargetPresenter?.Clear();
            host.abilityTargetPresenter?.Clear();
            host.floorfallState?.Clear();
        }

        public void ClearTableState()
        {
            host.trapFloorTemplate = null;
            seats.Clear();
            host.trapFloorActivityFeed?.Clear();
            host.trapFloorActivityFeed = null;
            host.trapFloorRevealFloorUseCase = null;
            host.trapFloorObjectiveState?.Clear();
            host.trapFloorObjectiveState = null;
            host.trapFloorObjectiveUseCase = null;
            host.trapFloorCollapseState?.Clear();
            host.trapFloorCollapseState = null;
            host.trapFloorCollapseUseCase = null;
            host.trapFloorTurnState = null;
            host.trapFloorTurnService = null;
            host.trapFloorAbilityResolutionState = null;
            host.trapFloorAbilityResolutionService = null;
            host.activeFloorRevealActivity = null;
            host.floorfallState = null;
            host.floorfallService = null;
            host.floorfallTargetPresenter = null;
            host.abilityTargetPresenter = null;
            host.floormasterLifecycleState = null;
            host.floormasterLifecycleService = null;
            host.trapFloorRoundState = null;
            host.trapFloorRoundOrchestrationService = null;
        }

        // The rules state of one Undo step: all five parts, or none (a table without Trap Floor's state).
        public ICartridgeUndoState CaptureUndoState()
        {
            if (host.trapFloorActivityFeed == null
                && host.trapFloorObjectiveState == null
                && host.trapFloorCollapseState == null
                && host.trapFloorTurnState == null
                && host.trapFloorAbilityResolutionState == null)
            {
                return null;
            }

            if (host.trapFloorActivityFeed == null
                || host.trapFloorObjectiveState == null
                || host.trapFloorCollapseState == null
                || host.trapFloorTurnState == null
                || host.trapFloorAbilityResolutionState == null)
                throw new InvalidOperationException("Trap Floor Undo capture requires its complete Match-scoped state.");
            TrapFloorSessionStateSnapshot step = TrapFloorSessionStateSnapshot.Capture(
                host.trapFloorActivityFeed,
                host.trapFloorObjectiveState,
                host.trapFloorCollapseState,
                host.trapFloorTurnState,
                host.trapFloorAbilityResolutionState);
            RememberMoveTurn(step); // rules v1.151126: the turn's move count goes with the step (TurnRules)
            return new TrapFloorUndoState(step);
        }

        internal HashSet<TabletopObjectId> CollapsedFloorIds()
        {
            HashSet<TabletopObjectId> ids = new HashSet<TabletopObjectId>();
            if (host.trapFloorCollapseState == null) return ids;
            for (int i = 0; i < host.trapFloorCollapseState.CollapsedFloors.Count; i++) ids.Add(host.trapFloorCollapseState.CollapsedFloors[i].FloorCardId);
            return ids;
        }

        /// <summary>
        /// N3b, a joined computer: after the host's turn outcome was put on this table in place, what replaying the step's
        /// commands one by one used to show here (a collapsed tile's look, a neutralized Trap, the movement help) and the
        /// clean-up the turn's end does (a roll or a collapse waiting for its dice never carries into another turn).
        /// </summary>
        internal void AfterHostTurnOutcome(HashSet<TabletopObjectId> collapsedBefore, bool turnMoved)
        {
            if (turnMoved)
            {
                // P8A batch 4: a roll never carries into another turn (R2/R3: it is rules state, bound to its round).
                bool floorTurn = host.trapFloorTurnState != null && !host.trapFloorTurnState.IsCurrentFloorFailed
                    && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn;
                if (!floorTurn && host.physicalFloorCollapsePending)
                {
                    host.physicalFloorCollapsePending = false; // B02: it stops waiting when the floor turn ends
                    host.physicalFloorCollapseActor = PlayerId.Empty;
                    ResetCollapsePreview();
                }
            }

            if (host.trapFloorCollapseState != null)
            {
                for (int i = 0; i < host.trapFloorCollapseState.CollapsedFloors.Count; i++)
                {
                    TabletopObjectId tile = host.trapFloorCollapseState.CollapsedFloors[i].FloorCardId;
                    if (collapsedBefore == null || !collapsedBefore.Contains(tile)) ApplyCollapsedFloorPresentation(tile);
                }
            }

            RefreshNeutralizedTrapPresentation();
            RefreshMovementAssistancePresentation();
            RefreshTrapFloorStatusUi();
        }

        private sealed class TrapFloorUndoState : ICartridgeUndoState
        {
            private readonly TrapFloorSessionStateSnapshot snapshot;

            internal TrapFloorUndoState(TrapFloorSessionStateSnapshot snapshot)
            {
                this.snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
            }

            public object Restore()
            {
                object restored = snapshot.Restore();
                LinkRestoredStep(snapshot, restored); // rules v1.151126: the step's move count (TurnRules)
                return restored;
            }

            /// <summary>AUTH-RULES: the host merges a pushed rules state against its own.</summary>
            internal TrapFloorSessionStateSnapshot Snapshot => snapshot;
        }

        // ---------- seats and turns ----------

        public IReadOnlyList<CartridgeSeat> Seats => seats;

        // Rules v1.151126: in the Buy Phase the player buying on this computer (hot-seat hands the screen to them).
        public PlayerId TurnPlayerId => host.trapFloorTurnState != null
            ? host.trapFloorTurnState.IsBuyPhase ? BuyerId : host.trapFloorTurnState.ActivePlayerId
            : PlayerId.Empty;

        // A player's turn (not a Floor turn, and the floor has not failed).
        public bool IsPlayerTurnOpen =>
            host.trapFloorTurnState != null
            && !host.trapFloorTurnState.IsCurrentFloorFailed
            && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn;

        public int CurrentRound => host.trapFloorTurnState != null ? host.trapFloorTurnState.CurrentRound : 0;

        public string ActiveModeStableId => host.trapFloorTemplate != null ? host.trapFloorTemplate.ActiveMode.StableId : string.Empty;

        // Trap Floor's seats go to the table's edge on any shape (owner, 2026-10-20: CART-1c); the floor stays in the middle.
        // LAYOUT-1: with the players' own layout the seats stay where it put them.
        public SeatPlacement SeatPlacement =>
            host.trapFloorTemplate != null && host.trapFloorTemplate.UsesCustomLayout ? SeatPlacement.Fixed : SeatPlacement.AlongEdge;

        public CartridgeSeat GetAssistedSeat() => SeatFor(GetAssistedTrapFloorPlayerSetup());

        public ControllerInputHandDrawResult DrawControllerHandForTurn(CommandContext context) =>
            host.trapFloorTurnService.DrawForCurrentPlayer(host.matchState, context);

        public ControllerConfigurationData ControllerConfiguration =>
            host.trapFloorTemplate != null ? host.trapFloorTemplate.GameDefinition.ControllerConfiguration : null;

        // ---------- floor tiles ----------

        // Owner, 2026-10-21: a tile the floor dice collapsed is lifted off the board and is an ordinary card from then
        // on (move, flip, stack); its cell stays a hole. PRIZE-1 (owner, 2026-10-22: "replace all functionality of hole
        // with removal from floor"): a taken prize's tile leaves the floor for the taker the same way, so no tile is a
        // hole marker any more; an empty cell is the gap.
        public bool IsFixedBoardPiece(TabletopObjectId objectId) =>
            !FreeFloor && !IsFloorSetupOpen && IsBoardTile(objectId) && !IsLiftedCollapsedTile(objectId); // P-2b: Free leaves the floor to the players; stage 2: so does the floor setup

        public bool IsBoardTile(TabletopObjectId objectId) =>
            host.trapFloorTemplate != null && host.trapFloorTemplate.IsFloorCard(objectId);

        internal bool IsLiftedCollapsedTile(TabletopObjectId objectId) =>
            host.trapFloorCollapseState != null
            && host.trapFloorCollapseState.TryGetCollapsedFloor(objectId, out TrapFloorCollapsedFloorState collapsed)
            && !(collapsed.IsTakenPrize && IsTakenPrizeOnFloor(objectId));

        // PRIZE-2 (owner, 2026-10-22): a taken prize stays on the floor, fixed, under its taker's pawn until they move off.
        internal bool IsTakenPrizeOnFloor(TabletopObjectId objectId) =>
            host.matchState != null
            && host.matchState.Cards.TryGetValue(objectId, out CardInstanceState card)
            && card.BaseState.ContainerId.IsEmpty
            && card.BaseState.IsUserLocked;

        internal bool IsHoleMarker(TabletopObjectId objectId) => false; // PRIZE-1: no hole markers

        public bool TryGetBoardGrid(out GridDefinitionData grid)
        {
            grid = host.trapFloorTemplate != null ? host.trapFloorTemplate.GameDefinition.Grid : null;
            return grid != null;
        }

        // MAT-2 (owner, 2026-10-22: "board 6x6 visually and cards on 5x5"): each floor after the first has one row and
        // one column fewer; the board keeps the first floor's size, and the removed spaces stay empty.
        // FLOORDECK-1: the rows taken out of the full board (an extra floor stays at the smallest size).
        public int BoardRemovedSpaces =>
            host.trapFloorTemplate == null
                ? 0
                : host.trapFloorGameDefinition != null && host.trapFloorGameDefinition.PlayAreaDefinition != null
                    ? Math.Max(0, host.trapFloorGameDefinition.PlayAreaDefinition.Rows - host.trapFloorTemplate.GridRows)
                    : Math.Max(0, host.trapFloorTemplate.FloorIndex);

        // T-1 (owner, 2026-10-23): the floor lies on a 35 x 24" playmat. SETUP-1: its size is in the Table Setup asset.
        public Vector2 BoardMatSize => Game != null && Game.TableSetup != null && Game.TableSetup.BoardMatSize.x > 0f
            && Game.TableSetup.BoardMatSize.y > 0f
                ? Game.TableSetup.BoardMatSize
                : new Vector2((float)TrapFloorTemplateFactory.PlayMatWidth, (float)TrapFloorTemplateFactory.PlayMatDepth);

        // BOARD-1 (owner, 2026-10-23): the owner's printed board with its grid taken out
        // (Content/Art/Boards/TrapFloorPlaymat.png, set on the Trap Floor game definition).
        public Texture2D BoardMatPicture => host.BoardMatArt(Game);

        // T-2: the table holds the playmat and all four seats.
        public bool TryGetTableNeed(out Vector2 halfSize)
        {
            TrapFloorTemplateFactory.TableHalfSizeForMostPlayers(TableSetup(), out double halfWidth, out double halfDepth);
            halfSize = new Vector2((float)halfWidth, (float)halfDepth);
            return true;
        }

        // Floor tiles light as move targets (Rush, Dodge, Spring, Crane).
        public void OnBoardPieceViewCreated(TabletopObjectId objectId, CardVisualReferences references)
        {
            host.abilityTargetPresenter.Register(
                objectId,
                references.FaceUpRenderer,
                references.FaceDownRenderer);
        }

        // A floor tile: a MYSTERY back with the round's board back, its content's colour and art face up, and a hole
        // once its prize was taken (a tile the dice collapsed keeps its own look: it is lifted off as a card).
        public void StyleBoardPiece(CardInstanceState card, ref CardLook look)
        {
            look.BackLabel = "MYSTERY";
            if (host.trapFloorTemplate != null
                && host.trapFloorTemplate.TryGetFloorCardState(
                    host.matchState,
                    card.BaseState.Id,
                    out TrapFloorFloorCardState floorCard))
            {
                if (IsHoleMarker(card.BaseState.Id))
                {
                    look.FrontColor = new Color(0.025f, 0.03f, 0.04f);
                    look.BackColor = look.FrontColor;
                    look.FrontLabel = $"HOLE\n{floorCard.Coordinate}";
                    look.BackLabel = look.FrontLabel;
                    look.BackLabelIsPlaceholder = false;
                    look.FrontArtwork = null;
                    look.BackArtwork = null;
                }
                else
                {
                    look.FrontColor = TrapFloorContentColor(floorCard.Content.Category);
                    Texture2D contentFront = host.TryGetAuthoredCardDefinition(floorCard.Content.Id, out CardDefinition contentDefinition)
                        ? host.FrontArt(contentDefinition)
                        : null;
                    if (contentFront != null)
                    {
                        look.FrontArtwork = contentFront;
                    }

                    look.BackArtwork = host.CurrentBoardCardBack();
                    if (floorCard.Content.Category == TrapFloorFloorContentCategory.Key
                        && host.trapFloorObjectiveState != null)
                    {
                        bool isClaimed = host.trapFloorObjectiveState.TryGetClaim(card.BaseState.Id, out _);
                        look.FrontLabel = isClaimed
                            ? $"KEY — CLAIMED\n{floorCard.Content.DisplayName}"
                            : $"KEY — UNCLAIMED\n{floorCard.Content.DisplayName}";
                    }
                    else
                    {
                        look.FrontLabel = $"{floorCard.Content.Category.ToString().ToUpperInvariant()}\n"
                            + floorCard.Content.DisplayName;
                    }
                }
            }
        }

        public bool TryGetCardMenuMode(TabletopObjectId cardId, out ContextMenuMode mode)
        {
            if (host.floormasterLifecycleState?.PendingCard != null
                && host.floormasterLifecycleState.PendingCard.CardId == cardId)
            {
                mode = ContextMenuMode.GamePendingCard;
                return true;
            }

            if (IsFixedBoardPiece(cardId))
            {
                mode = ContextMenuMode.BoardPiece;
                return true;
            }

            mode = ContextMenuMode.None;
            return false;
        }

        // A floor tile's inspect text: its content, the Trap or Key state, and a Resolve Trap or Claim Key action.
        public bool TryBuildInspectModel(TabletopObjectId targetCardId, CardInstanceState card, out CardInspectModel model)
        {
            if (host.trapFloorTemplate != null
                && host.trapFloorTemplate.TryGetFloorCardState(
                    host.matchState,
                    targetCardId,
                    out TrapFloorFloorCardState floorCard))
            {
                if (IsHoleMarker(targetCardId))
                {
                    Color holeColor = new Color(0.025f, 0.03f, 0.04f);
                    model = new CardInspectModel(
                        $"Collapsed Floor {floorCard.Coordinate} | {targetCardId}",
                        card.Face,
                        new CardInspectSideModel(
                            "HOLE",
                            $"Floor {floorCard.Coordinate} is permanently collapsed and unusable.",
                            null,
                            holeColor,
                            Color.white),
                        new CardInspectSideModel(
                            "HOLE",
                            $"Floor {floorCard.Coordinate} is permanently collapsed and unusable.",
                            null,
                            holeColor,
                            Color.white),
                        false);
                    return true;
                }

                if (IsLiftedCollapsedTile(targetCardId))
                {
                    // Owner, 2026-10-21: the lifted tile is shown as itself, with no game action; its cell is the hole.
                    string offFloor = $"This tile collapsed and is off the floor: space {floorCard.Coordinate} is a hole.";
                    model = new CardInspectModel(
                        $"Collapsed tile {floorCard.Coordinate} | {targetCardId}",
                        card.Face,
                        new CardInspectSideModel(
                            $"{floorCard.Content.DisplayName} — COLLAPSED",
                            $"{offFloor}\n\nCategory: {floorCard.Content.Category}\n\n{floorCard.Content.DisplayText}",
                            null,
                            TrapFloorContentColor(floorCard.Content.Category),
                            new Color(0.04f, 0.06f, 0.08f)),
                        new CardInspectSideModel(
                            "MYSTERY — COLLAPSED",
                            offFloor,
                            null,
                            new Color(0.10f, 0.19f, 0.42f),
                            Color.white),
                        false);
                    return true;
                }

                TrapFloorActivityEntry revealActivity = host.activeFloorRevealActivity != null
                    && host.activeFloorRevealActivity.FloorCardId == targetCardId
                        ? host.activeFloorRevealActivity
                        : null;
                string revealContext = revealActivity == null
                    ? string.Empty
                    : $"Revealed by: {FormatPlayerName(revealActivity.ActorPlayerId)}\n"
                        + $"Floor coordinate: {floorCard.Coordinate}\n";
                string objectiveContext = string.Empty;
                string frontTitle = floorCard.Content.DisplayName;
                string inputCostContext = host.TryGetAuthoredCardDefinition(
                        card.BaseState.DefinitionId,
                        out CardDefinition floorCardDefinition)
                    ? FormatInputCost(floorCardDefinition)
                    : string.Empty;
                PopupActionOption? primaryAction = null;
                if (floorCard.Content.Category == TrapFloorFloorContentCategory.Trap)
                {
                    bool safelyRevealed = WasTrapSafelyRevealed(targetCardId);
                    bool neutralized = IsTrapFloorTrapNeutralized(targetCardId);
                    objectiveContext = safelyRevealed
                        ? "CAREFUL SEARCH — Trap did not trigger during this reveal.\nThe Floor remains a Trap.\n"
                        : neutralized
                        ? "TRAP NEUTRALIZED\nThis Floor is safe from assisted Trap consequences.\n"
                        : TrapFloorCartridge.TrapFloorTrapEffectDescription(floorCard.Content) + "\n";
                    if (safelyRevealed)
                    {
                        frontTitle = $"{floorCard.Content.DisplayName} — REVEALED SAFELY";
                    }
                    else if (neutralized)
                    {
                        frontTitle = $"{floorCard.Content.DisplayName} — SAFE";
                    }
                    else if (host.trapFloorAbilityResolutionState != null
                        && host.trapFloorAbilityResolutionState.TryGetTrap(targetCardId, out TrapFloorTrapResolutionRecord shownTrap)
                        && (shownTrap.Disposition == TrapFloorTrapResolutionDisposition.Skipped || shownTrap.IsMoveOwed))
                    {
                        // P8A batch 4: a skipped occurrence (Reminders) and a Spring/Crane whose move is still owed.
                        bool skippedTrap = shownTrap.Disposition == TrapFloorTrapResolutionDisposition.Skipped;
                        frontTitle = $"{floorCard.Content.DisplayName} — {(skippedTrap ? "SKIPPED" : "MOVE OWED")}";
                        objectiveContext = skippedTrap
                            ? "TRAP SKIPPED\nThe turn ended without applying it (Reminders). It will not be applied later.\n"
                            : "MOVE OWED\nThe pawn still has to move to the lit tile.\n";
                    }
                    else if (IsTrapFloorTrapResolved(targetCardId))
                    {
                        frontTitle = $"{floorCard.Content.DisplayName} — RESOLVED";
                        objectiveContext = "TRAP RESOLVED\nIts assisted consequence has already been applied or prevented.\n";
                    }
                    else if (floorCard.Content.HasSupportedAssistedTrapEffect)
                    {
                        primaryAction = new PopupActionOption(
                            "Resolve Trap",
                            CanResolveTrapFloorTrap(targetCardId),
                            () => ResolveTrapFloorTrap(targetCardId));
                    }
                }
                else if (floorCard.Content.Category == TrapFloorFloorContentCategory.Key
                    && host.trapFloorObjectiveState != null)
                {
                    if (host.trapFloorObjectiveState.TryGetClaim(
                            targetCardId,
                            out TrapFloorCollectedKeyState claim))
                    {
                        frontTitle = "KEY — CLAIMED";
                        objectiveContext = $"Key status: CLAIMED\n"
                            + $"Claimed by: {FormatPlayerName(claim.ClaimedByPlayerId)}\n";
                    }
                    else
                    {
                        frontTitle = "KEY — UNCLAIMED";
                        objectiveContext = "Key status: UNCLAIMED\n"
                            + "Claim this Key before attempting to escape.\n";
                        // HIDDEN-KEY: the button only for a revealed Key (the window of a face-down tile shows its
                        // back, but the button named it as a Key).
                        if (floorCard.IsRevealed) primaryAction = new PopupActionOption(
                            "Claim Key",
                            !host.trapFloorObjectiveState.IsWon,
                            () => ClaimTrapFloorKey(targetCardId));
                    }
                }

                string frontBody = $"{revealContext}{objectiveContext}"
                    + $"Category: {floorCard.Content.Category}\n"
                    + $"Content: {floorCard.Content.DisplayName}\n\n"
                    + floorCard.Content.DisplayText
                    + inputCostContext;
                model = new CardInspectModel(
                    $"Floor {floorCard.Coordinate} | {targetCardId}",
                    card.Face,
                    new CardInspectSideModel(
                        frontTitle,
                        frontBody,
                        null,
                        TrapFloorContentColor(floorCard.Content.Category),
                        new Color(0.04f, 0.06f, 0.08f)),
                    new CardInspectSideModel(
                        "MYSTERY",
                        $"Floor {floorCard.Coordinate}\nContent stays hidden until a pawn lands on it.",
                        null,
                        new Color(0.10f, 0.19f, 0.42f),
                        Color.white),
                    false,
                    primaryAction);
                return true;
            }

            model = null;
            return false;
        }

        public void ForgetInspectContext() => host.activeFloorRevealActivity = null;

        string IGameCartridge.FormatInputCost(CardDefinition definition) => FormatInputCost(definition);

        // ---------- actions and feedback ----------

        public void TickFeedback()
        {
            host.AnnounceTrapFloorFeedback();
            host.RefreshTrapFloorBoardFeedback();
        }

        public void OnActionAccepted(AuthoritativeActionAcceptance acceptance)
        {
            if (acceptance.Kind != AuthoritativeActionKind.MoveObject
                && acceptance.Kind != AuthoritativeActionKind.PhysicalObjectSettled)
            {
                return;
            }

            // TRAP-1 (owner, 2026-10-21: "if I don't do what the trap says the highlighter disappears, also no
            // warnings"): a move while an Ability or a Trap shows where to go is judged once the pawn has landed
            // (CheckGuidedMove, in the landing check), not cleared on any move.
            if (host.trapFloorTemplate != null)
            {
                host.landingCheckPending = true;
                // R4: a move made on this screen (the host also checks moves made on joined computers).
                if (!host.IsOnlineTable || (!host.Replicated.Replaying && host.PlaysOnThisScreen(acceptance.ActorPlayerId)))
                    landingMoveMadeHere = true;
            }
        }

        private bool landingMoveMadeHere;

        public string DescribeAction(AuthoritativeActionAcceptance acceptance, string actor)
        {
            switch (acceptance.Kind)
            {
                case AuthoritativeActionKind.TrapFloorReveal: return $"{actor} searched a Floor";
                case AuthoritativeActionKind.TrapFloorClaimKey: return $"{actor} claimed a Key";
                case AuthoritativeActionKind.TrapFloorAttemptEscape: return $"{actor} attempted Escape";
                case AuthoritativeActionKind.TrapFloorCollapse: return $"{actor} collapsed a Floor";
                default:
                    return host.trapFloorTurnState == null ? null : $"{actor} advanced the Trap Floor turn";
            }
        }
    }
}
