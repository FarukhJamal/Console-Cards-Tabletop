using System;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Presentation.Settings;
using ConsoleCards.Presentation.Views;
using UnityEngine;

namespace ConsoleCards.Presentation.Interaction
{
    /// <summary>
    /// Shared Rigidbody adapter. The injected local authority owns lifecycle/settlement.
    /// TTS-FEEL: a held object is now a DYNAMIC body (gravity off) that chases the cursor target with
    /// velocity in FixedUpdate. It lags a little, leans into travel, collides with and shoves other pieces,
    /// and release velocity comes from the real body motion. Update-time Follow() only computes the target.
    /// </summary>
    public sealed class PhysicalLooseObject : MonoBehaviour
    {
        private const int SupportHitBufferCapacity = 32;

        /// <summary>
        /// TTS-FEEL tuning. Defaults are a starting point; migrate into PhysicalObjectInteractionProfile
        /// when you want per-kind control. All speeds are in world units/second.
        /// </summary>
        private static class Tune
        {
            // Held body
            public const float HeldMassMultiplier = 6f;          // heavier while held so it shoves lighter pieces
            public const float HeldLinearDamping = 0f;
            public const float HeldAngularDamping = 4f;
            public const float HeldMaxDepenetrationVelocity = 4f; // avoids violent pop-outs when shoved into things
            public const float FollowStiffness = 35f;            // 1/s. higher = tighter to cursor
            public const float MaxHeldSpeed = 60f;
            public const float VelocitySmoothing = 30f;          // 1/s. higher = snappier velocity response
            public const float LinearVelocitySmoothing = 140f;   // 1/s. linear chase only: ~critical damping with FollowStiffness 35
            public const float TiltDegreesPerSpeed = 1.6f;       // lean per unit/second of planar speed
            public const float MaxTiltDegrees = 0f;
            public const float RotationGain = 14f;
            public const float MaxHeldAngularSpeed = 20f;

            // Rigidbody quality
            public const float MaxAngularVelocity = 50f;         // Unity default of 7 kills dice spin
            public const int SolverIterations = 12;
            public const int SolverVelocityIterations = 4;

            // Release spin
            public const float SpinMinSpeed = 0.8f;
            public const float DiceRollFactor = 0.55f;           // fraction of true rolling omega = v / r
            public const float DiceSpinRandomness = 0.35f;
            public const float PieceYawSpinPerSpeed = 0.12f;
            public const float PieceYawSpinMax = 1.5f;

            // Settlement
            public const float RestLinearSpeed = 0.05f;
            public const float RestAngularSpeed = 0.10f;
            public const float RestSeconds = 0.35f;
            public const int MaxCockedNudges = 3;
            public const float CockedNudgeUpSpeed = 2.0f;
            public const float CockedNudgeSpin = 6f;

            // Support detection
            public const float SupportRayLift = 10f;
            public const float SupportRayDepth = 100f;
            public const float FootprintInset = 0.8f;
            public const float FootprintMaxStep = 0.35f;        // corners may lift the object over steps up to this tall
            public const float ReenterDescentSeconds = 0.3f;    // a piece carried in from off the table eases down onto it

            // Roll()
            public const float RollApexHeight = 1.2f;            // keeps roll arc constant when gravity changes

            // Out-of-bounds recovery
            public const float RecoverBelowSurfaceDistance = 15f; // recover once below the lowest tabletop surface top by this much (~1 s fall at g -30)
            public const float RecoverOutsideOffset = 0.5f;       // recovered footprint sits this far outside the table edge it fell past
            public const float RecoverHoverClearance = 2.0f;      // recovered collider bottom sits this far above the table top
            public const float RecoverSlotGap = 0.2f;             // gap between neighbouring recovery spots along an edge
            public const int RecoverSlotTries = 8;                // spots tried along the edge before using the last one
        }

        private TabletopObjectView view;
        private Rigidbody body;
        private const float RestingMaxDepenetrationVelocity = 0.5f; // metres a second
        private Collider physicalCollider;
        private LocalPhysicalObjectAuthority authority;
        private PhysicalObjectInteractionProfile profile;
        private PhysicalObjectState applied;
        private bool held;
        private bool shaking;
        private float holdDepth;
        private Vector2 grabScreenOffset;
        private Vector3 grabLocalAnchor;
        private bool hasPointerAnchor;
        private float pickupStartTime;
        private float pickupStartBottomHeight;
        private float containedPickupLift;
        private bool hasSupportHeight;
        private float smoothedSupportHeight;
        private bool heldWithoutSupport;
        private bool supportReentry;
        private float currentClearance;
        private float gentlePlacementIntent;
        private float orientationRecoveryResumeTime;
        private Vector3 pickupPosition;
        private Quaternion pickupRotation;
        private Quaternion carryOrientationTarget;
        private bool deliberateRotationPending;
        private PhysicalReleaseMotion releaseMotion;
        private readonly RaycastHit[] supportHitBuffer = new RaycastHit[SupportHitBufferCapacity];
        private float nextCheckpoint;
        private int dynamicFrames;
        private PlayerId actor;
        private PhysicalObjectState grabOrigin;
        private bool userActionActive;
        private bool compoundActionActive;

        // TTS-FEEL state
        private Quaternion heldBaseRotation;   // logical carry orientation (no lean); body chases lean * this
        private bool containedSmoothingSuspended;          // interpolation is off while presentation owns a contained pose
        private RigidbodyInterpolation containedSmoothingRestore;
        private Vector3 heldTargetPosition;    // computed in Follow (Update), chased in FixedUpdate
        private bool hasHeldTarget;
        private float lastAnchorHeight;        // world Y of the grabbed point last frame (breaks projection/support circularity)
        private float restTimer;
        private int cockedNudges;

        // Out-of-bounds recovery (runtime only; never committed)
        private bool frozenAfterRecovery;      // kinematic hover after recovery until grabbed/rolled
        private float recoveryHeight = float.NaN;
        private bool hasReleasePose;
        private Vector3 releasePosition;
        private Quaternion releaseRotation;
        private bool hasSettledPose;
        private Vector3 settledPosition;
        private Quaternion settledRotation;
        private bool hasHeldPose;
        private Vector3 heldPosition;
        private Quaternion heldRotation;
        private bool missingRecoveryPoseReported;

        // POL-1: the wheel raises a carried piece above its carry height.
        private float carryRaise;
        // POL-5: how hard a held die is being shaken (0..1), from Shift or from swinging the mouse.
        private float shakeStrength = 1f;
        // POL-2: a short kinematic glide onto a board space or a card centre (springy settle).
        private bool gliding;
        private bool glideRestoreKinematic;
        private bool glideRestoreCollisions = true;
        private Vector3 glideFromPosition;
        private Quaternion glideFromRotation;
        private Vector3 glideToPosition;
        private Quaternion glideToRotation;
        private float glideStartTime;
        private float glideSeconds;
        private float glideOvershoot;

        /// <summary>
        /// POL-2 / POL-8: a loose piece hit something (the table or another piece) at this speed (world units a second)
        /// at this point. Each pair of pieces is reported once. Used for impact sounds and the landing puff.
        /// </summary>
        public static event Action<PhysicalLooseObject, float, Vector3> Impact;

        /// <summary>POL-5: a die a player rolled, threw or let go came to rest showing this value.</summary>
        public static event Action<PhysicalLooseObject, int> DieSettled;

        /// <summary>A die a player rolled came to rest cocked (on an edge or leaning) after its nudges: no face to read.</summary>
        public static event Action<PhysicalLooseObject> DieCocked;

        public TabletopObjectView View => view;

        /// <summary>
        /// MP-2 (owner, 2026-10-27: "collapsing floor is happening automatically"): how many times a player's roll, throw
        /// or let-go of this die came to rest here (also cocked). A die that only settled again (a table brought up to
        /// date, physics waking it) does not count, so a game asking for a roll waits for a real one.
        /// </summary>
        public int PlayerRolls { get; private set; }

        private int restingJitterSnaps;
        /// <summary>PHYS-DEDUP: how often a piece at an accepted rest was held there instead of committing a hair's move.</summary>
        public int RestingJitterSnaps => restingJitterSnaps;

        // ---------- P8A STAGE-A PHY-1: correction diagnostics (no behaviour change) ----------
        // Owner, 2026-11-13: "instrument the existing resting-pawn correction mechanism… rate-limited structured logging".
        // For a pawn, every correction back to its accepted rest (knocked / jitter / resting-jitter) is measured BEFORE it
        // is made and gathered in a window of CorrectionWindowSeconds. At the window's end one line is written when it had
        // CorrectionLogMinimum or more corrections, or any one of 5 cm or more: the pawn's short id and controlling
        // player (this computer's or another's), accepted and actual place and turn, the largest move and turn undone,
        // speed and spin, the rate, the body's state, and what is under the pawn and overlapping it at its accepted place
        // (kinds only: Pawn, Card, Die, Board…; no card identity). Other pieces are counted, not logged.
        // A second note ("rewound") is written when this computer's own resting pawn is put back to a MOVING state by the
        // table (a whole table, or a host correction after a refusal): that is another movement source, not physics.
        private const float CorrectionWindowSeconds = 2f;
        private const int CorrectionLogMinimum = 3;

        private struct CorrectionWindow
        {
            public int Count;
            public float WindowStart;
            public int Knocked, Jitter, RestingJitter;
            public float MaxMove, MaxTurn, MaxSpeed, MaxSpin;
            public Vector3 Actual;
            public Quaternion ActualRotation;
            public bool WasSleeping;
            public int Total;
        }

        private CorrectionWindow corrections;
        private int correctionWindowsLogged;
        private static readonly Collider[] diagOverlaps = new Collider[12];
        private static readonly RaycastHit[] diagHits = new RaycastHit[8];
        private int rewound;
        private float rewoundSince = -1f, rewoundNextLog;
        private float rewoundLastDistance;

        /// <summary>PHY-1: all corrections of this piece back to its accepted rest since it was made.</summary>
        public int CorrectionsTotal => corrections.Total;

        private void NoteCorrection(string source)
        {
            if (applied == null || body == null) return;
            float now = Time.unscaledTime;
            if (corrections.Count == 0) corrections.WindowStart = now;
            corrections.Count++;
            corrections.Total++;
            if (source == "knocked") corrections.Knocked++;
            else if (source == "jitter") corrections.Jitter++;
            else corrections.RestingJitter++;
            float move = (body.position - Vector(applied.Position)).magnitude;
            float turn = Quaternion.Angle(body.rotation, Rotation(applied.Rotation));
            if (move >= corrections.MaxMove)
            {
                corrections.MaxMove = move;
                corrections.Actual = body.position;
                corrections.ActualRotation = body.rotation;
            }

            corrections.MaxTurn = Mathf.Max(corrections.MaxTurn, turn);
            corrections.MaxSpeed = Mathf.Max(corrections.MaxSpeed, body.linearVelocity.magnitude);
            corrections.MaxSpin = Mathf.Max(corrections.MaxSpin, body.angularVelocity.magnitude);
            corrections.WasSleeping |= body.IsSleeping();
        }

        private void FlushCorrections()
        {
            CorrectionWindow w = corrections;
            int total = w.Total;
            corrections = default;
            corrections.Total = total;
            if (!(view is PawnView) || applied == null || body == null) return;
            if (w.Count < CorrectionLogMinimum && w.MaxMove < 0.05f) return;
            // A correction that undid nothing (under 1 mm and 0.1°) is a body that woke at its accepted place: counted in
            // the total, not logged (live, 2026-11-13: every resting pawn did this every frame, 0.0 cm / 0.0°).
            if (w.MaxMove < 0.001f && w.MaxTurn < 0.1f) return;
            float span = Mathf.Max(0.001f, Time.unscaledTime - w.WindowStart);
            correctionWindowsLogged++;
            Vector3 accepted = Vector(applied.Position);
            Quaternion acceptedRotation = Rotation(applied.Rotation);
            bool local = authority.IsLocalPlayer == null || authority.IsLocalPlayer(applied.ControllingPlayerId);
            Debug.LogWarning("[PhysDiag] PHY-1 pawn " + ShortId(view.ObjectId.Value) + " (controlled by "
                + (applied.ControllingPlayerId.IsEmpty ? "nobody" : ShortId(applied.ControllingPlayerId.Value))
                + (local ? ", this computer" : ", another computer") + "): "
                + $"{w.Count} correction(s) in {span:0.0} s ({w.Count / span:0.0}/s; knocked {w.Knocked}, jitter {w.Jitter}, "
                + $"resting-jitter {w.RestingJitter}; {total} in all) with no player action. "
                + $"Accepted {applied.Mode} at {Fmt(accepted)} yaw {acceptedRotation.eulerAngles.y:0}°; worst actual {Fmt(w.Actual)} "
                + $"tilt {Vector3.Angle(w.ActualRotation * Vector3.up, Vector3.up):0}°; largest undone {w.MaxMove * 100f:0.0} cm / {w.MaxTurn:0.0}°; "
                + $"speed up to {w.MaxSpeed:0.00} m/s, spin up to {w.MaxSpin:0.0} rad/s; body {(body.isKinematic ? "kinematic" : "dynamic")}"
                + $"{(w.WasSleeping ? ", asleep at times" : ", awake")}. {DescribeSurroundings()}");
        }

        // Cheap queries, run only when a window is logged: what is under the pawn at its accepted place, and what its
        // box overlaps there (the box is shrunk a little, so the surface it rests on is not counted as an overlap).
        private string DescribeSurroundings()
        {
            if (physicalCollider == null) return "Support: no collider.";
            Bounds bounds = physicalCollider.bounds;
            string support = "NONE within 3 cm below";
            int hits = Physics.RaycastNonAlloc(bounds.center, Vector3.down, diagHits, bounds.extents.y + 0.03f, ~0, QueryTriggerInteraction.Ignore);
            float nearest = float.MaxValue;
            for (int i = 0; i < hits; i++)
            {
                if (IsOwnCollider(diagHits[i].collider) || diagHits[i].distance >= nearest) continue;
                nearest = diagHits[i].distance;
                support = KindOf(diagHits[i].collider) + $" ({(diagHits[i].distance - bounds.extents.y) * 100f:0.0} cm gap)";
            }

            int count = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents * 0.9f, diagOverlaps, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
            string overlaps = string.Empty;
            int others = 0;
            for (int i = 0; i < count; i++)
            {
                if (IsOwnCollider(diagOverlaps[i])) continue;
                others++;
                if (others <= 4) overlaps += (overlaps.Length > 0 ? ", " : string.Empty) + KindOf(diagOverlaps[i]);
            }

            return $"Support: {support}. Overlapping at the accepted place: {(others == 0 ? "none" : others + " (" + overlaps + (others > 4 ? ", …" : string.Empty) + ")")}.";
        }

