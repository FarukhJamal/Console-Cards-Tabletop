using System;
using System.Collections.Generic;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.GameTemplates.Definitions;
using ConsoleCards.Games.TrapFloor;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// 2026-12-15, Ability Cards (rules v1.151126, step 5): the targets Run, Jump and Arm and Disarm offer, a save from a
    /// fall used once, and the Lasso holder's "no Action this round" rule, checked on the game's own rules and a seeded
    /// table. Pure; no scene, no network.
    /// </summary>
    public sealed class AbilityCardRulesTests
    {
        private sealed class Evidence : ITrapFloorEffectEvidence
        {
            public bool IsSurvivalEndgame => false;
            public bool IsEscaped(PlayerId player) => false;
            public bool StandsOnHoleOrOffFloor(PlayerId player) => false;
            public bool IsStuckWithoutKey(PlayerId player) => false;
            public bool CannotEscape(PlayerId player) => false;
            public bool StandsOnFloorCard(PlayerId player, TabletopObjectId floorCardId) => false;
        }

        private sealed class Rules
        {
            public TrapFloorTestTable T;
            public TrapFloorAbilityResolutionState Ability;
            public TrapFloorCollapseState Collapse;
            public TrapFloorAbilityResolutionService Service;
            public TrapFloorRevealFloorUseCase Reveal;

            public static Rules Create(int players = 2, int seed = 11)
            {
                Rules r = new Rules { T = TrapFloorTestTable.Create(players, seed) };
                r.Ability = new TrapFloorAbilityResolutionState(r.T.Match.Id);
                r.Collapse = new TrapFloorCollapseState(r.T.Match.Id, r.T.Template.FloorCardIds.Count);
                r.Service = new TrapFloorAbilityResolutionService(r.Ability, r.T.Turn, r.T.Feed, r.T.Template, r.Collapse);
                r.Reveal = new TrapFloorRevealFloorUseCase(r.T.Template, r.T.Feed, r.Collapse, r.Ability, r.T.Turn);
                Assert.GreaterOrEqual(r.T.Template.GridColumns, 5, "the test floor is wide enough for a Run");
                Assert.GreaterOrEqual(r.T.Template.GridRows, 5, "the test floor is deep enough for a Run");
                return r;
            }

            public TabletopObjectId Tile(int x, int y)
            {
                Assert.IsTrue(T.Template.TryGetFloorCardId(new TrapFloorCoordinate(x, y), out TabletopObjectId id), $"no tile at ({x},{y})");
                return id;
            }

            public void Hole(int x, int y) =>
                Collapse.RecordCollapse(Tile(x, y), new TrapFloorCoordinate(x, y), T.Players[0], x, y, 1);

            // The turn player lands on the tile: the landing reveal (a Trap there waits).
            public void Land(TabletopObjectId tile)
            {
                TrapFloorRevealFloorResult result = Reveal.Execute(T.Match, new TrapFloorRevealFloorCommand(T.Context(T.Turn.ActivePlayerId), tile));
                Assert.IsTrue(result.Succeeded, $"the landing reveal was refused ({result.Error})");
            }

            // An Insurance card held in the player's Console (a stand-in card read as Insurance by this table's text).
            public Func<ObjectDefinitionId, CardDefinitionData> GiveInsurance(PlayerId player, out TabletopObjectId card)
            {
                CardDefinitionData insurance = Card(TrapFloorAbilityResolutionService.InsuranceEffectMetadata);
                List<TabletopObjectId> held = T.PaymentFromDeck(player, T.PricedAbility().InputCost);
                T.StageInConsole(player, held);
                card = held[0];
                ObjectDefinitionId like = T.Match.Cards[card].BaseState.DefinitionId;
                return id => id == like ? insurance : null;
            }

            public TrapFloorEffectExecutor Executor(Func<ObjectDefinitionId, CardDefinitionData> definitionOf) =>
                new TrapFloorEffectExecutor(
                    Service, Ability,
                    new TrapFloorTurnService(T.Template, T.Turn, new ControllerInputHandService(), T.Feed, Ability),
                    T.Turn, T.Template, new Evidence(), definitionOf ?? (id => null));

            public CardDefinitionData Card(string effectMetadata)
            {
                for (int i = 0; i < T.Game.Cards.Count; i++)
                    if (string.Equals(T.Game.Cards[i].EffectMetadata, effectMetadata, StringComparison.OrdinalIgnoreCase))
                        return T.Game.Cards[i];
                Assert.Fail($"the authored game has no {effectMetadata} card");
                return null;
            }
        }

        private static readonly TrapFloorCoordinate Corner = new TrapFloorCoordinate(1, 1);

        // ---------- Run ----------

        [Test]
        public void Run_IsExactly3TilesInAStraightLine_AndNeverCrossesAHole()
        {
            Rules r = Rules.Create();
            List<TabletopObjectId> targets = new List<TabletopObjectId>();
            TrapFloorAbilityRules.RunTargets(r.T.Match, r.T.Template, r.Collapse, Corner, targets);
            CollectionAssert.AreEquivalent(new[] { r.Tile(4, 1), r.Tile(1, 4) }, targets, "from the corner: 3 east, 3 north");

            r.Hole(2, 1);
            targets.Clear();
            TrapFloorAbilityRules.RunTargets(r.T.Match, r.T.Template, r.Collapse, Corner, targets);
            CollectionAssert.AreEquivalent(new[] { r.Tile(1, 4) }, targets, "a hole on the way closes that line");
        }

        // ---------- Jump ----------

        [Test]
        public void Jump_GoesOver1Hole_TheAthleteAlsoOver2()
        {
            Rules r = Rules.Create();
            List<TabletopObjectId> targets = new List<TabletopObjectId>();
            TrapFloorAbilityRules.JumpTargets(r.T.Match, r.T.Template, r.Collapse, Corner, false, targets);
            Assert.AreEqual(0, targets.Count, "no hole next to the pawn: nothing to jump over");

            r.Hole(2, 1);
            TrapFloorAbilityRules.JumpTargets(r.T.Match, r.T.Template, r.Collapse, Corner, false, targets);
            CollectionAssert.AreEquivalent(new[] { r.Tile(3, 1) }, targets, "over 1 hole to the tile behind it");

            r.Hole(3, 1);
            targets.Clear();
            TrapFloorAbilityRules.JumpTargets(r.T.Match, r.T.Template, r.Collapse, Corner, false, targets);
            Assert.AreEqual(0, targets.Count, "2 holes in a row: too far for anyone but the Athlete");
            TrapFloorAbilityRules.JumpTargets(r.T.Match, r.T.Template, r.Collapse, Corner, true, targets);
            CollectionAssert.AreEquivalent(new[] { r.Tile(4, 1) }, targets, "the Athlete jumps over 2");
        }

        // ---------- Arm and Disarm ----------

        [Test]
        public void Rearm_ATieAtTheNearestDistance_IsThePlayersPick_ElseTheGridOrder()
        {
            Rules r = Rules.Create();
            List<TabletopObjectId> candidates = new List<TabletopObjectId> { r.Tile(2, 1), r.Tile(1, 2), r.Tile(3, 1) };
            List<TabletopObjectId> tied = TrapFloorAbilityRules.RearmTie(r.T.Template, Corner, candidates, 1, out int choose);
            Assert.AreEqual(1, choose);
            CollectionAssert.AreEquivalent(new[] { r.Tile(2, 1), r.Tile(1, 2) }, tied, "the two nearest are tied");

            CollectionAssert.AreEqual(new[] { r.Tile(1, 2) },
                TrapFloorAbilityRules.PickRearm(r.T.Template, Corner, candidates, 1, new[] { r.Tile(1, 2) }), "the player's pick");
            CollectionAssert.AreEqual(new[] { r.Tile(2, 1) },
                TrapFloorAbilityRules.PickRearm(r.T.Template, Corner, candidates, 1, null), "no pick: the grid order");
            CollectionAssert.AreEqual(new[] { r.Tile(2, 1) },
                TrapFloorAbilityRules.PickRearm(r.T.Template, Corner, candidates, 1, new[] { r.Tile(3, 1) }),
                "a farther Trap is never a valid pick");
        }

        [Test]
        public void DisarmPick_IsAnyStandableTile_TheEngineersSecondIsNextToTheFirst()
        {
            Rules r = Rules.Create();
            Assert.IsTrue(TrapFloorAbilityRules.IsDisarmPickValid(r.T.Match, r.T.Template, r.Collapse, new[] { r.Tile(5, 5) }, false));
            Assert.IsFalse(TrapFloorAbilityRules.IsDisarmPickValid(r.T.Match, r.T.Template, r.Collapse, new[] { r.Tile(1, 1), r.Tile(2, 1) }, false),
                "only the Engineer picks 2");
            Assert.IsTrue(TrapFloorAbilityRules.IsDisarmPickValid(r.T.Match, r.T.Template, r.Collapse, new[] { r.Tile(1, 1), r.Tile(2, 1) }, true));
            Assert.IsFalse(TrapFloorAbilityRules.IsDisarmPickValid(r.T.Match, r.T.Template, r.Collapse, new[] { r.Tile(1, 1), r.Tile(3, 1) }, true),
                "the Engineer's 2 tiles are next to each other");
            r.Hole(5, 5);
            Assert.IsFalse(TrapFloorAbilityRules.IsDisarmPickValid(r.T.Match, r.T.Template, r.Collapse, new[] { r.Tile(5, 5) }, false),
                "a hole cannot be picked");
        }

        // ---------- Insurance ----------

        [Test]
        public void Insurance_SavesFromACollapseOnce_ThenItIsNoLongerTheSaveCard()
        {
            Rules r = Rules.Create();
            PlayerId player = r.T.Players[0];
            CardDefinitionData insurance = r.Card(TrapFloorAbilityResolutionService.InsuranceEffectMetadata);
            List<TabletopObjectId> held = r.T.PaymentFromDeck(player, r.T.PricedAbility().InputCost);
            r.T.StageInConsole(player, held);
            ObjectDefinitionId insuranceLike = r.T.Match.Cards[held[0]].BaseState.DefinitionId;
            Func<ObjectDefinitionId, CardDefinitionData> definitionOf = id => id == insuranceLike ? insurance : null;

            TabletopObjectId card = TrapFloorAbilityRules.FindSaveCard(
                r.T.Match, r.T.Template, r.Ability, definitionOf, player, r.T.Turn.CurrentRound);
            Assert.IsFalse(card.IsEmpty, "an Insurance card in the Console saves its holder");

            r.Hole(3, 3);
            TabletopObjectId hole = r.Tile(3, 3);
            Assert.IsTrue(r.Service.SaveFromCollapse(r.T.Match, r.T.Context(player), player, hole, card), "saved");
            Assert.IsTrue(r.Ability.IsSavedOnHole(player, hole));
            Assert.IsFalse(r.Service.SaveFromCollapse(r.T.Match, r.T.Context(player), player, hole, card), "never twice");
            Assert.AreNotEqual(card, TrapFloorAbilityRules.FindSaveCard(
                r.T.Match, r.T.Template, r.Ability, definitionOf, player, r.T.Turn.CurrentRound), "a used card saves no one again");
        }

        // ---------- Lasso ----------

        [Test]
        public void Lasso_ByATeammateWhoPlayedAnActionThisRound_IsRefused()
        {
            Rules r = Rules.Create(4);
            PlayerId active = r.T.Turn.ActivePlayerId;
            PlayerId holder = PlayerId.Empty;
            for (int i = 0; i < r.T.Players.Length && holder.IsEmpty; i++)
                if (TrapFloorAbilityRules.AreTeammates(r.T.Match, r.T.Template, active, r.T.Players[i])) holder = r.T.Players[i];
            Assert.IsFalse(holder.IsEmpty, "4 players: the turn player has a teammate");

            CardDefinitionData lasso = r.Card(TrapFloorAbilityResolutionService.LassoEffectMetadata);
            CardDefinitionData jump = r.Card(TrapFloorAbilityResolutionService.JumpEffectMetadata);
            Assert.IsTrue(TrapFloorShop.IsAction(jump), "Jump is an Action");
            List<TabletopObjectId> held = r.T.PaymentFromDeck(holder, r.T.PricedAbility().InputCost);
            r.T.StageInConsole(holder, held);
            TabletopObjectId lassoCard = held[0];
            ObjectDefinitionId lassoLike = r.T.Match.Cards[lassoCard].BaseState.DefinitionId;
            TabletopObjectId usedAction = r.Tile(5, 5); // any card of another kind stands for the Action the holder played
            ObjectDefinitionId actionLike = r.T.Match.Cards[usedAction].BaseState.DefinitionId;
            Assert.AreNotEqual(lassoLike, actionLike);
            Func<ObjectDefinitionId, CardDefinitionData> definitionOf =
                id => id == lassoLike ? lasso : id == actionLike ? jump : null;
            TrapFloorTurnService turns = new TrapFloorTurnService(
                r.T.Template, r.T.Turn, new ControllerInputHandService(), r.T.Feed, r.Ability);
            TrapFloorEffectExecutor exec = new TrapFloorEffectExecutor(
                r.Service, r.Ability, turns, r.T.Turn, r.T.Template, new Evidence(), definitionOf);
            TrapFloorUseAbilityCommand use = new TrapFloorUseAbilityCommand(
                r.T.Context(holder), lassoCard, r.T.Match.Cards[lassoCard].BaseState.ContainerId);

            TrapFloorAbilityActivationResult before = exec.UseAbility(r.T.Match, use);
            // (A stand-in card, so the rules refuse it later on its identity; what matters is that the holder rule passes.)
            Assert.AreNotEqual(TrapFloorAbilityActivationError.LassoNotAllowed, before.Error,
                "no Action yet: the holder rule does not refuse the Lasso");

            r.Ability.RecordAbilityActivation(usedAction, holder, r.T.Turn.CurrentRound);
            TrapFloorAbilityActivationResult after = exec.UseAbility(r.T.Match, use);
            Assert.IsFalse(after.Succeeded);
            Assert.AreEqual(TrapFloorAbilityActivationError.LassoNotAllowed, after.Error, "an Action this round: no Lasso");
        }
        // ---------- Arm and Disarm: rearms (owner, 2026-12-15) ----------

        [Test]
        public void Rearm_IsOnePerTrapDisarmed_UpTo1_TheEngineerUpTo2()
        {
            Assert.AreEqual(0, TrapFloorAbilityRules.RearmCount(0, false));
            Assert.AreEqual(0, TrapFloorAbilityRules.RearmCount(0, true), "no Trap disarmed: nothing rearmed");
            Assert.AreEqual(1, TrapFloorAbilityRules.RearmCount(1, false));
            Assert.AreEqual(1, TrapFloorAbilityRules.RearmCount(1, true), "the Engineer disarms 1: rearms at most 1");
            Assert.AreEqual(2, TrapFloorAbilityRules.RearmCount(2, true), "the Engineer disarms 2: rearms at most 2");
            Assert.AreEqual(1, TrapFloorAbilityRules.RearmCount(2, false));
        }

        // ---------- Insurance on a Spring or Crane (the path End Turn now takes) ----------

        private static Rules WithSpring(Func<Rules, TrapFloorCoordinate, bool> targetOk, out TabletopObjectId spring, out TrapFloorCoordinate target)
        {
            for (int seed = 11; seed < 120; seed++)
            {
                Rules r = Rules.Create(2, seed);
                foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> pair in r.T.Template.FloorCardIds)
                {
                    if (!r.T.Template.TryGetFloorCardState(r.T.Match, pair.Value, out TrapFloorFloorCardState floor)
                        || floor.Content.TrapEffect != TrapFloorTrapEffectCategory.SpringLaunch
                        || !floor.Content.LaunchDirection.HasValue)
                        continue;
                    int x = pair.Key.X, y = pair.Key.Y;
                    switch (floor.Content.LaunchDirection.Value)
                    {
                        case TrapFloorBlindMovementDirection.Up: y += 1; break;
                        case TrapFloorBlindMovementDirection.Down: y -= 1; break;
                        case TrapFloorBlindMovementDirection.Left: x -= 1; break;
                        default: x += 1; break;
                    }

                    if (!targetOk(r, new TrapFloorCoordinate(x, y))) continue;
                    spring = pair.Value;
                    target = new TrapFloorCoordinate(x, y);
                    return r;
                }
            }

            Assert.Fail("no seed between 11 and 119 deals that Spring");
            spring = TabletopObjectId.Empty;
            target = default;
            return null;
        }

        [Test]
        public void Insurance_SavesFromASpringOntoAHole_ThroughTheEffectExecutor_ElseThePlayerFalls()
        {
            foreach (bool insured in new[] { true, false })
            {
                Rules r = WithSpring((t, at) => TrapFloorAbilityRules.IsOnGrid(t.T.Template, at.X, at.Y), out TabletopObjectId spring, out TrapFloorCoordinate target);
                PlayerId player = r.T.Turn.ActivePlayerId;
                TabletopObjectId card = TabletopObjectId.Empty;
                Func<ObjectDefinitionId, CardDefinitionData> definitionOf = insured ? r.GiveInsurance(player, out card) : null;
                r.Hole(target.X, target.Y);
                r.Land(spring);

                TrapFloorLaunchResult result = r.Executor(definitionOf).LaunchTrap(
                    r.T.Match, new TrapFloorLaunchTrapCommand(r.T.Context(player), spring));
                Assert.IsTrue(result.Succeeded, result.Error.ToString());
                if (insured)
                {
                    Assert.AreEqual(card, result.SavedByCardId, "Insurance saved them");
                    Assert.IsFalse(result.IsEliminated);
                    Assert.AreNotEqual(TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound, r.T.Turn.GetPlayerState(player));
                    Assert.IsTrue(r.Ability.HasActivationOf(card), "the card is used");
                }
                else
                {
                    Assert.IsTrue(result.IsEliminated, "no Insurance: the Spring drops them into the hole");
                    Assert.IsTrue(result.SavedByCardId.IsEmpty);
                }
            }
        }

        [Test]
        public void Insurance_DoesNotSaveFromASpringOffTheFloor()
        {
            Rules r = WithSpring((t, at) => !TrapFloorAbilityRules.IsOnGrid(t.T.Template, at.X, at.Y), out TabletopObjectId spring, out _);
            PlayerId player = r.T.Turn.ActivePlayerId;
            Func<ObjectDefinitionId, CardDefinitionData> definitionOf = r.GiveInsurance(player, out TabletopObjectId card);
            r.Land(spring);
            TrapFloorLaunchResult result = r.Executor(definitionOf).LaunchTrap(
                r.T.Match, new TrapFloorLaunchTrapCommand(r.T.Context(player), spring));
            Assert.IsTrue(result.Succeeded, result.Error.ToString());
            Assert.IsTrue(result.IsEliminated, "off the floor is not a hole: Insurance does not apply");
            Assert.IsFalse(r.Ability.HasActivationOf(card), "the card is not used");
        }

        [Test]
        public void Insurance_DoesNotSaveFromAnEliminatingTrap()
        {
            Rules r = null;
            TabletopObjectId trap = TabletopObjectId.Empty;
            for (int seed = 11; seed < 120 && trap.IsEmpty; seed++)
            {
                r = Rules.Create(2, seed);
                foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> pair in r.T.Template.FloorCardIds)
                {
                    if (r.T.Template.TryGetFloorCardState(r.T.Match, pair.Value, out TrapFloorFloorCardState floor)
                        && floor.Content.Category == TrapFloorFloorContentCategory.Trap
                        && floor.Content.TrapEffect == TrapFloorTrapEffectCategory.EliminateForCurrentRound
                        && !floor.Content.IsLaunchTrap)
                    {
                        trap = pair.Value;
                        break;
                    }
                }
            }

            Assert.IsFalse(trap.IsEmpty, "no seed deals an eliminating Trap");
            PlayerId player = r.T.Turn.ActivePlayerId;
            Func<ObjectDefinitionId, CardDefinitionData> definitionOf = r.GiveInsurance(player, out TabletopObjectId card);
            r.Land(trap);
            r.Executor(definitionOf).ApplyTrap(r.T.Match, new TrapFloorApplyTrapCommand(r.T.Context(player), trap));
            Assert.AreEqual(TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound, r.T.Turn.GetPlayerState(player),
                "Insurance is for falling onto a hole, not for this Trap");
            Assert.IsFalse(r.Ability.HasActivationOf(card), "the card is not used");
        }

        // ---------- Two saves in one collapse, and the discard queue ----------

        [Test]
        public void OneCollapse_SavesTwoPlayers_BothCardsAreUsed_AndBothAreDiscarded()
        {
            Rules r = Rules.Create(3);
            PlayerId a = r.T.Players[1], b = r.T.Players[2];
            // Two different cards (stand-ins: the rules need only each card's identity here).
            TabletopObjectId cardA = r.Tile(1, 1), cardB = r.Tile(2, 1);
            r.Hole(3, 3);
            TabletopObjectId hole = r.Tile(3, 3);
            Assert.IsTrue(r.Service.SaveFromCollapse(r.T.Match, r.T.Context(a), a, hole, cardA));
            Assert.IsTrue(r.Service.SaveFromCollapse(r.T.Match, r.T.Context(b), b, hole, cardB));

            TrapFloorUsedAbilityDiscards discards = new TrapFloorUsedAbilityDiscards();
            discards.Queue(cardA, r.T.Match.Id, 0);
            discards.Queue(cardB, r.T.Match.Id, 0);
            Assert.IsTrue(discards.TryTake(r.T.Match.Id, 0, r.Ability, out TabletopObjectId first));
            Assert.IsTrue(discards.TryTake(r.T.Match.Id, 0, r.Ability, out TabletopObjectId second));
            CollectionAssert.AreEquivalent(new[] { cardA, cardB }, new[] { first, second }, "both used cards go to the discard pile");
            Assert.IsFalse(discards.TryTake(r.T.Match.Id, 0, r.Ability, out _));
        }

        [Test]
        public void QueuedDiscard_NeverActsInAnotherMatch_OrFloor_OrAfterItsUseWasUndone_AndOnlyOnce()
        {
            Rules r = Rules.Create();
            PlayerId player = r.T.Players[0];
            TabletopObjectId used = r.Tile(1, 1), notUsed = r.Tile(2, 1);
            r.Ability.RecordAbilityActivation(used, player, r.T.Turn.CurrentRound);
            MatchId other = new MatchId(Guid.NewGuid());
            TrapFloorUsedAbilityDiscards discards = new TrapFloorUsedAbilityDiscards();

            discards.Queue(used, other, 0);
            Assert.IsFalse(discards.TryTake(r.T.Match.Id, 0, r.Ability, out _), "queued in another match");
            discards.Queue(used, r.T.Match.Id, 1);
            Assert.IsFalse(discards.TryTake(r.T.Match.Id, 0, r.Ability, out _), "queued on another floor");
            discards.Queue(notUsed, r.T.Match.Id, 0);
            Assert.IsFalse(discards.TryTake(r.T.Match.Id, 0, r.Ability, out _), "its use is not recorded (taken back by Undo)");
            Assert.AreEqual(0, discards.Count, "stale entries are dropped");

            discards.Queue(used, r.T.Match.Id, 0);
            discards.Queue(used, r.T.Match.Id, 0);
            Assert.IsTrue(discards.TryTake(r.T.Match.Id, 0, r.Ability, out TabletopObjectId card));
            Assert.AreEqual(used, card);
            Assert.IsFalse(discards.TryTake(r.T.Match.Id, 0, r.Ability, out _), "queued twice, discarded once");
        }
        // ---------- Spent Insurance (owner, 2026-12-15) ----------

        [Test]
        public void SpentInsurance_SavesNoOneAgainInALaterRound_UntilThatCardIsBoughtAgain()
        {
            Rules r = Rules.Create();
            PlayerId player = r.T.Players[0];
            Func<ObjectDefinitionId, CardDefinitionData> definitionOf = r.GiveInsurance(player, out _);
            int round = r.T.Turn.CurrentRound;
            TabletopObjectId card = TrapFloorAbilityRules.FindSaveCard(r.T.Match, r.T.Template, r.Ability, definitionOf, player, round);
            Assert.IsFalse(card.IsEmpty);
            TrapFloorSessionStateSnapshot before = TrapFloorSessionStateSnapshot.Capture(
                r.T.Feed, new TrapFloorObjectiveState(r.T.Match.Id, 1), r.Collapse, r.T.Turn, r.Ability);

            r.Hole(3, 3);
            Assert.IsTrue(r.Service.SaveFromCollapse(r.T.Match, r.T.Context(player), player, r.Tile(3, 3), card));
            Assert.IsTrue(r.Ability.IsSpentSaveCard(card));
            Assert.AreNotEqual(card, TrapFloorAbilityRules.FindSaveCard(r.T.Match, r.T.Template, r.Ability, definitionOf, player, round + 1),
                "still in the hand next round: spent, it saves no one");

            TrapFloorSessionStateSnapshot after = TrapFloorSessionStateSnapshot.Capture(
                r.T.Feed, new TrapFloorObjectiveState(r.T.Match.Id, 1), r.Collapse, r.T.Turn, r.Ability);
            Assert.IsTrue(after.Restore().AbilityResolution.IsSpentSaveCard(card), "the mark goes with the rules state (sync, rejoin)");
            Assert.IsFalse(before.Restore().AbilityResolution.IsSpentSaveCard(card), "Undo of the save takes the mark back");

            r.Ability.NoteCardBought(card);
            Assert.IsFalse(r.Ability.IsSpentSaveCard(card));
            Assert.AreEqual(card, TrapFloorAbilityRules.FindSaveCard(r.T.Match, r.T.Template, r.Ability, definitionOf, player, round + 1),
                "bought again: usable again");
        }

        [Test]
        public void LassoSaveFromACollapse_DoesNotMarkTheLassoAsASpentInsurance()
        {
            Rules r = Rules.Create(2);
            PlayerId player = r.T.Players[0], holder = r.T.Players[1];
            TabletopObjectId lasso = r.Tile(1, 1);
            r.Hole(3, 3);
            Assert.IsTrue(r.Service.SaveFromCollapse(r.T.Match, r.T.Context(player), player, r.Tile(3, 3), lasso, holder));
            Assert.IsFalse(r.Ability.IsSpentSaveCard(lasso));
        }
        [Test]
        public void SpentInsurance_IsInTheRulesStateCheck_TheSameOnEveryTableThatAgrees()
        {
            Rules r = Rules.Create(2);
            PlayerId player = r.T.Players[0];
            TabletopObjectId cardA = r.Tile(1, 1), cardB = r.Tile(2, 1);
            Assert.AreEqual(0UL, r.Ability.SpentSaveCardsHash(), "nothing spent");

            r.Hole(3, 3);
            Assert.IsTrue(r.Service.SaveFromCollapse(r.T.Match, r.T.Context(player), player, r.Tile(3, 3), cardA));
            ulong oneSpent = r.Ability.SpentSaveCardsHash();
            Assert.AreNotEqual(0UL, oneSpent, "a table that missed the save differs");

            TrapFloorSessionStateSnapshot sent = TrapFloorSessionStateSnapshot.Capture(
                r.T.Feed, new TrapFloorObjectiveState(r.T.Match.Id, 1), r.Collapse, r.T.Turn, r.Ability);
            Assert.AreEqual(oneSpent, sent.Restore().AbilityResolution.SpentSaveCardsHash(), "a table given the rules state agrees");

            r.Ability.MarkSpentSaveCard(cardB);
            TrapFloorAbilityResolutionState otherOrder = sent.Restore().AbilityResolution;
            otherOrder.MarkSpentSaveCard(cardB);
            Assert.AreEqual(r.Ability.SpentSaveCardsHash(), otherOrder.SpentSaveCardsHash(), "the same cards in another order");

            r.Ability.NoteCardBought(cardA);
            Assert.AreNotEqual(otherOrder.SpentSaveCardsHash(), r.Ability.SpentSaveCardsHash(), "a table that missed the purchase differs");
        }
    }
}
