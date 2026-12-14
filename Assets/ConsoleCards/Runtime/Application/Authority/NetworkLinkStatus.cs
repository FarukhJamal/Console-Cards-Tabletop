using System;
using ConsoleCards.Core.Identifiers;

namespace ConsoleCards.Application.Authority
{
    /// <summary>N1 (doc CONSOLE_CARDS_NETWORK_ARCHITECTURE_SPEC §9): how good a player's link is, for the player-facing ping.</summary>
    public enum NetworkLinkQuality
    {
        /// <summary>No round-trip measurement yet.</summary>
        Unknown = 0,
        Good = 1,
        Fair = 2,
        Poor = 3,
    }

    /// <summary>N1: where a player's connection stands, as one computer knows it.</summary>
    public enum NetworkLinkState
    {
        Unknown = 0,
        /// <summary>This seat is the host's own (no network link of its own).</summary>
        Host = 1,
        Connected = 2,
        /// <summary>Connected, but nothing heard for longer than <see cref="NetworkLinkPolicy.StaleSeconds"/>.</summary>
        Unresponsive = 3,
        /// <summary>The connection is gone; the seat waits for its player.</summary>
        Disconnected = 4,
        /// <summary>This computer lost the host and is getting back in.</summary>
        Reconnecting = 5,
        /// <summary>Back in the room; the host's table has not arrived yet.</summary>
        Resyncing = 6,
        /// <summary>The session is over.</summary>
        Ended = 7,
        /// <summary>
        /// Host only, UNVERIFIED signal: the room was valid in the cloud and then stopped being so while the host still
        /// runs (doc 37 §12.3 E, H-E1). Newcomers and reconnecting guests may not find it. Reported only; nothing is recovered.
        /// </summary>
        RoomOffline = 8,
    }

    /// <summary>
    /// N1: one player's link as this computer knows it. Round trips are in milliseconds, -1 when unknown.
    /// Transport RTT is Fusion's (<c>GetPlayerRtt</c>, which includes the other computer's processing time); application RTT
    /// is the game's own "still here" echo, which also includes the time messages wait in each computer's inbox.
    /// </summary>
    public struct NetworkLinkStatus
    {
        public NetworkLinkState State;
        public NetworkLinkQuality Quality;
        public int TransportRttMs;
        public int AppRttMs;
        public int JitterMs;
        public bool Relayed;

        /// <summary>Seconds since the newest round-trip measurement (-1: none).</summary>
        public float MeasurementAgeSeconds;

        /// <summary>True when the newest measurement is older than <see cref="NetworkLinkPolicy.StaleSeconds"/>.</summary>
        public bool IsStale;

        /// <summary>The round trip to show: the application's when known (what a player feels), else the transport's.</summary>
        public int DisplayRttMs => AppRttMs >= 0 ? AppRttMs : TransportRttMs;

        public static NetworkLinkStatus None => new NetworkLinkStatus
        {
            State = NetworkLinkState.Unknown,
            Quality = NetworkLinkQuality.Unknown,
            TransportRttMs = -1,
            AppRttMs = -1,
            JitterMs = -1,
            MeasurementAgeSeconds = -1f,
        };
    }

    /// <summary>
    /// N1: the read side of the link figures, for any UI (ping chip, roster row). Poll it: <see cref="Version"/> changes
    /// whenever any figure changes, so a view redraws only then. Nothing here allocates.
    /// </summary>
    public interface INetworkLinkStatusSource
    {
        int Version { get; }

        /// <summary>One seat's link (the host's own seat reads <see cref="NetworkLinkState.Host"/>). False: not in this room.</summary>
        bool TryGetLink(PlayerId player, out NetworkLinkStatus status);

        /// <summary>This computer's own link: a guest's to the host, or the host's room state. False outside a room.</summary>
        bool TryGetLocalLink(out NetworkLinkStatus status);
    }

    /// <summary>N1: the quality thresholds (spec §9; to be calibrated from N1 measurements). Pure.</summary>
    public static class NetworkLinkPolicy
    {
        public const int GoodRttMs = 80;
        public const int FairRttMs = 150;
        public const int GoodJitterMs = 20;
        public const int FairJitterMs = 40;

