using System;
using System.Collections.Generic;
using ConsoleCards.Core.Identifiers;

namespace ConsoleCards.Games.TrapFloor
{
    public enum TrapFloorHostMoveVerdict
    {
        Allowed = 0,
        /// <summary>Another seat's pawn.</summary>
        NotYourPawn = 1,
        /// <summary>The pawn's player is out (eliminated or escaped) for this floor.</summary>
        PlayerIsOut = 2,
        /// <summary>A floor turn, or another player's turn.</summary>
        NotYourTurn = 3,
        /// <summary>Onto a collapsed tile or an empty cell.</summary>
        OntoHole = 4,
        /// <summary>Not along one straight line from where the turn started (or a hole in the way).</summary>
        NotStraight = 5,
        /// <summary>Further than this turn allows.</summary>
        TooFar = 6,
        /// <summary>A Sticky turn: the pawn stays.</summary>
        Stuck = 7,
        /// <summary>Blind: the direction has not been rolled, or this is not that direction.</summary>
        Blind = 8,
        /// <summary>An Ability or a Trap shows the tiles to go to, and this is not one.</summary>
        NotALitTile = 9,
    }

    /// <summary>The host's own facts for one pawn move (never what the sender wrote, apart from where to).</summary>
    public sealed class TrapFloorHostMoveFacts
    {
        /// <summary>The room plays Full (the host's Assist level). False: Manual / Reminders, nothing is refused here.</summary>
        public bool FullRules;
        public PlayerId Sender;
        /// <summary>The player whose pawn it is (empty: not a player's pawn, not checked).</summary>
        public PlayerId PawnOwner;
        public bool PawnOwnerOut;
        /// <summary>The pawn's player escaped this floor (they are out, and their pawn is set beside the board).</summary>
        public bool PawnOwnerEscaped;
        public bool IsPlayerTurn;
        public PlayerId ActivePlayer;
        /// <summary>Where the pawn stands on the host's table now (null: off the floor).</summary>
        public TrapFloorCoordinate? Current;
        /// <summary>Where it stood when this turn started (null: it came from off the floor).</summary>
        public TrapFloorCoordinate? TurnStart;
        /// <summary>Where the command puts it (null: off the floor).</summary>
        public TrapFloorCoordinate? Target;
        /// <summary>
        /// Owner, 2026-11-14: the turn started with the pawn waiting beside the board; this is the corner tile it enters
        /// by (that first step counts 1). Null when the turn started on the floor.
        /// </summary>
        public TrapFloorCoordinate? Entry;
        public int Columns;
        public int Rows;
        /// <summary>On the floor and not a hole, on the host's table.</summary>
        public Func<int, int, bool> Walkable;
        public int Allowance;
        public bool Stuck;
        public bool BlindUnrolled;
        public TrapFloorBlindMovementDirection? BlindDirection;
        /// <summary>Tiles an Ability or a Trap lights for this player (Dodge, Rush, Spring, Crane), or null.</summary>
        public ICollection<TrapFloorCoordinate> LitTiles;
        /// <summary>A guided move was already made this turn (as on the player's own computer: no count after it).</summary>
        public bool GuidedMoveDone;
        /// <summary>The rules send the pawn somewhere this turn on their own (Spring / Crane, back to the start after a
        /// Key or a prize): its target is not a hand move.</summary>
        public bool RuleMoveExpected;
    }