        // D4-FALL diagnostic: what this piece's box overlaps when its centre is at a place (event-time only).
        private string OverlapsAt(Vector3 place)
        {
            if (physicalCollider == null) return string.Empty;
            Bounds bounds = physicalCollider.bounds;
            Vector3 centre = bounds.center - body.position + place;
            int count = Physics.OverlapBoxNonAlloc(centre, bounds.extents * 0.9f, diagOverlaps, Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
            string overlaps = string.Empty;
            for (int i = 0; i < count; i++)
            {
                if (IsOwnCollider(diagOverlaps[i])) continue;
                overlaps += (overlaps.Length > 0 ? ", " : string.Empty) + KindOf(diagOverlaps[i]) + " '" + diagOverlaps[i].name + "'";
            }

            return $"Box {bounds.size.x:0.00}x{bounds.size.y:0.00}x{bounds.size.z:0.00}; at the accepted place it overlaps: {(overlaps.Length == 0 ? "nothing" : overlaps)}.";
        }

        private bool IsOwnCollider(Collider other) => other == null || other.attachedRigidbody == body || other.transform.IsChildOf(transform);

        private static string KindOf(Collider other)
        {
            TabletopObjectView piece = other.GetComponentInParent<TabletopObjectView>();
            if (piece != null) return piece.GetType().Name.Replace("View", string.Empty) + (other.attachedRigidbody != null && !other.attachedRigidbody.isKinematic ? "" : " (fixed)");
            return other.attachedRigidbody != null ? "a moving body" : "the table or board";
        }

        // Called from ApplyAccepted with the state it replaces: this computer's own pawn, resting, sent back to a moving
        // state by the table (not a player's action here) is counted and noted at most every 3 s.
        private void NoteRewound(PhysicalObjectState previous, PhysicalObjectState next)
        {
            if (!(view is PawnView) || previous == null || next == null || held || userActionActive || compoundActionActive) return;
            if (previous.Mode != PhysicalObjectMode.Sleeping && previous.Mode != PhysicalObjectMode.SleepingUnresolved) return;
            if (next.Mode != PhysicalObjectMode.Dynamic) return;
            if (authority.IsLocalPlayer == null || !authority.IsLocalPlayer(next.ControllingPlayerId)) return;
            float now = Time.unscaledTime;
            if (rewound == 0 || now - rewoundSince > 10f) { rewound = 0; rewoundSince = now; }
            rewound++;
            rewoundLastDistance = (Vector(previous.Position) - Vector(next.Position)).magnitude;
            if (now < rewoundNextLog) return;
            rewoundNextLog = now + 3f;
            float span = Mathf.Max(0.001f, now - rewoundSince);
            Debug.LogWarning("[PhysDiag] PHY-1 pawn " + ShortId(view.ObjectId.Value) + ": its accepted rest on this computer was replaced "
                + $"by an older MOVING state from the table ({rewoundLastDistance:0.00} m away, speed {Vector(next.Velocity).magnitude:0.00} m/s, "
                + $"spin {Vector(next.AngularVelocity).magnitude:0.0} rad/s): it moves again from there with no player action "
                + $"({rewound} time(s) in {span:0.0} s). Source: a whole table or a host correction, not this computer's physics.");
        }

        // ---------- P8A eliminated-pawn fix (owner, 2026-11-13) ----------
        // A pawn whose player is out this floor, at an accepted rest, is held still (kinematic, no gravity) at that place
        // on every computer: it cannot fall into the hole of a collapsed tile, spin, be corrected again and again, or
        // settle into a commit the host then refuses. Nothing else changes: active pawns, dice and cards keep their
        // physics, and anyone may still pick the pawn up as before (BeginHold makes it dynamic; its next accepted rest
        // holds it still again). When the player is back in (a new floor, an Undo) it gets its normal physics back.
        private bool outOfPlayRest;

        // PHY-1 REMOTE-REST: true while this piece rests here under another computer's control (see ApplyAccepted).
        private bool remoteRest;

        /// <summary>PHY-1: true while this piece rests held still because another computer's player controls it.</summary>
        public bool IsRemoteRest => remoteRest;

        /// <summary>P8A: true while this pawn rests out of play (held still at its accepted place).</summary>
        public bool IsRestingOutOfPlay => outOfPlayRest;

        private bool WantsOutOfPlayRest(PhysicalObjectState state) =>
            view is PawnView
            && OutOfPlayRest.Wants(
                true,
                authority.IsPieceOutOfPlay(view.ObjectId),
                held,
                userActionActive || compoundActionActive,
                !view.BoundState.ContainerId.IsEmpty,
                state);

        // The player went out or came back without the pawn's accepted state changing: apply its state again.
        private void RefreshOutOfPlayRest()
        {
            if (!(view is PawnView) || held || body == null || !OwnsLooseTransform) return;
            if (WantsOutOfPlayRest(view.BoundState.PhysicalState) == outOfPlayRest) return;
            applied = null;
            ApplyAccepted();
            Debug.Log($"[Physics] Pawn {ShortId(view.ObjectId.Value)} {(outOfPlayRest ? "rests out of play: held still at its accepted place" : "is back in play: normal physics")}.");
        }

        // The LAST 8 hex digits: table pieces' ids share their first digits (they differ at the end).
        private static string ShortId(Guid value) => value.ToString("N").Substring(24);

        private static string Fmt(Vector3 v) => $"({v.x:0.000}, {v.y:0.000}, {v.z:0.000})";

        // A body that woke without anyone moving it, still within a centimetre and about a degree of the resting state
        // this table accepted for it. Anything larger (a real push, a fall, a throw) is a move and is committed as before.
        private bool IsRestingJitter()
        {
            if (applied == null || userActionActive || compoundActionActive || held) return false;
            if (applied.Mode != PhysicalObjectMode.Sleeping && applied.Mode != PhysicalObjectMode.SleepingUnresolved) return false;
            if ((body.position - Vector(applied.Position)).sqrMagnitude > 0.01f * 0.01f) return false;
            return Quaternion.Angle(body.rotation, Rotation(applied.Rotation)) <= 1f;
        }

        // P7 (found live, 2026-11-08): a game pawn the table put down on its tile was knocked metres away when the rule
        // steps laid the floor out again (a collapse, then the next round), and the game read that pawn as off its tile.
        // A pawn moves when a player moves it or when the table moves it; woken at rest with neither, it goes back.
        private bool IsKnockedFromRest()
        {
            if (!(view is PawnView) || applied == null || userActionActive || compoundActionActive || held) return false;
            return applied.Mode == PhysicalObjectMode.Sleeping || applied.Mode == PhysicalObjectMode.SleepingUnresolved;
        }

        private int knockedPawnSnaps;
        public int KnockedPawnSnaps => knockedPawnSnaps;

        /// <summary>
        /// P7 (s154): a player's throw on another computer, accepted on this computer (the authority) and shown here at
        /// rest. It is that player's real roll, so a game waiting for a roll counts it as one.
        /// </summary>
        public void CountAcceptedRemoteRoll() => PlayerRolls++;

        public bool IsHeld => held;

        /// <summary>B07: lying still on the table (not held, not moving): a carried piece passes over it.</summary>
        internal bool IsAtRest
        {
            get
            {
                if (held || view == null || !view.IsBound || view.BoundState == null) return false;
                PhysicalObjectState state = view.BoundState.PhysicalState;
                return state == null
                    || state.Mode == PhysicalObjectMode.Sleeping
                    || state.Mode == PhysicalObjectMode.SleepingUnresolved;
            }
        }

        /// <summary>MP-2: the player whose computer simulates and commits this piece.</summary>
        public PlayerId Controller => actor;

        /// <summary>
        /// R5: let go and still moving under this computer's physics: its accepted state is Dynamic, it has a
        /// controller, and the body is simulated here (not held, not gliding, not held still).
        /// </summary>
        internal bool IsMovingFree =>
            !held && !gliding && body != null && !body.isKinematic && applied != null
            && applied.Mode == PhysicalObjectMode.Dynamic && !applied.ControllingPlayerId.IsEmpty
            && applied.ControllingPlayerId == actor
            && view != null && view.IsBound && ReferenceEquals(applied, view.BoundState.PhysicalState);

        public bool IsGliding => gliding;

        /// <summary>POL-5: 0..1, how hard a shaken die wobbles (Shift held = 1).</summary>
        public float ShakeStrength
        {
            get => shakeStrength;
            set => shakeStrength = Mathf.Clamp01(value);
        }

        /// <summary>
        /// UX-1, dice shake: while a held die is shaken it rattles in the hand (a quick wobble on top of the carry
        /// turn), and when it is let go it leaves with a fresh tumble, so the roll is a real one. Ends on release.
        /// </summary>
        public bool Shaking
        {
            get => shaking;
            set => shaking = value && held && view is DieView;
        }
        public bool OwnsLooseTransform => view != null && view.IsBound && view.BoundState.ContainerId.IsEmpty;
        public Rigidbody Body => body;
        public TableCoordinate LayoutCoordinate => authority.Surfaces.Coordinate(body.position);
        public Collider PhysicalCollider
        {
            get
            {
                if (physicalCollider != null) return physicalCollider;
                foreach (Collider candidate in GetComponents<Collider>()) if (candidate.enabled) return candidate;
                foreach (Collider candidate in GetComponentsInChildren<Collider>(true)) if (candidate.enabled) return candidate;
                return null;
            }
        }

        internal void Initialize(TabletopObjectView view, LocalPhysicalObjectAuthority authority)
        {
            this.view = view; this.authority = authority;
            profile = authority.InteractionConfig.ResolveProfile(view.BoundState.Kind);
            releaseMotion = new PhysicalReleaseMotion(authority.InteractionConfig);
            held = false;
            applied = null;
            grabOrigin = null;
            userActionActive = false;
            compoundActionActive = false;
            hasPointerAnchor = false;
            hasSupportHeight = false;
            heldWithoutSupport = false;
            supportReentry = false;
            hasHeldTarget = false;
            containedPickupLift = 0f;
            gentlePlacementIntent = 0f;
            orientationRecoveryResumeTime = 0f;
            deliberateRotationPending = false;
            restTimer = 0f;
            cockedNudges = 0;
            frozenAfterRecovery = false;
            hasReleasePose = false;
            hasSettledPose = false;
            hasHeldPose = false;
            missingRecoveryPoseReported = false;
            remoteFollowing = false; // R5
            remotePoses?.Reset();
            if (PhysicalCollider == null) throw new InvalidOperationException("Loose physics requires an enabled collider on the wrapper or its visual child.");
            physicalCollider = PhysicalCollider;
            if (physicalCollider.sharedMaterial == null)
                physicalCollider.sharedMaterial = TabletopPhysicsSettings.MaterialFor(view is DieView);
            body = GetComponent<Rigidbody>();
            if (body == null) body = gameObject.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
            RestoreProfilePhysics();
            containedSmoothingSuspended = false;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = view is DieView
                ? CollisionDetectionMode.ContinuousDynamic
                : CollisionDetectionMode.ContinuousSpeculative;
            body.maxAngularVelocity = Tune.MaxAngularVelocity;
            body.solverIterations = Tune.SolverIterations;
            body.solverVelocityIterations = Tune.SolverVelocityIterations;
            actor = authority.Actor;
            RefreshRecoveryHeight();
            Synchronize();
            if (OwnsLooseTransform && applied != null) RecordSettledPose(body.position, body.rotation);
        }

        public void ApplyAccepted()
        {
            if (body == null || !view.IsBound) return;
            if (!OwnsLooseTransform) { DisableForContainer(); return; }
            RestoreContainedSmoothing();
            PhysicalObjectState state = view.BoundState.PhysicalState;
            if (state == null || ReferenceEquals(state, applied)) return;
            NoteRewound(applied, state); // PHY-1 diagnostics: a resting pawn of ours sent moving again by the table
            bool stateHeld = state.Mode == PhysicalObjectMode.Held;
            // HOLD-RESTORE (live test, 2026-11-06): online, a hold by this computer's own player can arrive in a whole
            // table while no pointer here holds the piece (the host kept the pick-up of a move it then refused, and sent
            // its table back). Taken as a hold, the next drag skipped BeginHold, so that move was never recorded as a
            // step and the game never checked its landing. It is not a hold here: the piece settles where it is, and its
            // resting state goes to the host as usual (which also ends the hold there).
            if (stateHeld && !held && !userActionActive && !compoundActionActive
                && authority.IsLocalPlayer != null && authority.IsLocalPlayer(state.ControllingPlayerId))
            {
                stateHeld = false;
            }
            bool sampleDeliberateRotation = held && stateHeld && deliberateRotationPending;
            bool preserveHeldAnchor = held && hasPointerAnchor;
            Vector3 heldAnchorWorld = preserveHeldAnchor ? GrabAnchorWorld() : Vector3.zero;
            // R5: a piece in another computer's hand or flight is shown from its streamed poses, not from this accepted
            // state: a later Held state (a turn in the hand), the release and the 0.25 s checkpoints do not move it here
            // (they only say where to go if the poses stop). A hold's beginning and a first application are placed
            // as before.
            bool remoteMove = WantsRemoteFollow(state, stateHeld);
            bool keepShownPose = remoteMove && applied != null && (remoteFollowing || !stateHeld);
            // R5 (work item 5): the accepted rest of a piece that was shown from another computer's poses is not
            // jumped to: the piece eases there from where it is shown (the glide below, ~0.15 s). Everything else is
            // placed as before: this computer's own pieces, a hold's beginning, a rest that follows a rest, an
            // out-of-play pawn, and a rest too far from the shown place to be the end of that movement.
            bool easeToRest = remoteFollowing && !remoteMove && !authority.ControlsHere(state)
                && (state.Mode == PhysicalObjectMode.Sleeping || state.Mode == PhysicalObjectMode.SleepingUnresolved)
                && !authority.IsPieceOutOfPlay(view.ObjectId)
                && (Vector(state.Position) - body.position).sqrMagnitude <= RemoteRestEaseMaxDistance * RemoteRestEaseMaxDistance;
            Vector3 shownPosition = body.position;
            Quaternion shownRotation = body.rotation;
            if ((!stateHeld && !held && !keepShownPose) || easeToRest) NoteRemoteSnap(state, easeToRest); // NET-DIAG (doc 37 R1), before the jump below
            int diagFaceBefore = DiagDieFaceBeforeRest(state); // M0 NET-DIAG: -1 unless a die comes to rest here (diagnostics on)
            applied = state;
            if (gliding && body != null) body.detectCollisions = glideRestoreCollisions; // P7 (s158): see GlideFrom
            gliding = false; // a newly accepted pose wins over a running glide
            actor = state.ControllingPlayerId;
            if (state.Mode != PhysicalObjectMode.Sleeping && state.Mode != PhysicalObjectMode.SleepingUnresolved)
                frozenAfterRecovery = false;
            if (!keepShownPose) // R5
            {
                body.position = Vector(state.Position);
                body.rotation = Rotation(state.Rotation);
            }
            if (sampleDeliberateRotation)
            {
                releaseMotion.SampleDeliberateRotation(body.rotation, Time.unscaledTime);
            }
            deliberateRotationPending = false;
            if (preserveHeldAnchor && stateHeld)
            {
                body.position = heldAnchorWorld - RotatedGrabAnchor(body.rotation);
            }
            if (stateHeld)
            {
                carryOrientationTarget = ResolveCarryOrientation();
                heldBaseRotation = body.rotation;
            }
            if (!keepShownPose) transform.SetPositionAndRotation(body.position, body.rotation); // R5
            if (diagFaceBefore >= 0) NoteDieRest(state, diagFaceBefore); // M0 NET-DIAG
            held = stateHeld;

            // TTS-FEEL: held bodies stay DYNAMIC (gravity off). Only user-locked objects are kinematic.
            // P8A eliminated-pawn fix: a pawn out of play that rests is held still at its accepted place (see OutOfPlayRest).
            bool locked = view.BoundState.IsUserLocked;
            outOfPlayRest = !held && WantsOutOfPlayRest(state);
            // PHY-1 REMOTE-REST (doc 15, "one physics owner per piece"): a resting piece another computer's player
            // controls is not simulated here. Only its controller commits it, so a local nudge could only be snapped
            // back (the pawn correction loop, ~140 a second) or refused (the "Commit refused" spam). It is held still at
            // the accepted resting place; a moving state from its controller is shown from that computer's poses (R5,
            // below), and picking it up here makes it dynamic again (BeginHold).
            remoteRest = !held && !locked && authority != null && !authority.ControlsHere(state)
                && (state.Mode == PhysicalObjectMode.Sleeping || state.Mode == PhysicalObjectMode.SleepingUnresolved);
            // R5: so is a moving piece another computer's player controls: it is moved to that computer's streamed poses
            // (StepRemoteFollow), never simulated here. Kinematic, so nothing here can push it off what its player sees.
            body.isKinematic = locked || frozenAfterRecovery || outOfPlayRest || remoteRest || remoteMove;
            body.useGravity = !held && !locked && !frozenAfterRecovery && !outOfPlayRest && !remoteRest && !remoteMove;
            body.detectCollisions = true;
            if (held) ApplyHeldPhysics(); else RestoreProfilePhysics();
            if (remoteMove) BeginRemoteFollow(state); else EndRemoteFollow(); // R5
            authority?.RefreshRemoteContacts(this); // review W3: nothing to do unless some piece is shown from remote poses
            if (!body.isKinematic)
            {
                if (!held)
                {
                    body.linearVelocity = Vector(state.Velocity);
                    body.angularVelocity = Vector(state.AngularVelocity);
                    if (state.Mode == PhysicalObjectMode.Sleeping || state.Mode == PhysicalObjectMode.SleepingUnresolved)
                        body.Sleep();
                    else body.WakeUp();
                }
                else body.WakeUp(); // FixedUpdate owns held velocities
            }
            dynamicFrames = 0;
            restTimer = 0f;
            RecordAcceptedPose(state);
            // R5 (work item 5): the accepted rest is applied (state, body, contacts); only the picture eases onto it.
            if (easeToRest) GlideFrom(shownPosition, shownRotation, RemoteRestEaseSeconds, 0f);
        }

        // NET-DIAG (doc 37 R1, test-only use): how far a piece that was moving here under another computer's control jumps
        // when that computer's accepted state lands, and whether a die resting here showed another face than the one its
        // controller reported. Counted only at those events; read and cleared by the [NetDiag] table line.
        private static int remoteSnaps;
        private static float remoteSnapSum;
        private static float remoteSnapLargest;
        private static int remoteFaceChanges;
        // R5: rests of another computer's piece that were eased onto (not jumped to), and how far the picture was off.
        private static int remoteEases;
        private static float remoteEaseSum;
        private static float remoteEaseLargest;

        private void NoteRemoteSnap(PhysicalObjectState state, bool eased)
        {
            if (body == null || authority == null || applied == null
                || (applied.Mode != PhysicalObjectMode.Dynamic && !eased)
                || authority.ControlsHere(state))
            {
                return;
            }

            float jump = Vector3.Distance(body.position, Vector(state.Position));
            if (eased)
            {
                remoteEases++;
                remoteEaseSum += jump;
                if (jump > remoteEaseLargest) remoteEaseLargest = jump;
            }
            else if (jump >= ConsoleCards.Application.Authority.NetDiagnosticsSwitch.LargeCorrectionUnits
                && ConsoleCards.Application.Authority.NetDiagnosticsSwitch.Enabled)
            {
                // M0 (doc 37 §11 D): one line per large correction, with the piece as it was here and as it was accepted.
                Debug.Log($"[NetDiag] large correction: {view.GetType().Name.Replace("View", string.Empty)} {DiagShortId()} jumped {jump:0.00} units, "
                    + $"tick {ConsoleCards.Application.Authority.NetDiagnosticsSwitch.Tick}, frame {Time.frameCount}; "
                    + $"here {applied.Mode} at {body.position} v {body.linearVelocity} w {body.angularVelocity} "
                    + $"(kinematic {body.isKinematic}, gravity {body.useGravity}, sleeping {body.IsSleeping()}, {body.interpolation}, parent '{(transform.parent != null ? transform.parent.name : "none")}'); "
                    + $"accepted {state.Mode} at {Vector(state.Position)} v {Vector(state.Velocity)} w {Vector(state.AngularVelocity)}, "
                    + $"revision {view.BoundState.PhysicalRevision}, controller here {(authority.ControlsHere(state) ? "yes" : "no")}.");
            }

            if (!eased)
            {
                remoteSnaps++;
                remoteSnapSum += jump;
                if (jump > remoteSnapLargest) remoteSnapLargest = jump;
            }

            if (state.Mode == PhysicalObjectMode.Sleeping && view is DieView die && die.DieState != null
                && die.TryResolvePhysicalValue(out int shownHere) && shownHere != die.DieState.CurrentValue)
            {
                remoteFaceChanges++;
            }
        }

        // M0 NET-DIAG (doc 37 §11 A): a die's face as this computer's own physics shows it, just before a resting state
        // lands here; -1 when diagnostics are off, this is not a die, or the die was already at rest.
        private int DiagDieFaceBeforeRest(PhysicalObjectState state)
        {
            if (!ConsoleCards.Application.Authority.NetDiagnosticsSwitch.Enabled || !(view is DieView die) || die.DieState == null
                || (state.Mode != PhysicalObjectMode.Sleeping && state.Mode != PhysicalObjectMode.SleepingUnresolved)
                || (applied != null && (applied.Mode == PhysicalObjectMode.Sleeping || applied.Mode == PhysicalObjectMode.SleepingUnresolved)))
            {
                return -1;
            }

            return die.TryResolvePhysicalValue(out int face) ? face : 0;
        }

        // One line per die coming to rest, on every computer: the value the table holds, the face this computer's physics
        // showed before the accepted pose, the face the accepted pose shows, and who controls it. Compare by id + revision.
        private void NoteDieRest(PhysicalObjectState state, int faceBefore)
        {
            if (!(view is DieView die) || die.DieState == null) return;
            int faceAfter = die.TryResolvePhysicalValue(out int shown) ? shown : 0;
            int value = die.DieState.CurrentValue;
            bool local = authority != null && authority.ControlsHere(state);
            Debug.Log($"[NetDiag] die {DiagShortId()} (d{die.DieState.SideCount}) at rest ({state.Mode}): table value {value}, "
                + $"face here before {(faceBefore > 0 ? faceBefore.ToString() : "?")}, face shown {(faceAfter > 0 ? faceAfter.ToString() : "?")}, "
                + $"thrown {(local ? "here" : "on another computer")}, revision {view.BoundState.PhysicalRevision}, "
                + $"tick {ConsoleCards.Application.Authority.NetDiagnosticsSwitch.Tick}"
                + (faceAfter > 0 && faceAfter != value ? " — FACE DIFFERS FROM VALUE" : string.Empty) + ".");
        }

        private string DiagShortId() => view != null && view.IsBound ? view.ObjectId.Value.ToString("N").Substring(24) : "?";

        /// <summary>R5 NET-DIAG: rests of other computers' pieces eased onto since the last call, and late poses dropped.</summary>
        internal static void TakeRemoteEaseStats(out int eases, out float average, out float largest, out int posesDropped)
        {
            eases = remoteEases;
            average = remoteEases > 0 ? remoteEaseSum / remoteEases : 0f;
            largest = remoteEaseLargest;
            posesDropped = remotePosesDropped;
            remoteEases = 0;
            remoteEaseSum = remoteEaseLargest = 0f;
            remotePosesDropped = 0;
        }

        internal static void TakeRemoteSnapStats(out int snaps, out float average, out float largest, out int faceChanges)
        {
            snaps = remoteSnaps;
            average = remoteSnaps > 0 ? remoteSnapSum / remoteSnaps : 0f;
            largest = remoteSnapLargest;
            faceChanges = remoteFaceChanges;
            remoteSnaps = 0;
            remoteSnapSum = remoteSnapLargest = 0f;
            remoteFaceChanges = 0;
        }

        public void DisableForContainer()
        {
            if (body == null) return;
            held = false;
            authority?.SetCarryCollisions(this, false); // B07
            EndRemoteFollow(); // R5
            hasPointerAnchor = false;
            hasSupportHeight = false;
            heldWithoutSupport = false;
            supportReentry = false;
            hasHeldTarget = false;
            containedPickupLift = 0f;
            gentlePlacementIntent = 0f;
            deliberateRotationPending = false;
            frozenAfterRecovery = false;
            body.isKinematic = true;
            body.useGravity = false;
            RestoreProfilePhysics();
            // Retain raycast selection colliders, but exclude contained pieces from dynamic contacts.
            authority.SetContainedCollisions(this, true);
            SuspendContainedSmoothing();
            applied = null;
        }

        private void SuspendContainedSmoothing()
        {
            // DisableForContainer runs every frame for contained pieces; cache the real value only once.
            if (containedSmoothingSuspended || body == null) return;
            containedSmoothingRestore = body.interpolation;
            body.interpolation = RigidbodyInterpolation.None;
            containedSmoothingSuspended = true;
        }

        private void RestoreContainedSmoothing()
        {
            if (!containedSmoothingSuspended || body == null) return;
            body.interpolation = containedSmoothingRestore;
            containedSmoothingSuspended = false;
        }

        public bool BeginHold()
        {
            if (held) return true;
            if (authority.IsHeldElsewhere(view.BoundState.PhysicalState)) return false; // MP-2: another player holds it
            if (gliding) EndGlide();
            carryRaise = 0f;
            actor = authority.Actor;
            grabOrigin = view.BoundState.PhysicalState;
            userActionActive = true;
            compoundActionActive = false;
            if (OwnsLooseTransform && !Commit(
                    Capture(PhysicalObjectMode.Held),
                    null,
                    AuthoritativeActionRecordMode.Intermediate))
            {
                userActionActive = false;
                return false;
            }
            held = true;
            frozenAfterRecovery = false;
            remoteRest = false; // PHY-1: picked up here, it moves here
            EndRemoteFollow(); // R5: taken out of another player's throw, it is this computer's piece now

            // Contained cards are positioned by presentation (transform) while kinematic; make sure the
            // physics pose matches the visible pose before the body becomes dynamic.
            if (!OwnsLooseTransform)
            {
                body.position = transform.position;
                body.rotation = transform.rotation;
                Physics.SyncTransforms();
            }

            // A contained card regains its smoothing before its first physics step as a held body.
            RestoreContainedSmoothing();
            // TTS-FEEL: dynamic held body, gravity off, real collisions.
            body.isKinematic = false;
            body.useGravity = false;
            body.detectCollisions = true;
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            ApplyHeldPhysics();
            body.WakeUp();

            authority.SetContainedCollisions(this, false);
            authority.SetCarryCollisions(this, true); // B07: no shoving resting pieces while carried
            authority.StopAnimation(transform);
            pickupPosition = body.position;
            pickupRotation = body.rotation;
            carryOrientationTarget = ResolveCarryOrientation();
            heldBaseRotation = body.rotation;
            heldTargetPosition = body.position;
            hasHeldTarget = false;
            lastAnchorHeight = hasPointerAnchor ? GrabAnchorWorld().y : body.position.y;
            pickupStartTime = Time.unscaledTime;
            pickupStartBottomHeight = PhysicalCollider != null
                ? PhysicalCollider.bounds.min.y
                : body.position.y;
            containedPickupLift = 0f;
            hasSupportHeight = false;
            heldWithoutSupport = false;
            supportReentry = false;
            currentClearance = profile.HeldClearance;
            gentlePlacementIntent = 0f;
            orientationRecoveryResumeTime = 0f;
            deliberateRotationPending = false;
            restTimer = 0f;
            cockedNudges = 0;
            releaseMotion.Reset();
            return true;
        }

        /// <summary>
        /// MP-2: another computer's player carries this piece (or, R5, threw it and it still flies): a pose they
        /// streamed for it (twenty a second) is kept for showing. False when this piece is not following another
        /// computer, or when the pose is older than one already taken.
        /// </summary>
        internal bool FollowRemote(PlayerId sender, uint sequence, uint timeMs, Vector3 position, Quaternion rotation, Vector3 velocity)
        {
            if (!remoteFollowing || body == null || remotePoses == null) return false;
            // Review W1: a pose of the player who moved this piece BEFORE (it was thrown, then another player took it)
            // can arrive after the new controller's state. It is not this stream's: its numbers and clock are another
            // computer's, and taking it made every pose of the new controller look late.
            if (sender != remoteFollowFrom)
            {
                remotePosesDropped++;
                return false;
            }

            if (!remotePoses.Add(sequence, timeMs, Time.fixedUnscaledTimeAsDouble, position, rotation, velocity))
            {
                remotePosesDropped++;
                return false;
            }

            return true;
        }

        // ---------- R5: a moving piece another computer's player controls (owner decisions D1, D12) ----------
        // CONTACT RULE (work item 7; the conservative choice, no claiming of knocked pieces): on every computer a piece
        // is moved by physics only if this computer's player controls it.
        //   - Another player's piece at rest is solid here (kinematic, PHY-1 REMOTE-REST): this player's thrown die
        //     bounces off it and it does not move, here or anywhere. Nothing is left moved on one screen only.
        //   - Another player's piece in a hand or in flight is only shown here and passes through the loose pieces
        //     (SetRemoteCollisions): what it hit was decided on its own player's computer.
        //   - This player's own resting pieces hit by this player's own throw move, are streamed and are committed by
        //     this computer as before (a pawn knocked with no player action still goes back: IsKnockedFromRest).
        // So a throw never has to take over a piece another player controls, and the host never has to refuse one.
        // The computer of the player who holds or threw a piece simulates it, exactly as before, and streams its pose.
        // Every other computer only SHOWS it: the body is held kinematic (no gravity, no simulation here) and moved in
        // FixedUpdate to the streamed poses, about a tenth of a second behind, between the two poses around that
        // moment (RemotePoseBuffer). Nothing of this runs for a piece this computer controls, or offline / hot-seat
        // (IsLocalPlayer is null there), so the holder's own feel is untouched.
        private const float RemoteBlendInSeconds = 0.15f;   // a piece that starts following eases onto the stream
        private const float RemoteFallbackRate = 12f;       // 1/s: towards the accepted state while no poses come
        private const float RemoteRestEaseSeconds = 0.15f;  // onto the accepted rest from where the piece was shown
        private const float RemoteRestEaseMaxDistance = 3f; // further than this is not the end of that movement: placed

        private RemotePoseBuffer remotePoses;   // made once, the first time this piece follows another computer
        private bool remoteFollowing;
        private PlayerId remoteFollowFrom;
        private double remoteFollowSince;
        private Vector3 remoteFallbackPosition;     // the latest accepted moving state: shown while no poses come
        private Quaternion remoteFallbackRotation;
        private double remoteFallbackAt;
        private static int remotePosesDropped;
        // A piece shown this way touches nothing here, so it would land without a sound: a sudden stop of its fall in
        // the shown motion is reported as an impact (sounds and the landing puff), as a simulated landing is.
        private const float RemoteImpactFallSpeed = 0.5f;   // falling at least this fast before…
        private const float RemoteImpactMinChange = 3f;     // …and losing this much downward speed in one step (gravity alone: ~1.5)
        private bool remoteHasShownVelocity;
        private Vector3 remoteShownVelocity;
        private bool remoteOnStream; // the last step showed a streamed pose (not the accepted state while poses were missing)

        /// <summary>R5: true while this piece is shown from another computer's streamed poses (not simulated here).</summary>
        public bool IsFollowingRemote => remoteFollowing;

        // Online only, and only a piece in a hand or in flight that another computer's player controls.
        private bool WantsRemoteFollow(PhysicalObjectState state, bool stateHeld) =>
            authority != null && authority.IsLocalPlayer != null && state != null && !view.BoundState.IsUserLocked
            && (stateHeld || state.Mode == PhysicalObjectMode.Dynamic) && !authority.ControlsHere(state);

        private void BeginRemoteFollow(PhysicalObjectState state)
        {
            if (remotePoses == null) remotePoses = new RemotePoseBuffer();
            double now = Time.fixedUnscaledTimeAsDouble;
            bool started = false;
            if (!remoteFollowing || remoteFollowFrom != state.ControllingPlayerId)
            {
                // Every follow starts with nothing known of its sender (review W1): another computer numbers and times
                // its poses its own way, and the same one may have started again (a rejoin) since it last moved this.
                remotePoses.Reset();
                remoteFollowSince = now;
                remoteOnStream = false;
                remoteHasShownVelocity = false;
                started = true;
            }

            remoteFollowing = true;
            authority.SetRemoteCollisions(this, true); // work item 4: it shoves nothing on this computer
            if (started) WakeBodiesTouching(); // review R2
            remoteFollowFrom = state.ControllingPlayerId;
            remoteFallbackPosition = Vector(state.Position);
            remoteFallbackRotation = Rotation(state.Rotation);
            remoteFallbackAt = now;
        }

        private void EndRemoteFollow()
        {
            if (!remoteFollowing) return;
            remoteFollowing = false;
            remotePoses?.Clear();
            authority?.SetRemoteCollisions(this, false);
        }

        // Review R2: switching contacts off does not wake a sleeping body, so a piece asleep ON this one (a die on a card
        // another computer picks up) would stay in the air. What touches this piece when the follow begins is woken
        // once; it then falls or stays by its own physics. Event-time only, shared buffer, no allocation.
        private void WakeBodiesTouching()
        {
            if (physicalCollider == null) return;
            Bounds bounds = physicalCollider.bounds;
            int count = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents + (Vector3.one * 0.05f), recoveryOverlapBuffer,
                Quaternion.identity, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Rigidbody other = recoveryOverlapBuffer[i] != null ? recoveryOverlapBuffer[i].attachedRigidbody : null;
                if (other != null && other != body && !other.isKinematic) other.WakeUp();
            }
        }

