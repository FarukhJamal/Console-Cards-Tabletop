using System;
using System.IO;
using ConsoleCards.Application.Authority;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Games.TrapFloor;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// AUTH-ET / AUTH-DRAW (owner approval, 2026-11-06): the first host-authoritative actions.
    /// <list type="bullet">
    /// <item>End Turn: a joined computer sends a request (no player id in it). The host takes the sender from the
    /// connection's seat, checks it is that seat's turn and still the turn asked about, refuses a request id it has
    /// already run, ends the turn once (as the sender's seat). Since R4 the request is a command of the table's stream
    /// (TrapFloorEndTurnCommand) and the turn's steps go to everyone as commands, in order; only the private session's
    /// host still uses the request form here.</item>
    /// <item>Commands from joined computers (draws included) run once per command id, and a draw goes only into the
    /// sender's own Hand (<see cref="HostCommandPolicy"/>).</item>
    /// </list>
    /// What stays as before is written in doc 10 §15.
    /// </summary>
    internal sealed partial class OnlinePlayPresenter
    {
        private readonly HostCommandPolicy hostCommandPolicy = new HostCommandPolicy();
        private Func<ContainerId, bool> controllerDeckCheck;
        private Func<object, PlayerId, bool> gameCommandCheck; // AUTH-PRIZE

        // Set only on the host, only while it runs a request it has checked: the sender's seat counts as played here.
        private Guid hostActingFor;

        /// <summary>
        /// P8A batch 4: the host is running a step it checked for a joined computer's player (that computer's End Turn).
        /// What only that player's own computer can do (throw the dice, show a popup) is not done here.
        /// </summary>
        internal bool IsActingForAnotherComputer
        {
            get
            {
                if (hostActingFor == Guid.Empty) return false;
                for (int i = 0; i < members.Count; i++)
                    if (!members[i].IsHost && members[i].Player == hostActingFor) return true;
                return false;
            }
        }

        /// <summary>R2/R3: the host is running a step for exactly this joined computer's player right now.</summary>
        internal bool IsActingFor(PlayerId player) =>
            hostActingFor != Guid.Empty && player.Value == hostActingFor && IsActingForAnotherComputer;

        /// <summary>
        /// R2/R3 (doc 78, "rule chains on the host"): the host advances a rule chain for a seat that plays on a joined
        /// computer (it reads that player's settled dice, launches their Trap, makes their forced move). While
        /// <paramref name="step"/> runs the seat counts as played here, exactly as while the host runs that computer's
        /// End Turn, so its commands run in that player's name and go to everyone one by one, in order. For a seat this
        /// computer plays, offline, on a joined computer and inside a step already running for a seat, the step just runs.
        /// </summary>
        internal void RunAsRulesAuthorityFor(PlayerId seat, Action step)
        {
            if (step == null) return;
            if (!sharedTable || !hosting || privateHosting || seat.IsEmpty || hostActingFor != Guid.Empty || IsLocalPlayer(seat))
            {
                step();
                return;
            }

            hostActingFor = seat.Value;
            try
            {
                step();
            }
            finally
            {
                hostActingFor = Guid.Empty;
            }
        }

        /// <summary>A joined computer's End Turn goes to the host. False offline, on the host, or while away.</summary>
        /// <summary>P7: a joined computer of a normal shared table (its host decides turns).</summary>
        internal bool IsJoinedSharedClient => sharedTable && !hosting && session != null;

        internal bool TrySendEndTurnRequest(TrapFloorEndTurnRequest request)
        {
            // PRIVACY-P6A: on the host of a private development session the host's own End Turn goes through the private
            // pipeline's check (the same one a guest's request meets); false everywhere else, so normal play is unchanged.
            if (TryRunHostOwnPrivateEndTurn(request)) return true;
            // R4 (doc 78): a joined computer of a normal shared table asks with a command of the table's stream
            // (TrapFloorCartridge.AskHostToEndTurn); no table is pushed first and MsgEndTurn is no longer sent.
            return false;
        }

        // R4 (doc 78): MsgEndTurn is no longer read. A joined computer's End Turn is a command of the table's stream
        // (TrapFloorEndTurnCommand): the host checks it at the table's door and ends the turn in that player's name
        // (TrapFloorCartridge.TurnFlow.cs, OnEndTurnRequested).

        /// <summary>R4: a notice for the computer that plays this seat (nothing when the seat is played here or by no one).</summary>
        internal void SendNoticeToSeat(PlayerId seat, string text)
        {
            if (!sharedTable || !hosting || seat.IsEmpty || string.IsNullOrEmpty(text)) return;
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (member.IsHost || member.Player != seat.Value || !member.Connected || member.Connection < 0) continue;
                SendNotice(member, text);
                return;
            }
        }

        // HOST-FORCE (owner, 2026-11-26): No soft-locks (timeouts, host force/skip, checkpoints). The host runs one step for
        // a seat that plays elsewhere (a guest who left or is stuck), exactly as it runs that guest's End Turn: the seat counts
        // as played here while the step runs, then every computer gets the host's table. Only the host's own menu reaches this;
        // a joined computer has no message for it, so a guest can never force anything (false here when not hosting).
        internal bool RunHostForced(PlayerId seat, Action step)
        {
            if (!sharedTable || !hosting || privateHosting || step == null) return false;
            Action acting = () =>
            {
                hostActingFor = seat.Value;
                try
                {
                    step();
                }
                finally
                {
                    hostActingFor = Guid.Empty;
                }
            };
            // R4 (doc 78): the forced step's rules steps are commands of the table's stream, sent one by one in order;
            // no turn outcome message and no whole table.
            acting();
            return true;
        }

        // HOST-FORCE (owner, 2026-11-26): the same notice on the host's screen and on every joined computer's (no hidden information in it).
        internal void AnnounceHostForced(string text)
        {
            host.ShowNotice(text);
            if (!sharedTable || !hosting) return;
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (!member.IsHost && member.Connected && member.Connection >= 0) SendNotice(member, text);
            }
        }

        /// <summary>
        /// Foundation stage (audit A2, owner "OK", 2026-11-13: "one host-authority check applied to host and guest
        /// commands alike"): on the host of a normal shared room, a command the host's own player makes meets the same
        /// game check a joined computer's command meets (<see cref="TrapFloorCartridge.HostAllowsCommand"/>: Main slots,
        /// tiles, prizes, the one collapse per floor turn, and in Full the pawn move rules). A game step with no player,
        /// a step the host runs for a joined player, and physics commits are not checked here: a refused commit of a body
        /// the host itself simulates would leave it where its physics put it (guests get a put-back and a correction
        /// from the host; the host has no one above it), so the host's own pawn drags stay as before (doc 15).
        /// </summary>
        internal bool HostAllowsOwnCommand(object command, PlayerId requester)
        {
            if (!sharedTable || !hosting || privateHosting || command == null || requester.IsEmpty) return true;
            // A physics commit is checked only when it is a placement the game or a Move makes (it carries a LayoutPose: the
            // piece has not moved yet, so a refusal leaves it where it was). Owner QA 2026-11-14: the host's right-click
            // Move of another player's pawn was not refused, because it is this kind of commit.
            if (IsActingForAnotherComputer) return true;
            // Owner decision 2026-11-14: the host is the referee and may move another player's pawn (drag or Move) in every
            // assist level. In Full it is announced to every computer, once per drop or Move, so a correction is never silent.
            if (host.TrapFloorGame != null && host.trapFloorTemplate != null
                && host.TrapFloorGame.TouchesOtherPlayersPawn(command, requester, out TabletopObjectId pawnId, out PlayerId owner,
                    out bool held, out bool placed))
            {
                bool cancelled = command is CommitPhysicalObjectCommand undone
                    && undone.RecordMode == ConsoleCards.Core.Domain.Match.AuthoritativeActionRecordMode.CancelTransaction;
                if (held) hostHolding.Add(pawnId);
                else if (cancelled) hostHolding.Remove(pawnId); // put back where it was picked up: nothing was moved
                else if ((placed || hostHolding.Remove(pawnId)) && host.TrapFloorGame.PawnRulesEnforced) AnnounceHostCorrection(owner);
                return true;
            }

            if (command is CommitPhysicalObjectCommand commit && !commit.LayoutPose.HasValue) return true;
            if (host.TrapFloorGame == null || host.trapFloorTemplate == null) return true;
            if (host.TrapFloorGame.HostAllowsCommand(command, requester)) return true;
            string why = host.TrapFloorGame.HostRefusal;
            Debug.Log($"[Authority] The host player's {command.GetType().Name}: refused by the game check ({(why ?? "no reason given")}).");
            host.ShowNotice(string.IsNullOrEmpty(why) ? "The rules do not allow that move." : why.Replace("The host refused", "Refused"));
            return false;
        }

        // Other players' pawns the host player is holding now (their let-go is announced once).
        private readonly System.Collections.Generic.HashSet<TabletopObjectId> hostHolding =
            new System.Collections.Generic.HashSet<TabletopObjectId>();

        private void AnnounceHostCorrection(PlayerId owner)
        {
            string text = $"The host moved {host.FormatPlayerName(owner)}'s pawn.";
            host.ShowNotice(text);
            for (int i = 0; i < members.Count; i++)
            {
                Member member = members[i];
                if (member.IsHost || !member.Connected || member.Connection < 0) continue;
                SendNotice(member, text);
            }

            Debug.Log("[Authority] The host moved another player's pawn (a host correction): announced on every computer.");
        }
    }
}
