using System;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Presentation.Coordinates;
using UnityEngine;
using UnityCamera = UnityEngine.Camera;

namespace ConsoleCards.Presentation.Camera
{
    public enum TabletopCameraPreset
    {
        Close,
        Mid,
        Board,
        TopDown,
    }

    [Serializable]
    public sealed class TabletopCameraPresetTuning
    {
        [SerializeField] internal float pitchDegrees = 72f;
        [SerializeField] internal float yawOffsetDegrees;
        [SerializeField] internal float framingPadding = 0.65f;
        [SerializeField] internal float distanceMultiplier = 1f;
        [SerializeField] internal bool includeLocalPlayerArea = true;
        [SerializeField] internal bool includeBoardArea;
        [SerializeField] internal bool showControllerMappingArea;

        public float PitchDegrees => pitchDegrees;
        public float YawOffsetDegrees => yawOffsetDegrees;
        public float FramingPadding => framingPadding;
        public float DistanceMultiplier => distanceMultiplier;
        public bool IncludeLocalPlayerArea => includeLocalPlayerArea;
        public bool IncludeBoardArea => includeBoardArea;
        public bool ShowControllerMappingArea => showControllerMappingArea;
    }

    /// <summary>
    /// Owns the local, Presentation-only Tabletop Camera pose. Presets provide reusable
    /// framing starts; free navigation always remains available afterward.
    /// </summary>
    public sealed class TabletopCameraController : MonoBehaviour
    {
        [Header("Rig")]
        [SerializeField] internal UnityCamera targetCamera;
        [SerializeField] internal Transform cameraRig;
        [SerializeField] internal float worldUnitsPerTableUnit = 1f;
        [SerializeField] internal float cameraHeight = 10f;
        [SerializeField] internal float initialDistance = 16f;
        [SerializeField] internal float initialPitchDegrees = 78f;
        [SerializeField] internal float initialYawDegrees;
        [SerializeField] internal float tabletopHeight;
        [SerializeField, Range(1f, 179f)] internal float perspectiveFieldOfView = 50f;
        [SerializeField] internal bool topDownUsesOrthographic = true;

        [Header("Feedback effects (doc 25) — always return, never move the view")]
        [SerializeField] internal float kickFrequency = 26f;
        [SerializeField, Range(0f, 1f)] internal float glanceStrength = 0.35f;

        [Header("Zoom / Distance")]
        [SerializeField] internal float minimumOrthographicSize = 2f;
        [SerializeField] internal float maximumOrthographicSize = 20f;
        [SerializeField] internal float initialOrthographicSize = 5f;
        [SerializeField] internal float minimumDistance = 3f;
        [SerializeField] internal float maximumDistance = 32f;
        [SerializeField] internal float zoomSpeed = 22.5f;

        [Header("Navigation")]
        [SerializeField] internal float orbitDegreesPerPixel = 0.18f;
        [SerializeField] internal float panDistanceScale = 0.085f;
        [SerializeField] internal float minimumPitchDegrees = 32f;
        [SerializeField] internal float maximumPitchDegrees = 89.5f;
        [SerializeField] internal float motionSmoothing = 0.09f;
        [Tooltip("Owner, 2026-11-03 (\"smooth the zoom like Tabletop Simulator\"): how long a wheel step glides, in seconds.")]
        [SerializeField] internal float zoomSmoothing = 0.16f;
        [Tooltip("Owner, 2026-11-03: how much one wheel notch zooms (0.2: a fifth of the distance per notch).")]
        [SerializeField, Range(0.05f, 0.6f)] internal float zoomPerNotch = 0.25f;
        [Tooltip("Owner, 2026-11-03 (the hand view): view 1 looks at your Console from your seat at this angle, with the board's near edge beyond it (0: the Close view's own pitch).")]
        [SerializeField, Range(0f, 89f)] internal float closeViewSeatPitch = 50f;
        [Tooltip("How much further back view 1 sits than a tight fit of your Console and hand (1: tight).")]
        [SerializeField, Range(1f, 3f)] internal float closeViewSeatDistance = 1.5f;
        [SerializeField] internal float presetTransitionDuration = 0.32f;
        [SerializeField] internal float initialGameFramingDistanceMultiplier = 0.85f;

        [Header("Game intro (CAM-1: entering a game from the menu)")]
        [Tooltip("Seconds of the first move: from high above the table in to a close look at the board.")]
        [SerializeField, Min(0f)] internal float introApproachSeconds = 1.7f;
        [Tooltip("Seconds of the second move: out from the board to your seat's view.")]
        [SerializeField, Min(0f)] internal float introSettleSeconds = 1.4f;
        [Tooltip("Where the intro starts, turned this many degrees from your seat's view.")]
        [SerializeField] internal float introStartYawOffset = -55f;
        [SerializeField, Range(30f, 89.5f)] internal float introStartPitch = 86f;
        [Tooltip("The close look at the board: this much of your seat view's distance.")]
        [SerializeField, Range(0.3f, 1f)] internal float introCloseDistanceFactor = 0.62f;

        [Header("Authored Views")]
        [SerializeField] internal TabletopCameraPresetTuning closeView = new TabletopCameraPresetTuning
        {
            pitchDegrees = 78f,
            framingPadding = 0.55f,
            distanceMultiplier = 0.9f,
            includeLocalPlayerArea = true,
            includeBoardArea = false,
            showControllerMappingArea = true,
        };
        [SerializeField] internal TabletopCameraPresetTuning midView = new TabletopCameraPresetTuning
        {
            pitchDegrees = 66f,
            framingPadding = 0.8f,
            distanceMultiplier = 1f,
            includeLocalPlayerArea = true,
            includeBoardArea = true,
            showControllerMappingArea = false,
        };
        [SerializeField] internal TabletopCameraPresetTuning boardView = new TabletopCameraPresetTuning
        {
            pitchDegrees = 72f,
            framingPadding = 1f,
            distanceMultiplier = 1.08f,
            includeLocalPlayerArea = false,
            includeBoardArea = true,
            showControllerMappingArea = false,
        };
        [SerializeField] internal TabletopCameraPresetTuning topDownView = new TabletopCameraPresetTuning
        {
            pitchDegrees = 89.5f,
            framingPadding = 0.9f,
            distanceMultiplier = 1f,
            includeLocalPlayerArea = false,
            includeBoardArea = true,
            showControllerMappingArea = false,
        };
        private GameObject controllerMappingAreaRoot;

