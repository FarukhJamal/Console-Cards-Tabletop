using System;
using System.Collections.Generic;
using ConsoleCards.Application.Commands;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;

namespace ConsoleCards.Games.TrapFloor
{
    // R2/R3 (doc 78, "rule chains on the host"): what a rule chain waits for is rules state, not a field of the screen
    // that started it. The rolls a chain asks for are kept on the records that already hold the waiting step:
    // - a Crane's roll on its TrapFloorTrapResolutionRecord (one occurrence: this tile, revealed at this revision);
    // - a Blind direction's d4 roll on its TrapFloorBlindStatusState (this player, this round);
    // - a collapse's roll on TrapFloorCollapseState (the one collapse in flight).
    // Each remembers the dice's physical revisions when the roll was asked, so "rolled since asked" is read from the
    // accepted table (the die lies still with a later accepted state) and is the same on every computer, after Undo,
    // a rejoin or a whole table. A Spring/Crane move still owed stays what it already was: the record's MoveOwed.
    // These change only inside the commands below (and the collapse's own commands), so every computer gets the same
    // change in the same order.

    /// <summary>Ask for the two floor dice to be rolled for a waiting Crane (sent by the turn player, or the host for them).</summary>
    public sealed class TrapFloorAskCraneRollCommand : ITabletopCommand
    {
        public TrapFloorAskCraneRollCommand(CommandContext context, TabletopObjectId floorCardId, bool withdraw = false)
        {
            Context = context;
            FloorCardId = floorCardId;
            Withdraw = withdraw;
        }

        public CommandContext Context { get; }
        public TabletopObjectId FloorCardId { get; }
        /// <summary>
        /// True: the roll kept for this Crane is used up (a launch with it was refused: a die beyond the floor). Nothing
        /// is asked and nothing is recorded any more; the next Apply asks for a new roll of both dice.
        /// </summary>
        public bool Withdraw { get; }
    }

    /// <summary>
    /// The roll asked for a waiting Crane has come to rest: its faces are recorded for that occurrence. Sent by the
    /// computer that holds the rules (offline: this one; online: the host), in the turn player's name; every table checks
    /// the dice for itself (both lie still, each with a state accepted after the ask).
    /// </summary>
    public sealed class TrapFloorRecordCraneRollCommand : ITabletopCommand
    {
        public TrapFloorRecordCraneRollCommand(CommandContext context, TabletopObjectId floorCardId)
        {
            Context = context;
            FloorCardId = floorCardId;
        }

        public CommandContext Context { get; }
        public TabletopObjectId FloorCardId { get; }
    }

    /// <summary>
    /// Ask the Blind turn player to roll a d4 for their direction. <see cref="BlockedValue"/>: the value just rolled that
    /// maps to a way the pawn cannot step (the roll is asked again), or 0 for the turn's first ask.
    /// </summary>
    public sealed class TrapFloorAskBlindRollCommand : ITabletopCommand
    {
        public TrapFloorAskBlindRollCommand(CommandContext context, TabletopObjectId dieId, int blockedValue = 0)
        {
            Context = context;
            DieId = dieId;
            BlockedValue = blockedValue;
        }

        public CommandContext Context { get; }
        public TabletopObjectId DieId { get; }
        public int BlockedValue { get; }
    }

    /// <summary>R2/R3: reading an asked roll from the accepted table. Pure, so it is unit tested.</summary>
    public static class TrapFloorPendingRollRules
    {
        /// <summary>
        /// True when the die lies still with a state accepted after <paramref name="askedRevision"/> (its physical
        /// revision when the roll was asked). A negative baseline asks for no new throw: the die only has to lie still.
        /// </summary>
        public static bool RolledSince(DieState die, long askedRevision)
        {
            if (die == null) return false;
            PhysicalObjectState physical = die.BaseState.PhysicalState;
            if (physical == null) return askedRevision < 0; // a die with no body cannot be thrown
            return physical.Mode == PhysicalObjectMode.Sleeping && die.BaseState.PhysicalRevision > askedRevision;
        }

        /// <summary>True while a roll is asked for this Crane occurrence in this round and no roll is recorded for it yet.</summary>
        public static bool IsCraneRollAwaited(TrapFloorTrapResolutionRecord record, int round) =>
            record != null && record.IsPending && record.IsRollAsked && !record.IsRollRecorded && record.RollRound == round;

