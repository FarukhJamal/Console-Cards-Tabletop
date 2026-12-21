using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Games.TrapFloor;
using ConsoleCards.Presentation.Interaction;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.Views;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// R2/R3 review (R8): a private development session (its host and its guests) is not part of the "rule chains on the
    /// host" change. There the Crane roll, the Blind d4 roll and the collapse roll run exactly as they did before it:
    /// the code below is the earlier code, unchanged except for the names (Legacy...), and it is reached only while
    /// <see cref="UsesLegacyRuleChains"/> is true. Everywhere else (offline, hot-seat, a normal shared table) the rules
    /// state decides (TrapFloorCartridge.Crane.cs, TrapFloorCartridge.RuleChains.cs).
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        /// <summary>True on the host and the guests of a private development session.</summary>
        private bool UsesLegacyRuleChains => host.HasOnline && (host.Online.IsPrivateHost || host.Online.IsPrivateGuest);

        // A roll never carries into another turn; one roll, one Crane (the earlier screen-side gate).
        private void LegacyForgetCraneRoll(bool askToo)
        {
            if (!UsesLegacyRuleChains) return;
            legacyCraneGate.Clear();
            if (askToo) legacyCraneRollTrapId = TabletopObjectId.Empty;
        }

        private PhysicalObjectState askedBlindDieState;
        private PhysicalLooseObject askedBlindDieBody;
        private int askedBlindDieRolls;

        private TabletopObjectId legacyCraneRollTrapId;
        private readonly TrapFloorCraneRollGate legacyCraneGate = new TrapFloorCraneRollGate();

        private bool LegacyIsCraneRollAsked => !legacyCraneRollTrapId.IsEmpty;

        private bool TryCraneOccurrence(TabletopObjectId trapId, out TrapFloorCraneOccurrence occurrence)
        {
            occurrence = default;
            if (host.matchState == null || host.trapFloorAbilityResolutionState == null
                || !host.trapFloorAbilityResolutionState.TryGetTrap(trapId, out TrapFloorTrapResolutionRecord record)
                || !record.IsPending
                || record.Content.TrapEffect != TrapFloorTrapEffectCategory.CraneDrop)
            {
                return false;
            }

            occurrence = TrapFloorCraneOccurrence.For(host.matchState.Id.Value, record);
            return true;
        }

        // The faces both floor dice show, when both lie still.
        private bool FloorDiceFaces(out int column, out int row)
        {
            column = row = 0;
            if (host.matchState == null || host.trapFloorTemplate == null
                || !host.matchState.Dice.TryGetValue(host.trapFloorTemplate.FloorfallXAxisDieId, out DieState x)
                || !host.matchState.Dice.TryGetValue(host.trapFloorTemplate.FloorfallYAxisDieId, out DieState y)
                || !LiesStill(x) || !LiesStill(y))
            {
                return false;
            }

            column = x.CurrentValue;
            row = y.CurrentValue;
            return true;
        }

        private static bool LiesStill(DieState die) =>
            die.BaseState.PhysicalState == null || die.BaseState.PhysicalState.Mode == PhysicalObjectMode.Sleeping;

        /// <summary>True when this Crane occurrence was rolled for and the dice still show that roll (Reminders' Apply).</summary>
        private bool LegacyIsCraneRollReady(TabletopObjectId trapId) =>
            TryCraneOccurrence(trapId, out TrapFloorCraneOccurrence occurrence)
            && FloorDiceFaces(out int column, out int row)
            && legacyCraneGate.IsReadyFor(occurrence, column, row);

        private void LegacyBeginCraneRoll(TabletopObjectId trapId)
        {
            if (!TryCraneOccurrence(trapId, out TrapFloorCraneOccurrence occurrence)) return;
            bool alreadyAsked = legacyCraneRollTrapId == trapId && legacyCraneGate.IsAskedFor(occurrence);
            legacyCraneRollTrapId = trapId;
            if (!alreadyAsked)
            {
                AskForFloorDiceRoll(true, true); // only a throw from now on counts (MP-2)
                legacyCraneGate.Ask(occurrence);
            }

            host.ContextMenus.CloseContextMenu();
            host.CardInspectPanel.CloseCardInspect();
            if (PlayAssist.Level == PlayAssistLevel.Full)
            {
                // P8A batch 4: Full throws the dice for the turn player (on their own computer only).
                bool thrown = !alreadyAsked && ThrowFloorDiceForCrane();
                host.FeedbackLine(thrown
                    ? "CRANE — the two floor dice are rolled for you: the Crane drops your pawn on the tile they show."
                    : alreadyAsked
                    ? "CRANE — waiting for the two floor dice to lie still (throw them if they were not rolled)."
                    : "CRANE — throw the two floor dice (pick them up and throw them): the Crane drops your pawn on the tile they show.",
                    FeedbackSeverity.Info);
                return;
            }

            host.FeedbackLine( // shown even with action messages off: the game waits for it
                "CRANE — roll the two floor dice yourself (pick them up and throw them; first die = column, second = row). "
                + "When they lie still, choose Apply.",
                FeedbackSeverity.Info);
        }

        private void LegacyCompleteCraneRollIfSettled()
        {
            if (legacyCraneRollTrapId.IsEmpty) return;
            if (!CanResolveTrapFloorTrap(legacyCraneRollTrapId)
                || !TryCraneOccurrence(legacyCraneRollTrapId, out TrapFloorCraneOccurrence occurrence)
                || !legacyCraneGate.IsAskedFor(occurrence))
            {
                legacyCraneRollTrapId = TabletopObjectId.Empty; // the turn moved on or the trap went (Undo, a Reaction)
                return;
            }

            if (!FloorDiceRolledAsAsked()) return;
            TabletopObjectId trapId = legacyCraneRollTrapId;
            // The roll was the Crane's: a collapse waiting for its roll asks for a new one afterwards.
            if (host.physicalFloorCollapsePending) AskForFloorDiceRoll(true, true);
            legacyCraneRollTrapId = TabletopObjectId.Empty;
            if (!FloorDiceFaces(out int column, out int row) || !legacyCraneGate.Rolled(occurrence, column, row)) return;
            if (!host.trapFloorTemplate.TryGetFloorCardState(host.matchState, trapId, out TrapFloorFloorCardState crane)) return;

            if (PlayAssist.Level == PlayAssistLevel.Full)
            {
                ResolveTrapFloorLaunchTrap(trapId, crane.Content); // reads the dice, moves the pawn, resolves its new tile
                return;
            }

            // Reminders (and Free's own Resolve Trap): the roll is kept for this Crane; the player applies it.
            FloorPopupArt(crane, out Texture back, out Texture front);
            ShowTrapPopup(crane, $"CRANE — DICE: COLUMN {column}, ROW {row}", back, front);
            host.FeedbackLine(
                $"CRANE — the dice show column {column}, row {row}. Choose Apply (the popup, the turn menu, or the Crane tile's menu) to be sent there.",
                FeedbackSeverity.Info);
        }

        private void LegacyArmBlindDirectionForTurn()
        {
            if (host.physicalBlindDirectionPending
                || host.undoTransactionInProgress
                || host.trapFloorTurnState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || host.trapFloorAbilityResolutionService == null
                || !TryGetActiveBlindStatus(out TrapFloorBlindStatusState blindStatus)
                || blindStatus.IsDirectionResolved
                || !TryGetAvailableBlindD4(out TabletopObjectId dieId, out _))
            {
                return;
            }

            PlayerId actor = host.trapFloorTurnState.ActivePlayerId;
            host.physicalBlindDirectionPending = true;
            host.physicalBlindDirectionActor = actor;
            host.physicalBlindDirectionDieId = dieId;
            askedBlindDieState = DiePhysicalState(dieId);
            MarkPlayerRolls(dieId, ref askedBlindDieBody, ref askedBlindDieRolls);
            RefreshTrapFloorStatusUi();
            host.FeedbackLine(
                $"BLIND — {FormatPlayerName(actor)}, roll the d4: it sets the only direction you may move this turn.",
                FeedbackSeverity.Info);
        }


        private bool LegacyBeginPhysicalBlindDirection()
        {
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
            host.physicalBlindDirectionPending = true;
            host.physicalBlindDirectionActor = actor;
            host.physicalBlindDirectionDieId = dieId;
            askedBlindDieState = DiePhysicalState(dieId); // DICE-1: the player rolls it
            MarkPlayerRolls(dieId, ref askedBlindDieBody, ref askedBlindDieRolls);
            host.ShowMessage($"BLIND — {FormatPlayerName(actor)}, roll the d4 for your direction.");
            return true;
        }


        private void LegacyCompletePhysicalBlindDirectionIfSettled()
        {
            if (!host.physicalBlindDirectionPending) return;
            if (host.matchState == null
                || host.trapFloorAbilityResolutionService == null
                || !TryGetActiveBlindStatus(out TrapFloorBlindStatusState blindStatus)
                || blindStatus.IsDirectionResolved
                || host.physicalBlindDirectionActor != host.trapFloorTurnState.ActivePlayerId
                || !host.matchState.Dice.TryGetValue(host.physicalBlindDirectionDieId, out DieState die))
            {
                CancelPhysicalBlindDirection("Blind direction roll cancelled because its active status changed.");
                return;
            }

            PhysicalObjectState physicalState = die.BaseState.PhysicalState;
            if (physicalState == null
                || (physicalState.Mode != PhysicalObjectMode.Sleeping
                    && physicalState.Mode != PhysicalObjectMode.SleepingUnresolved))
            {
                return;
            }

            // P7 (s158) DICE-EVENT: an accepted roll counts even when the d4 rests where it was with the same face.
            if (!PlayerRolledSince(host.physicalBlindDirectionDieId, ref askedBlindDieBody, ref askedBlindDieRolls))
            {
                askedBlindDieState = physicalState; // MP-2: settled again without a player's roll
                return;
            }

            if (physicalState.Mode == PhysicalObjectMode.SleepingUnresolved)
            {
                askedBlindDieState = physicalState;
                MarkPlayerRolls(host.physicalBlindDirectionDieId, ref askedBlindDieBody, ref askedBlindDieRolls);
                host.FeedbackLine("The d4 is cocked: roll it again.", FeedbackSeverity.Warning); // DICE-2: always shown
                return;
            }

            TrapFloorBlindDirectionRollResult result = // AUTH-EFFECTS: the d4 on the table that runs it (AUTH-DICE: the host's)
                host.TableAuthority.Submit<TrapFloorRollBlindDirectionCommand, TrapFloorBlindDirectionRollResult>(
                    new TrapFloorRollBlindDirectionCommand(
                        host.CreateCommandContext(host.physicalBlindDirectionActor),
                        host.physicalBlindDirectionDieId));
            if (!result.Succeeded && result.Error == TrapFloorBlindDirectionRollError.DirectionBlocked)
            {
                // P8A (owner, 2026-11-13): the d4 maps to a way the pawn cannot step while another way is open: roll again.
                askedBlindDieState = physicalState;
                MarkPlayerRolls(host.physicalBlindDirectionDieId, ref askedBlindDieBody, ref askedBlindDieRolls);
                host.FeedbackLine(
                    $"BLIND — d4 {result.RolledValue} means {TrapFloorBlindRules.Describe(result.Direction)}, but your pawn has no step that way "
                    + $"(the floor's edge or a hole). Roll the d4 again. ({BlindMapText(blindStatus)})",
                    FeedbackSeverity.Warning);
                return;
            }

            if (!result.Succeeded)
            {
                CancelPhysicalBlindDirection($"Blind direction rejected: {result.Error}.");
                return;
            }

            host.physicalBlindDirectionPending = false;
            host.physicalBlindDirectionActor = PlayerId.Empty;
            host.physicalBlindDirectionDieId = TabletopObjectId.Empty;
            RefreshTrapFloorStatusUi();
            host.FeedbackLine( // DICE-2: always shown; P8A: the d4's value, its direction in board words, and the map
                result.NoLegalDirection
                    ? $"BLIND — d4 {result.RolledValue}: {TrapFloorBlindRules.Describe(result.Direction)}. No way has a step for your pawn: you cannot move this turn."
                    : $"BLIND — d4 {result.RolledValue} = {TrapFloorBlindRules.Describe(result.Direction)}: move only that way this turn. ({BlindMapText(blindStatus)})",
                FeedbackSeverity.Info);
        }

    }
}
