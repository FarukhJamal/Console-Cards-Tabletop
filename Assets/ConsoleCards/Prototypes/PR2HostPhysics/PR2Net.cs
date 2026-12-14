using System;
using System.Collections.Generic;
using UnityEngine;

namespace ConsoleCards.Prototypes.PR2
{
    internal enum PR2Kind
    {
        HoldBegin,
        HoldInput,
        Release,
        Body,
        Rest,
    }

    /// <summary>PR-2: one message. Positions are table-local, so each view adds its own table offset.</summary>
    internal struct PR2Message
    {
        public PR2Kind Kind;
        public int Piece;
        public int HoldId;
        public int Seq;
        public double HostTime;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Velocity;
        public Vector3 Angular;
        public int Face; // Rest of a die: 1-6; -1 for a pawn
    }

    /// <summary>
    /// PR-2: one direction of a simulated link, in process. A packet is lost or delivered whole; a reliable packet is
    /// never lost (each loss costs it one round trip, as a resend would) and keeps its order.
    /// </summary>
    internal sealed class PR2Link
    {
        private struct Item
        {
            public double At;
            public long Order;
            public PR2Message Message;
        }

        private readonly List<Item> items = new List<Item>(1024);
        private readonly System.Random random;
        private double lastReliableAt;
        private long order;

        public float DelayMs;
        public float JitterMs;
        public float LossPercent;
        public int PacketsLost;
        public int PacketsSent;

        public PR2Link(int seed)
        {
            random = new System.Random(seed);
        }

        private double packetAt;
        private bool packetLost;

        public void BeginPacket(double now, bool reliable)
        {
            PacketsSent++;
            packetAt = now + (DelayMs + random.NextDouble() * JitterMs) / 1000d;
            packetLost = false;
            if (reliable)
            {
                while (random.NextDouble() * 100d < LossPercent) packetAt += 2d * DelayMs / 1000d + 0.02d;
                packetAt = Math.Max(packetAt, lastReliableAt);
                lastReliableAt = packetAt;
            }
            else if (random.NextDouble() * 100d < LossPercent)
            {
                packetLost = true;
                PacketsLost++;
            }
        }

        public void Add(PR2Message message)
        {
            if (packetLost) return;
            items.Add(new Item { At = packetAt, Order = order++, Message = message });
        }

        public void Send(double now, PR2Message message, bool reliable)
        {
            BeginPacket(now, reliable);
            Add(message);
        }

        public bool TryReceive(double now, out PR2Message message)
        {
            int best = -1;
            for (int i = 0; i < items.Count; i++)
            {
                Item item = items[i];
                if (item.At > now) continue;
                if (best < 0 || item.At < items[best].At || (item.At == items[best].At && item.Order < items[best].Order)) best = i;
            }

            if (best < 0)
            {
                message = default;
                return false;
            }

            message = items[best].Message;
            items.RemoveAt(best);
            return true;
        }

        public void Clear()
        {
            items.Clear();
            lastReliableAt = 0d;
        }
    }

    /// <summary>
    /// PR-2: a receiver's buffer of one piece's host samples, played back about one buffer behind the host's clock
    /// (spec §8.2: interpolation, extrapolation capped, a reliable rest pose ends the stream).
    /// </summary>
    internal sealed class PR2Track
    {
        private const int Size = 64;
        private readonly double[] times = new double[Size];
        private readonly Vector3[] positions = new Vector3[Size];
        private readonly Quaternion[] rotations = new Quaternion[Size];
        private readonly Vector3[] velocities = new Vector3[Size];
        private int count;
        private int lastSeq = -1;

        public int DroppedLate;
        public bool Resting = true;
        public double RestTime;
        public int Face = -1;
        public double FaceShownAt;

        public void Reset(Vector3 position, Quaternion rotation)
        {
            count = 0;
            lastSeq = -1;
            Resting = true;
            RestTime = 0d;
            Push(0d, position, rotation, Vector3.zero);
        }

        public void Body(PR2Message message)
        {
            if (message.Seq <= lastSeq)
            {
                DroppedLate++;
                return;
            }

            lastSeq = message.Seq;
            if (Resting && message.HostTime > RestTime) Resting = false;
            if (!Resting) Push(message.HostTime, message.Position, message.Rotation, message.Velocity);
        }

        public void Rest(PR2Message message)
        {
            Resting = true;
            RestTime = message.HostTime;
            Face = message.Face;
            Push(message.HostTime, message.Position, message.Rotation, Vector3.zero);
        }

        private void Push(double time, Vector3 position, Quaternion rotation, Vector3 velocity)
        {
            if (count > 0 && time <= times[count - 1])
            {
                if (time < times[count - 1]) return;
                count--; // same time: the newer sample (a rest pose) wins
            }

            if (count == Size)
            {
                Array.Copy(times, 1, times, 0, Size - 1);
                Array.Copy(positions, 1, positions, 0, Size - 1);
                Array.Copy(rotations, 1, rotations, 0, Size - 1);
                Array.Copy(velocities, 1, velocities, 0, Size - 1);
                count--;
            }

            times[count] = time;
            positions[count] = position;
            rotations[count] = rotation;
            velocities[count] = velocity;
            count++;
        }

        /// <summary>The pose at <paramref name="renderTime"/> (host clock); true when it had to extrapolate.</summary>
        public bool Sample(double renderTime, double maxExtrapolation, out Vector3 position, out Quaternion rotation)
        {
            position = positions[Math.Max(0, count - 1)];
            rotation = rotations[Math.Max(0, count - 1)];
            if (count == 0) return false;
            if (renderTime <= times[0])
            {
                position = positions[0];
                rotation = rotations[0];
                return false;
            }

            for (int i = count - 1; i > 0; i--)
            {
                if (times[i - 1] > renderTime) continue;
                if (renderTime > times[i]) break;
                float t = (float)((renderTime - times[i - 1]) / Math.Max(1e-6, times[i] - times[i - 1]));
                position = Vector3.Lerp(positions[i - 1], positions[i], t);
                rotation = Quaternion.Slerp(rotations[i - 1], rotations[i], t);
                return false;
            }

            int last = count - 1;
            bool restingEnd = Resting && times[last] <= RestTime + 1e-9 && times[last] >= RestTime - 1e-9;
            if (restingEnd) return false;
            double ahead = Math.Min(renderTime - times[last], maxExtrapolation);
            position = positions[last] + velocities[last] * (float)ahead;
            return ahead > 0d;
        }
    }
}
