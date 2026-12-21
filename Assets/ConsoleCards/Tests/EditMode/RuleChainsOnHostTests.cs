using System;
using System.Collections.Generic;
using ConsoleCards.Application.Authority;
using ConsoleCards.Application.Commands;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Domain.Seats;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.Games.TrapFloor;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// R2/R3 (doc 78, "rule chains on the host"). On the table's own door and the game's real rules services (no
    /// presentation, no network transport except the table's own wire format):
    /// the host's replay of a joined computer's command hands on that command and the follow-ups the game makes to it, in
    /// order, and nothing else; the rolls a rule chain waits for (a Crane's, a collapse's, a Blind d4's) are rules state:
    /// asked and read through commands, newer than the ask by the dice's physical revision, kept by the wire and hashed.
    /// </summary>
    public sealed class RuleChainsOnHostTests
    {
        // ---------- the host's replay with follow-ups (ReplicatedTableAuthority) ----------

        private sealed class Step : ITabletopCommand
        {
            public Step(CommandContext context, string name)
            {
                Context = context;
                Name = name;
            }

            public CommandContext Context { get; }
            public string Name { get; }
        }

        private sealed class Door
        {
            public readonly PlayerId HostPlayer = new PlayerId(Guid.NewGuid());
            public readonly PlayerId GuestPlayer = new PlayerId(Guid.NewGuid());
            public readonly PlayerId OtherGuest = new PlayerId(Guid.NewGuid());
            public readonly List<string> Sent = new List<string>();
            public readonly List<string> Ran = new List<string>();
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
            public Action<Step> Reaction;
            public string Refuses;

            public Door(TableReplicationMode mode)
            {
                Shared = new ReplicatedTableAuthority(Local, () => Match, null, null)
                {
                    Mode = mode,
                    IsLocalPlayer = player => player == (mode == TableReplicationMode.Host ? HostPlayer : GuestPlayer),
                };
                Shared.LocalCommandAccepted += command => Sent.Add(((Step)command).Name);
                Local.Register<Step, bool>(
                    step =>
                    {
                        if (step.Name == Refuses) return false;
                        Ran.Add(step.Name);
                        Match.AdvanceRevision();
                        return true;
                    },
                    accepted => accepted);
                Local.Observe<Step, bool>((step, accepted) => Reaction?.Invoke(step));
            }

            public Step Make(PlayerId player, string name) =>
                new Step(new CommandContext(CommandId.New(), Match.Id, player, Match.Revision), name);

            public bool Submit(PlayerId player, string name) => Shared.Submit<Step, bool>(Make(player, name));
        }

        [Test]
        public void HostReplay_HandsOnTheCommandThenItsFollowUps_InTheOrderTheyBegan()
        {
            Door host = new Door(TableReplicationMode.Host);
            bool replayingInside = true, inHostReplay = false;
            host.Reaction = step =>
            {
                if (step.Name != "launch") return;
                inHostReplay = host.Shared.InHostReplay;
                host.Shared.RunFollowUps(() =>
                {
                    replayingInside = host.Shared.Replaying;
                    Assert.IsTrue(host.Submit(host.GuestPlayer, "move"), "a follow-up in the replayed player's name runs on the host");
                    Assert.IsTrue(host.Submit(host.GuestPlayer, "land"));
                });
            };

            Assert.AreEqual(ReplayOutcome.Accepted, host.Shared.ReplayAsHost(host.Make(host.GuestPlayer, "launch")));

            Assert.IsTrue(inHostReplay, "the game can tell the host is replaying a joined computer's command");
            Assert.IsFalse(replayingInside, "a follow-up is made here: it is not 'replaying' for the game and the views");
            CollectionAssert.AreEqual(new[] { "launch", "move", "land" }, host.Ran);
            CollectionAssert.AreEqual(new[] { "launch", "move", "land" }, host.Sent, "the command, then its follow-ups, each once");
            Assert.IsFalse(host.Shared.InHostReplay);
            Assert.IsFalse(host.Shared.Replaying);
            Assert.IsFalse(host.Shared.InsideCommand);
            Assert.IsFalse(host.Submit(host.GuestPlayer, "later"), "after the replay the joined player's seat is not played here");
        }

        [Test]
        public void HostReplay_OutsideRunFollowUps_NothingTheGameSubmitsRuns()
        {
            Door host = new Door(TableReplicationMode.Host);
            bool ranOutside = true;
            host.Reaction = step =>
            {
                // A reaction that is not one of the host's rule chains (it is the acting computer's to make, as before).
                if (step.Name == "launch") ranOutside = host.Submit(host.HostPlayer, "tidy");
            };

            Assert.AreEqual(ReplayOutcome.Accepted, host.Shared.ReplayAsHost(host.Make(host.GuestPlayer, "launch")));

            Assert.IsFalse(ranOutside);
            CollectionAssert.AreEqual(new[] { "launch" }, host.Ran);
            CollectionAssert.AreEqual(new[] { "launch" }, host.Sent, "the replayed command is still sent on, once");
        }

        [Test]
        public void HostReplay_AFollowUpInAThirdSeatsName_IsNotRun()
        {
            Door host = new Door(TableReplicationMode.Host);
            bool third = true, own = false;
            host.Reaction = step =>
            {
                if (step.Name != "launch") return;
                host.Shared.RunFollowUps(() =>
                {
                    third = host.Submit(host.OtherGuest, "theirs");
                    own = host.Submit(host.HostPlayer, "hosts");
                });
            };

            Assert.AreEqual(ReplayOutcome.Accepted, host.Shared.ReplayAsHost(host.Make(host.GuestPlayer, "launch")));

            Assert.IsFalse(third, "only the replayed player's seat is opened to follow-ups");
            Assert.IsTrue(own, "the host's own seat is played here as always");
            CollectionAssert.AreEqual(new[] { "launch", "hosts" }, host.Sent);
        }

        [Test]
        public void HostReplay_OfARefusedCommand_SendsNothing()
        {
            Door host = new Door(TableReplicationMode.Host) { Refuses = "launch" };
            host.Reaction = step => { if (step.Name == "launch") Assert.Fail("a refused command has no follow-ups"); };

            Assert.AreEqual(ReplayOutcome.Rejected, host.Shared.ReplayAsHost(host.Make(host.GuestPlayer, "launch")));

            Assert.AreEqual(0, host.Sent.Count);
            Assert.AreEqual(0, host.Ran.Count);
            Assert.IsFalse(host.Shared.Replaying);
            Assert.IsTrue(host.Submit(host.HostPlayer, "next"), "the door is as it was");
            CollectionAssert.AreEqual(new[] { "next" }, host.Sent);
        }

        [Test]
        public void HostReplay_ARefusedFollowUp_IsNotSent_TheOthersAre()
        {
            Door host = new Door(TableReplicationMode.Host) { Refuses = "move" };
            host.Reaction = step =>
            {
                if (step.Name != "launch") return;
                host.Shared.RunFollowUps(() =>
                {
                    Assert.IsFalse(host.Submit(host.GuestPlayer, "move"));
                    Assert.IsTrue(host.Submit(host.GuestPlayer, "land"));
                });
            };

            Assert.AreEqual(ReplayOutcome.Accepted, host.Shared.ReplayAsHost(host.Make(host.GuestPlayer, "launch")));

            CollectionAssert.AreEqual(new[] { "launch", "land" }, host.Sent);
        }

        [Test]
        public void OnAJoinedComputer_AReplayStillDropsWhatTheGameSubmits_AndRunFollowUpsChangesNothing()
        {
            Door guest = new Door(TableReplicationMode.Client);
            bool ran = true;
            guest.Reaction = step =>
            {
                if (step.Name == "launch") guest.Shared.RunFollowUps(() => ran = guest.Submit(guest.GuestPlayer, "move"));
            };

            // ReplayAsHost is the host's; anywhere else it is the plain replay.
            Assert.AreEqual(ReplayOutcome.Accepted, guest.Shared.ReplayAsHost(guest.Make(guest.HostPlayer, "launch")));

            Assert.IsFalse(ran, "the host makes the follow-ups and sends them; a joined computer never makes them too");
            Assert.IsFalse(guest.Shared.InHostReplay);
            CollectionAssert.AreEqual(new[] { "launch" }, guest.Ran);
            Assert.AreEqual(0, guest.Sent.Count, "a replayed command is not sent back");
        }

        [Test]
        public void RunFollowUps_OutsideAnyReplay_JustRunsTheReaction()
        {
            Door host = new Door(TableReplicationMode.Host);
            bool ran = false;

            host.Shared.RunFollowUps(() => ran = host.Submit(host.HostPlayer, "own"));

            Assert.IsTrue(ran);
            CollectionAssert.AreEqual(new[] { "own" }, host.Sent);
            Assert.IsFalse(host.Submit(host.GuestPlayer, "theirs"), "it opens no seat by itself");
        }

        // ---------- the rolls a rule chain waits for (rules state) ----------

        private sealed class Evidence : ITrapFloorEffectEvidence
        {
            public readonly Dictionary<PlayerId, TabletopObjectId> Standing = new Dictionary<PlayerId, TabletopObjectId>();
            public bool IsSurvivalEndgame => false;
            public bool IsEscaped(PlayerId player) => false;
            public bool StandsOnHoleOrOffFloor(PlayerId player) => false;
            public bool IsStuckWithoutKey(PlayerId player) => false;
            public bool CannotEscape(PlayerId player) => false;
            public bool StandsOnFloorCard(PlayerId player, TabletopObjectId floorCardId) =>
                Standing.TryGetValue(player, out TabletopObjectId on) && on == floorCardId;
        }

        // One computer's table with the game's own services (as TrapLifecycleTests builds it).
        private sealed class Table
        {
            public TrapFloorTestTable T;
            public TrapFloorAbilityResolutionState Ability;
            public TrapFloorAbilityResolutionService Service;
            public TrapFloorCollapseState Collapse;
            public TrapFloorCollapseUseCase CollapseUseCase;
            public TrapFloorObjectiveState Objective;
            public TrapFloorTurnService Turns;
            public TrapFloorRevealFloorUseCase Reveal;
            public TrapFloorEffectExecutor Exec;
            public readonly Evidence Ev = new Evidence();

            public PlayerId Active => T.Turn.ActivePlayerId;
            public DieState X => T.Match.Dice[T.Template.FloorfallXAxisDieId];
            public DieState Y => T.Match.Dice[T.Template.FloorfallYAxisDieId];

            public static Table Create(int seed)
            {
                Table t = new Table { T = TrapFloorTestTable.Create(3, seed) };
                t.Ability = new TrapFloorAbilityResolutionState(t.T.Match.Id);
                t.Collapse = new TrapFloorCollapseState(t.T.Match.Id, t.T.Template.FloorCardIds.Count);
                t.CollapseUseCase = new TrapFloorCollapseUseCase(t.T.Template, t.Collapse, t.T.Feed);
                t.Objective = new TrapFloorObjectiveState(t.T.Match.Id, 1);
                t.Service = new TrapFloorAbilityResolutionService(t.Ability, t.T.Turn, t.T.Feed, t.T.Template, t.Collapse);
                t.Turns = new TrapFloorTurnService(t.T.Template, t.T.Turn, new ControllerInputHandService(), t.T.Feed, t.Ability);
                t.Reveal = new TrapFloorRevealFloorUseCase(t.T.Template, t.T.Feed, t.Collapse, t.Ability, t.T.Turn);
                t.Exec = new TrapFloorEffectExecutor(t.Service, t.Ability, t.Turns, t.T.Turn, t.T.Template, t.Ev, id => null);
                return t;
            }

            public TabletopObjectId FaceDown(Func<TrapFloorFloorContentDefinition, bool> match)
            {
                foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> pair in T.Template.FloorCardIds)
                {
                    if (T.Template.TryGetFloorCardState(T.Match, pair.Value, out TrapFloorFloorCardState floor)
                        && !floor.IsRevealed && match(floor.Content))
                        return pair.Value;
                }

                return TabletopObjectId.Empty;
            }

            public TrapFloorCoordinate At(TabletopObjectId tile)
            {
                Assert.IsTrue(T.Template.TryGetFloorCardState(T.Match, tile, out TrapFloorFloorCardState floor));
                return floor.Coordinate;
            }

            public void Land(PlayerId who, TabletopObjectId tile)
            {
                Assert.IsTrue(Reveal.Execute(T.Match, new TrapFloorRevealFloorCommand(T.Context(who), tile)).Succeeded);
                Ev.Standing[who] = tile;
            }

            // A player's throw comes to rest on that face: a new accepted resting state (the die's physical revision goes up).
            public void Throw(DieState die, int face, PlayerId thrower)
            {
                PhysicalObjectState was = die.BaseState.PhysicalState;
                die.BaseState.SetPhysicalState(new PhysicalObjectState(
                    was != null ? was.Position : new PhysicalVector3(0f, 0f, 0f),
                    was != null ? was.Rotation : new PhysicalRotation(0f, 0f, 0f, 1f),
                    new PhysicalVector3(0f, 0f, 0f),
                    new PhysicalVector3(0f, 0f, 0f),
                    PhysicalObjectMode.Sleeping,
                    thrower));
                die.SetAcceptedRoll(new DieRoll(die.SideCount, face));
            }

            public TrapFloorTrapResolutionRecord Record(TabletopObjectId tile)
            {
                Assert.IsTrue(Ability.TryGetTrap(tile, out TrapFloorTrapResolutionRecord record), "a Trap record for that tile");
                return record;
            }

            public TrapFloorEffectResult Ask(PlayerId who, TabletopObjectId crane) =>
                Exec.AskCraneRoll(T.Match, new TrapFloorAskCraneRollCommand(T.Context(who), crane));

            public TrapFloorEffectResult RecordRoll(PlayerId who, TabletopObjectId crane) =>
                Exec.RecordCraneRoll(T.Match, new TrapFloorRecordCraneRollCommand(T.Context(who), crane));

            public TrapFloorLaunchResult LaunchAsTheDoorDoes(PlayerId who, TabletopObjectId crane) =>
                Exec.LaunchTrapWithRecordedRoll(T.Match, new TrapFloorLaunchTrapCommand(T.Context(who), crane));

            public bool Ready(TabletopObjectId crane) =>
                TrapFloorPendingRollRules.IsCraneRollReady(Record(crane), T.Turn.CurrentRound, X, Y);

            public TrapFloorSessionStateSnapshot Snap() =>
                TrapFloorSessionStateSnapshot.Capture(T.Feed, Objective, Collapse, T.Turn, Ability);

            public bool AdvanceUntil(int round, PlayerId player)
            {
                for (int i = 0; i < 60; i++)
                {
                    if (T.Turn.Phase == TrapFloorTurnPhase.PlayerTurn && T.Turn.CurrentRound == round && T.Turn.ActivePlayerId == player)
                        return true;
                    PlayerId actor = T.Turn.Phase == TrapFloorTurnPhase.FloorTurn ? T.Turn.FloorOperatorPlayerId : T.Turn.ActivePlayerId;
                    Assert.IsTrue(Turns.Advance(T.Match, T.Context(actor)).Succeeded, $"End Turn in round {T.Turn.CurrentRound}");
                }

                return false;
            }
        }

        private static bool Crane(TrapFloorFloorContentDefinition c) =>
            c.Category == TrapFloorFloorContentCategory.Trap && c.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop;

        private static bool Ordinary(TrapFloorFloorContentDefinition c) => c.Category != TrapFloorFloorContentCategory.Trap;

        private static Table CraneTable()
        {
            for (int seed = 11; seed < 260; seed++)
            {
                Table t = Table.Create(seed);
                if (!t.FaceDown(Crane).IsEmpty && !t.FaceDown(Ordinary).IsEmpty) return t;
            }

            Assert.Inconclusive("no seed deals a Crane and an ordinary tile");
            return null;
        }

        private static TrapFloorSessionStateSnapshot RoundTrip(TrapFloorSessionStateSnapshot snapshot)
        {
            byte[] bytes = TableWire.Write(snapshot, true);
            return (TrapFloorSessionStateSnapshot)TableWire.Read(bytes, 0, bytes.Length, true);
        }

        [Test]
        public void CraneRoll_IsAskedRecordedAndUsed_ThroughTheRulesState()
        {
            Table t = CraneTable();
            TabletopObjectId crane = t.FaceDown(Crane), target = t.FaceDown(Ordinary);
            PlayerId me = t.Active;
            t.Land(me, crane);
            TrapFloorCoordinate to = t.At(target);
            long revision = t.T.Match.Revision;

            Assert.IsFalse(t.RecordRoll(me, crane).Succeeded, "no roll was asked for");
            Assert.IsTrue(t.Ask(me, crane).Succeeded);
            Assert.Greater(t.T.Match.Revision, revision, "the ask is a step of the table (every computer gets it in order)");
            Assert.IsTrue(TrapFloorPendingRollRules.IsCraneRollAwaited(t.Record(crane), t.T.Turn.CurrentRound));
            long askedX = t.Record(crane).RollAskedXRevision;
            t.Throw(t.X, to.X, me);
            Assert.IsTrue(t.Ask(me, crane).Succeeded, "a second ask for the same roll is accepted (two computers may ask at once)");
            Assert.AreEqual(askedX, t.Record(crane).RollAskedXRevision, "and changes nothing: the first ask's baseline stands");
            Assert.AreEqual(1, t.Record(crane).RollAskCount);

            Assert.AreEqual(TrapFloorEffectError.DiceNotRolled, t.RecordRoll(me, crane).Error, "both dice are thrown after the ask");
            t.Throw(t.Y, to.Y, me);
            Assert.IsFalse(t.Ready(crane), "settled, not yet recorded");
            Assert.IsTrue(t.RecordRoll(me, crane).Succeeded);
            Assert.AreEqual(to.X, t.Record(crane).RollColumn);
            Assert.AreEqual(to.Y, t.Record(crane).RollRow);
            Assert.IsTrue(t.Ready(crane), "Reminders: Apply is offered while the dice lie as recorded");
            Assert.IsFalse(TrapFloorPendingRollRules.IsCraneRollAwaited(t.Record(crane), t.T.Turn.CurrentRound));
            Assert.AreEqual(TrapFloorEffectError.AlreadyAsked, t.RecordRoll(me, crane).Error, "a roll is recorded once");

            TrapFloorLaunchResult launch = t.LaunchAsTheDoorDoes(me, crane);
            Assert.IsTrue(launch.Succeeded, launch.Error.ToString());
            Assert.AreEqual(target, launch.TargetFloorCardId);
            Assert.IsTrue(t.Record(crane).IsMoveOwed, "the move is owed in the rules state until the pawn has landed");
        }

        [Test]
        public void CraneLaunch_WithoutItsRecordedRoll_IsRefusedAtTheTablesDoor()
        {
            Table t = CraneTable();
            TabletopObjectId crane = t.FaceDown(Crane), target = t.FaceDown(Ordinary);
            PlayerId me = t.Active;
            t.Land(me, crane);
            TrapFloorCoordinate to = t.At(target);
            t.Throw(t.X, to.X, me);
            t.Throw(t.Y, to.Y, me); // dice that happen to lie there: nobody asked for them

            Assert.AreEqual(TrapFloorLaunchError.DiceNotSettled, t.LaunchAsTheDoorDoes(me, crane).Error, "End Turn / Apply never read the dice as they lie");
            Assert.IsTrue(t.Record(crane).IsPending);

            Assert.IsTrue(t.Ask(me, crane).Succeeded);
            Assert.AreEqual(TrapFloorLaunchError.DiceNotSettled, t.LaunchAsTheDoorDoes(me, crane).Error, "asked, not rolled");
            t.Throw(t.X, to.X, me);
            t.Throw(t.Y, to.Y, me);
            Assert.AreEqual(TrapFloorLaunchError.DiceNotSettled, t.LaunchAsTheDoorDoes(me, crane).Error, "rolled, not recorded");
            Assert.IsTrue(t.RecordRoll(me, crane).Succeeded);

            t.Throw(t.X, to.X, me); // knocked, it settles on the same face: still that roll (as the earlier gate)
            Assert.IsTrue(t.Ready(crane));
            int other = to.X == 1 ? 2 : 1;
            t.Throw(t.X, other, me); // another face: not that roll any more
            Assert.IsFalse(t.Ready(crane));
            Assert.AreEqual(TrapFloorLaunchError.DiceNotSettled, t.LaunchAsTheDoorDoes(me, crane).Error);
            Assert.AreEqual(TrapFloorEffectError.AlreadyAsked, t.RecordRoll(me, crane).Error, "a later throw is not taken by itself");

            Assert.IsTrue(t.Ask(me, crane).Succeeded, "the next Apply asks for a new roll");
            Assert.AreEqual(2, t.Record(crane).RollAskCount);
            t.Throw(t.X, to.X, me);
            Assert.AreEqual(TrapFloorEffectError.DiceNotRolled, t.RecordRoll(me, crane).Error, "one die thrown is not a roll: both, as before");
            t.Throw(t.Y, to.Y, me);
            Assert.IsTrue(t.RecordRoll(me, crane).Succeeded);
            Assert.IsTrue(t.Ready(crane));

            Assert.IsTrue(t.Exec.AskCraneRoll(t.T.Match, new TrapFloorAskCraneRollCommand(t.T.Context(me), crane, true)).Succeeded,
                "a roll a launch refused is withdrawn");
            Assert.IsFalse(t.Ready(crane));
            Assert.IsFalse(t.Record(crane).IsRollAsked);
            Assert.AreEqual(TrapFloorLaunchError.DiceNotSettled, t.LaunchAsTheDoorDoes(me, crane).Error);
            Assert.IsTrue(t.Ask(me, crane).Succeeded);
            t.Throw(t.X, to.X, me);
            t.Throw(t.Y, to.Y, me);
            Assert.IsTrue(t.RecordRoll(me, crane).Succeeded);
            Assert.IsTrue(t.LaunchAsTheDoorDoes(me, crane).Succeeded);
        }

        [Test]
        public void CraneRoll_OnlyTheTurnPlayerWhoseTrapItIs_AsksAndRecords()
        {
            Table t = CraneTable();
            TabletopObjectId crane = t.FaceDown(Crane), ordinary = t.FaceDown(Ordinary);
            PlayerId me = t.Active;
            PlayerId other = t.T.Players[0] == me ? t.T.Players[1] : t.T.Players[0];
            t.Land(me, crane);

            Assert.AreEqual(TrapFloorEffectError.NotTheActivePlayer, t.Ask(other, crane).Error);
            Assert.AreEqual(TrapFloorEffectError.NotAllowedNow, t.Ask(me, ordinary).Error, "not a waiting Crane");
            Assert.IsTrue(t.Ask(me, crane).Succeeded);
            Assert.AreEqual(TrapFloorEffectError.NotTheActivePlayer, t.RecordRoll(other, crane).Error);
        }

        [Test]
        public void CraneRoll_GoesWithTheRulesState_OverTheWire_AndIsHashed()
        {
            Table t = CraneTable();
            TabletopObjectId crane = t.FaceDown(Crane), target = t.FaceDown(Ordinary);
            PlayerId me = t.Active;
            ulong nothing = t.Ability.PendingStateHash();
            t.Land(me, crane);
            ulong waiting = t.Ability.PendingStateHash();
            Assert.AreNotEqual(nothing, waiting, "a waiting Trap is part of what the tables must agree on");

            Assert.IsTrue(t.Ask(me, crane).Succeeded);
            ulong asked = t.Ability.PendingStateHash();
            Assert.AreNotEqual(waiting, asked, "a table that missed the ask is noticed");
            TrapFloorAbilityResolutionState rebuilt = RoundTrip(t.Snap()).Restore().AbilityResolution;
            Assert.IsTrue(rebuilt.TryGetTrap(crane, out TrapFloorTrapResolutionRecord askedCopy));
            Assert.IsTrue(TrapFloorPendingRollRules.IsCraneRollAwaited(askedCopy, t.T.Turn.CurrentRound), "a rebuilt table still waits for that roll");
            Assert.AreEqual(t.Record(crane).RollAskedXRevision, askedCopy.RollAskedXRevision);
            Assert.AreEqual(t.Record(crane).RollAskedYRevision, askedCopy.RollAskedYRevision);
            Assert.AreEqual(1, askedCopy.RollAskCount);
            Assert.AreEqual(asked, rebuilt.PendingStateHash(), "the same rules state, the same number");

            TrapFloorSessionStateSnapshot beforeRoll = t.Snap(); // an Undo step
            TrapFloorCoordinate to = t.At(target);
            t.Throw(t.X, to.X, me);
            t.Throw(t.Y, to.Y, me);
            Assert.IsTrue(t.RecordRoll(me, crane).Succeeded);
            ulong recorded = t.Ability.PendingStateHash();
            Assert.AreNotEqual(asked, recorded);
            rebuilt = RoundTrip(t.Snap()).Restore().AbilityResolution;
            Assert.IsTrue(rebuilt.TryGetTrap(crane, out TrapFloorTrapResolutionRecord recordedCopy));
            Assert.IsTrue(TrapFloorPendingRollRules.IsCraneRollReady(recordedCopy, t.T.Turn.CurrentRound, t.X, t.Y), "the roll survives a rebuilt table");
            Assert.AreEqual(recorded, rebuilt.PendingStateHash());

            Assert.IsNull(beforeRoll.RestoreInto(t.T.Feed, t.Objective, t.Collapse, t.T.Turn, t.Ability, true), "Undo puts the step back in place");
            Assert.IsTrue(TrapFloorPendingRollRules.IsCraneRollAwaited(t.Record(crane), t.T.Turn.CurrentRound), "back to asked, not rolled");
            Assert.AreEqual(asked, t.Ability.PendingStateHash());

            Assert.IsTrue(t.RecordRoll(me, crane).Succeeded);
            Assert.IsTrue(t.LaunchAsTheDoorDoes(me, crane).Succeeded);
            Assert.AreNotEqual(recorded, t.Ability.PendingStateHash(), "the owed move and its target are hashed too");
        }

        [Test]
        public void CollapseRoll_ItsBaselineIsRulesState()
        {
            Table t = Table.Create(11);
            PlayerId me = t.Active;
            t.Throw(t.X, 1, me); // the dice lie on the table (each has a body)
            t.Throw(t.Y, 1, me);
            Assert.IsFalse(TrapFloorPendingRollRules.IsCollapseRollMade(t.Collapse, t.X, t.Y), "no collapse waits");

            Assert.IsTrue(t.CollapseUseCase.Begin(t.T.Match, new TrapFloorBeginCollapseCommand(t.T.Context(me))).Succeeded);
            Assert.AreEqual(t.X.BaseState.PhysicalRevision, t.Collapse.PendingXAxisRevision, "begun first: the roll is a later throw");
            Assert.AreEqual(t.Y.BaseState.PhysicalRevision, t.Collapse.PendingYAxisRevision);
            Assert.IsFalse(TrapFloorPendingRollRules.IsCollapseRollMade(t.Collapse, t.X, t.Y));

            TrapFloorCollapseState rebuilt = RoundTrip(t.Snap()).Restore().Collapse;
            Assert.IsTrue(rebuilt.IsCollapsePending);
            Assert.AreEqual(t.Collapse.PendingXAxisRevision, rebuilt.PendingXAxisRevision, "a rebuilt table knows which throw the collapse waits for");
            Assert.AreEqual(t.Collapse.PendingYAxisRevision, rebuilt.PendingYAxisRevision);

            t.Throw(t.X, 1, me);
            Assert.IsFalse(TrapFloorPendingRollRules.IsCollapseRollMade(t.Collapse, t.X, t.Y), "both dice are thrown");
            t.Throw(t.Y, 1, me);
            Assert.IsTrue(TrapFloorPendingRollRules.IsCollapseRollMade(t.Collapse, t.X, t.Y));
            Assert.IsTrue(TrapFloorPendingRollRules.IsCollapseRollMade(rebuilt, t.X, t.Y), "read from the accepted dice, on any computer");

            TrapFloorCollapseResult resolved = t.CollapseUseCase.ResolveSettled(t.T.Match, new TrapFloorResolveCollapseCommand(t.T.Context(me)));
            Assert.IsTrue(resolved.Succeeded, resolved.Error.ToString());
            if (resolved.RerollRequired)
            {
                Assert.IsTrue(t.Collapse.IsCollapsePending);
                Assert.IsFalse(TrapFloorPendingRollRules.IsCollapseRollMade(t.Collapse, t.X, t.Y), "a roll again waits for a new throw");
            }
            else
            {
                Assert.IsFalse(t.Collapse.IsCollapsePending);
                Assert.AreEqual(TrapFloorCollapseState.NoThrowNeeded, t.Collapse.PendingXAxisRevision);
            }
        }

        [Test]
        public void CollapseRoll_BegunAfterTheThrow_ThatThrowIsTheRoll()
        {
            Table t = Table.Create(11);
            PlayerId me = t.Active;
            PhysicalObjectState xBefore = t.X.BaseState.PhysicalState, yBefore = t.Y.BaseState.PhysicalState;
            t.Throw(t.X, 1, me);
            t.Throw(t.Y, 1, me); // the floor turn watched this throw (COLLAPSE-3)

            Assert.IsTrue(t.CollapseUseCase.Begin(
                t.T.Match, new TrapFloorBeginCollapseCommand(t.T.Context(me), xBefore, yBefore)).Succeeded);

            Assert.AreEqual(TrapFloorCollapseState.NoThrowNeeded, t.Collapse.PendingXAxisRevision);
            Assert.AreEqual(TrapFloorCollapseState.NoThrowNeeded, t.Collapse.PendingYAxisRevision);
            Assert.IsTrue(TrapFloorPendingRollRules.IsCollapseRollMade(t.Collapse, t.X, t.Y), "nothing more is thrown for it");
        }

        [Test]
        public void BlindRoll_IsAskedOnce_AndReadOnlyFromAThrowMadeAfterTheAsk()
        {
            Table t = Table.Create(11);
            PlayerId me = t.Active;
            TabletopObjectId d4 = TabletopObjectId.Empty;
            foreach (KeyValuePair<TabletopObjectId, DieState> pair in t.T.Match.Dice)
            {
                if (pair.Value.SideCount == 4 && pair.Value.BaseState.ContainerId.IsEmpty) d4 = pair.Key;
            }

            if (d4.IsEmpty) Assert.Inconclusive("the test table has no loose d4");
            DieState die = t.T.Match.Dice[d4];
            t.Throw(die, 2, me); // it lies on the table showing a face from before
            t.Ability.ScheduleBlind(me, 2, new TrapFloorBlindDirectionMapping(
                TrapFloorBlindMovementDirection.Left, TrapFloorBlindMovementDirection.Down,
                TrapFloorBlindMovementDirection.Right, TrapFloorBlindMovementDirection.Up));
            Assert.IsTrue(t.AdvanceUntil(2, me), "the Blind player's turn in round 2");
            Assert.IsTrue(t.Ability.TryGetBlindStatus(me, 2, out TrapFloorBlindStatusState status));
            ulong notAsked = t.Ability.PendingStateHash();

            Assert.IsTrue(t.Exec.AskBlindRoll(t.T.Match, new TrapFloorAskBlindRollCommand(t.T.Context(me), d4)).Succeeded);
            Assert.IsTrue(status.IsRollAsked);
            Assert.AreEqual(d4, status.RollDieId);
            Assert.AreNotEqual(notAsked, t.Ability.PendingStateHash());
            long blindBaseline = status.RollAskedRevision;
            Assert.IsTrue(t.Exec.AskBlindRoll(t.T.Match, new TrapFloorAskBlindRollCommand(t.T.Context(me), d4)).Succeeded,
                "a second first ask is accepted (the host's and the player's own may cross)");
            Assert.AreEqual(blindBaseline, status.RollAskedRevision, "and changes nothing");
            Assert.IsTrue(RoundTrip(t.Snap()).Restore().AbilityResolution.TryGetBlindStatus(me, 2, out TrapFloorBlindStatusState rebuilt));
            Assert.IsTrue(rebuilt.IsRollAsked, "a rebuilt table still waits for that roll");
            Assert.AreEqual(status.RollAskedRevision, rebuilt.RollAskedRevision);

            TrapFloorRollBlindDirectionCommand read() => new TrapFloorRollBlindDirectionCommand(t.T.Context(me), d4);
            Assert.AreEqual(TrapFloorBlindDirectionRollError.DieNotSettled, t.Exec.RollBlindDirectionAsAsked(t.T.Match, read()).Error,
                "the face it showed before the ask is not the roll");
            Assert.IsFalse(TrapFloorPendingRollRules.IsBlindRollMade(status, die));
            t.Throw(die, 3, me);
            Assert.IsTrue(TrapFloorPendingRollRules.IsBlindRollMade(status, die));
            TrapFloorBlindDirectionRollResult direction = t.Exec.RollBlindDirectionAsAsked(t.T.Match, read());
            Assert.IsTrue(direction.Succeeded, direction.Error.ToString());
            Assert.AreEqual(TrapFloorBlindMovementDirection.Right, direction.Direction);
            Assert.IsTrue(status.IsDirectionResolved);
        }

        [Test]
        public void RolledSince_IsReadFromTheAcceptedDie()
        {
            Table t = Table.Create(11);
            PlayerId me = t.Active;
            t.Throw(t.X, 3, me);
            long asked = t.X.BaseState.PhysicalRevision;

            Assert.IsFalse(TrapFloorPendingRollRules.RolledSince(t.X, asked), "as it lay at the ask");
            Assert.IsTrue(TrapFloorPendingRollRules.RolledSince(t.X, TrapFloorCollapseState.NoThrowNeeded), "no throw asked of this die: it lies still");
            t.X.BaseState.SetPhysicalState(new PhysicalObjectState(
                t.X.BaseState.PhysicalState.Position, t.X.BaseState.PhysicalState.Rotation,
                new PhysicalVector3(0f, 1f, 0f), new PhysicalVector3(0f, 0f, 0f), PhysicalObjectMode.Dynamic, me));
            Assert.IsFalse(TrapFloorPendingRollRules.RolledSince(t.X, asked), "in the air");
            t.X.BaseState.SetPhysicalState(new PhysicalObjectState(
                t.X.BaseState.PhysicalState.Position, t.X.BaseState.PhysicalState.Rotation,
                new PhysicalVector3(0f, 0f, 0f), new PhysicalVector3(0f, 0f, 0f), PhysicalObjectMode.SleepingUnresolved, me));
            Assert.IsFalse(TrapFloorPendingRollRules.RolledSince(t.X, asked), "cocked: not at rest on a face");
            t.Throw(t.X, 3, me);
            Assert.IsTrue(TrapFloorPendingRollRules.RolledSince(t.X, asked), "the same face after a new throw is still a roll");
            Assert.IsFalse(TrapFloorPendingRollRules.RolledSince(null, asked));
        }
    }
}