        private TabletopCoordinateConverter coordinateConverter;
        private bool isInitialized;
        private bool hasLocalPlayerBounds;
        private bool hasBoardBounds;
        private bool hasRelevantPlayerBounds;
        private bool hasControllerMappingBounds;
        private bool hasLocalSeatAnchor;
        private Bounds localPlayerBounds;
        private Bounds boardBounds;
        private Bounds relevantPlayerBounds;
        private Bounds controllerMappingBounds;
        private bool hasWholeTableBounds;
        private Bounds wholeTableBounds;
        private Vector3 localSeatAnchor;
        private float localSeatYawDegrees;

        private Vector3 currentPivot;
        private Vector3 targetPivot;
        private float currentYawDegrees;
        private float targetYawDegrees;
        private float currentPitchDegrees;
        private float targetPitchDegrees;
        private float currentDistance;
        private float targetDistance;
        private float currentOrthographicSize;
        private float targetOrthographicSize;
        private Vector3 pivotVelocity;
        private float yawVelocity;
        private float pitchVelocity;
        private float distanceVelocity;
        private float orthographicSizeVelocity;

        private bool transitionActive;
        private float transitionElapsed;
        private float transitionDuration;
        private Vector3 transitionStartPivot;
        private float transitionStartYaw;
        private float transitionStartPitch;
        private float transitionStartDistance;
        private float transitionStartOrthographicSize;
        private bool usesOrthographicProjection;
        private bool introEasing;
        private const float MinimumPresetSeconds = 0.5f;

        /// <summary>CAM-1: the game intro is still flying (the HUD waits for it).</summary>
        public bool IsPlayingIntro => introEasing && transitionActive;
        private bool introLegPending;
        private Vector3 introFinalPivot;
        private float introFinalYaw;
        private float introFinalPitch;
        private float introFinalDistance;

        private float kickAmplitude;
        private float kickSeconds;
        private float kickElapsed = -1f;
        private Vector3 glancePoint;
        private float glanceSeconds;
        private float glanceElapsed = -1f;

        public TabletopCameraState State { get; private set; }
        public UnityCamera TargetCamera => targetCamera;
        public Transform CameraRig => cameraRig;
        public float YawDegrees => targetYawDegrees;
        public float PitchDegrees => targetPitchDegrees;
        public float Distance => targetDistance;
        public bool HasFramingTargets => hasLocalPlayerBounds
            || hasBoardBounds
            || hasRelevantPlayerBounds
            || hasLocalSeatAnchor;
        public bool IsInitialized => isInitialized;

        private void Awake()
        {
            if (!ValidateConfiguration())
            {
                enabled = false;
                return;
            }

            State = new TabletopCameraState(
                TableCoordinate.Zero,
                initialOrthographicSize,
                minimumOrthographicSize,
                maximumOrthographicSize);
            coordinateConverter = new TabletopCoordinateConverter(worldUnitsPerTableUnit, tabletopHeight, 0f, 0f);
            currentPivot = targetPivot = coordinateConverter.ToWorldPosition(State.FocusCoordinate);
            currentYawDegrees = targetYawDegrees = NormalizeYaw(initialYawDegrees);
            currentPitchDegrees = targetPitchDegrees = ClampPitch(initialPitchDegrees);
            currentDistance = targetDistance = Mathf.Clamp(initialDistance, minimumDistance, maximumDistance);
            currentOrthographicSize = targetOrthographicSize = State.OrthographicSize;
            usesOrthographicProjection = false;
            isInitialized = true;

            ApplyCurrentPose();
        }

        /// <summary>A short shake that fades out (a Trap, an elimination). The view itself does not move.</summary>
        public void Kick(float amplitude, float seconds)
        {
            if (amplitude <= 0f || seconds <= 0f) return;
            kickAmplitude = Mathf.Max(amplitude, kickAmplitude * KickRemaining());
            kickSeconds = seconds;
            kickElapsed = 0f;
        }

        /// <summary>Leans the view toward a point and back again (an event elsewhere on the board).</summary>
        public void Glance(Vector3 worldPoint, float seconds)
        {
            if (seconds <= 0f) return;
            glancePoint = worldPoint;
            glanceSeconds = seconds;
            glanceElapsed = 0f;
        }

        private float KickRemaining() =>
            kickSeconds > 0f && kickElapsed >= 0f ? Mathf.Clamp01(1f - (kickElapsed / kickSeconds)) : 0f;

        private void LateUpdate()
        {
            if (!isInitialized)
            {
                return;
            }

            float deltaTime = Time.unscaledDeltaTime;
            if (kickElapsed >= 0f)
            {
                kickElapsed += deltaTime;
                if (kickElapsed >= kickSeconds) kickElapsed = -1f;
            }

            if (glanceElapsed >= 0f)
            {
                glanceElapsed += deltaTime;
                if (glanceElapsed >= glanceSeconds) glanceElapsed = -1f;
            }

            if (transitionActive)
            {
                transitionElapsed += deltaTime;
                float progress = transitionDuration <= 0f
                    ? 1f
                    : Mathf.Clamp01(transitionElapsed / transitionDuration);
                // CAM-1 / SMOOTH-1 (owner, 2026-10-31: "smooth ... implement those"): every camera move starts and ends
                // softly (smootherstep).
                float eased = progress * progress * progress * ((progress * ((progress * 6f) - 15f)) + 10f);
                currentPivot = Vector3.Lerp(transitionStartPivot, targetPivot, eased);
                currentYawDegrees = Mathf.LerpAngle(transitionStartYaw, targetYawDegrees, eased);
                currentPitchDegrees = Mathf.Lerp(transitionStartPitch, targetPitchDegrees, eased);
                currentDistance = Mathf.Lerp(transitionStartDistance, targetDistance, eased);
                currentOrthographicSize = Mathf.Lerp(
                    transitionStartOrthographicSize,
                    targetOrthographicSize,
                    eased);
                if (progress >= 1f)
                {
                    transitionActive = false;
                    ResetSmoothingVelocities();
                    if (introLegPending)
                    {
                        introLegPending = false; // CAM-1: from the board out to your seat
                        BeginIntroLeg(introFinalPivot, introFinalYaw, introFinalPitch, introFinalDistance, introSettleSeconds);
                    }
                    else
                    {
                        introEasing = false;
                    }
                }
            }
            else
            {
                float smoothTime = Mathf.Max(0.0001f, motionSmoothing);
                currentPivot = Vector3.SmoothDamp(
                    currentPivot,
                    targetPivot,
                    ref pivotVelocity,
                    smoothTime,
                    Mathf.Infinity,
                    deltaTime);
                currentYawDegrees = Mathf.SmoothDampAngle(
                    currentYawDegrees,
                    targetYawDegrees,
                    ref yawVelocity,
                    smoothTime,
                    Mathf.Infinity,
                    deltaTime);
                currentPitchDegrees = Mathf.SmoothDampAngle(
                    currentPitchDegrees,
                    targetPitchDegrees,
                    ref pitchVelocity,
                    smoothTime,
                    Mathf.Infinity,
                    deltaTime);
                float zoomTime = Mathf.Max(smoothTime, zoomSmoothing); // the zoom glides a little longer than a turn
                currentDistance = Mathf.SmoothDamp(
                    currentDistance,
                    targetDistance,
                    ref distanceVelocity,
                    zoomTime,
                    Mathf.Infinity,
                    deltaTime);
                currentOrthographicSize = Mathf.SmoothDamp(
                    currentOrthographicSize,
                    targetOrthographicSize,
                    ref orthographicSizeVelocity,
                    zoomTime,
                    Mathf.Infinity,
                    deltaTime);
            }

            ApplyCurrentPose();
        }