    /// <summary>
    /// AUTH-MOVE (owner, 2026-11-06: "FULL: use the existing game's defined rules to validate movement on the host"): the
    /// host's check of a pawn move sent by a joined computer, in Full only. The same rules the player's own computer
    /// shows as "Move not allowed" (doc 18 §15.2, H3, RULE-HOLE), decided on the host's table. Manual and Reminders are
    /// not checked here (tabletop freedom). Moves that keep the pawn on the same tile are never refused; a move off the floor (a fall) is
    /// allowed for the turn player's own pawn only. Pure, so it is unit tested.
    /// </summary>
    public static class TrapFloorHostMoveRules
    {
        public static TrapFloorHostMoveVerdict Check(TrapFloorHostMoveFacts f)
        {
            if (f == null) throw new ArgumentNullException(nameof(f));
            if (!f.FullRules || f.PawnOwner.IsEmpty) return TrapFloorHostMoveVerdict.Allowed; // tabletop freedom
            // Settling in place. Off the floor (no tile before or after) only the owner's pawn settles: another computer
            // moving a pawn that waits beside the board was let through here (owner's 7 Dec playtest, item 02: "another
            // player could move it"). On a tile, a piece coming to rest where it was is never a move.
            if (Nullable.Equals(f.Target, f.Current) && (f.Target.HasValue || f.Sender == f.PawnOwner))
                return TrapFloorHostMoveVerdict.Allowed;
            if (f.Sender != f.PawnOwner) return TrapFloorHostMoveVerdict.NotYourPawn;
            // P8A (owner, 2026-11-13: a guest's escape left the turn stuck): an escaped player's own computer sets their pawn
            // beside the board, off the floor, as part of the escape; that is the only place it may go once they are out.
            // OUT-PAWN (owner, 2026-11-26: "the host will remove it or the player can remove their own pawn"): an eliminated
            // player may also put their own pawn off the floor; before, only the host could, and a stuck game left it there.
            if (f.PawnOwnerOut)
                return !f.Target.HasValue ? TrapFloorHostMoveVerdict.Allowed : TrapFloorHostMoveVerdict.PlayerIsOut;
            if (!f.IsPlayerTurn || f.ActivePlayer != f.Sender) return TrapFloorHostMoveVerdict.NotYourTurn;
            // P8A (2026-11-08, live: a stray click after right-click → Move put a pawn on the board's edge and the host
            // took it): stepping off the floor is still a deliberate fall, but only for the player's own pawn, on their
            // own turn, while they may still move (not Stuck, not already moved by an Ability or Trap).
            if (!f.Target.HasValue)
            {
                if (f.Stuck) return TrapFloorHostMoveVerdict.Stuck;
                if (f.GuidedMoveDone) return TrapFloorHostMoveVerdict.NotALitTile;
                return TrapFloorHostMoveVerdict.Allowed;
            }

            TrapFloorCoordinate to = f.Target.Value;
            if (f.Walkable == null || !f.Walkable(to.X, to.Y)) return TrapFloorHostMoveVerdict.OntoHole;
            if (f.LitTiles != null && f.LitTiles.Count > 0)
                return f.LitTiles.Contains(to) ? TrapFloorHostMoveVerdict.Allowed : TrapFloorHostMoveVerdict.NotALitTile;
            if (f.GuidedMoveDone || f.RuleMoveExpected) return TrapFloorHostMoveVerdict.Allowed;
            if (!f.TurnStart.HasValue && !f.Entry.HasValue) return TrapFloorHostMoveVerdict.Allowed;
            if (f.TurnStart.HasValue && to.Equals(f.TurnStart.Value)) return TrapFloorHostMoveVerdict.Allowed;
            if (f.Stuck) return TrapFloorHostMoveVerdict.Stuck;
            if (f.BlindUnrolled) return TrapFloorHostMoveVerdict.Blind;

            // Owner, 2026-11-14: a move is up to its allowance in single steps up, down, left or right, and may turn
            // between steps (2 tiles: one right then one up), never diagonally and never over a hole. BLIND keeps one
            // straight line in the rolled direction.
            int steps = !f.TurnStart.HasValue
                ? EntrySteps(f, to, false)
                : f.BlindDirection.HasValue
                    ? StepsAlongLine(f, f.TurnStart.Value, to)
                    : ShortestSteps(f, f.TurnStart.Value, to);
            if (steps < 0)
            {
                if (f.BlindDirection.HasValue
                    && (!f.TurnStart.HasValue ? EntrySteps(f, to, true) : ShortestSteps(f, f.TurnStart.Value, to)) >= 0)
                    return TrapFloorHostMoveVerdict.Blind;
                return TrapFloorHostMoveVerdict.NotStraight; // no way there in steps over walkable tiles
            }

            return steps > Math.Max(0, f.Allowance) ? TrapFloorHostMoveVerdict.TooFar : TrapFloorHostMoveVerdict.Allowed;
        }

        /// <summary>The player-facing reason, in the words the player's own computer uses.</summary>
        public static string Describe(TrapFloorHostMoveVerdict verdict, int allowance)
        {
            switch (verdict)
            {
                case TrapFloorHostMoveVerdict.NotYourPawn: return "that pawn is another player's.";
                case TrapFloorHostMoveVerdict.PlayerIsOut: return "that player is out for this floor.";
                case TrapFloorHostMoveVerdict.NotYourTurn: return "it is not your turn to move.";
                case TrapFloorHostMoveVerdict.OntoHole: return "that tile is a hole (collapsed floor cannot be stood on).";
                case TrapFloorHostMoveVerdict.NotStraight: return "holes block every way to that tile (moves go one tile at a time up, down, left or right; never diagonally).";
                case TrapFloorHostMoveVerdict.TooFar: return $"that is further than this turn allows ({allowance}).";
                case TrapFloorHostMoveVerdict.Stuck: return "STUCK: this turn you stay where you are.";
                case TrapFloorHostMoveVerdict.Blind: return "BLIND: roll the Blind direction, then move only that way.";
                case TrapFloorHostMoveVerdict.NotALitTile: return "the Ability or Trap moves your pawn to a lit tile only.";
                default: return null;
            }
        }

