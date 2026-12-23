using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using ConsoleCards.Application.Commands;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Events;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates.Definitions;

namespace ConsoleCards.Games.TrapFloor
{
    public enum TrapFloorAbilityEffect
    {
        None = 0,
        Check = 1,
        Dodge = 2,
        Shield = 3,
        /// <summary>Run (rules v1.151126): exactly 3 tiles in a straight line, never over a hole.</summary>
        Rush = 4,
        /// <summary>Arm and Disarm (rules v1.151126): disarm a picked tile, rearm the nearest triggered Trap.</summary>
        Disarm = 5,
        /// <summary>Rules v1.151126: jump over 1 missing tile (the Athlete over 2).</summary>
        Jump = 6,
        /// <summary>Rules v1.151126: flip 1 adjacent tile; a Trap there does not affect the player.</summary>
        SafeSearch = 7,
        /// <summary>Rules v1.151126, Team Play: saves the player from a fall (used by itself, never put in a Console).</summary>
        Insurance = 8,
        /// <summary>Rules v1.151126, Team Play: when a teammate triggers a Trap, pull them to your tile.</summary>
        Lasso = 9,
        /// <summary>Friend (owner, 2026-12-20): draw 3 Console Cards now, past the 10-card hand.</summary>
        MysteryBox = 10,
        /// <summary>Friend (owner, 2026-12-20): give up to 3 Console Cards from your hand to another player.</summary>
        CallAFriend = 11,
        /// <summary>Friend (owner, 2026-12-20): one collapsed tile comes back, face down.</summary>
        Bargain = 12,
        /// <summary>Friend (owner, 2026-12-20): an Action: move to another player's tile (they light up).</summary>
        BuddyBoots = 13,
    }

    public enum TrapFloorTrapResolutionDisposition
    {
        Pending = 0,
        Resolved = 1,
        Disarmed = 2,
        Shielded = 3,
        Dodged = 4,
        Neutralized = 5,
        /// <summary>
        /// P8A batch 4 (CR-1/CR-4): a Spring or Crane has picked its target, and the pawn still has to be moved
        /// there. This is part of the rules state, so it is the same on every computer, and Undo, the network
        /// and a rebuilt table all carry it. The Trap is not done until the move is made (then Resolved).
        /// </summary>
        MoveOwed = 6,
        /// <summary>
        /// P8A batch 4 (RM-1): in Reminders the player ended the turn on purpose without applying this occurrence.
        /// It is never applied later and never warns again.
        /// </summary>
        Skipped = 7,
    }

    public sealed class TrapFloorDodgeAssistanceState
    {
        private readonly ReadOnlyCollection<TabletopObjectId> targetFloorCardIds;

        internal TrapFloorDodgeAssistanceState(
            PlayerId playerId,
            TabletopObjectId pawnId,
            TableCoordinate pawnStartPosition,
            TrapFloorCoordinate originCoordinate,
            IEnumerable<TabletopObjectId> targetFloorCardIds)
        {
            if (playerId.IsEmpty) throw new ArgumentException("Dodge Player ID cannot be empty.", nameof(playerId));
            if (pawnId.IsEmpty) throw new ArgumentException("Dodge Pawn ID cannot be empty.", nameof(pawnId));
            if (targetFloorCardIds == null) throw new ArgumentNullException(nameof(targetFloorCardIds));

            List<TabletopObjectId> targets = new List<TabletopObjectId>();
            HashSet<TabletopObjectId> uniqueTargets = new HashSet<TabletopObjectId>();
            foreach (TabletopObjectId targetFloorCardId in targetFloorCardIds)
            {
                if (targetFloorCardId.IsEmpty || !uniqueTargets.Add(targetFloorCardId))
                    throw new ArgumentException("Dodge target Floor IDs must be non-empty and unique.", nameof(targetFloorCardIds));
                targets.Add(targetFloorCardId);
            }

            PlayerId = playerId;
            PawnId = pawnId;
            PawnStartPosition = pawnStartPosition;
            OriginCoordinate = originCoordinate;
            this.targetFloorCardIds = new ReadOnlyCollection<TabletopObjectId>(targets);
        }

        public PlayerId PlayerId { get; }
        public TabletopObjectId PawnId { get; }
        public TableCoordinate PawnStartPosition { get; }
        public TrapFloorCoordinate OriginCoordinate { get; }
        public IReadOnlyList<TabletopObjectId> TargetFloorCardIds => targetFloorCardIds;

        internal TrapFloorDodgeAssistanceState Copy() =>
            new TrapFloorDodgeAssistanceState(
                PlayerId,
                PawnId,
                PawnStartPosition,
                OriginCoordinate,
                targetFloorCardIds);
    }

    public sealed class TrapFloorRushAssistanceState
    {
        private readonly ReadOnlyCollection<TabletopObjectId> targetFloorCardIds;

        internal TrapFloorRushAssistanceState(
            PlayerId playerId,
            TabletopObjectId pawnId,
            TableCoordinate pawnStartPosition,
            TrapFloorCoordinate originCoordinate,
            IEnumerable<TabletopObjectId> targetFloorCardIds)
        {
            if (playerId.IsEmpty) throw new ArgumentException("Rush Player ID cannot be empty.", nameof(playerId));
            if (pawnId.IsEmpty) throw new ArgumentException("Rush Pawn ID cannot be empty.", nameof(pawnId));
            if (targetFloorCardIds == null) throw new ArgumentNullException(nameof(targetFloorCardIds));

            List<TabletopObjectId> targets = new List<TabletopObjectId>();
            HashSet<TabletopObjectId> uniqueTargets = new HashSet<TabletopObjectId>();
            foreach (TabletopObjectId targetFloorCardId in targetFloorCardIds)
            {
                if (targetFloorCardId.IsEmpty || !uniqueTargets.Add(targetFloorCardId))
                    throw new ArgumentException("Rush target Floor IDs must be non-empty and unique.", nameof(targetFloorCardIds));
                targets.Add(targetFloorCardId);
            }

            PlayerId = playerId;
            PawnId = pawnId;
            PawnStartPosition = pawnStartPosition;
            OriginCoordinate = originCoordinate;
            this.targetFloorCardIds = new ReadOnlyCollection<TabletopObjectId>(targets);
        }

        public PlayerId PlayerId { get; }
        public TabletopObjectId PawnId { get; }
        public TableCoordinate PawnStartPosition { get; }
        public TrapFloorCoordinate OriginCoordinate { get; }
        public IReadOnlyList<TabletopObjectId> TargetFloorCardIds => targetFloorCardIds;

        internal TrapFloorRushAssistanceState Copy() =>
            new TrapFloorRushAssistanceState(
                PlayerId,
                PawnId,
                PawnStartPosition,
                OriginCoordinate,
                targetFloorCardIds);
    }

