using System;
using System.Collections.Generic;
using ConsoleCards.Application.Authority;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.Results;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Presentation.Views;
using UnityEngine;

namespace ConsoleCards.Presentation.Interaction
{
    /// <summary>The one local/offline simulation authority. Future clients must not instantiate this authority adapter.</summary>
    public sealed class LocalPhysicalObjectAuthority
    {
        private readonly MatchState match;
        private readonly Func<PlayerId> actor;
        private readonly Action<Transform> stopAnimation;
        private readonly ITableAuthority tableAuthority; // physics commits go through the command door (R1b)
        private readonly List<PhysicalLooseObject> objects = new List<PhysicalLooseObject>();
        private readonly Dictionary<PhysicalLooseObject, bool> contained = new Dictionary<PhysicalLooseObject, bool>();
        public LocalPhysicalObjectAuthority(MatchState match, IReadOnlyList<PlayerId> actors, Func<PlayerId> actor,
            UnityEngine.Camera camera, PhysicalTabletopSurfaces surfaces, Action<Transform> stopAnimation,
            ITableAuthority tableAuthority, PhysicalInteractionConfig interactionConfig = null)
        {
            this.match = match; this.actor = actor; // actors: the door's handler checks the active players
            this.tableAuthority = tableAuthority ?? throw new ArgumentNullException(nameof(tableAuthority));
            Camera = camera; Surfaces = surfaces; this.stopAnimation = stopAnimation;
            InteractionConfig = interactionConfig ?? new PhysicalInteractionConfig();
        }
        public UnityEngine.Camera Camera { get; }
        public PhysicalTabletopSurfaces Surfaces { get; }
        public PhysicalInteractionConfig InteractionConfig { get; }
        public PlayerId Actor => actor();

        /// <summary>
        /// MP-2: who plays on this computer (null: everyone, offline). A piece is simulated and committed only by the
        /// computer of the player who controls it; the others show its accepted states and the poses they are sent.
        /// R5: that holds for the whole movement: in the hand, in flight after the release, and settling. The other
        /// computers do not simulate it then (PhysicalLooseObject.IsFollowingRemote) and commit nothing for it.
        /// </summary>
        public Func<PlayerId, bool> IsLocalPlayer { get; set; }

        /// <summary>MP-2: false on a joined computer: a new piece's first resting place is the host's to commit.</summary>
        public Func<bool> MayCommitInitialState { get; set; }

        /// <summary>
        /// FAIR-DICE (owner, 2026-11-06: "the host player's rule-dependent dice must follow the same result-generation,
        /// roll-locking and reroll rules as guests"): on the host, a settle of a die a rule reads is given the same host
        /// result a guest's throw gets, before it is run. Null (or a null result): the commit runs as it is.
        /// </summary>
        public Func<CommitPhysicalObjectCommand, CommitPhysicalObjectCommand> RulesDieResult { get; set; }

        internal bool MayCommitFirstState => MayCommitInitialState == null || MayCommitInitialState();

        /// <summary>
        /// P8A eliminated-pawn fix (owner, 2026-11-13): true for a piece that is out of play and only lies on the table
        /// (Trap Floor: the pawn of a player eliminated on this floor). Resting, it is held still at its accepted place
        /// on every computer (no gravity, no settling, no corrections, nothing to commit), even over a collapsed tile;
        /// a player can still pick it up as before. Null: no piece is out of play.
        /// </summary>
        public Func<TabletopObjectId, bool> IsOutOfPlay { get; set; }

        internal bool IsPieceOutOfPlay(TabletopObjectId id) => IsOutOfPlay != null && IsOutOfPlay(id);

        /// <summary>True when this computer commits the piece (its controller plays here, or offline).</summary>
        internal bool ControlsHere(PhysicalObjectState state) =>
            IsLocalPlayer == null || state == null || state.ControllingPlayerId.IsEmpty || IsLocalPlayer(state.ControllingPlayerId);

