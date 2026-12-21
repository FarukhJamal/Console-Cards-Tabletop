using System;
using System.Collections.Generic;
using ConsoleCards.Application.Authority;
using ConsoleCards.Application.Commands;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.Games.TrapFloor;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// R4 (doc 78, "turn flow as host commands"). On the seeded test table and the table's own door: a joined computer's
    /// End Turn is a request that changes nothing and is checked against the table's own turn; a turn's rules step is a
    /// command every computer runs with the same service, so a host and a joined table that run the host's steps in
    /// order end on the same turn; and the new commands go through the table's wire format unchanged.
    /// </summary>
    public sealed class TurnFlowCommandTests
    {
        private static TrapFloorTurnService Turns(TrapFloorTestTable t) =>
            new TrapFloorTurnService(t.Template, t.Turn, new ControllerInputHandService(), t.Feed);

        private static CommandContext Ask(TrapFloorTestTable t, PlayerId player) =>
            new CommandContext(CommandId.New(), t.Match.Id, player, t.Match.Revision);

        [Test]
        public void EndTurnRequest_FromTheTurnOwner_IsAccepted_AndChangesNothing()
        {
            TrapFloorTestTable t = TrapFloorTestTable.Create(2);
            PlayerId owner = TrapFloorEndTurnAuthority.TurnOwnerOf(t.Turn);
            long revision = t.Match.Revision;
            int round = t.Turn.CurrentRound;

            TrapFloorEndTurnResult result = TrapFloorTurnFlow.Check(
                t.Turn, TrapFloorEndTurnCommand.For(Ask(t, owner), t.Turn, false, false), false);

            Assert.IsTrue(result.Succeeded);
            Assert.AreEqual(TrapFloorEndTurnVerdict.Accepted, result.Verdict);
            Assert.AreEqual(revision, t.Match.Revision, "the request itself changes nothing");
            Assert.AreEqual(round, t.Turn.CurrentRound);
            Assert.AreEqual(owner, TrapFloorEndTurnAuthority.TurnOwnerOf(t.Turn));
        }

        [Test]
        public void EndTurnRequest_FromAnotherSeat_OrForATurnThatMovedOn_OrAfterTheFloorEnded_IsRefused()
        {
            TrapFloorTestTable t = TrapFloorTestTable.Create(2);
            PlayerId owner = TrapFloorEndTurnAuthority.TurnOwnerOf(t.Turn);
            PlayerId other = t.Turn.PlayerOrder[0] == owner ? t.Turn.PlayerOrder[1] : t.Turn.PlayerOrder[0];

            // It even names the real turn owner: the check goes by who asks, not by what the request says.
            TrapFloorEndTurnCommand fromOther = new TrapFloorEndTurnCommand(
                Ask(t, other), t.Turn.CurrentRound, t.Turn.Phase, owner, false, true);
            Assert.AreEqual(TrapFloorEndTurnVerdict.NotTurnOwner, TrapFloorTurnFlow.Check(t.Turn, fromOther, false).Verdict);
            Assert.IsFalse(TrapFloorTurnFlow.Check(t.Turn, fromOther, false).Succeeded);

            TrapFloorEndTurnCommand old = TrapFloorEndTurnCommand.For(Ask(t, owner), t.Turn, false, false);
            Assert.AreEqual(TrapFloorEndTurnVerdict.FloorEnded, TrapFloorTurnFlow.Check(t.Turn, old, true).Verdict, "a won floor ends no turn");
            Assert.IsTrue(Turns(t).Advance(t.Match, t.Context(owner)).Succeeded);
            TrapFloorEndTurnVerdict late = TrapFloorTurnFlow.Check(t.Turn, old, false).Verdict;
            Assert.AreNotEqual(TrapFloorEndTurnVerdict.Accepted, late, "the turn it named has passed");

            Assert.AreEqual(TrapFloorEndTurnVerdict.NoTurn, TrapFloorTurnFlow.Check(null, old, false).Verdict);
            Assert.IsFalse(default(TrapFloorEndTurnResult).Succeeded, "a request that was not run is never a success");
            Assert.IsFalse(default(TrapFloorTurnStepResult).Succeeded);
        }

        [Test]
        public void TheNewCommands_GoThroughTheTablesWire_Unchanged()
        {
            TrapFloorTestTable t = TrapFloorTestTable.Create(2);
            PlayerId owner = TrapFloorEndTurnAuthority.TurnOwnerOf(t.Turn);
            TabletopObjectId tile = TabletopObjectId.New();

            TrapFloorTurnStepCommand step = Wire(new TrapFloorTurnStepCommand(Ask(t, owner), TrapFloorTurnStepKind.CompleteOwedMove, owner, tile));
            Assert.AreEqual(TrapFloorTurnStepKind.CompleteOwedMove, step.Kind);
            Assert.AreEqual(owner, step.PlayerId);
            Assert.AreEqual(tile, step.FloorCardId);
            Assert.AreEqual(owner, step.Context.RequestedByPlayerId);

            TrapFloorEndTurnCommand request = Wire(new TrapFloorEndTurnCommand(Ask(t, owner), 3, TrapFloorTurnPhase.FloorTurn, owner, true, true));
            Assert.AreEqual(3, request.Round);
            Assert.AreEqual(TrapFloorTurnPhase.FloorTurn, request.Phase);
            Assert.AreEqual(owner, request.TurnOwner);
            Assert.IsTrue(request.Skipped);
            Assert.IsTrue(request.RemindersAcknowledged, "the Reminders acknowledgement travels with the request");

            TrapFloorDealNextCommand deal = Wire(new TrapFloorDealNextCommand(Ask(t, owner), 2));
            Assert.AreEqual(2, deal.FloorIndex);
        }

        private static T Wire<T>(T command) where T : class
        {
            byte[] bytes = TableWire.Write(command, false);
            return (T)TableWire.Read(bytes, 0, bytes.Length, false);
        }

        // A table with the step command at its door, as the game registers it (the turn's passing only).
        private sealed class Seat
        {
            public readonly TrapFloorTestTable T;
            public readonly LocalTableAuthority Local = new LocalTableAuthority();
            public readonly ReplicatedTableAuthority Door;
            public readonly List<byte[]> Sent = new List<byte[]>();

            public Seat(TableReplicationMode mode, PlayerId here)
            {
                T = TrapFloorTestTable.Create(2);
                TrapFloorTurnService turns = Turns(T);
                Local.Register<TrapFloorTurnStepCommand, TrapFloorTurnStepResult>(
                    command =>
                    {
                        switch (command.Kind)
                        {
                            case TrapFloorTurnStepKind.Advance: return TrapFloorTurnStepResult.OfTurn(turns.Advance(T.Match, command.Context));
                            case TrapFloorTurnStepKind.Skip: return TrapFloorTurnStepResult.OfTurn(turns.Skip(T.Match, command.Context));
                            default: return TrapFloorTurnStepResult.NotRun;
                        }
                    },
                    result => result.Succeeded);
                Local.Register<TrapFloorEndTurnCommand, TrapFloorEndTurnResult>(
                    command => TrapFloorTurnFlow.Check(T.Turn, command, false), result => result.Succeeded);
                Door = new ReplicatedTableAuthority(Local, () => T.Match, null, null)
                {
                    Mode = mode,
                    IsLocalPlayer = player => player == here,
                };
                if (mode == TableReplicationMode.Client) Door.PredictsLocally = command => false;
                Door.LocalCommandAccepted += command => Sent.Add(TableWire.Write(command, false));
                Door.LocalCommandRequested += command => Sent.Add(TableWire.Write(command, false));
            }
        }

        [Test]
        public void AJoinedComputersEndTurn_IsRunByTheHost_AndBothTablesPassTheTurnTheSameWay()
        {
            // Both tables are dealt alike (the seeded test table); the players' ids differ per table, so the joined
            // table is given the host's command with its own seat's id where the wire would carry the same id.
            Seat host = new Seat(TableReplicationMode.Host, PlayerId.Empty);
            PlayerId turnPlayerOnHost = TrapFloorEndTurnAuthority.TurnOwnerOf(host.T.Turn);
            int ownerIndex = IndexOf(host.T.Turn.PlayerOrder, turnPlayerOnHost);

            // The joined computer asks: nothing runs on its table.
            Seat guest = new Seat(TableReplicationMode.Client, PlayerId.Empty);
            PlayerId turnPlayerOnGuest = guest.T.Turn.PlayerOrder[ownerIndex];
            guest.Door.IsLocalPlayer = player => player == turnPlayerOnGuest;
            int guestRound = guest.T.Turn.CurrentRound;
            PlayerId guestOwnerBefore = TrapFloorEndTurnAuthority.TurnOwnerOf(guest.T.Turn);
            TrapFloorEndTurnResult asked = guest.Door.Submit<TrapFloorEndTurnCommand, TrapFloorEndTurnResult>(
                TrapFloorEndTurnCommand.For(Ask(guest.T, turnPlayerOnGuest), guest.T.Turn, false, false));
            Assert.IsFalse(asked.Succeeded);
            Assert.IsTrue(guest.Door.LastSubmitWasRequested);
            Assert.AreEqual(1, guest.Sent.Count, "the request was handed on to be sent");
            Assert.AreEqual(guestOwnerBefore, TrapFloorEndTurnAuthority.TurnOwnerOf(guest.T.Turn), "the joined table has not ended the turn itself");

            // The host checks the request against its own turn, then passes the turn with a step of its own.
            TrapFloorEndTurnCommand onHost = TrapFloorEndTurnCommand.For(Ask(host.T, turnPlayerOnHost), host.T.Turn, false, false);
            host.Door.IsLocalPlayer = player => false; // the turn player plays on the joined computer
            bool stepRan = false;
            host.Local.Observe<TrapFloorEndTurnCommand, TrapFloorEndTurnResult>((command, result) =>
            {
                if (!result.Succeeded || !host.Door.InHostReplay) return;
                host.Door.RunFollowUps(() =>
                    stepRan = host.Door.Submit<TrapFloorTurnStepCommand, TrapFloorTurnStepResult>(
                        new TrapFloorTurnStepCommand(
                            Ask(host.T, command.Context.RequestedByPlayerId),
                            TrapFloorTurnStepKind.Advance,
                            command.Context.RequestedByPlayerId,
                            TabletopObjectId.Empty)).Succeeded);
            });
            Assert.AreEqual(ReplayOutcome.Accepted, host.Door.ReplayAsHost(onHost));
            Assert.IsTrue(stepRan, "the host passed the turn in the joined player's name");
            Assert.AreEqual(2, host.Sent.Count, "the request, then the step, each once and in that order");
            Assert.AreNotEqual(turnPlayerOnHost, TrapFloorEndTurnAuthority.TurnOwnerOf(host.T.Turn));

            // The joined table runs the same two commands in the host's order (with its own ids for the same seat).
            Assert.AreEqual(ReplayOutcome.Accepted, guest.Door.Replay(
                TrapFloorEndTurnCommand.For(Ask(guest.T, turnPlayerOnGuest), guest.T.Turn, false, false)));
            Assert.AreEqual(ReplayOutcome.Accepted, guest.Door.Replay(
                new TrapFloorTurnStepCommand(Ask(guest.T, turnPlayerOnGuest), TrapFloorTurnStepKind.Advance, turnPlayerOnGuest, TabletopObjectId.Empty)));

            Assert.AreEqual(host.T.Turn.CurrentRound, guest.T.Turn.CurrentRound);
            Assert.AreEqual(host.T.Turn.Phase, guest.T.Turn.Phase);
            Assert.AreEqual(
                IndexOf(host.T.Turn.PlayerOrder, TrapFloorEndTurnAuthority.TurnOwnerOf(host.T.Turn)),
                IndexOf(guest.T.Turn.PlayerOrder, TrapFloorEndTurnAuthority.TurnOwnerOf(guest.T.Turn)),
                "the same seat's turn on both tables");
            Assert.GreaterOrEqual(guest.T.Turn.CurrentRound, guestRound);
        }

        [Test]
        public void ATurnStepThatTheRulesRefuse_IsNotSentOn()
        {
            Seat host = new Seat(TableReplicationMode.Host, PlayerId.Empty);
            PlayerId owner = TrapFloorEndTurnAuthority.TurnOwnerOf(host.T.Turn);
            host.Door.IsLocalPlayer = player => true;

            TrapFloorTurnStepResult unknown = host.Door.Submit<TrapFloorTurnStepCommand, TrapFloorTurnStepResult>(
                new TrapFloorTurnStepCommand(Ask(host.T, owner), TrapFloorTurnStepKind.None, owner, TabletopObjectId.Empty));

            Assert.IsFalse(unknown.Succeeded);
            Assert.AreEqual(0, host.Sent.Count);
        }

        private static int IndexOf(IReadOnlyList<PlayerId> order, PlayerId player)
        {
            for (int i = 0; i < order.Count; i++)
            {
                if (order[i] == player) return i;
            }

            return -1;
        }
    }
}
