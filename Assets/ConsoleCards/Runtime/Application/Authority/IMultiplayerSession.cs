using System;
using System.Collections.Generic;

namespace ConsoleCards.Application.Authority
{
    /// <summary>Where this computer is in online play (MP-0, doc 10 §14).</summary>
    public enum MultiplayerSessionState
    {
        Offline = 0,
        Connecting = 1,
        InLobby = 2,
        JoiningRoom = 3,
        InRoom = 4,
        Reconnecting = 5,
        Failed = 6,
    }

    /// <summary>
    /// P8A (owner, 2026-11-13: "distinguish confirmed host departure from an unknown network failure"): why this
    /// computer last left a room. Set when the room is left; None while in a room.
    /// </summary>
    public enum MultiplayerLeaveReason
    {
        None = 0,
        /// <summary>The player left (Leave, or the game closed the connection on purpose).</summary>
        LeftOnPurpose = 1,
        /// <summary>The room is gone: the host closed it or left (the room was not found again).</summary>
        HostClosedRoom = 2,
        /// <summary>The connection broke and could not be made again (the room may still be there).</summary>
        ConnectionFailed = 3,
    }

    /// <summary>One room in the public room list (MP-2).</summary>
    public sealed class OnlineRoomListing
    {
        /// <summary>The room's code: what Join uses ("asia-K7PQ2X").</summary>
        public string Code = string.Empty;

        /// <summary>The name the host gave it.</summary>
        public string Title = string.Empty;

        /// <summary>The game the host has chosen (empty before one is chosen).</summary>
        public string Game = string.Empty;

        public int Players;
        public int MaxPlayers;
        public bool IsOpen;
    }

    /// <summary>How a new room is made (MP-2; owner, 2026-10-26: public rooms in the list, private ones by code).</summary>
    public sealed class OnlineRoomOptions
    {
        public string Title = string.Empty;
        public bool IsPrivate;
        public int MaxPlayers = 8;
    }

    /// <summary>
    /// Online play, without naming the networking product (doc 10 §14; the owner chose Photon Fusion, 2026-10-26).
    /// The product's code lives in its own assembly (ConsoleCards.Networking) and is the only code that sees its types.
    /// MP-0: connect and leave. MP-2: the room list, making and joining rooms by code, and messages between the
    /// computers in a room (bytes; what they mean is the table's business, not the product's). A connection is a
    /// number that stays the same while that computer stays in the room.
    /// </summary>
    public interface IMultiplayerSession
    {
        MultiplayerSessionState State { get; }

        /// <summary>What is happening, in plain words for the player ("Connected (asia). 3 rooms open.").</summary>
        string Status { get; }

        /// <summary>P8A: why this computer last left a room (None while in one).</summary>
        MultiplayerLeaveReason LastLeaveReason { get; }

        /// <summary>The server region in use, empty until connected.</summary>
        string Region { get; }

        /// <summary>P8A (owner, 2026-11-10): the server region the player chose for the room list and new rooms.</summary>
        string PreferredRegion { get; }

        /// <summary>P8A: picks the server region (kept for the next start); out of a room, the room list reconnects there.</summary>
        void SetPreferredRegion(string region);

        /// <summary>Rooms in the room list (public rooms only).</summary>
        int VisibleRoomCount { get; }

        /// <summary>The public rooms in this region (updated while in the lobby).</summary>
        IReadOnlyList<OnlineRoomListing> Rooms { get; }

        /// <summary>True when this computer hosts the room.</summary>
        bool IsHost { get; }

        /// <summary>The room's code while in a room (give it to friends), else empty.</summary>
        string RoomCode { get; }

        /// <summary>The room's name while in a room, else empty.</summary>
        string RoomTitle { get; }

        /// <summary>True when the room is private (not in the list; joined by its code).</summary>
        bool RoomIsPrivate { get; }

        /// <summary>This computer's connection in the room (-1 when not in one).</summary>
        int LocalConnection { get; }

        /// <summary>
        /// N1: the transport's round trip in seconds. The host asks about a guest's connection; a guest gets its own to the
        /// host (the connection is ignored). Relayed: the link goes through the cloud relay. False when not known yet.
        /// </summary>
        bool TryGetRoundTrip(int connection, out float seconds, out bool relayed);

        /// <summary>N1, host only: whether the room's session is valid in the cloud right now (true when not hosting).</summary>
        bool HostSessionValid { get; }