        /// <summary>MP-2: true when another computer's player holds the piece (it cannot be taken from them).</summary>
        internal bool IsHeldElsewhere(PhysicalObjectState state) =>
            state != null && state.Mode == PhysicalObjectMode.Held && IsLocalPlayer != null && !IsLocalPlayer(state.ControllingPlayerId);

        /// <summary>
        /// MP-2: the pieces held on this computer and where they are (no allocation). Returns how many.
        /// R5 (pose message v2): each with the body's linear velocity. Also the pieces this computer's player let go
        /// that are still moving (accepted Dynamic, not yet at rest), so the other computers see the throw.
        /// </summary>
        public int CopyStreamedPoses(TabletopObjectId[] ids, PlayerId[] controllers, Vector3[] positions, Quaternion[] rotations, Vector3[] velocities)
        {
            int count = 0;
            for (int i = 0; i < objects.Count && count < ids.Length; i++)
            {
                PhysicalLooseObject physical = objects[i];
                if (physical == null || !physical.OwnsLooseTransform || physical.Body == null) continue;
                if (!physical.IsHeld && (IsLocalPlayer == null || !physical.IsMovingFree)) continue;
                if (IsLocalPlayer != null && !IsLocalPlayer(physical.Controller)) continue;
                ids[count] = physical.View.ObjectId;
                controllers[count] = physical.Controller; // review W1: whose piece it is, sent with the pose
                positions[count] = physical.Body.position;
                rotations[count] = physical.Body.rotation;
                velocities[count] = physical.Body.isKinematic ? Vector3.zero : physical.Body.linearVelocity;
                count++;
            }

            return count;
        }

        /// <summary>
        /// MP-2: a piece another computer's player is carrying moves towards where they hold it.
        /// R5: sequence is the sending computer's pose message number and timeMs its clock when the pose was read
        /// (both from the message's head); a pose older than one already used for the piece is dropped.
        /// </summary>
        public bool FollowRemote(TabletopObjectId id, PlayerId sender, uint sequence, uint timeMs, Vector3 position, Quaternion rotation, Vector3 velocity)
        {
            for (int i = 0; i < objects.Count; i++)
            {
                PhysicalLooseObject physical = objects[i];
                if (physical == null || physical.View == null || !physical.View.IsBound || !physical.View.ObjectId.Equals(id)) continue;
                if (IsLocalPlayer == null || IsLocalPlayer(physical.Controller)) return false;
                return physical.FollowRemote(sender, sequence, timeMs, position, rotation, velocity);
            }

            return false;
        }

        /// <summary>
        /// Review R1 (host): a piece followed from another computer for which nothing has come for this long (no pose,
        /// no accepted state): its player's computer is gone or stuck. False when there is none. No allocation.
        /// </summary>
        public bool TryFindSilentRemote(double seconds, out TabletopObjectId id, out PlayerId controller)
        {
            double now = Time.fixedUnscaledTimeAsDouble;
            for (int i = 0; i < objects.Count; i++)
            {
                PhysicalLooseObject physical = objects[i];
                if (physical == null || !physical.IsFollowingRemote || physical.View == null || !physical.View.IsBound) continue;
                if (physical.RemoteSilence(now) < seconds) continue;
                id = physical.View.ObjectId;
                controller = physical.Controller;
                return true;
            }

            id = TabletopObjectId.Empty;
            controller = PlayerId.Empty;
            return false;
        }

