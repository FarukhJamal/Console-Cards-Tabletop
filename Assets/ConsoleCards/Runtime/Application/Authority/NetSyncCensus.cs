using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ConsoleCards.Application.Authority
{
    /// <summary>
    /// N1 (spec §10, §17 C5): why a whole table was sent, pushed or asked for. Every call site names one; the static
    /// inventory test fails on a site that does not.
    /// </summary>
    public enum WholeTableCause
    {
        Unspecified = 0,
        /// <summary>A computer joined or came back (the host's hello answer).</summary>
        Join = 1,
        /// <summary>A guest asked for it (host side; the guest counts its own reason).</summary>
        ResyncRequest = 2,
        /// <summary>A numbered message never came within the gap time.</summary>
        GapSkip = 3,
        /// <summary>A guest asked again: the table it waits for has not come.</summary>
        StillWaiting = 4,
        /// <summary>The host's match was replaced (its Undo, Reset, a new game or floor).</summary>
        MatchReplaced = 5,
        /// <summary>A change outside the command door (MarkDirty; the census says which).</summary>
        DirtyChange = 6,
        /// <summary>A turn end (the host's table after it, or a guest's push before asking).</summary>
        TurnEnd = 7,
        /// <summary>The host forced a step.</summary>
        HostForced = 8,
        /// <summary>The host sends on a guest's pushed table to the others.</summary>
        PushRelay = 9,
        /// <summary>A guest's push was made on an older table, or could not be used: its table is set right.</summary>
        PushRejected = 10,
        /// <summary>A guest's push moved the host's pieces: they are set back.</summary>
        PieceRestore = 11,
        /// <summary>The host refused a guest's command and sets the guest's table right.</summary>
        CommandRefused = 12,
        /// <summary>A change from the host did not fit this table.</summary>
        ReplayFailed = 13,
        /// <summary>A message could not be read or used.</summary>
        ReadFailed = 14,
        /// <summary>The hash check found this table different from the host's.</summary>
        HashMismatch = 15,
        /// <summary>This computer is on another floor or table than the host.</summary>
        FloorMismatch = 16,
        /// <summary>This computer's seat was wrong.</summary>
        SeatMismatch = 17,
        /// <summary>A die result from the host did not come back. (R6: no longer raised; the number is kept.)</summary>
        DieResultMissing = 18,
        /// <summary>A piece the host set right is not loose here.</summary>
        PieceMissing = 19,
        /// <summary>The host's content arrived; its table follows.</summary>
        ContentArrived = 20,
        /// <summary>Back in the room after a lost connection.</summary>
        Reconnected = 21,
        /// <summary>R4: after a command from the host this table's change count was not the host's.</summary>
        RevisionMismatch = 22,
        /// <summary>R4: a request this computer sent got no answer from the host.</summary>
        RequestUnanswered = 23,
    }

    /// <summary>
    /// N1 (spec §10 gate): test-build counters of whole-table traffic by cause, and the census of every change that
    /// reached the whole-table fallback (MarkDirty): which source line, and which accepted action kind. Fixed arrays and
    /// one dictionary keyed by a struct: after a site is first seen nothing allocates; the text is built only when written.
    /// No room code, name or card is kept.
    /// </summary>
    public sealed class NetSyncCensus
    {
        public static readonly int CauseCount = Enum.GetValues(typeof(WholeTableCause)).Length;

        /// <summary>The census kind of a revision change that raised no event (spec §10 M5).</summary>
        public const int SilentRevisionKind = -2;

        /// <summary>The census kind of a MarkDirty that named no action kind.</summary>
        public const int NoKind = -1;

        private readonly int[] sent = new int[CauseCount];
        private readonly int[] pushed = new int[CauseCount];
        private readonly int[] requested = new int[CauseCount];
        private readonly long[] sentBytes = new long[CauseCount];
        private readonly int[] totalSent = new int[CauseCount];
        private readonly int[] totalPushed = new int[CauseCount];
        private readonly int[] totalRequested = new int[CauseCount];
        private readonly Dictionary<MutationSite, int> mutations = new Dictionary<MutationSite, int>(32);
        private MutationSite lastSite;
        private bool hasLastSite;

        public int TotalTables { get; private set; }

        /// <summary>A whole table went out: the host's (sent) or a guest's (pushed).</summary>
        public void NoteTableOut(WholeTableCause cause, int bytes, bool push)
        {
            int i = Index(cause);
            if (push)
            {
                pushed[i]++;
                totalPushed[i]++;
            }
            else
            {
                sent[i]++;
                totalSent[i]++;
            }

            sentBytes[i] += Math.Max(0, bytes);
            TotalTables++;
        }

        /// <summary>A guest asked the host for a whole table.</summary>
        public void NoteTableRequested(WholeTableCause cause)
        {
            int i = Index(cause);
            requested[i]++;
            totalRequested[i]++;
        }

        public int SentCount(WholeTableCause cause) => totalSent[Index(cause)];
        public int PushedCount(WholeTableCause cause) => totalPushed[Index(cause)];
        public int RequestedCount(WholeTableCause cause) => totalRequested[Index(cause)];

        /// <summary>
        /// A change reached MarkDirty from <paramref name="file"/>:<paramref name="line"/> (an accepted action's kind, or
        /// <see cref="NoKind"/> / <see cref="SilentRevisionKind"/>). The same site again while the table is still dirty is
        /// one change, not many (the per-frame revision check repeats until the table goes out). True: a new site.
        /// </summary>
        public bool NoteMutation(string file, int line, int kind, bool stillDirty)
        {
            MutationSite site = new MutationSite(file ?? string.Empty, line, kind);
            if (stillDirty && hasLastSite && site.Equals(lastSite)) return false;
            lastSite = site;
            hasLastSite = true;
            bool known = mutations.TryGetValue(site, out int count);
            mutations[site] = count + 1;
            return !known;
        }

        /// <summary>A table went out: the next change starts a new dirty cycle.</summary>
        public void DirtyCycleEnded() => hasLastSite = false;

        public int MutationSiteCount => mutations.Count;

        public int MutationCount(string fileName, int line)
        {
            int total = 0;
            foreach (KeyValuePair<MutationSite, int> pair in mutations)
            {
                if (pair.Key.Line == line && string.Equals(Path.GetFileName(pair.Key.File), fileName, StringComparison.OrdinalIgnoreCase))
                    total += pair.Value;
            }

            return total;
        }

        /// <summary>The window's table counts by cause ("TurnEnd 2 out (18 KB), …"), then clears the window.</summary>
        public string TakeWindow()
        {
            StringBuilder text = new StringBuilder(160);
            for (int i = 0; i < CauseCount; i++)
            {
                if (sent[i] == 0 && pushed[i] == 0 && requested[i] == 0) continue;
                if (text.Length > 0) text.Append(", ");
                text.Append((WholeTableCause)i);
                if (sent[i] > 0) text.Append(' ').Append(sent[i]).Append(" out");
                if (pushed[i] > 0) text.Append(' ').Append(pushed[i]).Append(" pushed");
                if (requested[i] > 0) text.Append(' ').Append(requested[i]).Append(" asked");
                if (sentBytes[i] > 0) text.Append(" (").Append(sentBytes[i] / 1024).Append(" KB)");
                sent[i] = pushed[i] = requested[i] = 0;
                sentBytes[i] = 0;
            }

            return text.Length == 0 ? "none" : text.ToString();
        }

        /// <summary>Every MarkDirty site seen since the start: "file:line kind ×count", kinds named by <paramref name="kindName"/>.</summary>
        public string DescribeMutations(Func<int, string> kindName)
        {
            if (mutations.Count == 0) return "none";
            StringBuilder text = new StringBuilder(64 * mutations.Count);
            foreach (KeyValuePair<MutationSite, int> pair in mutations)
            {
                if (text.Length > 0) text.Append("; ");
                text.Append(Path.GetFileName(pair.Key.File)).Append(':').Append(pair.Key.Line).Append(' ');
                if (pair.Key.Kind == SilentRevisionKind) text.Append("silent revision");
                else if (pair.Key.Kind == NoKind) text.Append("no kind");
                else text.Append(kindName != null ? kindName(pair.Key.Kind) : pair.Key.Kind.ToString());
                text.Append(" ×").Append(pair.Value);
            }

            return text.ToString();
        }

        public void Clear()
        {
            Array.Clear(sent, 0, CauseCount);
            Array.Clear(pushed, 0, CauseCount);
            Array.Clear(requested, 0, CauseCount);
            Array.Clear(sentBytes, 0, CauseCount);
            Array.Clear(totalSent, 0, CauseCount);
            Array.Clear(totalPushed, 0, CauseCount);
            Array.Clear(totalRequested, 0, CauseCount);
            mutations.Clear();
            hasLastSite = false;
            TotalTables = 0;
        }

        private static int Index(WholeTableCause cause)
        {
            int i = (int)cause;
            return i >= 0 && i < CauseCount ? i : 0;
        }

        private readonly struct MutationSite : IEquatable<MutationSite>
        {
            public readonly string File;
            public readonly int Line;
            public readonly int Kind;

            public MutationSite(string file, int line, int kind)
            {
                File = file;
                Line = line;
                Kind = kind;
            }

            public bool Equals(MutationSite other) => Line == other.Line && Kind == other.Kind && string.Equals(File, other.File, StringComparison.Ordinal);
            public override bool Equals(object obj) => obj is MutationSite other && Equals(other);
            public override int GetHashCode() => unchecked(((File != null ? File.GetHashCode() : 0) * 397 ^ Line) * 31 + Kind);
        }
    }
}