        public void Pan(double deltaX, double deltaY)
        {
            EnsureInitialized();
            State.Pan(deltaX, deltaY);
            currentPivot = targetPivot = coordinateConverter.ToWorldPosition(State.FocusCoordinate);
            CancelTransition();
            ApplyCurrentPose();
        }

        public void Zoom(float delta)
        {
            EnsureInitialized();
            State.Zoom(delta);
            currentOrthographicSize = targetOrthographicSize = State.OrthographicSize;
            currentDistance = targetDistance = DistanceForOrthographicSize(State.OrthographicSize);
            CancelTransition();
            ApplyCurrentPose();
        }

        public void Focus(TableCoordinate coordinate)
        {
            EnsureInitialized();
            State.SetFocus(coordinate);
            currentPivot = targetPivot = coordinateConverter.ToWorldPosition(coordinate);
            CancelTransition();
            ApplyCurrentPose();
        }

        public void Focus(TableCoordinate coordinate, float orthographicSize)
        {
            EnsureInitialized();
            State.SetFocus(coordinate, orthographicSize);
            currentPivot = targetPivot = coordinateConverter.ToWorldPosition(coordinate);
            currentOrthographicSize = targetOrthographicSize = State.OrthographicSize;
            currentDistance = targetDistance = DistanceForOrthographicSize(State.OrthographicSize);
            CancelTransition();
            ApplyCurrentPose();
        }

        public void PanFromScreen(Vector2 screenDelta, bool keyboardInput)
        {
            EnsureInitialized();
            ValidateFinite(screenDelta, nameof(screenDelta));
            InterruptTransitionForNavigation();

            Quaternion orientation = Quaternion.Euler(targetPitchDegrees, targetYawDegrees, 0f);
            Vector3 right = Vector3.ProjectOnPlane(orientation * Vector3.right, Vector3.up).normalized;
            Vector3 up = Vector3.ProjectOnPlane(orientation * Vector3.up, Vector3.up).normalized;
            if (up.sqrMagnitude <= 0.0001f)
            {
                up = Vector3.ProjectOnPlane(orientation * Vector3.forward, Vector3.up).normalized;
            }

            float distanceScale = Mathf.Max(0.1f, targetDistance * panDistanceScale);
            Vector3 worldDelta = keyboardInput
                ? ((right * screenDelta.x) + (up * screenDelta.y)) * distanceScale
                : ((right * -screenDelta.x) + (up * -screenDelta.y)) * distanceScale;
            SetTargetPivot(targetPivot + worldDelta);
        }

        public void Orbit(Vector2 pointerDelta)
        {
            EnsureInitialized();
            ValidateFinite(pointerDelta, nameof(pointerDelta));
            InterruptTransitionForNavigation();
            SwitchProjection(false, true);
            targetYawDegrees = NormalizeYaw(targetYawDegrees + (pointerDelta.x * orbitDegreesPerPixel));
            targetPitchDegrees = ClampPitch(targetPitchDegrees - (pointerDelta.y * orbitDegreesPerPixel));
        }

        public void ZoomAtScreenPoint(Vector2 screenPosition, float inputDelta)
        {
            EnsureInitialized();
            ValidateFinite(screenPosition, nameof(screenPosition));
            ValidateFinite(inputDelta, nameof(inputDelta));
            if (Mathf.Approximately(inputDelta, 0f))
            {
                return;
            }

            InterruptTransitionForNavigation();
            float previousZoom = usesOrthographicProjection
                ? targetOrthographicSize
                : targetDistance;
            // Owner, 2026-11-03: each wheel notch zooms a good share of the distance (a few notches go from the
            // whole table to a close look), always toward the middle of the view. One notch arrives as 0.01 here
            // (the wheel's 1 times the input's sensitivity); a burst is capped so a fast spin cannot jump.
            float notches = Mathf.Clamp(inputDelta * 100f, -4f, 4f);
            float step = Mathf.Exp(notches * zoomPerNotch);
            float nextZoom = usesOrthographicProjection
                ? Mathf.Clamp(
                    previousZoom * step,
                    minimumOrthographicSize,
                    maximumOrthographicSize)
                : Mathf.Clamp(
                    previousZoom * step,
                    minimumDistance,
                    maximumDistance);
            if (Mathf.Approximately(previousZoom, nextZoom))
            {
                return;
            }

            if (usesOrthographicProjection)
            {
                targetOrthographicSize = nextZoom;
            }
            else
            {
                targetDistance = nextZoom;
                targetOrthographicSize = Mathf.Clamp(
                    PerspectiveHalfHeight(nextZoom),
                    minimumOrthographicSize,
                    maximumOrthographicSize);
            }

            State.SetFocus(coordinateConverter.ToTableCoordinate(targetPivot));
            State.SetOrthographicSize(targetOrthographicSize);
        }

