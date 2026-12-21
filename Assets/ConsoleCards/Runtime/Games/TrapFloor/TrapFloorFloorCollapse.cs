using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.Results;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;

namespace ConsoleCards.Games.TrapFloor
{
    public sealed class TrapFloorCollapsedFloorState
    {
        internal TrapFloorCollapsedFloorState(
            TabletopObjectId floorCardId,
            TrapFloorCoordinate coordinate,
            PlayerId collapsedByPlayerId,
            int xAxisResult,
            int yAxisResult,
            long acceptedRevision,
            bool isTakenPrize = false)
        {
            FloorCardId = floorCardId;
            Coordinate = coordinate;
            CollapsedByPlayerId = collapsedByPlayerId;
            XAxisResult = xAxisResult;
            YAxisResult = yAxisResult;
            AcceptedRevision = acceptedRevision;
            IsTakenPrize = isTakenPrize;
        }

        public TabletopObjectId FloorCardId { get; }
        public TrapFloorCoordinate Coordinate { get; }
        public PlayerId CollapsedByPlayerId { get; }
        public int XAxisResult { get; }
        public int YAxisResult { get; }
        public long AcceptedRevision { get; }

        /// <summary>
        /// True when the tile became a hole because its prize (an Ability or Friend) was taken (doc 18 §15.4, G2a),
        /// not because of a collapse roll. Both count as holes everywhere.
        /// </summary>
        public bool IsTakenPrize { get; }
    }

    public sealed class TrapFloorCollapseRollState
    {
        internal TrapFloorCollapseRollState(
            int attemptNumber,
            int xAxisResult,
            int yAxisResult,
            TrapFloorCoordinate coordinate,
            TabletopObjectId floorCardId,
            bool requiredReroll)
        {
            AttemptNumber = attemptNumber;
            XAxisResult = xAxisResult;
            YAxisResult = yAxisResult;
            Coordinate = coordinate;
            FloorCardId = floorCardId;
            RequiredReroll = requiredReroll;
        }

        public int AttemptNumber { get; }
        public int XAxisResult { get; }
        public int YAxisResult { get; }
        public TrapFloorCoordinate Coordinate { get; }
        public TabletopObjectId FloorCardId { get; }
        public bool RequiredReroll { get; }
    }

    /// <summary>
    /// Match-scoped, engine-independent state for permanent Stage-03 Floor holes and the one
    /// in-flight assisted physical-dice operation. Floor identities remain in Match State.
    /// </summary>
    public sealed class TrapFloorCollapseState
    {
        private readonly List<TrapFloorCollapsedFloorState> collapsedFloors =
            new List<TrapFloorCollapsedFloorState>();
        private readonly ReadOnlyCollection<TrapFloorCollapsedFloorState> readOnlyCollapsedFloors;
        private readonly Dictionary<TabletopObjectId, TrapFloorCollapsedFloorState> collapsedById =
            new Dictionary<TabletopObjectId, TrapFloorCollapsedFloorState>();

        public TrapFloorCollapseState(MatchId matchId, int totalFloorCount)
        {
            if (matchId.IsEmpty) throw new ArgumentException("Collapse Match ID cannot be empty.", nameof(matchId));
            if (totalFloorCount < 1) throw new ArgumentOutOfRangeException(nameof(totalFloorCount));
            MatchId = matchId;
            TotalFloorCount = totalFloorCount;
            readOnlyCollapsedFloors = collapsedFloors.AsReadOnly();
        }

        public MatchId MatchId { get; }
        public int TotalFloorCount { get; }
        public IReadOnlyList<TrapFloorCollapsedFloorState> CollapsedFloors => readOnlyCollapsedFloors;
        public int CollapsedFloorCount => collapsedFloors.Count;
        public int UsableFloorCount => TotalFloorCount - CollapsedFloorCount;
        public bool IsBoardExhausted => UsableFloorCount == 0;
        public bool IsCollapsePending { get; private set; }
        public PlayerId PendingActorPlayerId { get; private set; }
        public TrapFloorCollapseRollState LastRoll { get; private set; }