        /// <summary>
        /// Review R1 (host): this computer's player takes a silent followed piece where it is shown; it then falls and
        /// rests under this computer's physics and is committed as usual. The table's accepted state is applied first
        /// (the host may just have ended the silent player's hold of it).
        /// </summary>
        public bool TakeOverSilentRemote(TabletopObjectId id)
        {
            for (int i = 0; i < objects.Count; i++)
            {
                PhysicalLooseObject physical = objects[i];
                if (physical == null || physical.View == null || !physical.View.IsBound || !physical.View.ObjectId.Equals(id)) continue;
                physical.ApplyAccepted();
                return physical.TakeOverFromRemote();
            }

            return false;
        }
        public void StopAnimation(Transform transform) => stopAnimation(transform);
        public void Register(TabletopObjectView view)
        {
            if (view == null || !view.IsBound || view.PhysicalObject != null) return;
            if (view is DieView die && !die.HasPhysicalDefinition)
                throw new InvalidOperationException("Physical Dice require an authored shape and face/value definition.");
            PhysicalLooseObject physical = view.gameObject.GetComponent<PhysicalLooseObject>();
            if (physical == null) physical = view.gameObject.AddComponent<PhysicalLooseObject>();
            view.PhysicalObject = physical;
            objects.Add(physical);
            physical.Initialize(view, this);
            SetContainedCollisions(physical, !view.BoundState.ContainerId.IsEmpty);
            RefreshRemoteContacts(physical); // review R3: a piece made while another is shown from remote poses
        }
        public void Tick()
        {
            for (int i = objects.Count - 1; i >= 0; i--)
            {
                if (objects[i] == null) { contained.Remove(objects[i]); carrying.Remove(objects[i]); shownFromRemote.Remove(objects[i]); objects.RemoveAt(i); continue; }
                objects[i].Tick();
            }
        }
        internal bool Commit(
            TabletopObjectView view,
            PhysicalObjectState state,
            int? value,
            AuthoritativeActionRecordMode recordMode)
        {
            if (IsLocalPlayer != null && !IsLocalPlayer(state.ControllingPlayerId))
            {
                NoteRefused(view, state, "another computer's player controls it; only that computer commits it"); // PHY-4
                return false; // MP-2: its own computer commits it
            }

            // PRIVACY-P4: a door that takes no physics commits (the private view's) is not asked every frame.
            if (!tableAuthority.CanSubmit<CommitPhysicalObjectCommand>()) return false;
            if (!view.IsBound || !match.ContainsObject(view.ObjectId)
                || !ReferenceEquals(view.BoundState, match.GetObject(view.ObjectId))) return false;
            CommitPhysicalObjectCommand command = new CommitPhysicalObjectCommand(
                new CommandContext(CommandId.New(), match.Id, state.ControllingPlayerId, match.Revision),
                view.ObjectId, state, view.BoundState.PhysicalRevision, value, recordMode);
            if (value.HasValue && RulesDieResult != null) command = RulesDieResult(command) ?? command; // FAIR-DICE
            CommandResult result = tableAuthority.Submit<CommitPhysicalObjectCommand, CommandResult>(command);
            if (!result.Succeeded) NoteRefused(view, state, "the table refused it (" + ReplicatedTableAuthority.DescribeRefusal(result) + ")"); // PHY-4
            else if (shownFromRemote.Count > 0) RefreshRemoteContacts(view.PhysicalObject); // review W3: it started or stopped moving here
            if (value.HasValue && NetDiagnosticsSwitch.Enabled) // M0 NET-DIAG (doc 37 §11 A): the thrower's own result, as sent
                Debug.Log($"[NetDiag] die {view.ObjectId.Value.ToString("N").Substring(24)} committed here: value {value.Value}"
                    + $"{(command.SettledDieValue != value ? $" (rules result {command.SettledDieValue})" : string.Empty)}, {state.Mode}, "
                    + $"{(result.Succeeded ? "accepted here" : "refused here")}, revision {view.BoundState.PhysicalRevision}, tick {NetDiagnosticsSwitch.Tick}.");
            return result.Succeeded;
        }

        // P8A STAGE-A PHY-4 (owner, 2026-11-13: "move the unauthorized-commit warning to the point where an unauthorized
        // commit is actually rejected"): a refused commit is logged here, where it is refused, at most once per piece
        // every 5 s with how many were refused meanwhile (a computer that does not control a moving piece tries once a
        // checkpoint, so one line per refusal would flood the Console). Names the piece's kind and short id only.
        private readonly Dictionary<TabletopObjectId, (int Count, float NextLog)> refusedCommits =
            new Dictionary<TabletopObjectId, (int Count, float NextLog)>();