    public readonly struct TrapFloorAbilityActivationRecord : IEquatable<TrapFloorAbilityActivationRecord>
    {
        public TrapFloorAbilityActivationRecord(
            TabletopObjectId cardInstanceId,
            PlayerId playerId,
            int round)
        {
            if (cardInstanceId.IsEmpty) throw new ArgumentException("Ability Card ID cannot be empty.", nameof(cardInstanceId));
            if (playerId.IsEmpty) throw new ArgumentException("Player ID cannot be empty.", nameof(playerId));
            if (round < 1) throw new ArgumentOutOfRangeException(nameof(round));

            CardInstanceId = cardInstanceId;
            PlayerId = playerId;
            Round = round;
        }

        public TabletopObjectId CardInstanceId { get; }
        public PlayerId PlayerId { get; }
        public int Round { get; }

        public bool Equals(TrapFloorAbilityActivationRecord other) =>
            CardInstanceId == other.CardInstanceId
            && PlayerId == other.PlayerId
            && Round == other.Round;

        public override bool Equals(object obj) =>
            obj is TrapFloorAbilityActivationRecord other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hashCode = CardInstanceId.GetHashCode();
                hashCode = (hashCode * 397) ^ PlayerId.GetHashCode();
                hashCode = (hashCode * 397) ^ Round;
                return hashCode;
            }
        }
    }

    public sealed class TrapFloorTrapResolutionRecord
    {
        internal TrapFloorTrapResolutionRecord(
            TabletopObjectId floorCardId,
            PlayerId affectedPlayerId,
            long revealedRevision,
            TrapFloorFloorContentDefinition content,
            TrapFloorTrapResolutionDisposition disposition)
        {
            if (floorCardId.IsEmpty) throw new ArgumentException("Floor Card ID cannot be empty.", nameof(floorCardId));
            if (affectedPlayerId.IsEmpty) throw new ArgumentException("Affected Player ID cannot be empty.", nameof(affectedPlayerId));
            if (revealedRevision < 1) throw new ArgumentOutOfRangeException(nameof(revealedRevision));
            if (content == null) throw new ArgumentNullException(nameof(content));
            if (content.Category != TrapFloorFloorContentCategory.Trap)
                throw new ArgumentException("Only Trap content can have Trap resolution state.", nameof(content));
            if (!Enum.IsDefined(typeof(TrapFloorTrapResolutionDisposition), disposition))
                throw new ArgumentOutOfRangeException(nameof(disposition));

            FloorCardId = floorCardId;
            AffectedPlayerId = affectedPlayerId;
            RevealedRevision = revealedRevision;
            Content = content;
            Disposition = disposition;
        }

        public TabletopObjectId FloorCardId { get; }
        public PlayerId AffectedPlayerId { get; }
        public long RevealedRevision { get; }
        public TrapFloorFloorContentDefinition Content { get; }
        public TrapFloorTrapResolutionDisposition Disposition { get; private set; }
        public bool IsPending => Disposition == TrapFloorTrapResolutionDisposition.Pending;
        /// <summary>P8A batch 4: a Spring or Crane whose pawn move to <see cref="LaunchTargetFloorCardId"/> is still owed.</summary>
        public bool IsMoveOwed => Disposition == TrapFloorTrapResolutionDisposition.MoveOwed;
        /// <summary>The tile a Spring or Crane sends the pawn to (empty until it has been resolved).</summary>
        public TabletopObjectId LaunchTargetFloorCardId { get; private set; }

        internal void SetDisposition(TrapFloorTrapResolutionDisposition disposition)
        {
            if (!Enum.IsDefined(typeof(TrapFloorTrapResolutionDisposition), disposition))
                throw new ArgumentOutOfRangeException(nameof(disposition));
            Disposition = disposition;
        }

        internal void SetMoveOwed(TabletopObjectId target)
        {
            if (target.IsEmpty) throw new ArgumentException("A move needs a target tile.", nameof(target));
            LaunchTargetFloorCardId = target;
            Disposition = TrapFloorTrapResolutionDisposition.MoveOwed;
        }

        // R2/R3 (doc 78): the Crane's roll for this occurrence, as rules state (TrapFloorPendingRolls.cs). It travels with
        // the record: Undo, a turn outcome, a whole table and the rules-state check all carry it.
        /// <summary>A roll of the two floor dice was asked for this occurrence (in <see cref="RollRound"/>).</summary>
        public bool IsRollAsked { get; private set; }
        /// <summary>The round the roll was asked in: a roll never carries into another turn.</summary>
        public int RollRound { get; private set; }
        /// <summary>Each floor die's physical revision when the roll was asked: only a later resting state is that roll.</summary>
        public long RollAskedXRevision { get; private set; }
        public long RollAskedYRevision { get; private set; }
        /// <summary>The asked roll has come to rest and its faces were recorded.</summary>
        public bool IsRollRecorded { get; private set; }
        public int RollColumn { get; private set; }
        public int RollRow { get; private set; }
        /// <summary>The floor dice's physical revisions of the recorded roll: it counts only while the dice still lie as rolled.</summary>
        public long RollXRevision { get; private set; }
        public long RollYRevision { get; private set; }
        /// <summary>
        /// How many times a roll was asked for this occurrence (1 for the first ask). The same on every computer, unlike
        /// the revisions above, so a screen can tell one ask from the next.
        /// </summary>
        public int RollAskCount { get; private set; }

        /// <summary>The roll is used up or withdrawn: nothing is asked and nothing is recorded (the count stays).</summary>
        internal void ClearRoll()
        {
            IsRollAsked = false;
            IsRollRecorded = false;
            RollColumn = 0;
            RollRow = 0;
            RollXRevision = 0;
            RollYRevision = 0;
        }

        internal void AskRoll(int round, long xRevision, long yRevision)
        {
            RollAskCount++;
            IsRollAsked = true;
            RollRound = round;
            RollAskedXRevision = xRevision;
            RollAskedYRevision = yRevision;
            IsRollRecorded = false;
            RollColumn = 0;
            RollRow = 0;
            RollXRevision = 0;
            RollYRevision = 0;
        }

        internal void RecordRoll(int column, int row, long xRevision, long yRevision)
        {
            IsRollRecorded = true;
            RollColumn = column;
            RollRow = row;
            RollXRevision = xRevision;
            RollYRevision = yRevision;
        }

        internal TrapFloorTrapResolutionRecord Copy() =>
            new TrapFloorTrapResolutionRecord(
                FloorCardId,
                AffectedPlayerId,
                RevealedRevision,
                Content,
                Disposition)
            {
                LaunchTargetFloorCardId = LaunchTargetFloorCardId,
                IsRollAsked = IsRollAsked,
                RollRound = RollRound,
                RollAskedXRevision = RollAskedXRevision,
                RollAskedYRevision = RollAskedYRevision,
                IsRollRecorded = IsRollRecorded,
                RollColumn = RollColumn,
                RollRow = RollRow,
                RollXRevision = RollXRevision,
                RollYRevision = RollYRevision,
                RollAskCount = RollAskCount,
            };
    }

    /// <summary>Small authoritative next-Round status owned by Trap Floor assistance.</summary>
    public sealed class TrapFloorBlindStatusState
    {
        internal TrapFloorBlindStatusState(
            PlayerId playerId,
            int appliesInRound,
            TrapFloorBlindDirectionMapping directionMapping,
            TabletopObjectId directionDieId = default,
            int? directionRoll = null,
            TrapFloorBlindMovementDirection? movementDirection = null)
        {
            if (playerId.IsEmpty) throw new ArgumentException("Blind Player ID cannot be empty.", nameof(playerId));
            if (appliesInRound < 2) throw new ArgumentOutOfRangeException(nameof(appliesInRound));
            if (directionMapping == null) throw new ArgumentNullException(nameof(directionMapping));
            if (directionRoll.HasValue != movementDirection.HasValue
                || directionRoll.HasValue != !directionDieId.IsEmpty
                || (directionRoll.HasValue && (directionRoll.Value < 1 || directionRoll.Value > 4)))
                throw new ArgumentException("Resolved Blind direction state must contain one complete d4 result.");

            PlayerId = playerId;
            AppliesInRound = appliesInRound;
            DirectionMapping = directionMapping.Copy();
            DirectionDieId = directionDieId;
            DirectionRoll = directionRoll;
            MovementDirection = movementDirection;
        }

        public PlayerId PlayerId { get; }
        public int AppliesInRound { get; }
        public bool NoDrawNextRound => true;
        public TrapFloorBlindDirectionMapping DirectionMapping { get; }
        public TabletopObjectId DirectionDieId { get; private set; }
        public int? DirectionRoll { get; private set; }
        public TrapFloorBlindMovementDirection? MovementDirection { get; private set; }
        public bool IsDirectionResolved => DirectionRoll.HasValue;

        internal TrapFloorBlindMovementDirection ResolveDirection(
            TabletopObjectId directionDieId,
            int d4Result)
        {
            if (directionDieId.IsEmpty) throw new ArgumentException("Blind direction Die ID cannot be empty.", nameof(directionDieId));
            if (IsDirectionResolved) throw new InvalidOperationException("Blind direction is already resolved for this Round.");
            TrapFloorBlindMovementDirection direction = DirectionMapping.Resolve(d4Result);
            DirectionDieId = directionDieId;
            DirectionRoll = d4Result;
            MovementDirection = direction;
            return direction;
        }

        // R2/R3 (doc 78): the d4 roll asked for this status, as rules state (TrapFloorPendingRolls.cs).
        /// <summary>The d4 whose roll was asked for the direction (empty: not asked yet).</summary>
        public TabletopObjectId RollDieId { get; private set; }
        /// <summary>That d4's physical revision when the roll was asked: only a later resting state is that roll.</summary>
        public long RollAskedRevision { get; private set; }
        public bool IsRollAsked => !RollDieId.IsEmpty;

        internal void AskRoll(TabletopObjectId dieId, long dieRevision)
        {
            if (dieId.IsEmpty) throw new ArgumentException("Blind direction Die ID cannot be empty.", nameof(dieId));
            RollDieId = dieId;
            RollAskedRevision = dieRevision;
        }

        internal TrapFloorBlindStatusState Copy() =>
            new TrapFloorBlindStatusState(
                PlayerId,
                AppliesInRound,
                DirectionMapping,
                DirectionDieId,
                DirectionRoll,
                MovementDirection)
            {
                RollDieId = RollDieId,
                RollAskedRevision = RollAskedRevision,
            };
    }

    /// <summary>Authoritative next-Round movement guidance from one resolved Slow Trap.</summary>
    public sealed class TrapFloorSlowStatusState
    {
        internal TrapFloorSlowStatusState(
            PlayerId playerId,
            int appliesInRound,
            int movementModifier,
            TabletopObjectId sourceTrapFloorCardId)
        {
            if (playerId.IsEmpty) throw new ArgumentException("Slow Player ID cannot be empty.", nameof(playerId));
            if (appliesInRound < 2) throw new ArgumentOutOfRangeException(nameof(appliesInRound));
            if (movementModifier == 0) throw new ArgumentOutOfRangeException(nameof(movementModifier));
            if (sourceTrapFloorCardId.IsEmpty)
                throw new ArgumentException("Slow source Trap Floor Card ID cannot be empty.", nameof(sourceTrapFloorCardId));

            PlayerId = playerId;
            AppliesInRound = appliesInRound;
            MovementModifier = movementModifier;
            SourceTrapFloorCardId = sourceTrapFloorCardId;
        }

        public PlayerId PlayerId { get; }
        public int AppliesInRound { get; }
        public int MovementModifier { get; }
        public TabletopObjectId SourceTrapFloorCardId { get; }

        internal TrapFloorSlowStatusState Copy() =>
            new TrapFloorSlowStatusState(
                PlayerId,
                AppliesInRound,
                MovementModifier,
                SourceTrapFloorCardId);
    }

    /// <summary>Authoritative next-Round stay-in-place guidance from one resolved Sticky Trap.</summary>
    public sealed class TrapFloorStickyStatusState
    {
        internal TrapFloorStickyStatusState(
            PlayerId playerId,
            int appliesInRound,
            bool movementAllowed,
            TabletopObjectId sourceTrapFloorCardId)
        {
            if (playerId.IsEmpty) throw new ArgumentException("Sticky Player ID cannot be empty.", nameof(playerId));
            if (appliesInRound < 2) throw new ArgumentOutOfRangeException(nameof(appliesInRound));
            if (movementAllowed) throw new ArgumentException("Sticky guidance must disallow movement.", nameof(movementAllowed));
            if (sourceTrapFloorCardId.IsEmpty)
                throw new ArgumentException("Sticky source Trap Floor Card ID cannot be empty.", nameof(sourceTrapFloorCardId));

            PlayerId = playerId;
            AppliesInRound = appliesInRound;
            MovementAllowed = movementAllowed;
            SourceTrapFloorCardId = sourceTrapFloorCardId;
        }

        public PlayerId PlayerId { get; }
        public int AppliesInRound { get; }
        public bool MovementAllowed { get; }
        public TabletopObjectId SourceTrapFloorCardId { get; }

        internal TrapFloorStickyStatusState Copy() =>
            new TrapFloorStickyStatusState(
                PlayerId,
                AppliesInRound,
                MovementAllowed,
                SourceTrapFloorCardId);
    }

    /// <summary>
    /// Match-scoped Trap/Ability assistance only. It never constrains physical tabletop interaction.
    /// </summary>
    public sealed partial class TrapFloorAbilityResolutionState
    {
        private readonly List<TrapFloorTrapResolutionRecord> trapRecords =
            new List<TrapFloorTrapResolutionRecord>();
        private readonly ReadOnlyCollection<TrapFloorTrapResolutionRecord> readOnlyTrapRecords;
        private readonly HashSet<TrapFloorAbilityActivationRecord> abilityActivations =
            new HashSet<TrapFloorAbilityActivationRecord>();
        private readonly List<TrapFloorBlindStatusState> blindStatuses =
            new List<TrapFloorBlindStatusState>();
        private readonly ReadOnlyCollection<TrapFloorBlindStatusState> readOnlyBlindStatuses;
        private readonly List<TrapFloorSlowStatusState> slowStatuses =
            new List<TrapFloorSlowStatusState>();
        private readonly ReadOnlyCollection<TrapFloorSlowStatusState> readOnlySlowStatuses;
        private readonly List<TrapFloorStickyStatusState> stickyStatuses =
            new List<TrapFloorStickyStatusState>();
        private readonly ReadOnlyCollection<TrapFloorStickyStatusState> readOnlyStickyStatuses;
        private TrapFloorDodgeAssistanceState activeDodgeAssistance;
        private TrapFloorRushAssistanceState activeRushAssistance;

        public TrapFloorAbilityResolutionState(MatchId matchId)
        {
            if (matchId.IsEmpty) throw new ArgumentException("Match ID cannot be empty.", nameof(matchId));
            MatchId = matchId;
            readOnlyTrapRecords = trapRecords.AsReadOnly();
            readOnlyBlindStatuses = blindStatuses.AsReadOnly();
            readOnlySlowStatuses = slowStatuses.AsReadOnly();
            readOnlyStickyStatuses = stickyStatuses.AsReadOnly();
        }

        public MatchId MatchId { get; }
        public IReadOnlyList<TrapFloorTrapResolutionRecord> TrapRecords => readOnlyTrapRecords;
        public IReadOnlyList<TrapFloorBlindStatusState> BlindStatuses => readOnlyBlindStatuses;
        public IReadOnlyList<TrapFloorSlowStatusState> SlowStatuses => readOnlySlowStatuses;
        public IReadOnlyList<TrapFloorStickyStatusState> StickyStatuses => readOnlyStickyStatuses;
        public TrapFloorDodgeAssistanceState ActiveDodgeAssistance => activeDodgeAssistance;
        public TrapFloorRushAssistanceState ActiveRushAssistance => activeRushAssistance;
        public bool HasAbilityActivatedThisTurn(
            TabletopObjectId cardInstanceId,
            PlayerId playerId,
            int round) =>
            abilityActivations.Contains(
                new TrapFloorAbilityActivationRecord(cardInstanceId, playerId, round));

        internal void RecordRevealedTrap(
            long acceptedRevision,
            PlayerId affectedPlayerId,
            TrapFloorFloorCardState floorCard)
        {
            if (floorCard == null) throw new ArgumentNullException(nameof(floorCard));
            if (floorCard.Content.Category != TrapFloorFloorContentCategory.Trap) return;
            if (IsDisarmed(floorCard.ObjectId)) return; // step 5: a disarmed Trap is harmless
            // Step 5: a Trap that Arm and Disarm turned back face down triggers again (a new waiting record).
            bool rearmed = TakeRearmed(floorCard.ObjectId);
            for (int i = 0; i < trapRecords.Count && !rearmed; i++)
            {
                if (trapRecords[i].FloorCardId == floorCard.ObjectId) return;
            }

            trapRecords.Add(new TrapFloorTrapResolutionRecord(
                floorCard.ObjectId,
                affectedPlayerId,
                acceptedRevision,
                floorCard.Content,
                TrapFloorTrapResolutionDisposition.Pending));
        }

        // MODE-2 (owner, 2026-10-22, Survival): once the Grand Exit is face up, stepping on a Trap tile triggers it again:
        // a new waiting record for the player who stepped on it (TryGetTrap reads the newest).
        internal void RecordRetriggeredTrap(
            long acceptedRevision,
            PlayerId affectedPlayerId,
            TrapFloorFloorCardState floorCard)
        {
            if (floorCard == null) throw new ArgumentNullException(nameof(floorCard));
            if (floorCard.Content.Category != TrapFloorFloorContentCategory.Trap) return;
            trapRecords.Add(new TrapFloorTrapResolutionRecord(
                floorCard.ObjectId,
                affectedPlayerId,
                acceptedRevision,
                floorCard.Content,
                TrapFloorTrapResolutionDisposition.Pending));
        }

        public bool TryGetTrap(
            TabletopObjectId floorCardId,
            out TrapFloorTrapResolutionRecord record)
        {
            for (int i = trapRecords.Count - 1; i >= 0; i--)
            {
                if (trapRecords[i].FloorCardId == floorCardId)
                {
                    record = trapRecords[i];
                    return true;
                }
            }

            record = null;
            return false;
        }

        internal bool TryGetLatestPendingTrap(
            PlayerId playerId,
            bool requireSupportedConsequence,
            out TrapFloorTrapResolutionRecord record)
        {
            for (int i = trapRecords.Count - 1; i >= 0; i--)
            {
                TrapFloorTrapResolutionRecord candidate = trapRecords[i];
                if (candidate.AffectedPlayerId == playerId
                    && candidate.IsPending
                    && (!requireSupportedConsequence
                        || candidate.Content.HasSupportedAssistedTrapEffect))
                {
                    record = candidate;
                    return true;
                }
            }

            record = null;
            return false;
        }

        internal void RecordAbilityActivation(
            TabletopObjectId abilityCardId,
            PlayerId playerId,
            int round)
        {
            abilityActivations.Add(
                new TrapFloorAbilityActivationRecord(abilityCardId, playerId, round));
        }

        public bool TryGetBlindStatus(
            PlayerId playerId,
            int round,
            out TrapFloorBlindStatusState status)
        {
            for (int i = blindStatuses.Count - 1; i >= 0; i--)
            {
                TrapFloorBlindStatusState candidate = blindStatuses[i];
                if (candidate.PlayerId == playerId && candidate.AppliesInRound == round)
                {
                    status = candidate;
                    return true;
                }
            }

            status = null;
            return false;
        }

        internal void ScheduleBlind(
            PlayerId playerId,
            int appliesInRound,
            TrapFloorBlindDirectionMapping directionMapping)
        {
            for (int i = blindStatuses.Count - 1; i >= 0; i--)
            {
                if (blindStatuses[i].PlayerId == playerId
                    && blindStatuses[i].AppliesInRound == appliesInRound)
                {
                    blindStatuses.RemoveAt(i);
                }
            }
            blindStatuses.Add(new TrapFloorBlindStatusState(
                playerId,
                appliesInRound,
                directionMapping));
        }

        internal bool ExpireBlindBeforeRound(int currentRound)
        {
            bool removed = false;
            for (int i = blindStatuses.Count - 1; i >= 0; i--)
            {
                if (blindStatuses[i].AppliesInRound < currentRound)
                {
                    blindStatuses.RemoveAt(i);
                    removed = true;
                }
            }
            return removed;
        }

        internal TrapFloorBlindMovementDirection ResolveBlindDirection(
            PlayerId playerId,
            int round,
            TabletopObjectId dieId,
            int d4Result)
        {
            if (!TryGetBlindStatus(playerId, round, out TrapFloorBlindStatusState status))
                throw new InvalidOperationException("The Player has no active Blind status for this Round.");
            return status.ResolveDirection(dieId, d4Result);
        }

        public bool TryGetSlowStatus(
            PlayerId playerId,
            int round,
            out TrapFloorSlowStatusState status)
        {
            for (int i = slowStatuses.Count - 1; i >= 0; i--)
            {
                TrapFloorSlowStatusState candidate = slowStatuses[i];
                if (candidate.PlayerId == playerId && candidate.AppliesInRound == round)
                {
                    status = candidate;
                    return true;
                }
            }

            status = null;
            return false;
        }

        internal void ScheduleSlow(
            PlayerId playerId,
            int appliesInRound,
            int movementModifier,
            TabletopObjectId sourceTrapFloorCardId)
        {
            for (int i = slowStatuses.Count - 1; i >= 0; i--)
            {
                if (slowStatuses[i].PlayerId == playerId
                    && slowStatuses[i].AppliesInRound == appliesInRound)
                    slowStatuses.RemoveAt(i);
            }

            slowStatuses.Add(new TrapFloorSlowStatusState(
                playerId,
                appliesInRound,
                movementModifier,
                sourceTrapFloorCardId));
        }

        /// <summary>
        /// Adds a movement change for a Player's round (Overcharged +1), combined with any change already
        /// scheduled for that round. A total of 0 removes the status.
        /// </summary>
        internal void AddMovementModifier(
            PlayerId playerId,
            int appliesInRound,
            int movementModifier,
            TabletopObjectId sourceFloorCardId)
        {
            int total = movementModifier;
            for (int i = slowStatuses.Count - 1; i >= 0; i--)
            {
                if (slowStatuses[i].PlayerId == playerId
                    && slowStatuses[i].AppliesInRound == appliesInRound)
                {
                    total += slowStatuses[i].MovementModifier;
                    slowStatuses.RemoveAt(i);
                }
            }

            if (total != 0)
            {
                slowStatuses.Add(new TrapFloorSlowStatusState(
                    playerId,
                    appliesInRound,
                    total,
                    sourceFloorCardId));
            }
        }

        internal bool ExpireSlowBeforeRound(int currentRound)
        {
            bool removed = false;
            for (int i = slowStatuses.Count - 1; i >= 0; i--)
            {
                if (slowStatuses[i].AppliesInRound < currentRound)
                {
                    slowStatuses.RemoveAt(i);
                    removed = true;
                }
            }
            return removed;
        }

        public bool TryGetStickyStatus(
            PlayerId playerId,
            int round,
            out TrapFloorStickyStatusState status)
        {
            for (int i = stickyStatuses.Count - 1; i >= 0; i--)
            {
                TrapFloorStickyStatusState candidate = stickyStatuses[i];
                if (candidate.PlayerId == playerId && candidate.AppliesInRound == round)
                {
                    status = candidate;
                    return true;
                }
            }

            status = null;
            return false;
        }

        internal void ScheduleSticky(
            PlayerId playerId,
            int appliesInRound,
            bool movementAllowed,
            TabletopObjectId sourceTrapFloorCardId)
        {
            for (int i = stickyStatuses.Count - 1; i >= 0; i--)
            {
                if (stickyStatuses[i].PlayerId == playerId
                    && stickyStatuses[i].AppliesInRound == appliesInRound)
                    stickyStatuses.RemoveAt(i);
            }

            stickyStatuses.Add(new TrapFloorStickyStatusState(
                playerId,
                appliesInRound,
                movementAllowed,
                sourceTrapFloorCardId));
        }

        internal bool ExpireStickyBeforeRound(int currentRound)
        {
            bool removed = false;
            for (int i = stickyStatuses.Count - 1; i >= 0; i--)
            {
                if (stickyStatuses[i].AppliesInRound < currentRound)
                {
                    stickyStatuses.RemoveAt(i);
                    removed = true;
                }
            }
            return removed;
        }

        internal void BeginDodgeAssistance(TrapFloorDodgeAssistanceState assistance)
        {
            activeDodgeAssistance = assistance?.Copy()
                ?? throw new ArgumentNullException(nameof(assistance));
            activeRushAssistance = null;
        }

        internal void BeginRushAssistance(TrapFloorRushAssistanceState assistance)
        {
            activeRushAssistance = assistance?.Copy()
                ?? throw new ArgumentNullException(nameof(assistance));
            activeDodgeAssistance = null;
        }

        internal bool ClearDodgeAssistance()
        {
            if (activeDodgeAssistance == null) return false;
            activeDodgeAssistance = null;
            return true;
        }

        internal bool ClearRushAssistance()
        {
            if (activeRushAssistance == null) return false;
            activeRushAssistance = null;
            return true;
        }

        internal bool ClearMovementAssistance()
        {
            bool cleared = activeDodgeAssistance != null || activeRushAssistance != null;
            activeDodgeAssistance = null;
            activeRushAssistance = null;
            return cleared;
        }

        /// <summary>P8A batch 4: the oldest Spring/Crane move still owed by <paramref name="playerId"/>, if any.</summary>
        public bool TryGetOwedMove(PlayerId playerId, out TrapFloorTrapResolutionRecord record)
        {
            for (int i = 0; i < trapRecords.Count; i++)
            {
                if (trapRecords[i].IsMoveOwed && trapRecords[i].AffectedPlayerId == playerId)
                {
                    record = trapRecords[i];
                    return true;
                }
            }

            record = null;
            return false;
        }

        /// <summary>
        /// P8A batch 4: the owed move to <paramref name="landedFloorCardId"/> was made, so that Spring/Crane occurrence is
        /// done. An empty tile id completes every move the player owes. Idempotent: false when nothing was owed.
        /// </summary>
        internal bool CompleteOwedMove(PlayerId playerId, TabletopObjectId landedFloorCardId)
        {
            bool done = false;
            for (int i = 0; i < trapRecords.Count; i++)
            {
                TrapFloorTrapResolutionRecord record = trapRecords[i];
                if (!record.IsMoveOwed || record.AffectedPlayerId != playerId) continue;
                if (!landedFloorCardId.IsEmpty && record.LaunchTargetFloorCardId != landedFloorCardId) continue;
                record.SetDisposition(TrapFloorTrapResolutionDisposition.Resolved);
                done = true;
            }

            return done;
        }

        /// <summary>
        /// P8A batch 4 (RM-1): the player ended the turn on purpose (Reminders override) with these occurrences still
        /// open. Each Pending or move-owed record of theirs becomes Skipped: it is never applied later and never warns
        /// again. A lit move of theirs goes out. Returns how many were skipped.
        /// </summary>
        internal int SkipUnresolved(PlayerId playerId)
        {
            int skipped = 0;
            bool owedMove = false;
            for (int i = 0; i < trapRecords.Count; i++)
            {
                TrapFloorTrapResolutionRecord record = trapRecords[i];
                if (record.AffectedPlayerId != playerId || (!record.IsPending && !record.IsMoveOwed)) continue;
                owedMove |= record.IsMoveOwed;
                record.SetDisposition(TrapFloorTrapResolutionDisposition.Skipped);
                skipped++;
            }

            if (owedMove && activeDodgeAssistance != null && activeDodgeAssistance.PlayerId == playerId) activeDodgeAssistance = null;
            return skipped;
        }

        internal TrapFloorDodgeAssistanceState CopyDodgeAssistance() =>
            activeDodgeAssistance?.Copy();

        internal TrapFloorRushAssistanceState CopyRushAssistance() =>
            activeRushAssistance?.Copy();

        internal TrapFloorTrapResolutionRecord[] CopyTrapRecords()
        {
            TrapFloorTrapResolutionRecord[] copy = new TrapFloorTrapResolutionRecord[trapRecords.Count];
            for (int i = 0; i < trapRecords.Count; i++) copy[i] = trapRecords[i].Copy();
            return copy;
        }

        /// <summary>
        /// Rules v1.151126 (owner, 2026-11-15): the Ability cards this player used in this round's turn, so a rule can ask
        /// whether one of them was an Action ("a turn is a move or an Action; no Reaction after an Action").
        /// </summary>
        public void CollectUsedThisTurn(PlayerId playerId, int round, List<TabletopObjectId> cards)
        {
            if (cards == null) return;
            foreach (TrapFloorAbilityActivationRecord activation in abilityActivations)
            {
                if (activation.PlayerId == playerId && activation.Round == round) cards.Add(activation.CardInstanceId);
            }
        }

        internal TrapFloorAbilityActivationRecord[] CopyAbilityActivations()
        {
            TrapFloorAbilityActivationRecord[] copy =
                new TrapFloorAbilityActivationRecord[abilityActivations.Count];
            abilityActivations.CopyTo(copy);
            return copy;
        }

        internal TrapFloorBlindStatusState[] CopyBlindStatuses()
        {
            TrapFloorBlindStatusState[] copy = new TrapFloorBlindStatusState[blindStatuses.Count];
            for (int i = 0; i < blindStatuses.Count; i++) copy[i] = blindStatuses[i].Copy();
            return copy;
        }

        internal TrapFloorSlowStatusState[] CopySlowStatuses()
        {
            TrapFloorSlowStatusState[] copy = new TrapFloorSlowStatusState[slowStatuses.Count];
            for (int i = 0; i < slowStatuses.Count; i++) copy[i] = slowStatuses[i].Copy();
            return copy;
        }

        internal TrapFloorStickyStatusState[] CopyStickyStatuses()
        {
            TrapFloorStickyStatusState[] copy = new TrapFloorStickyStatusState[stickyStatuses.Count];
            for (int i = 0; i < stickyStatuses.Count; i++) copy[i] = stickyStatuses[i].Copy();
            return copy;
        }

        internal void Restore(
            IEnumerable<TrapFloorTrapResolutionRecord> restoredTrapRecords,
            IEnumerable<TrapFloorAbilityActivationRecord> restoredAbilityActivations,
            TrapFloorDodgeAssistanceState restoredDodgeAssistance,
            TrapFloorRushAssistanceState restoredRushAssistance,
            IEnumerable<TrapFloorBlindStatusState> restoredBlindStatuses,
            IEnumerable<TrapFloorSlowStatusState> restoredSlowStatuses,
            IEnumerable<TrapFloorStickyStatusState> restoredStickyStatuses)
        {
            if (restoredTrapRecords == null) throw new ArgumentNullException(nameof(restoredTrapRecords));
            if (restoredAbilityActivations == null) throw new ArgumentNullException(nameof(restoredAbilityActivations));
            if (restoredBlindStatuses == null) throw new ArgumentNullException(nameof(restoredBlindStatuses));
            if (restoredSlowStatuses == null) throw new ArgumentNullException(nameof(restoredSlowStatuses));
            if (restoredStickyStatuses == null) throw new ArgumentNullException(nameof(restoredStickyStatuses));
            trapRecords.Clear();
            foreach (TrapFloorTrapResolutionRecord record in restoredTrapRecords)
            {
                if (record == null) throw new ArgumentException("Restored Trap record cannot be null.", nameof(restoredTrapRecords));
                trapRecords.Add(record.Copy());
            }

            abilityActivations.Clear();
            foreach (TrapFloorAbilityActivationRecord activation in restoredAbilityActivations)
            {
                if (activation.CardInstanceId.IsEmpty
                    || activation.PlayerId.IsEmpty
                    || activation.Round < 1)
                {
                    throw new ArgumentException(
                        "Restored Ability activation context is invalid.",
                        nameof(restoredAbilityActivations));
                }
                if (!abilityActivations.Add(activation))
                {
                    throw new ArgumentException(
                        "Restored Ability activations must be unique.",
                        nameof(restoredAbilityActivations));
                }
            }

            activeDodgeAssistance = restoredDodgeAssistance?.Copy();
            activeRushAssistance = restoredRushAssistance?.Copy();
            if (activeDodgeAssistance != null && activeRushAssistance != null)
                throw new ArgumentException("Only one Trap Floor movement assistance may be active.");

            blindStatuses.Clear();
            foreach (TrapFloorBlindStatusState status in restoredBlindStatuses)
            {
                if (status == null)
                    throw new ArgumentException("Restored Blind status cannot be null.", nameof(restoredBlindStatuses));
                for (int i = 0; i < blindStatuses.Count; i++)
                {
                    if (blindStatuses[i].PlayerId == status.PlayerId
                        && blindStatuses[i].AppliesInRound == status.AppliesInRound)
                        throw new ArgumentException("Restored Blind statuses must be unique per Player and Round.", nameof(restoredBlindStatuses));
                }
                blindStatuses.Add(status.Copy());
            }

            slowStatuses.Clear();
            foreach (TrapFloorSlowStatusState status in restoredSlowStatuses)
            {
                if (status == null)
                    throw new ArgumentException("Restored Slow status cannot be null.", nameof(restoredSlowStatuses));
                for (int i = 0; i < slowStatuses.Count; i++)
                {
                    if (slowStatuses[i].PlayerId == status.PlayerId
                        && slowStatuses[i].AppliesInRound == status.AppliesInRound)
                        throw new ArgumentException("Restored Slow statuses must be unique per Player and Round.", nameof(restoredSlowStatuses));
                }
                slowStatuses.Add(status.Copy());
            }

            stickyStatuses.Clear();
            foreach (TrapFloorStickyStatusState status in restoredStickyStatuses)
            {
                if (status == null)
                    throw new ArgumentException("Restored Sticky status cannot be null.", nameof(restoredStickyStatuses));
                for (int i = 0; i < stickyStatuses.Count; i++)
                {
                    if (stickyStatuses[i].PlayerId == status.PlayerId
                        && stickyStatuses[i].AppliesInRound == status.AppliesInRound)
                        throw new ArgumentException("Restored Sticky statuses must be unique per Player and Round.", nameof(restoredStickyStatuses));
                }
                stickyStatuses.Add(status.Copy());
            }
        }
    }

    public enum TrapFloorAbilityActivationError
    {
        None = 0,
        UnsupportedAbility = 1,
        ActorIsNotActivePlayer = 2,
        AbilityAlreadyUsed = 3,
        CardIdentityMismatch = 4,
        NoUnresolvedTrap = 5,
        NoPendingTrapConsequence = 6,
        PawnFloorUnavailable = 7,
        NoValidDodgeDestination = 8,
        NoValidRushDestination = 9,
        /// <summary>Rules v1.151126: a turn is a move or an Action (the player has moved, or already used an Action).</summary>
        ActionAfterMove = 10,
        /// <summary>Rules v1.151126: no Reaction after an Action in the same turn.</summary>
        ReactionAfterAction = 11,
        /// <summary>Step 5: the tile or tiles the Ability needs were not picked, or are not allowed.</summary>
        NoTargetChosen = 12,
        /// <summary>Step 5: Jump: no hole next to the pawn with a tile to land on behind it.</summary>
        NoJumpDestination = 13,
        /// <summary>Step 5: Lasso: the user is not a teammate who may pull the turn player now.</summary>
        LassoNotAllowed = 14,
        /// <summary>Step 5: Insurance is used by itself when the player falls, never from a Console.</summary>
        UsedOnlyWhenFalling = 15,
        /// <summary>Friend (2026-12-20): Mystery Box: the Console Card deck is empty.</summary>
        NothingToDraw = 16,
    }

    public readonly struct TrapFloorAbilityActivationResult
    {
        private TrapFloorAbilityActivationResult(
            bool succeeded,
            TrapFloorAbilityActivationError error,
            TrapFloorAbilityEffect effect,
            TrapFloorTrapResolutionRecord trap,
            TrapFloorAbilityTileChanges tiles = null)
        {
            Succeeded = succeeded;
            Error = error;
            Effect = effect;
            Trap = trap;
            Tiles = tiles;
        }

        public bool Succeeded { get; }
        public TrapFloorAbilityActivationError Error { get; }
        public TrapFloorAbilityEffect Effect { get; }
        public TrapFloorTrapResolutionRecord Trap { get; }
        /// <summary>Step 5: the floor tiles this use turned over (null: none).</summary>
        public TrapFloorAbilityTileChanges Tiles { get; }

        internal static TrapFloorAbilityActivationResult AcceptedTiles(
            TrapFloorAbilityEffect effect,
            TrapFloorTrapResolutionRecord trap,
            TrapFloorAbilityTileChanges tiles) =>
            new TrapFloorAbilityActivationResult(true, TrapFloorAbilityActivationError.None, effect, trap, tiles);

        internal static TrapFloorAbilityActivationResult Accepted(
            TrapFloorAbilityEffect effect,
            TrapFloorTrapResolutionRecord trap) =>
            new TrapFloorAbilityActivationResult(true, TrapFloorAbilityActivationError.None, effect, trap);

        internal static TrapFloorAbilityActivationResult Failure(
            TrapFloorAbilityActivationError error,
            TrapFloorAbilityEffect effect = TrapFloorAbilityEffect.None) =>
            new TrapFloorAbilityActivationResult(false, error, effect, null);
    }

    public enum TrapFloorLaunchError
    {
        None = 0,
        NotAPendingLaunchTrap = 1,
        Unavailable = 2,
        RevisionConflict = 3,
        ActorIsNotActivePlayer = 4,
        DiceNotSettled = 5,
        EliminationRejected = 6,
        DieBeyondGrid = 7,
    }

    /// <summary>Outcome of a Spring or Crane Trap: the player is eliminated, or must move to the target tile.</summary>
    public readonly struct TrapFloorLaunchResult
    {
        private TrapFloorLaunchResult(
            bool succeeded,
            TrapFloorLaunchError error,
            long revision,
            bool eliminated,
            bool targetOnGrid,
            int targetX,
            int targetY,
            TabletopObjectId targetFloorCardId,
            TabletopObjectId savedByCardId = default)
        {
            Succeeded = succeeded;
            Error = error;
            Revision = revision;
            IsEliminated = eliminated;
            TargetOnGrid = targetOnGrid;
            TargetX = targetX;
            TargetY = targetY;
            TargetFloorCardId = targetFloorCardId;
            SavedByCardId = savedByCardId;
        }

        /// <summary>Step 5: the card (Insurance) that kept the player from falling; the pawn stays.</summary>
        public TabletopObjectId SavedByCardId { get; }

        internal static TrapFloorLaunchResult Saved(long revision, TabletopObjectId stayFloorCardId, TrapFloorCoordinate stay, TabletopObjectId card) =>
            new TrapFloorLaunchResult(true, TrapFloorLaunchError.None, revision, false, true, stay.X, stay.Y, stayFloorCardId, card);

        public bool Succeeded { get; }
        public TrapFloorLaunchError Error { get; }
        public long Revision { get; }
        public bool IsEliminated { get; }
        public bool TargetOnGrid { get; }
        public int TargetX { get; }
        public int TargetY { get; }
        public TabletopObjectId TargetFloorCardId { get; }

        internal static TrapFloorLaunchResult Failure(TrapFloorLaunchError error) =>
            new TrapFloorLaunchResult(false, error, 0, false, false, 0, 0, TabletopObjectId.Empty);

        internal static TrapFloorLaunchResult Eliminated(long revision, int x, int y, bool onGrid) =>
            new TrapFloorLaunchResult(true, TrapFloorLaunchError.None, revision, true, onGrid, x, y, TabletopObjectId.Empty);

        internal static TrapFloorLaunchResult MoveTo(long revision, TabletopObjectId target, TrapFloorCoordinate coordinate) =>
            new TrapFloorLaunchResult(true, TrapFloorLaunchError.None, revision, false, true, coordinate.X, coordinate.Y, target);
    }

    public enum TrapFloorBlindDirectionRollError
    {
        None = 0,
        MatchMismatch = 1,
        RevisionConflict = 2,
        ActorIsNotActivePlayer = 3,
        NoActiveBlindStatus = 4,
        DirectionAlreadyResolved = 5,
        DieUnavailable = 6,
        DieMustBeD4 = 7,
        DieNotSettled = 8,
        /// <summary>P8A: the d4 maps to a direction with no legal step while another direction has one: roll again.</summary>
        DirectionBlocked = 9,
    }

    public struct TrapFloorBlindDirectionRollResult // P8A: not readonly (RolledValue, NoLegalDirection)
    {
        private TrapFloorBlindDirectionRollResult(
            bool succeeded,
            long revision,
            TrapFloorBlindMovementDirection direction,
            TrapFloorBlindDirectionRollError error)
        {
            Succeeded = succeeded;
            Revision = revision;
            Direction = direction;
            Error = error;
            RolledValue = 0; // P8A: a struct's auto-properties are all set here (CS0843)
            NoLegalDirection = false;
        }

        public bool Succeeded { get; }
        public long Revision { get; }
        /// <summary>The direction the d4 maps to (also on DirectionBlocked: the one that was blocked).</summary>
        public TrapFloorBlindMovementDirection Direction { get; }
        public TrapFloorBlindDirectionRollError Error { get; }
        /// <summary>P8A: the d4 value read.</summary>
        public int RolledValue { get; private set; }
        /// <summary>P8A: accepted, but no direction has a legal step (the player is stuck this turn).</summary>
        public bool NoLegalDirection { get; private set; }

        internal static TrapFloorBlindDirectionRollResult Blocked(TrapFloorBlindMovementDirection mapped, int value) =>
            new TrapFloorBlindDirectionRollResult(false, -1, mapped, TrapFloorBlindDirectionRollError.DirectionBlocked) { RolledValue = value };

        internal TrapFloorBlindDirectionRollResult With(int value, bool noLegalDirection)
        {
            TrapFloorBlindDirectionRollResult copy = this;
            copy.RolledValue = value;
            copy.NoLegalDirection = noLegalDirection;
            return copy;
        }

        internal static TrapFloorBlindDirectionRollResult Accepted(
            long revision,
            TrapFloorBlindMovementDirection direction) =>
            new TrapFloorBlindDirectionRollResult(true, revision, direction, TrapFloorBlindDirectionRollError.None);

        internal static TrapFloorBlindDirectionRollResult Failure(
            TrapFloorBlindDirectionRollError error) =>
            new TrapFloorBlindDirectionRollResult(false, -1, default, error);
    }

    /// <summary>Trap Floor-owned interpretation of accepted generic Console insertions.</summary>
    public sealed partial class TrapFloorAbilityResolutionService
    {
        public const string CheckEffectMetadata = "trap-floor-ability-check";
        public const string DodgeEffectMetadata = "trap-floor-ability-dodge";
        public const string ShieldEffectMetadata = "trap-floor-ability-shield";
        public const string RushEffectMetadata = "trap-floor-ability-rush";
        public const string DisarmEffectMetadata = "trap-floor-ability-disarm";
        public const string JumpEffectMetadata = "trap-floor-ability-jump";
        public const string SafeSearchEffectMetadata = "trap-floor-ability-safe-search";
        public const string InsuranceEffectMetadata = "trap-floor-ability-insurance";
        public const string LassoEffectMetadata = "trap-floor-ability-lasso";
        // Friends (owner, 2026-12-20): played from the Console like an Ability (the card asset's effect metadata).
        public const string MysteryBoxEffectMetadata = "trap-floor-friend-mystery-box";
        public const string CallAFriendEffectMetadata = "trap-floor-friend-call-a-friend";
        public const string BargainEffectMetadata = "trap-floor-friend-bargain";
        public const string BuddyBootsEffectMetadata = "trap-floor-friend-buddy-boots";

        /// <summary>A Friend played from the Console (Overcharged works when it is flipped, so it is not one).</summary>
        public static bool IsFriendEffect(TrapFloorAbilityEffect effect) =>
            effect == TrapFloorAbilityEffect.MysteryBox
            || effect == TrapFloorAbilityEffect.CallAFriend
            || effect == TrapFloorAbilityEffect.Bargain
            || effect == TrapFloorAbilityEffect.BuddyBoots;

        private readonly TrapFloorAbilityResolutionState state;
        private readonly TrapFloorTurnState turnState;
        private readonly TrapFloorActivityFeedState activityFeed;
        private readonly TrapFloorTemplateDefinition template;
        private readonly TrapFloorCollapseState collapseState;

        public TrapFloorAbilityResolutionService(
            TrapFloorAbilityResolutionState state,
            TrapFloorTurnState turnState,
            TrapFloorActivityFeedState activityFeed)
            : this(state, turnState, activityFeed, null, null)
        {
        }

        public TrapFloorAbilityResolutionService(
            TrapFloorAbilityResolutionState state,
            TrapFloorTurnState turnState,
            TrapFloorActivityFeedState activityFeed,
            TrapFloorTemplateDefinition template,
            TrapFloorCollapseState collapseState)
        {
            this.state = state ?? throw new ArgumentNullException(nameof(state));
            this.turnState = turnState ?? throw new ArgumentNullException(nameof(turnState));
            this.activityFeed = activityFeed ?? throw new ArgumentNullException(nameof(activityFeed));
            this.template = template;
            this.collapseState = collapseState;
            if ((template == null) != (collapseState == null))
                throw new ArgumentException("Movement assistance requires both Template and Collapse state.");
            if (state.MatchId != turnState.MatchId || state.MatchId != activityFeed.MatchId)
                throw new ArgumentException("Trap Floor Ability services must belong to one Match.");
            if (collapseState != null && collapseState.MatchId != state.MatchId)
                throw new ArgumentException("Trap Floor movement state must belong to the same Match.");
        }

        public TrapFloorAbilityActivationResult Activate(
            MatchState matchState,
            ConsoleCardInserted insertion,
            CardDefinitionData cardDefinition) =>
            Activate(matchState, insertion, cardDefinition, null);

        /// <param name="choice">Step 5: the tiles the player picked (Arm and Disarm, Safe Search); null for the others.</param>
        public TrapFloorAbilityActivationResult Activate(
            MatchState matchState,
            ConsoleCardInserted insertion,
            CardDefinitionData cardDefinition,
            TrapFloorAbilityChoice choice)
        {
            if (matchState == null) throw new ArgumentNullException(nameof(matchState));
            if (insertion == null) throw new ArgumentNullException(nameof(insertion));
            if (cardDefinition == null) throw new ArgumentNullException(nameof(cardDefinition));

            TrapFloorAbilityEffect effect = ResolveEffect(cardDefinition.EffectMetadata);
            if (effect == TrapFloorAbilityEffect.Insurance)
                return TrapFloorAbilityActivationResult.Failure(TrapFloorAbilityActivationError.UsedOnlyWhenFalling, effect);
            if (effect != TrapFloorAbilityEffect.Disarm
                && effect != TrapFloorAbilityEffect.Jump
                && effect != TrapFloorAbilityEffect.SafeSearch
                && effect != TrapFloorAbilityEffect.Lasso
                && effect != TrapFloorAbilityEffect.Shield
                && effect != TrapFloorAbilityEffect.Dodge
                && effect != TrapFloorAbilityEffect.Rush
                && effect != TrapFloorAbilityEffect.Check
                && !IsFriendEffect(effect))
                return TrapFloorAbilityActivationResult.Failure(
                    TrapFloorAbilityActivationError.UnsupportedAbility,
                    effect);
            if (!ObjectDefinitionId.TryParse(
                    cardDefinition.StableId,
                    out ObjectDefinitionId authoredDefinitionId)
                || matchState.Id != state.MatchId
                || insertion.Context.MatchId != matchState.Id
                || insertion.AcceptedRevision != matchState.Revision
                || !matchState.Cards.TryGetValue(insertion.CardInstanceId, out CardInstanceState card)
                || !matchState.Containers.TryGetValue(
                    insertion.SlotContainerId,
                    out ContainerState slot)
                || !slot.Contains(insertion.CardInstanceId)
                || card.BaseState.DefinitionId != insertion.CardDefinitionId
                || insertion.CardDefinitionId != authoredDefinitionId)
                return TrapFloorAbilityActivationResult.Failure(
                    TrapFloorAbilityActivationError.CardIdentityMismatch,
                    effect);
            // Step 5: Lasso is used by a teammate while the turn player's Trap waits.
            if (effect == TrapFloorAbilityEffect.Lasso) return ActivateLasso(matchState, insertion);
            if (turnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || turnState.IsCurrentFloorFailed
                || insertion.ActorPlayerId != turnState.ActivePlayerId
                || ((effect == TrapFloorAbilityEffect.Dodge
                        || effect == TrapFloorAbilityEffect.Rush)
                    && insertion.ConsoleOwnerPlayerId != turnState.ActivePlayerId))
                return TrapFloorAbilityActivationResult.Failure(
                    TrapFloorAbilityActivationError.ActorIsNotActivePlayer,
                    effect);
            if (state.HasAbilityActivatedThisTurn(
                    insertion.CardInstanceId,
                    turnState.ActivePlayerId,
                    turnState.CurrentRound))
                return TrapFloorAbilityActivationResult.Failure(
                    TrapFloorAbilityActivationError.AbilityAlreadyUsed,
                    effect);
            // Step 5: the Abilities that act on picked tiles or jump.
            if (effect == TrapFloorAbilityEffect.Disarm
                || effect == TrapFloorAbilityEffect.SafeSearch
                || effect == TrapFloorAbilityEffect.Jump)
                return ActivateOnFloor(matchState, insertion, effect, choice);
            if (IsFriendEffect(effect)) return ActivateFriend(matchState, insertion, effect, choice); // owner, 2026-12-20

            bool rush = effect == TrapFloorAbilityEffect.Rush;
            TrapFloorTrapResolutionRecord trap = null;
            // SHIELD-ALL (owner, 2026-11-26): Shield (like Check and Dodge) answers ANY waiting trap, the Fall Trap included.
            if (!rush
                && !state.TryGetLatestPendingTrap(
                    turnState.ActivePlayerId,
                    false,
                    out trap))
            {
                return TrapFloorAbilityActivationResult.Failure(
                    TrapFloorAbilityActivationError.NoUnresolvedTrap,
                    effect);
            }

            TrapFloorDodgeAssistanceState dodgeAssistance = null;
            if (effect == TrapFloorAbilityEffect.Dodge
                && !TryCreateDodgeAssistance(matchState, turnState.ActivePlayerId, out dodgeAssistance))
            {
                return TrapFloorAbilityActivationResult.Failure(
                    TrapFloorAbilityActivationError.PawnFloorUnavailable,
                    effect);
            }
            if (dodgeAssistance != null && dodgeAssistance.TargetFloorCardIds.Count == 0)
            {
                return TrapFloorAbilityActivationResult.Failure(
                    TrapFloorAbilityActivationError.NoValidDodgeDestination,
                    effect);
            }

            TrapFloorRushAssistanceState rushAssistance = null;
            if (rush
                && !TryCreateRushAssistance(matchState, turnState.ActivePlayerId, out rushAssistance))
            {
                return TrapFloorAbilityActivationResult.Failure(
                    TrapFloorAbilityActivationError.PawnFloorUnavailable,
                    effect);
            }
            if (rushAssistance != null && rushAssistance.TargetFloorCardIds.Count == 0)
            {
                return TrapFloorAbilityActivationResult.Failure(
                    TrapFloorAbilityActivationError.NoValidRushDestination,
                    effect);
            }

            if (!rush)
            {
                TrapFloorTrapResolutionDisposition disposition;
                switch (effect)
                {
                    case TrapFloorAbilityEffect.Check:
                        disposition = TrapFloorTrapResolutionDisposition.Neutralized;
                        break;
                    case TrapFloorAbilityEffect.Dodge:
                        disposition = TrapFloorTrapResolutionDisposition.Dodged;
                        break;
                    case TrapFloorAbilityEffect.Shield:
                        disposition = TrapFloorTrapResolutionDisposition.Shielded;
                        break;
                    default:
                        disposition = TrapFloorTrapResolutionDisposition.Disarmed;
                        break;
                }
                trap.SetDisposition(disposition);
            }
            state.RecordAbilityActivation(
                insertion.CardInstanceId,
                turnState.ActivePlayerId,
                turnState.CurrentRound);
            if (dodgeAssistance != null)
            {
                state.BeginDodgeAssistance(dodgeAssistance);
            }
            else if (rushAssistance != null)
            {
                state.BeginRushAssistance(rushAssistance);
            }

            if (rush)
            {
                activityFeed.RecordRushActivated(
                    insertion.AcceptedRevision,
                    insertion.ActorPlayerId);
            }
            else
            {
                activityFeed.RecordAbilityUsed(
                    insertion.AcceptedRevision,
                    insertion.ActorPlayerId,
                    trap,
                    AbilityActivityKind(effect));
            }
            return TrapFloorAbilityActivationResult.Accepted(effect, trap);
        }

        private static TrapFloorActivityKind AbilityActivityKind(TrapFloorAbilityEffect effect)
        {
            switch (effect)
            {
                case TrapFloorAbilityEffect.Check:
                    return TrapFloorActivityKind.UsedCheck;
                case TrapFloorAbilityEffect.Dodge:
                    return TrapFloorActivityKind.UsedDodge;
                case TrapFloorAbilityEffect.Shield:
                    return TrapFloorActivityKind.UsedShield;
                default:
                    return TrapFloorActivityKind.UsedDisarm;
            }
        }

        public bool ClearMovementAssistance() => state.ClearMovementAssistance();

        /// <summary>P8A batch 4: the pawn reached the tile a Spring/Crane sent it to (empty: any owed move of theirs).</summary>
        public bool CompleteOwedMove(PlayerId player, TabletopObjectId landedFloorCardId) => state.CompleteOwedMove(player, landedFloorCardId);

        /// <summary>P8A batch 4 (RM-1): Reminders override at End Turn: the player's open occurrences are skipped.</summary>
        public int SkipUnresolved(PlayerId player) => state.SkipUnresolved(player);

        /// <summary>
        /// Where a Pawn really is on the table. Presentation supplies it (a dragged physical Pawn lives in its
        /// physical state, not its placed pose); without it the placed pose is used.
        /// </summary>
        public Func<PawnState, TableCoordinate> PawnPositionResolver { get; set; }

        private TableCoordinate PawnPosition(PawnState pawn) =>
            PawnPositionResolver != null ? PawnPositionResolver(pawn) : pawn.BaseState.Pose.Position;

        public bool ClearMovementAssistanceIfPawnMoved(MatchState matchState)
        {
            TabletopObjectId pawnId;
            TableCoordinate pawnStartPosition;
            if (state.ActiveDodgeAssistance != null)
            {
                pawnId = state.ActiveDodgeAssistance.PawnId;
                pawnStartPosition = state.ActiveDodgeAssistance.PawnStartPosition;
            }
            else if (state.ActiveRushAssistance != null)
            {
                pawnId = state.ActiveRushAssistance.PawnId;
                pawnStartPosition = state.ActiveRushAssistance.PawnStartPosition;
            }
            else
            {
                return false;
            }

            if (matchState == null
                || matchState.Id != state.MatchId
                || !matchState.Pawns.TryGetValue(pawnId, out PawnState pawn)
                || PawnPosition(pawn) == pawnStartPosition)
            {
                return false;
            }

            return state.ClearMovementAssistance();
        }

        private bool TryCreateDodgeAssistance(
            MatchState matchState,
            PlayerId playerId,
            out TrapFloorDodgeAssistanceState assistance)
        {
            assistance = null;
            if (template == null || collapseState == null) return false;

            TrapFloorPlayerSetupDefinition player = null;
            for (int i = 0; i < template.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition candidate = template.Players[i];
                if (matchState.GetSeat(candidate.SeatId).OccupantPlayerId == playerId)
                {
                    player = candidate;
                    break;
                }
            }

            if (player == null
                || !matchState.Pawns.TryGetValue(player.PawnId, out PawnState pawn)
                || !TryGetPawnFloorCoordinate(matchState, pawn, out TrapFloorCoordinate origin))
            {
                return false;
            }

            List<TabletopObjectId> targets = new List<TabletopObjectId>(4);
            AddDodgeTarget(origin.X, origin.Y + 1, targets);
            if (origin.Y > TrapFloorCoordinate.MinimumAxisValue)
                AddDodgeTarget(origin.X, origin.Y - 1, targets);
            if (origin.X > TrapFloorCoordinate.MinimumAxisValue)
                AddDodgeTarget(origin.X - 1, origin.Y, targets);
            AddDodgeTarget(origin.X + 1, origin.Y, targets);
            assistance = new TrapFloorDodgeAssistanceState(
                playerId,
                player.PawnId,
                PawnPosition(pawn),
                origin,
                targets);
            return true;
        }

        private bool TryCreateRushAssistance(
            MatchState matchState,
            PlayerId playerId,
            out TrapFloorRushAssistanceState assistance)
        {
            assistance = null;
            if (template == null || collapseState == null) return false;

            TrapFloorPlayerSetupDefinition player = null;
            for (int i = 0; i < template.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition candidate = template.Players[i];
                if (matchState.GetSeat(candidate.SeatId).OccupantPlayerId == playerId)
                {
                    player = candidate;
                    break;
                }
            }

            if (player == null
                || !matchState.Pawns.TryGetValue(player.PawnId, out PawnState pawn)
                || !TryGetPawnFloorCoordinate(matchState, pawn, out TrapFloorCoordinate origin))
            {
                return false;
            }

            // Rules v1.151126 (owner, 2026-11-17): Run is exactly 3 tiles in a straight line, never over a hole.
            List<TabletopObjectId> targets = new List<TabletopObjectId>(4);
            TrapFloorAbilityRules.RunTargets(matchState, template, collapseState, origin, targets);
            assistance = new TrapFloorRushAssistanceState(
                playerId,
                player.PawnId,
                PawnPosition(pawn),
                origin,
                targets);
            return true;
        }

        private List<TabletopObjectId> FindRushTargets(
            MatchState matchState,
            TrapFloorCoordinate origin)
        {
            List<TabletopObjectId> targets = new List<TabletopObjectId>();
            HashSet<TabletopObjectId> uniqueTargets = new HashSet<TabletopObjectId>();
            Queue<RushPathNode> pending = new Queue<RushPathNode>();
            HashSet<RushPathNode> visited = new HashSet<RushPathNode>();
            RushPathNode start = new RushPathNode(origin.X, origin.Y, 0, 0);
            pending.Enqueue(start);
            visited.Add(start);

            while (pending.Count > 0)
            {
                RushPathNode current = pending.Dequeue();
                if (current.Steps == 3) continue;

                AddRushStep(matchState, origin, current, 0, 1, pending, visited, targets, uniqueTargets);
                AddRushStep(matchState, origin, current, 0, -1, pending, visited, targets, uniqueTargets);
                AddRushStep(matchState, origin, current, -1, 0, pending, visited, targets, uniqueTargets);
                AddRushStep(matchState, origin, current, 1, 0, pending, visited, targets, uniqueTargets);
            }

            return targets;
        }

        private void AddRushStep(
            MatchState matchState,
            TrapFloorCoordinate origin,
            RushPathNode current,
            int deltaX,
            int deltaY,
            Queue<RushPathNode> pending,
            ISet<RushPathNode> visited,
            ICollection<TabletopObjectId> targets,
            ISet<TabletopObjectId> uniqueTargets)
        {
            int x = current.X + deltaX;
            int y = current.Y + deltaY;
            if (x < TrapFloorCoordinate.MinimumAxisValue
                || y < TrapFloorCoordinate.MinimumAxisValue
                || x > template.GridColumns
                || y > template.GridRows)
            {
                return;
            }

            TrapFloorCoordinate coordinate = new TrapFloorCoordinate(x, y);
            bool usable = template.TryGetFloorCardId(coordinate, out TabletopObjectId floorCardId)
                && matchState.Cards.ContainsKey(floorCardId)
                && !collapseState.IsCollapsed(floorCardId);
            int crossedMissingFloors = current.CrossedMissingFloors + (usable ? 0 : 1);
            if (crossedMissingFloors > 1) return;

            RushPathNode next = new RushPathNode(
                x,
                y,
                current.Steps + 1,
                crossedMissingFloors);
            if (visited.Add(next)) pending.Enqueue(next);

            if (usable
                && coordinate != origin
                && uniqueTargets.Add(floorCardId))
            {
                targets.Add(floorCardId);
            }
        }

        private bool TryGetPawnFloorCoordinate(
            MatchState matchState,
            PawnState pawn,
            out TrapFloorCoordinate coordinate)
        {
            // The same tile lookup as everywhere else (by grid cell, so a lifted collapsed tile still counts).
            return template.TryGetFloorCoordinateAt(matchState, PawnPosition(pawn), out coordinate);
        }

        private void AddDodgeTarget(int x, int y, ICollection<TabletopObjectId> targets)
        {
            if (x < TrapFloorCoordinate.MinimumAxisValue
                || y < TrapFloorCoordinate.MinimumAxisValue)
            {
                return;
            }

            TrapFloorCoordinate coordinate = new TrapFloorCoordinate(x, y);
            if (template.TryGetFloorCardId(coordinate, out TabletopObjectId floorCardId)
                && !collapseState.IsCollapsed(floorCardId))
            {
                targets.Add(floorCardId);
            }
        }

        private readonly struct RushPathNode : IEquatable<RushPathNode>
        {
            public RushPathNode(int x, int y, int steps, int crossedMissingFloors)
            {
                X = x;
                Y = y;
                Steps = steps;
                CrossedMissingFloors = crossedMissingFloors;
            }

            public int X { get; }
            public int Y { get; }
            public int Steps { get; }
            public int CrossedMissingFloors { get; }

            public bool Equals(RushPathNode other) =>
                X == other.X
                && Y == other.Y
                && Steps == other.Steps
                && CrossedMissingFloors == other.CrossedMissingFloors;

            public override bool Equals(object obj) =>
                obj is RushPathNode other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hashCode = X;
                    hashCode = (hashCode * 397) ^ Y;
                    hashCode = (hashCode * 397) ^ Steps;
                    hashCode = (hashCode * 397) ^ CrossedMissingFloors;
                    return hashCode;
                }
            }
        }

        /// <summary>
        /// MODE-2 (owner, 2026-10-22, Survival): a face-up Trap tile stepped on again triggers again for that player
        /// (a new waiting Trap; Resolve Trap or End Turn applies it). False when the tile is not a face-up Trap or one
        /// is already waiting there. Amends the move's Undo step.
        /// </summary>
        public bool RetriggerRevealedTrap(
            MatchState matchState,
            CommandContext context,
            TabletopObjectId floorCardId,
            PlayerId affectedPlayerId)
        {
            if (matchState == null
                || template == null
                || matchState.Id != state.MatchId
                || affectedPlayerId.IsEmpty
                || !template.TryGetFloorCardState(matchState, floorCardId, out TrapFloorFloorCardState floorCard)
                || !floorCard.IsRevealed
                || floorCard.Content.Category != TrapFloorFloorContentCategory.Trap
                || state.IsDisarmed(floorCardId) // step 5: a disarmed Trap never triggers
                || (state.TryGetTrap(floorCardId, out TrapFloorTrapResolutionRecord latest) && latest.IsPending)
                || matchState.Revision == long.MaxValue)
            {
                return false;
            }

            long revision = checked(matchState.Revision + 1L);
            state.RecordRetriggeredTrap(revision, affectedPlayerId, floorCard);
            matchState.AdvanceRevision(
                context.Id,
                affectedPlayerId,
                AuthoritativeActionKind.TrapFloorReveal,
                AuthoritativeActionRecordMode.None);
            return true;
        }

        public TrapFloorTurnAdvanceResult ResolveSupportedTrap(
            MatchState matchState,
            CommandContext context,
            TabletopObjectId floorCardId,
            TrapFloorTurnService turnService)
        {
            if (matchState == null) throw new ArgumentNullException(nameof(matchState));
            if (turnService == null) throw new ArgumentNullException(nameof(turnService));
            if (!state.TryGetTrap(floorCardId, out TrapFloorTrapResolutionRecord trap)
                || !trap.IsPending
                || trap.AffectedPlayerId != turnState.ActivePlayerId
                || !trap.Content.HasSupportedAssistedTrapEffect)
                return TrapFloorTurnAdvanceResult.Failure(
                    TrapFloorTurnAdvanceError.ActorIsNotActivePlayer);

            if (trap.Content.TrapEffect == TrapFloorTrapEffectCategory.EliminateForCurrentRound)
            {
                // Owner, 2026-12-23: a Fall Trap makes the tile collapse under the player, so Insurance saves them from it
                // too: the Trap is stopped, the player stays on the tile and the Insurance is spent.
                TabletopObjectId saver = FallSaver != null ? FallSaver(trap.AffectedPlayerId) : TabletopObjectId.Empty;
                if (!saver.IsEmpty)
                {
                    trap.SetDisposition(TrapFloorTrapResolutionDisposition.Shielded);
                    state.RecordAbilityActivation(saver, trap.AffectedPlayerId, turnState.CurrentRound);
                    state.MarkSpentSaveCard(saver);
                    long savedRevision = matchState.AdvanceRevision(
                        context.Id,
                        context.RequestedByPlayerId,
                        AuthoritativeActionKind.Unspecified);
                    activityFeed.RecordAbilityActivity(savedRevision, trap.AffectedPlayerId, TrapFloorActivityKind.SavedFromFall);
                    return TrapFloorTurnAdvanceResult.Accepted(savedRevision, 0);
                }

                trap.SetDisposition(TrapFloorTrapResolutionDisposition.Resolved);
                TrapFloorTurnAdvanceResult elimination = turnService.MarkPlayerEliminatedForCurrentRound(
                    matchState,
                    context,
                    trap.AffectedPlayerId,
                    trap);
                if (!elimination.Succeeded)
                    trap.SetDisposition(TrapFloorTrapResolutionDisposition.Pending);
                return elimination;
            }

            bool isBlind = trap.Content.TrapEffect == TrapFloorTrapEffectCategory.BlindNextRound
                && trap.Content.BlindDirectionMapping != null;
            bool isSlow = trap.Content.TrapEffect == TrapFloorTrapEffectCategory.SlowNextRound
                && trap.Content.MovementModifier.HasValue;
            bool isSticky = trap.Content.TrapEffect == TrapFloorTrapEffectCategory.StickyNextRound
                && trap.Content.MovementAllowed.HasValue;
            if ((!isBlind && !isSlow && !isSticky)
                || matchState.Id != state.MatchId
                || context.MatchId != matchState.Id)
                return TrapFloorTurnAdvanceResult.Failure(TrapFloorTurnAdvanceError.MatchMismatch);
            if (context.ExpectedRevision.HasValue && context.ExpectedRevision.Value != matchState.Revision)
                return TrapFloorTurnAdvanceResult.Failure(TrapFloorTurnAdvanceError.RevisionConflict);
            if (turnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || turnState.IsCurrentFloorFailed
                || context.RequestedByPlayerId != turnState.ActivePlayerId)
                return TrapFloorTurnAdvanceResult.Failure(TrapFloorTurnAdvanceError.ActorIsNotActivePlayer);

            int appliesInRound = checked(turnState.CurrentRound + 1);
            trap.SetDisposition(TrapFloorTrapResolutionDisposition.Resolved);
            long acceptedRevision = checked(matchState.Revision + 1L);
            if (isBlind)
            {
                state.ScheduleBlind(
                    trap.AffectedPlayerId,
                    appliesInRound,
                    trap.Content.BlindDirectionMapping);
                activityFeed.RecordBlindApplied(
                    acceptedRevision,
                    trap.AffectedPlayerId,
                    trap);
            }
            else if (isSlow)
            {
                state.ScheduleSlow(
                    trap.AffectedPlayerId,
                    appliesInRound,
                    trap.Content.MovementModifier.Value,
                    trap.FloorCardId);
                activityFeed.RecordSlowApplied(
                    acceptedRevision,
                    trap.AffectedPlayerId,
                    trap);
            }
            else
            {
                state.ScheduleSticky(
                    trap.AffectedPlayerId,
                    appliesInRound,
                    trap.Content.MovementAllowed.Value,
                    trap.FloorCardId);
                activityFeed.RecordStickyApplied(
                    acceptedRevision,
                    trap.AffectedPlayerId,
                    trap);
            }
            long revision = matchState.AdvanceRevision(
                context.Id,
                context.RequestedByPlayerId,
                AuthoritativeActionKind.Unspecified);
            return TrapFloorTurnAdvanceResult.Accepted(revision, 0);
        }

        /// <summary>
        /// Resolves a pending Spring or Crane Trap (doc 18 §15.5, G2b). Spring launches one tile in its arrow's
        /// board direction; Crane reads the two Floorfall dice (first = column, second = row). Off the grid or
        /// onto a hole eliminates the player for this Floor. Otherwise the target tile is highlighted (movement
        /// assistance) and the player moves the Pawn there by hand; a face-down target then flips on landing.
        /// </summary>
        public TrapFloorLaunchResult ResolveLaunchTrap(
            MatchState matchState,
            CommandContext context,
            TabletopObjectId floorCardId,
            TrapFloorTurnService turnService)
        {
            if (matchState == null) throw new ArgumentNullException(nameof(matchState));
            if (turnService == null) throw new ArgumentNullException(nameof(turnService));
            if (!state.TryGetTrap(floorCardId, out TrapFloorTrapResolutionRecord trap)
                || !trap.IsPending
                || !trap.Content.IsLaunchTrap)
                return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.NotAPendingLaunchTrap);
            if (template == null
                || collapseState == null
                || matchState.Id != state.MatchId
                || context.MatchId != matchState.Id)
                return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.Unavailable);
            if (context.ExpectedRevision.HasValue && context.ExpectedRevision.Value != matchState.Revision)
                return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.RevisionConflict);
            if (turnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || turnState.IsCurrentFloorFailed
                || trap.AffectedPlayerId != turnState.ActivePlayerId
                || context.RequestedByPlayerId != turnState.ActivePlayerId)
                return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.ActorIsNotActivePlayer);
            if (!template.TryGetFloorCardState(matchState, floorCardId, out TrapFloorFloorCardState trapTile))
                return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.Unavailable);

            int x;
            int y;
            if (trap.Content.TrapEffect == TrapFloorTrapEffectCategory.SpringLaunch)
            {
                x = trapTile.Coordinate.X;
                y = trapTile.Coordinate.Y;
                switch (trap.Content.LaunchDirection)
                {
                    case TrapFloorBlindMovementDirection.Up: y += 1; break;
                    case TrapFloorBlindMovementDirection.Down: y -= 1; break;
                    case TrapFloorBlindMovementDirection.Left: x -= 1; break;
                    case TrapFloorBlindMovementDirection.Right: x += 1; break;
                    default: return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.Unavailable);
                }
            }
            else
            {
                if (!matchState.Dice.TryGetValue(template.FloorfallXAxisDieId, out DieState columnDie)
                    || !matchState.Dice.TryGetValue(template.FloorfallYAxisDieId, out DieState rowDie))
                    return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.Unavailable);
                if (!IsSettled(columnDie) || !IsSettled(rowDie))
                    return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.DiceNotSettled);
                x = columnDie.CurrentValue;
                y = rowDie.CurrentValue;
                // FLOORS-1 (owner, 2026-10-21): on a smaller floor a die beyond the grid is rolled again.
                if (x > template.GridColumns || y > template.GridRows)
                    return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.DieBeyondGrid);
            }

            bool onGrid = x >= TrapFloorCoordinate.MinimumAxisValue
                && y >= TrapFloorCoordinate.MinimumAxisValue
                && x <= template.GridColumns
                && y <= template.GridRows;
            TabletopObjectId targetFloorCardId = TabletopObjectId.Empty;
            bool usable = onGrid
                && template.TryGetFloorCardId(new TrapFloorCoordinate(x, y), out targetFloorCardId)
                && matchState.Cards.ContainsKey(targetFloorCardId)
                && !collapseState.IsCollapsed(targetFloorCardId);
            if (!usable)
            {
                // Step 5 (owner, 2026-11-17): Insurance keeps a player dropped onto a hole (a collapsed tile, not off the
                // floor) from falling; the pawn stays where it is.
                bool ontoHole = onGrid && !targetFloorCardId.IsEmpty && collapseState.IsCollapsed(targetFloorCardId);
                TabletopObjectId saver = ontoHole && FallSaver != null ? FallSaver(trap.AffectedPlayerId) : TabletopObjectId.Empty;
                if (!saver.IsEmpty)
                    return SaveFromLaunch(matchState, context, trap, trapTile, saver);
                trap.SetDisposition(TrapFloorTrapResolutionDisposition.Resolved);
                TrapFloorTurnAdvanceResult elimination = turnService.MarkPlayerEliminatedForCurrentRound(
                    matchState,
                    context,
                    trap.AffectedPlayerId,
                    trap);
                if (!elimination.Succeeded)
                {
                    trap.SetDisposition(TrapFloorTrapResolutionDisposition.Pending);
                    return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.EliminationRejected);
                }

                return TrapFloorLaunchResult.Eliminated(elimination.Revision, x, y, onGrid);
            }

            TrapFloorPlayerSetupDefinition player = null;
            for (int i = 0; i < template.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition candidate = template.Players[i];
                if (matchState.GetSeat(candidate.SeatId).OccupantPlayerId == trap.AffectedPlayerId)
                {
                    player = candidate;
                    break;
                }
            }

            if (player == null || !matchState.Pawns.TryGetValue(player.PawnId, out PawnState pawn))
                return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.Unavailable);

            if (targetFloorCardId == floorCardId)
            {
                // The Crane's dice point at the Crane's own tile: the pawn is already there, nothing is owed.
                trap.SetDisposition(TrapFloorTrapResolutionDisposition.Resolved);
                long stayed = matchState.AdvanceRevision(
                    context.Id,
                    context.RequestedByPlayerId,
                    AuthoritativeActionKind.Unspecified);
                return TrapFloorLaunchResult.MoveTo(stayed, targetFloorCardId, new TrapFloorCoordinate(x, y));
            }

            // P8A batch 4 (CR-4): the Trap is not done until the pawn has moved; the owed move is rules state.
            trap.SetMoveOwed(targetFloorCardId);
            // The single-target movement assistance highlights where the Pawn must go; it clears once the
            // Pawn moves, and the landing flip handles a face-down target (chains end: each card flips once).
            state.BeginDodgeAssistance(new TrapFloorDodgeAssistanceState(
                trap.AffectedPlayerId,
                player.PawnId,
                PawnPosition(pawn),
                trapTile.Coordinate,
                new[] { targetFloorCardId }));
            long revision = matchState.AdvanceRevision(
                context.Id,
                context.RequestedByPlayerId,
                AuthoritativeActionKind.Unspecified);
            return TrapFloorLaunchResult.MoveTo(revision, targetFloorCardId, new TrapFloorCoordinate(x, y));
        }

        private static bool IsSettled(DieState die) =>
            die.BaseState.PhysicalState == null
            || die.BaseState.PhysicalState.Mode == PhysicalObjectMode.Sleeping;

        public TrapFloorBlindDirectionRollResult ResolveBlindDirection(
            MatchState matchState,
            CommandContext context,
            TabletopObjectId dieId) => ResolveBlindDirection(matchState, context, dieId, null);

        /// <summary>
        /// P8A (owner, 2026-11-13): with <paramref name="hasLegalStep"/> (the table's floor: is there a step that way from
        /// the pawn?), a d4 mapped to a blocked direction is refused as DirectionBlocked (nothing changes: roll again)
        /// while another direction has a step; with none, the roll stands and the result says NoLegalDirection.
        /// </summary>
        public TrapFloorBlindDirectionRollResult ResolveBlindDirection(
            MatchState matchState,
            CommandContext context,
            TabletopObjectId dieId,
            Func<TrapFloorBlindMovementDirection, bool> hasLegalStep)
        {
            if (matchState == null
                || matchState.Id != state.MatchId
                || context.MatchId != matchState.Id)
                return TrapFloorBlindDirectionRollResult.Failure(TrapFloorBlindDirectionRollError.MatchMismatch);
            if (context.ExpectedRevision.HasValue && context.ExpectedRevision.Value != matchState.Revision)
                return TrapFloorBlindDirectionRollResult.Failure(TrapFloorBlindDirectionRollError.RevisionConflict);
            if (turnState.IsCurrentFloorFailed
                || turnState.Phase != TrapFloorTurnPhase.PlayerTurn
                || context.RequestedByPlayerId != turnState.ActivePlayerId)
                return TrapFloorBlindDirectionRollResult.Failure(TrapFloorBlindDirectionRollError.ActorIsNotActivePlayer);
            if (!state.TryGetBlindStatus(
                    turnState.ActivePlayerId,
                    turnState.CurrentRound,
                    out TrapFloorBlindStatusState blindStatus))
                return TrapFloorBlindDirectionRollResult.Failure(TrapFloorBlindDirectionRollError.NoActiveBlindStatus);
            if (blindStatus.IsDirectionResolved)
                return TrapFloorBlindDirectionRollResult.Failure(TrapFloorBlindDirectionRollError.DirectionAlreadyResolved);
            if (!matchState.Dice.TryGetValue(dieId, out DieState die))
                return TrapFloorBlindDirectionRollResult.Failure(TrapFloorBlindDirectionRollError.DieUnavailable);
            if (die.SideCount != 4)
                return TrapFloorBlindDirectionRollResult.Failure(TrapFloorBlindDirectionRollError.DieMustBeD4);
            if (die.BaseState.PhysicalState == null
                || die.BaseState.PhysicalState.Mode != PhysicalObjectMode.Sleeping)
                return TrapFloorBlindDirectionRollResult.Failure(TrapFloorBlindDirectionRollError.DieNotSettled);

            bool noLegalDirection = false;
            if (hasLegalStep != null)
            {
                TrapFloorBlindMovementDirection mapped = blindStatus.DirectionMapping.Resolve(die.CurrentValue);
                if (!hasLegalStep(mapped))
                {
                    bool another = false;
                    for (int i = 0; i < TrapFloorBlindRules.AllDirections.Length && !another; i++)
                        another = hasLegalStep(TrapFloorBlindRules.AllDirections[i]);
                    if (another) return TrapFloorBlindDirectionRollResult.Blocked(mapped, die.CurrentValue);
                    noLegalDirection = true; // no step anywhere: the roll stands, the player is stuck this turn
                }
            }

            TrapFloorBlindMovementDirection direction = state.ResolveBlindDirection(
                turnState.ActivePlayerId,
                turnState.CurrentRound,
                dieId,
                die.CurrentValue);
            long acceptedRevision = checked(matchState.Revision + 1L);
            activityFeed.RecordBlindDirectionRolled(
                acceptedRevision,
                turnState.ActivePlayerId,
                dieId,
                die.CurrentValue);
            long revision = matchState.AdvanceRevision(
                context.Id,
                context.RequestedByPlayerId,
                AuthoritativeActionKind.PhysicalObjectSettled);
            return TrapFloorBlindDirectionRollResult.Accepted(revision, direction).With(die.CurrentValue, noLegalDirection);
        }

        public static TrapFloorAbilityEffect ResolveEffect(string effectMetadata)
        {
            if (string.Equals(effectMetadata, CheckEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.Check;
            if (string.Equals(effectMetadata, DodgeEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.Dodge;
            if (string.Equals(effectMetadata, ShieldEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.Shield;
            if (string.Equals(effectMetadata, RushEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.Rush;
            if (string.Equals(effectMetadata, DisarmEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.Disarm;
            if (string.Equals(effectMetadata, JumpEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.Jump;
            if (string.Equals(effectMetadata, SafeSearchEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.SafeSearch;
            if (string.Equals(effectMetadata, InsuranceEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.Insurance;
            if (string.Equals(effectMetadata, LassoEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.Lasso;
            if (string.Equals(effectMetadata, MysteryBoxEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.MysteryBox;
            if (string.Equals(effectMetadata, CallAFriendEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.CallAFriend;
            if (string.Equals(effectMetadata, BargainEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.Bargain;
            if (string.Equals(effectMetadata, BuddyBootsEffectMetadata, StringComparison.OrdinalIgnoreCase))
                return TrapFloorAbilityEffect.BuddyBoots;
            return TrapFloorAbilityEffect.None;
        }
    }
}