        public PhysicalObjectState LastResolvedXAxisPhysicalState { get; private set; }
        public PhysicalObjectState LastResolvedYAxisPhysicalState { get; private set; }

        /// <summary>
        /// R2/R3 (doc 78): while a collapse waits for its roll, each floor die's physical revision the roll must be newer
        /// than (the die as it lay when the roll was asked). <see cref="NoThrowNeeded"/>: that die needs no new throw (the
        /// throw was made before the collapse began, or only the other die is rolled again). Rules state: it goes with
        /// Undo, a turn outcome and a whole table, so any computer can tell whether the asked roll has been made.
        /// </summary>
        public long PendingXAxisRevision { get; private set; } = NoThrowNeeded;
        public long PendingYAxisRevision { get; private set; } = NoThrowNeeded;
        public const long NoThrowNeeded = -1L;

        internal void SetRollBaseline(long xAxisRevision, long yAxisRevision)
        {
            PendingXAxisRevision = xAxisRevision;
            PendingYAxisRevision = yAxisRevision;
        }

        public bool IsCollapsed(TabletopObjectId floorCardId)
        {
            return collapsedById.ContainsKey(floorCardId);
        }

        public bool TryGetCollapsedFloor(
            TabletopObjectId floorCardId,
            out TrapFloorCollapsedFloorState collapsedFloor)
        {
            return collapsedById.TryGetValue(floorCardId, out collapsedFloor);
        }

        internal void Begin(
            PlayerId actorPlayerId,
            PhysicalObjectState xAxisLaunchState,
            PhysicalObjectState yAxisLaunchState)
        {
            IsCollapsePending = true;
            PendingActorPlayerId = actorPlayerId;
            LastResolvedXAxisPhysicalState = xAxisLaunchState;
            LastResolvedYAxisPhysicalState = yAxisLaunchState;
            LastRoll = null;
        }

        internal TrapFloorCollapseRollState RecordRoll(
            DieState xAxisDie,
            DieState yAxisDie,
            TrapFloorCoordinate coordinate,
            TabletopObjectId floorCardId,
            bool requiredReroll)
        {
            LastResolvedXAxisPhysicalState = xAxisDie.BaseState.PhysicalState;
            LastResolvedYAxisPhysicalState = yAxisDie.BaseState.PhysicalState;
            LastRoll = new TrapFloorCollapseRollState(
                (LastRoll?.AttemptNumber ?? 0) + 1,
                xAxisDie.CurrentValue,
                yAxisDie.CurrentValue,
                coordinate,
                floorCardId,
                requiredReroll);
            return LastRoll;
        }

        internal TrapFloorCollapsedFloorState RecordCollapse(
            TabletopObjectId floorCardId,
            TrapFloorCoordinate coordinate,
            PlayerId actorPlayerId,
            int xAxisResult,
            int yAxisResult,
            long acceptedRevision)
        {
            TrapFloorCollapsedFloorState collapsed = new TrapFloorCollapsedFloorState(
                floorCardId,
                coordinate,
                actorPlayerId,
                xAxisResult,
                yAxisResult,
                acceptedRevision);
            collapsedFloors.Add(collapsed);
            collapsedById.Add(floorCardId, collapsed);
            IsCollapsePending = false;
            PendingActorPlayerId = PlayerId.Empty;
            SetRollBaseline(NoThrowNeeded, NoThrowNeeded);
            return collapsed;
        }

        // A prize was taken from this tile (G2a). It leaves the in-flight collapse roll, if any, untouched.
        internal TrapFloorCollapsedFloorState RecordTakenPrize(
            TabletopObjectId floorCardId,
            TrapFloorCoordinate coordinate,
            PlayerId actorPlayerId,
            long acceptedRevision)
        {
            TrapFloorCollapsedFloorState collapsed = new TrapFloorCollapsedFloorState(
                floorCardId,
                coordinate,
                actorPlayerId,
                coordinate.X,
                coordinate.Y,
                acceptedRevision,
                isTakenPrize: true);
            collapsedFloors.Add(collapsed);
            collapsedById.Add(floorCardId, collapsed);
            return collapsed;
        }