        public void ConfigureFramingTargets(
            Bounds? localBounds,
            Bounds? sharedBoardBounds,
            float seatFacingYawDegrees,
            Bounds? mappingAreaBounds = null,
            GameObject mappingAreaRoot = null,
            Vector3? seatAnchor = null,
            Bounds? surroundingPlayerBounds = null)
        {
            EnsureInitialized();
            if (localBounds.HasValue)
            {
                ValidateBounds(localBounds.Value, nameof(localBounds));
            }

            if (sharedBoardBounds.HasValue)
            {
                ValidateBounds(sharedBoardBounds.Value, nameof(sharedBoardBounds));
            }

            ValidateFinite(seatFacingYawDegrees, nameof(seatFacingYawDegrees));
            if (mappingAreaBounds.HasValue)
            {
                ValidateBounds(mappingAreaBounds.Value, nameof(mappingAreaBounds));
            }

            if (seatAnchor.HasValue && !IsFinite(seatAnchor.Value))
            {
                throw new ArgumentOutOfRangeException(nameof(seatAnchor));
            }

            if (surroundingPlayerBounds.HasValue)
            {
                ValidateBounds(surroundingPlayerBounds.Value, nameof(surroundingPlayerBounds));
            }

            localPlayerBounds = localBounds.GetValueOrDefault();
            boardBounds = sharedBoardBounds.GetValueOrDefault();
            relevantPlayerBounds = surroundingPlayerBounds.GetValueOrDefault();
            controllerMappingBounds = mappingAreaBounds.GetValueOrDefault();
            localSeatAnchor = seatAnchor.GetValueOrDefault();
            hasLocalPlayerBounds = localBounds.HasValue;
            hasBoardBounds = sharedBoardBounds.HasValue;
            hasRelevantPlayerBounds = surroundingPlayerBounds.HasValue;
            hasControllerMappingBounds = mappingAreaBounds.HasValue;
            hasLocalSeatAnchor = seatAnchor.HasValue;
            localSeatYawDegrees = NormalizeYaw(seatFacingYawDegrees);
            controllerMappingAreaRoot = mappingAreaRoot;
        }

        /// <summary>
        /// CAM-FRAME (owner, 2026-11-29: "whole table, edges in view"): the measured table, rim included. The Board view
        /// (the opening view of a game) frames it too, so a piece put back at the table's edge is never off screen.
        /// </summary>
        public void SetWholeTableBounds(Bounds? table)
        {
            EnsureInitialized();
            if (table.HasValue) ValidateBounds(table.Value, nameof(table));
            hasWholeTableBounds = table.HasValue;
            wholeTableBounds = table.GetValueOrDefault();
        }

        // The opening view no longer zooms in past the whole table once the table is framed.
        private float InitialGameFramingMultiplier => hasWholeTableBounds ? 1f : initialGameFramingDistanceMultiplier;

        public void ClearFramingTargets()
        {
            hasLocalPlayerBounds = false;
            hasBoardBounds = false;
            hasRelevantPlayerBounds = false;
            hasControllerMappingBounds = false;
            hasLocalSeatAnchor = false;
            localPlayerBounds = default;
            boardBounds = default;
            relevantPlayerBounds = default;
            controllerMappingBounds = default;
            localSeatAnchor = default;
            localSeatYawDegrees = 0f;
            hasWholeTableBounds = false;
            wholeTableBounds = default;
            if (controllerMappingAreaRoot != null)
            {
                controllerMappingAreaRoot.SetActive(false);
            }
            controllerMappingAreaRoot = null;

        }

        public bool ShowPreset(TabletopCameraPreset preset, bool immediate = false)
        {
            return ShowPreset(preset, immediate, 1f);
        }

        /// <summary>
        /// Moves to a preset over <paramref name="transitionSeconds"/> (eased), for slow, deliberate moves such as
        /// travelling to another seat. Navigation input still interrupts it.
        /// </summary>
        public bool ShowPreset(TabletopCameraPreset preset, float transitionSeconds)
        {
            return ShowPreset(preset, false, 1f, transitionSeconds);
        }

        private bool ShowPreset(
            TabletopCameraPreset preset,
            bool immediate,
            float framingDistanceMultiplier,
            float transitionSeconds = -1f)
        {
            EnsureInitialized();
            ValidateFinite(framingDistanceMultiplier, nameof(framingDistanceMultiplier));
            if (framingDistanceMultiplier <= 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(framingDistanceMultiplier));
            }

            TabletopCameraPresetTuning tuning = ResolvePreset(preset);
            if (!TryResolvePresetBounds(
                    preset,
                    tuning,
                    out Bounds framingBounds,
                    out _,
                    out _))
            {
                return false;
            }

            FramePreset(preset, tuning, framingBounds, immediate, framingDistanceMultiplier, transitionSeconds);
            return true;
        }

        /// <summary>
        /// The top view framing the given world area (for example the whole table in Table mode), whatever the game's
        /// own areas are.
        /// </summary>
        public void ShowTopDownView(Bounds framingBounds, bool immediate = false)
        {
            EnsureInitialized();
            ValidateBounds(framingBounds, nameof(framingBounds));
            FramePreset(
                TabletopCameraPreset.TopDown,
                ResolvePreset(TabletopCameraPreset.TopDown),
                framingBounds,
                immediate,
                1f,
                -1f);
        }

        /// <summary>
        /// The height of the table's top in the world (the scene's authored value can be stale once the table is
        /// measured). The camera's pivot rests on it, so panning and the views stay on the table.
        /// </summary>
        public void SetTabletopHeight(float height)
        {
            EnsureInitialized();
            ValidateFinite(height, nameof(height));
            tabletopHeight = height;
            targetPivot.y = height;
            currentPivot.y = height;
            transitionStartPivot.y = height;
        }