        private void NoteRefused(TabletopObjectView view, PhysicalObjectState state, string why)
        {
            if (view == null || state == null) return;
            refusedCommits.TryGetValue(view.ObjectId, out var entry);
            entry.Count++;
            float now = Time.unscaledTime;
            if (now >= entry.NextLog)
            {
                PhysicalObjectState bound = view.IsBound ? view.BoundState.PhysicalState : null;
                string distance = string.Empty;
                if (bound != null)
                {
                    float dx = state.Position.X - bound.Position.X, dy = state.Position.Y - bound.Position.Y, dz = state.Position.Z - bound.Position.Z;
                    distance = $", {Mathf.Sqrt(dx * dx + dy * dy + dz * dz):0.00} m from its accepted {bound.Mode} place";
                }

                Debug.Log($"[Physics] Commit refused here: {view.GetType().Name.Replace("View", string.Empty)} "
                    + $"{view.ObjectId.Value.ToString("N").Substring(24)} {state.Mode}{distance}: {why} "
                    + $"({entry.Count} refused since the last note).");
                entry.Count = 0;
                entry.NextLog = now + 5f;
            }

            refusedCommits[view.ObjectId] = entry;
        }

        internal bool Commit(TabletopObjectView view, PhysicalObjectState state, int? value)
        {
            return Commit(view, state, value, AuthoritativeActionRecordMode.None);
        }
        // B07 (owner, 2026-11-05, decision 2): a piece being carried passes over pieces lying at rest instead of
        // shoving them. Contacts come back when it is let go, so a thrown die still knocks into things. Physics is
        // never switched off globally. Set CarriedPiecesShove for the old physical shove (an option for later).
        private readonly HashSet<PhysicalLooseObject> carrying = new HashSet<PhysicalLooseObject>();

        public bool CarriedPiecesShove { get; set; }

        internal void SetCarryCollisions(PhysicalLooseObject target, bool carried)
        {
            if (target == null) return;
            if (carried)
            {
                if (CarriedPiecesShove || !carrying.Add(target)) return;
            }
            else if (!carrying.Remove(target))
            {
                return;
            }

            Collider collider = target.PhysicalCollider;
            if (collider == null) return;
            bool targetContained = contained.TryGetValue(target, out bool tc) && tc;
            foreach (PhysicalLooseObject other in objects)
            {
                if (other == null || other == target || other.PhysicalCollider == null) continue;
                if (carried && !other.IsAtRest) continue; // only pieces lying still are passed over
                bool otherContained = contained.TryGetValue(other, out bool oc) && oc;
                Physics.IgnoreCollision(collider, other.PhysicalCollider,
                    carried || targetContained || otherContained || RemotePassThrough(target, other)); // R5: see SetRemoteCollisions
            }
        }

        // R5 (work item 4): a moving piece another computer's player controls is only SHOWN here (a kinematic body
        // moved to that computer's streamed poses). A kinematic body pushes with unlimited mass, and anything at rest
        // it pushed here would be a move its own player never saw: so while it is shown this way it passes through
        // the pieces lying on this computer and through other pieces shown the same way.
        // Review W3 (owner-visible): it still TOUCHES the pieces this computer's own player is moving right now (in
        // the hand or in flight: accepted Held / Dynamic, controlled here). Your carried card is pushed aside by
        // another player's carried card, and your die bounces off their flying die, as before R5. The shown piece
        // itself never gives way here (it is where its own player's computer says); on that computer your piece is the
        // shown one and theirs gives way, so both players see a contact. The push on a held piece is bounded by the
        // held body's own depenetration limit (Tune.HeldMaxDepenetrationVelocity), which is why this is kept rather
        // than switched off. Event-time only: when a piece starts or stops being shown, and when a piece of this
        // computer starts or stops moving (its commit); never per frame.
        private readonly HashSet<PhysicalLooseObject> shownFromRemote = new HashSet<PhysicalLooseObject>();