        /// <summary>The Bargain (owner, 2026-12-20): a collapsed tile (not a taken prize) comes back. False if it was not one.</summary>
        internal bool RemoveCollapse(TabletopObjectId floorCardId)
        {
            if (!collapsedById.TryGetValue(floorCardId, out TrapFloorCollapsedFloorState collapsed) || collapsed.IsTakenPrize)
                return false;
            collapsedById.Remove(floorCardId);
            collapsedFloors.Remove(collapsed);
            return true;
        }

        internal void RemoveTakenPrize(TabletopObjectId floorCardId)
        {
            if (collapsedById.TryGetValue(floorCardId, out TrapFloorCollapsedFloorState collapsed)
                && collapsed.IsTakenPrize)
            {
                collapsedById.Remove(floorCardId);
                collapsedFloors.Remove(collapsed);
            }
        }

        public void Clear()
        {
            collapsedFloors.Clear();
            collapsedById.Clear();
            IsCollapsePending = false;
            PendingActorPlayerId = PlayerId.Empty;
            LastRoll = null;
            LastResolvedXAxisPhysicalState = null;
            LastResolvedYAxisPhysicalState = null;
            SetRollBaseline(NoThrowNeeded, NoThrowNeeded);
        }

        internal void Restore(
            IEnumerable<TrapFloorCollapsedFloorState> restoredFloors,
            bool isPending,
            PlayerId pendingActorPlayerId,
            TrapFloorCollapseRollState lastRoll,
            PhysicalObjectState lastXAxisState,
            PhysicalObjectState lastYAxisState)
        {
            if (restoredFloors == null) throw new ArgumentNullException(nameof(restoredFloors));
            Clear();
            foreach (TrapFloorCollapsedFloorState floor in restoredFloors)
            {
                if (floor == null || collapsedById.ContainsKey(floor.FloorCardId))
                    throw new ArgumentException("Collapse snapshot contains an invalid Floor.", nameof(restoredFloors));
                collapsedFloors.Add(floor);
                collapsedById.Add(floor.FloorCardId, floor);
            }
            IsCollapsePending = isPending;
            PendingActorPlayerId = isPending ? pendingActorPlayerId : PlayerId.Empty;
            LastRoll = lastRoll;
            LastResolvedXAxisPhysicalState = lastXAxisState;
            LastResolvedYAxisPhysicalState = lastYAxisState;
        }

        /// <summary>R2/R3: the asked roll's baseline of a restored step (after <see cref="Restore"/>, which clears it).</summary>
        internal void RestoreRollBaseline(long xAxisRevision, long yAxisRevision)
        {
            SetRollBaseline(
                IsCollapsePending ? xAxisRevision : NoThrowNeeded,
                IsCollapsePending ? yAxisRevision : NoThrowNeeded);
        }
    }

    public sealed class TrapFloorBeginCollapseCommand : ITabletopCommand
    {
        public TrapFloorBeginCollapseCommand(CommandContext context) { Context = context; }

        /// <summary>
        /// COLLAPSE-3 (owner, 2026-10-21): the floor turn waits for the dice by itself, so the collapse can begin
        /// after the throw. The dice states from before that throw then count as the launch, so the throw resolves it.
        /// </summary>
        public TrapFloorBeginCollapseCommand(
            CommandContext context,
            PhysicalObjectState xAxisLaunchState,
            PhysicalObjectState yAxisLaunchState)
        {
            Context = context;
            XAxisLaunchState = xAxisLaunchState;
            YAxisLaunchState = yAxisLaunchState;
            HasLaunchStates = true;
        }

        public CommandContext Context { get; }
        public bool HasLaunchStates { get; }
        public PhysicalObjectState XAxisLaunchState { get; }
        public PhysicalObjectState YAxisLaunchState { get; }
    }

    public sealed class TrapFloorResolveCollapseCommand : ITabletopCommand
    {
        public TrapFloorResolveCollapseCommand(CommandContext context) { Context = context; }
        public CommandContext Context { get; }
    }