        // Steps from the start to the tile along one straight line (up, down, left, right) over walkable tiles; -1 if not.
        private static int StepsAlongLine(TrapFloorHostMoveFacts f, TrapFloorCoordinate start, TrapFloorCoordinate to, bool ignoreBlind = false)
        {
            if (start.X != to.X && start.Y != to.Y) return -1;
            int dx = Math.Sign(to.X - start.X);
            int dy = Math.Sign(to.Y - start.Y);
            if (!ignoreBlind && f.BlindDirection.HasValue && DirectionOf(dx, dy) != f.BlindDirection.Value) return -1;
            int x = start.X, y = start.Y, steps = 0;
            while (x != to.X || y != to.Y)
            {
                x += dx;
                y += dy;
                steps++;
                if (!f.Walkable(x, y)) return -1;
            }

            return steps;
        }

        // Fewest single steps (up, down, left, right; turning allowed) from the start to the tile over walkable tiles;
        // -1 if holes or the edge cut it off. Event-time only (a move check), so the small arrays are fine.
        private static int ShortestSteps(TrapFloorHostMoveFacts f, TrapFloorCoordinate start, TrapFloorCoordinate to)
        {
            int columns = f.Columns, rows = f.Rows;
            if (f.Walkable == null || columns < 1 || rows < 1) return -1;
            if (start.X < 1 || start.Y < 1 || start.X > columns || start.Y > rows) return -1;
            int[] steps = new int[columns * rows];
            for (int i = 0; i < steps.Length; i++) steps[i] = -1;
            int[] queue = new int[columns * rows];
            int head = 0, tail = 0;
            int first = (start.X - 1) + ((start.Y - 1) * columns);
            steps[first] = 0;
            queue[tail++] = first;
            while (head < tail)
            {
                int cell = queue[head++];
                int x = (cell % columns) + 1, y = (cell / columns) + 1;
                if (x == to.X && y == to.Y) return steps[cell];
                for (int d = 0; d < 4; d++)
                {
                    int nx = x + (d == 0 ? 1 : d == 1 ? -1 : 0);
                    int ny = y + (d == 2 ? 1 : d == 3 ? -1 : 0);
                    if (nx < 1 || ny < 1 || nx > columns || ny > rows || !f.Walkable(nx, ny)) continue;
                    int next = (nx - 1) + ((ny - 1) * columns);
                    if (steps[next] >= 0) continue;
                    steps[next] = steps[cell] + 1;
                    queue[tail++] = next;
                }
            }

            return -1;
        }

        // From the waiting spot beside the board: 1 step onto the entry corner, then as from that corner. Under BLIND
        // only when the rolled direction points onto the board, along the corner's row. -1: not reachable.
        private static int EntrySteps(TrapFloorHostMoveFacts f, TrapFloorCoordinate to, bool ignoreBlind)
        {
            TrapFloorCoordinate entry = f.Entry.Value;
            if (f.Walkable == null || !f.Walkable(entry.X, entry.Y)) return -1;
            if (!ignoreBlind && f.BlindDirection.HasValue)
            {
                if (f.BlindDirection.Value != InwardFrom(entry)) return -1;
                int along = to.Equals(entry) ? 0 : StepsAlongLine(f, entry, to);
                return along < 0 ? -1 : along + 1;
            }

            int path = ShortestSteps(f, entry, to);
            return path < 0 ? -1 : path + 1;
        }

        /// <summary>The direction from a waiting spot onto the board (the spot lies outside its corner's column).</summary>
        public static TrapFloorBlindMovementDirection InwardFrom(TrapFloorCoordinate entry) =>
            entry.X <= 1 ? TrapFloorBlindMovementDirection.Right : TrapFloorBlindMovementDirection.Left;

        private static TrapFloorBlindMovementDirection DirectionOf(int dx, int dy) =>
            dx > 0 ? TrapFloorBlindMovementDirection.Right
            : dx < 0 ? TrapFloorBlindMovementDirection.Left
            : dy > 0 ? TrapFloorBlindMovementDirection.Up
            : TrapFloorBlindMovementDirection.Down;
    }
}
