using System;
using ConsoleCards.Application.Commands;
using ConsoleCards.Core.Identifiers;

namespace ConsoleCards.Games.TrapFloor
{
    // R4 (doc 78, "turn flow as host commands"). Ending a turn used to change the rules state by direct calls on the
    // computer that ended it, and reached the other computers as one table change or a whole table. It is now made of
    // commands in the table's one ordered stream:
    // - TrapFloorEndTurnCommand is what a joined computer sends: a request (whose turn it thinks it ends, and whether
    //   its player pressed End Turn again past a Reminders warning). It changes nothing by itself. The host checks it
    //   against its own turn state and then ends the turn as it ends its own.
    // - TrapFloorTurnStepCommand is one rules step of the turn flow, made only by the computer that holds the rules
    //   (offline and hot-seat this computer, online the host): a waiting Trap applied or launched as the turn ends, an
    //   owed move marked done, what was left recorded as skipped, the turn passed or skipped, the Buy Phase opened and
    //   dealt, the floor handed to the players. Every computer runs each step with the same rules services, in the order
    //   the host made them.
    // - TrapFloorDealNextCommand is a joined computer's request for the next floor (or a new run) once the floor has
    //   ended. The host deals it; a new floor is a new table, sent whole to everyone (owner decision D6).
    // Offline these are submitted through the same door and run the same service calls as before.

    /// <summary>One rules step of the turn flow (made by the computer that holds the rules).</summary>
    public enum TrapFloorTurnStepKind
    {
        None = 0,
        /// <summary>Reminders: what the turn player left unresolved is recorded as skipped (never applied later).</summary>
        SkipUnresolved = 1,
        /// <summary>The lit movement help (Dodge, Rush, a Trap's owed move) ends.</summary>
        ClearAssistance = 2,
        /// <summary>A Spring's or Crane's owed move was made onto its tile: the occurrence is done.</summary>
        CompleteOwedMove = 3,
        /// <summary>A waiting Spring is launched as the turn ends.</summary>
        LaunchTrap = 4,
        /// <summary>A waiting Trap is applied as the turn ends.</summary>
        ApplyTrap = 5,
        /// <summary>The turn passes on.</summary>
        Advance = 6,
        /// <summary>The turn is skipped.</summary>
        Skip = 7,
        /// <summary>The Buy Phase opens (after a floor turn's collapse).</summary>
        OpenBuyPhase = 8,
        /// <summary>The Buy Phase's deal is being made (it is made once).</summary>
        MarkBuyPhaseDealt = 9,
        /// <summary>The floor is handed to the players to lay out.</summary>
        BeginFloorSetup = 10,
    }

    /// <summary>One rules step of the turn flow. Only the computer that holds the rules makes it.</summary>
    public sealed class TrapFloorTurnStepCommand : ITabletopCommand
    {
        public TrapFloorTurnStepCommand(
            CommandContext context,
            TrapFloorTurnStepKind kind,
            PlayerId playerId,
            TabletopObjectId floorCardId)
        {
            Context = context;
            Kind = kind;
            PlayerId = playerId;
            FloorCardId = floorCardId;
        }

        public CommandContext Context { get; }
        public TrapFloorTurnStepKind Kind { get; }
        /// <summary>The player the step is about (the turn player), where the step has one.</summary>
        public PlayerId PlayerId { get; }
        /// <summary>The Trap's tile, or the tile an owed move was made onto, where the step has one.</summary>
        public TabletopObjectId FloorCardId { get; }
    }

    /// <summary>What a turn step did: the result of the rules service it ran.</summary>
    public readonly struct TrapFloorTurnStepResult
    {
        public TrapFloorTurnStepResult(bool succeeded, int count, TrapFloorTurnAdvanceResult turn, TrapFloorLaunchResult launch)
        {
            Succeeded = succeeded;
            Count = count;
            Turn = turn;
            Launch = launch;
        }

        /// <summary>True when the step ran (a step that found nothing to change still ran).</summary>
        public bool Succeeded { get; }
        /// <summary>How many things the step changed (skipped occurrences; 1 or 0 for a step that ends or marks one thing).</summary>
        public int Count { get; }
        /// <summary>The turn service's result (Advance, Skip, ApplyTrap).</summary>
        public TrapFloorTurnAdvanceResult Turn { get; }
        /// <summary>The launch's result (LaunchTrap).</summary>
        public TrapFloorLaunchResult Launch { get; }

        public static TrapFloorTurnStepResult NotRun => default;
        public static TrapFloorTurnStepResult Done(int count) => new TrapFloorTurnStepResult(true, count, default, default);
        public static TrapFloorTurnStepResult OfTurn(TrapFloorTurnAdvanceResult turn) => new TrapFloorTurnStepResult(turn.Succeeded, turn.Succeeded ? 1 : 0, turn, default);
        public static TrapFloorTurnStepResult OfLaunch(TrapFloorLaunchResult launch) => new TrapFloorTurnStepResult(launch.Succeeded, launch.Succeeded ? 1 : 0, default, launch);
    }

