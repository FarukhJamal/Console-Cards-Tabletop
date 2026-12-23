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

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// Trap Floor's half of the table (CART-1b): the game's state on the table (its rules state, use cases and
    /// services, landing and physical dice in progress), building it, its seat context, its feedback (turn banners,
    /// activity lines, board markers) and its board card backs. The table's own files reach all of it only through
    /// the cartridge contract (<see cref="IGameCartridge"/>); <see cref="TrapFloorCartridge"/> is the game itself.
    /// </summary>
    public sealed partial class TabletopComposition
    {
        // The Trap Floor game, the first cartridge (doc 30 A4): turns, dice, waiting Traps, landing, prizes, Keys,
        // escape, its status texts and turn menu, the Shop and its hint helpers.
        private TrapFloorCartridge trapFloorCartridgeInstance;
        internal TrapFloorCartridge TrapFloorGame => trapFloorCartridgeInstance ??= new TrapFloorCartridge(this);

        // ---------- Trap Floor's state on the table (moved from TabletopComposition.cs) ----------

        internal bool physicalFloorfallPending;
        internal PlayerId physicalFloorfallActor;
        internal bool physicalFloorCollapsePending;
        internal PlayerId physicalFloorCollapseActor;
        internal bool physicalBlindDirectionPending;
        internal PlayerId physicalBlindDirectionActor;
        internal TabletopObjectId physicalBlindDirectionDieId;

        [Tooltip("Designer-authored Trap Floor identity, content, Grid, Mode, Console, and presentation data.")]
        [SerializeField] internal GameDefinition trapFloorGameDefinition;

        internal readonly Dictionary<GameTemplateId, TrapFloorTemplateDefinition> availableTrapFloorTemplates =
            new Dictionary<GameTemplateId, TrapFloorTemplateDefinition>();

        internal TrapFloorTemplateDefinition trapFloorTemplate;
        internal TrapFloorActivityFeedState trapFloorActivityFeed;
        internal TrapFloorRevealFloorUseCase trapFloorRevealFloorUseCase;
        internal TrapFloorObjectiveState trapFloorObjectiveState;
        internal TrapFloorObjectiveUseCase trapFloorObjectiveUseCase;
        internal TrapFloorCollapseState trapFloorCollapseState;
        internal TrapFloorCollapseUseCase trapFloorCollapseUseCase;
        internal TrapFloorTurnState trapFloorTurnState;
        internal TrapFloorTurnService trapFloorTurnService;
        internal TrapFloorTakePrizeUseCase trapFloorTakePrizeUseCase;
        // The Shop (doc 18 §15.4, owner 2026-10-15): every Ability for sale on your turn, open while the rule
        // "shop.enabled" is on. The source says whether the Hand picker pays for a Shop card or a floor prize.
        internal TrapFloorBuyFromShopUseCase trapFloorShopUseCase;
        internal bool landingCheckPending;
        // FLOORS-1: the floor the next table replacement deals (0 = the first, full-size floor). Set only while
        // the next floor is being dealt, so New table and Restart always start at the first floor.
        internal int trapFloorNextFloorIndex;
        // Owner, 2026-10-15: a tile the active pawn lands on turns over only once no pawn stands on it (the pawn
        // moves aside or ahead), or when the turn ends. Its card still counts for the player who landed.
        internal readonly HashSet<TabletopObjectId> landedFloorCards = new HashSet<TabletopObjectId>();
        internal TabletopObjectId waitingLandingFloorCardId;
        internal PlayerId waitingLandingActor;
        internal TrapFloorAbilityResolutionState trapFloorAbilityResolutionState;
        internal TrapFloorAbilityResolutionService trapFloorAbilityResolutionService;

        internal TrapFloorActivityEntry activeFloorRevealActivity;
        internal TrapFloorFloorfallState floorfallState;
        internal TrapFloorFloorfallService floorfallService;
        internal TrapFloorFloorfallTargetPresenter floorfallTargetPresenter;
        internal TrapFloorAbilityTargetPresenter abilityTargetPresenter;
        internal TrapFloorFloormasterLifecycleState floormasterLifecycleState;
        internal TrapFloorFloormasterLifecycleService floormasterLifecycleService;
        internal TrapFloorRoundState trapFloorRoundState;
        private int boardCardBacksRound;
        // Player feedback (doc 25, F1): what has already been announced.
        private TrapFloorActivityFeedState announcedFeed;
        private TrapFloorTurnState announcedTurnState;
        private long announcedSequence;
        private int announcedRound;
        private PlayerId announcedActivePlayer;
        private TrapFloorTurnPhase announcedPhase;

        internal TrapFloorRoundOrchestrationService trapFloorRoundOrchestrationService;

        public TrapFloorFloorfallState FloorfallState => floorfallState;

        public TrapFloorFloormasterLifecycleState FloormasterLifecycleState => floormasterLifecycleState;

        public TrapFloorRoundState TrapFloorRoundState => trapFloorRoundState;

        public TrapFloorActivityFeedState TrapFloorActivityFeed => trapFloorActivityFeed;

        public TrapFloorObjectiveState TrapFloorObjectiveState => trapFloorObjectiveState;

        public TrapFloorCollapseState TrapFloorCollapseState => trapFloorCollapseState;

        public TrapFloorTurnState TrapFloorTurnState => trapFloorTurnState;

        // ---------- building it (moved from TabletopComposition.Build.cs) ----------

        internal void BuildTrapFloorRevealRuntime()
        {
            // CART-1b: after Undo, Redo or a rebuild the table hands back the state kept with the step.
            if (pendingRestoredGameState is TrapFloorSessionState restored)
            {
                trapFloorActivityFeed = restored.Activity;
                trapFloorCollapseState = restored.Collapse;
                trapFloorObjectiveState = restored.Objective;
                trapFloorTurnState = restored.Turn;
                trapFloorAbilityResolutionState = restored.AbilityResolution;
                TrapFloorGame.RecallMoveTurn(restored); // rules v1.151126: the turn's move count of that step
            }
            else
            {
                trapFloorActivityFeed = new TrapFloorActivityFeedState(matchState.Id);
                trapFloorCollapseState = new TrapFloorCollapseState(
                    matchState.Id,
                    trapFloorTemplate.FloorCardIds.Count);
                TrapFloorGame.ApplyPendingTableChoices(); // MODE-1 / DIR-1: the choices made for this new table
                trapFloorObjectiveState = new TrapFloorObjectiveState(
                    matchState.Id,
                    TrapFloorGame.RequiredKeysForGrandExit(), // owner, 2026-11-04: the mode's Keys, not the difficulty's
                    trapFloorTemplate.ActiveMode.Behavior);
                trapFloorTurnState = new TrapFloorTurnState(
                    matchState.Id,
                    TrapFloorGame.OrderedTurnPlayers(activeSession.Request.ActivePlayerIds)); // DIR-1
                trapFloorTurnState.OpenBuyPhase(); // rules v1.151126: the first Buy Phase comes before round 1
                trapFloorAbilityResolutionState =
                    new TrapFloorAbilityResolutionState(matchState.Id);
            }
            TrapFloorGame.ConfigureKeyRules(trapFloorObjectiveState); // who may hold which Key, by mode
            // Stage 2: the floor as the players laid it out in this step (none: the dealt floor), on every rebuild.
            trapFloorTemplate.TryArrangeFloor(trapFloorTurnState.FloorArrangement);
            trapFloorCollapseUseCase = new TrapFloorCollapseUseCase(
                trapFloorTemplate,
                trapFloorCollapseState,
                trapFloorActivityFeed)
            {
                // Owner, 2026-11-08 (P7): every floor's Grand Exit is protected from Floorfall in every mode (it was
                // Survival only). A roll on it is thrown again, as a roll on a hole is; the Secret Exit is not protected.
                ProtectsGrandExit = true,
                // AUTH-3: a collapse begins only in a floor turn of a floor still in play.
                MayBeginCollapse = () => trapFloorTurnState != null
                    && !trapFloorTurnState.IsCurrentFloorFailed
                    && trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn,
            };
            trapFloorRevealFloorUseCase = new TrapFloorRevealFloorUseCase(
                trapFloorTemplate,
                trapFloorActivityFeed,
                trapFloorCollapseState,
                trapFloorAbilityResolutionState,
                trapFloorTurnState);
            trapFloorObjectiveUseCase = new TrapFloorObjectiveUseCase(
                trapFloorTemplate,
                trapFloorObjectiveState,
                trapFloorActivityFeed,
                trapFloorCollapseState); // KEYS-LEAVE: a taken Key leaves its tile like a taken Friend
            trapFloorTurnService = new TrapFloorTurnService(
                trapFloorTemplate,
                trapFloorTurnState,
                controllerInputHandService,
                trapFloorActivityFeed,
                trapFloorAbilityResolutionState);
            trapFloorAbilityResolutionService = new TrapFloorAbilityResolutionService(
                trapFloorAbilityResolutionState,
                trapFloorTurnState,
                trapFloorActivityFeed,
                trapFloorTemplate,
                trapFloorCollapseState);
            // Rush/Dodge/Spring help reads where the Pawn really is (physical state first), not its placed pose.
            trapFloorAbilityResolutionService.PawnPositionResolver = TrapFloorGame.PawnTablePosition;
            trapFloorTakePrizeUseCase = new TrapFloorTakePrizeUseCase(
                trapFloorTemplate,
                trapFloorCollapseState,
                trapFloorTurnState);
            trapFloorShopUseCase = new TrapFloorBuyFromShopUseCase(trapFloorTemplate, trapFloorTurnState);
            activeFloorRevealActivity = null;
            TrapFloorGame.SyncLandingPawnTiles();
        }

        internal void BuildFloorfallRuntime()
        {
            floorfallState = new TrapFloorFloorfallState();
            floorfallService = new TrapFloorFloorfallService(
                trapFloorTemplate,
                matchState,
                authoritativeRandomValueSource,
                floorfallState);
            floorfallTargetPresenter = new TrapFloorFloorfallTargetPresenter();
            abilityTargetPresenter = new TrapFloorAbilityTargetPresenter();
            TrapFloorGame.reachHintShown = false;
            boardFeedback?.HideReach();
        }

        private void BuildFloormasterLifecycleRuntime()
        {
            floormasterLifecycleState = new TrapFloorFloormasterLifecycleState(matchState.Id);
            floormasterLifecycleService = new TrapFloorFloormasterLifecycleService(
                trapFloorTemplate,
                authoritativeRandomValueSource,
                floormasterLifecycleState);
        }

        private void BuildTrapFloorRoundRuntime()
        {
            trapFloorRoundState = new TrapFloorRoundState(
                matchState.Id,
                activeSession.Request.ActivePlayerIds);
            trapFloorRoundOrchestrationService = new TrapFloorRoundOrchestrationService(
                trapFloorTemplate,
                matchState,
                trapFloorRoundState,
                floormasterLifecycleState,
                floormasterLifecycleService,
                floorfallService);
        }

        internal TemplateContext CreateTrapFloorTemplateContext(
            TabletopSession session,
            TrapFloorTemplateDefinition templateDefinition,
            PlayerId requestingPlayerId)
        {
            if (session == null)
            {
                throw new ArgumentNullException(nameof(session));
            }

            if (templateDefinition == null)
            {
                throw new ArgumentNullException(nameof(templateDefinition));
            }

            TrapFloorPlayerSetupDefinition localPlayer = null;
            for (int i = 0; i < templateDefinition.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition candidate = templateDefinition.Players[i];
                if (session.CurrentMatch.GetSeat(candidate.SeatId).OccupantPlayerId == requestingPlayerId)
                {
                    localPlayer = candidate;
                    break;
                }
            }

            if (localPlayer == null)
            {
                throw new InvalidOperationException(
                    "The requesting Player is not assigned to a Trap Floor Seat.");
            }

            return new TemplateContext(
                session,
                TrapFloorGame,
                templateDefinition.Template,
                templateDefinition,
                requestingPlayerId,
                localPlayer.SeatId,
                localPlayer.LayoutSeatIndex,
                localPlayer.HandContainerId,
                templateDefinition.BoardPlayAreaId,
                localPlayer.AvatarCardId,
                localPlayer.PawnId,
                TabletopObjectId.Empty,
                templateDefinition.CardLabels,
                CreateControllerInputDefinitions(templateDefinition.GameDefinition));
        }

        // ---------- feedback: banners, activity lines, board markers (moved from TabletopComposition.Feedback.cs) ----------

        // Player feedback (doc 25, F1). Turns new activity-feed entries and turn changes into banners and
        // messages. A rebuilt or reset session (new or shorter feed) is taken as already announced.
        internal void AnnounceTrapFloorFeedback()
        {
            if (!playerFeedback
                || runtimeUi == null
                || trapFloorActivityFeed == null
                || trapFloorTurnState == null
                || rebuildingFromUndo)
            {
                return;
            }

            IReadOnlyList<TrapFloorActivityEntry> entries = trapFloorActivityFeed.Entries;
            long newest = entries.Count > 0 ? entries[entries.Count - 1].Sequence : 0L;
            if (!ReferenceEquals(announcedFeed, trapFloorActivityFeed)
                || !ReferenceEquals(announcedTurnState, trapFloorTurnState)
                || newest < announcedSequence)
            {
                announcedFeed = trapFloorActivityFeed;
                announcedTurnState = trapFloorTurnState;
                announcedSequence = newest;
                RememberAnnouncedTurn();
                if (entries.Count == 0 || announceTurnAfterRebuild) AnnounceTurn(); // new game, or the hand moved on
                announceTurnAfterRebuild = false;
                return;
            }

            if (newest > announcedSequence)
            {
                int first = entries.Count;
                while (first > 0 && entries[first - 1].Sequence > announcedSequence) first--;
                for (int i = first; i < entries.Count; i++) AnnounceActivity(entries[i]);
                announcedSequence = newest;
            }

            if (trapFloorTurnState.CurrentRound != announcedRound
                || trapFloorTurnState.Phase != announcedPhase
                || trapFloorTurnState.ActivePlayerId != announcedActivePlayer)
            {
                RememberAnnouncedTurn();
                AnnounceTurn();
            }
        }

        private void RememberAnnouncedTurn()
        {
            announcedRound = trapFloorTurnState.CurrentRound;
            announcedPhase = trapFloorTurnState.Phase;
            announcedActivePlayer = trapFloorTurnState.ActivePlayerId;
        }

        private void AnnounceTurn()
        {
            if (trapFloorTurnState.IsCurrentFloorFailed || trapFloorTurnState.IsBuyPhase) return; // Buy Phase: no turn yet
            RulesCardPanel.RaiseHint(HintTriggers.TurnStart, trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn ? "player" : "floor");
            // Owner, 2026-10-24: no big turn banner in the middle; the round bar shows whose turn it is.
            // To-do 21 (playtest 2026-12-07, owner 2026-12-19): players kept asking whose turn it was, so a turn change is
            // announced on every computer: YOUR TURN where that player plays, the player's turn elsewhere.
            if (trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn)
            {
                PlayerId active = trapFloorTurnState.ActivePlayerId;
                if (active.IsEmpty) return;
                bool here = IsPlayerOnThisComputer(active);
                string name = FormatPlayerName(active);
                string team = TrapFloorGame.WinMode == TrapFloorWinMode.TeamPlay ? $" ({TrapFloorGame.TeamWithPartner(active)})" : string.Empty;
                runtimeUi.ShowFeedbackBanner(new FeedbackBannerModel(
                    FeedbackEventKind.TurnStart,
                    here ? "YOUR TURN" : $"{name.ToUpperInvariant()}'S TURN",
                    here
                        ? $"{name}{team}: move, or use an Action ability."
                        : $"Round {trapFloorTurnState.CurrentRound}: wait for {name}{team}.",
                    FeedbackColour(active)));
            }
            else if (trapFloorTurnState.Phase == TrapFloorTurnPhase.FloorTurn)
            {
                runtimeUi.ShowFeedbackBanner(new FeedbackBannerModel(
                    FeedbackEventKind.Collapse,
                    "FLOOR TURN",
                    "Roll the 2 floor dice: a tile collapses.",
                    new Color(1f, 0.42f, 0.1f, 1f)));
            }
        }

        // Owner, 2026-10-26 (V5 reference "Blue found a Key.", "Red is Overcharged: +1 move next turn."): what happened,
        // and what it means, for the on-screen log; the player's name is drawn in their colour there.
        private string PlayLogLine(TrapFloorActivityEntry entry, string who, string name)
        {
            switch (entry.Kind)
            {
                case TrapFloorActivityKind.RevealedFloorContent:
                    if (entry.ContentCategory == TrapFloorFloorContentCategory.Trap)
                        return entry.TrapSuppressed ? $"{who} landed on {name}; it did no harm." : $"{who} landed on a trap: {name}.";
                    if (string.Equals(name, "Overcharged", StringComparison.OrdinalIgnoreCase))
                        return $"{who} is Overcharged: +1 move next turn.";
                    if (entry.ContentCategory == TrapFloorFloorContentCategory.Key) return $"{who} found {name}.";
                    // P1 (owner's test, 2026-11-02: "I landed on a Secret Exit but it says Grand Exit"): both exits are
                    // the same kind of tile (the Grand Exit is the one tagged grand-exit), so the line names the tile
                    // itself instead of guessing from its kind.
                    if (entry.ContentCategory == TrapFloorFloorContentCategory.Entry
                        || entry.ContentCategory == TrapFloorFloorContentCategory.SecretExit)
                    {
                        return string.IsNullOrEmpty(name) ? $"{who} found an exit." : $"{who} found the {name}.";
                    }
                    if (entry.ContentCategory == TrapFloorFloorContentCategory.Ability) return $"{who} found the {name} ability card.";
                    return $"{who} found {name}.";
                case TrapFloorActivityKind.SafelyRevealedTrap:
                    return $"{who} revealed {name} safely.";
                case TrapFloorActivityKind.RevealedByHand:
                    return $"{who} turned over {name}: nobody stood on it, so it does nothing.";
                case TrapFloorActivityKind.ClaimedKey:
                    // QA F13 (2026-12-22): "the team" only in Team Play.
                    return TrapFloorGame.WinMode == TrapFloorWinMode.TeamPlay ? $"{who} took {name}: it counts for the team." : $"{who} took {name}.";
                case TrapFloorActivityKind.CollapsedFloor:
                    return entry.HasCoordinate ? $"Tile {entry.Coordinate} collapsed: it is a hole now." : "A tile collapsed.";
                case TrapFloorActivityKind.PlayerEliminated:
                    return entry.ContentDefinitionId.IsEmpty ? $"{who} is out for this floor." : $"{who} is out for this floor ({name}).";
                case TrapFloorActivityKind.AllPlayersEliminated:
                    return "Everyone is out: the floor is lost.";
                case TrapFloorActivityKind.PlayersReactivated:
                    return "Everyone is back in.";
                case TrapFloorActivityKind.PlayerEscaped:
                    return $"{who} escaped.";
                case TrapFloorActivityKind.WonGame:
                    return TrapFloorGame.WinMode == TrapFloorWinMode.TeamPlay
                        ? (IsFinalTrapFloor ? "The team won the game!" : "The team won the floor.")
                        : (IsFinalTrapFloor ? "The game is won!" : "The floor is won.");
                case TrapFloorActivityKind.UsedShield:
                    return $"{who} used Shield: the trap is blocked.";
                case TrapFloorActivityKind.UsedDodge:
                    return $"{who} used Dodge: move to a lit tile.";
                case TrapFloorActivityKind.UsedCheck:
                    return $"{who} used Check: the trap is harmless.";
                case TrapFloorActivityKind.UsedDisarm:
                    return $"{who} used Disarm on {name}.";
                case TrapFloorActivityKind.UsedRush:
                    return $"{who} used Run: move to a lit tile.";
                case TrapFloorActivityKind.UsedJump:
                    return $"{who} used Jump: jump to a lit tile.";
                case TrapFloorActivityKind.UsedSafeSearch:
                    return $"{who} used Safe Search.";
                case TrapFloorActivityKind.UsedArmAndDisarm:
                    return $"{who} used Arm and Disarm.";
                case TrapFloorActivityKind.UsedLasso:
                    return $"{who} used Lasso: the turn player is pulled to their tile.";
                case TrapFloorActivityKind.UsedMysteryBox: // Friends (owner, 2026-12-20)
                    return $"{who} used Mystery Box: 3 more Console Cards.";
                case TrapFloorActivityKind.UsedCallAFriend:
                    return $"{who} used Call-A-Friend: Console Cards given.";
                case TrapFloorActivityKind.UsedBargain:
                    return $"{who} used The Bargain: a collapsed tile is back.";
                case TrapFloorActivityKind.UsedBuddyBoots:
                    return $"{who} used Buddy Boots: move to a lit tile.";
                case TrapFloorActivityKind.SavedFromFall:
                    return $"{who} was saved from falling.";
                case TrapFloorActivityKind.BlindApplied:
                    return $"{who} is Blind: next move only in the rolled direction.";
                case TrapFloorActivityKind.BlindDirectionRolled:
                    return $"{who} rolled the Blind direction.";
                case TrapFloorActivityKind.SlowApplied:
                    return $"{who} is Slow: -1 move next turn.";
                case TrapFloorActivityKind.StickyApplied:
                    return $"{who} is Stuck: no move next turn.";
                case TrapFloorActivityKind.SkippedTurn:
                    return $"{who} skipped their turn.";
                default:
                    return string.Empty;
            }
        }

        private void AnnounceActivity(TrapFloorActivityEntry entry)
        {
            PlayerId actor = entry.ActorPlayerId;
            string who = actor.IsEmpty ? "A player" : FormatPlayerName(actor);
            Color colour = FeedbackColour(actor);
            string name = entry.ContentName ?? string.Empty;
            if (!PlayAssist.IsFree) BoardFeedbackAt(entry, colour); // owner, 2026-11-05: Free marks nothing
            RulesCardPanel.RaiseHint(HintTriggers.GameActivity, entry.Kind.ToString());
            if (entry.Kind == TrapFloorActivityKind.RevealedFloorContent)
                RulesCardPanel.RaiseHint(HintTriggers.ContentRevealed, entry.ContentCategory.ToString());
            GameplayLog(PlayLogLine(entry, who, name));
            switch (entry.Kind)
            {
                case TrapFloorActivityKind.RevealedFloorContent:
                    if (entry.ContentCategory == TrapFloorFloorContentCategory.Trap && !entry.TrapSuppressed)
                    {
                        Banner(FeedbackEventKind.Trap, $"TRAP! {name.ToUpperInvariant()}", $"{who} flipped it", colour);
                    }
                    else if (entry.ContentCategory == TrapFloorFloorContentCategory.Key
                        || entry.ContentCategory == TrapFloorFloorContentCategory.Entry
                        || entry.ContentCategory == TrapFloorFloorContentCategory.SecretExit)
                    {
                        Banner(FeedbackEventKind.Reward, $"FOUND: {name.ToUpperInvariant()}", who, colour);
                    }
                    else if (entry.ContentCategory != TrapFloorFloorContentCategory.Trap)
                    {
                        FeedbackLine($"{who} found {name}.", FeedbackSeverity.Gain);
                    }
                    break;
                case TrapFloorActivityKind.ClaimedKey:
                    Banner(FeedbackEventKind.Reward, "KEY CLAIMED", $"{who} — {name}", colour);
                    break;
                case TrapFloorActivityKind.CollapsedFloor:
                    Banner(FeedbackEventKind.Collapse, "FLOOR COLLAPSED",
                        entry.HasCoordinate ? $"Tile {entry.Coordinate} is now a hole" : string.Empty, colour);
                    break;
                case TrapFloorActivityKind.PlayerEliminated:
                    Banner(FeedbackEventKind.Eliminated, $"{who.ToUpperInvariant()} ELIMINATED",
                        "Out for the rest of this floor", colour);
                    break;
                case TrapFloorActivityKind.AllPlayersEliminated:
                    Banner(FeedbackEventKind.Eliminated, "EVERYONE IS OUT", "This floor has failed",
                        new Color(0.878f, 0.325f, 0.122f));
                    break;
                case TrapFloorActivityKind.PlayersReactivated:
                    FeedbackLine("Everyone is back in for the new round.", FeedbackSeverity.Gain);
                    break;
                case TrapFloorActivityKind.PlayerEscaped:
                    Banner(FeedbackEventKind.Reward, $"{who.ToUpperInvariant()} ESCAPED", string.Empty, colour);
                    break;
                case TrapFloorActivityKind.WonGame:
                    Banner(FeedbackEventKind.Reward,
                        IsFinalTrapFloor ? "YOU WIN!" : "FLOOR WON", who, colour);
                    break;
                case TrapFloorActivityKind.UsedShield:
                    FeedbackLine($"{who} used Shield.", FeedbackSeverity.Gain);
                    break;
                case TrapFloorActivityKind.UsedDodge:
                    FeedbackLine($"{who} used Dodge — move to a lit tile.", FeedbackSeverity.Gain);
                    break;
                case TrapFloorActivityKind.UsedCheck:
                    FeedbackLine($"{who} used Check — the Trap is harmless.", FeedbackSeverity.Gain);
                    break;
                case TrapFloorActivityKind.UsedDisarm:
                    FeedbackLine($"{who} used Disarm.", FeedbackSeverity.Gain);
                    break;
                case TrapFloorActivityKind.UsedRush:
                    FeedbackLine($"{who} used Run — move to a lit tile.", FeedbackSeverity.Gain);
                    break;
                case TrapFloorActivityKind.BlindApplied:
                    FeedbackLine($"{who} will be BLIND next round.", FeedbackSeverity.Warning);
                    break;
                case TrapFloorActivityKind.SlowApplied:
                    FeedbackLine($"{who} will be SLOW next round.", FeedbackSeverity.Warning);
                    break;
                case TrapFloorActivityKind.StickyApplied:
                    FeedbackLine($"{who} is STUCK next round.", FeedbackSeverity.Warning);
                    break;
                case TrapFloorActivityKind.SkippedTurn:
                    FeedbackLine($"{who} skipped their turn.", FeedbackSeverity.Info);
                    break;
            }
        }

        // F2: a flash where a tile flipped, a burst and a glance where the floor collapsed, and short camera
        // kicks for a Trap or an elimination. The camera always returns to where it was.
        private void BoardFeedbackAt(TrapFloorActivityEntry entry, Color colour)
        {
            if (!EnsureBoardFeedback()) return;
            BoardFeedbackSet set = boardFeedback.Set;
            // Minimal feedback (F3) keeps the board markers but no camera nudges.
            TabletopCameraController cameraController = fullFeedback && cameraInputAdapter != null
                ? cameraInputAdapter.CameraController
                : null;
            CardView tileView = null;
            bool hasTile = !entry.FloorCardId.IsEmpty && Registry.TryGetCardView(entry.FloorCardId, out tileView);
            Vector3 tile = hasTile ? tileView.transform.position : Vector3.zero;
            switch (entry.Kind)
            {
                case TrapFloorActivityKind.RevealedFloorContent:
                    bool trap = entry.ContentCategory == TrapFloorFloorContentCategory.Trap && !entry.TrapSuppressed;
                    if (hasTile) boardFeedback.Flash(tile, trap ? new Color(0.94f, 0.28f, 0.24f, 1f) : colour);
                    if (trap) cameraController?.Kick(set.TrapKick, set.KickSeconds);
                    break;
                case TrapFloorActivityKind.CollapsedFloor:
                    if (hasTile)
                    {
                        boardFeedback.Burst(tile, new Color(0.878f, 0.325f, 0.122f, 1f));
                        cameraController?.Glance(tile, set.CollapseGlanceSeconds);
                    }

                    cameraController?.Kick(set.CollapseKick, set.KickSeconds);
                    break;
                case TrapFloorActivityKind.PlayerEliminated:
                case TrapFloorActivityKind.AllPlayersEliminated:
                    cameraController?.Kick(set.EliminatedKick, set.KickSeconds * 1.4f);
                    break;
                case TrapFloorActivityKind.UsedShield:
                    // SHIELD-VFX (owner, 2026-11-26): the blocked Trap gets a Shield effect on its tile, on every computer.
                    if (hasTile)
                    {
                        boardFeedback.Flash(tile, ShieldEffectColour);
                        boardFeedback.Burst(tile, ShieldEffectColour);
                    }

                    break;
            }
        }

        // F2 markers every frame: a ring on the active pawn, a warning on each waiting Trap, a calm green outline on
        // each Trap made harmless, and the tiles a move must reach (Spring, Crane, Dodge, Rush) with an arrow from the
        // pawn when there is one target. (2026-10-20: the green outline replaces a tint nobody could see.)
        private readonly List<Vector3> boardFeedbackNeutralized = new List<Vector3>(8);
        private static readonly Color NeutralizedTrapColour = new Color(0.32f, 0.78f, 0.52f, 0.9f);
        private static readonly Color ShieldEffectColour = new Color(0.36f, 0.78f, 1f, 1f); // SHIELD-VFX

        // AUTH-5: the game's public state as one number for the online check (0 for a table with no game state).
        internal ulong GameStateHash() => trapFloorTemplate != null ? TrapFloorGame.PublicStateHash() : 0UL;

        internal void RefreshTrapFloorBoardFeedback()
        {
            if (!playerFeedback
                || trapFloorTemplate == null
                || trapFloorTurnState == null
                || matchState == null)
            {
                boardFeedback?.HideAll();
                return;
            }

            // Owner, 2026-12-19: the tiles a Safe Search or Arm and Disarm pick may choose are Targets at every level (the
            // player asked for the pick; the old tint sat on a hidden plate, so nothing showed).
            IReadOnlyList<TabletopObjectId> pickTargets = TrapFloorGame.CurrentTilePickTargets;
            if (PlayAssist.IsFree) // owner, 2026-11-05: the default mode shows no markers or highlights (a pick's tiles aside)
            {
                if (pickTargets == null || pickTargets.Count == 0 || !EnsureBoardFeedback())
                {
                    boardFeedback?.HideAll();
                    return;
                }

                boardFeedbackTraps.Clear();
                boardFeedbackNeutralized.Clear();
                boardFeedbackTargets.Clear();
                AddFloorPositions(pickTargets, boardFeedbackTargets);
                boardFeedback.ShowTurnPiece(false, Vector3.zero, Color.clear);
                boardFeedback.ShowDanger(boardFeedbackTraps);
                boardFeedback.ShowDisabled(boardFeedbackNeutralized, NeutralizedTrapColour);
                boardFeedback.ShowTargets(boardFeedbackTargets, FeedbackColour(trapFloorTurnState.ActivePlayerId), false, Vector3.zero);
                return;
            }

            if (!EnsureBoardFeedback()) return;
            bool playerTurn = !trapFloorTurnState.IsCurrentFloorFailed
                && trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn;
            PlayerId active = trapFloorTurnState.ActivePlayerId;
            Color colour = FeedbackColour(active);
            bool pawnFound = false;
            Vector3 pawnPosition = Vector3.zero;
            if (playerTurn && TrapFloorGame.TryGetTrapFloorPlayerSetup(active, out TrapFloorPlayerSetupDefinition setup))
            {
                for (int i = 0; i < Registry.pawnViews.Count; i++)
                {
                    PawnView pawnView = Registry.pawnViews[i];
                    if (pawnView != null && pawnView.IsBound && pawnView.ObjectId == setup.PawnId)
                    {
                        pawnPosition = pawnView.transform.position;
                        pawnFound = true;
                        break;
                    }
                }
            }

            // CHIP-1: YOU on the turn piece when this computer plays that seat, else the seat's colour.
            string turnLabel = IsPlayerOnThisComputer(active)
                ? "YOU"
                : TryGetSeatIndex(active, out int turnSeat) ? PlayerColorName(turnSeat) : null;
            boardFeedback.ShowTurnPiece(pawnFound, pawnPosition, colour, turnLabel);
            boardFeedbackTraps.Clear();
            if (trapFloorAbilityResolutionState != null)
            {
                IReadOnlyList<TrapFloorTrapResolutionRecord> records = trapFloorAbilityResolutionState.TrapRecords;
                for (int i = 0; i < records.Count; i++)
                {
                    TrapFloorTrapResolutionRecord record = records[i];
                    if (record.IsPending
                        && record.AffectedPlayerId == active // only the turn player's own traps to do
                        && record.Content.HasSupportedAssistedTrapEffect
                        && Registry.TryGetCardView(record.FloorCardId, out CardView trapView))
                    {
                        boardFeedbackTraps.Add(trapView.transform.position);
                    }
                }
            }

            boardFeedback.ShowDanger(boardFeedbackTraps); // board 18: a known trap is Danger
            boardFeedbackNeutralized.Clear();
            if (trapFloorAbilityResolutionState != null)
            {
                IReadOnlyList<TrapFloorTrapResolutionRecord> neutralRecords = trapFloorAbilityResolutionState.TrapRecords;
                for (int i = 0; i < neutralRecords.Count; i++)
                {
                    TrapFloorTrapResolutionRecord record = neutralRecords[i];
                    // A Trap that Arm and Disarm turned back face down is live again (its old record waits for the next landing).
                    if (record.Disposition == TrapFloorTrapResolutionDisposition.Neutralized
                        && !trapFloorAbilityResolutionState.IsRearmed(record.FloorCardId)
                        && Registry.TryGetCardView(record.FloorCardId, out CardView neutralView))
                    {
                        boardFeedbackNeutralized.Add(neutralView.transform.position);
                    }
                }
            }

            // Step 5 (owner, 2026-12-19): a Trap disarmed by Arm and Disarm or the Clairvoyant is Disabled too.
            if (trapFloorAbilityResolutionState != null)
            {
                boardFeedbackDisarmedIds.Clear();
                trapFloorAbilityResolutionState.AddDisarmedFloorsTo(boardFeedbackDisarmedIds);
                AddFloorPositions(boardFeedbackDisarmedIds, boardFeedbackNeutralized);
            }

            boardFeedback.ShowDisabled(boardFeedbackNeutralized, NeutralizedTrapColour); // a disarmed trap is Disabled
            boardFeedbackTargets.Clear();
            IReadOnlyList<TabletopObjectId> targetIds = trapFloorAbilityResolutionState?.ActiveRushAssistance?.TargetFloorCardIds
                ?? trapFloorAbilityResolutionState?.ActiveDodgeAssistance?.TargetFloorCardIds;
            if (playerTurn && targetIds != null)
            {
                for (int i = 0; i < targetIds.Count; i++)
                {
                    if (Registry.TryGetCardView(targetIds[i], out CardView targetView))
                        boardFeedbackTargets.Add(targetView.transform.position);
                }
            }

            if (Time.unscaledTime < craneHoleUntil)
            {
                // CRANEARROW: a Crane/Spring that dropped the pawn on a hole: the arrow and marker show the hole for a moment.
                boardFeedbackTargets.Clear();
                boardFeedbackTargets.Add(craneHoleAt);
                boardFeedback.ShowTargets(boardFeedbackTargets, craneHoleColour, true, craneHoleFrom);
                return;
            }

            if (pickTargets != null && pickTargets.Count > 0)
            {
                // A pick in progress: its tiles are the Targets (no path: the player chooses one).
                boardFeedbackTargets.Clear();
                AddFloorPositions(pickTargets, boardFeedbackTargets);
                boardFeedback.ShowTargets(boardFeedbackTargets, colour, false, pawnPosition);
                return;
            }

            boardFeedback.ShowTargets(boardFeedbackTargets, colour, pawnFound, pawnPosition); // Rush and Dodge tiles are Targets
        }

        // CRANEARROW: the lit tile + arrow of a launch that sent the pawn onto a hole (the player is then out, so no move is
        // owed and no guidance exists). Kept for a moment here and drawn by RefreshTrapFloorBoardFeedback on every computer.
        private const float CraneHoleShownSeconds = 2.5f; // owner, 2026-12-23: 1.5 s was too fast to see where it points
        private Vector3 craneHoleFrom;
        private Vector3 craneHoleAt;
        private Color craneHoleColour;
        private float craneHoleUntil;

        internal void ShowCraneHoleTarget(Vector3 from, Vector3 at, Color colour, float seconds = CraneHoleShownSeconds)
        {
            craneHoleFrom = from;
            craneHoleAt = at;
            craneHoleColour = colour;
            craneHoleUntil = Time.unscaledTime + seconds;
        }

        // The table positions of these floor tiles (each frame: no allocation).
        private readonly List<TabletopObjectId> boardFeedbackDisarmedIds = new List<TabletopObjectId>(8);

        private void AddFloorPositions(IReadOnlyList<TabletopObjectId> floorCardIds, List<Vector3> into)
        {
            for (int i = 0; i < floorCardIds.Count; i++)
            {
                if (Registry.TryGetCardView(floorCardIds[i], out CardView view) && !into.Contains(view.transform.position))
                    into.Add(view.transform.position);
            }
        }

        // ---------- board card backs and floor colours (moved from TabletopComposition.CardArt.cs) ----------

        // STAGES-1 (owner, 2026-11-02): the game's stages (each a whole run of floors with its own look), set when the
        // game's setups are made; null without stages. The stage being played (0 = Stage 1), and the one the next
        // first floor starts (set only while a next stage is dealt).
        internal TrapFloorFloorPlan trapFloorFloorPlan;
        internal int trapFloorStageIndex;
        internal int trapFloorNextStageIndex;

        /// <summary>D3: while the next floor is dealt, each seat's Avatar (empty: none chosen); null otherwise.</summary>
        internal ObjectDefinitionId[] trapFloorCarriedAvatars;

        // MARKS-FLOOR (owner, 2026-11-26: "drawing will stay across the floors"): the next floor of the same run keeps the
        // table's drawings; a new game or a restart starts clean.
        internal bool keepTableMarksOnNewTable;

        /// <summary>P8A: the Avatars the table in play was dealt with (sent to joined computers so they deal the same table).</summary>
        internal ObjectDefinitionId[] trapFloorDealtAvatars;

        internal int TrapFloorStageCount => trapFloorFloorPlan != null ? trapFloorFloorPlan.StageCount : 1;

        internal TrapFloorStage CurrentTrapFloorStage => trapFloorFloorPlan?.StageAt(trapFloorStageIndex);

        // The floor that ends the game when won: the last floor of the last stage.
        internal bool IsFinalTrapFloor =>
            trapFloorTemplate == null || (trapFloorTemplate.IsLastFloor && trapFloorStageIndex >= TrapFloorStageCount - 1);

        // STAGES-1: this stage's front picture for a floor card (by its card ID), or null when it keeps its own.
        internal Texture2D StageFrontArt(string cardId)
        {
            TrapFloorStage stage = CurrentTrapFloorStage;
            return stage != null && stage.TryGetFront(cardId, out string key) ? Art(key, null) : null;
        }

        // Board (floor) card backs: this stage's back when it has one (STAGES-1), else the game's backs by floor:
        // Floor 1 the first, Floor 2 the second, and so on, repeating after the last (doc 24; they used to follow a
        // round number that no longer changes). Null when the game has no backs.
        // Owner, 2026-11-04 ("I want it the same ... give all the backs red mystery box for now"): every floor, every
        // stage and every Trap Floor card shows the game's first back (the red Mystery Box).
        internal Texture2D CurrentBoardCardBack()
        {
            if (trapFloorGameDefinition == null)
            {
                return null;
            }

            int count = BoardCardBackCount();
            if (count == 0)
            {
                return null;
            }

            const int index = 0;
            IReadOnlyList<Texture2D> backs = trapFloorGameDefinition.BoardCardBacks;
            IReadOnlyList<string> keys = trapFloorGameDefinition.BoardCardBackReferences;
            return Art(
                keys != null && index < keys.Count ? keys[index] : null,
                backs != null && index < backs.Count ? backs[index] : null);
        }

        // A back counts when it has a texture or a key (a pack may supply the picture for a key).
        private int BoardCardBackCount()
        {
            if (trapFloorGameDefinition == null) return 0;
            int textures = trapFloorGameDefinition.BoardCardBacks != null ? trapFloorGameDefinition.BoardCardBacks.Count : 0;
            int keys = trapFloorGameDefinition.BoardCardBackReferences != null
                ? trapFloorGameDefinition.BoardCardBackReferences.Count
                : 0;
            return Math.Max(textures, keys);
        }

        // Only does work on the frame the round number changes; re-applies floor backs then.
        internal void RefreshBoardCardBacksIfRoundChanged()
        {
            int round = trapFloorRoundState != null ? trapFloorRoundState.CurrentRoundNumber : 0;
            if (round == boardCardBacksRound)
            {
                return;
            }

            boardCardBacksRound = round;
            if (trapFloorTemplate == null
                || matchState == null
                || trapFloorGameDefinition == null
                || BoardCardBackCount() < 2)
            {
                return;
            }

            foreach (TabletopObjectId floorCardId in trapFloorTemplate.FloorCardIds.Values)
            {
                TrapFloorGame.RefreshTrapFloorFloorCardPresentation(floorCardId);
            }
        }

        internal static Color TrapFloorContentColor(TrapFloorFloorContentCategory category)
        {
            switch (category)
            {
                case TrapFloorFloorContentCategory.Trap:
                    return new Color(0.86f, 0.34f, 0.28f);
                case TrapFloorFloorContentCategory.Friend:
                    return new Color(0.40f, 0.76f, 0.70f);
                case TrapFloorFloorContentCategory.Key:
                    return new Color(0.95f, 0.78f, 0.26f);
                case TrapFloorFloorContentCategory.SecretExit:
                    return new Color(0.56f, 0.48f, 0.84f);
                case TrapFloorFloorContentCategory.Entry:
                    return new Color(0.40f, 0.70f, 0.42f);
                case TrapFloorFloorContentCategory.Ability:
                    return new Color(0.42f, 0.66f, 0.90f);
                default:
                    return new Color(0.95f, 0.88f, 0.42f);
            }
        }
    }
}