        private void FramePreset(
            TabletopCameraPreset preset,
            TabletopCameraPresetTuning tuning,
            Bounds framingBounds,
            bool immediate,
            float framingDistanceMultiplier,
            float transitionSeconds)
        {
            float pitch = ClampPitch(preset == TabletopCameraPreset.Close && closeViewSeatPitch > 0f
                ? closeViewSeatPitch
                : tuning.PitchDegrees);
            float yaw = NormalizeYaw(localSeatYawDegrees + tuning.YawOffsetDegrees);
            Quaternion rotation = Quaternion.Euler(pitch, yaw, 0f);
            float size = CalculateOrthographicSize(
                framingBounds,
                rotation,
                tuning.FramingPadding);
            bool useOrthographicProjection = preset == TabletopCameraPreset.TopDown
                && topDownUsesOrthographic;
            float fittedDistance = useOrthographicProjection
                ? DistanceForOrthographicSize(size)
                : CalculatePerspectiveDistance(
                    framingBounds,
                    rotation,
                    tuning.FramingPadding);
            float distance = Mathf.Clamp(
                fittedDistance
                    * Mathf.Max(0.01f, tuning.DistanceMultiplier)
                    * framingDistanceMultiplier
                    * (preset == TabletopCameraPreset.Close && closeViewSeatPitch > 0f ? closeViewSeatDistance : 1f),
                minimumDistance,
                maximumDistance);
            Vector3 pivot = framingBounds.center;
            pivot.y = tabletopHeight;

            SetPresetTarget(
                pivot,
                yaw,
                pitch,
                distance,
                size,
                useOrthographicProjection,
                immediate,
                transitionSeconds);
            if (controllerMappingAreaRoot != null)
            {
                controllerMappingAreaRoot.SetActive(
                    tuning.ShowControllerMappingArea && hasControllerMappingBounds);
            }
        }

        public bool ShowCloseView(bool immediate = false)
        {
            return ShowPreset(TabletopCameraPreset.Close, immediate);
        }

        public bool ShowMidView(bool immediate = false)
        {
            return ShowPreset(TabletopCameraPreset.Mid, immediate);
        }

        public bool ShowBoardView(bool immediate = false)
        {
            return ShowPreset(TabletopCameraPreset.Board, immediate);
        }

        public bool ShowTopDownView(bool immediate = false)
        {
            return ShowPreset(TabletopCameraPreset.TopDown, immediate);
        }

        public bool ShowInitialGameView(bool immediate = false)
        {
            return ShowPreset(
                TabletopCameraPreset.Board,
                immediate,
                InitialGameFramingMultiplier);
        }

        /// <summary>
        /// CAM-1 (owner, 2026-10-30: "a proper introduction ... smooth camera zoom in, smooth camera zoom out where the
        /// angle is for the players"): entering a game, the camera starts high above the table, glides in to a close
        /// look at the board, then out to your seat's view (the Board view). Any camera input stops it where it is.
        /// False when the game has no board to frame (then nothing moved).
        /// </summary>
        public bool PlayGameIntro()
        {
            EnsureInitialized();
            if (!ShowPreset(TabletopCameraPreset.Board, true, InitialGameFramingMultiplier)) return false;
            introFinalPivot = targetPivot;
            introFinalYaw = targetYawDegrees;
            introFinalPitch = targetPitchDegrees;
            introFinalDistance = targetDistance;
            if (introApproachSeconds <= 0f && introSettleSeconds <= 0f) return true;

            currentYawDegrees = NormalizeYaw(introFinalYaw + introStartYawOffset);
            currentPitchDegrees = ClampPitch(introStartPitch);
            currentDistance = maximumDistance;
            ApplyCurrentPose();
            introEasing = true;
            introLegPending = true;
            BeginIntroLeg(
                introFinalPivot,
                introFinalYaw + (introStartYawOffset * 0.2f),
                Mathf.Max(introFinalPitch, 80f),
                introFinalDistance * introCloseDistanceFactor,
                introApproachSeconds);
            return true;
        }

        private void BeginIntroLeg(Vector3 pivot, float yaw, float pitch, float distance, float seconds)
        {
            targetPivot = pivot;
            targetYawDegrees = NormalizeYaw(yaw);
            targetPitchDegrees = ClampPitch(pitch);
            targetDistance = Mathf.Clamp(distance, minimumDistance, maximumDistance);
            transitionStartPivot = currentPivot;
            transitionStartYaw = currentYawDegrees;
            transitionStartPitch = currentPitchDegrees;
            transitionStartDistance = currentDistance;
            transitionStartOrthographicSize = currentOrthographicSize;
            transitionElapsed = 0f;
            transitionDuration = Mathf.Max(0.01f, seconds);
            transitionActive = true;
            ResetSmoothingVelocities();
        }

        public void ShowDefaultView(bool immediate = false)
        {
            EnsureInitialized();
            SetPresetTarget(
                coordinateConverter.ToWorldPosition(TableCoordinate.Zero),
                initialYawDegrees,
                initialPitchDegrees,
                initialDistance,
                initialOrthographicSize,
                false,
                immediate);
        }

        public bool ReturnToLocalPlayer(bool immediate = false) => ShowCloseView(immediate);

        public TabletopCameraBookmark CaptureBookmark(string name)
        {
            EnsureInitialized();
            return new TabletopCameraBookmark(name, State.FocusCoordinate, State.OrthographicSize);
        }

        public void Focus(TabletopCameraBookmark bookmark)
        {
            EnsureInitialized();
            Focus(bookmark.FocusCoordinate, bookmark.OrthographicSize);
        }

        public void TransitionTo(TabletopCameraBookmark bookmark)
        {
            EnsureInitialized();
            Vector3 pivot = coordinateConverter.ToWorldPosition(bookmark.FocusCoordinate);
            float size = Mathf.Clamp(
                bookmark.OrthographicSize,
                minimumOrthographicSize,
                maximumOrthographicSize);
            SetPresetTarget(
                pivot,
                targetYawDegrees,
                targetPitchDegrees,
                DistanceForOrthographicSize(size),
                size,
                false,
                false);
        }

        public void ApplyState()
        {
            EnsureInitialized();
            currentPivot = targetPivot = coordinateConverter.ToWorldPosition(State.FocusCoordinate);
            currentOrthographicSize = targetOrthographicSize = State.OrthographicSize;
            currentDistance = targetDistance = DistanceForOrthographicSize(State.OrthographicSize);
            CancelTransition();
            ApplyCurrentPose();
        }

