using System;
using System.Collections.Generic;
using ConsoleCards.Application.Authority;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Games.TrapFloor;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// 2026-11-06, host rules authority: UNDO-AUTH (host-checked Undo), AUTH-MOVE (Full move checks on the host) and
    /// AUTH-POS. Pure; no network. (R6: the AUTH-RULES tests of a pushed rules state went with TrapFloorRulesPushGuard;
    /// a joined computer has not been able to push a table since R4.)
    /// </summary>
    public sealed class RulesAuthorityTests
    {
        // ---------- UNDO-AUTH ----------

        private static readonly PlayerId Me = new PlayerId(Guid.NewGuid());
        private static readonly PlayerId Other = new PlayerId(Guid.NewGuid());

        [Test]
        public void Undo_OfMyLatestChange_IsAllowed_AndARepeatedRequestIsNot()
        {
            HostUndoPolicy policy = new HostUndoPolicy();
            CommandId change = CommandId.New();
            Guid request = Guid.NewGuid();
            Assert.AreEqual(HostUndoVerdict.Allowed, policy.Check(Me, request, change, true, change, Me));
            Assert.AreEqual(HostUndoVerdict.Duplicate, policy.Check(Me, request, change, true, change, Me));
        }

        [Test]
        public void Undo_OfAnotherPlayersChange_OrOfAGameStep_IsRefused()
        {
            HostUndoPolicy policy = new HostUndoPolicy();
            CommandId change = CommandId.New();
            Assert.AreEqual(HostUndoVerdict.NotYourChange, policy.Check(Me, Guid.NewGuid(), change, true, change, Other));
            Assert.AreEqual(HostUndoVerdict.NoPlayer, policy.Check(Me, Guid.NewGuid(), change, true, change, PlayerId.Empty));
            Assert.AreEqual(HostUndoVerdict.NotSeated, policy.Check(PlayerId.Empty, Guid.NewGuid(), change, true, change, Me));
            Assert.AreEqual(HostUndoVerdict.NothingToUndo, policy.Check(Me, Guid.NewGuid(), change, false, CommandId.Empty, PlayerId.Empty));
            Assert.AreEqual(HostUndoVerdict.MissingRequestId, policy.Check(Me, Guid.Empty, change, true, change, Me));
        }

        [Test]
        public void DoublePressedUndo_DoesNotTakeBackASecondChange()
        {
            HostUndoPolicy policy = new HostUndoPolicy();
            CommandId latest = CommandId.New(), earlier = CommandId.New();
            Assert.AreEqual(HostUndoVerdict.Allowed, policy.Check(Me, Guid.NewGuid(), latest, true, latest, Me));
            // The host took back "latest"; the second press (a new request id) still names "latest", but "earlier" is next.
            Assert.AreEqual(HostUndoVerdict.NotTheNamedChange, policy.Check(Me, Guid.NewGuid(), latest, true, earlier, Me));
            Assert.AreEqual(HostUndoVerdict.NotTheNamedChange, policy.Check(Me, Guid.NewGuid(), CommandId.Empty, true, earlier, Me));
        }

        // ---------- AUTH-MOVE ----------

        private static TrapFloorHostMoveFacts Move(int fromX, int fromY, int toX, int toY, bool full = true)
        {
            return new TrapFloorHostMoveFacts
            {
                FullRules = full,
                Sender = Me,
                PawnOwner = Me,
                IsPlayerTurn = true,
                ActivePlayer = Me,
                Current = new TrapFloorCoordinate(fromX, fromY),
                TurnStart = new TrapFloorCoordinate(fromX, fromY),
                Target = new TrapFloorCoordinate(toX, toY),
                Columns = 6,
                Rows = 6,
                Walkable = (x, y) => x >= 1 && y >= 1 && x <= 6 && y <= 6 && !(x == 3 && y == 3), // (3,3) is a hole
                Allowance = 2,
            };
        }

        [Test]
        public void ManualAndReminders_KeepTabletopFreedom()
        {
            TrapFloorHostMoveFacts f = Move(1, 1, 4, 5, full: false); // diagonal and far
            f.Sender = Other; // even another player's pawn, out of turn
            f.ActivePlayer = Other;
            Assert.AreEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(f));
        }

        [Test]
        public void Full_LegalStraightMove_IsAllowed()
        {
            Assert.AreEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(Move(1, 1, 1, 3)));
            Assert.AreEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(Move(2, 2, 2, 2)), "settling in place");
            TrapFloorHostMoveFacts fall = Move(1, 1, 1, 1);
            fall.Target = null;
            Assert.AreEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(fall), "off the floor is a fall");
        }

        [Test]
        public void Full_OffTheFloor_IsAFallOnlyForTheTurnPlayersOwnPawn()
        {
            TrapFloorHostMoveFacts f = Move(1, 1, 1, 1);
            f.Target = null;
            Assert.AreEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(f), "own pawn, own turn: a deliberate fall");
            f.Sender = Other;
            Assert.AreEqual(TrapFloorHostMoveVerdict.NotYourPawn, TrapFloorHostMoveRules.Check(f), "another player's pawn off the floor");
            f.Sender = Me;
            f.ActivePlayer = Other;
            Assert.AreEqual(TrapFloorHostMoveVerdict.NotYourTurn, TrapFloorHostMoveRules.Check(f), "a stray placement out of turn");
            f.ActivePlayer = Me;
            f.IsPlayerTurn = false;
            Assert.AreEqual(TrapFloorHostMoveVerdict.NotYourTurn, TrapFloorHostMoveRules.Check(f), "during the floor turn");
            f.IsPlayerTurn = true;
            f.Stuck = true;
            Assert.AreEqual(TrapFloorHostMoveVerdict.Stuck, TrapFloorHostMoveRules.Check(f));
            f.Stuck = false;
            f.GuidedMoveDone = true;
            Assert.AreNotEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(f), "no second move after a guided one");
            f.GuidedMoveDone = false;
            f.FullRules = false;
            f.Sender = Other;
            Assert.AreEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(f), "Free and Reminders keep tabletop freedom");
        }

        [Test]
        public void Full_InvalidMoves_AreRefused()
        {
            Assert.AreEqual(TrapFloorHostMoveVerdict.TooFar, TrapFloorHostMoveRules.Check(Move(1, 1, 2, 3)), "a turn still counts every step (owner, 2026-11-14)");
            Assert.AreEqual(TrapFloorHostMoveVerdict.TooFar, TrapFloorHostMoveRules.Check(Move(1, 1, 1, 4)));
            Assert.AreEqual(TrapFloorHostMoveVerdict.OntoHole, TrapFloorHostMoveRules.Check(Move(3, 1, 3, 3)));
            Assert.AreEqual(TrapFloorHostMoveVerdict.TooFar, TrapFloorHostMoveRules.Check(Move(3, 2, 3, 4)), "around a hole counts the way round, never across");

            TrapFloorHostMoveFacts other = Move(1, 1, 1, 2);
            other.PawnOwner = Other;
            Assert.AreEqual(TrapFloorHostMoveVerdict.NotYourPawn, TrapFloorHostMoveRules.Check(other));

            TrapFloorHostMoveFacts notTurn = Move(1, 1, 1, 2);
            notTurn.ActivePlayer = Other;
            Assert.AreEqual(TrapFloorHostMoveVerdict.NotYourTurn, TrapFloorHostMoveRules.Check(notTurn));

            TrapFloorHostMoveFacts floorTurn = Move(1, 1, 1, 2);
            floorTurn.IsPlayerTurn = false;
            Assert.AreEqual(TrapFloorHostMoveVerdict.NotYourTurn, TrapFloorHostMoveRules.Check(floorTurn));

            TrapFloorHostMoveFacts outPlayer = Move(1, 1, 1, 2);
            outPlayer.PawnOwnerOut = true;
            Assert.AreEqual(TrapFloorHostMoveVerdict.PlayerIsOut, TrapFloorHostMoveRules.Check(outPlayer));

            TrapFloorHostMoveFacts stuck = Move(1, 1, 1, 2);
            stuck.Stuck = true;
            Assert.AreEqual(TrapFloorHostMoveVerdict.Stuck, TrapFloorHostMoveRules.Check(stuck));

            TrapFloorHostMoveFacts blind = Move(1, 1, 1, 2);
            blind.BlindDirection = TrapFloorBlindMovementDirection.Right;
            Assert.AreEqual(TrapFloorHostMoveVerdict.Blind, TrapFloorHostMoveRules.Check(blind));
            blind.Target = new TrapFloorCoordinate(2, 1);
            Assert.AreEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(blind));
        }

        [Test]
        public void Full_GuidedAndRuleMoves_AreAllowed()
        {
            TrapFloorHostMoveFacts lit = Move(1, 1, 4, 4);
            lit.LitTiles = new HashSet<TrapFloorCoordinate> { new TrapFloorCoordinate(4, 4) };
            Assert.AreEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(lit), "a Crane / Dodge / Rush tile");
            lit.Target = new TrapFloorCoordinate(1, 2);
            Assert.AreEqual(TrapFloorHostMoveVerdict.NotALitTile, TrapFloorHostMoveRules.Check(lit));

            TrapFloorHostMoveFacts home = Move(4, 4, 1, 1);
            home.RuleMoveExpected = true; // back to the start after a Key
            Assert.AreEqual(TrapFloorHostMoveVerdict.Allowed, TrapFloorHostMoveRules.Check(home));
        }

        // ---------- AUTH-POS ----------

        [Test]
        public void ImpossiblePositions_AreRefused()
        {
            HostCommandPolicy policy = new HostCommandPolicy();
            PlayerId sender = new PlayerId(Guid.NewGuid());
            CommandContext Context() => new CommandContext(CommandId.New(), new MatchId(Guid.NewGuid()), sender, null);
            MoveObjectCommand far = new MoveObjectCommand(Context(), new TabletopObjectId(Guid.NewGuid()),
                new TabletopPose(new TableCoordinate(1e7, 0d), 0f, 0, 0));
            Assert.AreEqual(HostCommandVerdict.InvalidPosition, policy.Check(null, sender, far, null));

            PhysicalObjectState farAway = new PhysicalObjectState(new PhysicalVector3(1e7f, 0f, 0f), new PhysicalRotation(0f, 0f, 0f, 1f),
                default, default, PhysicalObjectMode.Sleeping, sender);
            CommitPhysicalObjectCommand commit = new CommitPhysicalObjectCommand(Context(), new TabletopObjectId(Guid.NewGuid()), farAway, 0);
            Assert.AreEqual(HostCommandVerdict.InvalidPosition, policy.Check(null, sender, commit, null));

            MoveObjectCommand near = new MoveObjectCommand(Context(), new TabletopObjectId(Guid.NewGuid()),
                new TabletopPose(new TableCoordinate(3d, -2d), 90f, 0, 0));
            Assert.AreEqual(HostCommandVerdict.Allowed, policy.Check(null, sender, near, null));
        }
    }
}