    public enum TrapFloorCollapseError
    {
        None,
        MatchRequired,
        CommandRequired,
        MatchIdMismatch,
        MatchRevisionConflict,
        MatchTemplateMismatch,
        CollapseStateMismatch,
        ActivityFeedMismatch,
        ActorNotParticipating,
        CollapseAlreadyPending,
        CollapseNotPending,
        PendingActorMismatch,
        BoardExhausted,
        OfficialDiceMissing,
        OfficialDiceUnavailable,
        DiceNotSettled,
        DiceResultAlreadyHandled,
        FloorMappingMissing,
        RevisionOverflow,
        NotFloorTurn,
    }

    public readonly struct TrapFloorCollapseResult
    {
        private TrapFloorCollapseResult(
            CommandResult commandResult,
            TrapFloorCollapseError error,
            TrapFloorCollapseRollState roll,
            TrapFloorCollapsedFloorState collapsedFloor,
            bool rerollRequired,
            bool boardExhausted)
        {
            CommandResult = commandResult;
            Error = error;
            Roll = roll;
            CollapsedFloor = collapsedFloor;
            RerollRequired = rerollRequired;
            BoardExhausted = boardExhausted;
        }

        public CommandResult CommandResult { get; }
        public TrapFloorCollapseError Error { get; }
        public bool Succeeded => CommandResult.Succeeded;
        public long Revision => CommandResult.Revision;
        public TrapFloorCollapseRollState Roll { get; }
        public TrapFloorCollapsedFloorState CollapsedFloor { get; }
        public bool RerollRequired { get; }
        public bool BoardExhausted { get; }

        internal static TrapFloorCollapseResult Accepted(
            long revision,
            TrapFloorCollapseRollState roll = null,
            TrapFloorCollapsedFloorState collapsedFloor = null,
            bool rerollRequired = false,
            bool boardExhausted = false)
        {
            return new TrapFloorCollapseResult(
                CommandResult.Accepted(revision),
                TrapFloorCollapseError.None,
                roll,
                collapsedFloor,
                rerollRequired,
                boardExhausted);
        }

        internal static TrapFloorCollapseResult Failure(
            CommandResultStatus status,
            TrapFloorCollapseError error,
            bool boardExhausted = false)
        {
            return new TrapFloorCollapseResult(
                CommandResult.Failure(status), error, null, null, false, boardExhausted);
        }
    }

    /// <summary>
    /// Validates manual Collapse requests and accepts only settled values from the Template's two
    /// official generic physical d6. Unity launches and simulates the Dice; this use case owns the
    /// permanent Floor mutation and Match revision.
    /// </summary>
    public sealed class TrapFloorCollapseUseCase
    {
        private readonly TrapFloorTemplateDefinition template;
        private readonly TrapFloorCollapseState state;
        private readonly TrapFloorActivityFeedState activityFeed;

        public TrapFloorCollapseUseCase(
            TrapFloorTemplateDefinition template,
            TrapFloorCollapseState state,
            TrapFloorActivityFeedState activityFeed)
        {
            this.template = template ?? throw new ArgumentNullException(nameof(template));
            this.state = state ?? throw new ArgumentNullException(nameof(state));
            this.activityFeed = activityFeed ?? throw new ArgumentNullException(nameof(activityFeed));
        }

        /// <summary>Survival (owner, 2026-11-04): the Grand Exit cannot collapse; a roll that lands on it is rolled again.</summary>
        public bool ProtectsGrandExit { get; set; }

        /// <summary>
        /// B02 (playtest): no tile is left that may collapse. With the Grand Exit protected (Survival), the Grand Exit
        /// alone left standing counts as nothing left (every roll on it would ask for another roll, for ever).
        /// </summary>
        /// <summary>
        /// AUTH-3 (authority audit, 2026-11-05): when set, a collapse may only begin while this is true (Trap Floor: in a
        /// floor turn of a floor still in play). Checked on every computer that runs the command, the host included.
        /// </summary>
        public Func<bool> MayBeginCollapse { get; set; }

        public bool NothingLeftToCollapse => state.UsableFloorCount <= (ProtectsGrandExit ? 1 : 0);