        /// <summary>
        /// True when this Crane occurrence has a recorded roll of this round and both floor dice lie still showing the
        /// recorded faces (as the earlier gate: a die knocked without changing its face does not void the roll; dice
        /// that show other faces are another roll, which has to be asked for).
        /// </summary>
        public static bool IsCraneRollReady(TrapFloorTrapResolutionRecord record, int round, DieState xAxisDie, DieState yAxisDie)
        {
            if (record == null || !record.IsPending || !record.IsRollRecorded || record.RollRound != round) return false;
            return ShowsRecorded(xAxisDie, record.RollColumn) && ShowsRecorded(yAxisDie, record.RollRow);
        }

        private static bool ShowsRecorded(DieState die, int face) =>
            die != null
            && die.CurrentValue == face
            && (die.BaseState.PhysicalState == null || die.BaseState.PhysicalState.Mode == PhysicalObjectMode.Sleeping);

        /// <summary>True while a collapse waits and the roll asked for it lies on the table (both floor dice).</summary>
        public static bool IsCollapseRollMade(TrapFloorCollapseState collapse, DieState xAxisDie, DieState yAxisDie) =>
            collapse != null
            && collapse.IsCollapsePending
            && RolledSince(xAxisDie, collapse.PendingXAxisRevision)
            && RolledSince(yAxisDie, collapse.PendingYAxisRevision);

        /// <summary>
        /// BLINDUI (owner, 2026-12-21): who threw the roll a waiting collapse reads: the player of the column die's rest
        /// (every physics commit carries its own player), or of the row die's when only the row die was asked again.
        /// Empty when not known. Its Collapse popup shows on that player's computer, and that player may press Collapse.
        /// </summary>
        public static PlayerId CollapseRollThrower(TrapFloorCollapseState collapse, DieState xAxisDie, DieState yAxisDie)
        {
            if (collapse == null) return PlayerId.Empty;
            DieState die = collapse.PendingXAxisRevision < 0 && collapse.PendingYAxisRevision >= 0 ? yAxisDie : xAxisDie;
            PhysicalObjectState physical = die != null ? die.BaseState.PhysicalState : null;
            return physical != null ? physical.ControllingPlayerId : PlayerId.Empty;
        }

        /// <summary>True when the d4 asked for this Blind status lies still with a state accepted after the ask.</summary>
        public static bool IsBlindRollMade(TrapFloorBlindStatusState status, DieState die) =>
            status != null && !status.IsDirectionResolved && status.IsRollAsked && RolledSince(die, status.RollAskedRevision);
    }

    public sealed partial class TrapFloorAbilityResolutionState
    {
        /// <summary>
        /// R2/R3: what the rule chains still wait for in this state (waiting Traps, owed Spring/Crane moves and their
        /// targets, asked and recorded Crane rolls, asked Blind rolls) as one number, the same on every computer whose
        /// rules state agrees. Summed, so the order of the records does not matter; 0 when nothing waits.
        /// Only facts that do not depend on a revision go in (the tile, the player, the step, the target, asked or not,
        /// the recorded faces): two computers can apply the same commands at different revisions (a joined computer runs
        /// its own command before the host's order reaches it), so a reveal revision or a die's physical revision at
        /// the ask may differ on tables that agree.
        /// </summary>
        public ulong PendingStateHash()
        {
            unchecked
            {
                ulong sum = 0UL;
                for (int i = 0; i < trapRecords.Count; i++)
                {
                    TrapFloorTrapResolutionRecord record = trapRecords[i];
                    if (!record.IsPending && !record.IsMoveOwed) continue;
                    ulong one = PendingMix(PendingId(record.FloorCardId.Value), PendingId(record.AffectedPlayerId.Value));
                    one = PendingMix(one, (ulong)record.Disposition);
                    one = PendingMix(one, PendingId(record.LaunchTargetFloorCardId.Value));
                    if (record.IsRollAsked)
                    {
                        one = PendingMix(one, (ulong)record.RollRound + 1UL);
                        if (record.IsRollRecorded)
                            one = PendingMix(one, ((ulong)(uint)record.RollColumn << 8) | (uint)record.RollRow);
                    }

                    sum += one;
                }

                for (int i = 0; i < blindStatuses.Count; i++)
                {
                    TrapFloorBlindStatusState status = blindStatuses[i];
                    if (status.IsDirectionResolved || !status.IsRollAsked) continue;
                    ulong one = PendingMix(PendingId(status.PlayerId.Value), (ulong)status.AppliesInRound);
                    sum += PendingMix(one, PendingId(status.RollDieId.Value));
                }

                return sum;
            }
        }

        private static ulong PendingId(Guid id)
        {
            byte[] bytes = id.ToByteArray();
            return BitConverter.ToUInt64(bytes, 0) ^ (BitConverter.ToUInt64(bytes, 8) * 31UL);
        }

