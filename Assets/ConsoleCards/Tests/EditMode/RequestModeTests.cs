using System;
using System.Collections.Generic;
using ConsoleCards.Application.Authority;
using ConsoleCards.Application.Commands;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Domain.Seats;
using ConsoleCards.Core.Identifiers;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// R4 (doc 78, "one writer for rules"). On the table's own door: a joined computer does not run a rule command it
    /// makes; it hands it on as a request, and its table changes when the host's copy is replayed. A command it is set to
    /// run at once (moving a piece) behaves as before. Without the setting nothing changes.
    /// </summary>
    public sealed class RequestModeTests
    {
        private sealed class Rule : ITabletopCommand
        {
            public Rule(CommandContext context, string name)
            {
                Context = context;
                Name = name;
            }

            public CommandContext Context { get; }
            public string Name { get; }
        }

        private sealed class Move : ITabletopCommand
        {
            public Move(CommandContext context, string name)
            {
                Context = context;
                Name = name;
            }

            public CommandContext Context { get; }
            public string Name { get; }
        }

        private sealed class Door
        {
            public readonly PlayerId Me = new PlayerId(Guid.NewGuid());
            public readonly PlayerId Other = new PlayerId(Guid.NewGuid());
            public readonly List<string> Sent = new List<string>();
            public readonly List<string> Asked = new List<string>();
            public readonly List<string> Ran = new List<string>();
            public readonly List<bool> SentLast = new List<bool>();
            public readonly MatchState Match = new MatchState(
                new MatchId(Guid.NewGuid()),
                new GameTemplateId(Guid.NewGuid()),
                1,
                Array.Empty<CardInstanceState>(),
                Array.Empty<PawnState>(),
                Array.Empty<TokenState>(),
                Array.Empty<ContainerState>(),
                Array.Empty<SeatState>());
            public readonly LocalTableAuthority Local = new LocalTableAuthority();
            public readonly ReplicatedTableAuthority Shared;
            public Action<Move> OnMove;

            public Door(TableReplicationMode mode, bool requests)
            {
                Shared = new ReplicatedTableAuthority(Local, () => Match, null, null)
                {
                    Mode = mode,
                    IsLocalPlayer = player => player == Me,
                };
                if (requests) Shared.PredictsLocally = command => command is Move;
                Shared.LocalCommandAccepted += command =>
                {
                    Sent.Add(NameOf(command));
                    SentLast.Add(Shared.HandingOnLast);
                };
                Shared.LocalCommandRequested += command => Asked.Add(NameOf(command));
                Local.Register<Rule, bool>(
                    rule =>
                    {
                        Ran.Add(rule.Name);
                        Match.AdvanceRevision();
                        return true;
                    },
                    accepted => accepted);
                Local.Register<Move, bool>(
                    move =>
                    {
                        Ran.Add(move.Name);
                        Match.AdvanceRevision();
                        return true;
                    },
                    accepted => accepted);
                Local.Observe<Move, bool>((move, accepted) => OnMove?.Invoke(move));
            }

            private static string NameOf(object command) => command is Rule rule ? rule.Name : ((Move)command).Name;

            public Rule MakeRule(PlayerId player, string name) =>
                new Rule(new CommandContext(CommandId.New(), Match.Id, player, Match.Revision), name);

            public Move MakeMove(PlayerId player, string name) =>
                new Move(new CommandContext(CommandId.New(), Match.Id, player, Match.Revision), name);
        }

        [Test]
        public void JoinedComputer_ARuleCommand_IsAskedFor_NotRun_AndRunsWhenTheHostsCopyComes()
        {
            Door guest = new Door(TableReplicationMode.Client, true);
            long before = guest.Match.Revision;
            Rule play = guest.MakeRule(guest.Me, "play");

            bool result = guest.Shared.Submit<Rule, bool>(play);

            Assert.IsFalse(result, "a request is never reported as a success");
            Assert.IsTrue(guest.Shared.LastSubmitWasRequested, "but the caller can tell it was sent, not refused");
            Assert.AreEqual(before, guest.Match.Revision, "nothing ran on this table");
            CollectionAssert.IsEmpty(guest.Ran);
            CollectionAssert.AreEqual(new[] { "play" }, guest.Asked);
            CollectionAssert.IsEmpty(guest.Sent);
            Assert.AreEqual(1, guest.Shared.PendingRequestCount);
            Assert.AreEqual(0, guest.Shared.UnconfirmedCount, "it is not a change of this table waiting to be confirmed");

            Assert.AreEqual(ReplayOutcome.Accepted, guest.Shared.Replay(play), "the host's copy is replayed, not skipped as already applied");
            Assert.IsTrue(guest.Shared.LastReplayWasOwnRequest);
            CollectionAssert.AreEqual(new[] { "play" }, guest.Ran);
            Assert.AreEqual(before + 1, guest.Match.Revision);
            Assert.AreEqual(0, guest.Shared.PendingRequestCount);
        }

        [Test]
        public void JoinedComputer_MovingAPiece_StillRunsAtOnce_AndIsSent()
        {
            Door guest = new Door(TableReplicationMode.Client, true);
            Move drag = guest.MakeMove(guest.Me, "drag");

            Assert.IsTrue(guest.Shared.Submit<Move, bool>(drag));

            Assert.IsFalse(guest.Shared.LastSubmitWasRequested);
            CollectionAssert.AreEqual(new[] { "drag" }, guest.Ran);
            CollectionAssert.AreEqual(new[] { "drag" }, guest.Sent);
            CollectionAssert.IsEmpty(guest.Asked);
            Assert.AreEqual(1, guest.Shared.UnconfirmedCount);
            Assert.AreEqual(ReplayOutcome.AlreadyApplied, guest.Shared.Replay(drag));
            Assert.AreEqual(0, guest.Shared.UnconfirmedCount);
        }

        [Test]
        public void JoinedComputer_ARuleCommandMadeInsideItsOwnMove_IsAskedForAfterThatMove()
        {
            Door guest = new Door(TableReplicationMode.Client, true);
            List<string> order = new List<string>();
            guest.Shared.LocalCommandAccepted += c => order.Add("sent");
            guest.Shared.LocalCommandRequested += c => order.Add("asked");
            bool inner = true, innerRequested = false;
            guest.OnMove = move =>
            {
                inner = guest.Shared.Submit<Rule, bool>(guest.MakeRule(guest.Me, "follow"));
                innerRequested = guest.Shared.LastSubmitWasRequested;
            };

            Assert.IsTrue(guest.Shared.Submit<Move, bool>(guest.MakeMove(guest.Me, "drag")));

            Assert.IsFalse(inner);
            Assert.IsTrue(innerRequested);
            Assert.IsFalse(guest.Shared.LastSubmitWasRequested, "the move itself ran here");
            CollectionAssert.AreEqual(new[] { "drag" }, guest.Ran);
            CollectionAssert.AreEqual(new[] { "sent", "asked" }, order, "the request goes after the move it was made in");
            Assert.AreEqual(1, guest.Shared.NestedRequests);
        }

        [Test]
        public void JoinedComputer_ARefusedRequest_RunsItsPutBackOnce_AndARefusedMoveStopsCounting()
        {
            Door guest = new Door(TableReplicationMode.Client, true);
            Rule play = guest.MakeRule(guest.Me, "play");
            int putBack = 0;
            guest.Shared.Submit<Rule, bool>(play);
            guest.Shared.WhenLastRequestRefused(() => putBack++);

            Assert.AreEqual(1, guest.Shared.TakeRefusal(play.Context.Id));
            Assert.AreEqual(1, putBack);
            Assert.AreEqual(0, guest.Shared.PendingRequestCount);
            Assert.AreEqual(0, guest.Shared.TakeRefusal(play.Context.Id), "once");
            Assert.AreEqual(1, putBack);

            Move drag = guest.MakeMove(guest.Me, "drag");
            guest.Shared.Submit<Move, bool>(drag);
            // (no request was made since: there is nothing to keep a put-back for)
            Assert.AreEqual(2, guest.Shared.TakeRefusal(drag.Context.Id));
            Assert.AreEqual(0, guest.Shared.UnconfirmedCount);
            Assert.AreEqual(1, putBack);
        }

        [Test]
        public void JoinedComputer_AnAcceptedRequestOrAWholeTable_ForgetsThePutBack()
        {
            Door guest = new Door(TableReplicationMode.Client, true);
            int putBack = 0;
            Rule first = guest.MakeRule(guest.Me, "first");
            guest.Shared.Submit<Rule, bool>(first);
            guest.Shared.WhenLastRequestRefused(() => putBack++);
            guest.Shared.Replay(first);
            Assert.AreEqual(0, guest.Shared.TakeRefusal(first.Context.Id));

            Rule second = guest.MakeRule(guest.Me, "second");
            guest.Shared.Submit<Rule, bool>(second);
            guest.Shared.WhenLastRequestRefused(() => putBack++);
            guest.Shared.ForgetAppliedCommands();
            Assert.AreEqual(0, guest.Shared.PendingRequestCount);
            Assert.AreEqual(0, guest.Shared.TakeRefusal(second.Context.Id));
            Assert.AreEqual(0, putBack);
        }

        [Test]
        public void JoinedComputer_AnotherSeatsCommand_IsNeitherRunNorAskedFor()
        {
            Door guest = new Door(TableReplicationMode.Client, true);

            Assert.IsFalse(guest.Shared.Submit<Rule, bool>(guest.MakeRule(guest.Other, "theirs")));

            Assert.IsFalse(guest.Shared.LastSubmitWasRequested);
            CollectionAssert.IsEmpty(guest.Asked);
            CollectionAssert.IsEmpty(guest.Ran);
        }

        [Test]
        public void JoinedComputer_InsideAReplay_NothingIsAskedFor()
        {
            Door guest = new Door(TableReplicationMode.Client, true);
            bool asked = true;
            guest.OnMove = move =>
            {
                guest.Shared.Submit<Rule, bool>(guest.MakeRule(guest.Me, "follow"));
                asked = guest.Shared.LastSubmitWasRequested;
            };

            Assert.AreEqual(ReplayOutcome.Accepted, guest.Shared.Replay(guest.MakeMove(guest.Other, "their drag")));

            Assert.IsFalse(asked, "the host runs and sends what follows from a command");
            CollectionAssert.IsEmpty(guest.Asked);
        }

        [Test]
        public void WithoutTheSetting_AJoinedComputerRunsEverythingAtOnce_AsBefore()
        {
            Door guest = new Door(TableReplicationMode.Client, false);

            Assert.IsTrue(guest.Shared.Submit<Rule, bool>(guest.MakeRule(guest.Me, "play")));

            Assert.IsFalse(guest.Shared.LastSubmitWasRequested);
            CollectionAssert.AreEqual(new[] { "play" }, guest.Ran);
            CollectionAssert.AreEqual(new[] { "play" }, guest.Sent);
        }

        [Test]
        public void OfflineAndHost_NeverAsk_WhateverTheSetting()
        {
            Door offline = new Door(TableReplicationMode.Offline, true);
            Assert.IsTrue(offline.Shared.Submit<Rule, bool>(offline.MakeRule(offline.Me, "play")));
            Assert.IsFalse(offline.Shared.LastSubmitWasRequested);
            CollectionAssert.IsEmpty(offline.Asked);

            Door host = new Door(TableReplicationMode.Host, true);
            Assert.IsTrue(host.Shared.Submit<Rule, bool>(host.MakeRule(host.Me, "play")));
            Assert.IsFalse(host.Shared.LastSubmitWasRequested);
            CollectionAssert.IsEmpty(host.Asked);
            CollectionAssert.AreEqual(new[] { "play" }, host.Sent);
        }

        [Test]
        public void JoinedComputer_ARequestTheSenderRefusesAtOnce_IsNotReportedAsSent_AndNothingWaits()
        {
            Door joined = new Door(TableReplicationMode.Client, true);
            // The sender cannot send it (no session, not shared, cannot be written): it takes the refusal at once.
            joined.Shared.LocalCommandRequested += command => joined.Shared.TakeRefusal(joined.Shared.ContextOf(command).Id);
            bool putBack = false;

            Assert.IsFalse(joined.Shared.Submit<Rule, bool>(joined.MakeRule(joined.Me, "play")));
            Assert.IsFalse(joined.Shared.LastSubmitWasRequested);
            joined.Shared.WhenLastRequestRefused(() => putBack = true); // nothing is kept for an answer that will not come

            Assert.AreEqual(0, joined.Shared.PendingRequestCount);
            Assert.IsFalse(putBack);
            CollectionAssert.IsEmpty(joined.Ran);
        }

        [Test]
        public void Host_OnlyTheLastCommandOfAGroup_IsMarkedAsCarryingTheRevision()
        {
            Door host = new Door(TableReplicationMode.Host, false);
            host.OnMove = move =>
            {
                if (move.Name == "drag") host.Shared.Submit<Rule, bool>(host.MakeRule(host.Me, "follow"));
            };

            host.Shared.Submit<Move, bool>(host.MakeMove(host.Me, "drag"));
            host.Shared.Submit<Move, bool>(host.MakeMove(host.Me, "alone"));

            CollectionAssert.AreEqual(new[] { "drag", "follow", "alone" }, host.Sent);
            CollectionAssert.AreEqual(new[] { false, true, true }, host.SentLast);
        }
    }
}