        /// <summary>Review R1: how long (seconds) nothing has come for this followed piece: no pose and no accepted state. 0 when not followed.</summary>
        internal double RemoteSilence(double now)
        {
            if (!remoteFollowing) return 0d;
            double last = remotePoses != null && remotePoses.LastArrival > remoteFallbackAt ? remotePoses.LastArrival : remoteFallbackAt;
            return now - last;
        }

        /// <summary>
        /// Review R1 (host): the computer that moved this piece has gone silent. This computer's player takes it where it
        /// is shown, with no speed: one Dynamic commit through the door (no Undo step), after which it is an ordinary
        /// piece of this computer: it falls, rests and is committed by the usual settle. False when the table refuses.
        /// </summary>
        internal bool TakeOverFromRemote()
        {
            if (!remoteFollowing || held || body == null || !OwnsLooseTransform) return false;
            PlayerId previous = actor;
            actor = authority.Actor;
            userActionActive = false;
            compoundActionActive = false;
            if (!Commit(State(body.position, body.rotation, Vector3.zero, Vector3.zero, PhysicalObjectMode.Dynamic, actor),
                    null, AuthoritativeActionRecordMode.None))
            {
                actor = previous;
                return false;
            }

            cockedNudges = 0;
            applied = null;
            ApplyAccepted(); // this computer controls it now: the follow ends, the body is dynamic with gravity
            return true;
        }

