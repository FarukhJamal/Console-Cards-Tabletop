using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>
    /// Table mode (doc 30, B3; T3): shape buttons, sizes with − / + and number boxes, the edge, Undo and Redo, and
    /// Cancel or Done. A side panel, so the table stays in view while it changes. An authored Final UI prefab
    /// (Create Missing Gameplay UI Prefabs); nothing is built at runtime. Esc cancels, like the Cancel button.
    /// Size handles (optional, added to older prefabs by the same menu) sit over the table's edge and follow the
    /// camera; dragging one resizes the table.
    /// </summary>
    public sealed class TablePanelView : ReusableUiView
    {
        [SerializeField] private Button closeButton;
        [Tooltip("Classic, Rectangle, Square, Round, Oval, Hexagon — in that order.")]
        [SerializeField] private Button[] shapeButtons = Array.Empty<Button>();
        [SerializeField] private GameObject modelRow;
        [SerializeField] private Button previousModelButton;
        [SerializeField] private Text modelLabel;
        [SerializeField] private Button nextModelButton;
        [Tooltip("One row per TableField, in its order: Width, Depth, Corners, Points, Inner size, Edge height, Edge width.")]
        [SerializeField] private GameObject[] fieldRows = Array.Empty<GameObject>();
        [SerializeField] private Button[] fieldMinusButtons = Array.Empty<Button>();
        [SerializeField] private Button[] fieldPlusButtons = Array.Empty<Button>();
        [SerializeField] private InputField[] fieldInputs = Array.Empty<InputField>();
        [SerializeField] private GameObject edgeRow;
        [SerializeField] private Button previousEdgeButton;
        [SerializeField] private Text edgeLabel;
        [SerializeField] private Button nextEdgeButton;
        [SerializeField] private Text statusLabel;
        [SerializeField] private Button undoButton;
        [SerializeField] private Button redoButton;
        [SerializeField] private Button resetButton;
        [SerializeField] private Button cancelButton;
        [SerializeField] private Button doneButton;

        [Header("Size handles (T3; optional, added by Create Missing Gameplay UI Prefabs)")]
        [SerializeField] private RectTransform handlesRoot;
        [Tooltip("Six handles: +X side, −X side, +Z side, −Z side, corner or radius, star inner corner.")]
        [SerializeField] private TableHandleView[] handles = Array.Empty<TableHandleView>();

        [Header("Board 12 (optional)")]
        [Tooltip("The shape tiles' fills (same order as the shape buttons): the chosen one teal, the others grey.")]
        [SerializeField] private Image[] shapeFills = Array.Empty<Image>();
        [SerializeField] private Image[] shapeIcons = Array.Empty<Image>();
        [SerializeField] private Color shapeOn = new Color(0.110f, 0.235f, 0.239f, 1f);
        [SerializeField] private Color shapeOff = new Color(0.161f, 0.180f, 0.184f, 1f);
        [SerializeField] private Color iconOn = new Color(0.024f, 0.937f, 0.941f, 1f);
        [SerializeField] private Color iconOff = new Color(0.420f, 0.455f, 0.467f, 1f);
        [Tooltip("Board 12: while the panel is open the table camera draws only inside this part of the screen (x, y from "
            + "the bottom left, width, height; 0 to 1). Zero size: the whole screen, as before.")]
        [SerializeField] private Rect previewViewport = new Rect(0f, 0f, 0f, 0f);

        // Board 12 (2026-10-30): TOP swatches, Fit the players, SAVE AS NEW TABLE. Optional.
        [SerializeField] private GameObject lookRoot;
        [SerializeField] private Button[] topButtons = Array.Empty<Button>();
        [SerializeField] private GameObject[] topRings = Array.Empty<GameObject>();
        [SerializeField] private Button fitButton;
        [SerializeField] private Image fitTrack;
        [SerializeField] private RectTransform fitKnob;
        [SerializeField] private Button saveAsButton;
        [SerializeField] private Color fitOn = new Color(0.075f, 0.541f, 0.549f, 1f);
        [SerializeField] private Color fitOff = new Color(0.259f, 0.271f, 0.278f, 1f);

        private UnityEngine.Camera framedCamera;
        private Rect framedCameraRect;

        private TablePanelActions actions;
        private TablePanelModel shown;
        private Canvas canvas;
        private Action<int> beginHandle;
        private Action<int, Vector2> dragHandle;
        private Action<int> endHandle;

        /// <summary>True when the prefab has the size handles.</summary>
        public bool HasHandles => handlesRoot != null && handles != null && handles.Length == TablePanelModel.HandleCount;

        public void ValidateReferences()
        {
            int fields = TablePanelModel.FieldCount;
            if (closeButton == null || shapeButtons == null || shapeButtons.Length != TablePanelModel.ShapeCount
                || modelRow == null || previousModelButton == null || modelLabel == null || nextModelButton == null
                || fieldRows == null || fieldRows.Length != fields || fieldMinusButtons == null
                || fieldMinusButtons.Length != fields || fieldPlusButtons == null || fieldPlusButtons.Length != fields
                || fieldInputs == null || fieldInputs.Length != fields || edgeRow == null || previousEdgeButton == null
                || edgeLabel == null || nextEdgeButton == null || statusLabel == null || undoButton == null
                || redoButton == null || resetButton == null || cancelButton == null || doneButton == null)
            {
                throw new InvalidOperationException("TablePanelView requires its authored references.");
            }
        }

        /// <summary>Shows the panel; call again with a new model to refresh it.</summary>
        public void Bind(TablePanelModel model, TablePanelActions panelActions)
        {
            RequireAcquired();
            ValidateReferences();
            if (model == null) throw new ArgumentNullException(nameof(model));
            actions = panelActions ?? throw new ArgumentNullException(nameof(panelActions));
            RemoveListeners();

            // LAYOUT-1: the Arrange table panel shows no shape row and may hide Undo/Redo and rename its buttons.
            if (shapeButtons.Length > 0 && shapeButtons[0] != null && shapeButtons[0].transform.parent != null)
            {
                shapeButtons[0].transform.parent.gameObject.SetActive(model.ShowShapes);
            }

            undoButton.gameObject.SetActive(model.ShowHistory);
            redoButton.gameObject.SetActive(model.ShowHistory);
            SetLabel(resetButton, model.ResetText, ref resetLabelText);
            SetLabel(cancelButton, model.CancelText, ref cancelLabelText);
            SetLabel(doneButton, model.DoneText, ref doneLabelText);

            LayOutShapes(model);
            for (int i = 0; i < shapeButtons.Length; i++)
            {
                int shape = i;
                // The chosen shape reads as "you are here": its button does not press.
                shapeButtons[i].interactable = i != model.SelectedShape;
                shapeButtons[i].onClick.AddListener(() => actions?.PickShape?.Invoke(shape));
                if (i < shapeFills.Length && shapeFills[i] != null) shapeFills[i].color = i == model.SelectedShape ? shapeOn : shapeOff;
                if (i < shapeIcons.Length && shapeIcons[i] != null) shapeIcons[i].color = i == model.SelectedShape ? iconOn : iconOff;
            }

            modelRow.SetActive(model.ShowModels);
            modelLabel.text = model.ModelText;
            previousModelButton.onClick.AddListener(() => actions?.CycleModel?.Invoke(-1));
            nextModelButton.onClick.AddListener(() => actions?.CycleModel?.Invoke(1));

            for (int i = 0; i < fieldRows.Length; i++)
            {
                TableField field = (TableField)i;
                fieldRows[i].SetActive(model.ShowField[i]);
                fieldInputs[i].text = model.FieldText[i];
                fieldMinusButtons[i].onClick.AddListener(() => actions?.Step?.Invoke(field, -1, BigStep()));
                fieldPlusButtons[i].onClick.AddListener(() => actions?.Step?.Invoke(field, 1, BigStep()));
                fieldInputs[i].onEndEdit.AddListener(text => actions?.Type?.Invoke(field, text));
            }

            edgeRow.SetActive(model.ShowEdge);
            edgeLabel.text = model.EdgeText;
            previousEdgeButton.onClick.AddListener(() => actions?.CycleEdge?.Invoke(-1));
            nextEdgeButton.onClick.AddListener(() => actions?.CycleEdge?.Invoke(1));

            BindLook(model);
            statusLabel.text = model.Status;
            LayOutPage(model);
            undoButton.interactable = model.CanUndo;
            redoButton.interactable = model.CanRedo;
            closeButton.onClick.AddListener(HandleCancel);
            undoButton.onClick.AddListener(() => actions?.Undo?.Invoke());
            redoButton.onClick.AddListener(() => actions?.Redo?.Invoke());
            resetButton.onClick.AddListener(() => actions?.Reset?.Invoke());
            cancelButton.onClick.AddListener(HandleCancel);
            doneButton.onClick.AddListener(() => actions?.Done?.Invoke());

            shown = model;
            FrameCamera(model.Camera);
            if (!HasHandles) return;
            if (beginHandle == null)
            {
                beginHandle = i => actions?.BeginHandle?.Invoke(i);
                dragHandle = (i, screen) => actions?.DragHandle?.Invoke(i, screen);
                endHandle = i => actions?.EndHandle?.Invoke(i);
            }

            for (int i = 0; i < handles.Length; i++)
            {
                if (handles[i] == null) continue;
                handles[i].Bind(i, beginHandle, dragHandle, endHandle);
                handles[i].gameObject.SetActive(model.HandleShown[i]);
            }

            PlaceHandles();
        }

        private void LateUpdate()
        {
            // The canvas can change size while the panel is open (a resized window): lay the page out again.
            if (shown != null && transform is RectTransform page && !Mathf.Approximately(page.rect.height, laidOutHeight))
                LayOutPage(shown);
            PlaceHandles();
        }

        // ---- Layout (owner, 2026-12-24: "look at the UI layouts, anchoring … they are not looking good") ----
        // The page is authored for 1920 × 1080 with every part pinned to the top left, so on a wider window its bottom
        // (the note and Apply) fell off the screen, rows a shape hides left gaps, and TOP / Fit the players lay over
        // the edge rows. Here the bottom bar keeps to the bottom, the two frames fill the height between, the settings
        // stack with no gaps or overlaps, and the camera's view follows the From above frame. Classic is retired:
        // its tile is hidden and the other five close up.
        private const float PageTop = 220f;
        private const float BottomBar = 64f;
        private const float RowStep = 84f;
        private const float PreviewTopInset = 53.33f;
        private static readonly Vector2[] ShapeSlots =
        {
            new Vector2(26.67f, -60f), new Vector2(249.33f, -60f), new Vector2(472f, -60f),
            new Vector2(138f, -173.33f), new Vector2(360.67f, -173.33f),
        };

        private static readonly int[][] FieldLines =
        {
            new[] { (int)TableField.Width, (int)TableField.Depth },
            new[] { (int)TableField.Corners, (int)TableField.Points, (int)TableField.InnerSize },
            new[] { (int)TableField.EdgeHeight, (int)TableField.EdgeWidth },
        };

        private float laidOutHeight = -1f;
        private RectTransform fromAbove;
        private RectTransform settings;
        private RectTransform pageBottom;
        private RectTransform pageLeft;
        private RectTransform pageRight;
        private RectTransform note;
        private RectTransform done;
        private bool partsFound;

        private void FindParts()
        {
            if (partsFound) return;
            partsFound = true;
            fromAbove = transform.Find("FromAbove") as RectTransform;
            settings = transform.Find("Settings") as RectTransform;
            pageBottom = transform.Find("PageBottom") as RectTransform;
            pageLeft = transform.Find("PageLeft") as RectTransform;
            pageRight = transform.Find("PageRight") as RectTransform;
            note = transform.Find("Note") as RectTransform;
            done = doneButton != null ? doneButton.transform as RectTransform : null;
        }

        private void LayOutShapes(TablePanelModel model)
        {
            FindParts();
            if (settings == null || shapeButtons.Length != TablePanelModel.ShapeCount || shapeButtons[0] == null) return;
            shapeButtons[0].gameObject.SetActive(model.ShowClassicShape);
            if (model.ShowClassicShape) return;
            for (int i = 1; i < shapeButtons.Length && i - 1 < ShapeSlots.Length; i++)
            {
                if (shapeButtons[i] != null && shapeButtons[i].transform is RectTransform tile)
                    tile.anchoredPosition = ShapeSlots[i - 1];
            }
        }

        private void LayOutPage(TablePanelModel model)
        {
            if (!(transform is RectTransform page)) return;
            FindParts();
            if (settings == null || fromAbove == null) return; // an older panel without the board 12 parts
            float height = page.rect.height;
            float width = page.rect.width;
            if (height <= 0f || width <= 0f) return;
            laidOutHeight = height;
            float frameHeight = Mathf.Max(300f, height - PageTop - BottomBar);

            if (note != null) SetTop(note, height - 56f);
            if (done != null) SetTop(done, height - 53.33f);
            // The page's cover strips frame the camera's view: the bottom one now covers the whole bottom bar (the
            // table HUD showed through above it).
            if (pageBottom != null)
            {
                pageBottom.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, BottomBar);
                SetTop(pageBottom, height - BottomBar);
            }

            if (pageLeft != null) pageLeft.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height - 273.33f - BottomBar);
            if (pageRight != null) pageRight.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height - 273.33f - BottomBar);
            SizeFrame(fromAbove, frameHeight, 1f);

            // One scale for every shape (sized for the most rows), so the panel does not jump between shapes.
            float needed = StackSettings(model, out int lines) + ((FieldLines.Length - lines) * RowStep);
            float fit = needed > frameHeight ? frameHeight / needed : 1f;
            settings.localScale = new Vector3(fit, fit, 1f);
            SizeFrame(settings, frameHeight / fit, fit);

            // The camera draws inside the From above frame, under its caption.
            float left = fromAbove.anchoredPosition.x / width;
            float bottom = BottomBar / height;
            float top = (-fromAbove.anchoredPosition.y + PreviewTopInset) / height;
            previewViewport = new Rect(left, bottom, fromAbove.rect.width / width, Mathf.Max(0.1f, 1f - bottom - top));
            FrameCamera(model.Camera);
        }

        // The settings rows top to bottom: shapes, the size rows a shape shows (two to a line), the edge, TOP and Fit the
        // players, the status, Save as new table and Reset. Returns the height they need.
        private float StackSettings(TablePanelModel model, out int lines)
        {
            lines = 0;
            float y = model.ShowShapes ? -276f : -60f;
            for (int line = 0; line < FieldLines.Length; line++)
            {
                int placed = 0;
                int[] fields = FieldLines[line];
                for (int f = 0; f < fields.Length; f++)
                {
                    int i = fields[f];
                    if (i >= fieldRows.Length || fieldRows[i] == null || !model.ShowField[i]) continue;
                    if (placed < 2 && fieldRows[i].transform is RectTransform row)
                        row.anchoredPosition = new Vector2(placed == 0 ? 25.5f : 354f, y);
                    placed++;
                }

                if (placed == 0) continue;
                y -= RowStep;
                lines++;
            }

            if (model.ShowEdge && edgeRow.transform is RectTransform edgeRect)
            {
                edgeRect.anchoredPosition = new Vector2(edgeRect.anchoredPosition.x, y - 6f);
                y -= 6f + edgeRect.rect.height + 12f;
            }

            if (lookRoot != null && model.ShowLook && lookRoot.transform is RectTransform look)
            {
                look.anchoredPosition = new Vector2(look.anchoredPosition.x, y);
                y -= look.rect.height + 6f;
            }

            RectTransform status = statusLabel.rectTransform;
            status.anchoredPosition = new Vector2(status.anchoredPosition.x, y);
            y -= status.rect.height + 6f;
            float buttons = 0f;
            if (saveAsButton != null && saveAsButton.transform is RectTransform save)
            {
                save.anchoredPosition = new Vector2(save.anchoredPosition.x, y);
                buttons = save.rect.height;
            }

            if (resetButton.transform is RectTransform reset)
            {
                reset.anchoredPosition = new Vector2(reset.anchoredPosition.x, y);
                buttons = Mathf.Max(buttons, reset.rect.height);
            }

            return -y + buttons + 24f;
        }

        // A frame's height, with its two lower corner pieces kept at its bottom.
        private static void SizeFrame(RectTransform frame, float height, float scale)
        {
            frame.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            for (int i = 0; i < frame.childCount; i++)
            {
                if (!(frame.GetChild(i) is RectTransform child)) continue;
                if (child.name == "FrameCorner2" || child.name == "FrameCorner3")
                    child.anchoredPosition = new Vector2(child.anchoredPosition.x, -(height - child.rect.height));
            }
        }

        // Moves a top-left pinned part so its top is this far below the page's top.
        private static void SetTop(RectTransform part, float fromTop) =>
            part.anchoredPosition = new Vector2(part.anchoredPosition.x, -fromTop);

        // Keeps each handle over its point of the table as the camera moves. No allocation.
        private void PlaceHandles()
        {
            if (shown == null || !HasHandles || shown.Camera == null) return;
            if (canvas == null) canvas = handlesRoot.GetComponentInParent<Canvas>();
            UnityEngine.Camera uiCamera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            for (int i = 0; i < handles.Length; i++)
            {
                TableHandleView handle = handles[i];
                if (handle == null || !shown.HandleShown[i]) continue;
                Vector3 screen = shown.Camera.WorldToScreenPoint(shown.HandleWorld[i]);
                bool visible = screen.z > 0f;
                if (handle.gameObject.activeSelf != visible) handle.gameObject.SetActive(visible);
                if (visible && RectTransformUtility.ScreenPointToLocalPointInRectangle(handlesRoot, screen, uiCamera, out Vector2 local))
                {
                    handle.Rect.localPosition = local;
                }
            }
        }

        // Board 12: the table is seen "from above" inside the panel's frame.
        private void FrameCamera(UnityEngine.Camera camera)
        {
            if (previewViewport.width <= 0f || previewViewport.height <= 0f || camera == null) return;
            if (framedCamera != camera)
            {
                UnframeCamera();
                framedCamera = camera;
                framedCameraRect = camera.rect;
            }

            camera.rect = previewViewport;
        }

        private void UnframeCamera()
        {
            if (framedCamera != null) framedCamera.rect = framedCameraRect;
            framedCamera = null;
        }

        private void OnDisable() => UnframeCamera();

        private void BindLook(TablePanelModel model)
        {
            if (lookRoot != null && lookRoot.activeSelf != model.ShowLook) lookRoot.SetActive(model.ShowLook);
            for (int i = 0; i < topButtons.Length; i++)
            {
                if (topButtons[i] == null) continue;
                int top = i;
                topButtons[i].onClick.RemoveAllListeners();
                topButtons[i].onClick.AddListener(() => actions?.PickTop?.Invoke(top));
                if (i < topRings.Length && topRings[i] != null && topRings[i].activeSelf != (i == model.Top)) topRings[i].SetActive(i == model.Top);
            }

            if (fitButton != null)
            {
                fitButton.onClick.RemoveAllListeners();
                fitButton.onClick.AddListener(() => actions?.ToggleFitPlayers?.Invoke());
            }

            if (fitTrack != null) fitTrack.color = model.FitPlayers ? fitOn : fitOff;
            if (fitKnob != null)
            {
                fitKnob.anchorMin = fitKnob.anchorMax = new Vector2(model.FitPlayers ? 1f : 0f, 0.5f);
                fitKnob.pivot = new Vector2(model.FitPlayers ? 1f : 0f, 0.5f);
                fitKnob.anchoredPosition = new Vector2(model.FitPlayers ? -4.5f : 4.5f, 0f);
            }

            if (saveAsButton != null)
            {
                saveAsButton.onClick.RemoveAllListeners();
                saveAsButton.onClick.AddListener(() => actions?.SaveAsNew?.Invoke());
            }
        }

        public override void Unbind()
        {
            UnframeCamera();
            RemoveListeners();
            for (int i = 0; handles != null && i < handles.Length; i++)
            {
                if (handles[i] != null) handles[i].Unbind();
            }

            actions = null;
            shown = null;
        }

        // Esc leaves Table mode without keeping the changes (doc 30, B3). Reads a key state: no allocation.
        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (actions != null && keyboard != null && keyboard.escapeKey.wasPressedThisFrame
                && (actions.CanCancelWithEscape?.Invoke() ?? true)) HandleCancel();
        }

        // Shift + − / + takes bigger steps.
        private static bool BigStep()
        {
            Keyboard keyboard = Keyboard.current;
            return keyboard != null && (keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed);
        }

        private void HandleCancel() => actions?.Cancel?.Invoke();

        private void RemoveListeners()
        {
            Clear(closeButton);
            for (int i = 0; shapeButtons != null && i < shapeButtons.Length; i++) Clear(shapeButtons[i]);
            Clear(previousModelButton);
            Clear(nextModelButton);
            for (int i = 0; fieldMinusButtons != null && i < fieldMinusButtons.Length; i++) Clear(fieldMinusButtons[i]);
            for (int i = 0; fieldPlusButtons != null && i < fieldPlusButtons.Length; i++) Clear(fieldPlusButtons[i]);
            for (int i = 0; fieldInputs != null && i < fieldInputs.Length; i++)
            {
                if (fieldInputs[i] != null) fieldInputs[i].onEndEdit.RemoveAllListeners();
            }

            Clear(previousEdgeButton);
            Clear(nextEdgeButton);
            Clear(undoButton);
            Clear(redoButton);
            Clear(resetButton);
            Clear(cancelButton);
            Clear(doneButton);
        }

        private static void Clear(Button button)
        {
            if (button != null) button.onClick.RemoveAllListeners();
        }

        private string resetLabelText;
        private string cancelLabelText;
        private string doneLabelText;

        // A button's words: the model's, or the prefab's own when the model gives none (remembered the first time).
        private static void SetLabel(Button button, string text, ref string original)
        {
            Text label = button != null ? button.GetComponentInChildren<Text>(true) : null;
            if (label == null) return;
            if (original == null) original = label.text;
            label.text = string.IsNullOrEmpty(text) ? original : text;
        }
    }

    /// <summary>The sizes Table mode can change (doc 30, B3; T3), in the order of the panel's rows.</summary>
    public enum TableField
    {
        Width = 0,
        Depth = 1,
        Corners = 2,
        Points = 3, // the star's; unused since T-3 (kept so the panel's rows keep their order)
        InnerSize = 4,
        EdgeHeight = 5,
        EdgeWidth = 6,
    }

    /// <summary>What the Table mode panel shows.</summary>
    public sealed class TablePanelModel
    {
        internal bool HideActivityOverlay;
        public const int ShapeCount = 6;
        public const int FieldCount = 7;
        public const int HandleCount = 6;

        /// <summary>The chosen shape button (Classic, Rectangle, Square, Round, Oval, Hexagon), or −1 for a model.</summary>
        public int SelectedShape;
        public bool ShowModels;
        public string ModelText = string.Empty;
        public readonly bool[] ShowField = new bool[FieldCount];
        public readonly string[] FieldText = new string[FieldCount];
        public bool ShowEdge;
        public string EdgeText = string.Empty;
        public bool CanUndo;
        public bool CanRedo;
        public string Status = string.Empty;

        /// <summary>LAYOUT-1: false hides the shape buttons (the Arrange table panel).</summary>
        public bool ShowShapes = true;

        /// <summary>Owner, 2026-12-24: the Classic table is retired, so its tile is hidden unless this is set.</summary>
        public bool ShowClassicShape;

        /// <summary>LAYOUT-1: false hides Undo and Redo.</summary>
        public bool ShowHistory = true;

        /// <summary>Board 12: TOP (0 the table's own), Fit the players and SAVE AS NEW TABLE; false hides them.</summary>
        public bool ShowLook;
        public int Top;
        public bool FitPlayers = true;

        /// <summary>LAYOUT-1: the Reset, Cancel and Done buttons' words; empty keeps the prefab's.</summary>
        public string ResetText = string.Empty;
        public string CancelText = string.Empty;
        public string DoneText = string.Empty;

        /// <summary>The camera the table is seen through, for placing the handles.</summary>
        public UnityEngine.Camera Camera;
        public readonly bool[] HandleShown = new bool[HandleCount];
        public readonly Vector3[] HandleWorld = new Vector3[HandleCount];
    }

    /// <summary>The Table mode panel's actions, supplied by the game.</summary>
    public sealed class TablePanelActions
    {
        public Func<bool> CanCancelWithEscape;
        public Action<int> PickShape;
        public Action<int> CycleModel;

        /// <summary>A field, the direction (−1 or 1) and whether it is a big step (Shift held).</summary>
        public Action<TableField, int, bool> Step;
        public Action<TableField, string> Type;
        public Action<int> CycleEdge;
        public Action Undo;
        public Action Redo;
        public Action Reset;
        public Action Cancel;
        public Action Done;

        /// <summary>A size handle (its index) starts being dragged, moves to a screen point, and is let go.</summary>
        public Action<int> PickTop;
        public Action ToggleFitPlayers;
        public Action SaveAsNew;

        public Action<int> BeginHandle;
        public Action<int, Vector2> DragHandle;
        public Action<int> EndHandle;
    }
}
