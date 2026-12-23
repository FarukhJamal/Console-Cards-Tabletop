using System;
using System.Collections.Generic;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates.Definitions;

namespace ConsoleCards.Games.TrapFloor
{
    /// <summary>Unity-free copy of the mutable Match-scoped Stage-03 assistance state.</summary>
    public sealed class TrapFloorSessionStateSnapshot
    {
        private readonly TrapFloorActivityEntry[] activityEntries;
        private readonly TrapFloorCollectedKeyState[] collectedKeys;
        private readonly TrapFloorCollapsedFloorState[] collapsedFloors;
        private readonly int requiredKeyCount;
        private readonly ModeBehavior modeBehavior;
        private readonly PlayerId[] escapedPlayerIds;
        private readonly int totalFloorCount;
        private readonly bool isWon;
        private readonly PlayerId winningPlayerId;
        private readonly TabletopObjectId exitFloorCardId;
        private readonly bool collapsePending;
        private readonly PlayerId pendingCollapseActor;
        private readonly TrapFloorCollapseRollState lastRoll;
        private readonly PhysicalObjectState lastXAxisState;
        private readonly PhysicalObjectState lastYAxisState;
        private readonly long pendingXAxisRevision; // R2/R3: the asked collapse roll's baseline
        private readonly long pendingYAxisRevision;
        private readonly PlayerId[] turnPlayerOrder;
        private readonly int turnRound;
        private readonly TrapFloorTurnPhase turnPhase;
        private readonly int activeTurnPlayerIndex;
        private readonly int floorOperatorIndex;
        private readonly int floorResumeIndex; // IMP-1
        private readonly PlayerId[] eliminatedTurnPlayerIds;
        private readonly bool isCurrentFloorFailed;
        private readonly PlayerId[] doneBuyingPlayerIds; // Buy Phase (rules v1.151126)
        private readonly bool buyPhaseDealt;
        private readonly bool floorSetupPending; // stage 2: the players lay the floor out
        private readonly TabletopObjectId[] floorArrangement;
        private readonly TrapFloorTrapResolutionRecord[] trapResolutionRecords;
        private readonly TrapFloorAbilityActivationRecord[] abilityActivations;
        private readonly TrapFloorDodgeAssistanceState dodgeAssistance;
        private readonly TrapFloorRushAssistanceState rushAssistance;
        private readonly TrapFloorBlindStatusState[] blindStatuses;
        private readonly TrapFloorSlowStatusState[] slowStatuses;
        private readonly TrapFloorStickyStatusState[] stickyStatuses;
        private readonly TabletopObjectId[] disarmedFloors; // step 5
        private readonly TabletopObjectId[] rearmedFloors;
        private readonly TrapFloorSavedFromFall[] savedFromFalls;
        private readonly TabletopObjectId[] spentSaveCards; // owner, 2026-12-15: spent Insurance (null in an older table)
        private readonly TrapFloorFallChoice[] fallChoices; // owner, 2026-12-23: Full's asks before a fall save