        public TrapFloorCollapseResult Begin(
            MatchState matchState,
            TrapFloorBeginCollapseCommand command)
        {
            TrapFloorCollapseError error = Validate(matchState, command, command?.Context ?? default);
            if (error != TrapFloorCollapseError.None) return Failure(error);
            if (MayBeginCollapse != null && !MayBeginCollapse()) return Failure(TrapFloorCollapseError.NotFloorTurn);
            if (NothingLeftToCollapse)
                return TrapFloorCollapseResult.Failure(
                    CommandResultStatus.Rejected, TrapFloorCollapseError.BoardExhausted, true);
            if (state.IsCollapsePending) return Failure(TrapFloorCollapseError.CollapseAlreadyPending);
            if (!TryGetOfficialDice(matchState, out DieState xAxisDie, out DieState yAxisDie))
                return Failure(TrapFloorCollapseError.OfficialDiceMissing);
            if (!CanUseLaunchedDie(xAxisDie) || !CanUseLaunchedDie(yAxisDie))
                return Failure(TrapFloorCollapseError.OfficialDiceUnavailable);
            if (matchState.Revision == long.MaxValue) return Failure(TrapFloorCollapseError.RevisionOverflow);

            long revision = checked(matchState.Revision + 1L);
            state.Begin(
                command.Context.RequestedByPlayerId,
                command.HasLaunchStates ? command.XAxisLaunchState : xAxisDie.BaseState.PhysicalState,
                command.HasLaunchStates ? command.YAxisLaunchState : yAxisDie.BaseState.PhysicalState);
            // R2/R3: begun after the throw (COLLAPSE-3), that throw is the roll; begun first, the roll is a later throw.
            state.SetRollBaseline(
                command.HasLaunchStates ? TrapFloorCollapseState.NoThrowNeeded : xAxisDie.BaseState.PhysicalRevision,
                command.HasLaunchStates ? TrapFloorCollapseState.NoThrowNeeded : yAxisDie.BaseState.PhysicalRevision);
            activityFeed.RecordFloorfallTriggered(
                revision,
                command.Context.RequestedByPlayerId,
                template.FloorfallXAxisDieId,
                template.FloorfallYAxisDieId);
            matchState.AdvanceRevision(
                command.Context.Id,
                command.Context.RequestedByPlayerId,
                AuthoritativeActionKind.TrapFloorCollapse,
                AuthoritativeActionRecordMode.Intermediate);
            return TrapFloorCollapseResult.Accepted(revision);
        }

