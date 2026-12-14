using System;
using System.Collections.Generic;

namespace ConsoleCards.Application.Authority
{
    // N3a (owner approval 2026-12-14; spec §3.3, §5.1, §17 C1–C3): the minimum intent contract for moving one operation
    // family off the whole-table fallback. A client's change goes to the host as an intent with a unique id and a
    // per-sender number; the host admits it once, checks it against its own (authoritative) state, gives it a place in
    // one host order, and answers Accepted or Rejected. A retried or duplicated intent gets its stored answer back and is
    // never run twice. Pure: no Unity, no transport. The transport keeps its own message numbering (ordering); these
    // numbers are about identity and duplicates.

    /// <summary>What became of an intent. Stored per intent and returned for duplicates.</summary>
    public enum IntentOutcome : byte
    {
        Accepted = 1,
        Rejected = 2,
    }

    /// <summary>How the host's gate treats an incoming intent.</summary>
    public enum IntentAdmissionKind : byte
    {
        /// <summary>Never seen: check it and run it, then <see cref="IntentGate.Accept"/> or <see cref="IntentGate.Reject"/>.</summary>
        Fresh = 0,

        /// <summary>Seen before (a retry, a resend after a snapshot or rejoin): answer with the stored outcome, run nothing.</summary>
        Duplicate = 1,

        /// <summary>Numbered at or below one already processed, and its id is no longer remembered: drop it.</summary>
        Stale = 2,

        /// <summary>No intent id or no sender: drop it.</summary>
        Invalid = 3,
    }

    /// <summary>
    /// The identity of one intent: <see cref="IntentId"/> is unique per action (made by the client); <see cref="Epoch"/>
    /// is the client's numbering run (one per running copy); <see cref="ClientSeq"/> counts up within it. A retry keeps all three.
    /// </summary>
    public readonly struct IntentHeader
    {
        public IntentHeader(Guid intentId, int epoch, long clientSeq)
        {
            IntentId = intentId;
            Epoch = epoch;
            ClientSeq = clientSeq;
        }

        public Guid IntentId { get; }
        public int Epoch { get; }
        public long ClientSeq { get; }
    }

    public readonly struct IntentAdmission
    {
        public IntentAdmission(IntentAdmissionKind kind, IntentOutcome storedOutcome, long storedHostSeq)
        {
            Kind = kind;
            StoredOutcome = storedOutcome;
            StoredHostSeq = storedHostSeq;
        }

        public IntentAdmissionKind Kind { get; }

        /// <summary>For <see cref="IntentAdmissionKind.Duplicate"/>: the outcome given the first time.</summary>
        public IntentOutcome StoredOutcome { get; }

        /// <summary>For a duplicate that was accepted: its place in the host order (0 when rejected).</summary>
        public long StoredHostSeq { get; }
    }

    /// <summary>
    /// The host's door for intents (spec §17 C1): de-duplicates per sender by intent id (a bounded memory of the last
    /// <see cref="RememberedPerSender"/> outcomes) and by number within the sender's epoch, and hands out the single
    /// host order (<see cref="HostSeq"/>) to accepted changes. Concurrency is decided by the caller against the current
    /// authoritative state, in arrival order (C3); nothing here compares client times.
    /// </summary>
    public sealed class IntentGate
    {
        public const int RememberedPerSender = 256;

        private readonly Dictionary<Guid, SenderState> senders = new Dictionary<Guid, SenderState>();
        private long hostSeq;

        /// <summary>The place of the newest accepted change (0: none yet).</summary>
        public long HostSeq => hostSeq;

        /// <summary>Gives the next place in the host order, for a change the host makes itself (no intent).</summary>
        public long NextHostSeq() => ++hostSeq;