        // FixedUpdate, kinematic body: no allocation, no simulation. MovePosition keeps the body's own smoothing
        // between physics steps, as the glide does.
        private void StepRemoteFollow()
        {
            if (body == null || !body.isKinematic || remotePoses == null) return;
            double now = Time.fixedUnscaledTimeAsDouble;
            Vector3 position = remoteFallbackPosition;
            Quaternion rotation = remoteFallbackRotation;
            // Poses that stopped coming while accepted states still do (a lost stream): the accepted state is shown.
            bool streamed = remotePoses.Count > 0
                && remotePoses.LastArrival + RemotePoseBuffer.SilentSeconds >= remoteFallbackAt
                && remotePoses.TrySample(now, out position, out rotation);
            bool streamedNow = streamed;
            if (!streamed)
            {
                float k = 1f - Mathf.Exp(-RemoteFallbackRate * Time.fixedDeltaTime);
                position = Vector3.Lerp(body.position, remoteFallbackPosition, k);
                rotation = Quaternion.Slerp(body.rotation, remoteFallbackRotation, k);
            }
            else
            {
                // Review W2: the ease onto the stream starts whenever the stream is taken up (the follow's first pose,
                // and again after poses were missing and the accepted state was shown meanwhile), not once per follow.
                if (!remoteOnStream) remoteFollowSince = now;
                float blend = (float)(now - remoteFollowSince) / RemoteBlendInSeconds;
                if (blend < 1f)
                {
                    float k = Mathf.Lerp(0.25f, 1f, Mathf.Clamp01(blend));
                    position = Vector3.Lerp(body.position, position, k);
                    rotation = Quaternion.Slerp(body.rotation, rotation, k);
                    remoteOnStream = true;
                    streamed = false; // easing on: not the piece's own motion yet
                }
                else
                {
                    remoteOnStream = true;
                    // Review W5a: only motion read BETWEEN two poses is the piece's own. Past the newest pose (a stall)
                    // the shown speed drops because the carrying-on stops, which is no landing.
                    streamed = remotePoses.LastSampleBetweenPoses;
                }
            }

            if (!streamedNow) remoteOnStream = false;
            Vector3 shownVelocity = (position - body.position) / Mathf.Max(0.0001f, Time.fixedDeltaTime);
            if (streamed && !held && remoteHasShownVelocity && Impact != null
                && remoteShownVelocity.y < -RemoteImpactFallSpeed
                && shownVelocity.y - remoteShownVelocity.y > RemoteImpactMinChange)
            {
                Impact(this, (shownVelocity - remoteShownVelocity).magnitude, position);
            }

            remoteHasShownVelocity = streamed;
            remoteShownVelocity = shownVelocity;

            body.MovePosition(position);
            body.MoveRotation(rotation);
        }

        internal void PreparePointerAnchor(Vector2 screenPosition)
        {
            if (body == null)
            {
                return;
            }

            InitializePointerAnchor(screenPosition);
        }

        /// <summary>
        /// Update-time: compute where the grabbed point should be. Does NOT move the body.
        /// FixedUpdate chases heldTargetPosition / heldBaseRotation with velocities.
        /// </summary>
        public void Follow(Vector2 screenPosition)
        {
            if (!held && !BeginHold()) return;
            if (!hasPointerAnchor) InitializePointerAnchor(screenPosition);

            float deltaTime = Time.unscaledDeltaTime;
            UpdateHeldBaseRotation(deltaTime);

            // TTS-FEEL: intersect the cursor ray with a HORIZONTAL plane at the grabbed point's height.
            // (Camera-parallel projection drifts from the cursor whenever Y changes.)
            Vector2 anchoredScreenPosition = screenPosition + grabScreenOffset;
            Vector3 targetAnchor = ProjectScreenToHeight(anchoredScreenPosition, lastAnchorHeight);
            Vector3 target = targetAnchor - RotatedGrabAnchor(body.rotation);

            Vector3 sampledAngularVelocity = releaseMotion.GetAngularRelease(Time.unscaledTime);
            Vector3 sampledLinearVelocity = releaseMotion.GetLinearRelease(Time.unscaledTime);
            gentlePlacementIntent = profile.ResolveGentlePlacementIntent(
                sampledLinearVelocity,
                sampledAngularVelocity);

            bool hasSupport = TryResolveSupportHeight(target, out float supportHeight);
            if (hasSupport)
            {
                // Known issue fixed (2026-10-20): a piece carried in from off the table (hovering where nothing was
                // under it) used to drop about 2 units at once when its centre crossed the edge. It now starts from the
                // height it is at and eases down onto the table.
                if (!hasSupportHeight) supportReentry = false;
                if (heldWithoutSupport)
                {
                    heldWithoutSupport = false;
                    float currentBottom = target.y - carryRaise - RootHeightAboveBottom() - currentClearance;
                    if (currentBottom > supportHeight + 0.01f)
                    {
                        hasSupportHeight = true;
                        smoothedSupportHeight = currentBottom;
                        supportReentry = true;
                    }
                }

                if (supportReentry)
                {
                    smoothedSupportHeight = SmoothValue(smoothedSupportHeight, supportHeight, Tune.ReenterDescentSeconds, deltaTime);
                    if (smoothedSupportHeight - supportHeight <= 0.01f) supportReentry = false;
                }
                else
                {
                    smoothedSupportHeight = SmoothSupportHeight(supportHeight, deltaTime);
                }

                float pickupProgress = PickupProgress();
                float targetClearance = pickupProgress < 1f
                    ? profile.HeldClearance
                    : Mathf.Lerp(
                        profile.HeldClearance,
                        profile.GentlePlacementClearance,
                        gentlePlacementIntent);
                float clearanceResponse = targetClearance > currentClearance
                    ? profile.SupportHeightResponseSeconds
                    : profile.GentlePlacementDescentResponseSeconds;
                currentClearance = SmoothValue(
                    currentClearance,
                    targetClearance,
                    clearanceResponse,
                    deltaTime);

                float targetBottomHeight = smoothedSupportHeight + currentClearance;
                float easedPickup = Mathf.SmoothStep(0f, 1f, pickupProgress);
                float bottomHeight = pickupProgress < 1f
                    ? Mathf.Lerp(
                        pickupStartBottomHeight,
                        Mathf.Max(pickupStartBottomHeight, targetBottomHeight),
                        easedPickup)
                    : targetBottomHeight;
                target.y = bottomHeight + RootHeightAboveBottom();
            }
            else
            {
                // Nothing under a loose piece (off the table): remembered for when it comes back over. A card taken from
                // a hand or pile keeps its own lift, as before.
                if (containedPickupLift > 0f) target.y += containedPickupLift * Mathf.SmoothStep(0f, 1f, PickupProgress());
                else heldWithoutSupport = true;
            }

            target.y += carryRaise; // POL-1: raised with the wheel
            Vector3 next = ResolveDirectCarryPosition(target, deltaTime);
            lastAnchorHeight = next.y + RotatedGrabAnchor(body.rotation).y;
            heldTargetPosition = next;
            hasHeldTarget = true;
        }

        /// <summary>TTS-FEEL: velocity-driven chase. Collisions are real; the body can shove and be blocked.</summary>
        private void FixedUpdate()
        {
            if (gliding)
            {
                StepGlide();
                return;
            }

            if (remoteFollowing)
            {
                StepRemoteFollow(); // R5: another computer's piece is shown here, not chased or simulated
                return;
            }

            if (!held || body == null || body.isKinematic || !hasHeldTarget) return;
            if (body.IsSleeping()) body.WakeUp();

            float dt = Time.fixedDeltaTime;
            float k = 1f - Mathf.Exp(-Tune.VelocitySmoothing * dt);
            float linearK = 1f - Mathf.Exp(-Tune.LinearVelocitySmoothing * dt);

            // Linear: spring-like chase toward the target.
            Vector3 desired = Vector3.ClampMagnitude(
                (heldTargetPosition - body.position) * Tune.FollowStiffness,
                Tune.MaxHeldSpeed);
            body.linearVelocity = Vector3.Lerp(body.linearVelocity, desired, linearK);

            // Angular: lean into the direction of travel on top of the carry orientation.
            Vector3 velocity = body.linearVelocity;
            Vector3 planar = new Vector3(velocity.x, 0f, velocity.z);
            float planarSpeed = planar.magnitude;
            Quaternion lean = Quaternion.identity;
            if (planarSpeed > 0.05f)
            {
                // POL-1: the lean comes from Feel Settings (it used to be switched off).
                FeelSettings feel = FeelSettings.Current;
                float tilt = Mathf.Min(planarSpeed * feel.CarryLeanPerSpeed, feel.CarryLeanMax);
                // Leading edge dips (top leans forward). Negate tilt to lean the other way.
                lean = Quaternion.AngleAxis(tilt, Vector3.Cross(Vector3.up, planar / planarSpeed));
            }

            Quaternion targetRotation = lean * heldBaseRotation;
            if (shaking)
            {
                // A fast wobble (no garbage, no random state): three out-of-step waves.
                float t = Time.fixedUnscaledTime;
                float wobble = 28f * Mathf.Lerp(0.35f, 1f, shakeStrength); // POL-5: harder shake, bigger wobble
                targetRotation = targetRotation * Quaternion.Euler(
                    Mathf.Sin(t * 47f) * wobble,
                    Mathf.Sin((t * 53f) + 1f) * wobble,
                    Mathf.Sin((t * 41f) + 2f) * wobble);
            }

            body.angularVelocity = Vector3.Lerp(
                body.angularVelocity,
                AngularVelocityTo(body.rotation, targetRotation, Tune.RotationGain, Tune.MaxHeldAngularSpeed),
                k);

            // Sample the REAL body (not the commanded target) so release velocity matches what the player saw.
            releaseMotion.SampleLinear(
                body.position + RotatedGrabAnchor(body.rotation),
                Time.fixedUnscaledTime);
        }