        /// <summary>Raised on the main thread whenever <see cref="State"/>, <see cref="Status"/> or the room list changes.</summary>
        event Action Changed;

        /// <summary>Host only: another computer came into the room.</summary>
        event Action<int> ConnectionJoined;

        /// <summary>Host only: a computer left the room (or lost its connection).</summary>
        event Action<int> ConnectionLeft;

        /// <summary>A message from another computer in the room: who sent it, and its bytes (a copy, kept by the reader).</summary>
        event Action<int, byte[]> MessageReceived;

        /// <summary>Connects to the cloud and the room list (nothing happens when already connected).</summary>
        void ConnectToLobby();

        /// <summary>Makes a room and hosts it.</summary>
        void CreateRoom(OnlineRoomOptions options);

        /// <summary>Joins a room by its code (from the list or from a friend).</summary>
        void JoinRoom(string code);

        /// <summary>Leaves the room and goes back to the room list.</summary>
        void LeaveRoom();

        /// <summary>Host only: what the room list shows about the room (the game chosen; open or full).</summary>
        void UpdateRoom(string game, bool open);

        /// <summary>Client: sends bytes to the host. Host: does nothing.</summary>
        void SendToHost(byte[] data, int offset, int count);

        /// <summary>Host: sends bytes to one computer in the room.</summary>
        void SendTo(int connection, byte[] data, int offset, int count);

        /// <summary>MP-5: the host has gone and this computer is next: it hosts the same room code (the table goes on).</summary>
        void TakeOverRoom();

        /// <summary>MP-5: the host has gone and another computer takes over: keep trying to get back in for a while.</summary>
        void ExpectNewHost(float seconds);

        /// <summary>Host: closes one computer's connection (a room that is full, a different game version).</summary>
        void Disconnect(int connection);

        /// <summary>Leaves any room and the cloud.</summary>
        void Disconnect();
    }

    /// <summary>
    /// P8A (owner, 2026-11-10: "if your server is not available, you can join Asia's one"): the server regions a
    /// player can pick, by the networking product's region code. A room's code starts with its region, so a friend
    /// joining by code always reaches the right one.
    /// </summary>
    public static class OnlineRegions
    {
        public static readonly string[] Codes = { "eu", "asia", "in", "uae", "jp", "kr", "us", "usw", "sa", "au", "za" };

        public static readonly string[] Names =
        {
            "EUROPE", "ASIA", "INDIA", "UAE", "JAPAN", "KOREA", "US EAST", "US WEST", "S. AMERICA", "AUSTRALIA", "S. AFRICA",
        };

        public static string NameOf(string code)
        {
            for (int i = 0; i < Codes.Length; i++)
                if (string.Equals(Codes[i], code, StringComparison.OrdinalIgnoreCase)) return Names[i];
            return string.IsNullOrEmpty(code) ? "EUROPE" : code.ToUpperInvariant();
        }
    }

    /// <summary>
    /// The one place the game finds online play. The networking assembly sets the factory when the game starts; the
    /// rest of the game only asks for <see cref="Current"/> and never names the product.
    /// </summary>
    public static class MultiplayerSessions
    {
        private static Func<IMultiplayerSession> factory;
        private static IMultiplayerSession current;

        /// <summary>True when a networking product is in the build.</summary>
        public static bool IsAvailable => factory != null;

        /// <summary>The session, made the first time it is asked for (null when no product is in the build).</summary>
        public static IMultiplayerSession Current
        {
            get
            {
                if (current == null && factory != null) current = factory();
                return current;
            }
        }

        /// <summary>Called once by the networking assembly at start-up.</summary>
        public static void SetFactory(Func<IMultiplayerSession> create)
        {
            factory = create;
        }

        /// <summary>
        /// P7 (s155): raised when the game (or Play mode) is ending, before the connection closes, so a guest can say
        /// goodbye to its host while it still can (without it a closed window was only noticed by the transport).
        /// </summary>
        public static event Action Leaving;

        /// <summary>Called by the networking assembly when the game is ending, before it disconnects.</summary>
        public static void RaiseLeaving()
        {
            Action listeners = Leaving;
            if (listeners == null) return;
            foreach (Delegate listener in listeners.GetInvocationList())
            {
                try { ((Action)listener)(); }
                catch (Exception) { } // leaving goes on
            }
        }

        /// <summary>Forgets the session (play mode starting again in the Editor).</summary>
        public static void Reset()
        {
            current?.Disconnect();
            current = null;
            factory = null;
            Leaving = null;
        }
    }
}