        private void SetPresetTarget(
            Vector3 pivot,
            float yaw,
            float pitch,
            float distance,
            float orthographicSize,
            bool useOrthographicProjection,
            bool immediate,
            float transitionSeconds = -1f)
        {
            SwitchProjection(useOrthographicProjection, true);
            targetPivot = SanitizePivot(pivot);
            targetYawDegrees = NormalizeYaw(yaw);
            targetPitchDegrees = ClampPitch(pitch);
            targetDistance = Mathf.Clamp(distance, minimumDistance, maximumDistance);
            targetOrthographicSize = Mathf.Clamp(
                orthographicSize,
                minimumOrthographicSize,
                maximumOrthographicSize);
            State.SetFocus(coordinateConverter.ToTableCoordinate(targetPivot));
            State.SetOrthographicSize(targetOrthographicSize);

            if (immediate || presetTransitionDuration <= 0f)
            {
                currentPivot = targetPivot;
                currentYawDegrees = targetYawDegrees;
                currentPitchDegrees = targetPitchDegrees;
                currentDistance = targetDistance;
                currentOrthographicSize = targetOrthographicSize;
                CancelTransition();
                ApplyCurrentPose();
                return;
            }

            transitionStartPivot = currentPivot;
            transitionStartYaw = currentYawDegrees;
            transitionStartPitch = currentPitchDegrees;
            transitionStartDistance = currentDistance;
            transitionStartOrthographicSize = currentOrthographicSize;
            transitionElapsed = 0f;
            // SMOOTH-1: the views (1–4, the board, seat moves) take at least half a second, so they glide rather than jump.
            transitionDuration = transitionSeconds > 0f ? transitionSeconds : Mathf.Max(presetTransitionDuration, MinimumPresetSeconds);
            transitionActive = true;
            ResetSmoothingVelocities();
        }

        private bool TryResolvePresetBounds(
            TabletopCameraPreset preset,
            TabletopCameraPresetTuning tuning,
            out Bounds resolvedBounds,
            out string source,
            out string failureReason)
        {
            resolvedBounds = default;
            source = string.Empty;
            failureReason = string.Empty;

            switch (preset)
            {
                case TabletopCameraPreset.Close:
                    if (hasLocalPlayerBounds)
                    {
                        resolvedBounds = localPlayerBounds;
                        source = "local Hand/Console";
                    }
                    else if (hasLocalSeatAnchor)
                    {
                        resolvedBounds = CreateAnchorBounds(localSeatAnchor);
                        source = "local Seat anchor fallback";
                    }
                    else
                    {
                        failureReason = "no local Hand, Console, or Seat anchor";
                        return false;
                    }

                    EncapsulateMappingAreaIfRequested(tuning, ref resolvedBounds, ref source);
                    return true;

                case TabletopCameraPreset.Mid:
                    bool hasMidBounds = false;
                    if (hasLocalPlayerBounds)
                    {
                        resolvedBounds = localPlayerBounds;
                        source = "local Hand/Console";
                        hasMidBounds = true;
                    }

                    if (hasBoardBounds)
                    {
                        Encapsulate(ref resolvedBounds, ref hasMidBounds, boardBounds);
                        source = AppendSource(source, "Board/play area");
                    }
                    else if (hasMidBounds)
                    {
                        source = AppendSource(source, "authored Mid fallback");
                    }

                    if (!hasLocalPlayerBounds && hasLocalSeatAnchor)
                    {
                        Encapsulate(
                            ref resolvedBounds,
                            ref hasMidBounds,
                            CreateAnchorBounds(localSeatAnchor));
                        source = AppendSource(source, "local Seat anchor fallback");
                    }

                    if (!hasMidBounds)
                    {
                        failureReason = "no local Hand/Console, local Seat anchor, or Board/play-area bounds";
                        return false;
                    }

                    EncapsulateMappingAreaIfRequested(tuning, ref resolvedBounds, ref source);
                    return true;

                case TabletopCameraPreset.Board:
                    if (!hasBoardBounds)
                    {
                        failureReason = "no active Board/play-area bounds";
                        return false;
                    }

                    resolvedBounds = boardBounds;
                    source = "Board/play area";
                    if (hasRelevantPlayerBounds)
                    {
                        resolvedBounds.Encapsulate(relevantPlayerBounds);
                        source = AppendSource(source, "relevant Player areas");
                    }

                    if (hasWholeTableBounds)
                    {
                        resolvedBounds.Encapsulate(wholeTableBounds);
                        source = AppendSource(source, "whole table");
                    }

                    return true;

                case TabletopCameraPreset.TopDown:
                    if (hasBoardBounds)
                    {
                        resolvedBounds = boardBounds;
                        source = "Board/play area";
                    }
                    else
                    {
                        resolvedBounds = CreateAnchorBounds(targetPivot);
                        source = "current Camera pivot fallback";
                    }

                    return true;

                default:
                    throw new ArgumentOutOfRangeException(nameof(preset));
            }
        }

        private void EncapsulateMappingAreaIfRequested(
            TabletopCameraPresetTuning tuning,
            ref Bounds resolvedBounds,
            ref string source)
        {
            if (tuning.ShowControllerMappingArea && hasControllerMappingBounds)
            {
                resolvedBounds.Encapsulate(controllerMappingBounds);
                source = AppendSource(source, "Controller Mapping area");
            }
        }

        private Bounds CreateAnchorBounds(Vector3 anchor)
        {
            Vector3 center = SanitizePivot(anchor);
            return new Bounds(center, new Vector3(0f, 0.1f, 0f));
        }

        private static void Encapsulate(
            ref Bounds aggregate,
            ref bool hasAggregate,
            Bounds addition)
        {
            if (hasAggregate)
            {
                aggregate.Encapsulate(addition);
                return;
            }

            aggregate = addition;
            hasAggregate = true;
        }

        private static string AppendSource(string current, string addition)
        {
            return string.IsNullOrEmpty(current)
                ? addition
                : $"{current} + {addition}";
        }

        private float CalculateOrthographicSize(Bounds bounds, Quaternion rotation, float padding)
        {
            Vector3 right = rotation * Vector3.right;
            Vector3 up = rotation * Vector3.up;
            Vector3 extents = bounds.extents;
            float projectedHalfWidth =
                Mathf.Abs(right.x) * extents.x
                + Mathf.Abs(right.y) * extents.y
                + Mathf.Abs(right.z) * extents.z;
            float projectedHalfHeight =
                Mathf.Abs(up.x) * extents.x
                + Mathf.Abs(up.y) * extents.y
                + Mathf.Abs(up.z) * extents.z;
            float aspect = targetCamera.aspect > 0f ? targetCamera.aspect : 1f;
            float required = Mathf.Max(projectedHalfHeight, projectedHalfWidth / aspect)
                + Mathf.Max(0f, padding);
            return Mathf.Clamp(required, minimumOrthographicSize, maximumOrthographicSize);
        }