    /// <summary>
    /// A joined computer's End Turn: a request to the host. It names the turn it means to end (so a request that crosses
    /// a turn change ends nothing) and carries, per seat, that the player pressed End Turn again past the Reminders
    /// warning their own screen showed. It changes no state: the host ends the turn after accepting it.
    /// </summary>
    public sealed class TrapFloorEndTurnCommand : ITabletopCommand
    {
        public TrapFloorEndTurnCommand(
            CommandContext context,
            int round,
            TrapFloorTurnPhase phase,
            PlayerId turnOwner,
            bool skipped,
            bool remindersAcknowledged)
        {
            Context = context;
            Round = round;
            Phase = phase;
            TurnOwner = turnOwner;
            Skipped = skipped;
            RemindersAcknowledged = remindersAcknowledged;
        }

        public CommandContext Context { get; }
        public int Round { get; }
        public TrapFloorTurnPhase Phase { get; }
        public PlayerId TurnOwner { get; }
        /// <summary>True: the turn is skipped, not ended.</summary>
        public bool Skipped { get; }
        /// <summary>Reminders: the requesting player was warned on their own screen and pressed again.</summary>
        public bool RemindersAcknowledged { get; }

        public static TrapFloorEndTurnCommand For(CommandContext context, TrapFloorTurnState state, bool skipped, bool remindersAcknowledged)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            return new TrapFloorEndTurnCommand(
                context,
                state.CurrentRound,
                state.Phase,
                TrapFloorEndTurnAuthority.TurnOwnerOf(state),
                skipped,
                remindersAcknowledged);
        }
    }

    /// <summary>The check's answer to an End Turn request.</summary>
    public readonly struct TrapFloorEndTurnResult
    {
        public TrapFloorEndTurnResult(TrapFloorEndTurnVerdict verdict, bool checkedHere)
        {
            Verdict = verdict;
            Checked = checkedHere;
        }

        public TrapFloorEndTurnVerdict Verdict { get; }
        /// <summary>True when a table checked it (the default result of a command that was not run is not a success).</summary>
        public bool Checked { get; }
        public bool Succeeded => Checked && Verdict == TrapFloorEndTurnVerdict.Accepted;
    }

    /// <summary>A joined computer asks the host for the next deal once the floor has ended. It changes no state.</summary>
    public sealed class TrapFloorDealNextCommand : ITabletopCommand
    {
        public TrapFloorDealNextCommand(CommandContext context, int floorIndex)
        {
            Context = context;
            FloorIndex = floorIndex;
        }

        public CommandContext Context { get; }
        /// <summary>The floor the asking computer shows (logged by the host; the host deals what its own rules say).</summary>
        public int FloorIndex { get; }
    }

    public static class TrapFloorTurnFlow
    {
        /// <summary>
        /// The table's check of an End Turn request against its own turn state: the requester must own the turn, and
        /// the turn must still be the one the request names. Nothing is remembered and nothing changes (a command id
        /// runs once at the table's door, so no request memory is needed here).
        /// </summary>
        public static TrapFloorEndTurnResult Check(TrapFloorTurnState state, TrapFloorEndTurnCommand command, bool floorWon)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            PlayerId sender = command.Context.RequestedByPlayerId;
            if (command.Context.Id.IsEmpty) return Verdict(TrapFloorEndTurnVerdict.MissingRequestId);
            if (sender.IsEmpty) return Verdict(TrapFloorEndTurnVerdict.NotSeated);
            if (state == null) return Verdict(TrapFloorEndTurnVerdict.NoTurn);
            if (state.IsCurrentFloorFailed || floorWon) return Verdict(TrapFloorEndTurnVerdict.FloorEnded);
            PlayerId owner = TrapFloorEndTurnAuthority.TurnOwnerOf(state);
            if (owner.IsEmpty) return Verdict(TrapFloorEndTurnVerdict.NoTurn);
            if (owner != sender) return Verdict(TrapFloorEndTurnVerdict.NotTurnOwner);
            if (command.Round != state.CurrentRound || command.Phase != state.Phase || command.TurnOwner != owner)
                return Verdict(TrapFloorEndTurnVerdict.StaleTurn);
            return Verdict(TrapFloorEndTurnVerdict.Accepted);
        }

        private static TrapFloorEndTurnResult Verdict(TrapFloorEndTurnVerdict verdict) => new TrapFloorEndTurnResult(verdict, true);
    }
}