        public TrapFloorCollapseResult ResolveSettled(
            MatchState matchState,
            TrapFloorResolveCollapseCommand command)
        {
            TrapFloorCollapseError error = Validate(matchState, command, command?.Context ?? default);
            if (error != TrapFloorCollapseError.None) return Failure(error);
            if (!state.IsCollapsePending) return Failure(TrapFloorCollapseError.CollapseNotPending);
            if (state.PendingActorPlayerId != command.Context.RequestedByPlayerId
                && !ThrewTheAskedRoll(matchState, command.Context.RequestedByPlayerId))
                return Failure(TrapFloorCollapseError.PendingActorMismatch);
            if (!TryGetOfficialDice(matchState, out DieState xAxisDie, out DieState yAxisDie))
                return Failure(TrapFloorCollapseError.OfficialDiceMissing);
            if (!IsSettled(xAxisDie) || !IsSettled(yAxisDie))
                return Failure(TrapFloorCollapseError.DiceNotSettled);
            if (ReferenceEquals(xAxisDie.BaseState.PhysicalState, state.LastResolvedXAxisPhysicalState)
                && ReferenceEquals(yAxisDie.BaseState.PhysicalState, state.LastResolvedYAxisPhysicalState))
                return Failure(TrapFloorCollapseError.DiceResultAlreadyHandled);

            TrapFloorCoordinate coordinate = new TrapFloorCoordinate(
                xAxisDie.CurrentValue,
                yAxisDie.CurrentValue);
            // FLOORS-1 (owner, 2026-10-21): on a smaller floor a die beyond the grid is rolled again.
            if (xAxisDie.CurrentValue > template.GridColumns || yAxisDie.CurrentValue > template.GridRows)
            {
                if (matchState.Revision == long.MaxValue) return Failure(TrapFloorCollapseError.RevisionOverflow);
                long rerollRevision = checked(matchState.Revision + 1L);
                TrapFloorCollapseRollState beyond = state.RecordRoll(
                    xAxisDie, yAxisDie, coordinate, TabletopObjectId.Empty, true);
                // R2/R3: only the die beyond the floor is rolled again; the other keeps its face.
                state.SetRollBaseline(
                    xAxisDie.CurrentValue > template.GridColumns ? xAxisDie.BaseState.PhysicalRevision : TrapFloorCollapseState.NoThrowNeeded,
                    yAxisDie.CurrentValue > template.GridRows ? yAxisDie.BaseState.PhysicalRevision : TrapFloorCollapseState.NoThrowNeeded);
                matchState.AdvanceRevision(
                    command.Context.Id,
                    command.Context.RequestedByPlayerId,
                    AuthoritativeActionKind.TrapFloorCollapse,
                    AuthoritativeActionRecordMode.Intermediate);
                return TrapFloorCollapseResult.Accepted(rerollRevision, beyond, rerollRequired: true);
            }

            if (!template.TryGetFloorCardId(coordinate, out TabletopObjectId floorCardId)
                || !template.TryGetFloorCardState(matchState, floorCardId, out TrapFloorFloorCardState floorCard))
                return Failure(TrapFloorCollapseError.FloorMappingMissing);
            if (matchState.Revision == long.MaxValue) return Failure(TrapFloorCollapseError.RevisionOverflow);

            bool rerollRequired = state.IsCollapsed(floorCardId)
                || (ProtectsGrandExit && TrapFloorObjectiveUseCase.IsGrandExit(floorCard.Content));
            long revision = checked(matchState.Revision + 1L);
            TrapFloorCollapseRollState roll = state.RecordRoll(
                xAxisDie, yAxisDie, coordinate, floorCardId, rerollRequired);
            activityFeed.RecordFloorfallRoll(
                revision,
                command.Context.RequestedByPlayerId,
                floorCard,
                template.FloorfallXAxisDieId,
                template.FloorfallYAxisDieId,
                xAxisDie.CurrentValue,
                yAxisDie.CurrentValue);
            if (rerollRequired)
            {
                // R2/R3: a hole or the protected Grand Exit: both dice are rolled again.
                state.SetRollBaseline(xAxisDie.BaseState.PhysicalRevision, yAxisDie.BaseState.PhysicalRevision);
                matchState.AdvanceRevision(
                    command.Context.Id,
                    command.Context.RequestedByPlayerId,
                    AuthoritativeActionKind.TrapFloorCollapse,
                    AuthoritativeActionRecordMode.Intermediate);
                return TrapFloorCollapseResult.Accepted(revision, roll, rerollRequired: true);
            }

            TrapFloorCollapsedFloorState collapsed = state.RecordCollapse(
                floorCardId,
                coordinate,
                command.Context.RequestedByPlayerId,
                xAxisDie.CurrentValue,
                yAxisDie.CurrentValue,
                revision);
            // Owner, 2026-10-21 (as in the playtest): the collapsed tile is lifted off by a player and set beside the
            // board, so it is no longer locked in its cell. The game still knows the cell is a hole.
            if (matchState.Cards.TryGetValue(floorCardId, out CardInstanceState collapsedCard))
            {
                collapsedCard.BaseState.SetUserLocked(false);
            }

            activityFeed.RecordFloorCollapsed(
                revision,
                command.Context.RequestedByPlayerId,
                floorCard,
                template.FloorfallXAxisDieId,
                template.FloorfallYAxisDieId,
                xAxisDie.CurrentValue,
                yAxisDie.CurrentValue);
            matchState.AdvanceRevision(
                command.Context.Id,
                command.Context.RequestedByPlayerId,
                AuthoritativeActionKind.TrapFloorCollapse,
                AuthoritativeActionRecordMode.Transaction);
            return TrapFloorCollapseResult.Accepted(
                revision,
                roll,
                collapsed,
                boardExhausted: state.IsBoardExhausted);
        }