        internal bool BeginContainedPickup(float lift)
        {
            if (OwnsLooseTransform || !BeginHold()) return false;
            containedPickupLift = Mathf.Max(0f, lift);
            releaseMotion.Reset();
            return true;
        }

        internal bool SnapHeldPreview(Vector3 position, Quaternion rotation)
        {
            if (!held && !BeginHold()) return false;
            body.position = position;
            body.rotation = rotation;
            transform.SetPositionAndRotation(position, rotation);
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            carryOrientationTarget = rotation;
            heldBaseRotation = rotation;
            heldTargetPosition = position;
            hasHeldTarget = true;
            hasSupportHeight = false;
            heldWithoutSupport = false;
            supportReentry = false;
            deliberateRotationPending = false;
            releaseMotion.Reset();
            return true;
        }

        /// <summary>POL-1: raises (or lowers) the carried piece by this much, between its carry height and the maximum.</summary>
        internal void RaiseCarry(float delta, float maximum)
        {
            if (!held) return;
            carryRaise = Mathf.Clamp(carryRaise + delta, 0f, Mathf.Max(0f, maximum));
        }

        /// <summary>POL-2: turns the carried piece about the vertical by this many degrees (Q / E while carrying).</summary>
        internal void RotateHeld(float degrees)
        {
            if (!held || degrees == 0f) return;
            Quaternion turn = Quaternion.AngleAxis(degrees, Vector3.up);
            carryOrientationTarget = turn * carryOrientationTarget;
            heldBaseRotation = turn * heldBaseRotation;
        }

        /// <summary>
        /// POL-7: carried along with another piece (a group move): the piece is held and chases this world position,
        /// with the same lean and collisions as a piece carried by the pointer. Let go with Release (or Cancel).
        /// </summary>
        internal bool FollowWorld(Vector3 target)
        {
            if (!held && !BeginHold()) return false;
            UpdateHeldBaseRotation(Time.unscaledDeltaTime);
            heldTargetPosition = target;
            hasHeldTarget = true;
            return true;
        }

        /// <summary>
        /// POL-2: the accepted pose is already applied; the piece is shown gliding there from where it was, with a
        /// small springy overshoot, then rests. Purely visual: nothing is committed while it glides.
        /// </summary>
        internal void GlideFrom(Vector3 fromPosition, Quaternion fromRotation, float seconds, float overshoot, float delay = 0f)
        {
            if (body == null || held || seconds <= 0f) return;
            Vector3 toPosition = body.position;
            Quaternion toRotation = body.rotation;
            if ((toPosition - fromPosition).sqrMagnitude < 0.000001f && Quaternion.Angle(toRotation, fromRotation) < 0.1f)
            {
                return;
            }

            if (!gliding)
            {
                glideRestoreKinematic = body.isKinematic;
                glideRestoreCollisions = body.detectCollisions;
            }

            glideFromPosition = fromPosition;
            glideFromRotation = fromRotation;
            glideToPosition = toPosition;
            glideToRotation = toRotation;
            glideStartTime = Time.unscaledTime + Mathf.Max(0f, delay); // P-3: a queued slide waits at its start until its turn
            glideSeconds = seconds;
            glideOvershoot = Mathf.Max(0f, overshoot);
            gliding = true;
            body.isKinematic = true;
            // P7 (s158) PHYS-GLIDE root cause: a kinematic body moved by MovePosition has unlimited mass, so a tile sliding
            // to the collapsed pile across the board shoved every pawn and card on its path (live: "Game Pawn was knocked
            // from its place" right after End Floor Turn). The glide is only a picture of a move already accepted: the
            // body passes through other pieces while it glides and collides again where it lands.
            body.detectCollisions = false;
            body.position = fromPosition;
            body.rotation = fromRotation;
            transform.SetPositionAndRotation(fromPosition, fromRotation);
        }

        private void StepGlide()
        {
            float t = Mathf.Clamp01((Time.unscaledTime - glideStartTime) / Mathf.Max(0.0001f, glideSeconds));
            if (t >= 1f)
            {
                EndGlide();
                return;
            }

            // Back-out ease: past the target a little, then back (the spring), level height without overshoot.
            float s = glideOvershoot;
            float u = t - 1f;
            float e = 1f + ((s + 1f) * u * u * u) + (s * u * u);
            Vector3 position = Vector3.LerpUnclamped(glideFromPosition, glideToPosition, e);
            position.y = Mathf.Lerp(glideFromPosition.y, glideToPosition.y, t * t * (3f - (2f * t)));
            body.MovePosition(position);
            body.MoveRotation(Quaternion.SlerpUnclamped(glideFromRotation, glideToRotation, e));
        }

        private void EndGlide()
        {
            if (!gliding) return;
            gliding = false;
            if (body == null) return;
            body.position = glideToPosition;
            body.rotation = glideToRotation;
            transform.SetPositionAndRotation(glideToPosition, glideToRotation);
            body.detectCollisions = glideRestoreCollisions;
            body.isKinematic = glideRestoreKinematic;
            if (!body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                // Owner, 2026-12-24 (bought Abilities floating beside the Console, on host and guests): a new loose piece's
                // first place is Dynamic, a settling clearance above the table. Put to sleep there, it stayed in the air and
                // that floating rest was committed for everyone. Only a resting state rests where the glide ends.
                if (applied != null && applied.Mode == PhysicalObjectMode.Dynamic) body.WakeUp();
                else body.Sleep();
            }
        }

        // POL-2 / POL-8: impacts for sounds and the landing puff (each pair of loose pieces reported once).
        private void OnCollisionEnter(Collision collision)
        {
            if (Impact == null || gliding || view == null || !view.IsBound || !OwnsLooseTransform || body == null) return;
            float speed = collision.relativeVelocity.magnitude;
            if (speed <= 0.01f) return;
            Rigidbody other = collision.rigidbody;
            if (other != null
                && other.GetHashCode() < body.GetHashCode() // one report per pair (GetInstanceID is obsolete in Unity 6.5)
                && other.TryGetComponent(out PhysicalLooseObject _))
            {
                return;
            }

            Vector3 point = collision.contactCount > 0 ? collision.GetContact(0).point : body.position;
            Impact(this, speed, point);
        }

        public PhysicalObjectState ReleaseState()
        {
            Vector3 velocity = releaseMotion.GetLinearRelease(Time.unscaledTime);
            Vector3 angularVelocity = releaseMotion.GetAngularRelease(Time.unscaledTime);
            profile.ApplyRelease(ref velocity, ref angularVelocity);
            // TTS-FEEL: spin is synthesized AFTER profile clamps so a flick actually tumbles.
            angularVelocity = SynthesizeReleaseSpin(velocity, angularVelocity);
            if (shaking)
            {
                // UX-1: a shaken die leaves the hand tumbling and a little upward, like a throw from a closed fist.
                angularVelocity = Vector3.ClampMagnitude(
                    angularVelocity + (UnityEngine.Random.onUnitSphere * UnityEngine.Random.Range(18f, 32f)),
                    body.maxAngularVelocity);
                velocity.y = Mathf.Max(velocity.y, 2.5f);
                shaking = false;
            }
            hasReleasePose = true;
            releasePosition = body.position;
            releaseRotation = body.rotation;
            missingRecoveryPoseReported = false;
            if (float.IsNaN(recoveryHeight)) RefreshRecoveryHeight();
            // Use the physics pose (not the interpolated transform) so the committed pose matches the body.
            return State(body.position, body.rotation, velocity,
                angularVelocity, PhysicalObjectMode.Dynamic, actor);
        }

        public bool Release()
        {
            if (!OwnsLooseTransform) return false;
            carryRaise = 0f;
            if (!Commit(ReleaseState(), null, AuthoritativeActionRecordMode.Intermediate)) { Cancel(); return false; }
            RestoreContainedSmoothing();
            held = false;
            authority.SetCarryCollisions(this, false); // B07: contacts back once let go (a thrown die still collides)
            hasPointerAnchor = false;
            hasSupportHeight = false;
            heldWithoutSupport = false;
            supportReentry = false;
            hasHeldTarget = false;
            containedPickupLift = 0f;
            gentlePlacementIntent = 0f;
            deliberateRotationPending = false;
            RestoreProfilePhysics();
            body.isKinematic = false;
            body.useGravity = true;
            body.detectCollisions = true;
            body.linearVelocity = Vector(applied.Velocity);
            body.angularVelocity = Vector(applied.AngularVelocity);
            body.WakeUp();
            dynamicFrames = 0;
            restTimer = 0f;
            cockedNudges = 0;
            return true;
        }

        public void CaptureBeforeRotation()
        {
            if (held)
            {
                orientationRecoveryResumeTime = Time.unscaledTime + profile.OrientationRecoveryInputPauseSeconds;
                deliberateRotationPending = true;
            }
            if (!held && frozenAfterRecovery)
            {
                // Frozen pieces stay frozen while rotated in place: commit a zero-velocity sleeping state.
                if (OwnsLooseTransform) CommitFrozenPose(body.position, body.rotation,
                    userActionActive || compoundActionActive
                        ? AuthoritativeActionRecordMode.Intermediate
                        : AuthoritativeActionRecordMode.None);
                return;
            }
            if (OwnsLooseTransform) Commit(
                Capture(held ? PhysicalObjectMode.Held : PhysicalObjectMode.Dynamic),
                null,
                userActionActive || compoundActionActive
                    ? AuthoritativeActionRecordMode.Intermediate
                    : AuthoritativeActionRecordMode.None);
        }

        /// <summary>
        /// UX-1, flick: sends a loose piece sliding across the table with the given velocity (world units a second),
        /// as Roll sends a die: one Undo step once it comes to rest. A die tumbles; anything else turns a little.
        /// </summary>
        public bool Flick(Vector3 velocity, PlayerId? requestingActor = null)
        {
            if (!OwnsLooseTransform || view.BoundState.IsUserLocked || held) return false;
            RestoreContainedSmoothing();
            actor = requestingActor ?? authority.Actor;
            userActionActive = true;
            compoundActionActive = false;
            Vector3 spin = view is DieView
                ? UnityEngine.Random.onUnitSphere * UnityEngine.Random.Range(12f, 24f)
                : Vector3.up * (UnityEngine.Random.Range(-1f, 1f) * Tune.PieceYawSpinMax);
            PhysicalObjectState launch = State(
                transform.position + (Vector3.up * 0.02f),
                transform.rotation,
                velocity,
                spin,
                PhysicalObjectMode.Dynamic,
                actor);
            if (!Commit(launch, null, AuthoritativeActionRecordMode.Intermediate))
            {
                userActionActive = false;
                return false;
            }

            cockedNudges = 0;
            frozenAfterRecovery = false;
            if (float.IsNaN(recoveryHeight)) RefreshRecoveryHeight();
            applied = null;
            ApplyAccepted();
            return true;
        }

        public void Cancel()
        {
            shaking = false;
            carryRaise = 0f;
            if (gliding) EndGlide();
            if (held && OwnsLooseTransform && grabOrigin != null)
                Commit(State(Vector(grabOrigin.Position), Rotation(grabOrigin.Rotation), Vector(grabOrigin.Velocity),
                    Vector(grabOrigin.AngularVelocity), PhysicalObjectMode.Dynamic, actor), null,
                    AuthoritativeActionRecordMode.CancelTransaction);
            held = false;
            authority?.SetCarryCollisions(this, false); // B07
            hasPointerAnchor = false;
            hasSupportHeight = false;
            heldWithoutSupport = false;
            supportReentry = false;
            hasHeldTarget = false;
            containedPickupLift = 0f;
            gentlePlacementIntent = 0f;
            deliberateRotationPending = false;
            userActionActive = false;
            compoundActionActive = false;
            frozenAfterRecovery = false;
            applied = null;
            RestoreProfilePhysics();
            RestoreContainedSmoothing();
            Synchronize();
        }

        public bool Roll(PlayerId? requestingActor = null, bool partOfCompoundAction = false)
        {
            if (!(view is DieView) || !OwnsLooseTransform || view.BoundState.IsUserLocked || held) return false;
            RestoreContainedSmoothing();
            actor = requestingActor ?? authority.Actor;
            userActionActive = !partOfCompoundAction;
            compoundActionActive = partOfCompoundAction;

            // TTS-FEEL: launch speed derived from gravity so the roll arc stays the same when gravity changes.
            float upSpeed = Mathf.Sqrt(2f * Mathf.Abs(Physics.gravity.y) * Tune.RollApexHeight);
            float side = upSpeed * 0.3f;
            PhysicalObjectState launch = State(transform.position + Vector3.up * 0.8f, transform.rotation,
                new Vector3(UnityEngine.Random.Range(-side, side), upSpeed, UnityEngine.Random.Range(-side, side)),
                UnityEngine.Random.onUnitSphere * UnityEngine.Random.Range(20f, 40f), PhysicalObjectMode.Dynamic, actor);
            if (!Commit(launch, null, AuthoritativeActionRecordMode.Intermediate))
            {
                userActionActive = false;
                compoundActionActive = false;
                return false;
            }
            cockedNudges = 0;
            frozenAfterRecovery = false;
            if (float.IsNaN(recoveryHeight)) RefreshRecoveryHeight();
            applied = null;
            ApplyAccepted();
            return true;
        }