        private static ulong PendingMix(ulong hash, ulong value)
        {
            unchecked
            {
                hash ^= value + 0x9E3779B97F4A7C15UL + (hash << 6) + (hash >> 2);
                hash ^= hash >> 33;
                hash *= 0xFF51AFD7ED558CCDUL;
                return hash ^ (hash >> 33);
            }
        }
    }

    public sealed partial class TrapFloorEffectExecutor
    {
        // The waiting Crane on that tile of the requesting turn player, with the two floor dice of this table.
        private TrapFloorEffectError TryGetCraneAndDice(
            MatchState match,
            CommandContext context,
            TabletopObjectId floorCardId,
            out TrapFloorTrapResolutionRecord record,
            out DieState xAxisDie,
            out DieState yAxisDie)
        {
            record = null;
            xAxisDie = null;
            yAxisDie = null;
            if (!Ready || match == null || template == null || context.MatchId != match.Id) return TrapFloorEffectError.Unavailable;
            if (context.ExpectedRevision.HasValue && context.ExpectedRevision.Value != match.Revision) return TrapFloorEffectError.Rejected;
            if (!IsActive(context.RequestedByPlayerId)) return TrapFloorEffectError.NotTheActivePlayer;
            if (!abilityState.TryGetTrap(floorCardId, out record)
                || !record.IsPending
                || record.AffectedPlayerId != context.RequestedByPlayerId
                || record.Content.TrapEffect != TrapFloorTrapEffectCategory.CraneDrop)
                return TrapFloorEffectError.NotAllowedNow;
            return match.Dice.TryGetValue(template.FloorfallXAxisDieId, out xAxisDie)
                && match.Dice.TryGetValue(template.FloorfallYAxisDieId, out yAxisDie)
                    ? TrapFloorEffectError.None
                    : TrapFloorEffectError.Unavailable;
        }

        /// <summary>
        /// R2/R3: a roll is asked for this Crane occurrence; the floor dice as they lie now are its baseline (only a
        /// throw of both from now on counts). Asking again while that roll is still awaited is accepted and changes
        /// nothing but the revision (two computers may ask for the same roll at once: the turn player's popup and the
        /// host's End Turn; whichever comes second must not be refused on one table and run on another). A recorded
        /// roll is asked again from here. With Withdraw the roll is used up instead.
        /// </summary>
        public TrapFloorEffectResult AskCraneRoll(MatchState match, TrapFloorAskCraneRollCommand command)
        {
            if (command == null) return TrapFloorEffectResult.Failure(TrapFloorEffectError.Unavailable);
            TrapFloorEffectError error = TryGetCraneAndDice(
                match, command.Context, command.FloorCardId,
                out TrapFloorTrapResolutionRecord record, out DieState xAxisDie, out DieState yAxisDie);
            if (error != TrapFloorEffectError.None) return TrapFloorEffectResult.Failure(error);
            if (command.Withdraw) record.ClearRoll();
            else if (!TrapFloorPendingRollRules.IsCraneRollAwaited(record, turn.CurrentRound))
                record.AskRoll(turn.CurrentRound, xAxisDie.BaseState.PhysicalRevision, yAxisDie.BaseState.PhysicalRevision);
            return TrapFloorEffectResult.Accepted(match.AdvanceRevision(
                command.Context.Id,
                command.Context.RequestedByPlayerId,
                AuthoritativeActionKind.Unspecified,
                AuthoritativeActionRecordMode.None));
        }

        /// <summary>
        /// R2/R3: the roll asked for this Crane occurrence lies on this table (both floor dice still, each with a state
        /// accepted after the ask): its faces are recorded, once. Another roll for the same Crane has to be asked for.
        /// </summary>
        public TrapFloorEffectResult RecordCraneRoll(MatchState match, TrapFloorRecordCraneRollCommand command)
        {
            if (command == null) return TrapFloorEffectResult.Failure(TrapFloorEffectError.Unavailable);
            TrapFloorEffectError error = TryGetCraneAndDice(
                match, command.Context, command.FloorCardId,
                out TrapFloorTrapResolutionRecord record, out DieState xAxisDie, out DieState yAxisDie);
            if (error != TrapFloorEffectError.None) return TrapFloorEffectResult.Failure(error);
            if (!record.IsRollAsked || record.RollRound != turn.CurrentRound)
                return TrapFloorEffectResult.Failure(TrapFloorEffectError.NotAllowedNow);
            if (record.IsRollRecorded) return TrapFloorEffectResult.Failure(TrapFloorEffectError.AlreadyAsked);
            if (!TrapFloorPendingRollRules.RolledSince(xAxisDie, record.RollAskedXRevision)
                || !TrapFloorPendingRollRules.RolledSince(yAxisDie, record.RollAskedYRevision))
                return TrapFloorEffectResult.Failure(TrapFloorEffectError.DiceNotRolled);
            record.RecordRoll(
                xAxisDie.CurrentValue,
                yAxisDie.CurrentValue,
                xAxisDie.BaseState.PhysicalRevision,
                yAxisDie.BaseState.PhysicalRevision);
            return TrapFloorEffectResult.Accepted(match.AdvanceRevision(
                command.Context.Id,
                command.Context.RequestedByPlayerId,
                AuthoritativeActionKind.Unspecified,
                AuthoritativeActionRecordMode.None));
        }

