using System;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;

namespace ConsoleCards.Application.Authority
{
    /// <summary>What the host decided about one streamed pose of a piece in a player's hand.</summary>
    public enum PoseRelayVerdict
    {
        Allowed = 0,

        /// <summary>The connection plays no seat (a watcher, or not identified).</summary>
        NoSeat = 1,

        /// <summary>No such piece on the host's table.</summary>
        UnknownObject = 2,

        /// <summary>The piece lies in a container (a Hand, a deck, a slot): it has no loose pose to stream.</summary>
        Contained = 3,

        /// <summary>The host's table has the piece not held (or with no physical state).</summary>
        NotHeld = 4,

        /// <summary>The piece is held, but by another player than the one this connection plays.</summary>
        NotController = 5,

        /// <summary>Not a finite position and rotation near the table.</summary>
        InvalidPose = 6,
    }

    /// <summary>
    /// P8A STAGE-A PHY-6 (owner, 2026-11-13: "fix sender authorization at the host boundary"): a pose streamed for a
    /// piece in someone's hand is used and passed on only when the connection it came on plays the seat whose player
    /// holds that piece on the host's own table. The sender's player comes from the connection (the host's member
    /// record), never from the message: a pose message carries only piece IDs and numbers. Pure and allocation-free,
    /// so it is checked per pose, twenty times a second (R5).
    /// </summary>
    public static class PoseRelayPolicy
    {
        /// <summary>Further than this from the table's centre (world units) is no pose on any table.</summary>
        public const float MaxDistance = 10000f;

        public static PoseRelayVerdict Check(
            MatchState hostTable,
            PlayerId connectionPlayer,
            TabletopObjectId objectId,
            float px, float py, float pz,
            float rx, float ry, float rz, float rw)
        {
            if (connectionPlayer.IsEmpty) return PoseRelayVerdict.NoSeat;
            if (!Sane(px) || !Sane(py) || !Sane(pz) || !Finite(rx) || !Finite(ry) || !Finite(rz) || !Finite(rw))
                return PoseRelayVerdict.InvalidPose;
            float norm = (rx * rx) + (ry * ry) + (rz * rz) + (rw * rw);
            if (norm < 0.5f || norm > 1.5f) return PoseRelayVerdict.InvalidPose; // not a rotation
            if (hostTable == null || objectId.IsEmpty || !hostTable.ContainsObject(objectId)) return PoseRelayVerdict.UnknownObject;
            TabletopObjectState piece = hostTable.GetObject(objectId);
            if (!piece.ContainerId.IsEmpty) return PoseRelayVerdict.Contained;
            PhysicalObjectState physical = piece.PhysicalState;
            if (physical == null || physical.Mode != PhysicalObjectMode.Held) return PoseRelayVerdict.NotHeld;
            return physical.ControllingPlayerId == connectionPlayer ? PoseRelayVerdict.Allowed : PoseRelayVerdict.NotController;
        }

        /// <summary>Faster than this (world units a second) is no speed of a piece on any table.</summary>
        public const float MaxSpeed = 1000f;

        /// <summary>
        /// R5 (pose message v2): a streamed pose now carries the piece's linear velocity. The same check as
        /// <see cref="Check"/>, and the velocity must be a finite, possible one. A piece is also streamed while it
        /// flies after its player let it go (the host's table has it Dynamic and controlled by that very player),
        /// so the other computers see the throw; at rest nobody streams it.
        /// </summary>
        public static PoseRelayVerdict CheckStream(
            MatchState hostTable,
            PlayerId connectionPlayer,
            TabletopObjectId objectId,
            float px, float py, float pz,
            float rx, float ry, float rz, float rw,
            float vx, float vy, float vz)
        {
            if (!Finite(vx) || !Finite(vy) || !Finite(vz)
                || Math.Abs(vx) > MaxSpeed || Math.Abs(vy) > MaxSpeed || Math.Abs(vz) > MaxSpeed)
            {
                return connectionPlayer.IsEmpty ? PoseRelayVerdict.NoSeat : PoseRelayVerdict.InvalidPose;
            }

            PoseRelayVerdict verdict = Check(hostTable, connectionPlayer, objectId, px, py, pz, rx, ry, rz, rw);
            if (verdict != PoseRelayVerdict.NotHeld) return verdict;
            PhysicalObjectState physical = hostTable.GetObject(objectId).PhysicalState; // NotHeld: a loose piece of this table
            if (physical == null || physical.Mode != PhysicalObjectMode.Dynamic) return PoseRelayVerdict.NotHeld;
            return physical.ControllingPlayerId == connectionPlayer ? PoseRelayVerdict.Allowed : PoseRelayVerdict.NotController;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool Sane(float value) => Finite(value) && Math.Abs(value) <= MaxDistance;
    }
}
