using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using ConsoleCards.Application.Authority;
using ConsoleCards.Core.Identifiers;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// N2a, what goes over the wire for one drawings change. Plain data, written with <see cref="TableWire"/>.
    /// Joined computer to host: an intent (<see cref="Outcome"/> 0). Host to joined computers: the change in the host's
    /// order (Accepted, with what was added and taken away), or to the sender alone, the host's answer (Rejected with
    /// the reason, or the stored answer to a duplicate, with nothing to apply).
    /// </summary>
    internal sealed class TableMarksMessage
    {
        public Guid IntentId;
        public int Epoch;
        public long ClientSeq;
        public long HostSeq;
        public byte Outcome; // 0: an intent; else IntentOutcome
        public string Reason;
        public Guid MatchId; // the table it was made on (a change made on an older table is refused)
        public Guid Actor;
        public string Description; // for the host's Undo list ("drew a line")
        public TableMark[] Added;
        public Guid[] Removed;
    }

    /// <summary>
    /// N2a (owner approval 2026-12-14; spec §10 M1 and M9): the table's drawings (pen, highlighter, shapes, hex grid,
    /// labels, eraser, Clear all, zones and toys: everything that goes through <c>RecordTableMarkStep</c>) are shared
    /// as changes, not as the whole table. Before, a joined computer's line made it push its whole table; the host
    /// rebuilt from it (its Undo history started again) and sent the whole table to everyone, whose open panels (a
    /// purchase) closed.
    /// <list type="bullet">
    /// <item>The drawing shows at once where it was made. A joined computer sends it to the host as an intent (N3a:
    /// <see cref="IntentGate"/>, <see cref="PendingIntents{T}"/>) in order with its other messages.</item>
    /// <item>The host checks it, puts it on its table, records it as one Undo step in the host's history (Undo stays
    /// host-only online: UNDO-HOST), and sends the change to every joined computer in its own order (the sender's copy
    /// confirms it). A refused change: the sender takes away what it added and asks for the host's table.</item>
    /// <item>A change is drawings added (each with its id) and ids taken away, applied so that nothing is ever added
    /// twice (<see cref="KeyedSetDelta"/>). A toy changed by another player first (the drawing it replaces is gone, or
    /// a piece already has another look) is refused, never doubled.</item>
    /// <item>A whole table (join, rejoin, recovery) carries the drawings as before and is what this computer shows; its
    /// unanswered changes are not shown again on top of it (they could bring back a drawing erased since) but sent again
    /// with their original id and number, and the host's answer decides.</item>
    /// </list>
    /// Offline nothing here runs. Event-time only (a change at a time), so it may allocate.
    /// </summary>
    internal sealed partial class OnlinePlayPresenter
    {
        private const byte MsgMarks = 33; // N2a: both ways, in order (guest → host: an intent; host → guest: a change or an answer)
        private const int MaximumMarkText = 2048;
        private const int MaximumMarkDescription = 60;

        private sealed class MarksChange
        {
            public TableMark[] Added;
            public Guid[] Removed;
            public string Description;
            public Guid MatchId;
            public bool Shown; // shown on this computer's table (false once a whole table replaced it)
        }

        private static readonly Func<TableMark, Guid> MarkIdOf = mark => mark.Id;

        private readonly IntentGate markGate = new IntentGate();
        private readonly PendingIntents<MarksChange> pendingMarks = new PendingIntents<MarksChange>(NewMarksEpoch());
        private readonly List<TableMark> marksBefore = new List<TableMark>();
        private readonly List<TableMark> marksAfter = new List<TableMark>();
        private readonly List<TableMark> marksAdded = new List<TableMark>();
        private readonly List<Guid> marksRemoved = new List<Guid>();
        private TableMarkSet syncedMarks = TableMarkSet.Empty; // the drawings the room has been told of (and ours pending)
        private bool applyingMarks;

        private static int NewMarksEpoch() => Guid.NewGuid().GetHashCode();

        // ---------- a change made here ----------

        /// <summary>
        /// A drawings change was made on this computer (RecordTableMarkStep). Online it goes to the others: from the host
        /// in its order, from a joined computer to the host. Offline, or while a table is being shown, nothing.
        /// </summary>
        internal void TableMarksChanged(string description)
        {
            if (!sharedTable || applying || applyingMarks || session == null || !host.IsInitialized || host.matchState == null) return;
            TableMarkSet now = host.TableMarks;
            if (!DiffMarks(syncedMarks, now)) return;
            TableMark[] added = marksAdded.ToArray();
            Guid[] removed = marksRemoved.ToArray();
            syncedMarks = now;
            if (hosting)
            {
                BroadcastMarks(new TableMarksMessage
                {
                    IntentId = Guid.NewGuid(),
                    HostSeq = markGate.NextHostSeq(),
                    Outcome = (byte)IntentOutcome.Accepted,
                    MatchId = host.matchState.Id.Value,
                    Actor = host.localPlayerId.Value,
                    Added = added,
                    Removed = removed,
                });
                return;
            }

            MarksChange change = new MarksChange
            {
                Added = added,
                Removed = removed,
                Description = CleanDescription(description),
                MatchId = host.matchState.Id.Value,
                Shown = true,
            };
            SendMarksIntent(pendingMarks.Add(change), change);
        }

        private void SendMarksIntent(IntentHeader header, MarksChange change)
        {
            TableMarksMessage intent = new TableMarksMessage
            {
                IntentId = header.IntentId,
                Epoch = header.Epoch,
                ClientSeq = header.ClientSeq,
                MatchId = change.MatchId,
                Actor = myPlayer,
                Description = change.Description,
                Added = change.Added,
                Removed = change.Removed,
            };
            SendOrderedToHost(MsgMarks, TableWire.Write(intent, true));
        }

        // ---------- the host ----------

        // A joined computer's drawings change: admitted once, checked, put on the host's table, recorded for Undo, sent
        // to everyone in the host's order (the sender too: that confirms it).
        private void HostMarks(Member member, byte[] data)
        {
            TableMarksMessage intent = ReadMarksMessage(data);
            IntentHeader header = new IntentHeader(intent.IntentId, intent.Epoch, intent.ClientSeq);
            IntentAdmission admission = markGate.Admit(member.Player, header);
            if (admission.Kind == IntentAdmissionKind.Invalid)
            {
                Debug.Log($"[Authority] A drawings change from {member.Name} was dropped (no identity).");
                return;
            }

            if (admission.Kind == IntentAdmissionKind.Stale)
            {
                // A retry older than what the gate still remembers: never run (it may have been run already).
                Debug.Log($"[Authority] A drawings change from {member.Name} was too old to be checked again: refused.");
                SendMarksAnswer(member, intent.IntentId, IntentOutcome.Rejected, 0, "it was sent too long ago");
                return;
            }

            if (admission.Kind == IntentAdmissionKind.Duplicate)
            {
                SendMarksAnswer(member, intent.IntentId, admission.StoredOutcome, admission.StoredHostSeq, "already answered");
                return;
            }

            bool changed = false;
            string refusal = CheckMarksIntent(intent, member);
            if (refusal == null && !MergeMarks(host.TableMarks, intent.Added, intent.Removed, out changed))
                refusal = $"the table holds up to {TabletopComposition.TableMarkCapacity} drawings and toys";
            if (refusal != null)
            {
                markGate.Reject(member.Player, header);
                Debug.Log($"[Authority] A drawings change from {member.Name} was refused: {refusal}.");
                SendMarksAnswer(member, intent.IntentId, IntentOutcome.Rejected, 0, refusal);
                return;
            }

            if (changed)
            {
                ShowMarks(marksAfter);
                syncedMarks = host.TableMarks;
                host.SessionService.RecordTableMarkStep(intent.Description, new PlayerId(member.Player)); // one Undo step, theirs
            }

            BroadcastMarks(new TableMarksMessage
            {
                IntentId = intent.IntentId,
                HostSeq = markGate.Accept(member.Player, header),
                Outcome = (byte)IntentOutcome.Accepted,
                MatchId = host.matchState.Id.Value,
                Actor = member.Player,
                Added = intent.Added,
                Removed = intent.Removed,
            });
        }

        // The host checks only what the drawings' own rules ask (the same as before: any seated player may draw, erase,
        // clear and place toys) and that the data is sound; the seat is checked before this (HostReadTable: watchers).
        private string CheckMarksIntent(TableMarksMessage intent, Member member)
        {
            if (!sharedTable || !host.IsInitialized || host.matchState == null) return "the table is not shared";
            if (intent.MatchId != host.matchState.Id.Value) return "it was made on an older table";
            if (intent.Actor != member.Player) return "it named another player";
            int added = intent.Added != null ? intent.Added.Length : 0;
            int removed = intent.Removed != null ? intent.Removed.Length : 0;
            if (added + removed == 0) return "it changed nothing";
            if (added > TabletopComposition.TableMarkCapacity || removed > TabletopComposition.TableMarkCapacity * 4) return "it is too large";
            for (int i = 0; i < added; i++)
            {
                string problem = CheckMark(intent.Added[i]);
                if (problem != null) return problem;
            }

            return ChangedFirstByAnother(intent);
        }

        // Concurrent changes (spec §17 C3: decided against the host's current drawings, in arrival order). Taking drawings
        // away alone is always fine (an erased drawing stays erased). A change that replaces a drawing (a toy counted,
        // written, resized or taken; a piece's look) needs that drawing still there, and a piece has one look: else
        // another player changed it first, and running it would leave two.
        private string ChangedFirstByAnother(TableMarksMessage intent)
        {
            TableMarkSet current = host.TableMarks;
            int added = intent.Added != null ? intent.Added.Length : 0;
            if (added == 0) return null;
            ListOf(current, marksBefore);
            if (KeyedSetDelta.ReplacesMissing(marksBefore, added, intent.Removed, MarkIdOf)) return "another player changed it first";

            for (int a = 0; a < added; a++)
            {
                TableMark mark = intent.Added[a];
                if (mark.Kind != TableMarkKind.PieceLook) continue;
                for (int i = 0; i < current.Count; i++)
                {
                    TableMark other = current[i];
                    if (other.Kind == TableMarkKind.PieceLook && other.Text == mark.Text && other.Id != mark.Id
                        && Array.IndexOf(intent.Removed ?? Array.Empty<Guid>(), other.Id) < 0)
                        return "another player changed it first";
                }
            }

            return null;
        }



        private static string CheckMark(TableMark mark)
        {
            if (mark == null || mark.Id == Guid.Empty) return "a drawing had no id";
            if (!Enum.IsDefined(typeof(TableMarkKind), mark.Kind) || !Enum.IsDefined(typeof(TableMarkStyle), mark.Style)) return "a drawing is of an unknown kind";
            if (mark.Points == null || mark.Points.Length > TabletopComposition.TableMarkPointCapacity) return "a drawing has too many points";
            if (mark.Text != null && mark.Text.Length > MaximumMarkText) return "a drawing's words are too long";
            if (!Finite(mark.Width) || mark.Width < 0f || !Finite(mark.Yaw)) return "a drawing's size is not a number";
            Color colour = mark.Colour;
            if (!Finite(colour.r) || !Finite(colour.g) || !Finite(colour.b) || !Finite(colour.a)) return "a drawing's colour is not a number";
            for (int p = 0; p < mark.Points.Length; p++)
            {
                Vector3 point = mark.Points[p];
                if (!Finite(point.x) || !Finite(point.y) || !Finite(point.z)) return "a drawing's point is not a number";
            }

            return null;
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private void BroadcastMarks(TableMarksMessage message)
        {
            if (!AnyClientConnected(null)) return;
            BeginOrdered(MsgMarks);
            writer.Write(TableWire.Write(message, true));
            BroadcastPrepared(null);
        }

        // To the sender alone: the host's answer (Rejected, or the stored answer to a duplicate), nothing to apply.
        private void SendMarksAnswer(Member member, Guid intentId, IntentOutcome outcome, long hostSeq, string reason)
        {
            if (member == null || !member.Connected || member.Connection < 0) return;
            BeginOrdered(MsgMarks);
            writer.Write(TableWire.Write(new TableMarksMessage
            {
                IntentId = intentId,
                HostSeq = hostSeq,
                Outcome = (byte)outcome,
                Reason = reason,
                MatchId = host.matchState != null ? host.matchState.Id.Value : Guid.Empty,
            }, true));
            SendPrepared(member);
        }

        // ---------- a joined computer ----------

        private void ClientMarks(byte[] data)
        {
            TableMarksMessage message = ReadMarksMessage(data);
            if (!sharedTable || !host.IsInitialized) return; // the whole table comes with them
            bool mine = pendingMarks.Resolve(message.IntentId, out MarksChange change);
            if (message.Outcome == (byte)IntentOutcome.Rejected)
            {
                if (!mine) return; // an answer to a change no longer waiting here
                Debug.Log($"[Online] The host refused a drawings change made here: {message.Reason}.");
                if (!change.Shown)
                {
                    host.ShowMessage($"The host did not take that drawing change: {message.Reason}."); // nothing here to take back
                    return;
                }

                // What it added goes at once. What it took away is not put back here (another player may have erased or
                // changed it since): the host's table is asked for and shows the drawings as they are.
                Guid[] addedIds = new Guid[change.Added != null ? change.Added.Length : 0];
                for (int i = 0; i < addedIds.Length; i++) addedIds[i] = change.Added[i].Id;
                ApplyMarksHere(null, addedIds);
                if (change.Removed != null && change.Removed.Length > 0) RequestTable("a drawings change was refused", WholeTableCause.CommandRefused);
                host.ShowMessage($"The host did not take that drawing change: {message.Reason}.");
                return;
            }

            ApplyMarksHere(message.Added, message.Removed); // ours: already shown (nothing changes); another's: shown now
        }

        // A whole table from the host is shown (ApplyPacket): it is the truth here. This computer's unanswered changes are
        // not put back on top (one the host ran before this table may since have been erased or changed by another
        // player); they are sent again with their original id and number. The host's gate runs each at most once: one it
        // already ran gets its stored answer (the table shows its result), a new one comes back as a change.
        private void MarksAfterTable()
        {
            if (hosting) return;
            syncedMarks = host.TableMarks;
            if (pendingMarks.Count == 0) return;
            for (int i = 0; i < pendingMarks.Count; i++) pendingMarks.ChangeAt(i).Shown = false;
            if (session == null || session.State != MultiplayerSessionState.InRoom) return;
            for (int i = 0; i < pendingMarks.Count; i++) SendMarksIntent(pendingMarks.Resend(i), pendingMarks.ChangeAt(i));
            Debug.Log($"[Online] {pendingMarks.Count} drawings change(s) made here were not answered yet: sent again.");
        }

        // Applies a change to the table shown here and to what the room has been told of, so a change being made here
        // (a line half drawn, the eraser rubbing) stays and is sent on its own when it is done.
        private void ApplyMarksHere(IReadOnlyList<TableMark> added, IReadOnlyList<Guid> removed)
        {
            MergeMarks(syncedMarks, added, removed, out bool syncedChanged); // the host's order decides: no limit here
            if (syncedChanged) syncedMarks = TableMarkSet.Of(marksAfter);
            MergeMarks(host.TableMarks, added, removed, out bool changed);
            if (changed) ShowMarks(marksAfter);
        }

        private void ShowMarks(List<TableMark> marks)
        {
            applyingMarks = true;
            try
            {
                host.ShowTableMarks(TableMarkSet.Of(marks));
            }
            finally
            {
                applyingMarks = false;
            }
        }

        // The change on top of these drawings, in marksAfter. False when it would hold more than the table allows.
        private bool MergeMarks(TableMarkSet current, IReadOnlyList<TableMark> added, IReadOnlyList<Guid> removed, out bool changed)
        {
            ListOf(current, marksBefore);
            changed = KeyedSetDelta.Apply(marksBefore, added, removed, MarkIdOf, marksAfter);
            return !changed || marksAfter.Count <= TabletopComposition.TableMarkCapacity || marksAfter.Count <= marksBefore.Count;
        }

        private bool DiffMarks(TableMarkSet before, TableMarkSet after)
        {
            ListOf(before, marksBefore);
            ListOf(after, marksAfter);
            KeyedSetDelta.Diff(marksBefore, marksAfter, MarkIdOf, marksAdded, marksRemoved);
            return marksAdded.Count > 0 || marksRemoved.Count > 0;
        }

        private static void ListOf(TableMarkSet set, List<TableMark> into)
        {
            into.Clear();
            for (int i = 0; set != null && i < set.Count; i++) into.Add(set[i]);
        }

        private static string CleanDescription(string description)
        {
            if (string.IsNullOrEmpty(description)) return "changed the drawings";
            StringBuilder clean = new StringBuilder(Math.Min(description.Length, MaximumMarkDescription));
            for (int i = 0; i < description.Length && clean.Length < MaximumMarkDescription; i++)
            {
                char c = description[i];
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-') clean.Append(c);
            }

            return clean.Length == 0 ? "changed the drawings" : clean.ToString();
        }

        private static TableMarksMessage ReadMarksMessage(byte[] data)
        {
            if (data == null || data.Length <= 9) throw new InvalidDataException("an empty drawings change");
            if (!(TableWire.Read(data, 9, data.Length - 9, true) is TableMarksMessage message)) throw new InvalidDataException("an unreadable drawings change");
            return message;
        }

        // The table is no longer shared: what was pending or remembered goes.
        private void ForgetMarksSync()
        {
            pendingMarks.Clear();
            markGate.Clear();
            syncedMarks = TableMarkSet.Empty;
        }
    }
}