        private TrapFloorSessionStateSnapshot(
            TrapFloorActivityFeedState activity,
            TrapFloorObjectiveState objective,
            TrapFloorCollapseState collapse,
            TrapFloorTurnState turn,
            TrapFloorAbilityResolutionState abilityResolution)
        {
            MatchId = activity.MatchId;
            activityEntries = Copy(activity.Entries);
            collectedKeys = Copy(objective.CollectedKeys);
            collapsedFloors = Copy(collapse.CollapsedFloors);
            requiredKeyCount = objective.RequiredKeyCount;
            modeBehavior = objective.ModeBehavior;
            escapedPlayerIds = Copy(objective.EscapedPlayerIds);
            totalFloorCount = collapse.TotalFloorCount;
            isWon = objective.IsWon;
            winningPlayerId = objective.WinningPlayerId;
            exitFloorCardId = objective.ExitFloorCardId;
            collapsePending = collapse.IsCollapsePending;
            pendingCollapseActor = collapse.PendingActorPlayerId;
            lastRoll = collapse.LastRoll;
            lastXAxisState = collapse.LastResolvedXAxisPhysicalState;
            lastYAxisState = collapse.LastResolvedYAxisPhysicalState;
            pendingXAxisRevision = collapse.PendingXAxisRevision;
            pendingYAxisRevision = collapse.PendingYAxisRevision;
            turnPlayerOrder = Copy(turn.PlayerOrder);
            TrapFloorTurnPosition turnPosition = turn.CapturePosition();
            turnRound = turnPosition.Round;
            turnPhase = turnPosition.Phase;
            activeTurnPlayerIndex = turnPosition.ActivePlayerIndex;
            floorOperatorIndex = turnPosition.FloorOperatorIndex;
            floorResumeIndex = turnPosition.FloorResumeIndex;
            eliminatedTurnPlayerIds = turn.CopyEliminatedPlayerIds();
            isCurrentFloorFailed = turn.IsCurrentFloorFailed;
            doneBuyingPlayerIds = turn.CopyDoneBuyingPlayerIds();
            buyPhaseDealt = turn.IsBuyPhaseDealt;
            floorSetupPending = turn.IsFloorSetupPending;
            floorArrangement = turn.CopyFloorArrangement();
            trapResolutionRecords = abilityResolution.CopyTrapRecords();
            abilityActivations = abilityResolution.CopyAbilityActivations();
            dodgeAssistance = abilityResolution.CopyDodgeAssistance();
            rushAssistance = abilityResolution.CopyRushAssistance();
            blindStatuses = abilityResolution.CopyBlindStatuses();
            slowStatuses = abilityResolution.CopySlowStatuses();
            stickyStatuses = abilityResolution.CopyStickyStatuses();
            disarmedFloors = abilityResolution.CopyDisarmed();
            rearmedFloors = abilityResolution.CopyRearmed();
            savedFromFalls = abilityResolution.CopySavedFromFalls();
            spentSaveCards = abilityResolution.CopySpentSaveCards();
            fallChoices = abilityResolution.CopyFallChoices();
        }

        public MatchId MatchId { get; }

        public static TrapFloorSessionStateSnapshot Capture(
            TrapFloorActivityFeedState activity,
            TrapFloorObjectiveState objective,
            TrapFloorCollapseState collapse,
            TrapFloorTurnState turn,
            TrapFloorAbilityResolutionState abilityResolution)
        {
            if (activity == null) throw new ArgumentNullException(nameof(activity));
            if (objective == null) throw new ArgumentNullException(nameof(objective));
            if (collapse == null) throw new ArgumentNullException(nameof(collapse));
            if (turn == null) throw new ArgumentNullException(nameof(turn));
            if (abilityResolution == null) throw new ArgumentNullException(nameof(abilityResolution));
            if (activity.MatchId != objective.MatchId
                || activity.MatchId != collapse.MatchId
                || activity.MatchId != turn.MatchId
                || activity.MatchId != abilityResolution.MatchId)
                throw new ArgumentException("Trap Floor snapshot state must belong to one Match.");
            return new TrapFloorSessionStateSnapshot(
                activity,
                objective,
                collapse,
                turn,
                abilityResolution);
        }

        public TrapFloorSessionState Restore()
        {
            TrapFloorActivityFeedState activity = new TrapFloorActivityFeedState(MatchId);
            activity.RestoreEntries(activityEntries);
            TrapFloorObjectiveState objective = new TrapFloorObjectiveState(
                MatchId,
                requiredKeyCount,
                modeBehavior);
            objective.Restore(
                collectedKeys,
                escapedPlayerIds,
                isWon,
                winningPlayerId,
                exitFloorCardId);
            TrapFloorCollapseState collapse = new TrapFloorCollapseState(MatchId, totalFloorCount);
            collapse.Restore(
                collapsedFloors,
                collapsePending,
                pendingCollapseActor,
                lastRoll,
                lastXAxisState,
                lastYAxisState);
            collapse.RestoreRollBaseline(pendingXAxisRevision, pendingYAxisRevision);
            TrapFloorTurnState turn = new TrapFloorTurnState(
                MatchId,
                turnPlayerOrder,
                turnRound,
                turnPhase,
                activeTurnPlayerIndex,
                floorOperatorIndex,
                eliminatedTurnPlayerIds,
                isCurrentFloorFailed,
                floorResumeIndex);
            turn.RestoreBuyPhase(doneBuyingPlayerIds, buyPhaseDealt);
            turn.RestoreFloorSetup(floorSetupPending, floorArrangement);
            TrapFloorAbilityResolutionState abilityResolution =
                new TrapFloorAbilityResolutionState(MatchId);
            abilityResolution.Restore(
                trapResolutionRecords,
                abilityActivations,
                dodgeAssistance,
                rushAssistance,
                blindStatuses,
                slowStatuses,
                stickyStatuses);
            abilityResolution.RestoreArming(disarmedFloors, rearmedFloors, savedFromFalls, spentSaveCards);
            abilityResolution.RestoreFallChoices(fallChoices);
            return new TrapFloorSessionState(
                activity,
                objective,
                collapse,
                turn,
                abilityResolution);
        }

