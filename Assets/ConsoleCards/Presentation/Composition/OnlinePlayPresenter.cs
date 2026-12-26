using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ConsoleCards.Application.Authority;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates;
using ConsoleCards.Presentation.Content;
using ConsoleCards.Presentation.UI;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// MP-2 (owner, 2026-10-26/27): online play's room and players. PLAY ONLINE on the Player profile screen connects
    /// to the room list (Lobby); a player makes a room (public: in the list; private: joined by its code) or joins one;
    /// in the Room everyone picks a colour and a seat and says READY; the host chooses the game and starts it for
    /// everyone. The host is one player's computer: it keeps the room's list of players and puts the table's changes in
    /// one order (OnlinePlayPresenter.Table.cs).
    /// A player is known by a key that stays the same while the game runs, so a computer that lost its connection and
    /// comes back gets its own seat (and the table) again; a seat whose player is away is played by the host until they
    /// are back. When the host leaves, the room closes and every computer keeps the table, offline.
    /// </summary>
    internal sealed partial class OnlinePlayPresenter
    {
        internal const int MaxMembers = 8;
        private const int Protocol = 7; // DRAWFIX: MsgCommands (a step of several commands in one message). R4: host commands, checks and piece records carry the host's revision; MsgRefused. R5: pose message v2 (numbered, with velocity and the moving player); N3b: turn outcomes (MsgTurnOutcome); N2a: drawings changes (MsgMarks); an older copy is refused at its hello
        private const float HelloSeconds = 15f;
        private const float LobbyGraceSeconds = 60f;

        private const byte MsgHello = 1;
        private const byte MsgWelcome = 2;
        private const byte MsgRoster = 3;
        private const byte MsgReady = 4;
        private const byte MsgColour = 5;
        private const byte MsgSeat = 6;
        private const byte MsgCommand = 7;
        private const byte MsgTable = 8;
        private const byte MsgNeedTable = 9;
        private const byte MsgPoses = 10;
        private const byte MsgKick = 11;
        private const byte MsgCheck = 12;
        private const byte MsgDeal = 13;
        private const byte MsgBye = 14;
        // HOST-CLOSE (owner, 2026-11-27): host → guests: the host is closing the room on purpose (left it, quit, or Play
        // mode ended), so a guest ends the session at once instead of trying to get back into a room that is gone (that
        // try ended in Fusion's red "StartGame Failed: GameNotFound" on every guest).
        private const byte MsgRoomClosing = 30;
        private const byte MsgContent = 15; // MP-4: the host's game saves (not numbered: it can be large)
        private const byte MsgUndo = 16; // MP-5: a joined player's Undo / Redo, run by the host
        private const byte MsgNotice = 17; // MP-5: a line from the host for one player
        private const byte MsgTurnOutcome = 34; // reserved (R6): N3b's turn outcome, never sent since R4 (turn steps are host commands); the number is not used again
        private const byte MsgEndTurn = 19; // reserved (R6): AUTH-ET's End Turn request, never sent since R4 (End Turn is TrapFloorEndTurnCommand); the number is not used again
        private const byte MsgPiece = 20; // P8A: host → guest, in order: the host's record of one loose piece after a refused move
        private const byte MsgLevel = 21; // ASSIST-ORDER: host → guest, in order with the host's commands: the room's new Assist level

        // This computer in a room: the same while the game runs (a lost connection keeps it, a restart does not).
        // REJOIN-1 (2026-11-05): in a room the key is the one saved for that room in this profile, so a restart gets the
        // same seat back (UseRejoinKey). The instance id tells two running copies apart (a duplicate is refused).
        private static Guid clientKey = Guid.NewGuid();
        private static Guid processInstance = Guid.NewGuid();
        private string watchNotice; // REJOIN-1 / SEC-3 UI: why this computer has no table (shown on the Room screen)

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void NewKey()
        {
            clientKey = Guid.NewGuid();
            processInstance = Guid.NewGuid();
            freshKey = Guid.Empty;
        }

        private const string RejoinFileName = "rejoin.txt";

        // ONLINE-FIX (owner, 2026-11-25): two running copies on one profile share the saved seat key, so the joining copy
        // sent the host's own key and was sent away. That copy now joins once more with a key of its own for this room
        // (not saved: a restart of that copy does not get the seat back).
        private const string HostKeyReason = "That seat key belongs to the host.";
        private static string freshKeyRoom;
        // REJOIN-2 (owner playtest, 2026-12-22: a copy that left and rejoined got a new seat): that key is made once and
        // kept for every join of the room by this running copy, so leaving and rejoining gets the same seat back.
        private static Guid freshKey;
        private string pendingFreshJoin;
        private bool freshJoinDue; // the lobby is back: join on the next Tick, not inside the session's own call

        // The saved key for this room (renewed), or a new one saved for next time. Never sent anywhere but the hello.
        private void UseRejoinKey(string roomCode)
        {
            if (!string.IsNullOrEmpty(freshKeyRoom) && string.Equals(freshKeyRoom, roomCode, StringComparison.Ordinal))
            {
                if (freshKey == Guid.Empty) freshKey = Guid.NewGuid(); // ONLINE-FIX: this profile hosts the room in another copy
                clientKey = freshKey;
                Debug.Log("[Online] Using a new seat key for this room (this profile hosts it in another running copy).");
                return;
            }

            try
            {
                string folder = System.IO.Path.Combine(host.EnsureProfile().ActiveFolder, "online");
                string file = System.IO.Path.Combine(folder, RejoinFileName);
                string text = System.IO.File.Exists(file) ? System.IO.File.ReadAllText(file) : string.Empty;
                RejoinCredentialBook book = RejoinCredentialBook.Parse(text, DateTime.UtcNow);
                clientKey = book.KeyFor(roomCode, DateTime.UtcNow, out bool reused);
                System.IO.Directory.CreateDirectory(folder);
                System.IO.File.WriteAllText(file, book.Serialize());
                Debug.Log(reused // the room code is never logged
                    ? "[Online] Using this profile's saved seat key for this room."
                    : "[Online] New seat key for this room.");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Online] The seat key could not be saved ({exception.Message}); a restart will not get the seat back.");
            }
        }

        private readonly TabletopComposition host;
        private IMultiplayerSession session;
        private bool subscribed;
        private MultiplayerSessionState lastState = MultiplayerSessionState.Offline;
        private string lastRoomCode; // P8A: the last room this computer was in (Rejoin)
        private bool hosting;
        private bool welcomed;
        // LOBBY-JOIN (owner, 2026-12-21): a joining guest's Room screen waits for the host's roster (or RoomPageWaitSeconds).
        private bool roomPageOnRoster;
        private float roomPageDueAt;
        private const float RoomPageWaitSeconds = 5f;
        private string roomGame = string.Empty;
        private bool roomStarted;
        private string notice;
        private string roomNotice; // shown on the Room screen for a few seconds
        private float roomNoticeUntil;
        private readonly List<Member> members = new List<Member>(MaxMembers);
        private readonly List<Waiting> waiting = new List<Waiting>(4);
        private readonly Queue<Incoming> inbox = new Queue<Incoming>(32);
        private readonly MemoryStream outStream = new MemoryStream(1024);
        private readonly BinaryWriter writer;

        private sealed class Member
        {
            public Guid Key;
            // SEC-1 (2026-11-05): true when Key is only the public id of the member's secret key (what the roster
            // carries). A computer that rejoins proves itself with the secret key; the public id alone gets nothing.
            public bool KeyIsPublic;
            public bool WatchNoticeSent; // SEC-3: told once per connection that watching is not available yet
            public Guid Instance; // REJOIN-1: the running copy behind the current connection (host only)
            public string Name = string.Empty;
            public int Colour;
            public bool Ready;
            public bool Connected = true;
            public bool IsHost;
            public Guid Player; // the table seat this computer plays (empty: watching)
            public int Connection = -1; // host only
            public float LeftAt = -1f; // host only
            public float StagedCleanupAt = -1f; // host only, P7: when a departed guest's staged payment goes back
            public long SentSeq; // host only: ordered messages sent to this computer
            public string ContentHash = string.Empty; // host only: the host content this computer has (MP-4)
            public byte[] ContentBundle; // host only, CONTENT-1: the bundle being sent to it in parts (null: no transfer)
            public string ContentSending = string.Empty; // host only, CONTENT-1: the hash of that bundle
            public int ContentNext; // host only, CONTENT-1: the next part to send
            public int ContentAcked = -1; // host only, CONTENT-1: the highest part it confirmed
            public float ContentProgressAt; // host only, CONTENT-STALL: when the transfer last moved on
            public float LastHeardAt = -1f; // host only, audit T-3: when anything last came from it
            public bool SendsAlive; // host only, audit T-3: it says "still here", so its silence means it is gone
            public readonly Inbox FromClient = new Inbox(); // host only: ordered messages from it
            public Guid LinkKey; // LOBBY-PING: the key LinkPublicId was made from
            public Guid LinkPublicId; // LOBBY-PING: its public id, made once (no hashing on each read)
        }

        private struct Waiting
        {
            public int Connection;
            public float Until;
            public bool Kicked;
        }

        private struct Incoming
        {
            public int Connection;
            public byte[] Data;
            public float At; // M0 NET-DIAG: when it arrived (the wait in the inbox is one stage of a confirm)
        }

        private sealed class Inbox
        {
            public long Expected = 1;
            public readonly SortedDictionary<long, byte[]> Early = new SortedDictionary<long, byte[]>();
            public float GapSince = -1f;

            public void Reset()
            {
                Expected = 1;
                Early.Clear();
                GapSince = -1f;
            }
        }

        internal OnlinePlayPresenter(TabletopComposition host)
        {
            this.host = host;
            writer = new BinaryWriter(outStream, Encoding.UTF8, true);
        }

        // ---------- what the rest of the game asks ----------

        /// <summary>True while this computer is in a room (or getting back into one).</summary>
        internal bool InRoom => session != null
            && (session.State == MultiplayerSessionState.InRoom || session.State == MultiplayerSessionState.Reconnecting);

        /// <summary>True when this computer hosts its room.</summary>
        internal bool IsHosting => hosting && InRoom;

        internal int MemberCount => members.Count;

        /// <summary>
        /// HUD-GENERIC (owner, 2026-12-22): the shared table's players for the status strip, in the room's order: name,
        /// chosen colour (faded while away), whether it is their turn. Watchers are left out. False offline.
        /// </summary>
        internal bool FillTablePlayers(List<TrapFloorHudPlayer> players, PlayerId turn)
        {
            if (!sharedTable) return false;
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (member.Player == Guid.Empty) continue;
                Color colour = TabletopComposition.ColourByIndex(member.Colour);
                if (!member.Connected) colour.a = 0.35f;
                players.Add(new TrapFloorHudPlayer(member.Name, colour, member.Player == turn.Value, new PlayerId(member.Player),
                    TabletopComposition.ColourWordByIndex(member.Colour)));
            }

            return true;
        }

        /// <summary>The colour this computer plays at the shared table (null: offline, or watching).</summary>
        internal Color? OwnTableColour
        {
            get
            {
                if (!sharedTable) return null;
                Member me = Me();
                return me != null && me.Player != Guid.Empty ? TabletopComposition.ColourByIndex(me.Colour) : (Color?)null;
            }
        }

        /// <summary>The name a seat's player plays under (null: no one in the room has that seat).</summary>
        internal string NameOf(PlayerId player)
        {
            if (!sharedTable || player.IsEmpty) return null;
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].Player == player.Value) return members[i].Name;
            }

            return null;
        }

        /// <summary>
        /// True when the seat is played on this computer: offline every seat is; online a joined computer plays its
        /// own seat, and the host its own, the open seats and the seats of players who are away.
        /// </summary>
        /// <summary>
        /// P7 (s154): the player plays on a joined computer that is connected now, whether or not the host is running a
        /// request for them at this moment (IsLocalPlayer answers true then, for the checked request's own steps).
        /// </summary>
        internal bool IsPlayerOnAnotherComputer(PlayerId player)
        {
            // A private room is not a shared table (each computer has its own), but its guests still play elsewhere.
            if ((!sharedTable && !IsPrivateHost) || !hosting || player.IsEmpty) return false;
            for (int i = 0; i < members.Count; i++)
                if (members[i].Player == player.Value) return !members[i].IsHost && members[i].Connected;
            return false;
        }

        /// <summary>
        /// P8A: on the host of a private room, the player belongs to a joined computer, connected at this moment or not.
        /// (IsPlayerOnAnotherComputer answers false while that computer is still joining, which made the host take a
        /// guest's question on its own screen.)
        /// </summary>
        internal bool IsGuestsPlayer(PlayerId player)
        {
            if (!IsPrivateHost || !hosting || player.IsEmpty) return false;
            for (int i = 0; i < members.Count; i++)
                if (members[i].Player == player.Value) return !members[i].IsHost;
            return false;
        }

        /// <summary>
        /// AVATAR-WAIT (two-copy test, 2026-11-27): on the host, the player's computer is still being sent the room's
        /// content (it has no table yet, so it cannot have been asked anything). Allocation free.
        /// </summary>
        internal bool IsReceivingContent(PlayerId player)
        {
            if (!hosting || player.IsEmpty) return false;
            for (int i = 0; i < members.Count; i++)
                if (members[i].Player == player.Value) return !members[i].IsHost && members[i].ContentBundle != null;
            return false;
        }

        // P8A diagnostics: how this computer sees the room and that player (no keys, no ids).
        internal string DescribeForDraft(PlayerId player)
        {
            string who = "not a room member";
            for (int i = 0; i < members.Count; i++)
                if (members[i].Player == player.Value)
                    who = (members[i].IsHost ? "the host's player" : "a guest's player") + (members[i].Connected ? ", connected" : ", not connected");
            return $"private host {IsPrivateHost}, hosting {hosting}, shared table {sharedTable}, private dev session {PrivateDevSession.Enabled}, {members.Count} member(s), {who}";
        }

        internal bool IsLocalPlayer(PlayerId player)
        {
            if (!sharedTable || player.IsEmpty) return true;
            Guid id = player.Value;
            if (!hosting) return id == myPlayer;
            if (hostActingFor != Guid.Empty && id == hostActingFor) return true; // AUTH-ET: the host runs a checked request
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                // P8A (owner, 2026-11-13): a seat whose computer lost its connection is not played here (it waits).
                if (member.Player == id) return member.IsHost;
            }

            return true;
        }

        // ---------- the lobby ----------

        /// <summary>PLAY ONLINE: connects to the room list and shows it.</summary>
        internal void OpenLobby()
        {
            if (!MultiplayerSessions.IsAvailable)
            {
                host.GameSelectPanel.ShowGameSelect("Online play is not set up in this build (the networking package is missing).");
                return;
            }

            Connect();
            ShowFrontEnd(InRoom ? FrontEndPage.Room : FrontEndPage.Lobby, null);
            if (session.State == MultiplayerSessionState.Failed || session.State == MultiplayerSessionState.Offline)
            {
                session.ConnectToLobby();
            }
        }

        internal void CreateRoom(string title, bool isPrivate)
        {
            Connect();
            notice = null;
            roomClosingSent = false; // HOST-CLOSE
            session.CreateRoom(new OnlineRoomOptions
            {
                Title = string.IsNullOrWhiteSpace(title) ? DefaultRoomTitle() : title,
                IsPrivate = isPrivate,
                MaxPlayers = MaxMembers,
            });
        }

        // P8A (owner, 2026-11-10): the server region, picked on the online screen.
        internal void SetServerRegion(string code)
        {
            if (!MultiplayerSessions.IsAvailable) return;
            Connect();
            notice = null;
            session?.SetPreferredRegion(code);
            RefreshFrontEnd();
        }

        internal void JoinRoom(string code)
        {
            Connect();
            notice = null;
            hostClosedRoom = false;
            session.JoinRoom(code);
        }

        internal void LeaveRoom()
        {
            if (session == null || !InRoom) return;
            if (!hosting) SendSmall(MsgBye);
            else TellGuestsRoomClosing();
            session.LeaveRoom();
        }

        internal void ToggleReady()
        {
            Member me = Me();
            if (me == null || hosting) return;
            me.Ready = !me.Ready;
            BeginMessage(MsgReady);
            writer.Write(me.Ready);
            SendToHost();
            RefreshFrontEnd();
        }

        // COLOUR-PICK (owner, 2026-12-22): the Room screen shows every colour and one is picked by a click. A guest sends
        // it in MsgColour as PickColourBase + colour (the old payload, -1 or +1, still cycles).
        private const int PickColourBase = 1000;

        internal void PickColour(int colour)
        {
            Member me = Me();
            if (me == null || colour < 0 || colour >= TabletopComposition.SeatColourCount) return;
            if (hosting)
            {
                me.Colour = PickedColour(me, colour);
                BroadcastRoster();
                RefreshFrontEnd();
                return;
            }

            BeginMessage(MsgColour);
            writer.Write(PickColourBase + colour);
            SendToHost();
        }

        // The colour asked for when it is free; otherwise the member keeps its own (another player has it).
        private int PickedColour(Member member, int colour) =>
            colour >= 0 && colour < TabletopComposition.SeatColourCount && !ColourTaken(colour, member) ? colour : member.Colour;

        // N6 (QA 2026-12-22: guests saw NO GAME CHOSEN, and the lobby list "choosing a game", until START): the game the
        // host picks for the room is shown to everyone as soon as it is picked. START still deals it.
        internal void HostPickedGame(string gameName)
        {
            if (!hosting || !InRoom || roomStarted || string.IsNullOrEmpty(gameName) || gameName == roomGame) return;
            roomGame = gameName;
            BroadcastRoster();
            RefreshFrontEnd();
        }

        internal void CycleColour(int step)
        {
            Member me = Me();
            if (me == null) return;
            if (hosting)
            {
                me.Colour = NextFreeColour(me, step);
                BroadcastRoster();
                RefreshFrontEnd();
                return;
            }

            BeginMessage(MsgColour);
            writer.Write(step);
            SendToHost();
        }

        internal void CycleSeat(int step)
        {
            Member me = Me();
            if (me == null || sharedTable) return;
            if (hosting)
            {
                MoveSeat(me, step);
                BroadcastRoster();
                RefreshFrontEnd();
                return;
            }

            BeginMessage(MsgSeat);
            writer.Write(step);
            SendToHost();
        }

        private void Connect()
        {
            if (session == null) session = MultiplayerSessions.Current;
            if (session == null || subscribed) return;
            session.Changed += OnSessionChanged;
            session.ConnectionJoined += OnConnectionJoined;
            session.ConnectionLeft += OnConnectionLeft;
            session.MessageReceived += OnMessageReceived;
            MultiplayerSessions.Leaving -= SayGoodbyeOnQuit;
            MultiplayerSessions.Leaving += SayGoodbyeOnQuit;
            subscribed = true;
            lastState = session.State;
        }

        // P7 (s155): the window is closing: a guest tells its host while the connection is still open (Bye), so the host
        // knows at once instead of waiting for the transport to notice.
        private void SayGoodbyeOnQuit()
        {
            if (session == null || !InRoom) return;
            if (hosting)
            {
                TellGuestsRoomClosing();
                return;
            }

            if (goodbyeSent) return;
            goodbyeSent = true;
            SendSmall(MsgBye);
            Debug.Log("[Online] Leaving: told the host this window is closing.");
        }

        private bool goodbyeSent;
        private bool roomClosingSent;
        private bool hostClosedRoom; // HOST-CLOSE: this guest's host said it was closing the room

        // HOST-CLOSE: the host tells every guest it is closing the room while the connection is still open (best effort,
        // like a guest's Bye: a crash or a lost connection still ends with the guest's reconnect tries).
        private void TellGuestsRoomClosing()
        {
            if (session == null || !InRoom || !hosting || roomClosingSent) return;
            roomClosingSent = true;
            BeginMessage(MsgRoomClosing);
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (!member.IsHost && member.Connected && member.Connection >= 0) SendTo(member);
            }

            Debug.Log("[Online] Closing the room: told the guests.");
        }

        /// <summary>The game's scene is closing (a profile switch reloads it): leave the room cleanly.</summary>
        internal void Dispose()
        {
            if (session == null) return;
            if (InRoom && !hosting) SendSmall(MsgBye);
            else if (InRoom) TellGuestsRoomClosing(); // HOST-CLOSE
            session.Disconnect(); // the scene is going (Play mode ends, or a profile switch reloads it): no reconnecting
            ContentPackStore.RoomRoot = null; // MP-4: the next scene reads the profile's own saves
            ContentPackStore.RoomIsOwn = false;
            RoomContentFiles.Clear(); // ROOM-MEM
            if (subscribed)
            {
                session.Changed -= OnSessionChanged;
                session.ConnectionJoined -= OnConnectionJoined;
                session.ConnectionLeft -= OnConnectionLeft;
                session.MessageReceived -= OnMessageReceived;
                MultiplayerSessions.Leaving -= SayGoodbyeOnQuit;
                subscribed = false;
            }

            StopSharing();
        }

        // ---------- the session ----------

        private void OnSessionChanged()
        {
            MultiplayerSessionState now = session.State;
            bool wasIn = lastState == MultiplayerSessionState.InRoom || lastState == MultiplayerSessionState.Reconnecting;
            bool isIn = now == MultiplayerSessionState.InRoom || now == MultiplayerSessionState.Reconnecting;
            MultiplayerSessionState before = lastState;
            lastState = now;
            if (now != before) roomNotice = null;

            if (now == MultiplayerSessionState.InRoom && before != MultiplayerSessionState.InRoom)
            {
                EnteredRoom(before == MultiplayerSessionState.Reconnecting);
            }
            else if (wasIn && !isIn)
            {
                LeftRoom(session.Status);
            }
            else if (now == MultiplayerSessionState.Reconnecting && before == MultiplayerSessionState.InRoom)
            {
                if (sharedTable && !hosting) LinkLost(); // P8A: the table freezes and says so
                hostLossCheck = true; // MP-5: next frame (not inside the session's own call): the next player may take over
            }

            // ONLINE-FIX: leaving goes Offline first and only then back to the lobby; the session takes a join only from
            // the lobby, so the new join waits for InLobby and runs on the next Tick.
            if (!string.IsNullOrEmpty(pendingFreshJoin) && now == MultiplayerSessionState.InLobby) freshJoinDue = true;

            RefreshFrontEnd();
        }

        private void EnteredRoom(bool again)
        {
            hosting = session.IsHost;
            if (hosting && again && takingOver)
            {
                TookOverRoom(); // MP-5: the host left and this computer hosts the room now
                RefreshFrontEnd();
                return;
            }

            takingOver = false;
            welcomed = false;
            clientInbox.Reset();
            clientSeq = 0;
            lastRoomCode = session.RoomCode; // P8A: kept for Rejoin after an ended session
            if (!again)
            {
                watchNotice = null;
                UseRejoinKey(session.RoomCode); // REJOIN-1: the same key as last time in this room, for this profile
            }

            if (hosting)
            {
                members.Clear();
                waiting.Clear();
                members.Add(new Member
                {
                    Key = clientKey,
                    Name = ProfileName(),
                    Colour = 0,
                    Ready = true,
                    IsHost = true,
                    Connection = session.LocalConnection,
                    Player = Guid.NewGuid(),
                });
                roomGame = string.Empty;
                roomStarted = false;
                PlayAssist.UseRoomLevel(PlayAssist.LocalLevel, false); // ASSIST-ROOM: the host's level is the room's
                StopSharing();
                session.UpdateRoom(roomGame, true);
                ShowFrontEnd(FrontEndPage.Room, null);
                return;
            }

            SendHello();
            if (again)
            {
                if (sharedTable) LinkBackInRoom(); // P8A: still frozen until the host's table is applied
                return;
            }

            members.Clear();
            // LOBBY-JOIN: the Room screen opens with the host's roster, not before it, so it never shows empty first, and a
            // join the host turns away (this profile hosts the room in another copy and joins again) stays on the list
            // instead of going Room, list, Room.
            roomPageOnRoster = true;
            roomPageDueAt = Time.unscaledTime + RoomPageWaitSeconds;
            RefreshFrontEnd();
        }

        // LOBBY-JOIN: the joining guest's Room screen, once (with the roster, or when the wait runs out).
        private void ShowRoomPage()
        {
            if (!roomPageOnRoster) return;
            roomPageOnRoster = false;
            if (InRoom) ShowFrontEnd(FrontEndPage.Room, null);
        }

        private void LeftRoom(string why)
        {
            if (InPrivateSession) EndPrivateSession(why); // PRIVACY-P4: no filtered table is kept as a game
            bool hadTable = sharedTable;
            bool joinedTable = sharedTable && !hosting && !InPrivateSession;
            LinkLeft(joinedTable); // P8A: a joined table lost (not left on purpose) stays frozen and says why
            StopSharing();
            ForgetRoomContent(); // MP-4: back to this profile's own cards, decks and rules
            members.Clear();
            waiting.Clear();
            inbox.Clear();
            hosting = false;
            welcomed = false;
            roomGame = string.Empty;
            roomStarted = false;
            PlayAssist.ClearRoomLevel(); // ASSIST-ROOM: this computer's own level again
            roomPageOnRoster = false; // LOBBY-JOIN
            sentAssist = -1;
            if (hadTable)
            {
                host.ShowMessage(TableIsStale ? why : $"{why} The table stays on this computer, offline.");
                if (IsFrontEndOpen()) host.runtimeUi.KeepPanelsOnNextRefresh(); // LEAVE on the Room screen goes to the Lobby
                if (host.IsInitialized) host.SessionService.ShowActiveSessionUi(); // the seats' names and Undo come back
            }

            if (IsFrontEndOpen()) ShowFrontEnd(FrontEndPage.Lobby, null);
        }

        private void OnConnectionJoined(int connection)
        {
            if (!hosting) return;
            waiting.Add(new Waiting { Connection = connection, Until = Time.unscaledTime + HelloSeconds });
        }

        private void OnConnectionLeft(int connection)
        {
            if (!hosting) return;
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                if (waiting[i].Connection == connection) waiting.RemoveAt(i);
            }

            ForgetJoinRequest(connection);
            Member member = MemberAt(connection);
            // P7 (s155): every leave is logged (the private path showed nothing, which read as "never detected").
            Debug.Log(member == null
                ? $"[Online] Connection {connection} closed (no member: it said goodbye already, had not said hello, or a newer connection replaced it)."
                : $"[Online] {member.Name}'s connection closed (connection {connection}); their seat waits for them.");
            if (member == null) return;
            member.Connected = false;
            member.Connection = -1;
            member.Ready = false;
            member.LeftAt = Time.unscaledTime;
            PrivateMemberGone(member, false); // P7: the connection dropped: its staged payment waits for it a while
            // P8A (owner, 2026-11-13: "no automatic turn skipping, impersonation or host takeover of the guest seat"): the
            // seat waits; nothing on this computer plays it meanwhile.
            if (sharedTable || privateHosting)
                TellHostGuestGone($"{member.Name} lost the connection. Their seat, pieces and turn wait for them; the game goes on once they are back.");
            BroadcastRoster();
            RefreshFrontEnd();
        }

        // Owner, 2026-12-19 ("when a client leaves, there's no notification for the host"): ShowMessage is an Info line, hidden
        // unless Show Action Messages is on, so a guest leaving is a notice that pops up. When no guest is left in a game, the
        // host's table says so with the same kind of chip a guest's table shows when the host leaves.
        private bool guestsGoneChipShown;

        private void TellHostGuestGone(string line)
        {
            host.ShowNotice(line);
            if (!hosting || (!sharedTable && !privateHosting) || host.runtimeUi == null) return;
            for (int i = 0; i < members.Count; i++)
            {
                if (!members[i].IsHost && members[i].Connected) return;
            }

            guestsGoneChipShown = true;
            Chip("ROOM EMPTY", TableNoticeTone.Caution, "Every guest has left",
                "Their seats, pieces and turns wait for them, and the room stays open so they can rejoin. "
                    + "Keep the table open to wait, or return to the main menu (that closes the room).",
                "Keep Waiting", CloseGuestsGoneChip, "Main Menu", () =>
                {
                    guestsGoneChipShown = false;
                    ReturnToMainMenu();
                });
        }

        private void CloseGuestsGoneChip()
        {
            if (!guestsGoneChipShown) return;
            guestsGoneChipShown = false;
            CloseChip();
        }

        // Messages are read in the table's Update (never in the middle of a move or a rebuild).
        private void OnMessageReceived(int connection, byte[] data)
        {
            if (data == null || data.Length == 0) return;
            inbox.Enqueue(new Incoming { Connection = connection, Data = data, At = Time.unscaledTime });
        }

        /// <summary>Every frame, from the table's Update: messages, the room's timers and the table's sync.</summary>
        internal void Tick()
        {
            if (session == null) return;
            float now = Time.unscaledTime;
            int budget = 64;
            while (inbox.Count > 0 && budget-- > 0 && !host.rebuildingFromUndo && !Replicated.InsideCommand)
            {
                Incoming message = inbox.Dequeue();
                DiagInboxWait(now - message.At); // M0 NET-DIAG
                try
                {
                    if (hosting) HostRead(message.Connection, message.Data);
                    else ClientRead(message.Data);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[Online] A message could not be read: {exception.Message}");
                    if (!hosting && sharedTable) RequestTable("a message could not be read", WholeTableCause.ReadFailed);
                }
            }

            if (hostLossCheck)
            {
                hostLossCheck = false;
                if (session.State == MultiplayerSessionState.Reconnecting) HostMayHaveLeft();
            }

            if (roomPageOnRoster && Time.unscaledTime >= roomPageDueAt) ShowRoomPage(); // LOBBY-JOIN: no roster yet

            if (freshJoinDue)
            {
                freshJoinDue = false;
                string code = pendingFreshJoin; // ONLINE-FIX: out of the room again, so join with the new key
                pendingFreshJoin = null;
                if (!string.IsNullOrEmpty(code) && session.State == MultiplayerSessionState.InLobby) JoinRoom(code);
            }

            if (hosting) TickHostRoom(now);
            if (hosting)
            {
                TickSilentMembers(now); // audit T-3
                TickJoinRequests(now); // late join by request
                TickOffer(now); // audit C-4
                TickContent(); // CONTENT-1: the next parts of the content for joined computers
            }
            else
            {
                TickAlive(now); // audit T-3
                TickLobbyTable(now); // LOBBY-TABLE: the host started and no table came
            }
            if (hosting && sentAssist >= 0 && sentAssist != (int)PlayAssist.Level)
            {
                // ASSIST-ROOM: the host changed Assist; everyone plays the new level.
                Debug.Log($"[Online] Assist for this room: {PlayAssist.Name(PlayAssist.Level)} (host's choice).");
                // ASSIST-ORDER (audit A1, owner "OK", 2026-11-13): at a shared table the change also goes in order with the
                // host's commands, so a command sent before it is used under the old level and one after it under the new
                // level on every computer. The roster (unordered) still carries it for joins and rejoins.
                if (sharedTable) BroadcastLevelInOrder();
                BroadcastRoster();
            }

            TickTable(now);
            TickLink(now); // P8A
            TickPrivate(); // PRIVACY-P4 (private development session only)
            TickNetDiagnostics(now); // NET-DIAG (test builds with netdiag.txt only)
            TickLinks(now); // N1: link figures for the ping (timers; [NetDiag] lines only with netdiag.txt)
        }

        private int sentAssist = -1;

        private void TickHostRoom(float now)
        {
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                Waiting item = waiting[i];
                if (now < item.Until) continue;
                waiting.RemoveAt(i);
                session.Disconnect(item.Connection); // never said hello, or was told why it cannot stay
            }

            bool removed = false;
            for (int i = members.Count - 1; i >= 0; i--)
            {
                Member member = members[i];
                if (member.IsHost || member.Connected || sharedTable || privateHosting || member.LeftAt < 0f) continue; // PRIVACY-P4: a seat waits too
                if (now - member.LeftAt < LobbyGraceSeconds) continue;
                members.RemoveAt(i);
                removed = true;
            }

            if (removed)
            {
                BroadcastRoster();
                RefreshFrontEnd();
            }
        }

        // ---------- the host reads ----------

        private void HostRead(int connection, byte[] data)
        {
            byte type = data[0];
            if (type == MsgHello)
            {
                ReadHello(connection, data);
                return;
            }

            Member member = MemberAt(connection);
            if (member == null) return; // no hello yet
            NoteHeardFrom(member, type); // audit T-3
            if (type == MsgAlive)
            {
                HostAlive(member, data); // N1: echo for the application round trip
                return;
            }
            if (IsPrivateMessage(type))
            {
                HostReadPrivate(member, type, data); // PRIVACY-P4
                return;
            }

            if (privateHosting && IsLegacyTableMessage(type))
            {
                legacyRefused++; // PRIVACY-P4: no command replay, table push or Undo in a private session
                PrivateNote($"Refused normal-play table message {type} from {member.Name}.");
                return;
            }

            switch (type)
            {
                case MsgReady:
                    member.Ready = data.Length > 1 && data[1] != 0;
                    BroadcastRoster();
                    RefreshFrontEnd();
                    break;
                case MsgColour:
                    int colourStep = BitConverter.ToInt32(data, 1);
                    member.Colour = colourStep >= PickColourBase // COLOUR-PICK
                        ? PickedColour(member, colourStep - PickColourBase)
                        : NextFreeColour(member, colourStep);
                    BroadcastRoster();
                    RefreshFrontEnd();
                    break;
                case MsgSeat:
                    if (!sharedTable) MoveSeat(member, BitConverter.ToInt32(data, 1));
                    BroadcastRoster();
                    RefreshFrontEnd();
                    break;
                case MsgContentAck: // CONTENT-1
                    ReadContentAck(member, data);
                    break;
                case MsgUndo:
                    if (IsWatcher(member)) { RefuseFromWatcher(member, type); break; } // M1a: no seat, no Undo
                    HostUndo(member, data);
                    break;
                case MsgBye:
                    Debug.Log($"[Online] {member.Name} said goodbye (connection {member.Connection}): their window closed or they left.");
                    if (!sharedTable && !privateHosting) members.Remove(member); // PRIVACY-P4: a private seat waits for its player
                    else
                    {
                        member.Connected = false;
                        member.Ready = false;
                        member.LeftAt = Time.unscaledTime;
                        PrivateMemberGone(member, true); // P7: it said goodbye: a confirmed departure
                        TellHostGuestGone(privateHosting
                            ? $"{member.Name} left the room; their seat waits for them."
                            : $"{member.Name} left the room; their seat waits for them (you play it meanwhile).");
                    }

                    member.Connection = -1;
                    BroadcastRoster();
                    RefreshFrontEnd();
                    break;
                default:
                    HostReadTable(member, type, data);
                    break;
            }
        }

        private void ReadHello(int connection, byte[] data)
        {
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                if (waiting[i].Connection == connection && !waiting[i].Kicked) waiting.RemoveAt(i);
            }

            BinaryReader reader = Reader(data);
            reader.ReadByte();
            int protocol = reader.ReadInt32();
            string version = reader.ReadString();
            Guid key = ReadGuid(reader);
            string name = Clean(reader.ReadString(), 24);
            int colour = reader.ReadInt32();
            string contentHash = reader.BaseStream.Position < reader.BaseStream.Length ? reader.ReadString() : string.Empty;
            Guid instance = reader.BaseStream.Position + 16 <= reader.BaseStream.Length ? ReadGuid(reader) : Guid.Empty;
            if (protocol != HelloProtocol && (protocol == PrivateDevProtocol || HelloProtocol == PrivateDevProtocol))
            {
                // PRIVACY-P4: a private development session and a normal room never mix.
                PrivateNote($"Refused a hello from connection {connection}: it is a {(protocol == PrivateDevProtocol ? "private development" : "normal online")} computer.");
                Kick(connection, protocol == PrivateDevProtocol
                    ? "This is a normal online room; your copy is in private development session mode."
                    : "This room is a private development session; your copy plays normal online rooms.");
                return;
            }

            if (protocol != HelloProtocol || !string.Equals(version, UnityEngine.Application.version, StringComparison.Ordinal))
            {
                Kick(connection, protocol != HelloProtocol && string.Equals(version, UnityEngine.Application.version, StringComparison.Ordinal)
                    ? $"This room's copy of the game plays online differently from yours (network protocol {HelloProtocol}, yours {protocol}): both need the same build."
                    : $"This room plays version {UnityEngine.Application.version} of the game and yours is {version}: both need the same version.");
                return;
            }

            Member member = MemberWithKey(key);
            // REJOIN-1: a seat is given back to a returning computer, swapped to the same running copy, or refused to a
            // second copy while the seat is still connected (no take-over). Logged for the test checklist.
            RejoinDecision decision = RejoinRules.Decide(member != null && !member.IsHost, member != null && member.Connected,
                member != null ? member.Instance : Guid.Empty, instance);
            if (member != null && member.IsHost)
            {
                // REJOIN-DIAG (s146): which copy sent the host's own key (no key is logged).
                Debug.Log($"[Online] Refused a hello carrying the host's own seat key from connection {connection} "
                    + $"({(instance == processInstance ? "this same running copy" : instance == Guid.Empty ? "a copy that sent no instance id" : "another running copy")}).");
                Kick(connection, "That seat key belongs to the host.");
                return;
            }

            if (decision == RejoinDecision.RefuseDuplicate)
            {
                Debug.Log($"[Online] Refused a second copy for {member.Name}'s seat (it is still connected).");
                Kick(connection, "Your seat is already being played from another window or computer. Close it first, or wait a few seconds if it just closed.");
                return;
            }

            if (decision != RejoinDecision.NewMember) Debug.Log($"[Online] {member.Name}: {decision}.");
            bool back = member != null;
            bool returned = back && !member.Connected; // it had left or lost the connection (not a second window)
            if (member != null && member.KeyIsPublic)
            {
                member.Key = key; // SEC-1: the secret key proved itself; keep it from now on
                member.KeyIsPublic = false;
            }
            if (member == null)
            {
                if (members.Count >= MaxMembers)
                {
                    Kick(connection, "The room is full.");
                    return;
                }

                // Owner, 2026-11-14: once a game is on, a newcomer joins only when the host lets them in.
                if (HoldLateJoiner(connection, data, name)) return;

                member = new Member { Key = key, Colour = -1 };
                members.Add(member);
                member.Colour = NextFreeColour(member, 0, colour);
                if (sharedTable || privateHosting) member.Player = OpenSeat(); // PRIVACY-P4: an open seat, else a spectator
            }
            else if (member.Connected && member.Connection >= 0 && member.Connection != connection)
            {
                session.Disconnect(member.Connection); // the same computer's old connection
            }

            member.Name = UniqueName(member, name.Length > 0 ? name : "Player");
            bool sameRunningCopy = back && member.Instance != Guid.Empty && member.Instance == instance;
            if (back) PrivateMemberBack(member, sameRunningCopy); // P7: a staged payment kept or put back, once
            member.Instance = instance;
            member.WatchNoticeSent = false; // SEC-3: each new connection of a watcher is told once
            member.Connection = connection;
            member.Connected = true;
            member.LeftAt = -1f;
            member.LastHeardAt = Time.unscaledTime; // audit T-3
            member.SendsAlive = false;
            member.SentSeq = 0;
            member.FromClient.Reset();
            member.ContentHash = contentHash;
            StopContentTransfer(member); // CONTENT-1: a new connection gets the content again from part 0
            BeginMessage(MsgWelcome);
            SendTo(member);
            BroadcastRoster();
            // MP-4: the host's content goes first, then the table dealt with it. Audit C-2: while a game is on, a joiner gets
            // the content that game was dealt with, not files the host edited since (they are used from the next deal).
            if (!roomStarted || hostContentBundle == null) RefreshHostContent();
            SendContent(member);
            if (privateHosting) SendPrivatePackage(member); // PRIVACY-P4: its own package (join, rejoin, late join), never the table
            if (returned)
            {
                CloseGuestsGoneChip(); // a guest is back: the room is no longer empty
                host.ShowNotice($"{member.Name} is back.");
            }

            if (sharedTable)
            {
                SendTable(member, WholeTableCause.Join);
                if (!back)
                    host.ShowMessage(member.Player == Guid.Empty
                        ? $"{member.Name} joined and is watching."
                        : $"{member.Name} joined and plays an open seat.");
            }

            RefreshFrontEnd();
        }

        private void Kick(int connection, string reason)
        {
            BeginMessage(MsgKick);
            writer.Write(reason);
            Flush();
            session.SendTo(connection, outStream.GetBuffer(), 0, (int)outStream.Length);
            waiting.Add(new Waiting { Connection = connection, Until = Time.unscaledTime + 2f, Kicked = true });
        }

        // ---------- a joined computer reads ----------

        private void ClientRead(byte[] data)
        {
            byte type = data[0];
            if (IsPrivateMessage(type))
            {
                ClientReadPrivate(type, data); // PRIVACY-P4
                return;
            }

            if (PrivateDevSession.Enabled && IsLegacyTableMessage(type))
            {
                legacyRefused++; // PRIVACY-P4: a private guest never takes a full table, a command or a check
                PrivateNote($"Dropped normal-play table message {type} from the host.");
                return;
            }

            switch (type)
            {
                case MsgWelcome:
                    welcomed = true; // the numbering of this connection started with our hello (EnteredRoom)
                    break;
                case MsgRoster:
                    ReadRoster(data);
                    ShowRoomPage(); // LOBBY-JOIN
                    break;
                case MsgContent:
                    ReadContent(data);
                    break;
                case MsgContentPart: // CONTENT-1
                    ReadContentPart(data);
                    break;
                case MsgNotice:
                    ReadNotice(data);
                    break;
                case MsgAliveEcho: // N1
                    ReadAliveEcho(data);
                    break;
                case MsgLinks: // N1
                    ReadLinks(data);
                    break;
                case MsgRoomClosing:
                    if (hosting) break; // NO-TAKEOVER: every guest leaves when the host closes the room
                    // HOST-CLOSE: the room is going; the session ends here (a shared table freezes: "The host left the room").
                    Debug.Log("[Online] The host is closing the room: leaving it (no reconnect tries).");
                    hostClosedRoom = true;
                    notice = "The host closed the room.";
                    session.LeaveRoom();
                    break;
                case MsgKick:
                    {
                        BinaryReader reader = Reader(data);
                        reader.ReadByte();
                        notice = reader.ReadString();
                        if (string.Equals(notice, HostKeyReason, StringComparison.Ordinal) && !hosting
                            && !string.IsNullOrEmpty(lastRoomCode)
                            && !string.Equals(freshKeyRoom, lastRoomCode, StringComparison.Ordinal))
                        {
                            // ONLINE-FIX: the same profile hosts this room in another window; join again as another player.
                            freshKeyRoom = lastRoomCode;
                            freshKey = Guid.Empty; // REJOIN-2: a new key for this room, then kept
                            pendingFreshJoin = lastRoomCode;
                            notice = "This profile already hosts this room in another window: joining as a separate player…";
                        }

                        host.ShowMessage(notice);
                        session.LeaveRoom();
                        break;
                    }

                default:
                    ClientReadTable(type, data);
                    break;
            }
        }

        private void ReadRoster(byte[] data)
        {
            BinaryReader reader = Reader(data);
            reader.ReadByte();
            roomGame = reader.ReadString();
            roomStarted = reader.ReadBoolean();
            int count = Math.Min((int)reader.ReadByte(), MaxMembers);
            while (members.Count > count) members.RemoveAt(members.Count - 1);
            for (int i = 0; i < count; i++)
            {
                if (i >= members.Count) members.Add(new Member());
                Member member = members[i];
                member.Key = ReadGuid(reader);
                member.KeyIsPublic = true; // SEC-1: the roster carries public ids only
                member.Name = reader.ReadString();
                member.Colour = reader.ReadInt32();
                member.Ready = reader.ReadBoolean();
                member.Connected = reader.ReadBoolean();
                member.IsHost = reader.ReadBoolean();
                member.Player = ReadGuid(reader);
            }

            // ASSIST-ROOM: the room's Assist level (one byte after the members; absent from older hosts).
            if (reader.BaseStream.Position < reader.BaseStream.Length) UseRoomAssist(reader.ReadByte());

            Member me = Me();
            myPlayer = me != null ? me.Player : Guid.Empty;
            CheckOwnSeat("the room's seat list"); // SEAT-1
            RefreshFrontEnd();
        }

        // ASSIST-ROOM: a joined computer plays the host's level; it says so when the level changes.
        private void UseRoomAssist(byte level)
        {
            if (level > (byte)PlayAssistLevel.Full) return;
            bool changed = !PlayAssist.IsSetByRoom || PlayAssist.Level != (PlayAssistLevel)level;
            PlayAssist.UseRoomLevel((PlayAssistLevel)level, true);
            if (!changed) return;
            Debug.Log($"[Online] Assist for this room: {PlayAssist.Name((PlayAssistLevel)level)} (set by the host).");
            // Owner QA 2026-11-14: a mid-game change pops up for every guest (ShowMessage dropped it with action messages off).
            if (sharedTable) host.ShowNotice($"The host set Assist to {PlayAssist.Name((PlayAssistLevel)level)} for everyone.");
        }

        // ---------- sending ----------

        private void SendHello()
        {
            BeginMessage(MsgHello);
            writer.Write(HelloProtocol); // PRIVACY-P4: the private development session has its own protocol
            writer.Write(UnityEngine.Application.version);
            WriteGuid(clientKey);
            writer.Write(ProfileName());
            Member me = Me();
            writer.Write(me != null ? me.Colour : 0);
            writer.Write(roomContentHash); // MP-4: the host's content this computer already has
            WriteGuid(processInstance); // REJOIN-1: which running copy this is
            SendToHost();
        }

        private void BroadcastRoster()
        {
            if (!hosting) return;
            BeginMessage(MsgRoster);
            writer.Write(roomGame ?? string.Empty);
            writer.Write(roomStarted);
            writer.Write((byte)members.Count);
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                // SEC-1 (security audit, 2026-11-05): the secret rejoin key used to go to everyone, so a modified
                // client could take over another player's seat with it. Only its public id is sent now.
                WriteGuid(member.KeyIsPublic ? member.Key : PublicIdOf(member.Key));
                writer.Write(member.Name ?? string.Empty);
                writer.Write(member.Colour);
                writer.Write(member.Ready);
                writer.Write(member.Connected);
                writer.Write(member.IsHost);
                WriteGuid(member.Player);
            }

            // ASSIST-ROOM: the host's level is the room's (rules run the same way on every computer).
            writer.Write((byte)PlayAssist.Level);
            sentAssist = (int)PlayAssist.Level;

            Flush();
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (member.IsHost || !member.Connected || member.Connection < 0) continue;
                session.SendTo(member.Connection, outStream.GetBuffer(), 0, (int)outStream.Length);
            }

            session.UpdateRoom(roomGame, members.Count < MaxMembers);
        }

        private void SendSmall(byte type)
        {
            BeginMessage(type);
            SendToHost();
        }

        private void BeginMessage(byte type)
        {
            outStream.SetLength(0);
            outStream.Position = 0;
            writer.Write(type);
        }

        private void Flush() => writer.Flush();

        private void SendToHost()
        {
            Flush();
            session?.SendToHost(outStream.GetBuffer(), 0, (int)outStream.Length);
        }

        private void SendTo(Member member)
        {
            Flush();
            if (member.Connected && member.Connection >= 0) session.SendTo(member.Connection, outStream.GetBuffer(), 0, (int)outStream.Length);
        }

        private void WriteGuid(Guid value)
        {
            Span<byte> bytes = stackalloc byte[16];
            value.TryWriteBytes(bytes);
            writer.Write(bytes);
        }

        private static Guid ReadGuid(BinaryReader reader)
        {
            Span<byte> bytes = stackalloc byte[16];
            if (reader.Read(bytes) != 16) throw new EndOfStreamException();
            return new Guid(bytes);
        }

        private static BinaryReader Reader(byte[] data) => new BinaryReader(new MemoryStream(data, false), Encoding.UTF8);

        // ---------- members ----------

        private Member Me() => MemberWithKey(clientKey);

        // A member is matched by its secret key, or (after a host change, when only public ids are known) by the
        // public id of the key given. A public id given as a key never matches (SEC-1).
        private Member MemberWithKey(Guid key)
        {
            if (key == Guid.Empty) return null;
            Guid publicId = PublicIdOf(key);
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].KeyIsPublic ? members[i].Key == publicId : members[i].Key == key) return members[i];
            }

            return null;
        }

        private bool IsMe(Member member) =>
            member != null && (member.KeyIsPublic ? member.Key == PublicIdOf(clientKey) : member.Key == clientKey);

        // SEC-1: a one-way public id for a secret key (the first 16 bytes of its SHA-256).
        internal static Guid PublicIdOf(Guid key)
        {
            if (key == Guid.Empty) return Guid.Empty;
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(key.ToByteArray());
                byte[] id = new byte[16];
                Array.Copy(hash, id, 16);
                return new Guid(id);
            }
        }

        private Member MemberAt(int connection)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].Connection == connection && members[i].Connected) return members[i];
            }

            return null;
        }

        // The next colour no one else has (the colours are the table's seat colours). Step 0: the wanted colour, or
        // the first free one after it.
        private int NextFreeColour(Member member, int step, int wanted = -1)
        {
            int count = TabletopComposition.SeatColourCount;
            int start = wanted >= 0 ? wanted : Math.Max(0, member.Colour);
            if (step == 0)
            {
                for (int tries = 0; tries < count; tries++)
                {
                    int candidate = (start + tries) % count;
                    if (!ColourTaken(candidate, member)) return candidate;
                }
            }
            else
            {
                int direction = step < 0 ? -1 : 1;
                for (int tries = 1; tries <= count; tries++)
                {
                    int candidate = (((start + direction * tries) % count) + count) % count;
                    if (!ColourTaken(candidate, member)) return candidate;
                }
            }

            return Mathf.Clamp(member.Colour, 0, count - 1);
        }

        private bool ColourTaken(int colour, Member except)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i] != except && members[i].Colour == colour) return true;
            }

            return false;
        }

        private void MoveSeat(Member member, int step)
        {
            int index = members.IndexOf(member);
            int target = Mathf.Clamp(index + (step < 0 ? -1 : 1), 0, members.Count - 1);
            if (index < 0 || target == index) return;
            members[index] = members[target];
            members[target] = member;
        }

        private bool AllReady()
        {
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (!member.IsHost && member.Connected && !member.Ready) return false;
            }

            return true;
        }

        private string ProfileName()
        {
            try
            {
                string name = host.EnsureProfile().Active.displayName;
                return string.IsNullOrWhiteSpace(name) ? "Player" : Clean(name, 24);
            }
            catch (Exception)
            {
                return "Player";
            }
        }

        private string DefaultRoomTitle() => ProfileName() + "'s table";

        // MP-P (found testing, 2026-10-27: two players both called "Player 1" made the log unreadable): a name already
        // used in the room gets a number ("Player 1 (2)").
        private string UniqueName(Member member, string name)
        {
            string candidate = name;
            for (int n = 2; n <= MaxMembers + 1 && NameTaken(candidate, member); n++) candidate = $"{name} ({n})";
            return candidate;
        }

        private bool NameTaken(string name, Member except)
        {
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i] != except && string.Equals(members[i].Name, name, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private static string Clean(string text, int length)
        {
            if (string.IsNullOrWhiteSpace(text)) return string.Empty;
            string trimmed = text.Trim();
            return trimmed.Length > length ? trimmed.Substring(0, length) : trimmed;
        }

        // ---------- the front end ----------

        private bool IsFrontEndOpen() => host.runtimeUi != null && host.runtimeUi.IsGameSelectOpen;

        /// <summary>Shows a line on the Room screen (and goes back to it).</summary>
        internal void ShowRoomNotice(string text)
        {
            if (!InRoom) return;
            roomNotice = text;
            roomNoticeUntil = Time.unscaledTime + 10f;
            ShowFrontEnd(FrontEndPage.Room, null);
        }

        private void ShowFrontEnd(FrontEndPage page, string status)
        {
            if (host.runtimeUi == null) return;
            if (status != null) notice = status;
            GameSelectPresenter.pendingFrontEndPage = page;
            host.GameSelectPanel.ShowGameSelect(string.Empty);
        }

        // Redraws the open front end (the room list, the players, ready…); not while an editor is open over it.
        private void RefreshFrontEnd()
        {
            if (!IsFrontEndOpen() || host.GameSelectPanel.returnToGameSelect) return;
            host.GameSelectPanel.ShowGameSelect(string.Empty);
        }

        /// <summary>What the Lobby and Room screens show.</summary>
        internal OnlineScreenModel BuildScreenModel()
        {
            OnlineScreenModel model = new OnlineScreenModel
            {
                Available = MultiplayerSessions.IsAvailable,
                DefaultRoomTitle = DefaultRoomTitle(),
            };
            if (session == null)
            {
                model.Status = model.Available ? "Not connected." : "Online play is not set up in this build.";
                return model;
            }

            model.ServerRegion = session.PreferredRegion;
            MultiplayerSessionState state = session.State;
            model.Status = !string.IsNullOrEmpty(notice) && state != MultiplayerSessionState.InRoom ? notice + "  " + session.Status : session.Status;
            if (!string.IsNullOrEmpty(roomNotice) && InRoom && Time.unscaledTime < roomNoticeUntil) model.Status = roomNotice;
            model.Connected = state == MultiplayerSessionState.InLobby;
            model.Busy = state == MultiplayerSessionState.Connecting || state == MultiplayerSessionState.JoiningRoom
                || state == MultiplayerSessionState.Reconnecting;
            model.InRoom = InRoom;
            model.IsHost = IsHosting;
            if (model.InRoom && !hosting && !welcomed) model.Busy = true; // the host has not answered yet
            if (model.InRoom && roomPageOnRoster) model.Status = "Joining the room…"; // LOBBY-JOIN: still on the list
            model.RoomTitle = session.RoomTitle;
            model.RoomCode = session.RoomCode;
            model.RoomPrivate = session.RoomIsPrivate;

            IReadOnlyList<OnlineRoomListing> rooms = session.Rooms;
            List<OnlineRoomRow> roomRows = new List<OnlineRoomRow>(rooms.Count);
            for (int i = 0; i < rooms.Count; i++)
            {
                OnlineRoomListing room = rooms[i];
                string game = string.IsNullOrEmpty(room.Game) ? "choosing a game" : room.Game;
                roomRows.Add(new OnlineRoomRow
                {
                    Code = room.Code,
                    Title = room.Title,
                    Game = game,
                    Region = OnlineRegions.NameOf(session.Region),
                    Players = room.Players,
                    Capacity = room.MaxPlayers,
                    // QA Q4: "1/8" before a game is chosen read like an 8-player game; the count says who is there.
                    Detail = string.IsNullOrEmpty(room.Game)
                        ? $"{game}  ·  {room.Players} {(room.Players == 1 ? "player" : "players")}"
                        : $"{game}  ·  {room.Players}/{room.MaxPlayers}",
                    CanJoin = room.IsOpen,
                });
            }

            model.Rooms = roomRows;
            if (!model.InRoom) return model;

            Member me = Me();
            int seats = sharedTable ? tablePlayerCount : members.Count;
            List<OnlineMemberRow> rows = new List<OnlineMemberRow>(members.Count);
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                bool watching = sharedTable && (member.Player == Guid.Empty || !seatPlayers.Contains(member.Player)); // SEAT-1
                string tags = member.IsHost ? "HOST" : !member.Connected ? "RECONNECTING…" : member.Ready ? "READY" : "NOT READY";
                if (watching) tags = member.Connected ? "WATCHING" : "AWAY";
                if (member == me) tags = "YOU  ·  " + tags;
                string memberState = watching ? (member.Connected ? "WATCHING" : "AWAY")
                    : !member.Connected ? "RECONNECTING" : member.IsHost || member.Ready ? "READY" : "NOT READY";
                rows.Add(new OnlineMemberRow
                {
                    SeatLabel = (watching ? "watching" : "seat " + (SeatNumberOf(member, i) + 1)) + (member == me ? " · you" : string.Empty),
                    IsHost = member.IsHost,
                    State = memberState,
                    Badge = watching ? "—" : "P" + (SeatNumberOf(member, i) + 1),
                    Name = member.Name,
                    Colour = TabletopComposition.ColourByIndex(member.Colour),
                    Tags = tags,
                    IsYou = member == me,
                    Player = LinkPlayerOf(member), // LOBBY-PING: the seat, or the public id before a deal
                });
            }

            model.Members = rows;
            model.GameText = roomStarted && !string.IsNullOrEmpty(roomGame)
                ? "PLAYING: " + roomGame.ToUpperInvariant()
                : model.IsHost ? "Choose the game with CHOOSE GAME; START is on its last step." : "The host chooses the game and starts it.";
            model.Started = roomStarted;
            model.Ready = me != null && me.Ready;
            // QA 2026-11-14: READY also works while a game is on. The host's NEW GAME waits for everyone to be READY
            // again, and a guest at the room screen could not press it then, so no new table could ever be dealt.
            model.CanReady = me != null && !hosting;
            model.ColourName = me != null ? TabletopComposition.ColourNameByIndex(me.Colour) : string.Empty;
            model.Colour = me != null ? TabletopComposition.ColourByIndex(me.Colour) : Color.grey;
            int mine = me == null || (sharedTable && me.Player == Guid.Empty) ? -1 : SeatNumberOf(me, members.IndexOf(me)); // SEAT-1: the seat played
            model.SeatText = mine >= 0 ? $"Seat {mine + 1} of {seats}" : string.Empty;
            model.CanChangeSeat = !sharedTable && members.Count > 1;
            model.AllReady = hosting ? AllReady() : true;
            model.Seats = seats;
            if (me != null)
            {
                int previousColour = NextFreeColour(me, -1);
                int nextColour = NextFreeColour(me, 1);
                model.ColourBefore = TabletopComposition.ColourByIndex(previousColour);
                model.ColourBeforeName = TabletopComposition.ColourNameByIndex(previousColour);
                model.ColourAfter = TabletopComposition.ColourByIndex(nextColour);
                model.ColourAfterName = TabletopComposition.ColourNameByIndex(nextColour);
                // COLOUR-PICK: every colour, and whether another member has it.
                int colourCount = TabletopComposition.SeatColourCount;
                model.ColourIndex = me.Colour;
                model.Colours = new Color[colourCount];
                model.ColourNames = new string[colourCount];
                model.ColourTaken = new bool[colourCount];
                for (int c = 0; c < colourCount; c++)
                {
                    model.Colours[c] = TabletopComposition.ColourByIndex(c);
                    model.ColourNames[c] = TabletopComposition.ColourNameByIndex(c);
                    model.ColourTaken[c] = ColourTaken(c, me);
                }
            }
            model.SeatNumber = mine >= 0 ? (mine + 1).ToString() : "–";
            model.GameName = !string.IsNullOrEmpty(roomGame) ? roomGame.ToUpperInvariant() : "NOT CHOSEN YET";
            model.GameDetail = roomStarted ? "playing now"
                : model.IsHost ? "CHANGE GAME picks it; START is on its sheet"
                : !string.IsNullOrEmpty(roomGame) ? "picked by the host: waiting for START" : "the host picks the game"; // N6
            int notReady = 0;
            for (int i = 0; i < members.Count; i++)
            {
                bool watcher = sharedTable && members[i].Player == Guid.Empty;
                if (!members[i].IsHost && !watcher && !members[i].Ready) notReady++;
            }

            model.NotReady = notReady;
            // SEC-3 UI (owner, 2026-11-05): a computer refused the table says why, instead of "Waiting for the host to start".
            if (!sharedTable && !string.IsNullOrEmpty(watchNotice)) model.Waiting = watchNotice;
            else if (!hosting && !sharedTable && contentStatus.Length > 0) model.Waiting = contentStatus; // LOBBY-PROGRESS (owner, 2026-11-27)
            // LOAD-SCREEN (owner, 2026-11-27: "both join the game, with a loading screen for the player still getting the
            // cards"): the host's table is here and waits for its cards; the room screen shows the loading card over it.
            if (!hosting && waitingForContent != null)
            {
                Member hostMember = null;
                for (int i = 0; i < members.Count && hostMember == null; i++) if (members[i].IsHost) hostMember = members[i];
                string hostName = hostMember != null && !string.IsNullOrEmpty(hostMember.Name) ? PlayerNameLimit.Apply(hostMember.Name) : "the host";
                model.Loading = true;
                model.LoadingPercent = Mathf.Clamp(contentPercent, 0, 100);
                model.LoadingTitle = $"Getting {hostName}'s cards…";
                model.LoadingDetail = "The game has started. You sit down at the table as soon as the cards are here; the others are told.";
            }

            return model;
        }

        private int SeatNumberOf(Member member, int index)
        {
            if (!sharedTable || member.Player == Guid.Empty) return index;
            for (int i = 0; i < seatPlayers.Count; i++)
            {
                if (seatPlayers[i] == member.Player) return i;
            }

            return index;
        }

        /// <summary>The Players and Review steps online: the room's players in seat order, with their colours.</summary>
        internal void FillSeats(string[] names, Color[] colours, string[] colourNames)
        {
            for (int i = 0; i < names.Length; i++)
            {
                if (i < members.Count)
                {
                    names[i] = members[i].Name;
                    colours[i] = TabletopComposition.ColourByIndex(members[i].Colour);
                    colourNames[i] = TabletopComposition.ColourNameByIndex(members[i].Colour);
                }
                else
                {
                    names[i] = $"Open seat {i + 1} (host)";
                }
            }
        }
    }
}
