using System;
using System.Collections.Generic;
using ConsoleCards.Application.Authority;
using ConsoleCards.Core.Identifiers;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// N1 (spec §9, owner approval 2026-12-12): each player's link, for a player-facing ping and for diagnostics.
    /// <list type="bullet">
    /// <item>Application round trip: a guest's "still here" (every 2 s) carries a 16-bit number; the host echoes it at
    /// once (<see cref="MsgAliveEcho"/>). The guest times the echo, so the figure includes the time each message waited
    /// in an inbox. The guest reports its latest figure and jitter back in its next "still here".</item>
    /// <item>Transport round trip: Fusion's <c>GetPlayerRtt</c>, sampled once a second.</item>
    /// <item>The host sends every guest the room's figures once every 2 s (<see cref="MsgLinks"/>, public: seat, state,
    /// round trips, quality); a guest's own link to the host is measured on the guest itself.</item>
    /// <item>Host only: <see cref="RoomCloudWatch"/> reports a room that stopped being valid in the cloud (an UNVERIFIED
    /// signal, doc 37 H-E1). It is reported, never acted on.</item>
    /// </list>
    /// Always on (the ping is a player feature); the [NetDiag] link line is written only with netdiag.txt. Messages are
    /// unordered and small; older builds ignore them. No room code, name or card is sent or logged.
    /// </summary>
    internal sealed partial class OnlinePlayPresenter : INetworkLinkStatusSource
    {
        private const byte MsgAliveEcho = 31; // host → guest, unordered: [ushort number]
        private const byte MsgLinks = 32;     // host → guests, unordered: [byte count] then per seat (see WriteLink)
        private const float LinkSampleSeconds = 1f;
        private const float LinkShareSeconds = 2f;

        private sealed class LinkFigures
        {
            public int TransportMs = -1;
            public bool Relayed;
            public float TransportAt = -1f;
            public int ReportedAppMs = -1;
            public int ReportedJitterMs = -1;
            public float ReportedAt = -1f;
        }

        private readonly Dictionary<Member, LinkFigures> memberLinks = new Dictionary<Member, LinkFigures>(8); // host
        private readonly Dictionary<Guid, NetworkLinkStatus> sharedLinks = new Dictionary<Guid, NetworkLinkStatus>(8); // guest
        private readonly AliveEchoTracker aliveEchoes = new AliveEchoTracker();
        private readonly RoundTripWindow appRoundTrips = new RoundTripWindow();
        private readonly LinkFigures ownLink = new LinkFigures(); // guest: its own link to the host
        private readonly RoomCloudWatch roomCloud = new RoomCloudWatch();
        private float ownEchoAt = -1f;
        private float sharedLinksAt = -1f;
        private float nextLinkSampleAt;
        private float nextLinkShareAt;
        private float nextLinkLogAt;
        private bool linksInRoom;
        private int linkVersion;

        int INetworkLinkStatusSource.Version => linkVersion;

        /// <summary>N1: the link figures for any view (ping chip, roster row).</summary>
        internal INetworkLinkStatusSource Links => this;

        // ---------- every frame (cheap: timers) ----------

        private void TickLinks(float now)
        {
            if (session == null || !InRoom)
            {
                if (linksInRoom) ForgetLinks();
                return;
            }

            linksInRoom = true;
            if (now >= nextLinkSampleAt)
            {
                nextLinkSampleAt = now + LinkSampleSeconds;
                SampleLinks(now);
            }

            if (hosting && now >= nextLinkShareAt)
            {
                nextLinkShareAt = now + LinkShareSeconds;
                ShareLinks(now);
            }

            if (NetDiagnosticsSwitch.Enabled && now >= nextLinkLogAt)
            {
                nextLinkLogAt = now + NetDiagnosticsSwitch.LogSeconds;
                LogLinks(now);
            }
        }

        private void ForgetLinks()
        {
            linksInRoom = false;
            memberLinks.Clear();
            sharedLinks.Clear();
            aliveEchoes.Reset();
            appRoundTrips.Clear();
            ownLink.TransportMs = -1;
            ownLink.TransportAt = -1f;
            ownEchoAt = -1f;
            sharedLinksAt = -1f;
            roomCloud.Reset();
            linkVersion++;
        }

        private void SampleLinks(float now)
        {
            if (hosting)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    Member member = members[i];
                    if (member.IsHost || !member.Connected || member.Connection < 0) continue;
                    if (!session.TryGetRoundTrip(member.Connection, out float seconds, out bool relayed)) continue;
                    LinkFigures figures = FiguresOf(member);
                    figures.TransportMs = Mathf.RoundToInt(seconds * 1000f);
                    figures.Relayed = relayed;
                    figures.TransportAt = now;
                }

                if (roomCloud.Sample(true, session.HostSessionValid, now))
                {
                    if (roomCloud.IsOffline)
                        Debug.LogWarning("[Online] This room's session is no longer valid in the cloud while this computer still hosts it. "
                            + "New players and reconnecting guests may not find it (unverified signal, doc 37 H-E1; nothing is changed).");
                    else Debug.Log("[Online] This room's session is valid in the cloud again.");
                }
            }
            else if (session.TryGetRoundTrip(-1, out float seconds, out bool relayed))
            {
                ownLink.TransportMs = Mathf.RoundToInt(seconds * 1000f);
                ownLink.Relayed = relayed;
                ownLink.TransportAt = now;
            }

            linkVersion++;
        }

        private LinkFigures FiguresOf(Member member)
        {
            if (!memberLinks.TryGetValue(member, out LinkFigures figures))
            {
                figures = new LinkFigures();
                memberLinks[member] = figures;
            }

            return figures;
        }

        // ---------- "still here" and its echo ----------

        /// <summary>A guest's "still here": its number (to echo), then its latest application round trip and jitter.</summary>
        private void WriteAlivePayload()
        {
            writer.Write(aliveEchoes.NextSent(Time.unscaledTimeAsDouble));
            writer.Write(NetworkLinkWire.ToWire(appRoundTrips.Latest));
            writer.Write(NetworkLinkWire.ToWire(appRoundTrips.Jitter()));
        }

        /// <summary>The host: a guest's "still here" (no payload from older builds): echo its number, keep its figures.</summary>
        private void HostAlive(Member member, byte[] data)
        {
            if (data.Length < 7) return;
            ushort number = BitConverter.ToUInt16(data, 1);
            LinkFigures figures = FiguresOf(member);
            figures.ReportedAppMs = NetworkLinkWire.FromWire(BitConverter.ToUInt16(data, 3));
            figures.ReportedJitterMs = NetworkLinkWire.FromWire(BitConverter.ToUInt16(data, 5));
            figures.ReportedAt = Time.unscaledTime;
            BeginMessage(MsgAliveEcho);
            writer.Write(number);
            SendTo(member);
        }

        /// <summary>A guest: the host's echo; the round trip counts only when it answers the newest number sent.</summary>
        private void ReadAliveEcho(byte[] data)
        {
            if (hosting || data.Length < 3) return;
            float now = Time.unscaledTime;
            int milliseconds = aliveEchoes.Answered(BitConverter.ToUInt16(data, 1), Time.unscaledTimeAsDouble);
            if (milliseconds < 0) return; // stale or unknown: dropped
            appRoundTrips.Add(milliseconds);
            ownEchoAt = now;
            linkVersion++;
        }

        // ---------- the host shares the room's figures ----------

        private void ShareLinks(float now)
        {
            int guests = 0;
            int seats = 0;
            for (int i = 0; i < members.Count; i++)
            {
                seats++; // LOBBY-PING: every member, seated or not (one before a deal has no seat yet)
                if (!members[i].IsHost && members[i].Connected && members[i].Connection >= 0) guests++;
            }

            if (guests == 0 || seats == 0) return;
            BeginMessage(MsgLinks);
            writer.Write((byte)Math.Min(seats, byte.MaxValue));
            int written = 0;
            for (int i = 0; i < members.Count && written < byte.MaxValue; i++)
            {
                Member member = members[i];
                WriteLink(LinkIdOf(member), HostStatusOf(member, now));
                written++;
            }

            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (!member.IsHost && member.Connected && member.Connection >= 0) SendTo(member);
            }
        }

        private void WriteLink(Guid player, NetworkLinkStatus status) => NetworkLinkWire.Write(writer, player, status);

        // LOBBY-PING (owner, 2026-12-22: "when someone joins the lobby, no ping is shown"): a member's link goes by its
        // seat, and before a game is dealt (no seat yet) by its public id from the roster. Never the secret key.
        private static Guid LinkIdOf(Member member)
        {
            if (member.Player != Guid.Empty) return member.Player;
            if (member.KeyIsPublic) return member.Key;
            if (member.LinkKey != member.Key)
            {
                member.LinkKey = member.Key;
                member.LinkPublicId = PublicIdOf(member.Key);
            }

            return member.LinkPublicId;
        }

        private static PlayerId LinkPlayerOf(Member member)
        {
            Guid id = LinkIdOf(member);
            return id == Guid.Empty ? default : new PlayerId(id);
        }

        /// <summary>A guest: the room's figures from the host (read without allocating).</summary>
        private void ReadLinks(byte[] data)
        {
            if (hosting || data.Length < 2) return;
            int count = data[1];
            for (int i = 0, at = 2; i < count; i++, at += NetworkLinkWire.EntryBytes)
            {
                if (!NetworkLinkWire.TryRead(data, at, out Guid player, out NetworkLinkStatus status)) break;
                sharedLinks[player] = status;
            }

            sharedLinksAt = Time.unscaledTime;
            linkVersion++;
        }

        // ---------- the read side ----------

        bool INetworkLinkStatusSource.TryGetLink(PlayerId player, out NetworkLinkStatus status)
        {
            status = NetworkLinkStatus.None;
            if (session == null || !InRoom || player.IsEmpty) return false;
            float now = Time.unscaledTime;
            if (hosting)
            {
                for (int i = 0; i < members.Count; i++)
                {
                    if (LinkIdOf(members[i]) != player.Value) continue; // LOBBY-PING
                    status = HostStatusOf(members[i], now);
                    return true;
                }

                return false;
            }

            if (!sharedLinks.TryGetValue(player.Value, out status)) return false;
            if (sharedLinksAt >= 0f && now - sharedLinksAt > NetworkLinkPolicy.StaleSeconds)
            {
                status.IsStale = true; // the host's figures stopped coming
                if (status.State != NetworkLinkState.Host) status.Quality = NetworkLinkQuality.Poor;
            }

            return true;
        }

        bool INetworkLinkStatusSource.TryGetLocalLink(out NetworkLinkStatus status)
        {
            status = NetworkLinkStatus.None;
            if (session == null || !InRoom) return false;
            float now = Time.unscaledTime;
            if (hosting)
            {
                status.State = roomCloud.IsOffline ? NetworkLinkState.RoomOffline : NetworkLinkState.Host;
                return true;
            }

            status.TransportRttMs = ownLink.TransportMs;
            status.Relayed = ownLink.Relayed;
            status.AppRttMs = appRoundTrips.Latest;
            status.JitterMs = appRoundTrips.Jitter();
            float newest = Mathf.Max(ownEchoAt, ownLink.TransportAt);
            status.MeasurementAgeSeconds = newest < 0f ? -1f : now - newest;
            status.IsStale = ownEchoAt >= 0f && now - ownEchoAt > NetworkLinkPolicy.StaleSeconds;
            status.State = GuestState();
            status.Quality = NetworkLinkPolicy.Classify(status.DisplayRttMs, status.JitterMs, status.IsStale);
            return true;
        }

        private NetworkLinkState GuestState()
        {
            switch (link.Phase)
            {
                case TableLinkPhase.Reconnecting: return NetworkLinkState.Reconnecting;
                case TableLinkPhase.Resyncing: return NetworkLinkState.Resyncing;
                case TableLinkPhase.Ended: return NetworkLinkState.Ended;
                default:
                    return session.State == MultiplayerSessionState.Reconnecting ? NetworkLinkState.Reconnecting : NetworkLinkState.Connected;
            }
        }

        private NetworkLinkStatus HostStatusOf(Member member, float now)
        {
            NetworkLinkStatus status = NetworkLinkStatus.None;
            if (member.IsHost)
            {
                status.State = roomCloud.IsOffline ? NetworkLinkState.RoomOffline : NetworkLinkState.Host;
                return status;
            }

            if (!member.Connected || member.Connection < 0)
            {
                status.State = NetworkLinkState.Disconnected;
                return status;
            }

            memberLinks.TryGetValue(member, out LinkFigures figures);
            float heardAge = member.LastHeardAt >= 0f ? now - member.LastHeardAt : 0f;
            status.State = NetworkLinkPolicy.ConnectedState(heardAge);
            if (figures != null)
            {
                status.TransportRttMs = figures.TransportMs;
                status.Relayed = figures.Relayed;
                bool reportFresh = figures.ReportedAt >= 0f && now - figures.ReportedAt <= NetworkLinkPolicy.StaleSeconds;
                status.AppRttMs = reportFresh ? figures.ReportedAppMs : -1;
                status.JitterMs = reportFresh ? figures.ReportedJitterMs : -1;
                float newest = Mathf.Max(figures.ReportedAt, figures.TransportAt);
                status.MeasurementAgeSeconds = newest < 0f ? -1f : now - newest;
            }

            status.IsStale = status.State == NetworkLinkState.Unresponsive
                || (status.MeasurementAgeSeconds >= 0f && status.MeasurementAgeSeconds > NetworkLinkPolicy.StaleSeconds);
            status.Quality = NetworkLinkPolicy.Classify(status.DisplayRttMs, status.JitterMs, status.IsStale);
            return status;
        }

        // ---------- diagnostics (netdiag.txt only) ----------

        private void LogLinks(float now)
        {
            diagLine.Clear();
            diagLine.Append("[NetDiag] links (").Append(hosting ? "host" : "guest").Append("): ");
            if (hosting)
            {
                diagLine.Append("room ").Append(roomCloud.IsOffline ? "OFFLINE (unverified signal)" : "valid");
                for (int i = 0; i < members.Count; i++)
                {
                    Member member = members[i];
                    if (member.IsHost) continue;
                    NetworkLinkStatus status = HostStatusOf(member, now);
                    diagLine.Append("; connection ").Append(member.Connection).Append(' ');
                    AppendLink(status);
                }
            }
            else
            {
                ((INetworkLinkStatusSource)this).TryGetLocalLink(out NetworkLinkStatus own);
                diagLine.Append("to host ");
                AppendLink(own);
            }

            Debug.Log(diagLine.ToString());
        }

        private void AppendLink(NetworkLinkStatus status)
        {
            diagLine.Append(status.State).Append(' ').Append(status.Quality)
                .Append(", app ").Append(status.AppRttMs).Append(" ms, transport ").Append(status.TransportRttMs)
                .Append(" ms, jitter ").Append(status.JitterMs).Append(" ms")
                .Append(status.Relayed ? ", relayed" : ", direct")
                .Append(status.IsStale ? ", STALE" : string.Empty);
        }
    }
}
