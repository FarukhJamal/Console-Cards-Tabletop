using System;
using System.Collections.Generic;
using ConsoleCards.Application.Authority;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;

namespace ConsoleCards.GameTemplates.Privacy
{
    /// <summary>
    /// N3b: one accepted change of a normal shared table (every joined computer holds the whole table: its projection is
    /// the table itself), described with the recipient change set of PRIVACY-P6B (<see cref="PrivateChangeSetBuilder"/>,
    /// applied by <see cref="PrivateChangeSetApplier"/>) and proven by the table's own record hash
    /// (<see cref="TableStateHash"/>): the hash of the table it was made on, and of the table it makes.
    /// </summary>
    public sealed class SharedTableChange
    {
        public long Revision;
        public ulong BaseHash;
        public ulong ResultHash;
        public string Digest;
        public PrivateChangeSet Changes;
    }

    /// <summary>
    /// N3b: builds, checks and applies <see cref="SharedTableChange"/>s. A change is only ever made where it makes exactly
    /// the host's table: the host rehearses it on a copy of the table before the change (anything the change set cannot
    /// describe makes the copy differ, and the caller sends the whole table instead), and a joined computer rehearses it
    /// on a copy of its own table before its table is touched. Nothing here is per frame.
    /// </summary>
    public static class SharedTableChanges
    {
        private static readonly HashSet<ContainerId> NoHiddenOrder = new HashSet<ContainerId>(); // read only

        /// <summary>Host side. Null (with why) when the change cannot be described so that it makes <paramref name="after"/> exactly.</summary>
        public static SharedTableChange Build(MatchState before, MatchState after, out string problem)
        {
            problem = null;
            if (before == null || after == null) { problem = "no table"; return null; }
            if (before.Id != after.Id) { problem = "another match"; return null; }
            PrivateChangeSet set = PrivateChangeSetBuilder.Build(after, before, NoHiddenOrder, after, NoHiddenOrder);
            if (set.NeedsPackage) { problem = set.PackageReason; return null; }
            KeepOrdersOfChangedCards(set, after);
            SharedTableChange change = new SharedTableChange
            {
                Revision = after.Revision,
                BaseHash = TableStateHash.Of(before),
                ResultHash = TableStateHash.Of(after),
                Digest = PrivateClientModel.FromTable(after).Digest(),
                Changes = set,
            };
            problem = Check(before, change);
            return problem == null ? change : null;
        }

        /// <summary>Null when <paramref name="change"/> applied to <paramref name="table"/> makes the host's table; <paramref name="table"/> is not touched.</summary>
        public static string Check(MatchState table, SharedTableChange change)
        {
            if (table == null) return "no table";
            if (change == null || change.Changes == null) return "no change";
            if (table.Revision > change.Revision) return "this table is ahead of the change";
            if (TableStateHash.Of(table) != change.BaseHash) return "this table is not the one the change was made on";
            MatchState copy;
            try
            {
                copy = GameTemplateInitialSnapshot.Capture(table).Restore(Math.Max(1L, table.Revision));
            }
            catch (Exception exception)
            {
                return "this table could not be copied: " + exception.Message;
            }

            string problem = PrivateChangeSetApplier.Apply(copy, change.Changes, change.Digest, null);
            if (problem != null) return problem;
            return TableStateHash.Of(copy) == change.ResultHash ? null : "the change does not make the host's table";
        }

        /// <summary>
        /// Joined computer: checks the change on a copy, then applies it to <paramref name="table"/> and takes the host's
        /// revision. Null when applied; otherwise why not, and <paramref name="table"/> is unchanged.
        /// </summary>
        public static string Apply(MatchState table, SharedTableChange change, PrivateChangeSummary summary)
        {
            string problem = Check(table, change);
            if (problem != null) return problem;
            problem = PrivateChangeSetApplier.Apply(table, change.Changes, change.Digest, summary);
            if (problem != null) return "the change failed after its check: " + problem; // the caller asks for the whole table
            while (table.Revision < change.Revision) table.AdvanceRevision();
            return null;
        }

        // A changed card is put back at the end of its container (PrivateChangeSetApplier): its container's order is sent
        // too, so the place it had is kept (a card turned over inside a pile stays where it was).
        private static void KeepOrdersOfChangedCards(PrivateChangeSet set, MatchState after)
        {
            HashSet<ContainerId> listed = new HashSet<ContainerId>();
            for (int i = 0; i < set.Orders.Count; i++) listed.Add(set.Orders[i].Container);
            bool added = false;
            for (int i = 0; i < set.Upserts.Count; i++)
            {
                ContainerId container = set.Upserts[i].Container;
                if (container.IsEmpty || !listed.Add(container) || !after.Containers.TryGetValue(container, out ContainerState state)) continue;
                set.Orders.Add(new PrivateContainerOrder { Container = container, Order = new List<TabletopObjectId>(state.ObjectIds) });
                added = true;
            }

            if (added) set.Orders.Sort((a, b) => a.Container.Value.CompareTo(b.Container.Value));
        }
    }
}