        /// <summary>
        /// R2/R3: a Spring launches as before; a Crane launches only with the roll recorded for this occurrence while the
        /// dice still lie as recorded (the table's own door uses this; <see cref="LaunchTrap(MatchState, TrapFloorLaunchTrapCommand)"/>
        /// keeps reading the dice as they lie).
        /// </summary>
        public TrapFloorLaunchResult LaunchTrapWithRecordedRoll(MatchState match, TrapFloorLaunchTrapCommand command)
        {
            if (Ready && match != null && command != null && template != null
                && abilityState.TryGetTrap(command.FloorCardId, out TrapFloorTrapResolutionRecord record)
                && record.IsPending
                && record.Content.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop)
            {
                match.Dice.TryGetValue(template.FloorfallXAxisDieId, out DieState xAxisDie);
                match.Dice.TryGetValue(template.FloorfallYAxisDieId, out DieState yAxisDie);
                if (!TrapFloorPendingRollRules.IsCraneRollReady(record, turn.CurrentRound, xAxisDie, yAxisDie))
                    return TrapFloorLaunchResult.Failure(TrapFloorLaunchError.DiceNotSettled);
            }

            return LaunchTrap(match, command);
        }

        /// <summary>
        /// R2/R3: the Blind turn player is asked to roll this d4; the die as it lies now is the baseline (only a throw
        /// from now on is read). A first ask (BlockedValue 0) while a roll is already asked is accepted and changes
        /// nothing but the revision (the host's ask at the turn's start and the player's own menu may cross). An ask
        /// after a blocked direction moves the baseline to the die as it lies now.
        /// </summary>
        public TrapFloorEffectResult AskBlindRoll(MatchState match, TrapFloorAskBlindRollCommand command)
        {
            if (!Ready || match == null || command == null || command.Context.MatchId != match.Id)
                return TrapFloorEffectResult.Failure(TrapFloorEffectError.Unavailable);
            if (command.Context.ExpectedRevision.HasValue && command.Context.ExpectedRevision.Value != match.Revision)
                return TrapFloorEffectResult.Failure(TrapFloorEffectError.Rejected);
            PlayerId requester = command.Context.RequestedByPlayerId;
            if (!IsActive(requester)) return TrapFloorEffectResult.Failure(TrapFloorEffectError.NotTheActivePlayer);
            if (!abilityState.TryGetBlindStatus(requester, turn.CurrentRound, out TrapFloorBlindStatusState status)
                || status.IsDirectionResolved)
                return TrapFloorEffectResult.Failure(TrapFloorEffectError.NotAllowedNow);
            if (!match.Dice.TryGetValue(command.DieId, out DieState die) || die.SideCount != 4)
                return TrapFloorEffectResult.Failure(TrapFloorEffectError.Unavailable);
            if (!status.IsRollAsked || command.BlockedValue > 0)
                status.AskRoll(command.DieId, die.BaseState.PhysicalRevision);
            return TrapFloorEffectResult.Accepted(match.AdvanceRevision(
                command.Context.Id,
                requester,
                AuthoritativeActionKind.Unspecified,
                AuthoritativeActionRecordMode.None));
        }

        /// <summary>
        /// R2/R3: the Blind direction is read only from the d4 the roll was asked for, and only once it lies still with
        /// a state accepted after the ask. With no roll asked (older callers) it is read as before.
        /// </summary>
        public TrapFloorBlindDirectionRollResult RollBlindDirectionAsAsked(MatchState match, TrapFloorRollBlindDirectionCommand command)
        {
            if (Ready && match != null && command != null
                && abilityState.TryGetBlindStatus(command.Context.RequestedByPlayerId, turn.CurrentRound, out TrapFloorBlindStatusState status)
                && !status.IsDirectionResolved
                && status.IsRollAsked)
            {
                match.Dice.TryGetValue(command.DieId, out DieState die);
                if (status.RollDieId != command.DieId || !TrapFloorPendingRollRules.RolledSince(die, status.RollAskedRevision))
                    return TrapFloorBlindDirectionRollResult.Failure(TrapFloorBlindDirectionRollError.DieNotSettled);
            }

            return RollBlindDirection(match, command);
        }
    }
}