        private TrapFloorCollapseError Validate(
            MatchState matchState,
            object command,
            CommandContext context)
        {
            if (matchState == null) return TrapFloorCollapseError.MatchRequired;
            if (command == null) return TrapFloorCollapseError.CommandRequired;
            if (context.MatchId != matchState.Id) return TrapFloorCollapseError.MatchIdMismatch;
            if (context.ExpectedRevision.HasValue && context.ExpectedRevision.Value != matchState.Revision)
                return TrapFloorCollapseError.MatchRevisionConflict;
            if (matchState.GameTemplateId != template.Template.Id)
                return TrapFloorCollapseError.MatchTemplateMismatch;
            if (state.MatchId != matchState.Id
                || state.TotalFloorCount != template.FloorCardIds.Count)
                return TrapFloorCollapseError.CollapseStateMismatch;
            if (activityFeed.MatchId != matchState.Id)
                return TrapFloorCollapseError.ActivityFeedMismatch;
            return MatchContainsPlayer(matchState, context.RequestedByPlayerId)
                ? TrapFloorCollapseError.None
                : TrapFloorCollapseError.ActorNotParticipating;
        }

        private bool TryGetOfficialDice(
            MatchState matchState,
            out DieState xAxisDie,
            out DieState yAxisDie)
        {
            xAxisDie = null;
            yAxisDie = null;
            return matchState.Dice.TryGetValue(template.FloorfallXAxisDieId, out xAxisDie)
                && matchState.Dice.TryGetValue(template.FloorfallYAxisDieId, out yAxisDie)
                && xAxisDie.SideCount == TrapFloorFloorfallService.DieSideCount
                && yAxisDie.SideCount == TrapFloorFloorfallService.DieSideCount;
        }

        // DICE-1 (owner, 2026-10-21): the players roll the dice themselves after the collapse begins, so a die
        // lying on the table (not held) can be used; the result counts once the dice have moved since the begin.
        // BLINDUI (owner, 2026-12-21: the popup showed on the computer of the first thrower, not of the one who just
        // threw): the player who threw the roll the waiting collapse asked for may press its Collapse too.
        private bool ThrewTheAskedRoll(MatchState matchState, PlayerId requester)
        {
            return !requester.IsEmpty
                && TryGetOfficialDice(matchState, out DieState xAxisDie, out DieState yAxisDie)
                && TrapFloorPendingRollRules.IsCollapseRollMade(state, xAxisDie, yAxisDie)
                && TrapFloorPendingRollRules.CollapseRollThrower(state, xAxisDie, yAxisDie) == requester;
        }

        private static bool CanUseLaunchedDie(DieState die)
        {
            PhysicalObjectState physical = die.BaseState.PhysicalState;
            return physical != null && physical.Mode != PhysicalObjectMode.Held;
        }

        private static bool IsSettled(DieState die)
        {
            return die.BaseState.PhysicalState?.Mode == PhysicalObjectMode.Sleeping;
        }

        private static bool MatchContainsPlayer(MatchState matchState, PlayerId playerId)
        {
            foreach (var seat in matchState.Seats.Values)
                if (seat.OccupantPlayerId == playerId) return true;
            return false;
        }

        private TrapFloorCollapseResult Failure(TrapFloorCollapseError error)
        {
            CommandResultStatus status;
            switch (error)
            {
                case TrapFloorCollapseError.MatchRequired:
                case TrapFloorCollapseError.CommandRequired:
                case TrapFloorCollapseError.MatchIdMismatch:
                    status = CommandResultStatus.Invalid;
                    break;
                case TrapFloorCollapseError.MatchRevisionConflict:
                case TrapFloorCollapseError.RevisionOverflow:
                    status = CommandResultStatus.Conflict;
                    break;
                default:
                    status = CommandResultStatus.Rejected;
                    break;
            }

            return TrapFloorCollapseResult.Failure(status, error, state?.IsBoardExhausted ?? false);
        }
    }
}