        private float CalculatePerspectiveDistance(
            Bounds bounds,
            Quaternion rotation,
            float padding)
        {
            Vector3 right = rotation * Vector3.right;
            Vector3 up = rotation * Vector3.up;
            Vector3 forward = rotation * Vector3.forward;
            Vector3 extents = bounds.extents;
            float projectedHalfWidth = ProjectExtent(extents, right) + Mathf.Max(0f, padding);
            float projectedHalfHeight = ProjectExtent(extents, up) + Mathf.Max(0f, padding);
            float projectedHalfDepth = ProjectExtent(extents, forward);
            float verticalTangent = Mathf.Tan(perspectiveFieldOfView * 0.5f * Mathf.Deg2Rad);
            float aspect = targetCamera.aspect > 0f ? targetCamera.aspect : 1f;
            float horizontalTangent = verticalTangent * aspect;
            float framingDistance = Mathf.Max(
                projectedHalfHeight / verticalTangent,
                projectedHalfWidth / horizontalTangent);
            return projectedHalfDepth + framingDistance;
        }

        private static float ProjectExtent(Vector3 extents, Vector3 axis)
        {
            return Mathf.Abs(axis.x) * extents.x
                + Mathf.Abs(axis.y) * extents.y
                + Mathf.Abs(axis.z) * extents.z;
        }

        private void SetTargetPivot(Vector3 pivot)
        {
            targetPivot = SanitizePivot(pivot);
            State.SetFocus(coordinateConverter.ToTableCoordinate(targetPivot));
        }

        private Vector3 SanitizePivot(Vector3 pivot)
        {
            if (!IsFinite(pivot))
            {
                return new Vector3(0f, tabletopHeight, 0f);
            }

            pivot.y = tabletopHeight;
            return pivot;
        }

        private void ApplyCurrentPose()
        {
            Quaternion rotation = Quaternion.Euler(
                ClampPitch(currentPitchDegrees),
                NormalizeYaw(currentYawDegrees),
                0f);
            // Feedback effects are offsets on top of the current pose only; the pose and State never change.
            Vector3 pivot = currentPivot;
            if (glanceElapsed >= 0f && glanceSeconds > 0f)
            {
                float weight = Mathf.Sin(Mathf.PI * Mathf.Clamp01(glanceElapsed / glanceSeconds)) * glanceStrength;
                Vector3 toward = glancePoint;
                toward.y = currentPivot.y;
                pivot = Vector3.Lerp(currentPivot, toward, weight);
            }

            cameraRig.SetPositionAndRotation(pivot, rotation);
            Vector3 cameraLocal = Vector3.back
                * Mathf.Clamp(currentDistance, minimumDistance, maximumDistance);
            if (kickElapsed >= 0f)
            {
                float strength = kickAmplitude * KickRemaining();
                float time = kickElapsed * kickFrequency;
                cameraLocal += new Vector3(
                    (Mathf.PerlinNoise(time, 0.37f) - 0.5f) * 2f * strength,
                    (Mathf.PerlinNoise(0.71f, time) - 0.5f) * 2f * strength,
                    0f);
            }

            targetCamera.transform.localPosition = cameraLocal;
            targetCamera.transform.localRotation = Quaternion.identity;
            targetCamera.orthographic = usesOrthographicProjection;
            targetCamera.fieldOfView = perspectiveFieldOfView;
            targetCamera.orthographicSize = Mathf.Clamp(
                currentOrthographicSize,
                minimumOrthographicSize,
                maximumOrthographicSize);
        }

        private void SwitchProjection(bool useOrthographicProjection, bool preserveVisibleScale)
        {
            if (usesOrthographicProjection == useOrthographicProjection)
            {
                return;
            }

            if (preserveVisibleScale)
            {
                if (useOrthographicProjection)
                {
                    currentOrthographicSize = Mathf.Clamp(
                        PerspectiveHalfHeight(currentDistance),
                        minimumOrthographicSize,
                        maximumOrthographicSize);
                    targetOrthographicSize = currentOrthographicSize;
                }
                else
                {
                    currentDistance = Mathf.Clamp(
                        PerspectiveDistanceForHalfHeight(currentOrthographicSize),
                        minimumDistance,
                        maximumDistance);
                    targetDistance = currentDistance;
                }
            }

            usesOrthographicProjection = useOrthographicProjection;
            ApplyCurrentPose();
        }

        private float PerspectiveHalfHeight(float distance)
        {
            return Mathf.Max(
                0.01f,
                distance * Mathf.Tan(perspectiveFieldOfView * 0.5f * Mathf.Deg2Rad));
        }

        private float PerspectiveDistanceForHalfHeight(float halfHeight)
        {
            return halfHeight / Mathf.Tan(perspectiveFieldOfView * 0.5f * Mathf.Deg2Rad);
        }

        private void InterruptTransitionForNavigation()
        {
            if (!transitionActive)
            {
                return;
            }

            targetPivot = currentPivot;
            targetYawDegrees = currentYawDegrees;
            targetPitchDegrees = currentPitchDegrees;
            targetDistance = currentDistance;
            targetOrthographicSize = currentOrthographicSize;
            State.SetFocus(coordinateConverter.ToTableCoordinate(targetPivot));
            State.SetOrthographicSize(targetOrthographicSize);
            CancelTransition();
        }

        private void CancelTransition()
        {
            if (introEasing) Debug.Log("[Camera] The opening camera move stopped early (camera input or another view).", this);
            introLegPending = false; // CAM-1: camera input (or another view) stops the intro where it is
            introEasing = false;
            transitionActive = false;
            transitionElapsed = 0f;
            transitionDuration = 0f;
            ResetSmoothingVelocities();
        }

        private void ResetSmoothingVelocities()
        {
            pivotVelocity = Vector3.zero;
            yawVelocity = 0f;
            pitchVelocity = 0f;
            distanceVelocity = 0f;
            orthographicSizeVelocity = 0f;
        }