        internal void Tick()
        {
            if (view == null || !view.IsBound || !gameObject.activeInHierarchy) return;
            if (corrections.Count > 0 && Time.unscaledTime - corrections.WindowStart >= CorrectionWindowSeconds) FlushCorrections(); // PHY-1
            Synchronize();
            RefreshOutOfPlayRest();
            // Review R1: the player this piece followed is played here now (the room closed and play goes on offline,
            // or that player's computer left for good and the host plays the seat). Nobody will stream or rest it:
            // its accepted state is applied again as this computer's own, so it falls and settles here. A hold
            // nobody's pointer has is not a hold (HOLD-RESTORE in ApplyAccepted).
            if (remoteFollowing && OwnsLooseTransform && authority.ControlsHere(view.BoundState.PhysicalState))
            {
                held = false;
                applied = null;
                ApplyAccepted();
            }

            if (!OwnsLooseTransform || held || body.isKinematic) return;
            // R5 (work item 6): a piece shown from another computer's poses is never settled, recovered, nudged or
            // committed from here (it is kinematic, so the line above already returned; said outright so that it does
            // not depend on that). Only its controller's computer does those, and its accepted states come back here.
            if (remoteFollowing) return;
            if (body.position.y < recoveryHeight)
            {
                // Owner, 2026-11-14 (live: a card that fell on the host kept falling and jumping back on the guest): only
                // the computer that controls the piece recovers it and commits where it went. Here it waits, still, where
                // it fell, until that computer's commit arrives (the guest's own recovery was refused and ran again).
                if (!authority.ControlsHere(view.BoundState.PhysicalState)) { WaitForControllerRecovery(); return; }
                RecoverOutOfBounds();
                return;
            } // NaN height never recovers
            // PHY-1 REMOTE-REST: a moving piece another computer's player controls is never committed from here (each
            // try was refused: "Commit refused" notes). R5: it is not simulated here any more either (see above); this
            // line stays as the guard for a body left dynamic for any other reason.
            if (!authority.ControlsHere(view.BoundState.PhysicalState)) return;
            dynamicFrames++;

            // TTS-FEEL: don't wait on Unity's energy-based sleep alone (dice can creep for seconds).
            bool slow = body.linearVelocity.sqrMagnitude < Tune.RestLinearSpeed * Tune.RestLinearSpeed
                && body.angularVelocity.sqrMagnitude < Tune.RestAngularSpeed * Tune.RestAngularSpeed;
            restTimer = slow ? restTimer + Time.unscaledDeltaTime : 0f;
            bool restedLongEnough = dynamicFrames > 2 && restTimer >= Tune.RestSeconds;
            bool settled = (body.IsSleeping() && dynamicFrames > 2) || restedLongEnough;

            if (settled)
            {
                if (applied != null && (applied.Mode == PhysicalObjectMode.Sleeping
                    || applied.Mode == PhysicalObjectMode.SleepingUnresolved)) return;

                int? value = null;
                if (view is DieView die)
                {
                    if (!die.TryResolvePhysicalValue(out int face))
                    {
                        // Cocked: nudge a few times before giving up, instead of leaving it unresolved.
                        if (cockedNudges < Tune.MaxCockedNudges)
                        {
                            cockedNudges++;
                            body.WakeUp();
                            body.AddForce(Vector3.up * Tune.CockedNudgeUpSpeed, ForceMode.VelocityChange);
                            body.AddTorque(UnityEngine.Random.onUnitSphere * Tune.CockedNudgeSpin, ForceMode.VelocityChange);
                            dynamicFrames = 0;
                            restTimer = 0f;
                            return;
                        }

                        FreezeBody();
                        bool rolledByPlayer = userActionActive || compoundActionActive;
                        bool cockedAccepted = Commit(State(body.position, body.rotation, Vector3.zero, Vector3.zero,
                            PhysicalObjectMode.SleepingUnresolved, actor), null,
                            userActionActive
                                ? AuthoritativeActionRecordMode.Transaction
                                : compoundActionActive
                                    ? AuthoritativeActionRecordMode.Intermediate
                                    : AuthoritativeActionRecordMode.None);
                        userActionActive = false;
                        compoundActionActive = false;
                        if (cockedAccepted && rolledByPlayer) PlayerRolls++;
                        if (cockedAccepted && rolledByPlayer) DieCocked?.Invoke(this); // known issue fixed: a visible sign
                        return; // Still cocked after nudges: record the actual resting pose and unresolved status.
                    }
                    value = face;
                }

                FreezeBody();
                bool playerAction = userActionActive || compoundActionActive;
                bool settledAccepted = Commit(State(body.position, body.rotation, Vector3.zero, Vector3.zero,
                    PhysicalObjectMode.Sleeping, actor), value,
                    userActionActive
                        ? AuthoritativeActionRecordMode.Transaction
                        : compoundActionActive
                            ? AuthoritativeActionRecordMode.Intermediate
                            : AuthoritativeActionRecordMode.None);
                userActionActive = false;
                compoundActionActive = false;
                if (settledAccepted && playerAction) PlayerRolls++;
                if (settledAccepted && playerAction && value.HasValue) DieSettled?.Invoke(this, value.Value);
            }
            else if (IsKnockedFromRest())
            {
                // P8A STAGE-A PHY-1: every correction is measured (before it is made) and reported in rate-limited windows
                // by CorrectionDiagnostics below, with what is under and around the pawn; no line per correction any more.
                bool knockedFar = (body.position - Vector(applied.Position)).sqrMagnitude > 0.05f * 0.05f;
                if (knockedFar) knockedPawnSnaps++;
                else restingJitterSnaps++;
                NoteCorrection(knockedFar ? "knocked" : "jitter");
                body.position = Vector(applied.Position);
                body.rotation = Rotation(applied.Rotation);
                transform.SetPositionAndRotation(body.position, body.rotation);
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.Sleep();
                dynamicFrames = 0;
                restTimer = 0f;
            }
            else if (Time.unscaledTime >= nextCheckpoint && IsRestingJitter())
            {
                // PHYS-DEDUP (P7 live finding, s155): a piece just accepted at rest woke by a hair (the physics settling
                // it into its resting contact). That is not a move: it stays at its accepted resting place, asleep,
                // and nothing is committed (each such commit was one more revision for every guest).
                NoteCorrection("resting-jitter"); // PHY-1
                body.position = Vector(applied.Position);
                body.rotation = Rotation(applied.Rotation);
                transform.SetPositionAndRotation(body.position, body.rotation);
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
                body.Sleep();
                dynamicFrames = 0;
                restTimer = 0f;
                restingJitterSnaps++;
            }
            else if (Time.unscaledTime >= nextCheckpoint)
            {
                nextCheckpoint = Time.unscaledTime + 0.25f;
                Commit(Capture(PhysicalObjectMode.Dynamic), null,
                    userActionActive || compoundActionActive
                        ? AuthoritativeActionRecordMode.Intermediate
                        : AuthoritativeActionRecordMode.None); // Includes continuing off-table falls.
            }
        }

        /// <summary>Make the physics body match a committed Sleeping state when our own rest detector fires first.</summary>
        private void FreezeBody()
        {
            if (body.IsSleeping()) return;
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.Sleep();
        }

        /// <summary>
        /// Out-of-bounds recovery: return to the last release pose (then last settled, then last held pose),
        /// freeze kinematic there with zero velocity, and commit it as a sleeping state through the authority.
        /// </summary>
        private void RecoverOutOfBounds()
        {
            Vector3 fallPosition = body.position; // where it actually fell, before the freeze moves it
            Vector3 position;
            Quaternion rotation;
            if (hasReleasePose) { position = releasePosition; rotation = releaseRotation; }
            else if (hasSettledPose) { position = settledPosition; rotation = settledRotation; }
            else if (hasHeldPose) { position = heldPosition; rotation = heldRotation; }
            else if (view is CardView)
            {
                // HAND-5 (owner, 2026-11-26: "those which have fallen don't ever come back"): a card laid down past the table's edge
                // (from the hand) never had a release, settled or held pose, so it was not recovered and fell for ever. It comes back from where it fell.
                PhysicalObjectState known = view.BoundState != null ? view.BoundState.PhysicalState : null;
                position = fallPosition;
                rotation = known != null ? Rotation(known.Rotation) : body.rotation;
            }
            else
            {
                if (!missingRecoveryPoseReported) ReportMissingRecoveryPose();
                missingRecoveryPoseReported = true;
                return;
            }

            if (view is DieView die && hasSettledPose)
            {
                // Keep the release position; prefer a rotation that reads a face.
                body.rotation = rotation;
                if (!die.TryResolvePhysicalValue(out _))
                {
                    body.rotation = settledRotation;
                    if (die.TryResolvePhysicalValue(out _)) rotation = settledRotation;
                }
            }

            // SETUP-2 (owner, 2026-10-30: the d4 "is not next to the other d6"): a piece nobody has held or let go of yet
            // fell by itself while the table was set up, so it goes back where it was dealt, not beside the table.
            bool fellByItself = !hasReleasePose && !hasHeldPose && hasSettledPose;
            FreezeAt(position, rotation);
            if (view is CardView) position = PullOntoTable(position, rotation); // HAND-5: a card comes back onto the table, not out of sight beside it
            else if (!fellByItself) position = PlaceOutsideTable(position, fallPosition);
            else position = RestOnTable(position, rotation);
            bool accepted = CommitFrozenPose(position, rotation,
                userActionActive
                    ? AuthoritativeActionRecordMode.Transaction
                    : compoundActionActive
                        ? AuthoritativeActionRecordMode.Intermediate
                        : AuthoritativeActionRecordMode.None);
            userActionActive = false;
            compoundActionActive = false;
            dynamicFrames = 0;
            restTimer = 0f;
            cockedNudges = 0;
            if (!accepted)
            {
                // Not accepted: drop the local freeze and let the accepted state re-apply on the next Synchronize.
                frozenAfterRecovery = false;
                applied = null;
            }
        }

        // HAND-5 (owner, 2026-11-26): puts a recovered card back ON the table: its footprint just inside the nearest edge (or where it
        // already was, if that is on the table), its lowest point on the table top. Event-time only, like the rest of the recovery.
        private Vector3 PullOntoTable(Vector3 position, Quaternion rotation)
        {
            Collider pieceCollider = PhysicalCollider;
            if (pieceCollider == null || float.IsNaN(recoveryHeight) || !TryGetRecoveryTableBounds(out Bounds table)) return position;
            Physics.SyncTransforms(); // auto-sync is off; bounds must reflect the frozen pose
            Bounds piece = pieceCollider.bounds;
            float x = Mathf.Clamp(piece.center.x, table.min.x + piece.extents.x, table.max.x - piece.extents.x);
            float z = Mathf.Clamp(piece.center.z, table.min.z + piece.extents.z, table.max.z - piece.extents.z);
            float top = recoveryHeight + Tune.RecoverBelowSurfaceDistance;
            Vector3 adjusted = position + new Vector3(x - piece.center.x, (top + 0.002f) - piece.min.y, z - piece.center.z);
            FreezeAt(adjusted, rotation);
            Physics.SyncTransforms();
            return adjusted;
        }

        // SETUP-2: lifts a frozen piece so its collider's bottom lies on the table top (a die dealt at the table's height
        // sank into it and fell through). Event-time only.
        private Vector3 RestOnTable(Vector3 position, Quaternion rotation)
        {
            if (float.IsNaN(recoveryHeight) || physicalCollider == null) return position;
            Physics.SyncTransforms();
            float top = recoveryHeight + Tune.RecoverBelowSurfaceDistance;
            float lift = top - physicalCollider.bounds.min.y;
            if (lift <= 0f) return position;
            position.y += lift + 0.002f;
            FreezeAt(position, rotation);
            return position;
        }

        private void WaitForControllerRecovery()
        {
            if (body.isKinematic) return;
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.isKinematic = true; // the next accepted state from its controller sets it again (ApplyAccepted)
        }

        private void FreezeAt(Vector3 position, Quaternion rotation)
        {
            // Zero velocities while still dynamic (setting velocity on a kinematic body is not supported).
            if (!body.isKinematic)
            {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }

            RestoreContainedSmoothing();
            frozenAfterRecovery = true;
            body.isKinematic = true;
            body.useGravity = false;
            body.detectCollisions = true;
            body.position = position;
            body.rotation = rotation;
            transform.SetPositionAndRotation(position, rotation);
        }

        private static readonly Collider[] recoveryOverlapBuffer = new Collider[16];

        /// <summary>
        /// Moves a frozen piece (translation only) to hover just outside the table, at the midpoint of the side it fell past:
        /// RecoverOutsideOffset beyond the edge, collider bottom RecoverHoverClearance above the table top. Occupied spots
        /// shift along the edge. Edges always come from the table (lowest-top active surface), never the game board.
        /// Event-time only (the surface registry enumerates with an allocation).
        /// </summary>
        private Vector3 PlaceOutsideTable(Vector3 position, Vector3 fallPosition)
        {
            Collider pieceCollider = PhysicalCollider;
            if (pieceCollider == null || !TryGetRecoveryTableBounds(out Bounds table)) return position;
            Physics.SyncTransforms(); // auto-sync is off; bounds must reflect the frozen pose
            Bounds piece = pieceCollider.bounds;

            // Side: nearest edge to where it fell; if still inside the footprint (tunnelled), push the release XZ out instead.
            Vector3 probe = fallPosition;
            if (probe.x >= table.min.x && probe.x <= table.max.x && probe.z >= table.min.z && probe.z <= table.max.z)
                probe = hasReleasePose ? releasePosition : position;
            int side = NearestTableSide(table, probe); // 0 = +X, 1 = -X, 2 = +Z, 3 = -Z

            bool edgeAlongX = side >= 2;
            float outward = side == 0 ? table.max.x + Tune.RecoverOutsideOffset + piece.extents.x
                : side == 1 ? table.min.x - Tune.RecoverOutsideOffset - piece.extents.x
                : side == 2 ? table.max.z + Tune.RecoverOutsideOffset + piece.extents.z
                : table.min.z - Tune.RecoverOutsideOffset - piece.extents.z;
            float alongCenter = edgeAlongX ? table.center.x : table.center.z;
            float halfAlong = edgeAlongX ? piece.extents.x : piece.extents.z;
            float maxAlongOffset = Mathf.Max(0f, (edgeAlongX ? table.extents.x : table.extents.z) - halfAlong);
            float step = (2f * halfAlong) + Tune.RecoverSlotGap;
            float centerY = table.max.y + Tune.RecoverHoverClearance + piece.extents.y;

            // Midpoint first, then alternate along the edge: 0, +1, -1, +2, -2, ... (spots past the edge ends are skipped).
            Vector3 candidate = piece.center;
            int tries = 0;
            for (int i = 0; i < 2 * Tune.RecoverSlotTries && tries < Tune.RecoverSlotTries; i++)
            {
                int k = ((i + 1) / 2) * (i % 2 == 1 ? 1 : -1);
                float along = alongCenter + (k * step);
                if (Mathf.Abs(along - alongCenter) > maxAlongOffset) continue;
                tries++;
                candidate = edgeAlongX
                    ? new Vector3(along, centerY, outward)
                    : new Vector3(outward, centerY, along);
                if (!IsRecoverySpotOccupied(candidate, piece.extents)) break;
            }

            Vector3 adjusted = position + (candidate - piece.center);
            body.position = adjusted;
            transform.position = adjusted;
            Physics.SyncTransforms();

            return adjusted;
        }

        /// <summary>The table for recovery: the active surface with the lowest top; ties go to the larger XZ area.</summary>
        private bool TryGetRecoveryTableBounds(out Bounds table)
        {
            table = default;
            bool found = false;
            PhysicsScene physicsScene = gameObject.scene.GetPhysicsScene();
            foreach (PhysicalTabletopSurface surface in PhysicalTabletopSurface.Registered)
            {
                if (surface == null
                    || !surface.ParticipatesIn(physicsScene)
                    || !surface.TryGetCollider(out Collider surfaceCollider, out _)) continue;
                Bounds candidate = surfaceCollider.bounds;
                bool tie = found && Mathf.Abs(candidate.max.y - table.max.y) <= 0.0001f;
                if (!found
                    || (!tie && candidate.max.y < table.max.y)
                    || (tie && candidate.size.x * candidate.size.z > table.size.x * table.size.z))
                {
                    table = candidate;
                    found = true;
                }
            }

            return found;
        }

