using System;
using System.Collections.Generic;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Games.TrapFloor;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.Views;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// CRANE-1 (owner, 2026-10-30) and P8A batch 4 (owner, 2026-11-12: "Full: Crane must automatically roll"; CR-1..CR-3):
    /// the Crane reads the two floor dice only after a roll asked for that Crane occurrence (TrapFloorCraneRollGate: this
    /// match, this tile, this reveal), never a roll left over from Undo, another floor or another match.
    /// Full: the dice are thrown for the turn player on their own computer (the host decides the faces, AUTH-DICE), the
    /// Crane reads them, the pawn is moved and its new tile resolved. Reminders: the player throws the dice; once they lie
    /// still the Crane offers Apply (popup, turn menu, the tile's menu) for as long as the dice show that roll.
    /// Event-time only, plus a few field checks per frame while a roll is asked.
    /// R2/R3 (doc 78, "rule chains on the host"): the roll is rules state now, on the Crane's own trap record (asked, the
    /// dice's physical revisions at the ask, the recorded faces; TrapFloorPendingRolls.cs), changed only by table commands,
    /// so every computer, an Undo step, a turn outcome and a whole table carry it. The dice are still thrown on the turn
    /// player's own computer; the computer that holds the rules (offline this one, online the host) reads the roll from
    /// the accepted table once both dice lie still with a state newer than the ask, records it, and in Full launches the
    /// Crane, moves the pawn and lands it. A joined computer only asks, throws, shows what the rules state says, and
    /// sends its player's Apply.
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        // The automatic throw (Full) and the instruction for an asked roll are this screen's own acts, done once per ask:
        // which ask they were last done for (not rules state: the ask itself is on the trap record). The key is the
        // same on every computer: the tile, the round and the record's count of asks (never a revision).
        private TabletopObjectId craneAskHandledTile;
        private int craneAskHandledCount;
        private int craneAskHandledRound = -1;
        private Guid craneAskHandledMatch;
        // Review R6: since when the asked dice have lain still with no roll recorded for the ask (unscaled time), and
        // whether Reminders has already repeated its instruction for this ask.
        private float craneAskIdleSince = -1f;
        private bool craneAskReminded;
        private const float CraneRethrowSeconds = 6f;
        private const float CraneRemindSeconds = 20f;
        // The last rolls a read was tried for and refused (never again for the same rolls).
        private long craneReadRefusedX = -1;
        private long craneReadRefusedY = -1;

        private int CraneRound => host.trapFloorTurnState != null ? host.trapFloorTurnState.CurrentRound : -1;

        // True while a roll is asked for the turn player's waiting Crane and no roll is recorded for it yet (rules state).
        private bool IsCraneRollAsked => UsesLegacyRuleChains ? LegacyIsCraneRollAsked : TryGetAskedCrane(false, out _);

        // Only the Crane rolls; Spring launches in its own direction. True while this Crane occurrence has no usable roll.
        private bool NeedsCraneRoll(TabletopObjectId trapId, TrapFloorFloorContentDefinition content) =>
            content != null && content.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop && !IsCraneRollReady(trapId);

        // The waiting Crane on that tile (its trap record holds the roll).
        private bool TryGetWaitingCrane(TabletopObjectId trapId, out TrapFloorTrapResolutionRecord record)
        {
            record = null;
            return host.matchState != null && host.trapFloorAbilityResolutionState != null
                && host.trapFloorAbilityResolutionState.TryGetTrap(trapId, out record)
                && record.IsPending
                && record.Content.TrapEffect == TrapFloorTrapEffectCategory.CraneDrop;
        }

        // The turn player's waiting Crane with a roll asked this round; recordedToo: also one whose roll is recorded
        // (a later throw is recorded in its place). No allocation: the trap records are a short list.
        private bool TryGetAskedCrane(bool recordedToo, out TrapFloorTrapResolutionRecord asked)
        {
            asked = null;
            if (host.trapFloorAbilityResolutionState == null || host.trapFloorTurnState == null
                || host.trapFloorTurnState.IsCurrentFloorFailed
                || host.trapFloorTurnState.Phase != TrapFloorTurnPhase.PlayerTurn)
            {
                return false;
            }

            PlayerId active = host.trapFloorTurnState.ActivePlayerId;
            int round = host.trapFloorTurnState.CurrentRound;
            IReadOnlyList<TrapFloorTrapResolutionRecord> records = host.trapFloorAbilityResolutionState.TrapRecords;
            for (int i = 0; i < records.Count; i++)
            {
                TrapFloorTrapResolutionRecord record = records[i];
                if (!record.IsPending || record.AffectedPlayerId != active
                    || record.Content.TrapEffect != TrapFloorTrapEffectCategory.CraneDrop
                    || !record.IsRollAsked || record.RollRound != round
                    || (!recordedToo && record.IsRollRecorded))
                {
                    continue;
                }

                asked = record;
                return true;
            }

            return false;
        }

        private bool TryGetFloorDice(out DieState x, out DieState y)
        {
            x = y = null;
            return host.matchState != null && host.trapFloorTemplate != null
                && host.matchState.Dice.TryGetValue(host.trapFloorTemplate.FloorfallXAxisDieId, out x)
                && host.matchState.Dice.TryGetValue(host.trapFloorTemplate.FloorfallYAxisDieId, out y);
        }

        /// <summary>True when this Crane occurrence was rolled for and the dice still lie as that roll (Reminders' Apply).</summary>
        internal bool IsCraneRollReady(TabletopObjectId trapId) =>
            UsesLegacyRuleChains
                ? LegacyIsCraneRollReady(trapId)
                : TryGetWaitingCrane(trapId, out TrapFloorTrapResolutionRecord record)
            && TryGetFloorDice(out DieState x, out DieState y)
            && TrapFloorPendingRollRules.IsCraneRollReady(record, CraneRound, x, y);

        private bool IsCraneAskHandledHere(TrapFloorTrapResolutionRecord record) =>
            host.matchState != null
            && craneAskHandledMatch == host.matchState.Id.Value
            && craneAskHandledTile == record.FloorCardId
            && craneAskHandledCount == record.RollAskCount
            && craneAskHandledRound == record.RollRound;

        private void NoteCraneAskHandledHere(TrapFloorTrapResolutionRecord record)
        {
            craneAskHandledMatch = host.matchState.Id.Value;
            craneAskHandledTile = record.FloorCardId;
            craneAskHandledCount = record.RollAskCount;
            craneAskHandledRound = record.RollRound;
            craneAskIdleSince = Time.unscaledTime;
            craneAskReminded = false;
        }

        internal void BeginCraneRoll(TabletopObjectId trapId)
        {
            if (UsesLegacyRuleChains)
            {
                LegacyBeginCraneRoll(trapId); // a private development session: as before (review R8)
                return;
            }

            if (!TryGetWaitingCrane(trapId, out TrapFloorTrapResolutionRecord record) || host.trapFloorTurnState == null) return;
            PlayerId player = record.AffectedPlayerId;
            bool alreadyAsked = TrapFloorPendingRollRules.IsCraneRollAwaited(record, CraneRound);
            if (!alreadyAsked)
            {
                // R2/R3: the ask is a table command (only a throw from now on counts, MP-2): every computer gets it in
                // the same order, and the host reads the roll made for it.
                TrapFloorEffectResult asked = host.TableAuthority.Submit<TrapFloorAskCraneRollCommand, TrapFloorEffectResult>(
                    new TrapFloorAskCraneRollCommand(host.CreateCommandContext(player), trapId));
                if (!asked.Succeeded && SentToHost)
                {
                    // R4 (doc 78): asked of the host. When the ask is in the rules state this screen throws the dice or
                    // says to roll them, as for an ask the host made itself (TickAskedCraneOnThisScreen).
                    host.ContextMenus.CloseContextMenu();
                    host.CardInspectPanel.CloseCardInspect();
                    return;
                }

                if (!asked.Succeeded)
                {
                    if (host.PlaysOnThisScreen(player)) host.ShowMessage("CRANE — the roll could not be asked for now. Choose Apply again.");
                    return;
                }
            }

            // The host asking for a joined computer's player (its End Turn, a roll again): that player's own screen
            // throws the dice and says so (TickAskedCraneOnThisScreen there).
            if (!host.PlaysOnThisScreen(player)) return;
            NoteCraneAskHandledHere(record);
            host.ContextMenus.CloseContextMenu();
            host.CardInspectPanel.CloseCardInspect();
            if (PlayAssist.Level == PlayAssistLevel.Full)
            {
                // P8A batch 4: Full throws the dice for the turn player (on their own computer only).
                bool thrown = !alreadyAsked && ThrowFloorDiceForCrane();
                host.FeedbackLine(thrown
                    ? "CRANE — the two floor dice are rolled for you: the Crane drops your pawn on the tile they show."
                    : alreadyAsked
                    ? "CRANE — waiting for the two floor dice to lie still (throw them if they were not rolled)."
                    : "CRANE — throw the two floor dice (pick them up and throw them): the Crane drops your pawn on the tile they show.",
                    FeedbackSeverity.Info);
                return;
            }

            host.FeedbackLine( // shown even with action messages off: the game waits for it
                "CRANE — roll the two floor dice yourself (pick them up and throw them; first die = column, second = row). "
                + "When they lie still, choose Apply.",
                FeedbackSeverity.Info);
        }

        // The asked roll on the turn player's own screen. A few field checks per frame while a roll is awaited.
        // - A joined computer: an ask that came from the host (its End Turn, a roll again) is acted on here, once: Full
        //   throws the dice, Reminders says what to do.
        // - Review R6, every computer: the ask is open, both dice lie still and no roll was recorded for it for a while
        //   (the roll was lost: the host's table was replaced, a die's commit was refused, Undo put back an asked roll
        //   whose dice were not thrown). Full throws the dice again; Reminders / Free repeats its instruction once.
        //   The wait starts again with every throw, so the dice are never thrown twice for one loss.
        private void TickAskedCraneOnThisScreen()
        {
            if (UsesLegacyRuleChains) return;
            if (!TryGetAskedCrane(false, out TrapFloorTrapResolutionRecord record))
            {
                craneAskHandledTile = TabletopObjectId.Empty; // nothing is awaited: the next ask is a new one
                craneAskIdleSince = -1f;
                return;
            }

            if (!host.PlaysOnThisScreen(record.AffectedPlayerId)) return;
            bool full = PlayAssist.Level == PlayAssistLevel.Full;
            if (!IsCraneAskHandledHere(record))
            {
                NoteCraneAskHandledHere(record);
                if (!host.IsOnlineTable || host.IsRulesAuthority) return; // an ask found again here (Undo, a rebuild): the wait below
                // CRANE-WHY (owner playtest, 2026-12-22: "five one… it should highlight… you have to roll again"): a second
                // ask means the host refused the roll, usually a die beyond a smaller floor (FLOORS-1); say so here.
                int columns = host.trapFloorTemplate.GridColumns;
                int rows = host.trapFloorTemplate.GridRows;
                int shownX = 0;
                int shownY = 0;
                if (TryGetFloorDice(out DieState dieX, out DieState dieY))
                {
                    shownX = dieX.CurrentValue;
                    shownY = dieY.CurrentValue;
                }

                bool beyond = record.RollAskCount > 1 && (shownX > columns || shownY > rows);
                if (beyond && full && ThrowFloorDiceForCrane())
                {
                    host.FeedbackLine(
                        $"CRANE — ({shownX},{shownY}) is off this {columns}×{rows} floor: the two floor dice are rolled again for you.",
                        FeedbackSeverity.Info);
                    return;
                }

                host.FeedbackLine(full
                    ? (ThrowFloorDiceForCrane()
                        ? "CRANE — the two floor dice are rolled for you: the Crane drops your pawn on the tile they show."
                        : "CRANE — throw the two floor dice (pick them up and throw them): the Crane drops your pawn on the tile they show.")
                    : "CRANE — roll the two floor dice yourself (pick them up and throw them; first die = column, second = row). "
                        + "When they lie still, choose Apply.",
                    FeedbackSeverity.Info);
                return;
            }

            if (!TryGetFloorDice(out DieState x, out DieState y) || !LiesAtRest(x) || !LiesAtRest(y) || host.undoTransactionInProgress)
            {
                craneAskIdleSince = Time.unscaledTime; // in the air or in a hand: the roll is being made
                return;
            }

            if (craneAskIdleSince < 0f) craneAskIdleSince = Time.unscaledTime;
            float idle = Time.unscaledTime - craneAskIdleSince;
            if (full)
            {
                if (idle < CraneRethrowSeconds) return;
                craneAskIdleSince = Time.unscaledTime;
                host.FeedbackLine(ThrowFloorDiceForCrane()
                    ? "CRANE — the roll did not count: the two floor dice are rolled again."
                    : "CRANE — throw the two floor dice (pick them up and throw them): the Crane drops your pawn on the tile they show.",
                    FeedbackSeverity.Info);
                return;
            }

            if (craneAskReminded || idle < CraneRemindSeconds) return;
            craneAskReminded = true;
            host.FeedbackLine(
                "CRANE — still waiting for your roll: pick up both floor dice and throw them (first die = column, second = row). "
                + "When they lie still, choose Apply.",
                FeedbackSeverity.Info);
        }

        private static bool LiesAtRest(DieState die) =>
            die.BaseState.PhysicalState == null
            || die.BaseState.PhysicalState.Mode == PhysicalObjectMode.Sleeping
            || die.BaseState.PhysicalState.Mode == PhysicalObjectMode.SleepingUnresolved;

        // Full: both floor dice thrown for the turn player, as a player's own roll would be (the same commands). False
        // when this computer does not play the turn or a die cannot be thrown (held, locked).
        private bool ThrowFloorDiceForCrane()
        {
            PlayerId active = host.trapFloorTurnState != null ? host.trapFloorTurnState.ActivePlayerId : PlayerId.Empty;
            if (active.IsEmpty || !host.IsPlayerOnThisComputer(active) || host.IsActingForAnotherComputer) return false;
            if (!host.Registry.TryGetDieView(host.trapFloorTemplate.FloorfallXAxisDieId, out DieView x) || x.PhysicalObject == null
                || !host.Registry.TryGetDieView(host.trapFloorTemplate.FloorfallYAxisDieId, out DieView y) || y.PhysicalObject == null)
            {
                return false;
            }

            bool first = x.PhysicalObject.Roll(active);
            bool second = y.PhysicalObject.Roll(active);
            if (!first || !second) Debug.LogWarning($"[Crane] A floor die could not be thrown for the Crane (column {first}, row {second}).");
            return first && second;
        }

        // R2/R3: only the computer that holds the rules reads the roll (offline: this one; online: the host, for every
        // seat). The roll is read from the accepted table: both floor dice lie still, each with a state accepted after
        // the ask, and that state is the rest of a player's roll (not a die that only settled again). It is recorded on
        // the Crane's record by a command; Full then launches the Crane, moves the pawn and lands it.
        private void CompleteCraneRollIfSettled()
        {
            if (UsesLegacyRuleChains)
            {
                LegacyCompleteCraneRollIfSettled(); // a private development session: as before (review R8)
                return;
            }

            // Review W2: only an awaited roll is read. A roll already recorded stays the Crane's roll while the dice show
            // its faces; other faces are another roll, which the next Apply asks for (both dice, as before).
            if (!host.IsRulesAuthority
                || !TryGetAskedCrane(false, out TrapFloorTrapResolutionRecord record)
                || !CanResolveTrapFloorTrap(record.FloorCardId)
                || !TryGetFloorDice(out DieState x, out DieState y))
            {
                return;
            }

            if (!TrapFloorPendingRollRules.RolledSince(x, record.RollAskedXRevision)
                || !TrapFloorPendingRollRules.RolledSince(y, record.RollAskedYRevision)
                || !IsPlayerRollRest(x)
                || !IsPlayerRollRest(y)
                || (craneReadRefusedX == PlayerRollNumber(x) && craneReadRefusedY == PlayerRollNumber(y))
                || !FloorDiceReadPauseOver(x.BaseState.PhysicalRevision, y.BaseState.PhysicalRevision)) // SMOOTH-1: the faces show a moment first
            {
                return;
            }

            ReadCraneRoll(record.AffectedPlayerId, record.FloorCardId, PlayerRollNumber(x), PlayerRollNumber(y));
        }

        // Event-time (its closure is made only when a roll is read, never per frame).
        private void ReadCraneRoll(PlayerId player, TabletopObjectId trapId, long xRoll, long yRoll)
        {
            host.RunAsRulesAuthorityFor(player, () =>
            {
                TrapFloorEffectResult recorded = host.TableAuthority.Submit<TrapFloorRecordCraneRollCommand, TrapFloorEffectResult>(
                    new TrapFloorRecordCraneRollCommand(host.CreateCommandContext(player), trapId));
                if (!recorded.Succeeded)
                {
                    craneReadRefusedX = xRoll;
                    craneReadRefusedY = yRoll;
                    Debug.LogWarning($"[Crane] The settled roll was not recorded ({recorded.Error}); the dice are thrown again for it.");
                    return;
                }

                // Reminders (and Free's own Resolve Trap): the roll is kept for this Crane; the player applies it
                // (OnCraneRollRecorded shows the popup on their screen).
                if (PlayAssist.Level != PlayAssistLevel.Full) return;
                if (!host.trapFloorTemplate.TryGetFloorCardState(host.matchState, trapId, out TrapFloorFloorCardState crane)) return;
                ResolveTrapFloorLaunchTrap(trapId, crane.Content); // reads the dice, moves the pawn, resolves its new tile
            });
        }

        // R2/R3: a Crane's roll was recorded (on every computer, in order). Reminders: the turn player's own screen offers
        // Apply for as long as the dice show that roll.
        private void OnCraneRollRecorded(TrapFloorRecordCraneRollCommand command, TrapFloorEffectResult result)
        {
            if (!host.ViewSync.Ready) return;
            RefreshTrapFloorStatusUi();
            PlayerId player = command.Context.RequestedByPlayerId;
            if (PlayAssist.Level == PlayAssistLevel.Full
                || !host.PlaysOnThisScreen(player)
                || !TryGetWaitingCrane(command.FloorCardId, out TrapFloorTrapResolutionRecord record)
                || !record.IsRollRecorded
                || !host.trapFloorTemplate.TryGetFloorCardState(host.matchState, command.FloorCardId, out TrapFloorFloorCardState crane))
            {
                return;
            }

            FloorPopupArt(crane, out Texture back, out Texture front);
            ShowTrapPopup(crane, $"CRANE — DICE: COLUMN {record.RollColumn}, ROW {record.RollRow}", back, front);
            host.FeedbackLine(
                $"CRANE — the dice show column {record.RollColumn}, row {record.RollRow}. Choose Apply (the popup, the turn menu, or the Crane tile's menu) to be sent there.",
                FeedbackSeverity.Info);
        }
    }
}