        private float DistanceForOrthographicSize(float orthographicSize)
        {
            float authoredInitialDistance = Mathf.Clamp(
                initialDistance,
                minimumDistance,
                maximumDistance);
            float authoredInitialSize = Mathf.Clamp(
                initialOrthographicSize,
                minimumOrthographicSize,
                maximumOrthographicSize);
            if (orthographicSize <= authoredInitialSize)
            {
                if (authoredInitialSize - minimumOrthographicSize <= Mathf.Epsilon)
                {
                    return authoredInitialDistance;
                }

                return Mathf.Lerp(
                    minimumDistance,
                    authoredInitialDistance,
                    Mathf.InverseLerp(
                        minimumOrthographicSize,
                        authoredInitialSize,
                        orthographicSize));
            }

            if (maximumOrthographicSize - authoredInitialSize <= Mathf.Epsilon)
            {
                return authoredInitialDistance;
            }

            return Mathf.Lerp(
                authoredInitialDistance,
                maximumDistance,
                Mathf.InverseLerp(
                    authoredInitialSize,
                    maximumOrthographicSize,
                    orthographicSize));
        }

        private TabletopCameraPresetTuning ResolvePreset(TabletopCameraPreset preset)
        {
            switch (preset)
            {
                case TabletopCameraPreset.Close: return closeView;
                case TabletopCameraPreset.Mid: return midView;
                case TabletopCameraPreset.Board: return boardView;
                case TabletopCameraPreset.TopDown: return topDownView;
                default: throw new ArgumentOutOfRangeException(nameof(preset));
            }
        }

        private float ClampPitch(float value)
        {
            return Mathf.Clamp(value, minimumPitchDegrees, maximumPitchDegrees);
        }

        private static float NormalizeYaw(float value)
        {
            return Mathf.Repeat(value, 360f);
        }

        private bool ValidateConfiguration()
        {
            if (targetCamera == null)
            {
                LogConfigurationError("TabletopCameraController requires a target Camera reference.");
                return false;
            }

            if (cameraRig == null)
            {
                LogConfigurationError("TabletopCameraController requires a CameraRig Transform reference.");
                return false;
            }

            if (!IsFinite(worldUnitsPerTableUnit) || worldUnitsPerTableUnit <= 0f)
            {
                LogConfigurationError("TabletopCameraController requires finite worldUnitsPerTableUnit greater than zero.");
                return false;
            }

            if (!IsFinite(cameraHeight))
            {
                LogConfigurationError("TabletopCameraController requires finite cameraHeight.");
                return false;
            }

            if (!IsFinite(minimumOrthographicSize) || minimumOrthographicSize <= 0f)
            {
                LogConfigurationError("TabletopCameraController requires finite minimumOrthographicSize greater than zero.");
                return false;
            }

            if (!IsFinite(maximumOrthographicSize) || maximumOrthographicSize < minimumOrthographicSize)
            {
                LogConfigurationError("TabletopCameraController requires finite maximumOrthographicSize greater than or equal to minimumOrthographicSize.");
                return false;
            }

            if (!IsFinite(initialOrthographicSize))
            {
                LogConfigurationError("TabletopCameraController requires finite initialOrthographicSize.");
                return false;
            }

            if (!IsFinite(minimumDistance)
                || !IsFinite(maximumDistance)
                || minimumDistance <= 0f
                || maximumDistance < minimumDistance)
            {
                LogConfigurationError("TabletopCameraController requires a valid positive Camera distance range.");
                return false;
            }

            if (!IsFinite(initialDistance)
                || initialDistance <= 0f
                || !IsFinite(zoomSpeed)
                || zoomSpeed < 0f
                || !IsFinite(orbitDegreesPerPixel)
                || orbitDegreesPerPixel < 0f
                || !IsFinite(panDistanceScale)
                || panDistanceScale < 0f
                || !IsFinite(motionSmoothing)
                || motionSmoothing < 0f
                || !IsFinite(presetTransitionDuration)
                || presetTransitionDuration < 0f
                || !IsFinite(initialGameFramingDistanceMultiplier)
                || initialGameFramingDistanceMultiplier <= 0f
                || !IsFinite(tabletopHeight)
                || !IsFinite(perspectiveFieldOfView)
                || perspectiveFieldOfView <= 1f
                || perspectiveFieldOfView >= 179f)
            {
                LogConfigurationError("TabletopCameraController navigation tuning must be finite and non-negative.");
                return false;
            }

            if (!IsFinite(minimumPitchDegrees)
                || !IsFinite(maximumPitchDegrees)
                || minimumPitchDegrees <= 0f
                || maximumPitchDegrees >= 90f
                || maximumPitchDegrees < minimumPitchDegrees)
            {
                LogConfigurationError("TabletopCameraController requires pitch limits above zero and below ninety degrees.");
                return false;
            }

            return ValidatePreset(closeView, nameof(closeView))
                && ValidatePreset(midView, nameof(midView))
                && ValidatePreset(boardView, nameof(boardView))
                && ValidatePreset(topDownView, nameof(topDownView));
        }

        private bool ValidatePreset(TabletopCameraPresetTuning preset, string fieldName)
        {
            if (preset == null
                || !IsFinite(preset.PitchDegrees)
                || !IsFinite(preset.YawOffsetDegrees)
                || !IsFinite(preset.FramingPadding)
                || preset.FramingPadding < 0f
                || !IsFinite(preset.DistanceMultiplier)
                || preset.DistanceMultiplier <= 0f)
            {
                LogConfigurationError($"TabletopCameraController {fieldName} tuning is invalid.");
                return false;
            }

            return true;
        }

        private void EnsureInitialized()
        {
            if (!isInitialized)
            {
                throw new InvalidOperationException("TabletopCameraController has not been successfully initialized.");
            }
        }

        private void LogConfigurationError(string message)
        {
            Debug.LogError(message, this);
        }

        private static void ValidateBounds(Bounds bounds, string parameterName)
        {
            if (!IsFinite(bounds.center)
                || !IsFinite(bounds.size)
                || bounds.size.x < 0f
                || bounds.size.y < 0f
                || bounds.size.z < 0f)
            {
                throw new ArgumentOutOfRangeException(parameterName);
            }
        }

        private static void ValidateFinite(Vector2 value, string parameterName)
        {
            if (!IsFinite(value.x) || !IsFinite(value.y))
            {
                throw new ArgumentOutOfRangeException(parameterName);
            }
        }

        private static void ValidateFinite(float value, string parameterName)
        {
            if (!IsFinite(value))
            {
                throw new ArgumentOutOfRangeException(parameterName);
            }
        }

        private static bool IsFinite(Vector3 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