        /// <summary>
        /// N3b: puts this step's values on the match's existing state objects (the game's services hold them, so they are
        /// kept). The whole step is first restored into new objects, so every rule their constructors and restores check
        /// is checked, and the objects must be this match's with the same fixed settings (Keys, mode, floor size, players).
        /// Null when it is (or, with <paramref name="apply"/> false, would be) applied; otherwise why not, and nothing changed.
        /// </summary>
        public string RestoreInto(
            TrapFloorActivityFeedState activity,
            TrapFloorObjectiveState objective,
            TrapFloorCollapseState collapse,
            TrapFloorTurnState turn,
            TrapFloorAbilityResolutionState abilityResolution,
            bool apply)
        {
            if (activity == null || objective == null || collapse == null || turn == null || abilityResolution == null)
                return "the table has no complete rules state";
            if (activity.MatchId != MatchId || objective.MatchId != MatchId || collapse.MatchId != MatchId
                || turn.MatchId != MatchId || abilityResolution.MatchId != MatchId)
                return "the rules state belongs to another match";
            if (objective.RequiredKeyCount != requiredKeyCount || objective.ModeBehavior != modeBehavior)
                return "the rules state has other objective settings";
            if (collapse.TotalFloorCount != totalFloorCount) return "the rules state has another floor size";
            if (turn.PlayerOrder.Count != turnPlayerOrder.Length) return "the rules state has other players";
            for (int i = 0; i < turnPlayerOrder.Length; i++)
            {
                if (turn.PlayerOrder[i] != turnPlayerOrder[i]) return "the rules state has other players";
            }

            TrapFloorSessionState checkedState;
            try
            {
                checkedState = Restore();
            }
            catch (ArgumentException exception)
            {
                return "the rules state breaks a rule: " + exception.Message;
            }
            catch (InvalidOperationException exception)
            {
                return "the rules state breaks a rule: " + exception.Message;
            }

            if (!apply) return null;
            // The same values the checked restore just took: none of these refuses them.
            activity.RestoreEntries(activityEntries);
            objective.Restore(collectedKeys, escapedPlayerIds, isWon, winningPlayerId, exitFloorCardId);
            collapse.Restore(collapsedFloors, collapsePending, pendingCollapseActor, lastRoll, lastXAxisState, lastYAxisState);
            collapse.RestoreRollBaseline(pendingXAxisRevision, pendingYAxisRevision);
            turn.LoadFrom(checkedState.Turn);
            abilityResolution.Restore(
                trapResolutionRecords,
                abilityActivations,
                dodgeAssistance,
                rushAssistance,
                blindStatuses,
                slowStatuses,
                stickyStatuses);
            abilityResolution.RestoreArming(disarmedFloors, rearmedFloors, savedFromFalls, spentSaveCards);
            abilityResolution.RestoreFallChoices(fallChoices);
            return null;
        }

        private static T[] Copy<T>(IReadOnlyList<T> source)
        {
            T[] copy = new T[source.Count];
            for (int i = 0; i < source.Count; i++) copy[i] = source[i];
            return copy;
        }
    }

    public sealed class TrapFloorSessionState
    {
        internal TrapFloorSessionState(
            TrapFloorActivityFeedState activity,
            TrapFloorObjectiveState objective,
            TrapFloorCollapseState collapse,
            TrapFloorTurnState turn,
            TrapFloorAbilityResolutionState abilityResolution)
        {
            Activity = activity;
            Objective = objective;
            Collapse = collapse;
            Turn = turn;
            AbilityResolution = abilityResolution;
        }

        public TrapFloorActivityFeedState Activity { get; }
        public TrapFloorObjectiveState Objective { get; }
        public TrapFloorCollapseState Collapse { get; }
        public TrapFloorTurnState Turn { get; }
        public TrapFloorAbilityResolutionState AbilityResolution { get; }
    }
}