        /// <summary>Nearest table edge segment to the point; ties (corner regions) go to the edge the point is furthest beyond.</summary>
        private static int NearestTableSide(Bounds table, Vector3 point)
        {
            float clampedX = Mathf.Clamp(point.x, table.min.x, table.max.x);
            float clampedZ = Mathf.Clamp(point.z, table.min.z, table.max.z);
            int best = 0;
            float bestDistance = float.MaxValue;
            float bestBeyond = float.MinValue;
            for (int side = 0; side < 4; side++)
            {
                float edgeX = side == 0 ? table.max.x : side == 1 ? table.min.x : clampedX;
                float edgeZ = side == 2 ? table.max.z : side == 3 ? table.min.z : clampedZ;
                float dx = point.x - edgeX;
                float dz = point.z - edgeZ;
                float distance = (dx * dx) + (dz * dz);
                float beyond = side == 0 ? point.x - table.max.x
                    : side == 1 ? table.min.x - point.x
                    : side == 2 ? point.z - table.max.z
                    : table.min.z - point.z;
                bool tie = Mathf.Abs(distance - bestDistance) <= 0.0001f;
                if ((!tie && distance < bestDistance) || (tie && beyond > bestBeyond))
                {
                    best = side;
                    bestDistance = distance;
                    bestBeyond = beyond;
                }
            }

            return best;
        }

        /// <summary>Non-alloc AABB overlap at a candidate spot, ignoring this piece's own colliders and triggers.</summary>
        private bool IsRecoverySpotOccupied(Vector3 center, Vector3 extents)
        {
            int count = Physics.OverlapBoxNonAlloc(
                center,
                extents,
                recoveryOverlapBuffer,
                Quaternion.identity,
                ~0,
                QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider hit = recoveryOverlapBuffer[i];
                if (hit == null || hit.transform == transform || hit.transform.IsChildOf(transform)) continue;
                return true;
            }

            return false;
        }


        /// <summary>Commits a zero-velocity sleeping state for a frozen pose; dice report a face or SleepingUnresolved.</summary>
        private bool CommitFrozenPose(Vector3 position, Quaternion rotation, AuthoritativeActionRecordMode recordMode)
        {
            int? value = null;
            PhysicalObjectMode mode = PhysicalObjectMode.Sleeping;
            if (view is DieView die)
            {
                if (die.TryResolvePhysicalValue(out int face)) value = face;
                else mode = PhysicalObjectMode.SleepingUnresolved;
            }

            return Commit(State(position, rotation, Vector3.zero, Vector3.zero, mode, actor), value, recordMode);
        }

        private void RecordAcceptedPose(PhysicalObjectState state)
        {
            // Only resting and held poses are recovery targets; Dynamic checkpoints can be mid-fall.
            if (state == null) return;
            if (state.Mode == PhysicalObjectMode.Sleeping || state.Mode == PhysicalObjectMode.SleepingUnresolved)
                RecordSettledPose(Vector(state.Position), Rotation(state.Rotation));
            else if (state.Mode == PhysicalObjectMode.Held)
            {
                hasHeldPose = true;
                heldPosition = Vector(state.Position);
                heldRotation = Rotation(state.Rotation);
                missingRecoveryPoseReported = false;
            }
        }

        private void RecordSettledPose(Vector3 position, Quaternion rotation)
        {
            hasSettledPose = true;
            settledPosition = position;
            settledRotation = rotation;
            missingRecoveryPoseReported = false;
        }

        /// <summary>Event-time only (the surface registry enumerates with an allocation): never call per frame.</summary>
        private void RefreshRecoveryHeight()
        {
            float lowestTop = float.PositiveInfinity;
            PhysicsScene physicsScene = gameObject.scene.GetPhysicsScene();
            foreach (PhysicalTabletopSurface surface in PhysicalTabletopSurface.Registered)
            {
                if (surface != null
                    && surface.ParticipatesIn(physicsScene)
                    && surface.TryGetCollider(out Collider surfaceCollider, out _))
                {
                    lowestTop = Mathf.Min(lowestTop, surfaceCollider.bounds.max.y);
                }
            }

            recoveryHeight = float.IsPositiveInfinity(lowestTop)
                ? float.NaN
                : lowestTop - Tune.RecoverBelowSurfaceDistance;
        }

        [System.Diagnostics.Conditional("UNITY_EDITOR"), System.Diagnostics.Conditional("DEVELOPMENT_BUILD")]
        private void ReportMissingRecoveryPose()
        {
            Debug.LogWarning($"PhysicalLooseObject '{name}' fell out of bounds but has no recorded release, settled or held pose; not recovering.", this);
        }

        private void Synchronize()
        {
            if (held && !OwnsLooseTransform) return; // Contained drag is a preview until transfer acceptance.
            if (!OwnsLooseTransform) { DisableForContainer(); return; }
            authority.SetContainedCollisions(this, false);
            RestoreContainedSmoothing();
            if (view.BoundState.PhysicalState == null)
            {
                if (!authority.MayCommitFirstState) return; // MP-2: online, a new piece's first resting place is the host's
                PhysicalObjectState initial;
                bool resolved = authority.Surfaces.TryResolveAuthoredLooseObject(
                        view.BoundState.Pose,
                        actor,
                        physicalCollider,
                        view.BoundState.IsUserLocked,
                        out initial);
                if (!resolved)
                {
                    // Authored/template extraction may start off-table.
                    // D4-FALL (2026-11-18, live: "d4 first place: not over a table surface at y 11.600 (made at y 11.600)"):
                    // the floor dice lie beside the board, outside the registered table surfaces, so the resolver finds
                    // nothing there. The piece was then started where it was made: its CENTRE on the table plane, half
                    // inside the table. The d6s were pushed out upward; the d4 (a pointed convex mesh) was pushed down
                    // through the table top, fell to the floor and was brought back 10–13 m later. It now starts with
                    // its own lowest point on that plane, a settling clearance up, as the resolver would place it.
                    float lift = ComponentRestHeight.RestLift(transform) + PhysicalTabletopSurfaces.PlacementClearance;
                    initial = State(body.position + (Vector3.up * lift), body.rotation, body.linearVelocity,
                        body.angularVelocity, PhysicalObjectMode.Dynamic, actor);
                }
                if (!Commit(initial, null, AuthoritativeActionRecordMode.None)) return;
                applied = null;
            }
            ApplyAccepted();
        }

        private bool Commit(
            PhysicalObjectState state,
            int? value = null,
            AuthoritativeActionRecordMode recordMode = AuthoritativeActionRecordMode.None)
        {
            // P7 PHYS-DEDUP diagnostic (live finding, 2026-11-08: a guest's pawn went back to its old tile one revision
            // after its accepted step): a commit far from the accepted place with no player action is not a settle.
            // P8A STAGE-A PHY-4 (owner, 2026-11-13): written only once the commit is ACCEPTED here (it was written before
            // the authority check, so a computer that does not control the piece logged commits it never made). Refused
            // commits are logged where they are refused (LocalPhysicalObjectAuthority.Commit).
            PhysicalObjectState bound = view.BoundState.PhysicalState;
            string appliedNote = null; // R1 (doc 78): the note's text is built only when it is written (was every commit)
            float far = 0f;
            if (bound != null && state != null && !userActionActive && !compoundActionActive && !held)
            {
                float dx = state.Position.X - bound.Position.X, dy = state.Position.Y - bound.Position.Y, dz = state.Position.Z - bound.Position.Z;
                far = dx * dx + dy * dy + dz * dz > 0.09f ? Mathf.Sqrt(dx * dx + dy * dy + dz * dz) : 0f;
            }

            PhysicalObjectMode boundMode = bound != null ? bound.Mode : default;
            if (far > 0f) appliedNote = applied == null ? "none" : ReferenceEquals(applied, bound) ? "same" : applied.Mode + " elsewhere";
            if (!authority.Commit(view, state, value, recordMode)) return false;
            if (far > 0f)
            {
                Debug.LogWarning($"[Physics] {name} committed {state.Mode} {far:0.00} m from its accepted place ({boundMode}; applied here "
                    + $"{appliedNote}) without a player action: accepted here (this computer controls it). "
                    + $"From ({bound.Position.X:0.00}, {bound.Position.Y:0.00}, {bound.Position.Z:0.00}) to "
                    + $"({state.Position.X:0.00}, {state.Position.Y:0.00}, {state.Position.Z:0.00}). {OverlapsAt(Vector(bound.Position))}"); // D4-FALL diagnostic
            }
            // P8A (owner, 2026-11-13 live test: "the dice rolled 6 4 and it asked to collapse 6 6"; host log: "Rules die (d6)
            // thrown here: the host's result is 6 (it showed 4)"): on the host, a rules die the host's own player threw is
            // accepted with the HOST'S result and a rotation that shows it (FAIR-DICE rewrites the command). The accepted
            // state is then not the one this body committed, so it is applied here and the die turns to the face the rules
            // read. It was marked applied without being applied: the die kept showing the thrown face on the host's
            // screen while every other screen and the rules showed the host's result.
            if (!ReferenceEquals(view.BoundState.PhysicalState, state))
            {
                applied = null;
                ApplyAccepted();
                view.RefreshAcceptedAppearance();
                return true;
            }

            applied = view.BoundState.PhysicalState;
            RecordAcceptedPose(applied);
            view.RefreshAcceptedAppearance();
            return true;
        }

        private void ApplyHeldPhysics()
        {
            body.mass = profile.Mass * Tune.HeldMassMultiplier;
            body.linearDamping = Tune.HeldLinearDamping;
            body.angularDamping = Tune.HeldAngularDamping;
            body.maxDepenetrationVelocity = Tune.HeldMaxDepenetrationVelocity;
        }

        private void RestoreProfilePhysics()
        {
            body.mass = profile.Mass;
            body.linearDamping = profile.LinearDamping;
            body.angularDamping = profile.AngularDamping;
            // P7 (found live, 2026-11-08): a piece at rest on a floor card that a rule step lays out again (a collapse,
            // a new floor) was pushed out of the overlap at Unity's default 10 m/s and thrown metres across the table, off
            // its tile (the game then read it as out). A piece the table rests is eased out of an overlap instead.
            body.maxDepenetrationVelocity = RestingMaxDepenetrationVelocity;
        }

        private void InitializePointerAnchor(Vector2 screenPosition)
        {
            Ray pointerRay = authority.Camera.ScreenPointToRay(screenPosition);
            Vector3 anchorWorld = body.position;
            Collider collider = PhysicalCollider;
            RaycastHit hit = default;
            bool hitObject = collider != null
                && collider.Raycast(pointerRay, out hit, authority.Camera.farClipPlane);
            if (hitObject)
            {
                anchorWorld = hit.point;
                grabLocalAnchor = transform.InverseTransformPoint(anchorWorld);
                grabScreenOffset = Vector2.zero;
            }
            else
            {
                grabLocalAnchor = Vector3.zero;
                Vector3 centerScreen = authority.Camera.WorldToScreenPoint(body.position);
                grabScreenOffset = new Vector2(
                    centerScreen.x - screenPosition.x,
                    centerScreen.y - screenPosition.y);
            }

            Vector3 projected = authority.Camera.WorldToScreenPoint(anchorWorld);
            holdDepth = Mathf.Max(authority.Camera.nearClipPlane + 0.01f, projected.z);
            lastAnchorHeight = anchorWorld.y;
            hasPointerAnchor = true;
        }

        /// <summary>Cursor ray intersected with a horizontal plane at the given world height.</summary>
        private Vector3 ProjectScreenToHeight(Vector2 screenPosition, float worldHeight)
        {
            UnityEngine.Camera camera = authority.Camera;
            Ray ray = camera.ScreenPointToRay(screenPosition);
            var plane = new Plane(Vector3.up, new Vector3(0f, worldHeight, 0f));
            if (plane.Raycast(ray, out float enter) && enter > 0f && enter <= holdDepth * 4f)
                return ray.GetPoint(enter);
            // Near-horizon or parallel ray: fall back to the original camera-depth projection.
            return camera.ScreenToWorldPoint(new Vector3(screenPosition.x, screenPosition.y, holdDepth));
        }

        /// <summary>
        /// Support height under the target. Center uses a top-down ray; four inset footprint corners may raise the
        /// result so edges don't clip into shallow steps (e.g. a card hanging over a token). Taller things are
        /// left to real collisions, so held pieces shove tall objects instead of hopping onto them.
        /// </summary>
        private bool TryResolveSupportHeight(Vector3 target, out float height)
        {
            height = float.MinValue;
            Collider collider = PhysicalCollider;
            if (collider == null) return false;

            Bounds bounds = collider.bounds;
            Vector3 offset = bounds.center - body.position;
            offset.y = 0f;
            Vector3 center = target + offset;
            float originY = Mathf.Max(body.position.y, lastAnchorHeight) + Tune.SupportRayLift;

            if (!TryRaycastSupportDown(center.x, center.z, originY, out float centerHeight)) return false;

            float best = centerHeight;
            float halfX = bounds.extents.x * Tune.FootprintInset;
            float halfZ = bounds.extents.z * Tune.FootprintInset;
            for (int i = 0; i < 4; i++)
            {
                float sx = (i & 1) == 0 ? -1f : 1f;
                float sz = (i & 2) == 0 ? -1f : 1f;
                if (TryRaycastSupportDown(center.x + sx * halfX, center.z + sz * halfZ, originY, out float cornerHeight)
                    && cornerHeight > best
                    && cornerHeight <= centerHeight + Tune.FootprintMaxStep)
                {
                    best = cornerHeight;
                }
            }

            height = best;
            return true;
        }

        private bool TryRaycastSupportDown(float x, float z, float originY, out float height)
        {
            height = float.MinValue;
            int hitCount = Physics.RaycastNonAlloc(
                new Vector3(x, originY, z),
                Vector3.down,
                supportHitBuffer,
                originY + Tune.SupportRayDepth,
                ~0,
                QueryTriggerInteraction.Ignore);
            bool found = false;
            float closestDistance = float.MaxValue;
            for (int i = 0; i < hitCount; i++)
            {
                if (!IsValidSupportHit(supportHitBuffer[i])) continue;
                if (!found || supportHitBuffer[i].distance < closestDistance)
                {
                    found = true;
                    closestDistance = supportHitBuffer[i].distance;
                    height = supportHitBuffer[i].point.y;
                }
            }

            return found;
        }

        private bool IsValidSupportHit(RaycastHit hit)
        {
            Collider candidate = hit.collider;
            return candidate != null
                && candidate.enabled
                && candidate.transform != transform
                && !candidate.transform.IsChildOf(transform)
                && Vector3.Dot(hit.normal, Vector3.up) > 0.2f
                && IsSupportCollider(candidate);
        }

