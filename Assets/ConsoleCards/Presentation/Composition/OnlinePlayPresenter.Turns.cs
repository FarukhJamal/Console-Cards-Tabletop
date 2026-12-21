using System;
using System.Collections.Generic;
using System.IO;
using ConsoleCards.Application.Authority;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates;
using ConsoleCards.GameTemplates.Privacy;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>N3b: one turn step's accepted outcome, as the host sends it (host → joined computers, in order).</summary>
    internal sealed class TurnOutcomeMessage
    {
        public Guid MatchId;
        /// <summary>The table's change (cards, tiles, pawns, dice, piles) and the hashes that prove it.</summary>
        public SharedTableChange Table;
        /// <summary>The game's whole rules state after the step (turns, collapse, Keys, effects, activity).</summary>
        public ICartridgeUndoState Rules;
        /// <summary>The game's public state hash after the step (the one the table check uses).</summary>
        public ulong RulesHash;
    }

    /// <summary>
    /// N3b (owner approval, 2026-12-14: scoped N3b foundation and turn synchronization). A turn step (a joined computer's
    /// End Turn, the host's own, a host-forced step) runs once, on the host, as before. Its whole accepted outcome then
    /// goes to every joined computer as one ordered message instead of the whole table:
    /// <list type="bullet">
    /// <item>The table part is the change between the host's table before and after the step
    /// (<see cref="SharedTableChanges"/>, the PRIVACY-P6B change set). The host proves it on a copy first; a step it
    /// cannot describe exactly (a new floor, a made or removed piece, a Console turned over) goes as the whole table,
    /// as before.</item>
    /// <item>The rules part is the game's own Undo state after the step, put on the joined computer's existing rules
    /// state objects (<see cref="IGameCartridge.LoadUndoStateInPlace"/>).</item>
    /// <item>A joined computer checks both before it changes anything (its table must be the one the change was made
    /// on), then changes its table, its rules state and only the views the change touched. Anything that does not fit
    /// asks for the whole table (the existing recovery).</item>
    /// </list>
    /// The step's commands are not sent one by one meanwhile: the outcome carries them (one execution, one path).
    /// </summary>
    internal sealed partial class OnlinePlayPresenter
    {
        private const byte MsgTurnOutcome = 34; // N3b: host → joined computers, in order

        private int hostTurnDepth;
        private readonly PrivateChangeSummary turnSummary = new PrivateChangeSummary();

        /// <summary>True on the host while a turn step runs whose outcome is sent as one change (its commands are not sent one by one).</summary>
        private bool InHostTurnStep => hosting && hostTurnDepth > 0;

        /// <summary>
        /// N3b: on the host of a normal shared table, runs a turn step and sends its whole outcome. False elsewhere, and
        /// inside a step already running (the caller then runs the step itself, as before).
        /// </summary>
        internal bool TryRunHostTurn(Action step, WholeTableCause cause)
        {
            if (step == null || !sharedTable || !hosting || privateHosting || session == null || hostTurnDepth > 0
                || !host.IsInitialized || host.matchState == null)
                return false;
            RunHostTurn(step, cause);
            return true;
        }

        private void RunHostTurn(Action step, WholeTableCause cause)
        {
            // A change still waiting to be sent goes first, as it would have (the outcome is made on the table the
            // joined computers then hold).
            if (matchReplaced || dirty || host.matchState.Revision != lastRevision)
            {
                bool replaced = matchReplaced;
                matchReplaced = false;
                dirty = false;
                if (replaced) SendWholeTable(WholeTableCause.MatchReplaced);
                else SendWholeTable(WholeTableCause.DirtyChange);
            }

            MatchState match = host.matchState;
            bool anyone = AnyClientConnected(null);
            MatchState before = null;
            ulong rulesBefore = 0UL;
            if (anyone)
            {
                try
                {
                    before = GameTemplateInitialSnapshot.Capture(match).Restore(Math.Max(1L, match.Revision));
                    rulesBefore = host.GameStateHash();
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[Authority] The table before a turn step could not be kept ({exception.Message}); its outcome goes as the whole table.");
                    before = null;
                }
            }

            hostTurnDepth++;
            try
            {
                step();
            }
            finally
            {
                hostTurnDepth--;
            }

            dirty = false; // what the step changed outside the command door goes with its outcome
            if (!ReferenceEquals(host.matchState, match) || host.matchState == null)
            {
                matchReplaced = false; // a new floor or table: the whole table, as before
                SendWholeTable(cause);
                return;
            }

            lastRevision = match.Revision;
            if (!anyone) return;
            if (before == null)
            {
                SendWholeTable(cause);
                return;
            }

            ulong rulesAfter = host.GameStateHash();
            if (match.Revision == before.Revision && rulesAfter == rulesBefore && TableStateHash.Of(match) == TableStateHash.Of(before))
                return; // the step changed nothing (refused, or a step still waiting): nothing to send

            SharedTableChange change = SharedTableChanges.Build(before, match, out string problem);
            byte[] payload = null;
            if (change != null)
            {
                try
                {
                    payload = TableWire.Write(new TurnOutcomeMessage
                    {
                        MatchId = match.Id.Value,
                        Table = change,
                        Rules = host.ActiveCartridge.CaptureUndoState(),
                        RulesHash = rulesAfter,
                    }, true);
                }
                catch (Exception exception)
                {
                    problem = "it could not be written: " + exception.Message;
                }
            }

            if (payload == null)
            {
                Debug.Log($"[Authority] A turn's outcome goes as the whole table ({problem}).");
                SendWholeTable(cause);
                return;
            }

            BeginOrdered(MsgTurnOutcome);
            writer.Write(payload);
            BroadcastPrepared(null);
            census.DirtyCycleEnded(); // N1: the cycle ends with this message as it would with a whole table
            Debug.Log($"[Authority] A turn's outcome was sent as one change ({payload.Length} bytes, {change.Changes.Removed.Count} removed, "
                + $"{change.Changes.Upserts.Count} changed, {change.Changes.Orders.Count} orders, revision {change.Revision}).");
        }

        // ---------- a joined computer ----------

        private void ClientTurnOutcome(byte[] data)
        {
            if (hosting || !sharedTable || awaitingTable || waitingForContent != null) return; // the whole table is coming
            if (!host.IsInitialized || host.matchState == null || data.Length <= 9) return;
            TurnOutcomeMessage message = TableWire.Read(data, 9, data.Length - 9, true) as TurnOutcomeMessage;
            if (message == null || message.Table == null) throw new InvalidDataException("the turn outcome is not one");
            if (message.MatchId != host.matchState.Id.Value)
            {
                RequestTable("a turn outcome came for another table", WholeTableCause.FloorMismatch);
                return;
            }

            // Already shown (the same outcome again, or a table that already holds it): nothing to do, nothing to recover.
            if (host.matchState.Revision >= message.Table.Revision
                && TableStateHash.Of(host.matchState) == message.Table.ResultHash
                && host.GameStateHash() == message.RulesHash)
            {
                Debug.Log($"[Online] A turn outcome this table already shows (revision {message.Table.Revision}) was skipped.");
                return;
            }

            IGameCartridge game = host.ActiveCartridge;
            string problem = SharedTableChanges.Check(host.matchState, message.Table)
                ?? game.LoadUndoStateInPlace(message.Rules, false);
            if (problem != null)
            {
                RequestTable("the host's turn outcome did not fit this table: " + problem, WholeTableCause.ReplayFailed);
                return;
            }

            List<PlayerId> outBefore = host.TrapFloorGame.OutPlayersNow(); // NOTICE-REMOTE, as after a whole table
            string turnBefore = TurnKey();
            HashSet<TabletopObjectId> collapsedBefore = host.TrapFloorGame.CollapsedFloorIds();
            string sceneProblem = null;
            applying = true;
            try
            {
                turnSummary.Released.Clear();
                turnSummary.Created.Clear();
                turnSummary.Moved.Clear();
                turnSummary.Containers.Clear();
                turnSummary.Withdrawn.Clear();
                // Both parts were checked above; nothing is drawn or read between these lines.
                problem = SharedTableChanges.Apply(host.matchState, message.Table, turnSummary)
                    ?? game.LoadUndoStateInPlace(message.Rules, true);
                if (problem == null && !host.ApplyChangesToScene(turnSummary, false, out sceneProblem))
                    problem = "the views could not follow it: " + sceneProblem;
            }
            catch (Exception exception)
            {
                problem = exception.GetType().Name + ": " + exception.Message;
            }
            finally
            {
                applying = false;
            }

            lastRevision = host.matchState.Revision;
            if (problem == null && host.GameStateHash() != message.RulesHash) problem = "the rules state differs from the host's after it";
            if (problem != null)
            {
                // It failed after this table began to change: nothing is played on it until the host's whole table is here.
                Debug.LogWarning($"[Online] The host's turn outcome failed half way here ({problem}); the table waits for the whole table.");
                LinkTableWentApart();
                RequestTable("a turn outcome failed half way", WholeTableCause.ReplayFailed);
                return;
            }

            // What the step's commands did here when they were replayed one by one (and a rebuild did after a whole table).
            host.TrapFloorGame.AfterHostTurnOutcome(collapsedBefore, TurnKey() != turnBefore);
            host.TrapFloorGame.AnnounceOutChanges(outBefore);
            host.TrapFloorGame.RevalidateHintsAfterHostTable(); // REFUSAL-CORRECTION, as after a whole table
            leadRebase = true; // R4: the outcome set this table's revision; the exact check measures from the next command
            mismatches = 0;
            Debug.Log($"[Online] The host's turn outcome is shown here (revision {host.matchState.Revision}, "
                + $"{turnSummary.Created.Count} card views made, {turnSummary.Moved.Count} pieces moved).");
        }

        // Whose turn and which phase, to tell whether the outcome moved the turn on.
        private string TurnKey()
        {
            ConsoleCards.Games.TrapFloor.TrapFloorTurnState turn = host.trapFloorTurnState;
            return turn == null ? string.Empty
                : $"{turn.CurrentRound}|{turn.Phase}|{turn.ActivePlayerId.Value}|{turn.FloorOperatorPlayerId.Value}|{turn.IsCurrentFloorFailed}";
        }
    }
}