        public IntentAdmission Admit(Guid sender, IntentHeader header)
        {
            if (sender == Guid.Empty || header.IntentId == Guid.Empty || header.ClientSeq <= 0)
                return new IntentAdmission(IntentAdmissionKind.Invalid, 0, 0);
            if (senders.TryGetValue(sender, out SenderState state))
            {
                if (state.Outcomes.TryGetValue(header.IntentId, out Stored stored))
                    return new IntentAdmission(IntentAdmissionKind.Duplicate, stored.Outcome, stored.HostSeq);
                if (header.Epoch == state.Epoch && header.ClientSeq <= state.LastClientSeq)
                    return new IntentAdmission(IntentAdmissionKind.Stale, 0, 0);
            }

            return new IntentAdmission(IntentAdmissionKind.Fresh, 0, 0);
        }

        /// <summary>The intent was checked and its change made: it takes the next place in the host order.</summary>
        public long Accept(Guid sender, IntentHeader header)
        {
            long place = ++hostSeq;
            Remember(sender, header, IntentOutcome.Accepted, place);
            return place;
        }

        /// <summary>The intent was refused: remembered, so a retry is refused the same way without being run.</summary>
        public void Reject(Guid sender, IntentHeader header)
        {
            Remember(sender, header, IntentOutcome.Rejected, 0);
        }

        /// <summary>A sender left the room for good (its memory goes). A sender that comes back keeps it.</summary>
        public void Forget(Guid sender) => senders.Remove(sender);

        public void Clear()
        {
            senders.Clear();
            hostSeq = 0;
        }

        private void Remember(Guid sender, IntentHeader header, IntentOutcome outcome, long place)
        {
            if (sender == Guid.Empty || header.IntentId == Guid.Empty) return;
            if (!senders.TryGetValue(sender, out SenderState state))
            {
                state = new SenderState();
                senders[sender] = state;
            }

            if (header.Epoch != state.Epoch)
            {
                state.Epoch = header.Epoch; // a new numbering run (another running copy): numbers start again, ids are still remembered
                state.LastClientSeq = 0;
            }

            if (header.ClientSeq > state.LastClientSeq) state.LastClientSeq = header.ClientSeq;
            if (state.Outcomes.ContainsKey(header.IntentId)) return;
            if (state.Order.Count >= RememberedPerSender) state.Outcomes.Remove(state.Order.Dequeue());
            state.Order.Enqueue(header.IntentId);
            state.Outcomes[header.IntentId] = new Stored(outcome, place);
        }

        private sealed class SenderState
        {
            public int Epoch;
            public long LastClientSeq;
            public readonly Dictionary<Guid, Stored> Outcomes = new Dictionary<Guid, Stored>();
            public readonly Queue<Guid> Order = new Queue<Guid>();
        }

        private readonly struct Stored
        {
            public Stored(IntentOutcome outcome, long hostSeq)
            {
                Outcome = outcome;
                HostSeq = hostSeq;
            }

            public IntentOutcome Outcome { get; }
            public long HostSeq { get; }
        }
    }

    /// <summary>
    /// A client's own intents that the host has not answered yet (spec §17 C2), oldest first. An entry stays until the
    /// host's answer comes and is sent again after a snapshot or a rejoin with its original header (the same id, epoch
    /// and number), so the host's gate can never take a retry for a new intent. The epoch is fixed for this object's
    /// life (one running copy): numbers never start again while an entry could still be sent.
    /// </summary>
    public sealed class PendingIntents<T>
    {
        private readonly List<Entry> entries = new List<Entry>();
        private long nextClientSeq;

        public PendingIntents(int epoch)
        {
            Epoch = epoch;
        }

        public int Epoch { get; }
        public int Count => entries.Count;
        public Guid IdAt(int index) => entries[index].Header.IntentId;
        public T ChangeAt(int index) => entries[index].Change;

        /// <summary>Adds a new intent and returns its header.</summary>
        public IntentHeader Add(T change)
        {
            IntentHeader header = new IntentHeader(Guid.NewGuid(), Epoch, ++nextClientSeq);
            entries.Add(new Entry(header, change));
            return header;
        }

        /// <summary>The original header of entry <paramref name="index"/>, for sending it again (a retry is the same intent).</summary>
        public IntentHeader Resend(int index) => entries[index].Header;

