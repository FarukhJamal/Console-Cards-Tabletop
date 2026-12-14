using System;
using System.Collections.Generic;
using System.Reflection;
using ConsoleCards.Application.Authority;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.GameTemplates.Privacy;
using ConsoleCards.Games.TrapFloor;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// N3b (owner approval, 2026-12-14): a turn's accepted outcome reaches a joined computer as one change. Pure C#: two
    /// identical seeded tables (host, guest) with the game's own turn service; the host's table changes as a turn end
    /// changes it (cards between piles, a pawn put down, a player out, the turn moved on) and the guest takes the
    /// change (SharedTableChanges) and the rules state (TrapFloorSessionStateSnapshot.RestoreInto). No network.
    /// </summary>
    public sealed class TurnOutcomeSyncTests
    {
        private sealed class Side
        {
            public TrapFloorTestTable T;
            public TrapFloorTurnService Turns;
            public TrapFloorAbilityResolutionState Ability;
            public TrapFloorCollapseState Collapse;
            public TrapFloorObjectiveState Objective;

            public static Side Create(int players = 3)
            {
                Side s = new Side { T = TrapFloorTestTable.Create(players, 11) };
                s.Ability = new TrapFloorAbilityResolutionState(s.T.Match.Id);
                s.Collapse = new TrapFloorCollapseState(s.T.Match.Id, s.T.Template.FloorCardIds.Count);
                s.Objective = new TrapFloorObjectiveState(s.T.Match.Id, 1);
                s.Turns = new TrapFloorTurnService(s.T.Template, s.T.Turn, new ControllerInputHandService(), s.T.Feed, s.Ability);
                return s;
            }

            public PlayerId Actor =>
                T.Turn.Phase == TrapFloorTurnPhase.FloorTurn ? T.Turn.FloorOperatorPlayerId : T.Turn.ActivePlayerId;

            public TrapFloorTurnAdvanceResult EndTurn() => Turns.Advance(T.Match, T.Context(Actor));

            public bool Eliminate(PlayerId player) =>
                Turns.MarkPlayerEliminatedForCurrentRound(T.Match, T.Context(Actor), player).Succeeded;

            public TrapFloorSessionStateSnapshot Rules() =>
                TrapFloorSessionStateSnapshot.Capture(T.Feed, Objective, Collapse, T.Turn, Ability);

            public string TakeRules(TrapFloorSessionStateSnapshot rules, bool apply) =>
                rules.RestoreInto(T.Feed, Objective, Collapse, T.Turn, Ability, apply);

            public MatchState Copy() => GameTemplateInitialSnapshot.Capture(T.Match).Restore(Math.Max(1L, T.Match.Revision));

            public ulong Hash => TableStateHash.Of(T.Match);
        }

        private static PlayerId Second(Side side) => side.T.Players[1];

        // Two cards leave the Ability deck (one to the discard, one into a player's hand), as a turn end's clean-up does.
        private static void MoveTwoAbilityCards(Side side)
        {
            ContainerTransferService transfer = new ContainerTransferService();
            ContainerState deck = side.T.Match.Containers[side.T.Template.AbilityDeckId];
            Assert.GreaterOrEqual(deck.Count, 2, "the test table's Ability deck");
            ContainerState discard = side.T.Match.Containers[side.T.Template.AbilityDiscardId];
            ContainerState hand = side.T.Match.Containers[side.T.SetupOf(side.T.Players[0]).HandContainerId];
            Assert.IsTrue(transfer.MoveBetweenContainers(side.T.Match.Cards[deck.GetObjectAt(0)].BaseState, deck, discard).Succeeded);
            Assert.IsTrue(transfer.MoveBetweenContainers(side.T.Match.Cards[deck.GetObjectAt(0)].BaseState, deck, hand).Succeeded);
        }

        // A pawn put down where a Trap moved it (at rest, as the host's physics records it).
        private static void PutPawnDown(Side side, PlayerId player, float x)
        {
            TabletopObjectState pawn = side.T.Match.Pawns[side.T.SetupOf(player).PawnId].BaseState;
            pawn.SetPhysicalState(new PhysicalObjectState(new PhysicalVector3(x, 0.05f, 0.25f), new PhysicalRotation(0f, 0f, 0f, 1f),
                default, default, PhysicalObjectMode.Sleeping, player));
        }

        private static void ATurnEnd(Side side)
        {
            MoveTwoAbilityCards(side);
            PutPawnDown(side, side.T.Players[0], 0.4f);
            Assert.IsTrue(side.EndTurn().Succeeded, "the turn ends on the host");
        }

        private static byte[] Bytes(TrapFloorSessionStateSnapshot rules) => TableWire.Write(rules, false);

        [Test]
        public void Outcome_OfATurnEnd_MakesTheHostsTableAndRulesOnTheGuest()
        {
            Side host = Side.Create(), guest = Side.Create();
            Assert.AreEqual(host.Hash, guest.Hash, "the same table to start with");
            MatchState before = host.Copy();
            ATurnEnd(host);

            SharedTableChange change = SharedTableChanges.Build(before, host.T.Match, out string problem);
            Assert.IsNotNull(change, problem);
            Assert.IsNull(SharedTableChanges.Apply(guest.T.Match, change, new PrivateChangeSummary()));
            Assert.AreEqual(host.Hash, guest.Hash, "the guest's table is the host's");
            Assert.AreEqual(host.T.Match.Revision, guest.T.Match.Revision, "and at the host's revision");

            Assert.IsNull(guest.TakeRules(host.Rules(), true));
            CollectionAssert.AreEqual(Bytes(host.Rules()), Bytes(guest.Rules()), "the guest's rules state is the host's");
            Assert.AreEqual(host.T.Turn.ActivePlayerId, guest.T.Turn.ActivePlayerId);
        }

        [Test]
        public void Outcome_KeepsTheGuestsRulesObjects_SoItsServicesGoOnWorking()
        {
            Side host = Side.Create(), guest = Side.Create();
            TrapFloorTurnState turnBefore = guest.T.Turn;
            TrapFloorActivityFeedState feedBefore = guest.T.Feed;
            MatchState before = host.Copy();
            ATurnEnd(host);
            Assert.IsNull(SharedTableChanges.Apply(guest.T.Match, SharedTableChanges.Build(before, host.T.Match, out _), null));
            Assert.IsNull(guest.TakeRules(host.Rules(), true));
            Assert.AreSame(turnBefore, guest.T.Turn);
            Assert.AreSame(feedBefore, guest.T.Feed);

            // The guest's own turn service (built on those objects) follows the next turn exactly as the host's does.
            Assert.IsTrue(host.EndTurn().Succeeded);
            Assert.IsTrue(guest.EndTurn().Succeeded);
            Assert.AreEqual(host.T.Turn.ActivePlayerId, guest.T.Turn.ActivePlayerId);
            Assert.AreEqual(host.T.Turn.Phase, guest.T.Turn.Phase);
            CollectionAssert.AreEqual(Bytes(host.Rules()), Bytes(guest.Rules()));
        }

        [Test]
        public void Outcome_WithAPlayerOut_CarriesTheEliminationAndThePawnAtRest()
        {
            Side host = Side.Create(), guest = Side.Create();
            MatchState before = host.Copy();
            PutPawnDown(host, Second(host), 0.7f);
            Assert.IsTrue(host.Eliminate(Second(host)));
            Assert.IsTrue(host.EndTurn().Succeeded);

            SharedTableChange change = SharedTableChanges.Build(before, host.T.Match, out string problem);
            Assert.IsNotNull(change, problem);
            Assert.IsNull(SharedTableChanges.Apply(guest.T.Match, change, null));
            Assert.IsNull(guest.TakeRules(host.Rules(), true));
            Assert.AreEqual(host.Hash, guest.Hash);
            Assert.AreEqual(TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound, guest.T.Turn.GetPlayerState(Second(guest)));
            Assert.AreNotEqual(Second(guest), guest.T.Turn.ActivePlayerId, "an out player never has the turn");
        }

        [Test]
        public void Outcome_WhenEveryoneIsOut_EndsTheFloorOnTheGuestToo()
        {
            Side host = Side.Create(2), guest = Side.Create(2);
            foreach (PlayerId player in host.T.Players) Assert.IsTrue(host.Eliminate(player));
            Assert.IsTrue(host.T.Turn.IsCurrentFloorFailed);
            Assert.IsNull(guest.TakeRules(host.Rules(), true));
            Assert.IsTrue(guest.T.Turn.IsCurrentFloorFailed);
            Assert.AreEqual(PlayerId.Empty, guest.T.Turn.ActivePlayerId);
        }

        [Test]
        public void Outcome_AcrossTheRoundAndIntoTheBuyPhase_IsTheHostsBoundary()
        {
            Side host = Side.Create(2), guest = Side.Create(2);
            int round = host.T.Turn.CurrentRound;
            for (int i = 0; i < 8 && host.T.Turn.CurrentRound == round; i++) Assert.IsTrue(host.EndTurn().Succeeded);
            Assert.AreEqual(round + 1, host.T.Turn.CurrentRound, "the floor turn ended the round");
            host.T.Turn.OpenBuyPhase(); // what the game does after the collapse (OpenBuyPhaseAfterCollapse)
            Assert.IsTrue(host.Turns.FinishBuying(host.T.Match, host.T.Context(host.T.Players[0])).Succeeded);

            Assert.IsNull(guest.TakeRules(host.Rules(), true));
            Assert.IsTrue(guest.T.Turn.IsBuyPhase);
            Assert.AreEqual(round + 1, guest.T.Turn.CurrentRound);
            Assert.IsTrue(guest.T.Turn.HasFinishedBuying(guest.T.Players[0]));
            Assert.IsTrue(guest.T.Turn.IsBuyingPlayer(guest.T.Players[1]), "the other player still buys");
            CollectionAssert.AreEqual(Bytes(host.Rules()), Bytes(guest.Rules()));
        }

        [Test]
        public void Outcome_AppliedTwice_IsRefusedTheSecondTime_AndChangesNothing()
        {
            Side host = Side.Create(), guest = Side.Create();
            MatchState before = host.Copy();
            ATurnEnd(host);
            SharedTableChange change = SharedTableChanges.Build(before, host.T.Match, out _);
            Assert.IsNull(SharedTableChanges.Apply(guest.T.Match, change, null));
            ulong after = guest.Hash;
            long revision = guest.T.Match.Revision;
            Assert.IsNotNull(SharedTableChanges.Apply(guest.T.Match, change, null), "a duplicate or late copy never applies again");
            Assert.AreEqual(after, guest.Hash);
            Assert.AreEqual(revision, guest.T.Match.Revision);
        }

        [Test]
        public void Outcome_OnATableThatWentApart_IsRefused_AndTheTableIsUntouched()
        {
            Side host = Side.Create(), guest = Side.Create();
            MatchState before = host.Copy();
            ATurnEnd(host);
            PutPawnDown(guest, guest.T.Players[2], 0.9f); // this computer's table differs from the host's before the turn
            ulong untouched = guest.Hash;
            long revision = guest.T.Match.Revision;
            string problem = SharedTableChanges.Apply(guest.T.Match, SharedTableChanges.Build(before, host.T.Match, out _), null);
            Assert.IsNotNull(problem, "it asks for the whole table instead");
            Assert.AreEqual(untouched, guest.Hash);
            Assert.AreEqual(revision, guest.T.Match.Revision);
        }

        [Test]
        public void Outcome_ThatCannotBeDescribed_IsLeftToTheWholeTable()
        {
            Side host = Side.Create();
            MatchState before = host.Copy();
            TabletopObjectState pawn = host.T.Match.Pawns[host.T.SetupOf(host.T.Players[0]).PawnId].BaseState;
            pawn.SetPhysicalState(new PhysicalObjectState(new PhysicalVector3(0.3f, 0.12f, 0.5f), new PhysicalRotation(0f, 0f, 0f, 1f),
                new PhysicalVector3(1f, 0f, 0f), default, PhysicalObjectMode.Dynamic, host.T.Players[0])); // still moving
            Assert.IsNull(SharedTableChanges.Build(before, host.T.Match, out string problem), "a moving piece is not described");
            Assert.IsNotNull(problem);
        }

        [Test]
        public void Rules_FromAnotherMatch_OrBreakingARule_ChangeNothing()
        {
            Side host = Side.Create(), guest = Side.Create();
            Assert.IsTrue(host.EndTurn().Succeeded);
            byte[] guestBefore = Bytes(guest.Rules());

            Assert.IsNull(guest.TakeRules(host.Rules(), false), "a check alone");
            CollectionAssert.AreEqual(guestBefore, Bytes(guest.Rules()), "a check changes nothing");

            Side other = Side.Create(2); // other players
            Assert.IsNotNull(guest.TakeRules(other.Rules(), true));
            CollectionAssert.AreEqual(guestBefore, Bytes(guest.Rules()), "refused: nothing changed");

            TrapFloorObjectiveState otherKeys = new TrapFloorObjectiveState(host.T.Match.Id, 3);
            Assert.IsNotNull(TrapFloorSessionStateSnapshot.Capture(host.T.Feed, otherKeys, host.Collapse, host.T.Turn, host.Ability)
                .RestoreInto(guest.T.Feed, guest.Objective, guest.Collapse, guest.T.Turn, guest.Ability, true));
            CollectionAssert.AreEqual(guestBefore, Bytes(guest.Rules()), "refused: nothing changed");
        }

        [Test]
        public void Message_RoundTripsThroughTableWire_WithTheRulesState()
        {
            Side host = Side.Create(), guest = Side.Create();
            MatchState before = host.Copy();
            ATurnEnd(host);
            Assembly presentation = typeof(ConsoleCards.Presentation.UI.NetworkPingIndicator).Assembly;
            Type messageType = presentation.GetType("ConsoleCards.Presentation.Composition.TurnOutcomeMessage", true);
            Type undoType = presentation.GetType("ConsoleCards.Presentation.Composition.TrapFloorCartridge+TrapFloorUndoState", true);
            object rules = Activator.CreateInstance(undoType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
                new object[] { host.Rules() }, null);
            object message = Activator.CreateInstance(messageType, true);
            messageType.GetField("MatchId").SetValue(message, host.T.Match.Id.Value);
            messageType.GetField("Table").SetValue(message, SharedTableChanges.Build(before, host.T.Match, out _));
            messageType.GetField("Rules").SetValue(message, rules);

            byte[] bytes = TableWire.Write(message, true);
            object read = TableWire.Read(bytes, 0, bytes.Length, true);
            Assert.IsInstanceOf(messageType, read);
            SharedTableChange table = (SharedTableChange)messageType.GetField("Table").GetValue(read);
            Assert.IsNull(SharedTableChanges.Apply(guest.T.Match, table, null));
            Assert.AreEqual(host.Hash, guest.Hash);
            object readRules = messageType.GetField("Rules").GetValue(read);
            TrapFloorSessionStateSnapshot snapshot = (TrapFloorSessionStateSnapshot)undoType
                .GetProperty("Snapshot", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(readRules);
            Assert.IsNull(guest.TakeRules(snapshot, true));
            CollectionAssert.AreEqual(Bytes(host.Rules()), Bytes(guest.Rules()));
        }
    }
}
