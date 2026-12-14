using System.Collections.Generic;
using ConsoleCards.Application.Authority;
using UnityEngine;
using UnityEngine.InputSystem;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace ConsoleCards.Prototypes.PR2
{
    /// <summary>
    /// PR-2 (network spec §8.2 and §11; Editor-only prototype, outside the game: delete this folder to remove it).
    /// One process, three tables side by side: the HOLDER (you: your held piece is predicted locally, everything else
    /// is a kinematic replica of the host), the HOST (the only real simulation: it applies your hold, your release and
    /// decides every die face) and an OBSERVER (replicas only). The links between them are simulated in process with a
    /// round trip, jitter and loss (seeded from netdiag.txt in the project folder when it asks for a worse network).
    /// It measures local responsiveness, the release hand-off (§8.2 options a and b), remote interpolation and the
    /// canonical die results. It shares no code with the game's physics: the follow and release below only mirror the
    /// production Die profile's numbers (mass, damping, release cap), so feel conclusions transfer only roughly.
    /// </summary>
    public sealed class PR2Prototype : MonoBehaviour
    {
        private const float TableSize = 6f;
        private const float DieSize = 0.25f;
        private const float PawnRadius = 0.15f;
        private const float PawnHalfHeight = 0.25f;
        private const float HeldClearance = 0.35f;
        private const float FollowSeconds = 0.05f;
        private const float MaxFollowSpeed = 20f;
        private const float DieReleaseCap = 8f;
        private const float PawnReleaseCap = 5f;
        private const float ReleaseSpinCap = 6f;
        private const float GentleSpeed = 0.45f;
        private const float SendRate = 30f;
        private const int HeaderBytes = 8;
        private const int BytesPerBody = 20;
        private const float BlendSeconds = 0.1f;
        private const float PredictTimeout = 1.5f;
        private const float MaxExtrapolation = 0.1f;
        private const float CockedDot = 0.94f;
        private const float JumpUnits = 0.5f;

        private static readonly Vector3 HolderOrigin = new Vector3(-7f, 0f, 0f);
        private static readonly Vector3 HostOrigin = Vector3.zero;
        private static readonly Vector3 ObserverOrigin = new Vector3(7f, 0f, 0f);
        private static readonly float[] RttPresets = { 0f, 50f, 100f, 200f };

        private sealed class Piece
        {
            public int Id;
            public bool Die;
            public Vector3 StartLocal;
            public Quaternion StartRotation;
            public Rigidbody Host;
            public Rigidbody Holder;
            public Transform Observer;
            public PR2ContactProbe Probe;
            public readonly PR2Track HolderTrack = new PR2Track();
            public readonly PR2Track ObserverTrack = new PR2Track();

            public bool HostHeld;
            public int HostHoldId;
            public int HostInputSeq = -1;
            public Vector3 HostTarget;
            public bool HostResting = true;
            public float StillFor;
            public int HostFace = -1;
            public int ThrowSeed;

            public bool Predicting;
            public double PredictUntil;
            public double BlendStart = -1d;
            public Vector3 BlendFromPosition;
            public Quaternion BlendFromRotation;

            public Vector3 ObserverLast;
            public bool ObserverHasLast;
        }

        private readonly List<Piece> pieces = new List<Piece>();
        private readonly PR2Link toHost = new PR2Link(11);
        private readonly PR2Link toHolder = new PR2Link(23);
        private readonly PR2Link toObserver = new PR2Link(37);
        private Camera view;

        // settings
        private float rttMs = 100f;
        private float jitterMs;
        private float lossPercent;
        private float bufferMs = 100f;
        private bool predictToContact;

        // holder state
        private Piece held;
        private int holdId;
        private int inputSeq;
        private Vector3 targetLocal;
        private readonly Vector3[] velocityHistory = new Vector3[4];
        private int velocityCount;
        private bool releaseDue;
        private int flickSpeed;
        private double flickUntil;
        private Vector3 flickDirection;

        // clocks: each receiver's estimate of (its clock - the host clock), from the samples it gets
        private double holderOffset;
        private bool holderOffsetSet;
        private double observerOffset;
        private bool observerOffsetSet;

        // host
        private int hostSeq;
        private double nextSend;
        private int bytesThisSecond;
        private double secondStart;
        private int bytesLastSecond;
        private int throwCounter;

        // measurements
        private float cursorGap;
        private float cursorGapMax;
        private float lastHitch;
        private float maxHitch;
        private int observerJumps;
        private float observerLargestJump;
        private int observerExtrapolatedFrames;
        private int holderExtrapolatedSteps;
        private int hostRests;
        private int holderResults;
        private int observerResults;
        private double holderResultDelaySum;
        private double holderResultDelayMax;
        private double observerResultDelaySum;
        private double observerResultDelayMax;
        private int cockedNudges;
        private float observerLagSum;
        private int observerLagFrames;

        private string statsText = string.Empty;
        private double nextStats;
        private GUIStyle labelStyle;
        private GUIStyle titleStyle;

#if UNITY_EDITOR
        [MenuItem("Console Cards/Prototypes/PR-2 Host physics (scratch scene, Play mode)")]
        private static void Open()
        {
            if (EditorApplication.isPlaying || !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("PR-2 prototype").AddComponent<PR2Prototype>();
            EditorApplication.EnterPlaymode();
        }

        [MenuItem("Console Cards/Prototypes/PR-2 Host physics (scratch scene, Play mode)", true)]
        private static bool CanOpen() => !EditorApplication.isPlaying;
#endif

        private void Awake()
        {
            string folder = System.IO.Path.GetDirectoryName(UnityEngine.Application.dataPath);
            if (NetDiagnosticsSwitch.Load(folder) && NetDiagnosticsSwitch.SimulatesNetwork)
            {
                rttMs = 2f * NetDiagnosticsSwitch.DelayMs;
                jitterMs = NetDiagnosticsSwitch.JitterMs;
                lossPercent = NetDiagnosticsSwitch.LossPercent;
            }

            ApplyLink();
            BuildWorld();
            ResetPieces();
        }

        // ---------- world ----------

        private void BuildWorld()
        {
            GameObject cameraObject = new GameObject("PR-2 camera");
            view = cameraObject.AddComponent<Camera>();
            view.transform.position = new Vector3(0f, 12.5f, -8.5f);
            view.transform.LookAt(new Vector3(0f, 0f, 0.8f));
            view.fieldOfView = 55f;
            view.clearFlags = CameraClearFlags.SolidColor;
            view.backgroundColor = new Color(0.08f, 0.09f, 0.1f);

            GameObject lightObject = new GameObject("PR-2 light");
            Light sun = lightObject.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.1f;
            lightObject.transform.rotation = Quaternion.Euler(55f, -30f, 0f);

            PhysicsMaterial table = new PhysicsMaterial("PR-2 table") { dynamicFriction = 0.5f, staticFriction = 0.6f, bounciness = 0.1f };
            PhysicsMaterial dice = new PhysicsMaterial("PR-2 die")
            {
                dynamicFriction = 0.4f,
                staticFriction = 0.5f,
                bounciness = 0.35f,
                bounceCombine = PhysicsMaterialCombine.Maximum,
            };
            Table(HolderOrigin, new Color(0.18f, 0.3f, 0.22f), table, true);
            Table(HostOrigin, new Color(0.22f, 0.22f, 0.32f), table, true);
            Table(ObserverOrigin, new Color(0.3f, 0.24f, 0.18f), table, false);

            Vector3[] dieStarts = { new Vector3(-1.5f, 0f, -1f), new Vector3(-0.8f, 0f, -1.4f), new Vector3(-1.2f, 0f, -0.3f) };
            Vector3[] pawnStarts = { new Vector3(0.6f, 0f, 0.2f), new Vector3(1.1f, 0f, 0.8f), new Vector3(0.2f, 0f, 1.1f) };
            for (int i = 0; i < dieStarts.Length; i++) AddPiece(true, dieStarts[i] + Vector3.up * (DieSize * 0.5f), dice);
            for (int i = 0; i < pawnStarts.Length; i++) AddPiece(false, pawnStarts[i] + Vector3.up * PawnHalfHeight, null);
        }

        private static void Table(Vector3 origin, Color color, PhysicsMaterial material, bool solid)
        {
            GameObject top = GameObject.CreatePrimitive(PrimitiveType.Cube);
            top.name = "PR-2 table";
            top.transform.position = origin + new Vector3(0f, -0.1f, 0f);
            top.transform.localScale = new Vector3(TableSize, 0.2f, TableSize);
            top.GetComponent<Renderer>().material.color = color;
            Collider topCollider = top.GetComponent<Collider>();
            if (!solid)
            {
                Object.Destroy(topCollider);
                return;
            }

            topCollider.sharedMaterial = material;
            float half = TableSize * 0.5f;
            Rim(origin + new Vector3(half + 0.1f, 0.5f, 0f), new Vector3(0.2f, 1f, TableSize + 0.4f));
            Rim(origin + new Vector3(-half - 0.1f, 0.5f, 0f), new Vector3(0.2f, 1f, TableSize + 0.4f));
            Rim(origin + new Vector3(0f, 0.5f, half + 0.1f), new Vector3(TableSize + 0.4f, 1f, 0.2f));
            Rim(origin + new Vector3(0f, 0.5f, -half - 0.1f), new Vector3(TableSize + 0.4f, 1f, 0.2f));
        }

        private static void Rim(Vector3 position, Vector3 size)
        {
            GameObject rim = new GameObject("PR-2 rim");
            rim.transform.position = position;
            rim.AddComponent<BoxCollider>().size = size;
        }

        private void AddPiece(bool die, Vector3 startLocal, PhysicsMaterial material)
        {
            Piece piece = new Piece
            {
                Id = pieces.Count,
                Die = die,
                StartLocal = startLocal,
                StartRotation = Quaternion.Euler(0f, 15f * pieces.Count, 0f),
            };
            Color color = die ? new Color(0.92f, 0.92f, 0.88f) : Color.HSVToRGB(0.08f + 0.25f * (pieces.Count - 3), 0.65f, 0.9f);
            piece.Host = Body(die, color, material, "host");
            piece.Holder = Body(die, color, material, "holder");
            piece.Probe = piece.Holder.gameObject.AddComponent<PR2ContactProbe>();
            GameObject shown = Shape(die, color, "observer");
            Object.Destroy(shown.GetComponent<Collider>());
            piece.Observer = shown.transform;
            pieces.Add(piece);
        }

        private static GameObject Shape(bool die, Color color, string role)
        {
            GameObject shape = GameObject.CreatePrimitive(die ? PrimitiveType.Cube : PrimitiveType.Cylinder);
            shape.name = $"PR-2 {(die ? "die" : "pawn")} ({role})";
            shape.transform.localScale = die
                ? Vector3.one * DieSize
                : new Vector3(PawnRadius * 2f, PawnHalfHeight, PawnRadius * 2f);
            shape.GetComponent<Renderer>().material.color = color;
            return shape;
        }

        private static Rigidbody Body(bool die, Color color, PhysicsMaterial material, string role)
        {
            GameObject shape = Shape(die, color, role);
            if (die)
            {
                shape.GetComponent<Collider>().sharedMaterial = material;
            }
            else
            {
                // a cylinder primitive's capsule collider rolls; a box of the same size stands like a pawn
                Object.DestroyImmediate(shape.GetComponent<Collider>());
                shape.AddComponent<BoxCollider>().size = new Vector3(1f, 2f, 1f);
            }

            Rigidbody body = shape.AddComponent<Rigidbody>();
            body.mass = die ? 0.12f : 0.3f;
            body.linearDamping = die ? 0.12f : 0.5f;
            body.angularDamping = 0.5f;
            body.interpolation = RigidbodyInterpolation.Interpolate;
            body.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            return body;
        }

        private void ResetPieces()
        {
            if (held != null) EndHoldLocally();
            toHost.Clear();
            toHolder.Clear();
            toObserver.Clear();
            foreach (Piece piece in pieces)
            {
                Place(piece.Host, HostOrigin + piece.StartLocal, piece.StartRotation, false);
                Place(piece.Holder, HolderOrigin + piece.StartLocal, piece.StartRotation, true);
                piece.Observer.SetPositionAndRotation(ObserverOrigin + piece.StartLocal, piece.StartRotation);
                piece.HolderTrack.Reset(piece.StartLocal, piece.StartRotation);
                piece.ObserverTrack.Reset(piece.StartLocal, piece.StartRotation);
                piece.HostHeld = false;
                piece.HostResting = true;
                piece.StillFor = 0f;
                piece.HostFace = piece.Die ? Face(piece.StartRotation) : -1;
                piece.HolderTrack.Face = piece.HostFace;
                piece.ObserverTrack.Face = piece.HostFace;
                piece.Predicting = false;
                piece.BlendStart = -1d;
                piece.ObserverHasLast = false;
            }

            holderOffsetSet = false;
            observerOffsetSet = false;
            cursorGapMax = lastHitch = maxHitch = observerLargestJump = observerLagSum = 0f;
            observerJumps = observerExtrapolatedFrames = holderExtrapolatedSteps = observerLagFrames = 0;
            hostRests = holderResults = observerResults = cockedNudges = 0;
            holderResultDelaySum = holderResultDelayMax = observerResultDelaySum = observerResultDelayMax = 0d;
            toHost.PacketsLost = toHolder.PacketsLost = toObserver.PacketsLost = 0;
        }

        private static void Place(Rigidbody body, Vector3 position, Quaternion rotation, bool kinematic)
        {
            body.isKinematic = false;
            body.linearVelocity = Vector3.zero;
            body.angularVelocity = Vector3.zero;
            body.isKinematic = kinematic;
            body.useGravity = true;
            body.position = position;
            body.rotation = rotation;
            body.transform.SetPositionAndRotation(position, rotation);
        }

        private void ApplyLink()
        {
            SetLink(toHost);
            SetLink(toHolder);
            SetLink(toObserver);
        }

        private void SetLink(PR2Link link)
        {
            link.DelayMs = rttMs * 0.5f;
            link.JitterMs = jitterMs;
            link.LossPercent = lossPercent;
        }

        // ---------- holder input (Update) ----------

        private void Update()
        {
            Mouse mouse = Mouse.current;
            if (mouse != null && flickSpeed == 0)
            {
                Vector2 point = mouse.position.ReadValue();
                bool overPanel = point.x < 370f && Screen.height - point.y < 480f;
                if (held == null && mouse.leftButton.wasPressedThisFrame && !overPanel) TryPick(point);
                if (held != null)
                {
                    AimAt(point);
                    if (mouse.leftButton.wasReleasedThisFrame) releaseDue = true;
                }
            }

            DeliverObserver(Time.timeAsDouble);
            ShowObserver(Time.timeAsDouble);
            if (Time.timeAsDouble >= nextStats)
            {
                nextStats = Time.timeAsDouble + 0.25d;
                statsText = Stats();
            }
        }

        private void TryPick(Vector2 point)
        {
            Ray ray = view.ScreenPointToRay(point);
            if (!Physics.Raycast(ray, out RaycastHit hit, 100f)) return;
            foreach (Piece piece in pieces)
            {
                if (hit.rigidbody != piece.Holder) continue;
                BeginHold(piece);
                AimAt(point);
                return;
            }
        }

        private void BeginHold(Piece piece)
        {
            held = piece;
            holdId++;
            piece.BlendStart = -1d;
            piece.Predicting = true;
            piece.Probe.Armed = false;
            piece.Holder.isKinematic = false;
            piece.Holder.useGravity = false;
            piece.Holder.WakeUp();
            velocityCount = 0;
            targetLocal = piece.Holder.position - HolderOrigin;
            toHost.Send(Time.timeAsDouble, new PR2Message { Kind = PR2Kind.HoldBegin, Piece = piece.Id, HoldId = holdId }, true);
        }

        private void AimAt(Vector2 point)
        {
            float height = (held.Die ? DieSize * 0.5f : PawnHalfHeight) + HeldClearance;
            Ray ray = view.ScreenPointToRay(point);
            if (Mathf.Abs(ray.direction.y) < 1e-4f) return;
            float distance = (height - ray.origin.y) / ray.direction.y;
            if (distance <= 0f) return;
            Vector3 local = ray.origin + ray.direction * distance - HolderOrigin;
            float limit = TableSize * 0.5f - 0.35f;
            targetLocal = new Vector3(Mathf.Clamp(local.x, -limit, limit), height, Mathf.Clamp(local.z, -limit, limit));
        }

        // A repeatable throw: die 1 is picked up and moved for a quarter second at the given speed, then let go.
        private void Flick(int speed)
        {
            if (held != null) return;
            Piece die = pieces[0];
            BeginHold(die);
            Vector3 from = die.Holder.position - HolderOrigin;
            flickDirection = new Vector3(-from.x, 0f, -from.z).normalized;
            if (flickDirection.sqrMagnitude < 0.5f) flickDirection = Vector3.right;
            targetLocal = new Vector3(from.x, DieSize * 0.5f + HeldClearance, from.z);
            flickSpeed = speed;
            flickUntil = Time.timeAsDouble + 0.25d;
        }

        // ---------- simulation (FixedUpdate) ----------

        private void FixedUpdate()
        {
            double now = Time.fixedTimeAsDouble;
            float dt = Time.fixedDeltaTime;
            DeliverHost(now);
            RunHost(now, dt);
            SendFromHost(now);
            DeliverHolder(now);
            RunHolder(now, dt);
        }

        private void DeliverHost(double now)
        {
            while (toHost.TryReceive(now, out PR2Message message))
            {
                Piece piece = pieces[message.Piece];
                switch (message.Kind)
                {
                    case PR2Kind.HoldBegin:
                        piece.HostHeld = true;
                        piece.HostHoldId = message.HoldId;
                        piece.HostInputSeq = -1;
                        piece.HostTarget = piece.Host.position - HostOrigin;
                        piece.Host.useGravity = false;
                        piece.Host.WakeUp();
                        break;
                    case PR2Kind.HoldInput:
                        if (message.HoldId != piece.HostHoldId || message.Seq <= piece.HostInputSeq) break; // spec C6
                        piece.HostInputSeq = message.Seq;
                        piece.HostTarget = message.Position;
                        break;
                    case PR2Kind.Release:
                        if (message.HoldId != piece.HostHoldId || !piece.HostHeld) break;
                        piece.HostHeld = false;
                        piece.Host.useGravity = true;
                        piece.Host.linearVelocity = message.Velocity; // clamped by the profile cap on the holder
                        piece.Host.angularVelocity = message.Angular;
                        piece.ThrowSeed = ++throwCounter;
                        break;
                }
            }
        }

        private void RunHost(double now, float dt)
        {
            foreach (Piece piece in pieces)
            {
                Rigidbody body = piece.Host;
                if (piece.HostHeld)
                {
                    Follow(body, HostOrigin + piece.HostTarget);
                    piece.HostResting = false;
                    piece.StillFor = 0f;
                    continue;
                }

                bool still = body.linearVelocity.sqrMagnitude < 0.05f * 0.05f && body.angularVelocity.sqrMagnitude < 0.15f * 0.15f;
                if (piece.HostResting)
                {
                    if (!still) piece.HostResting = false; // pushed, or let go
                    continue;
                }

                piece.StillFor = still ? piece.StillFor + dt : 0f;
                if (piece.StillFor < 0.35f) continue;
                int face = piece.Die ? Face(body.rotation) : -1;
                if (piece.Die && face == 0)
                {
                    // spec §8.1: a cocked die is nudged on the host only, with the throw's seeded random
                    System.Random random = new System.Random(piece.ThrowSeed * 7919 + cockedNudges);
                    body.AddForce(new Vector3(0f, 0.6f, 0f), ForceMode.VelocityChange);
                    body.AddTorque(new Vector3((float)random.NextDouble() - 0.5f, 0f, (float)random.NextDouble() - 0.5f) * 8f, ForceMode.VelocityChange);
                    cockedNudges++;
                    piece.StillFor = 0f;
                    continue;
                }

                piece.HostResting = true;
                piece.HostFace = face;
                if (piece.Die) hostRests++;
                PR2Message rest = new PR2Message
                {
                    Kind = PR2Kind.Rest,
                    Piece = piece.Id,
                    HostTime = now,
                    Position = body.position - HostOrigin,
                    Rotation = body.rotation,
                    Face = face,
                };
                toHolder.Send(now, rest, true);
                toObserver.Send(now, rest, true);
            }
        }

        private void SendFromHost(double now)
        {
            if (now - secondStart >= 1d)
            {
                bytesLastSecond = bytesThisSecond;
                bytesThisSecond = 0;
                secondStart = now;
            }

            if (now < nextSend) return;
            nextSend = now + 1d / SendRate;
            int awake = 0;
            foreach (Piece piece in pieces) if (!piece.HostResting) awake++;
            if (awake == 0) return; // spec §8.2: resting pieces are not streamed
            bytesThisSecond += HeaderBytes + BytesPerBody * awake;
            hostSeq++;
            toHolder.BeginPacket(now, false);
            toObserver.BeginPacket(now, false);
            foreach (Piece piece in pieces)
            {
                if (piece.HostResting) continue;
                PR2Message body = new PR2Message
                {
                    Kind = PR2Kind.Body,
                    Piece = piece.Id,
                    Seq = hostSeq,
                    HostTime = now,
                    Position = piece.Host.position - HostOrigin,
                    Rotation = piece.Host.rotation,
                    Velocity = piece.Host.linearVelocity,
                };
                toHolder.Add(body);
                toObserver.Add(body);
            }
        }

        private void DeliverHolder(double now)
        {
            while (toHolder.TryReceive(now, out PR2Message message))
            {
                Note(ref holderOffset, ref holderOffsetSet, now - message.HostTime);
                Piece piece = pieces[message.Piece];
                if (message.Kind == PR2Kind.Body)
                {
                    piece.HolderTrack.Body(message);
                }
                else if (message.Kind == PR2Kind.Rest)
                {
                    piece.HolderTrack.Rest(message);
                    if (message.Face <= 0) continue;
                    double delay = now - message.HostTime;
                    holderResults++;
                    holderResultDelaySum += delay;
                    if (delay > holderResultDelayMax) holderResultDelayMax = delay;
                }
            }
        }

        private void RunHolder(double now, float dt)
        {
            if (held != null && flickSpeed > 0)
            {
                targetLocal += flickDirection * (flickSpeed * dt);
                if (now >= flickUntil) releaseDue = true;
            }

            if (held != null)
            {
                Follow(held.Holder, HolderOrigin + targetLocal);
                velocityHistory[velocityCount % velocityHistory.Length] = held.Holder.linearVelocity;
                velocityCount++;
                cursorGap = Vector3.Distance(held.Holder.position, HolderOrigin + targetLocal);
                if (velocityCount > 10) cursorGapMax = Mathf.Max(cursorGapMax, cursorGap);
                toHost.Send(now, new PR2Message { Kind = PR2Kind.HoldInput, Piece = held.Id, HoldId = holdId, Seq = ++inputSeq, Position = targetLocal }, false);
                if (releaseDue) Release(now);
            }

            double renderTime = now - holderOffset - bufferMs / 1000d;
            foreach (Piece piece in pieces)
            {
                if (piece == held) continue;
                if (piece.Predicting)
                {
                    bool done = !predictToContact || piece.Probe.Touched || now >= piece.PredictUntil;
                    if (!done) continue;
                    BeginBlend(piece, now, renderTime);
                }

                if (!holderOffsetSet && piece.BlendStart < 0d) continue;
                if (piece.HolderTrack.Sample(renderTime, MaxExtrapolation, out Vector3 position, out Quaternion rotation)) holderExtrapolatedSteps++;
                position += HolderOrigin;
                if (piece.BlendStart >= 0d)
                {
                    float t = Mathf.Clamp01((float)((now - piece.BlendStart) / BlendSeconds));
                    position = Vector3.Lerp(piece.BlendFromPosition, position, t);
                    rotation = Quaternion.Slerp(piece.BlendFromRotation, rotation, t);
                    if (t >= 1f) piece.BlendStart = -1d;
                }

                piece.Holder.MovePosition(position);
                piece.Holder.MoveRotation(rotation);
            }
        }

        private void Release(double now)
        {
            Piece piece = held;
            releaseDue = false;
            flickSpeed = 0;
            Vector3 velocity = Vector3.zero;
            int samples = Mathf.Min(velocityCount, velocityHistory.Length);
            for (int i = 0; i < samples; i++) velocity += velocityHistory[i];
            if (samples > 0) velocity /= samples;
            velocity.y = 0f;
            velocity = Vector3.ClampMagnitude(velocity, piece.Die ? DieReleaseCap : PawnReleaseCap);
            Vector3 spin = Vector3.zero;
            if (velocity.magnitude < GentleSpeed) velocity = Vector3.zero; // gentle placement: lands where let go
            else if (piece.Die) spin = Vector3.ClampMagnitude(Vector3.Cross(Vector3.up, velocity) / (DieSize * 0.5f) * 0.5f, ReleaseSpinCap);

            toHost.Send(now, new PR2Message
            {
                Kind = PR2Kind.Release,
                Piece = piece.Id,
                HoldId = holdId,
                Position = targetLocal,
                Velocity = velocity,
                Angular = spin,
            }, true);

            piece.Holder.useGravity = true;
            piece.Holder.linearVelocity = velocity;
            piece.Holder.angularVelocity = spin;
            piece.Probe.Touched = false;
            piece.Probe.Armed = true;
            piece.PredictUntil = now + PredictTimeout;
            held = null; // (a) blends on the next step; (b) keeps predicting until the first contact
        }

        private void EndHoldLocally()
        {
            held.Predicting = false;
            held.Holder.useGravity = true;
            held.Holder.isKinematic = true;
            held = null;
            releaseDue = false;
            flickSpeed = 0;
        }

        private void BeginBlend(Piece piece, double now, double renderTime)
        {
            piece.Predicting = false;
            piece.Probe.Armed = false;
            piece.Holder.isKinematic = true;
            piece.BlendStart = now;
            piece.BlendFromPosition = piece.Holder.position;
            piece.BlendFromRotation = piece.Holder.rotation;
            piece.HolderTrack.Sample(renderTime, MaxExtrapolation, out Vector3 stream, out _);
            lastHitch = Vector3.Distance(piece.BlendFromPosition, HolderOrigin + stream);
            maxHitch = Mathf.Max(maxHitch, lastHitch);
        }

        private static void Follow(Rigidbody body, Vector3 target)
        {
            Vector3 desired = Vector3.ClampMagnitude((target - body.position) / FollowSeconds, MaxFollowSpeed);
            body.linearVelocity = Vector3.Lerp(body.linearVelocity, desired, 0.5f);
            Quaternion upright = Quaternion.Euler(0f, body.rotation.eulerAngles.y, 0f);
            (upright * Quaternion.Inverse(body.rotation)).ToAngleAxis(out float angle, out Vector3 axis);
            if (angle > 180f) angle -= 360f;
            body.angularVelocity = float.IsInfinity(axis.x) || float.IsNaN(axis.x) || Mathf.Abs(angle) < 0.01f
                ? Vector3.zero
                : Vector3.ClampMagnitude(axis * (angle * Mathf.Deg2Rad / 0.1f), 10f);
        }

        // The face up: +Y 1, -Y 6, +X 2, -X 5, +Z 3, -Z 4. 0 when no face is up enough (cocked).
        private static int Face(Quaternion rotation)
        {
            Vector3 up = Quaternion.Inverse(rotation) * Vector3.up;
            float ax = Mathf.Abs(up.x);
            float ay = Mathf.Abs(up.y);
            float az = Mathf.Abs(up.z);
            if (ay >= ax && ay >= az) return ay < CockedDot ? 0 : up.y > 0f ? 1 : 6;
            if (ax >= az) return ax < CockedDot ? 0 : up.x > 0f ? 2 : 5;
            return az < CockedDot ? 0 : up.z > 0f ? 3 : 4;
        }

        private static void Note(ref double offset, ref bool set, double sample)
        {
            // the fastest delivery seen so far, drifting up slowly (jitter is absorbed by the buffer)
            if (!set || sample < offset)
            {
                offset = sample;
                set = true;
            }
            else
            {
                offset += (sample - offset) * 0.002d;
            }
        }

        // ---------- observer (Update) ----------

        private void DeliverObserver(double now)
        {
            while (toObserver.TryReceive(now, out PR2Message message))
            {
                Note(ref observerOffset, ref observerOffsetSet, now - message.HostTime);
                Piece piece = pieces[message.Piece];
                if (message.Kind == PR2Kind.Body)
                {
                    piece.ObserverTrack.Body(message);
                }
                else if (message.Kind == PR2Kind.Rest)
                {
                    piece.ObserverTrack.Rest(message);
                    if (message.Face <= 0) continue;
                    double delay = now - message.HostTime;
                    observerResults++;
                    observerResultDelaySum += delay;
                    if (delay > observerResultDelayMax) observerResultDelayMax = delay;
                }
            }
        }

        private void ShowObserver(double now)
        {
            if (!observerOffsetSet) return;
            double renderTime = now - observerOffset - bufferMs / 1000d;
            foreach (Piece piece in pieces)
            {
                if (piece.ObserverTrack.Sample(renderTime, MaxExtrapolation, out Vector3 position, out Quaternion rotation)) observerExtrapolatedFrames++;
                position += ObserverOrigin;
                if (piece.ObserverHasLast)
                {
                    float jump = Vector3.Distance(position, piece.ObserverLast);
                    observerLargestJump = Mathf.Max(observerLargestJump, jump);
                    if (jump > JumpUnits) observerJumps++;
                }

                if (!piece.HostResting)
                {
                    observerLagSum += Vector3.Distance(position - ObserverOrigin, piece.Host.position - HostOrigin);
                    observerLagFrames++;
                }

                piece.ObserverLast = position;
                piece.ObserverHasLast = true;
                piece.Observer.SetPositionAndRotation(position, rotation);
            }
        }

        // ---------- overlay ----------

        private string Stats()
        {
            float upload = bytesLastSecond / 1024f;
            return $"Held piece to cursor (local): {cursorGap:0.00} u now, {cursorGapMax:0.00} u max\n"
                + $"Release hand-off jump on holder: last {lastHitch:0.00} u, max {maxHitch:0.00} u\n"
                + $"Observer jumps > {JumpUnits:0.0} u in one frame: {observerJumps} (largest {observerLargestJump:0.00} u)\n"
                + $"Observer behind host while moving: {(observerLagFrames > 0 ? observerLagSum / observerLagFrames : 0f):0.00} u average\n"
                + $"Extrapolated: observer {observerExtrapolatedFrames} frames, holder {holderExtrapolatedSteps} steps\n"
                + $"Die results from host: {hostRests}; shown on holder {holderResults}, observer {observerResults}\n"
                + $"Result delay: holder {Ms(holderResultDelaySum, holderResults)} avg / {holderResultDelayMax * 1000d:0} max ms; "
                + $"observer {Ms(observerResultDelaySum, observerResults)} avg / {observerResultDelayMax * 1000d:0} max ms\n"
                + $"Cocked dice nudged on host: {cockedNudges}\n"
                + $"Host upload: {upload:0.0} KB/s per client (x3 clients {upload * 3f:0.0} KB/s)\n"
                + $"Packets lost: to host {toHost.PacketsLost}, to holder {toHolder.PacketsLost}, to observer {toObserver.PacketsLost}; "
                + $"late dropped {DroppedLate()}";
        }

        private static string Ms(double sum, int count) => count > 0 ? (sum / count * 1000d).ToString("0") : "-";

        private int DroppedLate()
        {
            int dropped = 0;
            foreach (Piece piece in pieces) dropped += piece.HolderTrack.DroppedLate + piece.ObserverTrack.DroppedLate;
            return dropped;
        }

        private void OnGUI()
        {
            if (labelStyle == null)
            {
                labelStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 15 };
                titleStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 14 };
            }

            GUILayout.BeginArea(new Rect(8f, 8f, 360f, 470f), GUI.skin.box);
            GUILayout.Label("PR-2 host physics prototype (Editor only)");
            GUILayout.BeginHorizontal();
            GUILayout.Label($"RTT {rttMs:0} ms", GUILayout.Width(90f));
            foreach (float preset in RttPresets)
            {
                if (GUILayout.Button(preset.ToString("0"))) rttMs = preset;
            }

            GUILayout.EndHorizontal();
            jitterMs = Slider($"Jitter up to {jitterMs:0} ms", jitterMs, 0f, 50f);
            lossPercent = Slider($"Loss {lossPercent:0.0} %", lossPercent, 0f, 10f);
            bufferMs = Slider($"Buffer {bufferMs:0} ms", bufferMs, 30f, 200f);
            ApplyLink();
            GUILayout.BeginHorizontal();
            if (GUILayout.Toggle(!predictToContact, "(a) blend at once", "Button")) predictToContact = false;
            if (GUILayout.Toggle(predictToContact, "(b) predict to contact", "Button")) predictToContact = true;
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("Flick die 1:", GUILayout.Width(80f));
            if (GUILayout.Button("slow")) Flick(2);
            if (GUILayout.Button("medium")) Flick(5);
            if (GUILayout.Button("fast")) Flick(9);
            if (GUILayout.Button("Reset")) ResetPieces();
            GUILayout.EndHorizontal();
            GUILayout.Label(statsText);
            GUILayout.EndArea();

            Title(HolderOrigin, "HOLDER (you)");
            Title(HostOrigin, "HOST (truth)");
            Title(ObserverOrigin, "OBSERVER");
            foreach (Piece piece in pieces)
            {
                if (!piece.Die) continue;
                Label(piece.Host.position, piece.HostResting ? piece.HostFace : -2);
                Label(piece.Holder.position, piece.HolderTrack.Resting && piece != held && !piece.Predicting ? piece.HolderTrack.Face : -2);
                Label(piece.Observer.position, piece.ObserverTrack.Resting ? piece.ObserverTrack.Face : -2);
            }
        }

        private static float Slider(string label, float value, float min, float max)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(140f));
            value = GUILayout.HorizontalSlider(value, min, max);
            GUILayout.EndHorizontal();
            return value;
        }

        private void Title(Vector3 origin, string text)
        {
            Vector3 screen = view.WorldToScreenPoint(origin + new Vector3(0f, 0f, -TableSize * 0.5f - 0.5f));
            if (screen.z <= 0f) return;
            GUI.Label(new Rect(screen.x - 90f, Screen.height - screen.y - 12f, 180f, 24f), text, titleStyle);
        }

        private void Label(Vector3 position, int face)
        {
            Vector3 screen = view.WorldToScreenPoint(position + Vector3.up * 0.35f);
            if (screen.z <= 0f) return;
            string text = face > 0 ? face.ToString() : face == 0 ? "cocked" : "...";
            GUI.Label(new Rect(screen.x - 30f, Screen.height - screen.y - 12f, 60f, 24f), text, labelStyle);
        }
    }
}