        /// <summary>Three missed "still here" rounds (every 2 s): a figure older than this is stale.</summary>
        public const float StaleSeconds = 6f;

        public static NetworkLinkQuality Classify(int rttMs, int jitterMs, bool stale)
        {
            if (stale) return NetworkLinkQuality.Poor;
            if (rttMs < 0) return NetworkLinkQuality.Unknown;
            int jitter = Math.Max(0, jitterMs);
            if (rttMs < GoodRttMs && jitter < GoodJitterMs) return NetworkLinkQuality.Good;
            if (rttMs < FairRttMs && jitter < FairJitterMs) return NetworkLinkQuality.Fair;
            return NetworkLinkQuality.Poor;
        }

        /// <summary>The state of a connected peer from how long ago anything was heard from it.</summary>
        public static NetworkLinkState ConnectedState(float heardAgeSeconds) =>
            heardAgeSeconds > StaleSeconds ? NetworkLinkState.Unresponsive : NetworkLinkState.Connected;
    }

    /// <summary>
    /// N1: the last few application round trips of one link (fixed size, no allocation after construction): the latest
    /// value, and the jitter as the mean absolute change between consecutive samples (RFC 3550 style, unsmoothed).
    /// </summary>
    public sealed class RoundTripWindow
    {
        public const int Size = 8;
        private readonly int[] samples = new int[Size];
        private int count;
        private int next;

        public int Count => count;

        /// <summary>The newest sample (-1: none).</summary>
        public int Latest => count == 0 ? -1 : samples[(next + Size - 1) % Size];

        public void Add(int milliseconds)
        {
            samples[next] = Math.Max(0, milliseconds);
            next = (next + 1) % Size;
            if (count < Size) count++;
        }

        /// <summary>Mean absolute difference of consecutive samples, in ms (-1 with fewer than two).</summary>
        public int Jitter()
        {
            if (count < 2) return -1;
            int oldest = (next + Size - count) % Size;
            long sum = 0;
            for (int i = 1; i < count; i++)
                sum += Math.Abs(samples[(oldest + i) % Size] - samples[(oldest + i - 1) % Size]);
            return (int)Math.Round(sum / (double)(count - 1));
        }

        public void Clear()
        {
            count = 0;
            next = 0;
        }
    }

    /// <summary>
    /// N1: matches a "still here" message with its echo by a 16-bit number (no clock is sent anywhere). Only the newest
    /// echo counts: an older or unknown number is a stale sample and is dropped. Fixed size, no allocation.
    /// </summary>
    public sealed class AliveEchoTracker
    {
        private const int Slots = 8;
        private readonly ushort[] numbers = new ushort[Slots];
        private readonly double[] sentAt = new double[Slots]; // double: a float clock loses milliseconds after hours
        private readonly bool[] used = new bool[Slots];
        private ushort nextNumber;
        private ushort newestAnswered;
        private bool anyAnswered;

        /// <summary>The number to put in the next "still here" message sent at <paramref name="now"/>.</summary>
        public ushort NextSent(double now)
        {
            ushort number = ++nextNumber;
            int slot = number % Slots;
            numbers[slot] = number;
            sentAt[slot] = now;
            used[slot] = true;
            return number;
        }

        /// <summary>The echo of <paramref name="number"/> arrived at <paramref name="now"/>: the round trip in ms, or -1 (stale or unknown).</summary>
        public int Answered(ushort number, double now)
        {
            int slot = number % Slots;
            if (!used[slot] || numbers[slot] != number) return -1;
            if (anyAnswered && (short)(number - newestAnswered) <= 0) return -1;
            used[slot] = false;
            anyAnswered = true;
            newestAnswered = number;
            double seconds = now - sentAt[slot];
            return seconds < 0d ? -1 : (int)Math.Round(seconds * 1000d);
        }

        public void Reset()
        {
            for (int i = 0; i < Slots; i++) used[i] = false;
            anyAnswered = false;
        }
    }