        // In this computer's player's hand or flight: its accepted state says so and its controller plays here.
        private bool MovesHere(PhysicalLooseObject piece)
        {
            if (piece == null || shownFromRemote.Contains(piece) || piece.View == null || !piece.View.IsBound
                || piece.View.BoundState == null || !piece.View.BoundState.ContainerId.IsEmpty)
            {
                return false;
            }

            PhysicalObjectState state = piece.View.BoundState.PhysicalState;
            return state != null
                && (state.Mode == PhysicalObjectMode.Held || state.Mode == PhysicalObjectMode.Dynamic)
                && ControlsHere(state);
        }

        // True when the two do not touch because one of them is shown from remote poses.
        private bool RemotePassThrough(PhysicalLooseObject a, PhysicalLooseObject b)
        {
            bool shownA = shownFromRemote.Contains(a);
            bool shownB = shownFromRemote.Contains(b);
            if (!shownA && !shownB) return false;
            if (shownA && shownB) return true;
            return !MovesHere(shownA ? b : a);
        }

        internal void SetRemoteCollisions(PhysicalLooseObject target, bool following)
        {
            if (target == null) return;
            if (following ? !shownFromRemote.Add(target) : !shownFromRemote.Remove(target)) return;
            Collider collider = target.PhysicalCollider;
            if (collider == null) return;
            bool targetContained = contained.TryGetValue(target, out bool tc) && tc;
            bool targetAtRest = target.IsAtRest;
            for (int i = 0; i < objects.Count; i++)
            {
                PhysicalLooseObject other = objects[i];
                if (other == null || other == target || other.PhysicalCollider == null) continue;
                bool otherContained = contained.TryGetValue(other, out bool oc) && oc;
                // Coming back: still passed through by another piece shown this way, and (B07) by a piece carried
                // here when this one now lies at rest.
                Physics.IgnoreCollision(collider, other.PhysicalCollider,
                    RemotePassThrough(target, other) || targetContained || otherContained
                    || (targetAtRest && carrying.Contains(other)));
            }
        }

        /// <summary>
        /// Review W3 / R3: sets this piece's contacts with every piece shown from remote poses again, after it started
        /// or stopped moving on this computer, or was just made. Nothing to do (and nothing done) when no piece is
        /// shown that way. No allocation.
        /// </summary>
        internal void RefreshRemoteContacts(PhysicalLooseObject piece)
        {
            if (shownFromRemote.Count == 0 || piece == null || shownFromRemote.Contains(piece)) return;
            Collider collider = piece.PhysicalCollider;
            if (collider == null) return;
            bool pieceContained = contained.TryGetValue(piece, out bool pc) && pc;
            bool passes = !MovesHere(piece);
            foreach (PhysicalLooseObject shown in shownFromRemote)
            {
                if (shown == null || shown.PhysicalCollider == null) continue;
                bool shownContained = contained.TryGetValue(shown, out bool sc) && sc;
                Physics.IgnoreCollision(collider, shown.PhysicalCollider, passes || pieceContained || shownContained);
            }
        }

        internal void SetContainedCollisions(PhysicalLooseObject target, bool isContained)
        {
            if (contained.TryGetValue(target, out bool previous) && previous == isContained) return;
            contained[target] = isContained;
            Collider collider = target.PhysicalCollider;
            foreach (PhysicalLooseObject other in objects)
            {
                if (other == null || other == target) continue;
                bool otherContained = contained.TryGetValue(other, out bool value) && value;
                if (collider != null && other.PhysicalCollider != null)
                    Physics.IgnoreCollision(collider, other.PhysicalCollider,
                        isContained || otherContained || RemotePassThrough(target, other)); // R5
            }
        }
        public void Shutdown()
        {
            foreach (PhysicalLooseObject physical in objects)
                if (physical != null && physical.Body != null)
                { physical.Body.isKinematic = true; physical.Body.useGravity = false; }
            objects.Clear(); contained.Clear(); shownFromRemote.Clear();
        }
    }
}
