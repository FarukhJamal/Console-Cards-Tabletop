using System;
using System.Collections.Generic;
using System.IO;
using ConsoleCards.Application.Authority;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.Random;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates;
using ConsoleCards.Presentation.Interaction;
using ConsoleCards.Presentation.Saving;
using ConsoleCards.Presentation.TableSurface;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// MP-2: what a table sent between computers is made of. The setup says how to deal the same table (the game, its
    /// mode, the players, the seed of its deal, the table's shape and the seat colours); the snapshot is the table as
    /// it is now, the same data an Undo step keeps. Plain data, written with <see cref="TableWire"/>.
    /// </summary>
    internal sealed class OnlineTableSetup
    {
        public int Kind; // 0: Empty Table, 1: a game
        public Guid TemplateId;
        public int DealPlayers;
        public int WinMode = -1;
        public int Anticlockwise = -1;
        public int FloorIndex;
        public int Seed;
        public Guid[] Players;
        public Guid MatchId;
        public int[] Colours;
        public TableSpec Table;
        public long Revision;
        public string ContentHash; // MP-4: the host content the table was dealt with
        public string RuleSetId; // MP-4: the host's house rules in play (empty: the game's default rules)
        public string PlayerGame; // MP-4: a game the host made (its save, JSON), else empty
        public Guid[] CarriedAvatars; // P8A: each seat's Avatar the floor was dealt with (Guid.Empty: none), else empty
        public int StageIndex; // P8A: the stage the floor belongs to
        public int FloorByPlayers = -1; // TILES-1: the game sheet's Tiles are placed (-1: the rule, 0 at random, 1 by the players)
    }

    internal sealed class OnlineTablePacket
    {
        public OnlineTableSetup Setup;
        public SessionUndoSnapshot Snapshot;
    }

    /// <summary>
    /// MP-2: the shared table (doc 10 §4, doc 30 A6). Every computer runs every change on its own copy:
    /// <list type="bullet">
    /// <item>A change made here runs at once and is sent (a command, a few hundred bytes). The host runs the joined
    /// computers' changes on its table and sends every accepted change to everyone, in one order, each computer's
    /// messages numbered so nothing is applied twice or out of order.</item>
    /// <item>What a game does outside the command door (Trap Floor's turns, a floor collapsing) and drawings are sent
    /// as the whole table (the computer of the player who did it sends it, a moment after).</item>
    /// <item>Pieces held in a hand or thrown are shown moving on the other computers twenty times a second; the piece's physics runs
    /// on the computer of the player who moves it, and its resting place is sent as a command.</item>
    /// <item>Every few seconds the host sends a check of its table; a joined computer whose table differs (two players
    /// grabbed the same card at the same moment, a lost message) asks for the whole table, so tables never stay apart.</item>
    /// </list>
    /// A computer that comes back after losing its connection gets the whole table. Allocation-free per frame; messages
    /// and tables allocate when they are sent or read.
    /// </summary>
    internal sealed partial class OnlinePlayPresenter
    {
        private const float PushDelaySeconds = 0.25f;
        private const float PoseSeconds = 0.05f; // R5 (D12): 20 a second
        private const float CheckSeconds = 3f;
        private const float GapSeconds = 4f;
        private const float TableRequestRepeatSeconds = 6f;
        private const int MaxPoses = 32;
        // R4 (doc 78): host → the computer that asked, in order with the host's commands: "that command was not run"
        // (its id, a verdict code, the host's revision). The small answer to a refused request instead of the whole table.
        private const byte MsgRefused = 35;
        // DRAWFIX (owner test, 2026-12-21): joined computer → host, in order with its commands: several commands this
        // computer ran as one step (a Draw 3 deal, its return to the deck), for the host to run one after another with
        // nothing of its own in between. [int count] then per command [int length][the bytes of a MsgCommand].
        private const byte MsgCommands = 36;
        private const float RequestAnswerSeconds = 10f;

        private bool sharedTable;
        private bool applying;
        private OnlineTableSetup applySetup;
        private Guid myPlayer;
        private readonly List<Guid> seatPlayers = new List<Guid>(MaxMembers);
        private int tablePlayerCount;
        private int[] currentColours;
        private int lastSeed;
        private int lastFloorIndex;
        private readonly Inbox clientInbox = new Inbox();
        private long clientSeq;
        private MatchState trackedMatch;
        private long lastRevision;
        private bool matchReplaced;
        private bool dirty;
        private float dirtyAt;
        private bool awaitingTable;
        private float lastTableRequest = -100f;
        private float nextPoseAt;
        private float nextCheckAt;
        private int mismatches;
        private Action<AuthoritativeActionAcceptance> acceptanceHandler;
        private Action<object> localCommandHandler;
        private Action<object> localRequestHandler; // R4
        private Func<object, bool> predictsCheck; // R4
        // R4, a joined computer: how far this table's revision is ahead of the host's for a known reason (a move made
        // here that the host refused), and whether that has to be measured again at the next exact check.
        private long revisionLead;
        private bool leadRebase;
        // R4 fix 5: the requests sent from here, oldest first, with the time each was sent. An answered one is dropped
        // from the front when the timer looks (TickTable); only the oldest unanswered one is timed, so answers to other
        // requests never hide a lost one.
        private readonly List<CommandId> requestIds = new List<CommandId>(8);
        private readonly List<float> requestTimes = new List<float>(8);
        private int diagRevisionMismatches;
        private int diagRequestsRefused;
        private Func<PlayerId, bool> playerCheck;
        private readonly TabletopObjectId[] poseIds = new TabletopObjectId[MaxPoses];
        private readonly Vector3[] posePositions = new Vector3[MaxPoses];
        private readonly Quaternion[] poseRotations = new Quaternion[MaxPoses];
        private readonly Vector3[] poseVelocities = new Vector3[MaxPoses]; // R5: pose message v2
        private readonly PlayerId[] poseControllers = new PlayerId[MaxPoses]; // review W1: whose piece each pose is
        private uint poseSequence; // R5: this computer's pose messages, numbered
        private int poseTicks;
        private static readonly System.Random SeedRandom = new System.Random();

        // P-CAM: the guest came from the room to a new game's table; the opening camera move plays once it is here.
        private bool introOnArrival;

        // SEAT-1 (owner, 2026-11-25: "we are both Player 1"): the next table from the host is dealt again here, because this
        // computer was showing a seat that is not the one the host's roster gives it.
        private bool rebuildForSeat;

        /// <summary>True while this table is shared with the room.</summary>
        internal bool TableShared => sharedTable;

        /// <summary>True on a joined computer while the table is shared.</summary>
        internal bool IsClientTable => sharedTable && !hosting;

        /// <summary>True while another computer's table is being put on this one.</summary>
        internal bool ApplyingTable => applying || applyingMarks; // N2a: a drawings change from another computer too

        private ReplicatedTableAuthority Replicated => host.Replicated;

        // ---------- sharing on and off ----------

        private void StartSharing(bool asHost)
        {
            if (asHost) LinkHosting();
            else LinkJoined(); // P8A: a joined table is frozen until the host's table is applied
            sharedTable = true;
            host.hotSeatMode = false; // each computer plays its own seat
            ReplicatedTableAuthority door = Replicated;
            door.Mode = asHost ? TableReplicationMode.Host : TableReplicationMode.Client;
            if (playerCheck == null) playerCheck = host.IsPlayerOnThisComputer;
            door.IsLocalPlayer = playerCheck;
            if (localCommandHandler == null)
            {
                localCommandHandler = OnLocalCommand;
                door.LocalCommandAccepted += localCommandHandler;
            }

            // R4 (doc 78, "one writer for rules"): a joined computer runs at once only what moves a piece; every other
            // command it makes is a request to the host. The host (and offline) run everything, as before.
            if (localRequestHandler == null)
            {
                localRequestHandler = OnLocalRequest;
                door.LocalCommandRequested += localRequestHandler;
            }

            if (predictsCheck == null) predictsCheck = PredictsHere;
            door.PredictsLocally = asHost ? null : predictsCheck;
            revisionLead = 0L;
            leadRebase = false;
            door.ForgetAppliedCommands();
            host.TrapFloorGame?.ForgetRequestTails(); // R4 fix 3: nothing asked in an earlier session is still waited for
            requestIds.Clear(); // R4 fix 5
            requestTimes.Clear();
            awaitingHostDice.Clear(); // AUTH-DICE
            dirty = false;
            matchReplaced = false;
            awaitingTable = false;
            mismatches = 0;
            nextCheckAt = Time.unscaledTime + CheckSeconds;
        }

        private void StopSharing()
        {
            sharedTable = false;
            applying = false;
            applySetup = null;
            ReplicatedTableAuthority door = host.ReplicatedIfMade;
            if (door != null)
            {
                door.Mode = TableReplicationMode.Offline;
                door.IsLocalPlayer = null;
                door.PredictsLocally = null; // R4
                door.ForgetAppliedCommands();
            }

            host.TrapFloorGame?.ForgetRequestTails(); // R4 fix 3: the host will not answer any more
            commandGroup.Clear(); // DRAWFIX: nothing is owed to a host any more

            if (trackedMatch != null && acceptanceHandler != null) trackedMatch.AuthoritativeActionAccepted -= acceptanceHandler;
            trackedMatch = null;
            seatPlayers.Clear();
            myPlayer = Guid.Empty;
            dirty = false;
            matchReplaced = false;
            awaitingTable = false;
            host.ClearRemoteStrokes(); // SYNC-1: lines others were drawing go with the shared table
            ForgetMarksSync(); // N2a
        }

        // ---------- starting a game (host) ----------

        /// <summary>
        /// The host's START: the room's players sit in their seat order (the game's seats; more players watch, fewer
        /// leave open seats the host plays), each in their colour, and the table is shared. False with the reason.
        /// </summary>
        internal bool PrepareHostedStart(int seats, string gameName, out string problem)
        {
            problem = null;
            if (!IsHosting)
            {
                problem = "Only the host starts the game.";
                return false;
            }

            if (!AllReady())
            {
                problem = "Waiting for everyone in the room to press READY.";
                return false;
            }

            seats = Mathf.Clamp(seats, 1, MaxMembers);
            seatPlayers.Clear();
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (i < seats)
                {
                    // SEAT-1: every seat is its own; a seat id kept from an earlier game is never shared by two members.
                    if (member.Player == Guid.Empty || seatPlayers.Contains(member.Player)) member.Player = Guid.NewGuid();
                    seatPlayers.Add(member.Player);
                }
                else
                {
                    member.Player = Guid.Empty; // watches this game
                }
            }

            while (seatPlayers.Count < seats) seatPlayers.Add(Guid.NewGuid()); // open seats: the host plays them
            tablePlayerCount = seats;
            currentColours = ColourOrder(seats);
            TabletopComposition.SetSeatColourOrder(currentColours);
            myPlayer = members.Count > 0 ? members[0].Player : Guid.Empty;
            Member me = Me();
            if (me != null) myPlayer = me.Player;
            roomGame = gameName ?? string.Empty;
            roomStarted = true;
            // READY-FLICKER (owner, 2026-11-28: "the ready state goes to unready, then ready again, then it enters the table"):
            // the READY marks were cleared here and the roster saying so reached the guests before the table did, so their
            // button switched while they waited. They are cleared once the new table has been sent (BroadcastTable).
            resetReadyAfterTable = true;
            if (PrivateDevSession.Enabled && StartPrivateHosting())
            {
                BroadcastRoster(); // PRIVACY-P4: seats as usual; no sharing, no content push, no table
                return true;
            }

            StartSharing(true);
            BroadcastRoster();
            SendContentToRoom(); // MP-4: everyone gets the host's content before the table dealt with it
            return true;
        }

        // Seat i plays the colour its player chose; the colours no one chose follow in their usual order.
        private int[] ColourOrder(int seats)
        {
            int[] order = new int[TabletopComposition.SeatColourCount];
            for (int i = 0; i < order.Length; i++) order[i] = i;
            for (int i = 0; i < seats && i < members.Count && i < order.Length; i++)
            {
                int wanted = members[i].Colour;
                int at = Array.IndexOf(order, wanted);
                if (at < 0 || at == i) continue;
                order[at] = order[i];
                order[i] = wanted;
            }

            return order;
        }

        // An open seat for a player who joins a game in progress (null: none, they watch).
        private Guid OpenSeat()
        {
            for (int i = 0; i < seatPlayers.Count && i < tablePlayerCount; i++) // SEAT-1: only seats the table has
            {
                Guid seat = seatPlayers[i];
                bool taken = false;
                for (int m = 0; m < members.Count && !taken; m++) taken = members[m].Player == seat;
                if (!taken) return seat;
            }

            return Guid.Empty;
        }

        // ---------- the table's set-up (called by TableSessionService while a table is made) ----------

        /// <summary>
        /// False when this computer may not make a new table now: a joined computer asks the host to deal the next
        /// floor or restart the game (the host deals it for everyone); any other table is the host's choice.
        /// </summary>
        internal bool AllowTableReplacement(TabletopSessionSelection selection)
        {
            if (!sharedTable || hosting || applying) return true;
            if (selection.Kind == TabletopSessionKind.GameTemplate
                && host.activeSession != null
                && host.activeSession.Selection.Kind == TabletopSessionKind.GameTemplate
                && host.activeSession.Selection.GameTemplateId.Equals(selection.GameTemplateId))
            {
                // R4 (doc 78): Trap Floor's next deal is asked with a command of the table's stream
                // (TrapFloorDealNextCommand); another game keeps the deal message.
                if (!host.TrapFloorGame.AskHostForNextDeal(host.trapFloorNextFloorIndex))
                {
                    BeginMessage(MsgDeal);
                    WriteGuid(selection.GameTemplateId.Value);
                    writer.Write(host.trapFloorNextFloorIndex);
                    SendToHost();
                }

                host.ShowMessage("Asked the host to deal the table for everyone.");
            }
            else
            {
                host.ShowMessage("In online play the host chooses the table.");
            }

            return false;
        }

        /// <summary>The deal's random numbers: the host picks a seed and sends it; a joined computer deals with it.</summary>
        internal void PrepareTableBuild()
        {
            int seed;
            if (applying && applySetup != null)
            {
                seed = applySetup.Seed;
                lastFloorIndex = applySetup.FloorIndex;
            }
            else if (PreparePrivateHostSeed(out int privateDealSeed))
            {
                seed = privateDealSeed; // PRIVACY-P4: the host's own deal; the seed never leaves this computer
                lastFloorIndex = host.trapFloorNextFloorIndex;
            }
            else if (sharedTable && hosting)
            {
                lock (SeedRandom) seed = SeedRandom.Next();
#if UNITY_EDITOR
                // DEV-FIXTURE: an Editor host may fix the deal's seed for a reproducible test floor; it travels to the
                // joined computers in the normal table setup, so everyone deals the same floor.
                if (TrapFloorDevFixtures.TryTakeDealSeed(out int fixtureSeed)) seed = fixtureSeed;
#endif
                lastFloorIndex = host.trapFloorNextFloorIndex;
            }
            else
            {
                return;
            }

            lastSeed = seed;
            if (host.authoritativeRandomValueSource == null) host.authoritativeRandomValueSource = new SystemRandomValueSource(seed);
            else host.authoritativeRandomValueSource.Reseed(seed);
        }

        /// <summary>
        /// The table's players online: the room's seats (the host's), or the players of the table being copied from
        /// the host (a joined computer). <paramref name="players"/> comes in with the game's own count.
        /// </summary>
        internal void OverrideTablePlayers(TabletopSessionSelection selection, List<PlayerId> players, ref PlayerId requester, ref MatchId matchId)
        {
            if (applying && applySetup != null && applySetup.Players != null && applySetup.Players.Length > 0)
            {
                players.Clear();
                for (int i = 0; i < applySetup.Players.Length; i++) players.Add(new PlayerId(applySetup.Players[i]));
                requester = TablePlayerHere(players);
                matchId = new MatchId(applySetup.MatchId);
                return;
            }

            if ((!sharedTable && !privateHosting) || !hosting || seatPlayers.Count == 0) return; // PRIVACY-P4: the room's seats too
            int count = selection.Kind == TabletopSessionKind.EmptyCustom ? seatPlayers.Count : players.Count;
            players.Clear();
            for (int i = 0; i < count; i++)
            {
                if (i >= seatPlayers.Count) seatPlayers.Add(Guid.NewGuid());
                players.Add(new PlayerId(seatPlayers[i]));
            }

            tablePlayerCount = count;
            // SEAT-1: the room's seat list is the table's; a member whose seat the table does not have watches this game
            // (it was shown the first seat, the host's, before).
            if (seatPlayers.Count > count) seatPlayers.RemoveRange(count, seatPlayers.Count - count);
            bool watchersChanged = false;
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (member.IsHost || member.Player == Guid.Empty || seatPlayers.Contains(member.Player)) continue;
                Debug.Log($"[Online] {member.Name} has no seat on this {count}-player table and watches it.");
                member.Player = Guid.Empty;
                watchersChanged = true;
            }

            if (watchersChanged) BroadcastRoster();
            requester = TablePlayerHere(players);
        }

        // This computer's seat in the table's players (a watcher sees the table from the first seat).
        private PlayerId TablePlayerHere(List<PlayerId> players)
        {
            Member me = Me();
            Guid mine = me != null ? me.Player : myPlayer;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i].Value == mine) return players[i];
            }

            // SEAT-1: not known yet (the roster comes apart from the table). CheckOwnSeat deals the table again once it is.
            if (!hosting) Debug.Log("[Online] This computer's seat is not on the table yet: showing the first seat until the host's seat list arrives.");
            return players[0];
        }

        // SEAT-1: a joined computer plays the seat the host's roster gives it. A table built before that seat was known
        // showed the first seat (the host's); it is dealt again with the right one.
        private void CheckOwnSeat(string why)
        {
            if (hosting || !sharedTable || applying || myPlayer == Guid.Empty || !host.IsInitialized) return;
            if (host.localPlayerId.Value == myPlayer || !seatPlayers.Contains(myPlayer)) return;
            Debug.Log($"[Online] This computer showed another seat than its own ({why}): asking for the host's table to deal it again.");
            rebuildForSeat = true;
            RequestTable("this computer's seat was wrong", WholeTableCause.SeatMismatch);
        }

        // ---------- every frame ----------

        private void TickTable(float now)
        {
            if (!sharedTable || !host.IsInitialized || applying || host.rebuildingFromUndo || Replicated.InsideCommand) return;
            TrackMatch();

            if (!hosting)
            {
                if (clientInbox.GapSince >= 0f && now - clientInbox.GapSince > GapSeconds)
                {
                    SkipGap(clientInbox, null);
                    RequestTable("some changes did not arrive", WholeTableCause.GapSkip);
                }

                if (awaitingTable && now - lastTableRequest > TableRequestRepeatSeconds) RequestTable("still waiting for the table", WholeTableCause.StillWaiting);
                // R4: every request is answered (the command itself, a refusal, or a table). One left without an answer
                // was lost: the host's table says what is true.
                while (requestIds.Count > 0 && !Replicated.IsRequestPending(requestIds[0]))
                {
                    requestIds.RemoveAt(0); // answered (its command, a refusal or a whole table)
                    requestTimes.RemoveAt(0);
                }

                if (!awaitingTable && requestIds.Count > 0 && now - requestTimes[0] > RequestAnswerSeconds)
                {
                    for (int i = 0; i < requestTimes.Count; i++) requestTimes[i] = now; // asked once; again only after another wait
                    Debug.LogWarning($"[Online] {Replicated.PendingRequestCount} request(s) made here got no answer from the host in {RequestAnswerSeconds:0} s.");
                    RequestTable("a request got no answer", WholeTableCause.RequestUnanswered);
                }
            }
            else
            {
                for (int i = 0; i < members.Count; i++)
                {
                    Member member = members[i];
                    if (member.IsHost || member.FromClient.GapSince < 0f || now - member.FromClient.GapSince <= GapSeconds) continue;
                    SkipGap(member.FromClient, member);
                    SendTable(member, WholeTableCause.GapSkip);
                }
            }

            if (session.State != MultiplayerSessionState.InRoom) return; // getting back in: nothing goes out meanwhile
            // A change outside the command door that raised no event (a game's round step): the table is sent.
            if (host.matchState != null && host.matchState.Revision != lastRevision) MarkDirtyFrom(NetSyncCensus.SilentRevisionKind);
            if (matchReplaced)
            {
                matchReplaced = false;
                dirty = false;
                SendWholeTable(WholeTableCause.MatchReplaced);
            }
            else if (dirty && now - dirtyAt >= PushDelaySeconds)
            {
                dirty = false;
                SendWholeTable(WholeTableCause.DirtyChange);
            }

            if (now >= nextPoseAt)
            {
                // R5 (D12): twenty a second on average (the next time is counted from the last one, not from this frame).
                nextPoseAt = now - nextPoseAt > PoseSeconds ? now + PoseSeconds : nextPoseAt + PoseSeconds;
                SendPoses();
                if ((poseTicks++ & 1) == 0) // the two below keep their ten a second
                {
                    SendHeldCard(); // LIVE-HELD: a card held out of a deck, hand or Console
                    SendHand(); // HANDS-1: where this player's pointer is
                }
            }

            if (hosting && now >= nextCheckAt)
            {
                nextCheckAt = now + CheckSeconds;
                SendChecks();
            }
        }

        // Follows the match in play: its game steps (outside the command door) make the table be sent again.
        private void TrackMatch()
        {
            MatchState current = host.matchState;
            if (ReferenceEquals(current, trackedMatch)) return;
            if (acceptanceHandler == null) acceptanceHandler = OnAcceptance;
            if (trackedMatch != null) trackedMatch.AuthoritativeActionAccepted -= acceptanceHandler;
            trackedMatch = current;
            if (current == null) return;
            current.AuthoritativeActionAccepted += acceptanceHandler;
            lastRevision = current.Revision;
            if (!applying) matchReplaced = true; // a new table here (the host's Undo, Reset, a new game or floor)
        }

        private void OnAcceptance(AuthoritativeActionAcceptance acceptance)
        {
            if (trackedMatch != null) lastRevision = trackedMatch.Revision;
            if (applying || !sharedTable) return;
            if (host.CommandIds.IsRunning(acceptance.CommandId.Value)) return; // a command: it is sent as one
            if (Replicated.Replaying) return; // the computer that made the change sends what follows from it
            if (!host.IsPlayerOnThisComputer(acceptance.ActorPlayerId)) return; // that seat's computer sends it
            MarkDirtyFrom((int)acceptance.Kind); // N1 census: which action kind came outside the door
        }

        /// <summary>After each command (made here or replayed): the table's revision is where the commands left it.</summary>
        internal void OnCommandEnded()
        {
            if (trackedMatch != null && ReferenceEquals(trackedMatch, host.matchState)) lastRevision = trackedMatch.Revision;
        }

        /// <summary>A change that is not a command (a drawing, a game step): the whole table is sent a moment later.</summary>
        /// N1: the caller's file and line are filled in by the compiler (no allocation) for the census (spec §10).
        internal void MarkDirty(
            [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "",
            [System.Runtime.CompilerServices.CallerLineNumber] int callerLine = 0) =>
            MarkDirtyFrom(NetSyncCensus.NoKind, callerFile, callerLine);

        private void MarkDirtyFrom(
            int censusKind,
            [System.Runtime.CompilerServices.CallerFilePath] string callerFile = "",
            [System.Runtime.CompilerServices.CallerLineNumber] int callerLine = 0)
        {
            CensusDirty(callerFile, callerLine, censusKind); // N1 (test builds with netdiag.txt only)
            if (!sharedTable || applying || dirty) return;
            if (!hosting)
            {
                // R4 (doc 78, "guests never push whole tables"): a joined computer has nothing to send for a change made
                // outside the command door; the host is the only writer of the rules. If such a change did happen here,
                // the exact check after the host's next command finds it and the host's table sets this one right.
                if (host.matchState != null) lastRevision = host.matchState.Revision;
                return;
            }

            dirty = true;
            dirtyAt = Time.unscaledTime;
        }

        private void SendWholeTable(WholeTableCause cause)
        {
            if (host.matchState == null) return;
            census.DirtyCycleEnded(); // N1
            if (hosting) syncedMarks = host.TableMarks; // N2a: every joined computer gets these drawings with it
            if (hosting) BroadcastTable(null, cause); // R4: a joined computer never sends its table
            lastRevision = host.matchState.Revision;
        }

        // ---------- commands ----------

        // A command made here was accepted: the host sends it to everyone, a joined computer to the host.
        private void OnLocalCommand(object command)
        {
            if (!sharedTable || applying || session == null) return;
            if (InHostTurnStep)
            {
                Replicated.ForgetCommand(command); // N3b: the turn step's outcome carries it (one path)
                return;
            }

            byte[] payload;
            try
            {
                payload = TableWire.Write(command, false);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Online] {command.GetType().Name} could not be sent ({exception.Message}); the whole table is sent instead.");
                Replicated.ForgetCommand(command);
                MarkDirty();
                return;
            }

            if (hosting)
            {
                BeginHostCommand(Replicated.HandingOnLast && !Replicated.InsideCommand);
                writer.Write(payload);
                BroadcastPrepared(null);
            }
            else
            {
                if (command is CommitPhysicalObjectCommand thrown
                    && thrown.SettledDieValue.HasValue
                    && host.TrapFloorGame.IsRulesDie(thrown.ObjectId))
                {
                    // AUTH-DICE: the game reads this die only once the host's result is back (TickLate waits for it).
                    awaitingHostDice[thrown.Context.Id] = Time.unscaledTime;
                }

                DiagCommandSent(command); // NET-DIAG
                SendCommandToHost(payload);
            }
        }

        // DRAWFIX (owner test, 2026-12-21: every Draw 3 and every Skip Buy Phase by a joined player ended in "Replay
        // Rejected: CommitPhysicalObjectCommand ... from the host ... Conflict" and a whole table). Root cause: a step a
        // joined computer runs at once as several commands (per card: out of the deck, face up, locked; later: freed,
        // face down, back into the deck) went to the host as one message per command, and the transport hands those over
        // a few per tenth of a second. Between them the host's own physics committed states for that card (its first
        // place and a checkpoint while it was not locked yet; its rest once it was freed), and the host's order put
        // those commits in the middle of the step. The joined computer had already run the whole step, so there the card
        // was locked with a state, or back in the deck, and CommitPhysicalObjectUseCase refused the host's commit.
        // Such a step now goes to the host as one message and the host runs its commands one after another in one call,
        // as the joined computer did: the host's physics sees the card only as the step leaves it, exactly as when the
        // host's own player draws. Offline and on the host nothing is sent from here, so nothing changes there.
        private readonly List<byte[]> commandGroup = new List<byte[]>(16);
        private int commandGroupDepth;

        /// <summary>
        /// DRAWFIX: from here to <see cref="EndCommandGroup"/> the commands and requests a joined computer makes go to
        /// the host together, in their order, and the host runs them without a physics step of its own in between.
        /// Calls may nest; every Begin needs its End (use try/finally). Does nothing offline and on the host.
        /// </summary>
        internal void BeginCommandGroup() => commandGroupDepth++;

        internal void EndCommandGroup()
        {
            if (commandGroupDepth > 0) commandGroupDepth--;
            if (commandGroupDepth == 0) SendCommandGroup();
        }

        private void SendCommandToHost(byte[] payload)
        {
            if (commandGroupDepth > 0)
            {
                commandGroup.Add(payload);
                return;
            }

            SendOrderedToHost(MsgCommand, payload);
        }

        // Also called before any other numbered message to the host, so the order made here is the order sent.
        private void SendCommandGroup()
        {
            int count = commandGroup.Count;
            if (count == 0) return;
            if (!sharedTable || hosting || session == null)
            {
                commandGroup.Clear(); // the table stopped being shared meanwhile: nothing is owed to a host
                return;
            }

            if (count == 1)
            {
                byte[] only = commandGroup[0];
                commandGroup.Clear();
                SendOrderedToHost(MsgCommand, only);
                return;
            }

            BeginOrdered(MsgCommands);
            writer.Write(count);
            for (int i = 0; i < count; i++)
            {
                writer.Write(commandGroup[i].Length);
                writer.Write(commandGroup[i]);
            }

            commandGroup.Clear(); // before the send: SendOrderedToHost's own check finds nothing left to send first
            Flush();
            WriteSeq(outStream.GetBuffer(), ++clientSeq);
            session.SendToHost(outStream.GetBuffer(), 0, (int)outStream.Length);
        }

        // DRAWFIX: host. Each command of the step is checked, run and sent on exactly as if it had come alone
        // (HostCommand); only the host's own Update (its physics commits) no longer falls between two of them.
        private void HostCommands(Member member, byte[] message)
        {
            if (message.Length < 13) return;
            int count = BitConverter.ToInt32(message, 9);
            int at = 13;
            for (int i = 0; i < count; i++)
            {
                if (at + 4 > message.Length) throw new InvalidDataException("A group of commands ends early.");
                int length = BitConverter.ToInt32(message, at);
                at += 4;
                if (length <= 0 || length > message.Length - at) throw new InvalidDataException("A group of commands ends early.");
                byte[] one = new byte[9 + length]; // a MsgCommand as HostCommand reads it (its number is not read there)
                one[0] = MsgCommand;
                Buffer.BlockCopy(message, at, one, 9, length);
                at += length;
                long diagStart = System.Diagnostics.Stopwatch.GetTimestamp(); // M0 NET-DIAG: host stage of a confirm
                HostCommand(member, one);
                DiagHostCommand(diagStart);
            }
        }

        // R4: a host command's message: its number, then the host's revision after it when every computer that replayed
        // the same commands has that revision too (-1: not known for this one), then the command.
        private void BeginHostCommand(bool exactRevision)
        {
            BeginOrdered(MsgCommand);
            writer.Write(exactRevision && !dirty && host.matchState != null ? host.matchState.Revision : -1L); // fix 10: not while a whole table waits to go out
        }

        /// <summary>
        /// R4 (doc 78): what a joined computer still runs on its own table at once, before the host has seen it: the
        /// table's own handling of pieces (dragging and throwing a piece, a card moved, turned or drawn, the table
        /// tools; the host checks each as before). While the host's table is being put here everything runs here (the
        /// table's own set-up). A game's rule command is a request: it is not run here.
        /// </summary>
        private bool PredictsHere(object command) => applying || !IsRuleCommand(command);

        private static readonly Dictionary<Type, bool> ruleCommandTypes = new Dictionary<Type, bool>(64);

        /// <summary>
        /// R4: a game's rule command (every command a game cartridge defines: its namespace is under
        /// ConsoleCards.Games). The answer is kept per type, so asking allocates nothing after the first time.
        /// </summary>
        internal static bool IsRuleCommand(object command)
        {
            if (command == null) return false;
            Type type = command.GetType();
            if (ruleCommandTypes.TryGetValue(type, out bool rule)) return rule;
            string space = type.Namespace;
            rule = space != null && space.StartsWith("ConsoleCards.Games.", StringComparison.Ordinal);
            ruleCommandTypes[type] = rule;
            return rule;
        }

        // R4: a command made here that this table does not run itself: sent to the host, in order with the others.
        private void OnLocalRequest(object command)
        {
            CommandId id = Replicated.ContextOf(command).Id;
            if (!sharedTable || hosting || session == null)
            {
                Replicated.TakeRefusal(id);
                return;
            }

            byte[] payload;
            try
            {
                payload = TableWire.Write(command, false);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Online] {command.GetType().Name} could not be sent to the host ({exception.Message}); nothing was changed.");
                Replicated.TakeRefusal(id);
                return;
            }

            requestIds.Add(id); // R4 fix 5: timed from now until it is answered (before the send: a failed send is timed too)
            requestTimes.Add(Time.unscaledTime);
            DiagCommandSent(command); // NET-DIAG
            SendCommandToHost(payload);
        }

        // R4: host → the computer that asked: its command was not run (no whole table: nothing changed on its table).
        private void SendRefused(Member member, object command, byte verdict)
        {
            if (member == null || !member.Connected || member.Connection < 0) return;
            CommandId id = Replicated.ContextOf(command).Id;
            if (id.IsEmpty) return;
            BeginOrdered(MsgRefused);
            WriteGuid(id.Value);
            writer.Write(verdict);
            writer.Write(!dirty && host.matchState != null ? host.matchState.Revision : -1L); // no exact revision while a whole table waits
            SendPrepared(member);
        }

        // R4: verdict codes of MsgRefused (diagnostics only; the notice says it in words).
        private const byte RefusedByPolicy = 1;
        private const byte RefusedByTable = 2;

        private void ClientRefused(byte[] message)
        {
            if (!sharedTable || hosting || message.Length < 9 + 16 + 1 + 8) return;
            BinaryReader reader = Reader(message);
            reader.ReadBytes(9);
            CommandId id = new CommandId(ReadGuid(reader));
            byte verdict = reader.ReadByte();
            long hostRevision = reader.ReadInt64();
            if (awaitingTable) return; // the whole table that is coming answers everything
            int kind = Replicated.TakeRefusal(id);
            DiagCommandDropped(id); // NET-DIAG
            if (kind == 0) return;
            diagRequestsRefused++;
            if (kind == 2)
            {
                // A move this table made at once and the host did not: this table is one change ahead until the host's
                // record of the piece (or its table) has set it right. The exact check measures from there.
                leadRebase = true;
                return;
            }

            Debug.Log($"[Online] The host did not run a request made here ({(verdict == RefusedByPolicy ? "refused by its checks" : "it did not fit its table")}); nothing changed on this table.");
            host.TrapFloorGame.RefreshAfterRefusedRequest();
            CheckHostRevision(hostRevision, "a refused request");
        }

        // R4 (doc 78, the exact check): after a command from the host, with nothing made here still unconfirmed, this
        // table has run the same commands as the host's and so has the same revision. The first difference asks for
        // the whole table. False when it asked.
        private bool CheckHostRevision(long hostRevision, string after)
        {
            if (hostRevision < 0L || hosting || !sharedTable || awaitingTable || applying || host.matchState == null
                || waitingForContent != null || Replicated.UnconfirmedCount > 0)
                return true;
            long here = host.matchState.Revision;
            if (leadRebase)
            {
                leadRebase = false;
                revisionLead = here - hostRevision;
                return true;
            }

            if (here - revisionLead == hostRevision) return true;
            diagRevisionMismatches++;
            Debug.LogWarning($"[Online] After {after} this table is at change {here - revisionLead}, the host's at {hostRevision}: asking for the host's table.");
            RequestTable("this table's change count differed from the host's", WholeTableCause.RevisionMismatch);
            return false;
        }

        // ---------- AUTH-DICE ----------

        private readonly Dictionary<CommandId, float> awaitingHostDice = new Dictionary<CommandId, float>();
        private const float HostDieWaitSeconds = 4f;

        /// <summary>
        /// A joined computer threw a die a rule reads (Full) and the host's result is not back yet. The game does not read
        /// the die meanwhile, so it never acts on a face the host then replaces.
        /// </summary>
        internal bool RulesDiceAwaitingHost
        {
            get
            {
                if (awaitingHostDice.Count == 0) return false;
                float now = Time.unscaledTime;
                List<CommandId> late = null;
                foreach (KeyValuePair<CommandId, float> pair in awaitingHostDice)
                {
                    if (now - pair.Value > HostDieWaitSeconds) (late ??= new List<CommandId>()).Add(pair.Key);
                }

                if (late != null)
                {
                    for (int i = 0; i < late.Count; i++) awaitingHostDice.Remove(late[i]);
                    Debug.LogWarning("[Authority] The host's die result did not come back in time; asking for the table.");
                    RequestTable("a die result from the host did not come back", WholeTableCause.DieResultMissing);
                }

                return awaitingHostDice.Count > 0;
            }
        }

        private void TakeHostDieResult(CommitPhysicalObjectCommand echoed)
        {
            bool waited = awaitingHostDice.Remove(echoed.Context.Id);
            if (!waited || !echoed.SettledDieValue.HasValue) return;
            host.TakeHostDieResult(echoed);
        }

        private void HostCommand(Member member, byte[] message)
        {
            if (!sharedTable) return;
            object command = TableWire.Read(message, 9, message.Length - 9, false);
            CommandContext context = Replicated.ContextOf(command);
            if (member.Player == Guid.Empty || context.RequestedByPlayerId.Value != member.Player)
            {
                SendTable(member, WholeTableCause.CommandRefused); // a watcher, or a seat that is not theirs: their table is set right
                return;
            }

            // AUTH-DUP / AUTH-DRAW (2026-11-06): a command id runs once; a draw goes only into the sender's own Hand.
            HostCommandVerdict verdict = hostCommandPolicy.Check(
                host.matchState,
                new PlayerId(member.Player),
                command,
                controllerDeckCheck ??= new Func<ContainerId, bool>(host.TrapFloorGame.IsControllerDeck),
                gameCommandCheck ??= new Func<object, PlayerId, bool>(host.TrapFloorGame.HostAllowsCommand)); // AUTH-PRIZE
            if (verdict == HostCommandVerdict.Duplicate)
            {
                Debug.Log($"[Authority] Ignored a repeated {command.GetType().Name} from {member.Name}.");
                return; // it already ran and was sent; nothing changes
            }

            if (verdict != HostCommandVerdict.Allowed)
            {
                if (command is CommitPhysicalObjectCommand refusedCommit) NotePhysicsRefused(member, refusedCommit, verdict);
                else Debug.Log($"[Authority] Refused {command.GetType().Name} from {member.Name}: {verdict}.");
                // P8A (owner, 2026-11-13): a piece settling on its own is refused quietly and the whole table goes back at
                // most every few seconds (RefusalReconciliation); a player's own refused action is answered as before.
                if (RefusalReconciliation.NotifiesPlayer(command))
                {
                    string notice = verdict == HostCommandVerdict.RefusedByGame
                        ? host.TrapFloorGame.HostRefusal ?? "The host refused that against its own table."
                        : verdict == HostCommandVerdict.InvalidPosition
                            ? "The host refused that: the position is not on the table."
                            : "The host refused that: Controller cards are drawn into your own hand only.";
                    // P8A: one drop is refused several times (the release and each checkpoint after it): one notice for it.
                    if (!(lastNotice.TryGetValue(member.Player, out var said) && said.Text == notice && Time.unscaledTime - said.At < 3f))
                        SendNotice(member, notice);
                    lastNotice[member.Player] = (notice, Time.unscaledTime);
                }

                // P8A (owner QA, 2026-11-13: hand cards glitched while a defeated player's pawn was dragged and refused):
                // a refused move of a loose piece is set right with that piece alone (put back if it was left in the
                // sender's hand, then the host's record of it); the whole table, which rebuilds the sender's table, is only
                // for what one piece cannot set right.
                if (command is CommitPhysicalObjectCommand refusedHold)
                {
                    ReturnRefusedHold(member, refusedHold);
                    SendRefused(member, command, RefusedByPolicy); // R4: it stops counting as unconfirmed there
                    if (SendPieceCorrection(member, refusedHold.ObjectId)) return;
                }

                // R4 (doc 78): a refused request changed nothing on the sender's table: the small answer (and the notice
                // above), no whole table. A refused move the sender made at once is set right as before.
                if (IsRuleCommand(command))
                {
                    SendRefused(member, command, RefusedByPolicy);
                    return;
                }

                if (refusalReconciliation.SendsTable(member.Player, command, Time.unscaledTime)) SendTable(member, WholeTableCause.CommandRefused);
                return;
            }

            // AUTH-DICE (owner, 2026-11-06): in Full, a die a rule reads gets the host's own result; the command that is
            // run and sent on (to the thrower too, which turns its die to match) carries it.
            if (command is CommitPhysicalObjectCommand thrown
                && host.TrapFloorGame.TryHostRulesDie(thrown, out CommitPhysicalObjectCommand hostResult))
            {
                try
                {
                    TableWire.Write(hostResult, false); // it must be writable: it is sent on below (OnLocalCommand)
                    command = hostResult;
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[Authority] The host's die result could not be sent ({exception.Message}); the throw is refused.");
                    SendTable(member, WholeTableCause.CommandRefused);
                    return;
                }
            }

            List<PlayerId> outBefore = host.TrapFloorGame.OutPlayersNow(); // NOTICE-REMOTE
            CommitPhysicalObjectCommand physicalCommit = command as CommitPhysicalObjectCommand;
            PhysicalObjectState physicalBefore = physicalCommit != null && host.matchState != null && host.matchState.ContainsObject(physicalCommit.ObjectId)
                ? host.matchState.GetObject(physicalCommit.ObjectId).PhysicalState
                : null;
            ReplayOutcome outcome = ReplayOutcome.Unknown;
            // R2/R3 (doc 78, "rule chains on the host"): the host's replay collects the command and the follow-ups the
            // game makes to it here (the forced move and landing after a Spring or Crane) and hands them to
            // OnLocalCommand in order when it ends: that sends each one to everyone once, the sender too (it knows its
            // own command and skips it). The message is no longer sent on by hand.
            int nestedBefore = Replicated.NestedHostReplays;
            host.RunWithCardSlide(AbilityCardMovedBy(command), () => (outcome = Replicated.ReplayAsHost(command)) == ReplayOutcome.Accepted);
            if (Replicated.NestedHostReplays != nestedBefore) // review R1: never expected; the command was still sent on
                Debug.LogError($"[Authority] {command.GetType().Name} from {member.Name} was replayed inside another command: it was sent on without its follow-ups.");
            host.TrapFloorGame.AnnounceOutChanges(outBefore);
            if (outcome == ReplayOutcome.Accepted && physicalCommit != null) // P8A: where a held piece rested before its hold
                heldReturn.NoteAccepted(host.matchState, physicalCommit.ObjectId, physicalBefore, physicalCommit.State);
            switch (outcome)
            {
                case ReplayOutcome.Accepted:
                    break; // sent on by OnLocalCommand (above), with its follow-ups after it
                case ReplayOutcome.OtherTable:
                    break; // made on a table replaced since; the new one is already on its way to them
                default:
                {
                    if (physicalCommit != null) // P8A: one piece is set right with that piece alone
                    {
                        ReturnRefusedHold(member, physicalCommit);
                        SendRefused(member, command, RefusedByTable); // R4: it stops counting as unconfirmed there
                        if (SendPieceCorrection(member, physicalCommit.ObjectId))
                        {
                            LogReplayRefused(command, outcome, $"sending {member.Name} the host's record of that piece");
                            break;
                        }
                    }
                    else if (IsRuleCommand(command))
                    {
                        // R4 (doc 78): a request the host's table did not take changed nothing on the sender's table:
                        // the small answer and a notice, no whole table.
                        LogReplayRefused(command, outcome, $"telling {member.Name} it was not done (no whole table: a request)");
                        SendRefused(member, command, RefusedByTable);
                        string notDone = host.TrapFloorGame.RefusedRequestText(command)
                            ?? "That could not be done: the host's table did not allow it.";
                        if (!(lastNotice.TryGetValue(member.Player, out var told) && told.Text == notDone && Time.unscaledTime - told.At < 3f))
                            SendNotice(member, notDone);
                        lastNotice[member.Player] = (notDone, Time.unscaledTime);
                        break;
                    }

                    bool sendTable = refusalReconciliation.SendsTable(member.Player, command, Time.unscaledTime); // P8A
                    LogReplayRefused(command, outcome, sendTable
                        ? $"sending {member.Name} the host's whole table"
                        : "a piece settling on its own: no whole table this time (one went to them in the last few seconds)"); // PHY-5
                    if (sendTable) SendTable(member, WholeTableCause.CommandRefused); // it did not fit the host's table: theirs is set right
                    break;
                }
            }
        }

        // P8A STAGE-A diagnostics (live finding, 2026-11-13 host console: "Refused CommitPhysicalObjectCommand from
        // Player 1 (2): RefusedByGame" with "Pawn move refused (Full, PlayerIsOut)" several times a second): each refused
        // physics commit sends the guest the host's whole table again, which puts that piece back on the host's last
        // accepted state there; if the guest's physics then commits it again, the two computers loop. Counted per guest
        // and logged at most every 3 s with the rate, so the loop is visible without one line per refusal.
        private readonly Dictionary<Guid, (int Count, int Logged, float NextLog, float Since, float Last)> physicsRefusals =
            new Dictionary<Guid, (int Count, int Logged, float NextLog, float Since, float Last)>();

        private readonly RefusalReconciliation refusalReconciliation = new RefusalReconciliation();
        private readonly HeldReturnPolicy heldReturn = new HeldReturnPolicy();
        private readonly Dictionary<Guid, (string Text, float At)> lastNotice = new Dictionary<Guid, (string Text, float At)>();

        // P8A (owner, 2026-11-13 live test: a pawn another player tried to move floated in the air and its reach lights
        // stayed on): a refused move must never leave the piece held by the player who was refused. The host puts it back
        // where it rested before that hold, in the holder's name (the only player the table lets end a hold), and sends
        // that to every other computer; the refused sender gets the host's whole table (which holds it) right after.
        // Host → the refused sender, in order with the host's commands: the host's record of one loose piece.
        private int pieceCorrectionsSent;

        private bool SendPieceCorrection(Member member, TabletopObjectId objectId)
        {
            if (member == null || !PieceCorrection.TryCapture(host.matchState, objectId, out PieceCorrection correction)) return false;
            byte[] payload;
            try
            {
                payload = TableWire.Write(correction, false);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Online] A piece's record could not be written ({exception.Message}); the whole table is sent.");
                return false;
            }

            BeginOrdered(MsgPiece);
            writer.Write(host.matchState.Revision); // R4: the exact check measures from here
            writer.Write(payload);
            SendPrepared(member);
            pieceCorrectionsSent++;
            diagPieceFixes++; // NET-DIAG
            if (pieceCorrectionsSent == 1 || pieceCorrectionsSent % 20 == 0)
                Debug.Log($"[Online] Sent {member.Name} the host's record of a refused piece instead of the whole table ({pieceCorrectionsSent} so far).");
            return true;
        }

        // Guest: the host refused a move of this piece made here; its record is the host's again. No rebuild.
        private void ClientPiece(byte[] message)
        {
            if (!sharedTable || awaitingTable || host.matchState == null || message.Length < 17) return;
            leadRebase = true; // R4: a move made here was refused; this table's lead is measured again at the next check
            object read = TableWire.Read(message, 17, message.Length - 17, false);
            if (!(read is PieceCorrection correction) || !correction.ApplyTo(host.matchState))
            {
                RequestTable("a piece the host set right is not loose here", WholeTableCause.PieceMissing);
                return;
            }

            host.PresentAcceptedObject(correction.ObjectId);
            diagPieceFixes++; // NET-DIAG
            Debug.Log($"[Online] The host set one piece right ({correction.State.Mode}); the rest of the table is unchanged.");
        }

        private bool ReturnRefusedHold(Member member, CommitPhysicalObjectCommand refused)
        {
            if (member == null || member.Player == Guid.Empty || host.matchState == null) return false;
            bool held = heldReturn.TryBuildReturn(host.matchState, new PlayerId(member.Player), refused.ObjectId, CommandId.New(),
                out CommitPhysicalObjectCommand putBack);
            // Audit T-2: a piece no longer held but still moving (a legal drop that rolled on): stopped where the host
            // last accepted it, so the sender's physics and the host's refusals do not loop.
            if (!held && !heldReturn.TryBuildSettle(host.matchState, new PlayerId(member.Player), refused.ObjectId, CommandId.New(),
                    out putBack))
                return false;
            if (Replicated.Replay(putBack) != ReplayOutcome.Accepted)
            {
                Debug.LogWarning($"[Authority] A refused move could not be set right here ({Replicated.LastReplayRefusal}); the table is sent.");
                return false;
            }

            if (!held)
            {
                byte[] settled = TableWire.Write(putBack, false);
                BeginHostCommand(false); // R4: the refused sender does not get it, so no exact revision goes with it
                writer.Write(settled);
                BroadcastPrepared(member);
                Debug.Log($"[Authority] {member.Name}'s piece rolled on to a refused place: stopped where the host last accepted it, on every computer.");
                return true;
            }

            heldReturn.NoteReturned(refused.ObjectId);
            byte[] payload = TableWire.Write(putBack, false);
            BeginHostCommand(false); // R4: as above
            writer.Write(payload);
            BroadcastPrepared(member); // every other computer; the refused sender gets the host's record of the piece
            string kind = host.matchState.GetObject(refused.ObjectId).Kind.ToString();
            Debug.Log($"[Authority] {member.Name}'s refused move left the {kind} in their hand on the host's table: put back where it "
                + $"rested before they picked it up, on every computer ({heldReturn.Returned} put back so far).");
            return true;
        }

        private void NotePhysicsRefused(Member member, CommitPhysicalObjectCommand commit, HostCommandVerdict verdict)
        {
            float now = Time.unscaledTime;
            Guid key = member.Player;
            physicsRefusals.TryGetValue(key, out var entry);
            if (entry.Count > 0 && now - entry.Last > 10f) entry = default; // a new episode
            if (entry.Count == 0) entry.Since = now;
            entry.Count++;
            entry.Last = now;
            if (now >= entry.NextLog)
            {
                int fresh = entry.Count - entry.Logged;
                float span = Mathf.Max(0.001f, now - entry.Since);
                string kind = host.matchState != null && host.matchState.ContainsObject(commit.ObjectId)
                    ? host.matchState.GetObject(commit.ObjectId).Kind.ToString()
                    : "unknown piece";
                Debug.LogWarning($"[PhysDiag] Host refused {fresh} physics commit(s) from {member.Name} since the last note "
                    + $"({entry.Count} in {span:0.0} s, {entry.Count / span:0.0}/s): latest {kind} {commit.State?.Mode}, {verdict}"
                    + $"{(verdict == HostCommandVerdict.RefusedByGame && host.TrapFloorGame.HostRefusal != null ? " — " + host.TrapFloorGame.HostRefusal : string.Empty)}. "
                    + (RefusalReconciliation.IsPhysicsOnly(commit)
                        ? $"Physics-only: refused quietly, their table re-sent at most every {RefusalReconciliation.PhysicsOnlyTableSeconds:0} s "
                            + $"({refusalReconciliation.SuppressedTables} whole tables not sent so far)."
                        : "A player's action: they get the notice and the host's whole table."));
                entry.Logged = entry.Count;
                entry.NextLog = now + 3f;
            }

            physicsRefusals[key] = entry;
        }

        private void ClientCommand(byte[] message)
        {
            if (!sharedTable || awaitingTable || message.Length < 17) return;
            long hostRevision = BitConverter.ToInt64(message, 9); // R4: the host's revision after it (-1: not given)
            object command = TableWire.Read(message, 17, message.Length - 17, false);
            List<PlayerId> outBefore = host.TrapFloorGame.OutPlayersNow(); // NOTICE-REMOTE
            ReplayOutcome outcome = ReplayOutcome.Unknown;
            // VIEWFIX (owner test, 2026-12-21: after a joined player's Skip Buy Phase the returned Ability cards stayed
            // lying on that player's screen, though they were in the deck): the host's copy of a command this computer
            // already ran changes nothing here, so there is no slide to show for it. Preparing one stops the card's
            // running move where it is (RunWithCardSlide captures its start that way), and this computer's own return
            // slide and riffle into the deck were still under way when the copy arrived: the card froze on the table.
            TabletopObjectId slidingCard = Replicated.RanHereUnconfirmed(Replicated.ContextOf(command).Id)
                ? TabletopObjectId.Empty
                : AbilityCardMovedBy(command);
            host.RunWithCardSlide(slidingCard, () => (outcome = Replicated.Replay(command)) == ReplayOutcome.Accepted);
            host.TrapFloorGame.AnnounceOutChanges(outBefore);
            if (outcome == ReplayOutcome.AlreadyApplied) DiagCommandConfirmed(command); // NET-DIAG
            if (outcome == ReplayOutcome.Accepted && Replicated.LastReplayWasOwnRequest)
            {
                DiagCommandConfirmed(command); // R4: this computer's own request came back and was run here now
            }

            // R4: what the player's own action goes on to do on this screen once its command is the table's (the part
            // that ran right after the command when it was run here at once).
            if (outcome == ReplayOutcome.Accepted) host.TrapFloorGame.RunRequestTails();
            if (outcome == ReplayOutcome.AlreadyApplied && command is CommitPhysicalObjectCommand own)
                TakeHostDieResult(own); // AUTH-DICE: our own throw came back; a rules die shows the host's result
            if (outcome == ReplayOutcome.Rejected || outcome == ReplayOutcome.Unknown)
            {
                LogReplayRefused(command, outcome, "asking the host for the whole table");
                RequestTable("a change from the host did not fit this table", WholeTableCause.ReplayFailed);
                return;
            }

            if (outcome == ReplayOutcome.Accepted || outcome == ReplayOutcome.AlreadyApplied)
                CheckHostRevision(hostRevision, "a command from the host"); // R4: the exact check
        }

        // P8A STAGE-A PHY-5 (owner, 2026-11-13): a replayed command that did not fit says what it was and why, before the
        // whole table is asked for or sent: its type, a short safe id (the first 8 hex digits of its command id), the
        // seat it came from and the handler's own result (a status or error code). No card identity, no table contents.
        private void LogReplayRefused(object command, ReplayOutcome outcome, string next)
        {
            diagReplayRefused++; // NET-DIAG
            CommandContext context = Replicated.ContextOf(command);
            string id = context.Id.IsEmpty ? "none" : context.Id.Value.ToString("N").Substring(0, 8);
            string reason = outcome == ReplayOutcome.Unknown
                ? "no handler for this command type on this table"
                : string.IsNullOrEmpty(Replicated.LastReplayRefusal) ? "refused (no reason given)" : Replicated.LastReplayRefusal;
            string mode = command is CommitPhysicalObjectCommand commit && commit.State != null ? $", physical mode {commit.State.Mode}" : string.Empty;
            Debug.LogWarning($"[Online] Replay {outcome}: {command.GetType().Name} {id} from {SeatLabel(context.RequestedByPlayerId)}{mode}: "
                + $"{reason} (table revision {host.matchState?.Revision ?? -1}); {next}.");
        }

        private string SeatLabel(PlayerId player)
        {
            if (player.IsEmpty) return "no seat";
            for (int i = 0; i < members.Count; i++)
            {
                if (members[i].Player == player.Value) return $"{members[i].Name}{(members[i].IsHost ? " (host)" : string.Empty)}";
            }

            return "a seat with no member here";
        }

        // P8A (owner, 2026-11-10: "I saw the slide on the client, not on the host"): an Ability card another computer
        // dealt, bought, gave as a starting Ability or put back slides here too, as it did on that computer.
        private TabletopObjectId AbilityCardMovedBy(object command)
        {
            if (host.trapFloorTemplate == null || host.matchState == null) return TabletopObjectId.Empty;
            if (command is ConsoleCards.Games.TrapFloor.TrapFloorBuyFromShopCommand buy) return buy.SourceCardId;
            if (!(command is TransferCardCommand transfer)) return TabletopObjectId.Empty;
            ContainerId deck = host.trapFloorTemplate.AbilityDeckId;
            ContainerId starting = ConsoleCards.Games.TrapFloor.TrapFloorTemplateFactory.StartingAbilitiesId;
            bool abilityPile(ContainerId id) => !id.IsEmpty && (id == deck || id == starting);
            if (!host.matchState.Cards.TryGetValue(transfer.CardObjectId, out var card)) return TabletopObjectId.Empty;
            return abilityPile(card.BaseState.ContainerId) || abilityPile(transfer.DestinationContainerId)
                ? transfer.CardObjectId
                : TabletopObjectId.Empty;
        }

        // ---------- whole tables ----------

        private byte[] TablePayload()
        {
            if (host.activeSession == null || host.matchState == null) return null;
            long timed = DiagStart(); // R1 (doc 78): how long packing a whole table takes on this computer
            try
            {
                // M1a filtering (owner, 2026-11-05): a payment in progress names cards chosen from a Hand. No other
                // computer uses it (each keeps its own, B01), so it never leaves this computer.
                return TableWire.Write(new OnlineTablePacket
                {
                    Setup = CaptureSetup(),
                    Snapshot = host.SessionService.CaptureUndoSnapshot().WithoutPayment(),
                }, true);
            }
            catch (Exception exception)
            {
                Debug.LogError($"[Online] The table could not be packed to send: {exception}");
                return null;
            }
            finally
            {
                DiagEnd(timed, "packing a whole table");
            }
        }

        private OnlineTableSetup CaptureSetup()
        {
            TabletopSessionSelection selection = host.activeSession.Selection;
            bool game = selection.Kind == TabletopSessionKind.GameTemplate;
            IReadOnlyList<PlayerId> players = host.activeSession.Request.ActivePlayerIds;
            Guid[] ids = new Guid[players.Count];
            for (int i = 0; i < ids.Length; i++) ids[i] = players[i].Value;
            int deal = 0;
            if (game && host.Cartridges.TryGetTemplateSetup(selection.GameTemplateId, out IGameCartridge owner, out _)) deal = owner.DealPlayerCount;
            TableSpec table = host.CurrentTableSpec;
            return new OnlineTableSetup
            {
                Kind = game ? 1 : 0,
                TemplateId = game ? selection.GameTemplateId.Value : Guid.Empty,
                DealPlayers = deal,
                WinMode = (int)host.TrapFloorGame.WinMode,
                Anticlockwise = host.TrapFloorGame.Anticlockwise ? 1 : 0,
                FloorIndex = lastFloorIndex,
                Seed = lastSeed,
                Players = ids,
                MatchId = host.matchState.Id.Value,
                Colours = currentColours,
                Table = table != null ? table.Copy() : null,
                Revision = host.matchState.Revision,
                ContentHash = hosting ? hostContentHash : roomContentHash,
                RuleSetId = host.RulesCardPanel.ActiveRuleSetId,
                PlayerGame = host.PlayerGamesPanel.activePlayerGame != null ? JsonUtility.ToJson(host.PlayerGamesPanel.activePlayerGame) : string.Empty,
                CarriedAvatars = DealtAvatarsForSetup(),
                StageIndex = host.trapFloorStageIndex,
                FloorByPlayers = host.TrapFloorGame.FloorByPlayersChoice.HasValue ? (host.TrapFloorGame.FloorByPlayersChoice.Value ? 1 : 0) : -1,
            };
        }

        // SEC-3 (owner decision B, 2026-11-05): a computer without a seat (watching) receives no table data at all,
        // until the authority migration can send it only what is public (doc 10). It is told why instead.
        private bool IsWatcher(Member member) =>
            sharedTable && member != null && !member.IsHost && member.Player == Guid.Empty;

        private void SendTable(Member member, WholeTableCause cause)
        {
            if (IsWatcher(member))
            {
                if (member.WatchNoticeSent) return;
                member.WatchNoticeSent = true;
                SendNotice(member, "This table is full. Watching a game is not available yet: wait for the next game, or ask the host for a seat.");
                return;
            }

            byte[] payload = TablePayload();
            if (payload == null || !member.Connected || member.Connection < 0) return;
            DiagTableOut(payload.Length, false, cause); // NET-DIAG
            BeginOrdered(MsgTable);
            writer.Write(payload);
            Flush();
            SendPrepared(member);
            SendGameBoardGrid(member); // P-2a: the board grid is part of the table's setup
            SendRulebookSpot(member); // BOOK-SYNC-2: and where the table's rulebook lies
        }

        private void BroadcastTable(Member except, WholeTableCause cause)
        {
            if (!AnyClientConnected(except)) return;
            byte[] payload = TablePayload();
            if (payload == null) return;
            DiagTableOut(payload.Length, false, cause); // NET-DIAG
            BeginOrdered(MsgTable);
            writer.Write(payload);
            BroadcastPrepared(except);
            if (hosting) BroadcastGameBoardGrid(); // P-2a: the board grid is part of the table's setup
            if (hosting)
            {
                sentRulebookSpot = null; // BOOK-SYNC-2: every table carries the book's spot
                SendRulebookSpot(null);
            }
            if (hosting && resetReadyAfterTable && except == null)
            {
                // READY-FLICKER: the next game asks again; the guests are at the table already when this roster comes.
                resetReadyAfterTable = false;
                for (int i = 0; i < members.Count; i++) members[i].Ready = members[i].IsHost;
                BroadcastRoster();
            }
        }

        private bool resetReadyAfterTable;

        // R4 (doc 78, "guests never push whole tables"): a joined computer no longer sends its table, and the host
        // takes none. A table that still arrives from a joined computer (an older copy cannot join: the protocol
        // number differs) changes nothing here; the sender's table is set right with the host's.
        private void HostPush(Member member, byte[] message)
        {
            if (!sharedTable || member == null) return;
            Debug.LogWarning($"[Authority] Refused a whole table from {member.Name}: only the host's table is sent.");
            SendTable(member, WholeTableCause.PushRejected);
        }

        private void ClientTable(byte[] message)
        {
            DiagTableIn(message.Length); // NET-DIAG
            OnlineTablePacket packet = TableWire.Read(message, 9, message.Length - 9, true) as OnlineTablePacket;
            if (packet == null || packet.Setup == null) return;
            if (!HasContentFor(packet))
            {
                // TABLE-FIRST (owner, 2026-11-28: "all the players enter the game and see the common components; only the
                // cards' faces are missing until they arrive"): the host's table is put here at once; the card pictures and
                // names come with the content, and the table is dealt again from the host then. Only a table that cannot
                // be built without the content (a game made in CREATE not here yet) waits for it, as before.
                if (!sharedTable) StartSharing(false);
                if (ApplyPacket(packet))
                {
                    waitingForContent = null;
                    tableWithoutCards = true;
                    ShowCardsLoading();
                }
                else
                {
                    awaitingTable = false; // dealt when the content is here (ReadContent), not asked for again meanwhile
                    Debug.Log("[Online] The host's table needs its content first: it is dealt once the cards are here.");
                }

                return;
            }

            if (!sharedTable) StartSharing(false);
            ApplyPacket(packet);
        }

        // Puts another computer's table here: dealt again when it is another table, then shown as it is now.
        private bool ApplyPacket(OnlineTablePacket packet)
        {
            long timed = DiagStart(); // R1 (doc 78): how long putting a whole table on this computer takes
            try
            {
                return ApplyPacketTimed(packet);
            }
            finally
            {
                DiagEnd(timed, "putting a whole table on this computer");
            }
        }

        private bool ApplyPacketTimed(OnlineTablePacket packet)
        {
            OnlineTableSetup setup = packet.Setup;
            if (setup == null || packet.Snapshot == null) return false;
            bool ok;
            string error = null;
            DiagTableApplyBegin(setup); // M0 NET-DIAG: what this computer had open before the whole table rebuilds it
            applying = true;
            applySetup = setup;
            try
            {
                tablePlayerCount = setup.Players != null ? setup.Players.Length : 0;
                lastSeed = setup.Seed;
                lastFloorIndex = setup.FloorIndex;
                if (!hosting)
                {
                    seatPlayers.Clear();
                    if (setup.Players != null) seatPlayers.AddRange(setup.Players);
                    currentColours = setup.Colours;
                }

                bool another = rebuildForSeat || host.activeSession == null || host.matchState == null || host.matchState.Id.Value != setup.MatchId;
                rebuildForSeat = false;
                ok = true;
                if (another)
                {
                    if (!hosting && IsFrontEndOpen())
                    {
                        host.GameSelectPanel.returnToGameSelect = false;
                        host.runtimeUi.CloseGameSelect(); // the game starts: everyone goes to the table
                        // P-CAM (owner, 2026-11-14: the opening camera move "only plays on the host"): a guest coming from
                        // the room to a game's table gets the same opening as the host (CAM-1). A resync or a next floor,
                        // with the table already showing, does not replay it. QA 2026-11-14: started while the table was
                        // dealt it never showed on the guest (the host's table is put on it afterwards), so it starts
                        // once that table is here.
                        introOnArrival = setup.Kind == 1;
                    }

                    ok = BuildFromSetup(setup, out error);
                }

                // NOTICE-REMOTE (2026-11-06): eliminations and escapes made on another computer are announced here too.
                List<PlayerId> outBefore = another ? null : host.TrapFloorGame.OutPlayersNow();
                if (ok) ok = host.RestoreOnlineSnapshot(packet.Snapshot, setup.Revision, out error);
                if (ok) host.TrapFloorGame.AnnounceOutChanges(outBefore);
                if (ok && !hosting) host.TrapFloorGame.RevalidateHintsAfterHostTable(); // REFUSAL-CORRECTION
            }
            catch (Exception exception)
            {
                ok = false;
                error = exception.Message;
                Debug.LogException(exception);
            }
            finally
            {
                applySetup = null;
                TrackMatch(); // the new match is followed without being sent back
                applying = false;
            }

            Replicated.ForgetAppliedCommands();
            host.TrapFloorGame.ForgetRequestTails(); // R4: the whole table answers everything asked before it
            if (ok && !hosting) host.TrapFloorGame.MirrorTurnFieldsAfterHostTable(); // R4 fix 3
            revisionLead = 0L; // R4: the host's table, the host's revision
            leadRebase = false;
            DiagTableApplyEnd(ok); // M0 NET-DIAG
            awaitingHostDice.Clear(); // AUTH-DICE: the table now holds the host's results
            dirty = false;
            matchReplaced = false;
            // RESYNC-1 (owner, 2026-11-25: "next floor did not start on the client"): a table that could not be shown is asked
            // for again after the usual wait; before, the wait was dropped and the guest stayed on the old floor for good.
            awaitingTable = !ok && !hosting;
            if (awaitingTable) lastTableRequest = Time.unscaledTime;
            mismatches = 0;
            if (host.matchState != null) lastRevision = host.matchState.Revision;
            if (ok && !hosting) LinkTableArrived(); // P8A: the host's whole table is here: play may resume
            if (ok) MarksAfterTable(); // N2a (was MARKS-SYNC KeepUnsentMarks): this computer's unanswered drawings changes
            if (ok && !hosting) Debug.Log($"[Phase] The host's table is shown here (floor {setup.FloorIndex + 1})."); // DIAG-1
            if (ok) CheckOwnSeat("the host's table");
            if (introOnArrival)
            {
                introOnArrival = false;
                if (ok) host.PlayGameIntroNow();
            }
            if (!ok)
            {
                Debug.LogWarning($"[Online] The table from {(hosting ? "a player" : "the host")} could not be shown here: {error}");
                host.ShowMessage($"The shared table could not be shown here: {error}");
            }

            return ok;
        }

        // MARKS-SYNC (owner, 2026-11-25: "drawings are erased on turn change") is kept by N2a: a drawing made here is an
        // intent that waits until the host answers, and a whole table that comes first gets it back on top
        // (OnlinePlayPresenter.Marks.cs, MarksAfterTable).

        private bool BuildFromSetup(OnlineTableSetup setup, out string error)
        {
            error = null;
            if (setup.Colours != null) TabletopComposition.SetSeatColourOrder(setup.Colours);
            host.UseOnlineTableSpec(setup.Table);
            TabletopSessionSelection selection;
            if (setup.Kind == 1)
            {
                GameTemplateId template = new GameTemplateId(setup.TemplateId);
                if (!host.Cartridges.TryGetTemplateSetup(template, out _, out _))
                {
                    error = "this computer does not have the host's game (or another version of it)";
                    return false;
                }

                selection = TabletopSessionSelection.FromGameTemplate(template);
                host.TrapFloorGame.PendingWinMode = setup.WinMode >= 0 ? (TrapFloorWinMode)setup.WinMode : (TrapFloorWinMode?)null;
                host.TrapFloorGame.PendingAnticlockwise = setup.Anticlockwise >= 0 ? setup.Anticlockwise == 1 : (bool?)null;
                host.TrapFloorGame.SetPendingFloorChoice(setup.FloorByPlayers >= 0 ? setup.FloorByPlayers == 1 : (bool?)null); // TILES-1
            }
            else
            {
                selection = TabletopSessionSelection.EmptyCustom;
            }

            host.trapFloorNextFloorIndex = setup.FloorIndex;
            host.trapFloorNextStageIndex = setup.FloorIndex == 0 ? Math.Max(0, setup.StageIndex) : host.trapFloorStageIndex;
            host.trapFloorCarriedAvatars = AvatarsFromSetup(setup.CarriedAvatars); // P8A: the same Avatars in place as the host's deal
            if (!hosting) host.RulesCardPanel.ReloadHouseRules(setup.RuleSetId); // MP-4: the host's house rules
            // FLOOR-TILES-SMOOTH (owner, 2026-11-26): the next floor's tiles glide from where the old ones lay (a joined computer).
            bool slideTiles = !hosting && host.trapFloorTemplate != null && host.trapFloorTemplate.FloorIndex != setup.FloorIndex
                && host.TrapFloorGame.CaptureFloorTilesBeforeDeal();
            try
            {
                bool built = host.SessionService.TryReplaceTable(selection, setup.DealPlayers);
                if (built && slideTiles && host.trapFloorTemplate != null) host.TrapFloorGame.SlideFloorTilesAfterDeal();
                if (!built) error = host.gameTemplatesPanelError ?? "the table could not be set up";
                if (built && !hosting) UseHostsPlayerGame(setup.PlayerGame);
                return built;
            }
            finally
            {
                host.trapFloorNextFloorIndex = 0;
                host.trapFloorNextStageIndex = 0;
                host.trapFloorCarriedAvatars = null;
            }
        }

        private Guid[] DealtAvatarsForSetup()
        {
            ObjectDefinitionId[] dealt = host.trapFloorDealtAvatars;
            if (dealt == null) return new Guid[0];
            Guid[] ids = new Guid[dealt.Length];
            for (int i = 0; i < dealt.Length; i++) ids[i] = dealt[i].Value;
            return ids;
        }

        private static ObjectDefinitionId[] AvatarsFromSetup(Guid[] ids)
        {
            if (ids == null || ids.Length == 0) return null;
            ObjectDefinitionId[] avatars = new ObjectDefinitionId[ids.Length];
            for (int i = 0; i < ids.Length; i++) avatars[i] = new ObjectDefinitionId(ids[i]);
            return avatars;
        }

        // MP-4: a game the host made is shown as that game here too (its name and written rules); its pieces come from
        // the host's table, never laid out a second time.
        private void UseHostsPlayerGame(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            try
            {
                host.PlayerGamesPanel.activePlayerGame = JsonUtility.FromJson<PlayerGameFile>(json);
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Online] The host's game could not be read: {exception.Message}");
            }
        }

        // A joined computer asks the host to deal the next floor or restart the same game.
        private void HostDeal(Member member, byte[] message)
        {
            if (!sharedTable || host.activeSession == null) return;
            // M1a (T5): a joined computer may ask for the next deal only when the floor has ended by the rules (its Start
            // button on the floor-end chip). Free mode's manual End Floor is the host's. Anything else is refused.
            if (host.trapFloorTemplate != null && !host.TrapFloorGame.IsCurrentFloorEnded)
            {
                Debug.Log($"[Online] Refused a deal asked by {member?.Name}: the floor has not ended.");
                if (member != null) SendNotice(member, "The host deals the next floor once this one has ended.");
                return;
            }

            BinaryReader reader = Reader(message);
            reader.ReadByte();
            Guid template = ReadGuid(reader);
            int floor = reader.ReadInt32();
            TabletopSessionSelection current = host.activeSession.Selection;
            if (current.Kind != TabletopSessionKind.GameTemplate || current.GameTemplateId.Value != template) return;
            // P8A (owner, 2026-11-13): the host decides what follows from its own rules state (the next floor or stage of
            // the run with its Avatars and Abilities kept, or a fresh run after GAME WON / GAME OVER); the floor number a
            // joined computer asked for is only logged.
            Debug.Log($"[Online] {member?.Name} asked for the next deal (their floor {floor + 1}); the host deals what its rules say.");
            if (host.trapFloorTemplate != null)
            {
                host.TrapFloorGame.DealAfterFloorEnd();
                return;
            }

            host.TrapFloorGame.PendingWinMode = null;
            host.TrapFloorGame.PendingAnticlockwise = null;
            host.TrapFloorGame.ClearPendingFloorChoice(); // TILES-1
            host.trapFloorNextFloorIndex = Mathf.Max(0, floor);
            try
            {
                host.SessionService.TryReplaceTable(current);
            }
            finally
            {
                host.trapFloorNextFloorIndex = 0;
            }
        }

        private void RequestTable(string reason, WholeTableCause cause)
        {
            if (hosting || session == null) return;
            float now = Time.unscaledTime;
            if (awaitingTable && now - lastTableRequest < TableRequestRepeatSeconds) return;
            census.NoteTableRequested(cause); // N1
            awaitingTable = true;
            lastTableRequest = now;
            Debug.Log($"[Online] Asking the host for the whole table ({reason}).");
            SendSmall(MsgNeedTable);
        }

        // ---------- the check ----------

        private void SendChecks()
        {
            if (host.matchState == null || !AnyClientConnected(null)) return;
            // R4 fix 10: a whole table is about to go out (a change made outside the command door): a check now would
            // name a revision the joined tables cannot have yet, and each would ask for a second table.
            if (dirty) return;
            ulong hash = TableHash();
            BeginOrdered(MsgCheck);
            WriteGuid(host.matchState.Id.Value);
            writer.Write(hash);
            writer.Write(host.matchState.Revision); // R4
            BroadcastPrepared(null);
        }

        private void ClientCheck(byte[] message)
        {
            BinaryReader reader = Reader(message);
            reader.ReadBytes(9);
            Guid match = ReadGuid(reader);
            ulong hash = reader.ReadUInt64();
            long hostRevision = message.Length >= 9 + 16 + 8 + 8 ? reader.ReadInt64() : -1L; // R4
            if (awaitingTable || dirty || applying || Replicated.UnconfirmedCount > 0 || waitingForContent != null || !sharedTable)
            {
                mismatches = 0;
                return;
            }

            // RESYNC-1: a check for another match means the host is on a table (a next floor, a new deal) this computer
            // never got or could not show. It was ignored before, so the guest stayed on the old floor; now it asks again.
            if (host.matchState == null || host.matchState.Id.Value != match)
            {
                if (++mismatches >= 2)
                {
                    mismatches = 0;
                    RequestTable("this computer is on another floor or table than the host", WholeTableCause.FloorMismatch);
                }

                return;
            }

            // R4 (doc 78): with one writer for the rules, the first difference is a real one (the check is in order with
        // the host's commands and nothing made here is unconfirmed): the revision first, then the table and the game's
        // rules state (pending decisions included: GameStateHash).
            mismatches = 0;
            if (!CheckHostRevision(hostRevision, "the host's table check")) return;
            if (TableHash() == hash) return;
            diagHashMismatches++; // NET-DIAG
            RequestTable("this table differed from the host's", WholeTableCause.HashMismatch);
        }

        // AUTH-5 (authority audit, 2026-11-05): the check also covers the game's public state (Trap Floor: whose turn,
        // the phase, who is out, collapsed tiles, keys, floor won or lost), so tables whose turn went apart are
        // noticed and sent again. Nothing private is in it.
        private ulong TableHash()
        {
            long timed = DiagStart(); // R1 (doc 78)
            ulong hash = MatchHash(host.matchState) + (host.GameStateHash() * 41UL);
            DiagEnd(timed, "the table check's hash");
            return hash;
        }

        // The table's state as one number, whatever order its parts were added in on each computer.
        // P8A STAGE-A PHY-3: the same record hash the regression tests compare (Runtime TableStateHash).
        private static ulong MatchHash(MatchState match) => TableStateHash.Of(match);

        // ---------- pieces in a hand ----------

        // R5 (D12), pose message v2: type, the sender's message number (uint), the sender's clock in milliseconds when
        // the poses were read (uint), how many (byte), then per piece: id (16 bytes), the player who moves it (16
        // bytes), position (3 floats), rotation (4 floats), linear velocity (3 floats). The number and the clock are
        // those of the computer that moves the pieces; the host passes them on unchanged. An older build reads another
        // layout: Protocol was raised with it.
        // Review W1: the player is what a receiver matches against the piece's controller, so a pose of the player who
        // moved the piece BEFORE never enters the new controller's stream. From a guest the host does not believe the
        // written player: it writes the player of the connection the pose came on (the pose was checked against it).
        private const int PoseHeadBytes = 10;
        private const int PoseEntryBytes = 72;
        private const int PoseNumbersAt = 32; // in an entry, after the two ids

        // Review R1: a followed piece the host has heard nothing of for this long is taken over by the host.
        private const double SilentControllerSeconds = 3d;

        private void SendPoses()
        {
            LocalPhysicalObjectAuthority physics = host.physicalAuthority;
            if (physics == null) return;
            if (hosting) HostSettleSilentPiece(physics); // review R1
            int count = physics.CopyStreamedPoses(poseIds, poseControllers, posePositions, poseRotations, poseVelocities);
            if (count == 0) return;
            WritePoses(++poseSequence, PoseClockMs(), count, poseIds, poseControllers, posePositions, poseRotations, poseVelocities);
            if (!hosting)
            {
                session.SendToHost(outStream.GetBuffer(), 0, (int)outStream.Length);
                return;
            }

            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (member.IsHost || !member.Connected || member.Connection < 0) continue;
                if (IsWatcher(member)) continue; // SEC-3
                session.SendTo(member.Connection, outStream.GetBuffer(), 0, (int)outStream.Length);
            }
        }

        // The clock a pose is stamped with: the time of the physics step the bodies were last moved in.
        private static uint PoseClockMs() => unchecked((uint)(long)(Time.fixedUnscaledTimeAsDouble * 1000d));

        private void WritePoses(uint sequence, uint clockMs, int count, TabletopObjectId[] ids, PlayerId[] controllers,
            Vector3[] positions, Quaternion[] rotations, Vector3[] velocities)
        {
            BeginMessage(MsgPoses);
            writer.Write(sequence);
            writer.Write(clockMs);
            writer.Write((byte)count);
            for (int i = 0; i < count; i++)
            {
                WriteGuid(ids[i].Value);
                WriteGuid(controllers[i].Value);
                Vector3 p = positions[i];
                Quaternion r = rotations[i];
                Vector3 v = velocities[i];
                writer.Write(p.x);
                writer.Write(p.y);
                writer.Write(p.z);
                writer.Write(r.x);
                writer.Write(r.y);
                writer.Write(r.z);
                writer.Write(r.w);
                writer.Write(v.x);
                writer.Write(v.y);
                writer.Write(v.z);
            }

            Flush();
        }

        // Reads a pose message's head without allocating. False: too short to be one. The count is cut to what the
        // message really holds, so a cut-off message gives the whole poses it has and no more.
        private static bool ReadPoseHead(byte[] data, out uint sequence, out uint clockMs, out int count, out bool cutOff)
        {
            sequence = clockMs = 0u;
            count = 0;
            cutOff = false;
            if (data == null || data.Length < PoseHeadBytes) return false;
            sequence = BitConverter.ToUInt32(data, 1);
            clockMs = BitConverter.ToUInt32(data, 5);
            int said = Math.Min((int)data[9], MaxPoses);
            count = Math.Min(said, (data.Length - PoseHeadBytes) / PoseEntryBytes);
            cutOff = count < said;
            return true;
        }

        private static float PoseFloat(byte[] data, int entry, int index) =>
            BitConverter.ToSingle(data, PoseHeadBytes + (entry * PoseEntryBytes) + PoseNumbersAt + (index * 4));

        private static PlayerId PoseController(byte[] data, int entry) =>
            new PlayerId(new Guid(new ReadOnlySpan<byte>(data, PoseHeadBytes + (entry * PoseEntryBytes) + 16, 16)));

        // Review R1 (host). The simplest rule that always ends: the HOST alone resolves a piece whose player's computer
        // went silent (left, lost its connection, or is stuck): no pose and no accepted state for it for
        // SilentControllerSeconds. A piece in a hand streams twenty poses a second even when held still, and a flying
        // one adds a checkpoint every quarter second, so that silence means nobody is moving it.
        //   1. Still held on the host's table: the hold is ended in the holder's name (the only player the table lets
        //      end a hold; the same door HeldReturnPolicy's put-back uses), as a Dynamic state where the host shows it,
        //      sent to every computer.
        //   2. The host's own player then takes it there with no speed (an ordinary commit of the host, no Undo step).
        //      From then on it is the host's piece: it falls under the host's physics, the host streams it, and the
        //      host's usual settle commits its rest. Every other computer follows the host's poses and eases onto
        //      that rest; the follow of the silent player ends when the host's state arrives.
        // A guest never starts simulating another player's piece by itself: it would be a second physics owner, and
        // the host's rest comes within a few seconds anyway. (When the room is gone and play goes on offline, every
        // piece is this computer's: PhysicalLooseObject.Tick applies it as its own.) One piece per call.
        private void HostSettleSilentPiece(LocalPhysicalObjectAuthority physics)
        {
            MatchState match = host.matchState;
            if (match == null || !sharedTable || applying || Replicated.InsideCommand) return;
            if (!physics.TryFindSilentRemote(SilentControllerSeconds, out TabletopObjectId id, out PlayerId controller)) return;
            if (controller.IsEmpty || !match.ContainsObject(id)) return;
            TabletopObjectState piece = match.GetObject(id);
            PhysicalObjectState state = piece.PhysicalState;
            if (state == null || !piece.ContainerId.IsEmpty) return;
            if (state.Mode == PhysicalObjectMode.Held && state.ControllingPlayerId == controller)
            {
                CommitPhysicalObjectCommand letGo = new CommitPhysicalObjectCommand(
                    new CommandContext(CommandId.New(), match.Id, controller, match.Revision),
                    id,
                    new PhysicalObjectState(state.Position, state.Rotation, default, default, PhysicalObjectMode.Dynamic, controller),
                    piece.PhysicalRevision);
                if (Replicated.Replay(letGo) != ReplayOutcome.Accepted)
                {
                    NoteSilentPiece(id, "its hold could not be ended here (" + Replicated.LastReplayRefusal + ")");
                    return;
                }

                byte[] payload = TableWire.Write(letGo, false);
                BeginHostCommand(false); // R4 wire: a host command carries the revision field (-1: the take-over follows at once)
                writer.Write(payload);
                BroadcastPrepared(null);
            }

            bool taken = physics.TakeOverSilentRemote(id);
            NoteSilentPiece(id, taken
                ? "the host took it where it was shown; it falls and rests under the host's physics"
                : "the host's table refused the host's take-over; tried again while it stays silent");
        }

        private float silentPieceLogAt = -1f;

        private void NoteSilentPiece(TabletopObjectId id, string what)
        {
            if (Time.unscaledTime < silentPieceLogAt) return;
            silentPieceLogAt = Time.unscaledTime + 2f;
            Debug.Log($"[Authority] R5: nothing came for a moving piece ({id.Value.ToString("N").Substring(24)}) for "
                + $"{SilentControllerSeconds:0} s, its player's computer is gone or stuck: {what}.");
        }

        private static TabletopObjectId PoseId(byte[] data, int entry) =>
            new TabletopObjectId(new Guid(new ReadOnlySpan<byte>(data, PoseHeadBytes + (entry * PoseEntryBytes), 16)));

        private void RefuseFromWatcher(Member member, byte type)
        {
            refusedFromWatchers++;
            if (refusedFromWatchers <= 5 || refusedFromWatchers % 50 == 0)
                Debug.Log($"[Online] Refused message {type} from {member?.Name}: it has no seat ({refusedFromWatchers} refused).");
        }

        private int refusedFromWatchers;

        private void ApplyPoses(byte[] message)
        {
            LocalPhysicalObjectAuthority physics = host.physicalAuthority;
            if (physics == null || !sharedTable || applying) return;
            DiagPoses(Time.unscaledTime); // NET-DIAG
            if (!ReadPoseHead(message, out uint sequence, out uint clockMs, out int count, out _)) return;
            for (int i = 0; i < count; i++)
            {
                Vector3 position = new Vector3(PoseFloat(message, i, 0), PoseFloat(message, i, 1), PoseFloat(message, i, 2));
                Quaternion rotation = new Quaternion(PoseFloat(message, i, 3), PoseFloat(message, i, 4), PoseFloat(message, i, 5), PoseFloat(message, i, 6));
                Vector3 velocity = new Vector3(PoseFloat(message, i, 7), PoseFloat(message, i, 8), PoseFloat(message, i, 9));
                physics.FollowRemote(PoseId(message, i), PoseController(message, i), sequence, clockMs, position, rotation, velocity);
            }
        }

        // P8A STAGE-A PHY-6 (owner, 2026-11-13: "MsgPoses relays are not validated against the actual controlling
        // peer"): the host checks every streamed pose against its own table before using it or passing it on. The
        // sender is the connection's member (its seat), never anything in the message. A pose is kept only for a loose
        // piece the host's table has held by that very player (PoseRelayPolicy); the rest are dropped, counted and
        // logged at most every few seconds. Only the kept poses are sent on to the other guests.
        private readonly TabletopObjectId[] relayIds = new TabletopObjectId[MaxPoses];
        private readonly Vector3[] relayPositions = new Vector3[MaxPoses];
        private readonly Quaternion[] relayRotations = new Quaternion[MaxPoses];
        private readonly Vector3[] relayVelocities = new Vector3[MaxPoses]; // R5: pose message v2
        private readonly PlayerId[] relayControllers = new PlayerId[MaxPoses]; // review W1

        private bool RestsUnder(TabletopObjectId id, PlayerId player)
        {
            PhysicalObjectState state = host.matchState.GetObject(id).PhysicalState; // NotHeld: the piece is on this table
            return state != null && state.ControllingPlayerId == player
                && (state.Mode == PhysicalObjectMode.Sleeping || state.Mode == PhysicalObjectMode.SleepingUnresolved);
        }
        private int refusedPoses;
        private int refusedPosesLogged;
        private float refusedPosesLogAt = -1f;
        private PoseRelayVerdict lastPoseRefusal;
        private string lastPoseRefusedFrom = string.Empty;

        private void HostRelayPoses(Member member, byte[] data)
        {
            LocalPhysicalObjectAuthority physics = host.physicalAuthority;
            if (physics == null || !sharedTable || applying || host.matchState == null) return;
            DiagPoses(Time.unscaledTime); // NET-DIAG
            PlayerId sender = member == null || member.Player == Guid.Empty ? PlayerId.Empty : new PlayerId(member.Player);
            int kept = 0;
            if (!ReadPoseHead(data, out uint sequence, out uint clockMs, out int count, out bool cutOff))
            {
                NotePoseRefused(member, PoseRelayVerdict.InvalidPose);
                return;
            }

            for (int i = 0; i < count; i++)
            {
                TabletopObjectId id = PoseId(data, i);
                float px = PoseFloat(data, i, 0), py = PoseFloat(data, i, 1), pz = PoseFloat(data, i, 2);
                float rx = PoseFloat(data, i, 3), ry = PoseFloat(data, i, 4), rz = PoseFloat(data, i, 5), rw = PoseFloat(data, i, 6);
                float vx = PoseFloat(data, i, 7), vy = PoseFloat(data, i, 8), vz = PoseFloat(data, i, 9);
                PoseRelayVerdict verdict = PoseRelayPolicy.CheckStream(host.matchState, sender, id, px, py, pz, rx, ry, rz, rw, vx, vy, vz);
                if (verdict != PoseRelayVerdict.Allowed)
                {
                    // Review W5b: the last poses of a throw arrive after its rest was accepted. Expected, not a
                    // warning: the piece is at rest on the host's table under this very player. Dropped silently.
                    if (verdict != PoseRelayVerdict.NotHeld || !RestsUnder(id, sender)) NotePoseRefused(member, verdict);
                    continue;
                }

                relayIds[kept] = id;
                relayPositions[kept] = new Vector3(px, py, pz);
                relayRotations[kept] = new Quaternion(rx, ry, rz, rw);
                relayVelocities[kept] = new Vector3(vx, vy, vz);
                kept++;
            }

            if (cutOff) NotePoseRefused(member, PoseRelayVerdict.InvalidPose); // a cut-off message: what was read and checked is kept
            if (kept == 0) return;
            for (int i = 0; i < kept; i++)
            {
                relayControllers[i] = sender; // review W1: the connection's player, never what the message said
                physics.FollowRemote(relayIds[i], sender, sequence, clockMs, relayPositions[i], relayRotations[i], relayVelocities[i]);
            }

            // Passed on with the sender's own number and clock: the other computers order and time the poses by them.
            WritePoses(sequence, clockMs, kept, relayIds, relayControllers, relayPositions, relayRotations, relayVelocities);
            for (int i = 0; i < members.Count; i++)
            {
                Member other = members[i];
                if (other == member || other.IsHost || !other.Connected || other.Connection < 0) continue;
                if (IsWatcher(other)) continue; // SEC-3
                session.SendTo(other.Connection, outStream.GetBuffer(), 0, (int)outStream.Length);
            }
        }

        private void NotePoseRefused(Member member, PoseRelayVerdict verdict)
        {
            refusedPoses++;
            lastPoseRefusal = verdict;
            lastPoseRefusedFrom = member?.Name ?? "?";
            if (Time.unscaledTime < refusedPosesLogAt) return;
            refusedPosesLogAt = Time.unscaledTime + 5f;
            Debug.Log($"[Authority] PHY-6: dropped {refusedPoses - refusedPosesLogged} streamed pose(s) since the last note "
                + $"({refusedPoses} in all); latest from {lastPoseRefusedFrom}: {lastPoseRefusal}. Only the player who holds a "
                + "piece on the host's table may move it.");
            refusedPosesLogged = refusedPoses;
        }

        // ---------- reading the table's messages ----------

        private void HostReadTable(Member member, byte type, byte[] data)
        {
            // M1a (owner, 2026-11-05: "the authoritative peer must validate… accepted actions"): a computer without a game
            // seat changes nothing at the table: no commands, table pushes, piece positions, live moves or deals.
            if (IsWatcher(member) && type != MsgNeedTable)
            {
                RefuseFromWatcher(member, type);
                return;
            }

            switch (type)
            {
                case MsgCommand:
                case MsgCommands: // DRAWFIX: several commands made as one step
                case MsgTable:
                case MsgEndTurn: // AUTH-ET: in order with the sender's commands
                case MsgBoardGrid: // P-2a: in order with the sender's commands
                case MsgMarks: // N2a: in order with the sender's commands
                    ReceiveOrdered(member.FromClient, data, member);
                    break;
                case MsgNeedTable:
                    if (sharedTable) SendTable(member, WholeTableCause.ResyncRequest);
                    break;
                case MsgPoses:
                    HostRelayPoses(member, data); // PHY-6: only the poses this connection's player may stream
                    break;
                case MsgDeal:
                    HostDeal(member, data);
                    break;
                case MsgRuleBallot: // audit C-6
                    HostRoomRuleBallot(member, data);
                    break;
                case MsgOffer: // audit C-4: a guest's own cards, for the host to accept or refuse
                    HostOffer(member, data);
                    break;
                case MsgLive:
                    HostLive(member, data); // SYNC-1
                    break;
            }
        }

        private void ClientReadTable(byte type, byte[] data)
        {
            switch (type)
            {
                case MsgCommand:
                case MsgTable:
                case MsgCheck:
                case MsgPiece: // P8A: in order with the host's commands
                case MsgLevel: // ASSIST-ORDER: in order with the host's commands
                case MsgBoardGrid: // P-2a
                case MsgRuleSet: // audit C-6
                case MsgMarks: // N2a
                case MsgTurnOutcome: // N3b
                case MsgRefused: // R4
                    ReceiveOrdered(clientInbox, data, null);
                    break;
                case MsgRuleVote: // audit C-6
                    ClientRoomRuleVote(data);
                    break;
                case MsgPoses:
                    ApplyPoses(data);
                    break;
                case MsgLive:
                    ApplyLive(data); // SYNC-1
                    break;
            }
        }

        // Messages numbered by their sender are used in that order; one that comes early waits for the ones before it.
        private void ReceiveOrdered(Inbox box, byte[] data, Member from)
        {
            if (data.Length < 9) return;
            long seq = BitConverter.ToInt64(data, 1);
            if (seq < box.Expected) return; // already used
            if (seq > box.Expected)
            {
                box.Early[seq] = data;
                if (box.GapSince < 0f) box.GapSince = Time.unscaledTime;
                return;
            }

            UseOrdered(data, from);
            box.Expected++;
            while (box.Early.Count > 0 && box.Early.TryGetValue(box.Expected, out byte[] next))
            {
                box.Early.Remove(box.Expected);
                UseOrdered(next, from);
                box.Expected++;
            }

            if (box.Early.Count == 0) box.GapSince = -1f;
        }

        // A message that never came: carry on from the next one (the whole table follows).
        private void SkipGap(Inbox box, Member from)
        {
            diagGapSkips++; // NET-DIAG
            box.GapSince = -1f;
            if (box.Early.Count == 0) return;
            long first = long.MaxValue;
            foreach (long seq in box.Early.Keys)
            {
                first = seq;
                break;
            }

            box.Expected = first;
            while (box.Early.Count > 0 && box.Early.TryGetValue(box.Expected, out byte[] next))
            {
                box.Early.Remove(box.Expected);
                UseOrdered(next, from);
                box.Expected++;
            }
        }

        private void UseOrdered(byte[] data, Member from)
        {
            try
            {
                switch (data[0])
                {
                    case MsgCommand:
                        if (from != null)
                        {
                            long diagStart = System.Diagnostics.Stopwatch.GetTimestamp(); // M0 NET-DIAG: host stage of a confirm
                            HostCommand(from, data);
                            DiagHostCommand(diagStart);
                        }
                        else ClientCommand(data);
                        break;
                    case MsgCommands:
                        if (from != null) HostCommands(from, data); // DRAWFIX: only a joined computer sends these
                        break;
                    case MsgTable:
                        if (from != null) HostPush(from, data);
                        else ClientTable(data);
                        break;
                    case MsgCheck:
                        if (from == null) ClientCheck(data);
                        break;
                    case MsgEndTurn:
                        break; // R4: no longer used (End Turn is a command of the table's stream)
                    case MsgPiece:
                        if (from == null) ClientPiece(data); // P8A
                        break;
                    case MsgLevel:
                        if (from == null && data.Length >= 10) UseRoomAssist(data[9]); // ASSIST-ORDER: only the host's counts
                        break;
                    case MsgBoardGrid:
                        if (from != null) HostBoardGrid(from, data); // P-2a: a request, checked by the host
                        else ClientBoardGrid(data);
                        break;
                    case MsgRuleSet:
                        if (from == null) ClientRoomRules(data); // audit C-6: only the host's counts
                        break;
                    case MsgMarks:
                        if (from != null) HostMarks(from, data); // N2a: an intent, checked by the host
                        else ClientMarks(data);
                        break;
                    case MsgTurnOutcome:
                        if (from == null) ClientTurnOutcome(data); // N3b: only the host's counts
                        break;
                    case MsgRefused:
                        if (from == null) ClientRefused(data); // R4: only the host's counts
                        break;
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Online] A change could not be used here: {exception.Message}");
                if (from != null) SendTable(from, WholeTableCause.ReadFailed);
                else RequestTable("a change could not be used", WholeTableCause.ReadFailed);
            }
        }

        // ---------- numbered sending ----------

        private void BeginOrdered(byte type)
        {
            BeginMessage(type);
            writer.Write(0L); // its number, written per computer
        }

        // ASSIST-ORDER: the host's new Assist level, numbered with its commands for every joined computer.
        private void BroadcastLevelInOrder()
        {
            BeginOrdered(MsgLevel);
            writer.Write((byte)ConsoleCards.Presentation.UI.PlayAssist.Level);
            BroadcastPrepared(null);
        }

        private void SendOrderedToHost(byte type, byte[] payload)
        {
            if (commandGroup.Count > 0) SendCommandGroup(); // DRAWFIX: what was made before this goes before it
            BeginOrdered(type);
            writer.Write(payload);
            Flush();
            WriteSeq(outStream.GetBuffer(), ++clientSeq);
            session.SendToHost(outStream.GetBuffer(), 0, (int)outStream.Length);
        }

        private void SendPrepared(Member member)
        {
            Flush();
            if (!member.Connected || member.Connection < 0) return;
            WriteSeq(outStream.GetBuffer(), ++member.SentSeq);
            session.SendTo(member.Connection, outStream.GetBuffer(), 0, (int)outStream.Length);
        }

        private void BroadcastPrepared(Member except)
        {
            Flush();
            byte[] buffer = outStream.GetBuffer();
            int length = (int)outStream.Length;
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (member == except || member.IsHost || !member.Connected || member.Connection < 0) continue;
                if (IsWatcher(member)) continue; // SEC-3: no table, commands, checks or deals for a computer that watches
                WriteSeq(buffer, ++member.SentSeq);
                session.SendTo(member.Connection, buffer, 0, length);
            }
        }

        private bool AnyClientConnected(Member except)
        {
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (member != except && !member.IsHost && member.Connected && member.Connection >= 0) return true;
            }

            return false;
        }

        private static void WriteSeq(byte[] buffer, long seq)
        {
            for (int i = 0; i < 8; i++) buffer[1 + i] = (byte)(seq >> (8 * i));
        }
    }
}