    /// <summary>
    /// N1: one seat's link on the wire (the host's room figures, <c>MsgLinks</c>): seat id, state, quality, three round
    /// trips (ms; 65535 = unknown), flags (relayed, stale), measurement age (tenths of a second). Little-endian. Pure.
    /// </summary>
    public static class NetworkLinkWire
    {
        public const int EntryBytes = 16 + 1 + 1 + 2 + 2 + 2 + 1 + 2;

        public static void Write(System.IO.BinaryWriter writer, Guid player, NetworkLinkStatus status)
        {
            Span<byte> id = stackalloc byte[16];
            player.TryWriteBytes(id);
            writer.Write(id);
            writer.Write((byte)status.State);
            writer.Write((byte)status.Quality);
            writer.Write(ToWire(status.TransportRttMs));
            writer.Write(ToWire(status.AppRttMs));
            writer.Write(ToWire(status.JitterMs));
            writer.Write((byte)((status.Relayed ? 1 : 0) | (status.IsStale ? 2 : 0)));
            writer.Write(ToWire(status.MeasurementAgeSeconds < 0f ? -1 : (int)Math.Round(status.MeasurementAgeSeconds * 10f)));
        }

        /// <summary>Reads one entry at <paramref name="offset"/>; false when the bytes run out. No allocation.</summary>
        public static bool TryRead(byte[] data, int offset, out Guid player, out NetworkLinkStatus status)
        {
            player = Guid.Empty;
            status = NetworkLinkStatus.None;
            if (data == null || offset < 0 || offset + EntryBytes > data.Length) return false;
            player = new Guid(new ReadOnlySpan<byte>(data, offset, 16));
            int flags = data[offset + 24];
            int age = FromWire(BitConverter.ToUInt16(data, offset + 25));
            status = new NetworkLinkStatus
            {
                State = (NetworkLinkState)data[offset + 16],
                Quality = (NetworkLinkQuality)data[offset + 17],
                TransportRttMs = FromWire(BitConverter.ToUInt16(data, offset + 18)),
                AppRttMs = FromWire(BitConverter.ToUInt16(data, offset + 20)),
                JitterMs = FromWire(BitConverter.ToUInt16(data, offset + 22)),
                Relayed = (flags & 1) != 0,
                IsStale = (flags & 2) != 0,
                MeasurementAgeSeconds = age < 0 ? -1f : age / 10f,
            };
            return true;
        }

        public static ushort ToWire(int value) => value < 0 ? ushort.MaxValue : (ushort)Math.Min(value, ushort.MaxValue - 1);
        public static int FromWire(ushort value) => value == ushort.MaxValue ? -1 : value;
    }

    /// <summary>
    /// N1, host side: the room's cloud state from the transport's "session valid" flag. UNVERIFIED as a detector of a lost
    /// cloud room (doc 37 H-E1): it reports a loss only after the flag was seen valid and then stayed invalid for
    /// <see cref="ConfirmSeconds"/>, so a flag that is never valid on some setup can never raise a false alarm. Pure.
    /// </summary>
    public sealed class RoomCloudWatch
    {
        public const float ConfirmSeconds = 5f;
        private bool seenValid;
        private float invalidSince = -1f;

        public bool IsOffline { get; private set; }

        /// <summary>Feeds one sample. True when <see cref="IsOffline"/> changed.</summary>
        public bool Sample(bool hostingRoom, bool sessionValid, float now)
        {
            bool before = IsOffline;
            if (!hostingRoom)
            {
                Reset();
                return before;
            }

            if (sessionValid)
            {
                seenValid = true;
                invalidSince = -1f;
                IsOffline = false;
            }
            else if (seenValid)
            {
                if (invalidSince < 0f) invalidSince = now;
                if (now - invalidSince >= ConfirmSeconds) IsOffline = true;
            }

            return before != IsOffline;
        }

        public void Reset()
        {
            seenValid = false;
            invalidSince = -1f;
            IsOffline = false;
        }
    }
}