        private bool IsSupportCollider(Collider candidate)
        {
            PhysicalTabletopSurface surface = candidate.GetComponent<PhysicalTabletopSurface>();
            if (surface != null)
            {
                return surface.TryGetCollider(out Collider authoredCollider, out _)
                    && ReferenceEquals(authoredCollider, candidate);
            }

            TabletopObjectView supportingView = candidate.GetComponentInParent<TabletopObjectView>();
            return supportingView != null && !ReferenceEquals(supportingView, view);
        }

        /// <summary>Advances the logical carry orientation (no lean). Physics chases it in FixedUpdate.</summary>
        private void UpdateHeldBaseRotation(float deltaTime)
        {
            if (!profile.NormalizeOrientationOnPickup
                || profile.OrientationRecoverySpeed <= 0f
                || Time.unscaledTime < orientationRecoveryResumeTime)
            {
                return;
            }

            float speed = profile.OrientationRecoverySpeed * Mathf.Lerp(
                1f,
                profile.GentlePlacementOrientationStrength,
                gentlePlacementIntent);
            heldBaseRotation = Quaternion.RotateTowards(
                heldBaseRotation,
                carryOrientationTarget,
                speed * Mathf.Max(0f, deltaTime));
        }

        private Quaternion ResolveCarryOrientation() =>
            Quaternion.AngleAxis(view.BoundState.Pose.RotationDegrees, Vector3.up)
            * profile.CarryLocalRotation;

        private float PickupProgress()
        {
            float duration = profile.PickupLiftDuration;
            return duration <= 0f
                ? 1f
                : Mathf.Clamp01((Time.unscaledTime - pickupStartTime) / duration);
        }

        private float SmoothSupportHeight(float target, float deltaTime)
        {
            if (!hasSupportHeight)
            {
                hasSupportHeight = true;
                smoothedSupportHeight = target;
                return target;
            }

            smoothedSupportHeight = SmoothValue(
                smoothedSupportHeight,
                target,
                profile.SupportHeightResponseSeconds,
                deltaTime);
            return smoothedSupportHeight;
        }

        private static float SmoothValue(float current, float target, float responseSeconds, float deltaTime)
        {
            if (responseSeconds <= 0f || deltaTime <= 0f)
            {
                return target;
            }

            return Mathf.Lerp(current, target, 1f - Mathf.Exp(-deltaTime / responseSeconds));
        }

        private Vector3 ResolveDirectCarryPosition(Vector3 target, float deltaTime)
        {
            float smoothing = profile.HeldFollowSmoothingSeconds;
            if (smoothing <= 0f || deltaTime <= 0f)
            {
                return target;
            }

            return Vector3.Lerp(
                heldTargetPosition,
                target,
                1f - Mathf.Exp(-deltaTime / smoothing));
        }

        private static Vector3 AngularVelocityTo(Quaternion from, Quaternion to, float gain, float max)
        {
            Quaternion delta = to * Quaternion.Inverse(from);
            delta.ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) angle -= 360f;
            if (float.IsNaN(axis.x) || float.IsInfinity(axis.x)) return Vector3.zero;
            return Vector3.ClampMagnitude(axis * (angle * Mathf.Deg2Rad * gain), max);
        }

        /// <summary>
        /// Dice get a rolling spin (omega = v / r, scaled) plus randomness so a flick tumbles. Other pieces get a
        /// small yaw so a slid card doesn't stay perfectly aligned. Added AFTER profile clamps on purpose.
        /// </summary>
        private Vector3 SynthesizeReleaseSpin(Vector3 linear, Vector3 angular)
        {
            Vector3 planar = new Vector3(linear.x, 0f, linear.z);
            float speed = planar.magnitude;
            if (speed < Tune.SpinMinSpeed) return angular;

            if (view is DieView)
            {
                Vector3 direction = planar / speed;
                Bounds bounds = PhysicalCollider.bounds;
                float radius = Mathf.Max(0.05f, (bounds.extents.x + bounds.extents.y + bounds.extents.z) / 3f);
                float roll = speed / radius * Tune.DiceRollFactor;
                Vector3 spin = Vector3.Cross(Vector3.up, direction) * roll
                    + UnityEngine.Random.onUnitSphere * (roll * Tune.DiceSpinRandomness);
                return Vector3.ClampMagnitude(angular + spin, body.maxAngularVelocity);
            }

            if (gentlePlacementIntent < 0.5f && speed > 2f)
            {
                float yaw = Mathf.Min(speed * Tune.PieceYawSpinPerSpeed, Tune.PieceYawSpinMax)
                    * UnityEngine.Random.Range(-1f, 1f);
                return angular + Vector3.up * yaw;
            }

            return angular;
        }

        private float RootHeightAboveBottom()
        {
            Collider collider = PhysicalCollider;
            return collider != null
                ? Mathf.Max(0f, body.position.y - collider.bounds.min.y)
                : 0f;
        }

        private Vector3 GrabAnchorWorld() => body.position + RotatedGrabAnchor(body.rotation);

        private Vector3 RotatedGrabAnchor(Quaternion rotation) =>
            rotation * Vector3.Scale(grabLocalAnchor, transform.lossyScale);

        private PhysicalObjectState Capture(PhysicalObjectMode mode) =>
            State(body.position, body.rotation, body.linearVelocity, body.angularVelocity, mode, actor);
        public static PhysicalObjectState State(Vector3 p, Quaternion q, Vector3 v, Vector3 w, PhysicalObjectMode mode, PlayerId actor) =>
            new PhysicalObjectState(new PhysicalVector3(p.x, p.y, p.z), new PhysicalRotation(q.x, q.y, q.z, q.w),
                new PhysicalVector3(v.x, v.y, v.z), new PhysicalVector3(w.x, w.y, w.z), mode, actor);
        /// <summary>
        /// P7 PHYS-DEDUP (found live, 2026-11-08): the surface resolver places a loose piece its settling clearance
        /// (PhysicalTabletopSurfaces.PlacementClearance, 6 cm) above the table, to drop. A piece the authority puts down
        /// at rest (a pawn step, a host-decided die, a Trap's move) rests ON the table: committed asleep 6 cm up, it fell
        /// as soon as anything woke it, and that fall was one more revision for every guest.
        /// </summary>
        public static PhysicalObjectState RestingOnSurface(PhysicalObjectState placed, bool isUserLocked)
        {
            float drop = isUserLocked ? 0f : PhysicalTabletopSurfaces.PlacementClearance; // the resolver adds none to a locked piece
            return new PhysicalObjectState(
                new PhysicalVector3(placed.Position.X, placed.Position.Y - drop, placed.Position.Z),
                placed.Rotation, default, default, PhysicalObjectMode.Sleeping, placed.ControllingPlayerId);
        }

        /// <summary>
        /// P7 PHYS-DEDUP, corrected (live finding, 2026-11-08): the table surface is not what a piece rests on (a pawn
        /// stands on a floor card lying on the board), so taking the whole clearance off put it inside the card, and the
        /// physics threw pieces across the table when anything woke them. The piece is swept straight down from the
        /// resolver's place, against everything there, and rests where it first touches.
        /// </summary>
        public PhysicalObjectState RestingOnTable(PhysicalObjectState placed)
        {
            if (placed == null) return null;
            if (body == null) return RestingOnSurface(placed, false);
            Vector3 position = Vector(placed.Position);
            Quaternion rotation = Rotation(placed.Rotation);
            Vector3 oldPosition = body.position;
            Quaternion oldRotation = body.rotation;
            bool wasSleeping = body.IsSleeping();
            float drop = PhysicalTabletopSurfaces.PlacementClearance;
            try
            {
                body.position = position;
                body.rotation = rotation;
                transform.SetPositionAndRotation(position, rotation);
                Physics.SyncTransforms();
                if (body.SweepTest(Vector3.down, out RaycastHit hit, PhysicalTabletopSurfaces.PlacementClearance + 0.05f, QueryTriggerInteraction.Ignore))
                    drop = Mathf.Max(0f, hit.distance - 0.001f); // a millimetre above what it rests on
            }
            finally
            {
                body.position = oldPosition;
                body.rotation = oldRotation;
                transform.SetPositionAndRotation(oldPosition, oldRotation);
                Physics.SyncTransforms();
                if (wasSleeping) body.Sleep();
            }

            return new PhysicalObjectState(
                new PhysicalVector3(position.x, position.y - drop, position.z),
                placed.Rotation, default, default, PhysicalObjectMode.Sleeping, placed.ControllingPlayerId);
        }

        public static Vector3 Vector(PhysicalVector3 p) => new Vector3(p.X, p.Y, p.Z);
        public static Quaternion Rotation(PhysicalRotation q) => new Quaternion(q.X, q.Y, q.Z, q.W);
    }

    /// <summary>
    /// R5 (D12): the poses another computer streamed for one piece, kept for showing it a little behind (an
    /// interpolation buffer). A fixed array made once; nothing is allocated when a pose is added or read. Pure: it reads
    /// no clock and touches no body.
    /// <para>Each pose carries its sender's message number and the sender's clock (milliseconds). A pose whose number
    /// is not newer than the last one taken is dropped (late or repeated). The sender's clock is tied to this
    /// computer's by a slowly following offset, so the poses are replayed with the sender's own spacing whatever the
    /// spacing they arrived with.</para>
    /// </summary>
    internal sealed class RemotePoseBuffer
    {
        public const int Capacity = 8;                     // 0.4 s of poses at 20 a second
        public const float DelaySeconds = 0.1f;            // shown this far behind the newest pose's moment
        public const float MaxExtrapolateSeconds = 0.1f;   // past the newest pose, its velocity carries on this long
        public const float SilentSeconds = 0.3f;           // no pose for this long: the stream counts as stopped
        private const float OffsetFollow = 0.1f;           // how fast the clock offset follows each new pose
        private const double OffsetRestartSeconds = 1d;    // a clock this far off is another clock: start again
        private const int RestartBehind = 600;             // a number this far behind is a sender that started again
        private const double RestartSilenceSeconds = 1d;   // …and so is any lower number after this long with no pose taken

        private struct Sample
        {
            public float Time;       // sender seconds since the first pose of this clock
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Velocity;
        }

        private readonly Sample[] samples = new Sample[Capacity];
        private int first;
        private int count;
        private bool hasSequence;
        private uint sequence;
        private bool hasClock;
        private uint clockBase;
        private double offset; // this computer's time = sender seconds + offset

        public int Count => count;

        /// <summary>When the last pose was taken (the caller's clock); very long ago when none was.</summary>
        public double LastArrival { get; private set; } = double.NegativeInfinity;

        /// <summary>True when the last TrySample read between two kept poses (not before the oldest or past the newest).</summary>
        public bool LastSampleBetweenPoses { get; private set; }

        /// <summary>Forgets the poses (the piece stopped or starts again); the sender's numbering and clock are kept.</summary>
        public void Clear()
        {
            first = 0;
            count = 0;
            LastArrival = double.NegativeInfinity;
        }

        /// <summary>Forgets everything: another computer will stream this piece.</summary>
        public void Reset()
        {
            Clear();
            hasSequence = false;
            hasClock = false;
        }

        /// <summary>Takes one pose. False: its number is not newer than the last one taken (dropped).</summary>
        public bool Add(uint poseSequence, uint clockMs, double now, Vector3 position, Quaternion rotation, Vector3 velocity)
        {
            if (hasSequence)
            {
                int ahead = unchecked((int)(poseSequence - sequence));
                // Late or repeated. Not when nothing was taken for a while (review W1): then a lower number is a
                // sender that started numbering again, and waiting for it to pass the old number froze the piece.
                if (ahead <= 0 && ahead > -RestartBehind && now - LastArrival < RestartSilenceSeconds) return false;
                if (ahead <= 0) { Clear(); hasClock = false; } // its sender started numbering again
            }

            hasSequence = true;
            sequence = poseSequence;
            if (!hasClock)
            {
                hasClock = true;
                clockBase = clockMs;
                offset = now;
                first = 0;
                count = 0;
            }

            float time = unchecked((int)(clockMs - clockBase)) * 0.001f;
            double arrivedOffset = now - time;
            if (Math.Abs(arrivedOffset - offset) > OffsetRestartSeconds)
            {
                // The sender's clock jumped (or this one did): the poses kept no longer fit; start from this one.
                clockBase = clockMs;
                time = 0f;
                offset = now;
                first = 0;
                count = 0;
            }
            else
            {
                offset += (arrivedOffset - offset) * OffsetFollow;
            }

            LastArrival = now;
            if (count > 0)
            {
                int newest = (first + count - 1) % Capacity;
                if (time <= samples[newest].Time)
                {
                    // The sender's physics had not stepped since its last pose: the newer message replaces it.
                    samples[newest].Position = position;
                    samples[newest].Rotation = rotation;
                    samples[newest].Velocity = velocity;
                    return true;
                }
            }

            if (count == Capacity)
            {
                first = (first + 1) % Capacity;
                count--;
            }

            int slot = (first + count) % Capacity;
            samples[slot].Time = time;
            samples[slot].Position = position;
            samples[slot].Rotation = rotation;
            samples[slot].Velocity = velocity;
            count++;
            return true;
        }

        /// <summary>
        /// Where the piece is shown now: between the two poses around (now - DelaySeconds) on the sender's clock;
        /// before the oldest, the oldest; past the newest, the newest carried on by its velocity for a short while.
        /// False when no pose is kept.
        /// </summary>
        public bool TrySample(double now, out Vector3 position, out Quaternion rotation)
        {
            LastSampleBetweenPoses = false;
            if (count == 0)
            {
                position = default;
                rotation = Quaternion.identity;
                return false;
            }

            float time = (float)(now - offset) - DelaySeconds;
            int newest = (first + count - 1) % Capacity;
            if (time >= samples[newest].Time)
            {
                float ahead = Mathf.Min(time - samples[newest].Time, MaxExtrapolateSeconds);
                position = samples[newest].Position + (samples[newest].Velocity * ahead);
                rotation = samples[newest].Rotation;
                return true;
            }

            if (time <= samples[first].Time)
            {
                position = samples[first].Position;
                rotation = samples[first].Rotation;
                return true;
            }

            int after = first;
            for (int i = 1; i < count; i++)
            {
                after = (first + i) % Capacity;
                if (samples[after].Time > time) break;
            }

            int before = (after + Capacity - 1) % Capacity;
            float span = samples[after].Time - samples[before].Time;
            float u = span > 0.000001f ? (time - samples[before].Time) / span : 1f;
            position = Vector3.LerpUnclamped(samples[before].Position, samples[after].Position, u);
            rotation = Quaternion.Slerp(samples[before].Rotation, samples[after].Rotation, u);
            LastSampleBetweenPoses = true;
            return true;
        }
    }
}