        /// <summary>The host answered: the entry goes. False when it was not pending here (already answered).</summary>
        public bool Resolve(Guid intentId, out T change)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Header.IntentId != intentId) continue;
                change = entries[i].Change;
                entries.RemoveAt(i);
                return true;
            }

            change = default;
            return false;
        }

        public void Clear() => entries.Clear();

        private readonly struct Entry
        {
            public Entry(IntentHeader header, T change)
            {
                Header = header;
                Change = change;
            }

            public IntentHeader Header { get; }
            public T Change { get; }
        }
    }

    /// <summary>
    /// N2a: a change to a set of items that each carry a stable id (the table's drawings): the items added and the ids
    /// taken away. <see cref="Apply"/> is idempotent (an id already there is not added twice; an id already gone is
    /// not missed), so a retried, duplicated or re-applied change never doubles an item.
    /// </summary>
    public static class KeyedSetDelta
    {
        /// <summary>What changed from <paramref name="before"/> to <paramref name="after"/>, by id, in the order of <paramref name="after"/>.</summary>
        public static void Diff<T>(IReadOnlyList<T> before, IReadOnlyList<T> after, Func<T, Guid> idOf, List<T> added, List<Guid> removed)
        {
            if (idOf == null) throw new ArgumentNullException(nameof(idOf));
            added.Clear();
            removed.Clear();
            HashSet<Guid> beforeIds = Ids(before, idOf);
            HashSet<Guid> afterIds = Ids(after, idOf);
            for (int i = 0; after != null && i < after.Count; i++)
            {
                if (!beforeIds.Contains(idOf(after[i]))) added.Add(after[i]);
            }

            for (int i = 0; before != null && i < before.Count; i++)
            {
                Guid id = idOf(before[i]);
                if (!afterIds.Contains(id)) removed.Add(id);
            }
        }

        /// <summary>
        /// <paramref name="current"/> with <paramref name="removed"/> taken away and <paramref name="added"/> put on the
        /// end (those not there already). Returns false, and leaves <paramref name="result"/> equal to the current items,
        /// when nothing changes.
        /// </summary>
        public static bool Apply<T>(IReadOnlyList<T> current, IReadOnlyList<T> added, IReadOnlyList<Guid> removed, Func<T, Guid> idOf, List<T> result)
        {
            if (idOf == null) throw new ArgumentNullException(nameof(idOf));
            result.Clear();
            HashSet<Guid> gone = new HashSet<Guid>();
            for (int i = 0; removed != null && i < removed.Count; i++) gone.Add(removed[i]);
            bool changed = false;
            HashSet<Guid> present = new HashSet<Guid>();
            for (int i = 0; current != null && i < current.Count; i++)
            {
                Guid id = idOf(current[i]);
                if (gone.Contains(id))
                {
                    changed = true;
                    continue;
                }

                present.Add(id);
                result.Add(current[i]);
            }

            for (int i = 0; added != null && i < added.Count; i++)
            {
                Guid id = idOf(added[i]);
                if (gone.Contains(id) || !present.Add(id)) continue;
                result.Add(added[i]);
                changed = true;
            }

            return changed;
        }

        /// <summary>
        /// True when a change replaces items that are no longer in <paramref name="current"/>: it adds something and takes
        /// away an id that is gone (another change got there first). Taking away alone never conflicts.
        /// </summary>
        public static bool ReplacesMissing<T>(IReadOnlyList<T> current, int addedCount, IReadOnlyList<Guid> removed, Func<T, Guid> idOf)
        {
            if (idOf == null) throw new ArgumentNullException(nameof(idOf));
            if (addedCount <= 0 || removed == null || removed.Count == 0) return false;
            HashSet<Guid> present = Ids(current, idOf);
            for (int i = 0; i < removed.Count; i++)
            {
                if (!present.Contains(removed[i])) return true;
            }

            return false;
        }

        private static HashSet<Guid> Ids<T>(IReadOnlyList<T> items, Func<T, Guid> idOf)
        {
            HashSet<Guid> ids = new HashSet<Guid>();
            for (int i = 0; items != null && i < items.Count; i++) ids.Add(idOf(items[i]));
            return ids;
        }
    }
}
