using System;
using System.Collections.Generic;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.GameTemplates.Definitions;
using ConsoleCards.Games.TrapFloor;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// 2026-12-20 (owner: "all traps, all ability cards, all friend cards should be tested ... their effects", Free for
    /// all and Team Play): every Trap, Ability and Keys/Exits rule not covered elsewhere, on the game's own rules
    /// services, authored cards and a seeded table. Covered elsewhere: Crane and Sticky (TrapLifecycleTests), Run, Jump,
    /// Insurance and Lasso (AbilityCardRulesTests), the failed floor (FloorOutcomeTests), the Grand Exit never
    /// collapsing (FloorProgressionTests). Friends: Overcharged, Mystery Box, Call-A-Friend, The Bargain and
    /// Buddy Boots. Pure; no scene, no network.
    /// </summary>
    public sealed class CardSweepTests
    {
        private const string TeamOnlyTag = "team-only"; // TrapFloorCartridge.TeamOnlyTag

        private sealed class Evidence : ITrapFloorEffectEvidence
        {
            public bool IsSurvivalEndgame => false;
            public bool IsEscaped(PlayerId player) => false;
            public bool StandsOnHoleOrOffFloor(PlayerId player) => false;
            public bool IsStuckWithoutKey(PlayerId player) => false;
            public bool CannotEscape(PlayerId player) => false;
            public bool StandsOnFloorCard(PlayerId player, TabletopObjectId floorCardId) => false;
        }

        private sealed class Rig
        {
            public TrapFloorTestTable T;
            public TrapFloorAbilityResolutionState Ability;
            public TrapFloorAbilityResolutionService Service;
            public TrapFloorCollapseState Collapse;
            public TrapFloorTurnService Turns;
            public TrapFloorRevealFloorUseCase Reveal;
            public TrapFloorEffectExecutor Exec;

            public PlayerId Active => T.Turn.ActivePlayerId;

            public static Rig Create(int players, int seed, TrapFloorFloorRecipe recipe = null)
            {
                Rig r = new Rig { T = TrapFloorTestTable.Create(players, seed, null, 0, recipe) };
                r.Ability = new TrapFloorAbilityResolutionState(r.T.Match.Id);
                r.Collapse = new TrapFloorCollapseState(r.T.Match.Id, r.T.Template.FloorCardIds.Count);
                r.Service = new TrapFloorAbilityResolutionService(r.Ability, r.T.Turn, r.T.Feed, r.T.Template, r.Collapse);
                r.Turns = new TrapFloorTurnService(r.T.Template, r.T.Turn, new ControllerInputHandService(), r.T.Feed, r.Ability);
                r.Reveal = new TrapFloorRevealFloorUseCase(r.T.Template, r.T.Feed, r.Collapse, r.Ability, r.T.Turn);
                r.Exec = new TrapFloorEffectExecutor(r.Service, r.Ability, r.Turns, r.T.Turn, r.T.Template, new Evidence(), r.DefinitionOf);
                return r;
            }

            // This table's own card text for a card's definition (as the game reads it).
            public CardDefinitionData DefinitionOf(ObjectDefinitionId id)
            {
                for (int i = 0; i < T.Game.Cards.Count; i++)
                    if (ObjectDefinitionId.TryParse(T.Game.Cards[i].StableId, out ObjectDefinitionId parsed) && parsed == id)
                        return T.Game.Cards[i];
                return null;
            }

            public TrapFloorFloorContentDefinition Content(TabletopObjectId tile)
            {
                Assert.IsTrue(T.Template.TryGetFloorCardState(T.Match, tile, out TrapFloorFloorCardState floor));
                return floor.Content;
            }

            public bool IsFaceUp(TabletopObjectId tile)
            {
                Assert.IsTrue(T.Template.TryGetFloorCardState(T.Match, tile, out TrapFloorFloorCardState floor));
                return floor.IsRevealed;
            }

            public TrapFloorCoordinate At(TabletopObjectId tile)
            {
                Assert.IsTrue(T.Template.TryGetFloorCardState(T.Match, tile, out TrapFloorFloorCardState floor));
                return floor.Coordinate;
            }

            public TabletopObjectId TileAt(TrapFloorCoordinate at) =>
                T.Template.TryGetFloorCardId(at, out TabletopObjectId id) ? id : TabletopObjectId.Empty;

            public List<TabletopObjectId> Tiles(Func<TrapFloorFloorContentDefinition, bool> match)
            {
                List<TabletopObjectId> found = new List<TabletopObjectId>();
                foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> pair in T.Template.FloorCardIds)
                    if (T.Template.TryGetFloorCardState(T.Match, pair.Value, out TrapFloorFloorCardState floor) && match(floor.Content))
                        found.Add(pair.Value);
                found.Sort((a, b) => string.CompareOrdinal(a.ToString(), b.ToString())); // the same order on every run
                return found;
            }

            public TabletopObjectId First(Func<TrapFloorFloorContentDefinition, bool> match)
            {
                List<TabletopObjectId> found = Tiles(match);
                return found.Count == 0 ? TabletopObjectId.Empty : found[0];
            }

            public void TurnFaceUp(TabletopObjectId tile) => T.Match.Cards[tile].SetFace(CardFace.FaceUp);

            // The turn player lands on the tile: the landing reveal (a Trap there waits).
            public void Land(PlayerId who, TabletopObjectId tile)
            {
                TrapFloorRevealFloorResult result = Reveal.Execute(T.Match, new TrapFloorRevealFloorCommand(T.Context(who), tile));
                Assert.IsTrue(result.Succeeded, $"the landing reveal was refused ({result.Error})");
            }

            // The player's pawn stands on the tile (its pose is the tile's place), as after a move.
            public void Stand(PlayerId who, TabletopObjectId tile)
            {
                PawnState pawn = T.Match.Pawns[T.SetupOf(who).PawnId];
                TabletopPose pose = pawn.BaseState.Pose;
                pawn.BaseState.SetPose(new TabletopPose(T.Match.Cards[tile].BaseState.Pose.Position, pose.RotationDegrees, pose.Layer, pose.LocalOrder));
            }

            // A real Ability card of this kind from the Ability deck, put into the owner's Console (Empty: none dealt).
            public TabletopObjectId PutInConsole(PlayerId owner, string effectMetadata)
            {
                ContainerState deck = T.Match.Containers[T.Template.AbilityDeckId];
                for (int i = 0; i < deck.Count; i++)
                {
                    TabletopObjectId id = deck.GetObjectAt(i);
                    CardDefinitionData definition = DefinitionOf(T.Match.Cards[id].BaseState.DefinitionId);
                    if (definition == null || !string.Equals(definition.EffectMetadata, effectMetadata, StringComparison.OrdinalIgnoreCase))
                        continue;
                    TrapFloorPlayerSetupDefinition setup = T.SetupOf(owner);
                    ContainerState slot = T.Match.Containers[setup.SideSlotContainerIds[0]];
                    Assert.IsTrue(new ContainerTransferService().MoveBetweenContainers(T.Match.Cards[id].BaseState, deck, slot).Succeeded,
                        "the Ability could not be put in the Console");
                    return id;
                }

                return TabletopObjectId.Empty;
            }

            // A Friend floor tile of this kind, taken and put into the owner's Console (Empty: not on this floor).
            public TabletopObjectId PutFriendInConsole(PlayerId owner, string effectMetadata)
            {
                foreach (KeyValuePair<TrapFloorCoordinate, TabletopObjectId> pair in T.Template.FloorCardIds)
                {
                    CardDefinitionData definition = DefinitionOf(T.Match.Cards[pair.Value].BaseState.DefinitionId);
                    if (definition == null || !string.Equals(definition.EffectMetadata, effectMetadata, StringComparison.OrdinalIgnoreCase))
                        continue;
                    ContainerState slot = T.Match.Containers[T.SetupOf(owner).SideSlotContainerIds[0]];
                    Assert.IsTrue(new ContainerTransferService().PlaceIntoContainer(T.Match.Cards[pair.Value].BaseState, slot).Succeeded,
                        "the Friend could not be put in the Console");
                    return pair.Value;
                }

                return TabletopObjectId.Empty;
            }

            // Moves Console Cards from the top of the player's Controller deck into their hand.
            public void DealToHand(PlayerId player, int count)
            {
                TrapFloorPlayerSetupDefinition setup = T.SetupOf(player);
                ContainerState deck = T.Match.Containers[setup.ControllerDeckId];
                ContainerState hand = T.Match.Containers[setup.HandContainerId];
                for (int i = 0; i < count; i++)
                    Assert.IsTrue(new ContainerTransferService().MoveBetweenContainers(
                        T.Match.Cards[deck.GetObjectAt(deck.Count - 1)].BaseState, deck, hand).Succeeded, "deal");
            }

            public int HandCount(PlayerId player) => T.Match.Containers[T.SetupOf(player).HandContainerId].Count;

            public TrapFloorAbilityActivationResult Use(
                PlayerId who, TabletopObjectId card, TabletopObjectId[] tiles = null, TabletopObjectId[] rearm = null,
                PlayerId target = default, TabletopObjectId[] give = null) =>
                Exec.UseAbility(T.Match, new TrapFloorUseAbilityCommand(
                    T.Context(who), card, T.Match.Cards[card].BaseState.ContainerId, tiles, rearm, target, give));

            public TrapFloorTrapResolutionRecord Record(TabletopObjectId tile)
            {
                Assert.IsTrue(Ability.TryGetTrap(tile, out TrapFloorTrapResolutionRecord record), "a Trap record for that tile");
                return record;
            }
        }

        private static bool IsTrap(TrapFloorFloorContentDefinition c) => c.Category == TrapFloorFloorContentCategory.Trap;

        private static Func<TrapFloorFloorContentDefinition, bool> Trap(TrapFloorTrapEffectCategory effect) =>
            c => c.Category == TrapFloorFloorContentCategory.Trap && c.TrapEffect == effect && c.HasSupportedAssistedTrapEffect;

        private static bool IsKey(TrapFloorFloorContentDefinition c) => c.Category == TrapFloorFloorContentCategory.Key;

        private static bool HasTag(CardDefinitionData card, string tag)
        {
            if (card == null || card.Tags == null) return false;
            for (int i = 0; i < card.Tags.Count; i++)
                if (string.Equals(card.Tags[i], tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // The first seeded table (2 players unless said) where the setup holds; Inconclusive if none of 40 seeds has it.
        private static Rig Dealing(Func<Rig, bool> wanted, int players = 2, TrapFloorFloorRecipe recipe = null)
        {
            for (int seed = 11; seed < 51; seed++)
            {
                Rig r = Rig.Create(players, seed, recipe);
                if (wanted(r)) return r;
            }

            Assert.Inconclusive("no seeded table has that setup");
            return null;
        }

        private static IEnumerable<TrapFloorCoordinate> Neighbours(TrapFloorCoordinate c)
        {
            yield return new TrapFloorCoordinate(c.X + 1, c.Y);
            yield return new TrapFloorCoordinate(c.X - 1, c.Y);
            yield return new TrapFloorCoordinate(c.X, c.Y + 1);
            yield return new TrapFloorCoordinate(c.X, c.Y - 1);
        }

        // ---------- Insurance and Lasso: Team Play only (rules v1.151126; owner, 2026-12-20) ----------

        [Test]
        public void InsuranceAndLasso_AreDealtInTeamPlay_AndNeverInFreeForAll()
        {
            TrapFloorFloorRecipe freeForAll = new TrapFloorFloorRecipe(3, 4, true, 1, 1d, 1d, 1d, null, TeamOnlyTag, true);
            TrapFloorFloorRecipe teamPlay = new TrapFloorFloorRecipe(3, 3, true, 1, 1d, 1d, 1d, null, null, false);
            for (int seed = 11; seed < 16; seed++)
            {
                Rig ffa = Rig.Create(4, seed, freeForAll);
                foreach (KeyValuePair<TabletopObjectId, CardInstanceState> pair in ffa.T.Match.Cards)
                {
                    CardDefinitionData definition = ffa.DefinitionOf(pair.Value.BaseState.DefinitionId);
                    Assert.IsFalse(HasTag(definition, TeamOnlyTag),
                        $"Free for all (seed {seed}) dealt {definition?.DisplayName}, a Team Play only card");
                }
            }

            Rig team = Rig.Create(4, 11, teamPlay);
            int insurance = 0, lasso = 0;
            foreach (KeyValuePair<TabletopObjectId, CardInstanceState> pair in team.T.Match.Cards)
            {
                CardDefinitionData definition = team.DefinitionOf(pair.Value.BaseState.DefinitionId);
                if (definition == null) continue;
                if (definition.EffectMetadata == TrapFloorAbilityResolutionService.InsuranceEffectMetadata) insurance++;
                if (definition.EffectMetadata == TrapFloorAbilityResolutionService.LassoEffectMetadata) lasso++;
            }

            Assert.Greater(insurance, 0, "Team Play deals Insurance (Ability deck or floor)");
            Assert.Greater(lasso, 0, "Team Play deals Lasso (Ability deck or floor)");
        }

        // ---------- Arm and Disarm: the player rearms by hand (owner, 2026-12-20) ----------

        // A face-down Trap with a Trap next to it (turned face up: triggered) and a non-Trap next to that triggered one.
        private static bool ArmAndDisarmSetup(Rig r, out TabletopObjectId disarm, out TabletopObjectId triggered, out TabletopObjectId notTrap)
        {
            disarm = triggered = notTrap = TabletopObjectId.Empty;
            foreach (TabletopObjectId b in r.Tiles(IsTrap))
            {
                foreach (TrapFloorCoordinate n in Neighbours(r.At(b)))
                {
                    TabletopObjectId a = r.TileAt(n);
                    if (a.IsEmpty || !IsTrap(r.Content(a))) continue;
                    foreach (TrapFloorCoordinate m in Neighbours(n))
                    {
                        TabletopObjectId c = r.TileAt(m);
                        if (c.IsEmpty || c == b || IsTrap(r.Content(c))) continue;
                        disarm = b;
                        triggered = a;
                        notTrap = c;
                        return true;
                    }
                }
            }

            return false;
        }

        private static Rig ArmAndDisarmRig(out TabletopObjectId card, out TabletopObjectId disarm, out TabletopObjectId triggered,
            out TabletopObjectId notTrap)
        {
            TabletopObjectId d = default, t = default, n = default, c = default;
            Rig rig = Dealing(r =>
            {
                if (!ArmAndDisarmSetup(r, out d, out t, out n)) return false;
                c = r.PutInConsole(r.Active, TrapFloorAbilityResolutionService.DisarmEffectMetadata);
                return !c.IsEmpty;
            });
            rig.TurnFaceUp(t);
            card = c;
            disarm = d;
            triggered = t;
            notTrap = n;
            return rig;
        }

        [Test]
        public void ArmAndDisarm_NoRearmClicked_DisarmsTheTrap_AndRearmsNothing()
        {
            Rig r = ArmAndDisarmRig(out TabletopObjectId card, out TabletopObjectId disarm, out TabletopObjectId triggered, out _);
            TrapFloorAbilityActivationResult result = r.Use(r.Active, card, new[] { disarm }, null);
            Assert.IsTrue(result.Succeeded, $"used ({result.Error})");
            CollectionAssert.AreEqual(new[] { disarm }, result.Tiles.Disarmed, "the picked Trap is disarmed");
            Assert.AreEqual(0, result.Tiles.Rearmed.Count, "no automatic rearm any more");
            Assert.IsTrue(r.IsFaceUp(triggered), "the triggered Trap stays face up");
            Assert.IsTrue(r.IsFaceUp(disarm), "the disarmed Trap is face up");
        }

        [Test]
        public void ArmAndDisarm_TheClickedTriggeredTrapNextToIt_IsRearmedFaceDown()
        {
            Rig r = ArmAndDisarmRig(out TabletopObjectId card, out TabletopObjectId disarm, out TabletopObjectId triggered, out _);
            List<TabletopObjectId> lit = new List<TabletopObjectId>();
            TrapFloorAbilityRules.RearmCandidatesNextTo(r.T.Match, r.T.Template, r.Collapse, r.Ability, new[] { disarm }, new[] { disarm }, null, lit);
            CollectionAssert.Contains(lit, triggered, "the triggered Trap next to the picked tile lights up");

            TrapFloorAbilityActivationResult result = r.Use(r.Active, card, new[] { disarm }, new[] { triggered });
            Assert.IsTrue(result.Succeeded, $"used ({result.Error})");
            CollectionAssert.AreEqual(new[] { triggered }, result.Tiles.Rearmed);
            Assert.IsFalse(r.IsFaceUp(triggered), "rearmed: face down again");
            Assert.IsTrue(r.Ability.IsRearmed(triggered), "it triggers again when a pawn lands on it");
            Assert.IsTrue(r.Ability.IsDisarmed(disarm));
        }

        [Test]
        public void ArmAndDisarm_ARearmClickThatIsNotNextToTheDisarmedTile_IsIgnored()
        {
            Rig r = ArmAndDisarmRig(out TabletopObjectId card, out TabletopObjectId disarm, out TabletopObjectId triggered, out _);
            TabletopObjectId far = TabletopObjectId.Empty;
            foreach (TabletopObjectId t in r.Tiles(IsTrap))
            {
                if (t == disarm || t == triggered || TrapFloorAbilityRules.Distance(r.At(t), r.At(disarm)) <= 1) continue;
                far = t;
                break;
            }

            if (far.IsEmpty) Assert.Inconclusive("no Trap far from the picked tile");
            r.TurnFaceUp(far);
            TrapFloorAbilityActivationResult result = r.Use(r.Active, card, new[] { disarm }, new[] { far });
            Assert.IsTrue(result.Succeeded, $"used ({result.Error})");
            Assert.AreEqual(0, result.Tiles.Rearmed.Count, "the table refuses a rearm that is not next to the disarmed tile");
            Assert.IsTrue(r.IsFaceUp(far));
        }

        [Test]
        public void ArmAndDisarm_OnATileThatIsNotATrap_DoesNothing_EvenWithARearmClicked()
        {
            Rig r = ArmAndDisarmRig(out TabletopObjectId card, out _, out TabletopObjectId triggered, out TabletopObjectId notTrap);
            bool wasFaceUp = r.IsFaceUp(notTrap);
            TrapFloorAbilityActivationResult result = r.Use(r.Active, card, new[] { notTrap }, new[] { triggered });
            Assert.IsTrue(result.Succeeded, $"used: the turn is spent ({result.Error})");
            Assert.AreEqual(0, result.Tiles.Disarmed.Count, "not a Trap: nothing disarmed");
            CollectionAssert.AreEqual(new[] { notTrap }, result.Tiles.NotTrap);
            Assert.AreEqual(0, result.Tiles.Rearmed.Count, "nothing disarmed, so nothing rearmed");
            Assert.IsTrue(r.IsFaceUp(triggered), "the triggered Trap stays face up");
            Assert.AreEqual(wasFaceUp, r.IsFaceUp(notTrap), "a non-Trap tile is not turned over");
        }

        [Test]
        public void ArmAndDisarm_AFaceUpTriggeredTrap_CannotBeTheTileDisarmed()
        {
            // Owner, 2026-12-20: only a face-down tile is disarmed; a face-up triggered Trap is for rearming.
            Rig r = ArmAndDisarmRig(out TabletopObjectId card, out _, out TabletopObjectId triggered, out _);
            TrapFloorAbilityActivationResult result = r.Use(r.Active, card, new[] { triggered }, null);
            Assert.IsFalse(result.Succeeded, "refused");
            Assert.AreEqual(TrapFloorAbilityActivationError.NoTargetChosen, result.Error);
            Assert.IsFalse(r.Ability.IsDisarmed(triggered));
        }

        // ---------- Traps ----------

        [Test]
        public void SlowTrap_Applied_IsMinus1MoveNextRound_Only()
        {
            Rig r = Dealing(x => !x.First(Trap(TrapFloorTrapEffectCategory.SlowNextRound)).IsEmpty);
            TabletopObjectId slow = r.First(Trap(TrapFloorTrapEffectCategory.SlowNextRound));
            PlayerId me = r.Active;
            int round = r.T.Turn.CurrentRound;
            r.Land(me, slow);
            Assert.IsTrue(r.Record(slow).IsPending, "the Slow Trap waits for the player");
            Assert.IsTrue(r.Exec.ApplyTrap(r.T.Match, new TrapFloorApplyTrapCommand(r.T.Context(me), slow)).Succeeded, "Apply");
            Assert.IsFalse(r.Ability.TryGetSlowStatus(me, round, out _), "not this round");
            Assert.IsTrue(r.Ability.TryGetSlowStatus(me, round + 1, out TrapFloorSlowStatusState status), "next round");
            Assert.AreEqual(-1, status.MovementModifier, "-1 move");
        }

        [Test]
        public void BlindTrap_Applied_IsBlindNextRound_Only()
        {
            Rig r = Dealing(x => !x.First(Trap(TrapFloorTrapEffectCategory.BlindNextRound)).IsEmpty);
            TabletopObjectId blind = r.First(Trap(TrapFloorTrapEffectCategory.BlindNextRound));
            PlayerId me = r.Active;
            int round = r.T.Turn.CurrentRound;
            r.Land(me, blind);
            Assert.IsTrue(r.Exec.ApplyTrap(r.T.Match, new TrapFloorApplyTrapCommand(r.T.Context(me), blind)).Succeeded, "Apply");
            Assert.IsFalse(r.Ability.TryGetBlindStatus(me, round, out _), "not this round");
            Assert.IsTrue(r.Ability.TryGetBlindStatus(me, round + 1, out _), "next round: no Console Cards, the d4 picks the way");
        }

        [Test]
        public void FallTrap_Applied_PutsThePlayerOutForTheFloor()
        {
            Rig r = Dealing(x => !x.First(Trap(TrapFloorTrapEffectCategory.EliminateForCurrentRound)).IsEmpty);
            TabletopObjectId fall = r.First(Trap(TrapFloorTrapEffectCategory.EliminateForCurrentRound));
            PlayerId me = r.Active;
            r.Land(me, fall);
            Assert.IsTrue(r.Exec.ApplyTrap(r.T.Match, new TrapFloorApplyTrapCommand(r.T.Context(me), fall)).Succeeded, "Apply");
            Assert.AreEqual(TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound, r.T.Turn.GetPlayerState(me), "out for this floor");
            Assert.AreNotEqual(me, r.T.Turn.ActivePlayerId, "the turn has passed on");
        }

        [Test]
        public void SpringTrap_Launch_OwesAMoveOf1TileInItsOwnDirection()
        {
            // A Spring away from the floor's edge, so the tile it points at is on the floor.
            Func<Rig, TabletopObjectId> inner = x =>
            {
                foreach (TabletopObjectId s in x.Tiles(Trap(TrapFloorTrapEffectCategory.SpringLaunch)))
                {
                    TrapFloorCoordinate c = x.At(s);
                    if (c.X > 1 && c.Y > 1 && c.X < x.T.Template.GridColumns && c.Y < x.T.Template.GridRows) return s;
                }

                return TabletopObjectId.Empty;
            };
            Rig r = Dealing(x => !inner(x).IsEmpty);
            TabletopObjectId spring = inner(r);
            TrapFloorBlindMovementDirection? way = r.Content(spring).LaunchDirection;
            Assert.IsTrue(way.HasValue, "a Spring has a direction");
            PlayerId me = r.Active;
            r.Land(me, spring);
            Assert.IsTrue(r.Exec.LaunchTrap(r.T.Match, new TrapFloorLaunchTrapCommand(r.T.Context(me), spring)).Succeeded, "Launch");
            TrapFloorTrapResolutionRecord record = r.Record(spring);
            Assert.IsTrue(record.IsMoveOwed, "the pawn's move is owed until it lands");
            TrapFloorCoordinate from = r.At(spring), to = r.At(record.LaunchTargetFloorCardId);
            Assert.AreEqual(1, TrapFloorAbilityRules.Distance(from, to), "1 tile");
            bool vertical = way.Value == TrapFloorBlindMovementDirection.Up || way.Value == TrapFloorBlindMovementDirection.Down;
            Assert.AreEqual(vertical, from.X == to.X, $"{way.Value}: along its own axis");
        }

        [Test]
        public void ShieldAndDodge_AnswerTheWaitingTrap()
        {
            // Shield: the waiting Trap is stopped.
            Rig r = Dealing(x => !x.First(Trap(TrapFloorTrapEffectCategory.SlowNextRound)).IsEmpty
                && !x.PutInConsole(x.Active, TrapFloorAbilityResolutionService.ShieldEffectMetadata).IsEmpty);
            TabletopObjectId slow = r.First(Trap(TrapFloorTrapEffectCategory.SlowNextRound));
            TabletopObjectId shield = r.T.Match.Containers[r.T.SetupOf(r.Active).SideSlotContainerIds[0]].GetObjectAt(0);
            PlayerId me = r.Active;
            r.Land(me, slow);
            TrapFloorAbilityActivationResult shielded = r.Use(me, shield);
            Assert.IsTrue(shielded.Succeeded, $"Shield ({shielded.Error})");
            Assert.AreEqual(TrapFloorTrapResolutionDisposition.Shielded, r.Record(slow).Disposition, "Shield stops the Trap");
            Assert.IsFalse(r.Ability.TryGetSlowStatus(me, r.T.Turn.CurrentRound + 1, out _), "no Slow next round");

            // Dodge: the Trap is dodged and the tiles next to the pawn light up.
            Rig d = Dealing(x => !x.First(Trap(TrapFloorTrapEffectCategory.SlowNextRound)).IsEmpty
                && !x.PutInConsole(x.Active, TrapFloorAbilityResolutionService.DodgeEffectMetadata).IsEmpty);
            TabletopObjectId slow2 = d.First(Trap(TrapFloorTrapEffectCategory.SlowNextRound));
            TabletopObjectId dodge = d.T.Match.Containers[d.T.SetupOf(d.Active).SideSlotContainerIds[0]].GetObjectAt(0);
            PlayerId mover = d.Active;
            d.Stand(mover, slow2);
            d.Land(mover, slow2);
            TrapFloorAbilityActivationResult dodged = d.Use(mover, dodge);
            Assert.IsTrue(dodged.Succeeded, $"Dodge ({dodged.Error})");
            Assert.AreEqual(TrapFloorTrapResolutionDisposition.Dodged, d.Record(slow2).Disposition);
            Assert.IsNotNull(d.Ability.ActiveDodgeAssistance, "the tiles to dodge to light up");
            Assert.Greater(d.Ability.ActiveDodgeAssistance.TargetFloorCardIds.Count, 0);
        }

        // ---------- Friends ----------

        [Test]
        public void Overcharged_Landing_GivesPlus1MoveNextRound_AndIsNotTaken()
        {
            Func<TrapFloorFloorContentDefinition, bool> overcharged = c => c.FlipMovementModifier.HasValue;
            Rig r = Dealing(x => !x.First(overcharged).IsEmpty, 2);
            TabletopObjectId tile = r.First(overcharged);
            PlayerId me = r.Active;
            int round = r.T.Turn.CurrentRound;
            r.Land(me, tile);
            Assert.IsTrue(r.Ability.TryGetSlowStatus(me, round + 1, out TrapFloorSlowStatusState status), "next round");
            Assert.AreEqual(1, status.MovementModifier, "+1 move");
        }

        // ---------- Friends played from the Console (owner, 2026-12-20) ----------

        private static Rig FriendRig(string effectMetadata, out TabletopObjectId card, int players = 2)
        {
            TabletopObjectId c = default;
            Rig rig = Dealing(r =>
            {
                c = r.PutFriendInConsole(r.Active, effectMetadata);
                return !c.IsEmpty;
            }, players);
            card = c;
            return rig;
        }

        [Test]
        public void AbilityDeck_HoldsOnlyItsOwnCards_FaceDown_NobodysAndForSale_InBothModes()
        {
            // DRAW3-AUDIT (owner, 2026-12-20): Draw 3 lists only Ability deck cards that are for sale and nobody's.
            TrapFloorFloorRecipe freeForAll = new TrapFloorFloorRecipe(3, 4, true, 1, 1d, 1d, 1d, null, TeamOnlyTag, true);
            TrapFloorFloorRecipe teamPlay = new TrapFloorFloorRecipe(3, 3, true, 1, 1d, 1d, 1d, null, null, false);
            foreach (TrapFloorFloorRecipe recipe in new[] { freeForAll, teamPlay })
            {
                for (int seed = 11; seed <= 30; seed++)
                {
                    Rig r = Rig.Create(4, seed, recipe);
                    ContainerState deck = r.T.Match.Containers[r.T.Template.AbilityDeckId];
                    Assert.GreaterOrEqual(deck.Count, 3, "enough for a draw");
                    for (int i = 0; i < deck.Count; i++)
                    {
                        TabletopObjectId id = deck.GetObjectAt(i);
                        CardInstanceState card = r.T.Match.Cards[id];
                        Assert.IsTrue(TrapFloorTemplateFactory.IsAbilityDeckCardId(id), "only the deck's own cards");
                        Assert.IsTrue(card.BaseState.OwnerPlayerId.IsEmpty, "nobody's");
                        Assert.AreEqual(CardFace.FaceDown, card.Face);
                        CardDefinitionData definition = r.DefinitionOf(card.BaseState.DefinitionId);
                        Assert.IsNotNull(definition, "a card of this game");
                        Assert.IsTrue(TrapFloorShop.IsForSale(definition), $"{definition.DisplayName} is for sale");
                    }
                }
            }
        }

        [Test]
        public void AbilityDeckRefill_UsedDeckCardsGoBackNobodys_AndOtherCardsStayOnTheDiscard()
        {
            // Owner, 2026-12-20 (Draw 3 listed 2 of 3): a refilled card kept its last owner, so it counted as bought.
            Rig r = Rig.Create(4, 11);
            ContainerState deck = r.T.Match.Containers[r.T.Template.AbilityDeckId];
            ContainerState discard = r.T.Match.Containers[r.T.Template.AbilityDiscardId];
            ContainerState consoleDeck = r.T.Match.Containers[r.T.SetupOf(r.Active).ControllerDeckId];
            TabletopObjectId used = deck.GetObjectAt(deck.Count - 1);
            TabletopObjectId notOfTheDeck = consoleDeck.GetObjectAt(consoleDeck.Count - 1);
            ContainerTransferService transfer = new ContainerTransferService();
            Assert.IsTrue(transfer.MoveBetweenContainers(r.T.Match.Cards[used].BaseState, deck, discard).Succeeded);
            Assert.IsTrue(transfer.MoveBetweenContainers(r.T.Match.Cards[notOfTheDeck].BaseState, consoleDeck, discard).Succeeded);
            r.T.Match.Cards[used].BaseState.SetOwner(r.Active);
            r.T.Match.Cards[used].SetFace(CardFace.FaceUp);
            int deckBefore = deck.Count;

            Assert.IsTrue(TrapFloorAbilityDeckRefill.Execute(
                r.T.Match, r.T.Template, new TrapFloorRefillAbilityDeckCommand(r.T.Context(r.Active))).Succeeded);

            Assert.IsTrue(deck.Contains(used), "the used Ability is back in the deck");
            Assert.AreEqual(deckBefore + 1, deck.Count);
            Assert.IsTrue(r.T.Match.Cards[used].BaseState.OwnerPlayerId.IsEmpty, "nobody's: it can be drawn and bought again");
            Assert.AreEqual(CardFace.FaceDown, r.T.Match.Cards[used].Face);
            Assert.IsTrue(discard.Contains(notOfTheDeck), "a card that is not the Ability deck's own stays on the discard pile");
        }

        [Test]
        public void AbilityDeckRestock_TakesAStrangerOutOfTheDeck_AndLeavesEveryDeckCardNobodysAndFaceDown()
        {
            // Owner, 2026-12-20 (DRAW3-AUDIT): an Avatar's starting Ability had gone into the Ability deck at a Buy Phase and
            // a bought copy came back still owned; Draw 3 then dealt them and listed only 2 of 3.
            Rig r = Rig.Create(4, 11);
            ContainerState deck = r.T.Match.Containers[r.T.Template.AbilityDeckId];
            ContainerState discard = r.T.Match.Containers[r.T.Template.AbilityDiscardId];
            ContainerState starting = r.T.Match.Containers[TrapFloorTemplateFactory.StartingAbilitiesId];
            Assert.Greater(starting.Count, 0, "the starting Abilities pile");
            TabletopObjectId stranger = starting.GetObjectAt(0);
            ContainerTransferService transfer = new ContainerTransferService();
            Assert.IsTrue(transfer.MoveBetweenContainers(r.T.Match.Cards[stranger].BaseState, starting, deck).Succeeded);
            TabletopObjectId boughtBefore = deck.GetObjectAt(0);
            r.T.Match.Cards[boughtBefore].BaseState.SetOwner(r.Active);
            r.T.Match.Cards[boughtBefore].SetFace(CardFace.FaceUp);
            TabletopObjectId used = deck.GetObjectAt(deck.Count - 2);
            Assert.IsTrue(transfer.MoveBetweenContainers(r.T.Match.Cards[used].BaseState, deck, discard).Succeeded);

            Assert.IsTrue(TrapFloorAbilityDeckRefill.Execute(
                r.T.Match, r.T.Template, new TrapFloorRefillAbilityDeckCommand(r.T.Context(r.Active))).Succeeded);

            Assert.IsTrue(discard.Contains(stranger), "the starting Ability left the deck for the discard pile");
            Assert.IsTrue(deck.Contains(used), "the used deck card is back");
            for (int i = 0; i < deck.Count; i++)
            {
                TabletopObjectId id = deck.GetObjectAt(i);
                Assert.IsTrue(TrapFloorTemplateFactory.IsAbilityDeckCardId(id), "only the deck's own cards");
                Assert.IsTrue(r.T.Match.Cards[id].BaseState.OwnerPlayerId.IsEmpty, "nobody's");
                Assert.AreEqual(CardFace.FaceDown, r.T.Match.Cards[id].Face);
            }
        }

        [Test]
        public void MysteryBox_Draws3ConsoleCardsNow_EvenPastAHandOf10()
        {
            Rig r = FriendRig(TrapFloorAbilityResolutionService.MysteryBoxEffectMetadata, out TabletopObjectId box);
            PlayerId me = r.Active;
            r.DealToHand(me, 10);
            int deck = r.T.Match.Containers[r.T.SetupOf(me).ControllerDeckId].Count;
            TrapFloorAbilityActivationResult result = r.Use(me, box);
            Assert.IsTrue(result.Succeeded, $"Mystery Box ({result.Error})");
            Assert.AreEqual(13, r.HandCount(me), "3 more, past 10");
            Assert.AreEqual(deck - 3, r.T.Match.Containers[r.T.SetupOf(me).ControllerDeckId].Count);
            Assert.AreEqual(3, result.Tiles.Cards.Count);
            Assert.IsFalse(r.Use(me, box).Succeeded, "one use only");
        }

        [Test]
        public void CallAFriend_Gives1To3ConsoleCards_ToAnotherPlayer_OnlyThose()
        {
            Rig r = FriendRig(TrapFloorAbilityResolutionService.CallAFriendEffectMetadata, out TabletopObjectId call);
            PlayerId me = r.Active, friend = r.T.Players[0] == me ? r.T.Players[1] : r.T.Players[0];
            r.DealToHand(me, 5);
            ContainerState hand = r.T.Match.Containers[r.T.SetupOf(me).HandContainerId];
            TabletopObjectId[] four = { hand.GetObjectAt(0), hand.GetObjectAt(1), hand.GetObjectAt(2), hand.GetObjectAt(3) };
            Assert.AreEqual(TrapFloorAbilityActivationError.NoTargetChosen, r.Use(me, call, target: friend, give: four).Error, "more than 3");
            Assert.AreEqual(TrapFloorAbilityActivationError.NoTargetChosen,
                r.Use(me, call, target: me, give: new[] { four[0] }).Error, "not to yourself");
            Assert.AreEqual(TrapFloorAbilityActivationError.NoTargetChosen,
                r.Use(me, call, target: friend, give: new[] { call }).Error, "only Console Cards from your hand");

            int theirs = r.HandCount(friend);
            TrapFloorAbilityActivationResult result = r.Use(me, call, target: friend, give: new[] { four[0], four[1] });
            Assert.IsTrue(result.Succeeded, $"Call-A-Friend ({result.Error})");
            Assert.AreEqual(3, r.HandCount(me));
            Assert.AreEqual(theirs + 2, r.HandCount(friend));
            CollectionAssert.Contains(r.T.Match.Containers[r.T.SetupOf(friend).HandContainerId].ObjectIds, four[0]);
        }

        [Test]
        public void Bargain_BringsACollapsedTileBack_FaceDown_AndATrapThereTriggersAgain()
        {
            Rig r = FriendRig(TrapFloorAbilityResolutionService.BargainEffectMetadata, out TabletopObjectId bargain);
            TabletopObjectId trap = r.First(IsTrap);
            if (trap.IsEmpty) Assert.Inconclusive("no Trap on that floor");
            TrapFloorCoordinate at = r.At(trap);
            r.TurnFaceUp(trap);
            r.Collapse.RecordCollapse(trap, at, r.Active, at.X, at.Y, 1);
            TabletopObjectId other = r.First(c => !IsTrap(c) && c.Category != TrapFloorFloorContentCategory.Friend);
            Assert.AreEqual(TrapFloorAbilityActivationError.NoTargetChosen, r.Use(r.Active, bargain, new[] { other }).Error,
                "only a collapsed tile");

            TrapFloorAbilityActivationResult result = r.Use(r.Active, bargain, new[] { trap });
            Assert.IsTrue(result.Succeeded, $"The Bargain ({result.Error})");
            Assert.IsFalse(r.Collapse.IsCollapsed(trap), "back on the floor");
            Assert.IsTrue(TrapFloorAbilityRules.IsStandable(r.T.Match, r.T.Template, r.Collapse, at.X, at.Y));
            Assert.IsFalse(r.IsFaceUp(trap), "face down");
            Assert.IsTrue(r.Ability.IsRearmed(trap), "the Trap triggers again");
        }

        [Test]
        public void BuddyBoots_IsAnAction_ThatLightsTheOtherPlayersTiles()
        {
            Rig r = FriendRig(TrapFloorAbilityResolutionService.BuddyBootsEffectMetadata, out TabletopObjectId boots);
            Assert.IsTrue(TrapFloorShop.IsAction(r.DefinitionOf(r.T.Match.Cards[boots].BaseState.DefinitionId)), "an Action");
            PlayerId me = r.Active, other = r.T.Players[0] == me ? r.T.Players[1] : r.T.Players[0];
            List<TabletopObjectId> open = r.Tiles(c => !IsTrap(c));
            Assert.GreaterOrEqual(open.Count, 2);
            Assert.AreEqual(TrapFloorAbilityActivationError.PawnFloorUnavailable, r.Use(me, boots).Error, "used from a floor tile");
            r.Stand(me, open[0]);
            Assert.AreEqual(TrapFloorAbilityActivationError.NoValidRushDestination, r.Use(me, boots).Error, "nobody else on the floor");
            r.Stand(other, open[1]);
            TrapFloorAbilityActivationResult result = r.Use(me, boots);
            Assert.IsTrue(result.Succeeded, $"Buddy Boots ({result.Error})");
            Assert.IsNotNull(r.Ability.ActiveRushAssistance);
            CollectionAssert.AreEqual(new[] { open[1] }, r.Ability.ActiveRushAssistance.TargetFloorCardIds, "the other player's tile");
        }

        // ---------- Keys and Exits ----------

        private static TrapFloorObjectiveUseCase Objective(Rig r, bool freeForAll, out TrapFloorObjectiveState state)
        {
            state = new TrapFloorObjectiveState(r.T.Match.Id, r.T.Template.FloorRequiredKeyCount, r.T.Template.ActiveMode.Behavior)
            {
                KeysAreExclusive = true, // TrapFloorCartridge.Modes: every mode
                OneKeyPerPlayer = freeForAll, // Free for all and Survival
            };
            return new TrapFloorObjectiveUseCase(r.T.Template, state, r.T.Feed);
        }

        [Test]
        public void Keys_FreeForAll_OneKeyEach_AndATakenKeyIsNotTakenAgain()
        {
            Rig r = Dealing(x => x.Tiles(IsKey).Count >= 2);
            List<TabletopObjectId> keys = r.Tiles(IsKey);
            r.TurnFaceUp(keys[0]);
            r.TurnFaceUp(keys[1]);
            TrapFloorObjectiveUseCase objective = Objective(r, true, out _);
            PlayerId a = r.T.Players[0], b = r.T.Players[1];
            Assert.IsTrue(objective.ClaimKey(r.T.Match, new TrapFloorClaimKeyCommand(r.T.Context(a), keys[0])).Succeeded, "a takes a Key");
            TrapFloorObjectiveResult second = objective.ClaimKey(r.T.Match, new TrapFloorClaimKeyCommand(r.T.Context(a), keys[1]));
            Assert.AreEqual(TrapFloorObjectiveError.PlayerAlreadyHoldsKey, second.Error, "one Key per player");
            TrapFloorObjectiveResult taken = objective.ClaimKey(r.T.Match, new TrapFloorClaimKeyCommand(r.T.Context(b), keys[0]));
            Assert.AreEqual(TrapFloorObjectiveError.KeyAlreadyClaimed, taken.Error, "a's Key is not b's");
            Assert.IsTrue(objective.ClaimKey(r.T.Match, new TrapFloorClaimKeyCommand(r.T.Context(b), keys[1])).Succeeded, "b takes the other");
        }

        [Test]
        public void Keys_TeamPlay_OnePlayerMayCarrySeveral()
        {
            Rig r = Dealing(x => x.Tiles(IsKey).Count >= 2, 4);
            List<TabletopObjectId> keys = r.Tiles(IsKey);
            r.TurnFaceUp(keys[0]);
            r.TurnFaceUp(keys[1]);
            TrapFloorObjectiveUseCase objective = Objective(r, false, out _);
            PlayerId a = r.T.Players[0];
            Assert.IsTrue(objective.ClaimKey(r.T.Match, new TrapFloorClaimKeyCommand(r.T.Context(a), keys[0])).Succeeded);
            Assert.IsTrue(objective.ClaimKey(r.T.Match, new TrapFloorClaimKeyCommand(r.T.Context(a), keys[1])).Succeeded,
                "Team Play: a player may carry every Key");
        }

        [Test]
        public void SecretExit_NeedsAKey_AndUsesItUp()
        {
            Func<TrapFloorFloorContentDefinition, bool> secret = c =>
                c.Category == TrapFloorFloorContentCategory.SecretExit && !TrapFloorObjectiveUseCase.IsGrandExit(c);
            Rig r = Dealing(x => !x.First(secret).IsEmpty && !x.First(IsKey).IsEmpty);
            TabletopObjectId exit = r.First(secret), key = r.First(IsKey);
            r.TurnFaceUp(exit);
            r.TurnFaceUp(key);
            TrapFloorObjectiveUseCase objective = Objective(r, true, out TrapFloorObjectiveState state);
            PlayerId me = r.T.Players[0];
            TrapFloorObjectiveResult noKey = objective.AttemptEscape(r.T.Match, new TrapFloorAttemptEscapeCommand(r.T.Context(me), exit, false, true));
            Assert.AreEqual(TrapFloorObjectiveError.EscaperHasNoKey, noKey.Error, "no Key: no escape");

            Assert.IsTrue(objective.ClaimKey(r.T.Match, new TrapFloorClaimKeyCommand(r.T.Context(me), key)).Succeeded);
            Assert.IsTrue(objective.AttemptEscape(r.T.Match, new TrapFloorAttemptEscapeCommand(r.T.Context(me), exit, false, true)).Succeeded,
                "with a Key: escaped");
            Assert.IsTrue(state.IsPlayerEscaped(me));
            Assert.IsFalse(objective.HasClaimedKey(me), "the Key is used up at the Secret Exit");
        }

        [Test]
        public void GrandExit_IsLockedWithoutTheKeys_AndWinsTheFloorWithThem()
        {
            Func<TrapFloorFloorContentDefinition, bool> grand = TrapFloorObjectiveUseCase.IsGrandExit;
            Rig r = Dealing(x => !x.First(grand).IsEmpty && !x.First(IsKey).IsEmpty);
            TabletopObjectId exit = r.First(grand), key = r.First(IsKey);
            r.TurnFaceUp(exit);
            r.TurnFaceUp(key);
            TrapFloorObjectiveUseCase objective = Objective(r, true, out TrapFloorObjectiveState state);
            PlayerId me = r.T.Players[0];
            TrapFloorObjectiveResult locked = objective.AttemptEscape(r.T.Match, new TrapFloorAttemptEscapeCommand(r.T.Context(me), exit, true));
            Assert.AreEqual(TrapFloorObjectiveError.RequiredKeysMissing, locked.Error, "locked without the Keys");

            Assert.IsTrue(objective.ClaimKey(r.T.Match, new TrapFloorClaimKeyCommand(r.T.Context(me), key)).Succeeded);
            TrapFloorObjectiveResult won = objective.AttemptEscape(r.T.Match, new TrapFloorAttemptEscapeCommand(r.T.Context(me), exit, true));
            Assert.IsTrue(won.Succeeded, $"escaped ({won.Error})");
            Assert.IsTrue(state.IsWon, "the floor is won");
        }
    }
}
