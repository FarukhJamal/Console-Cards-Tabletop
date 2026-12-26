using System;
using System.Collections.Generic;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Presentation.Feedback;
using ConsoleCards.Presentation.Interaction;
using ConsoleCards.Presentation.Saving;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.Views;
using ConsoleCards.Presentation.Views.Containers;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityCamera = UnityEngine.Camera;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>What a drawing on the table is (drawing tool).</summary>
    internal enum TableMarkKind
    {
        Pen = 0,
        Highlighter = 1,
        Label = 2,
        // Doc 58 (TabletopComposition.Toys.cs): zones, snap points, toys and a piece's look, kept with the drawings.
        HiddenZone = 3,
        ShuffleZone = 4,
        LayoutZone = 5,
        SnapPoint = 6,
        Note = 7,
        Counter = 8,
        Timer = 9,
        DiceTray = 10,
        PieceLook = 11,
    }

    /// <summary>How a pen or highlighter line looks (the STYLE button cycles them, owner 2026-10-20).</summary>
    internal enum TableMarkStyle
    {
        Plain = 0,
        Brush = 1,
        Swirl = 2,
        Wavy = 3,
        Dashed = 4,
        Dotted = 5,
    }

    /// <summary>
    /// One drawing on the table: a pen or highlighter line (the path drawn, and its style), or a label (one point, its words and the way
    /// it faces). Points are world positions on the surface it was drawn on (the table, a mat, a board). Never changed
    /// once made, so an Undo step can keep it.
    /// </summary>
    internal sealed class TableMark
    {
        internal TableMark(TableMarkKind kind, Color colour, float width, Vector3[] points, string text, float yaw,
            TableMarkStyle style = TableMarkStyle.Plain)
        {
            Id = Guid.NewGuid(); // N2a: the same drawing on every computer (online changes name it by this)
            Kind = kind;
            Style = style;
            Colour = colour;
            Width = width;
            Points = points ?? Array.Empty<Vector3>();
            Text = text ?? string.Empty;
            Yaw = yaw;
        }

        /// <summary>N2a: this drawing's identity, the same on every computer (a changed toy is a new drawing).</summary>
        public Guid Id { get; }
        public TableMarkKind Kind { get; }
        public TableMarkStyle Style { get; }
        public Color Colour { get; }

        /// <summary>The line's width, or a label's letter height (world units).</summary>
        public float Width { get; }

        /// <summary>The path as drawn (a swirl or wave is made around it when shown).</summary>
        public Vector3[] Points { get; }
        public string Text { get; }

        /// <summary>A label's turn on the table (degrees): it reads upright for whoever placed it.</summary>
        public float Yaw { get; }
    }

    /// <summary>
    /// The table's drawings at one moment. Never changed: drawing or erasing makes a new set, so the Undo history can
    /// keep each one as it was.
    /// </summary>
    internal sealed class TableMarkSet
    {
        public static readonly TableMarkSet Empty = new TableMarkSet(Array.Empty<TableMark>());

        private readonly TableMark[] marks;

        private TableMarkSet(TableMark[] marks)
        {
            this.marks = marks;
        }

        public int Count => marks.Length;

        public TableMark this[int index] => marks[index];

        public bool Contains(TableMark mark)
        {
            for (int i = 0; i < marks.Length; i++)
            {
                if (ReferenceEquals(marks[i], mark)) return true;
            }

            return false;
        }

        public TableMarkSet With(TableMark mark)
        {
            if (mark == null) return this;
            TableMark[] next = new TableMark[marks.Length + 1];
            Array.Copy(marks, next, marks.Length);
            next[marks.Length] = mark;
            return new TableMarkSet(next);
        }

        public TableMarkSet Without(TableMark mark)
        {
            int index = -1;
            for (int i = 0; i < marks.Length && index < 0; i++)
            {
                if (ReferenceEquals(marks[i], mark)) index = i;
            }

            if (index < 0) return this;
            if (marks.Length == 1) return Empty;
            TableMark[] next = new TableMark[marks.Length - 1];
            Array.Copy(marks, 0, next, 0, index);
            Array.Copy(marks, index + 1, next, index, marks.Length - index - 1);
            return new TableMarkSet(next);
        }

        public static TableMarkSet Of(List<TableMark> list)
        {
            return list == null || list.Count == 0 ? Empty : new TableMarkSet(list.ToArray());
        }
    }

    /// <summary>
    /// The drawing tool (client checklist item 5; owner's choices 2026-10-20): the Draw tool on the tool bar opens a
    /// panel with Pen, Highlighter (MARKER), Label and Eraser (Pen and Marker draw freehand; with Shift held, a straight
    /// line from where the press started; STYLE cycles Plain, Brush, Swirl, Wavy, Dashed and Dotted), eight colours (the first is your seat's colour) and
    /// Clear all. Lines lie on whatever is under the pen (the table, mats, game boards; never on cards, pawns, tokens,
    /// dice, piles or Consoles) and stay where they were drawn when pieces move. The eraser takes a whole line or
    /// label away at a touch. Each line, label, erase or Clear is one Undo step; the drawings are kept with the table
    /// (Undo, a rebuilt table) and saved in "Save table as a game"; a new or reset table starts clean.
    /// <para>The drawings are the table's own data, kept here and in each Undo step, not in the match (multiplayer
    /// sends them through the command door later). The lines and labels are copies of the Final World prefabs in the
    /// board feedback set (Console Cards > Feedback > Create Missing Board Feedback Prefabs). Nothing here runs per
    /// frame unless a line is being drawn or the eraser is rubbing, and that allocates nothing.</para>
    /// </summary>
    public sealed partial class TabletopComposition : ITabletopDrawHandler
    {
        private const int DrawModePen = 0;
        private const int DrawModeHighlighter = 1;
        private const int DrawModeLabel = 2;
        private const int DrawModeEraser = 3;
        private const int DrawModeShape = 4; // doc 62 (owner, 2026-11-21): squares, rectangles, circles, hexagons
        private const int ShapeSquare = 0;
        private const int ShapeRectangle = 1;
        private const int ShapeCircle = 2;
        private const int ShapeHexagon = 3;
        private const int ShapeHexGrid = 4;
        private const int ShapeCount = 5;
        private const int CircleSegments = 48;
        private const int MaximumHexGridSpaces = 150;
        private static readonly float[] HexGridSizes = { 0.5f, 0.75f, 1f }; // a hexagon's centre to point, per SIZE
        private const int MaximumTableMarks = 400;
        private const int MaximumStrokePoints = 1024;
        internal const int TableMarkCapacity = MaximumTableMarks; // N2a: the host checks a joined computer's drawings against these
        internal const int TableMarkPointCapacity = MaximumStrokePoints;
        private const float StrokePointSpacing = 0.04f; // table units between two points of a line
        private const float PenLift = 0.012f; // table units above the surface (pens over highlighters)
        private const float HighlighterLift = 0.008f;
        private const float LabelLift = 0.016f;
        private const float HighlighterAlpha = 0.45f;
        private const float LabelPrefabLetterHeight = 0.64f; // the label prefab's letter height at scale 1 (world)
        private const float MarkRayLength = 500f;
        private const int MaximumStyledPoints = 4096;
        private const string ToySavedKindPrefix = "toy:"; // doc 58: a saved zone or toy is "toy:<kind>"

        // STYLE (owner, 2026-10-20): the names on the button, in the order it cycles.
        private static readonly string[] DrawStyleNames = { "PLAIN", "BRUSH", "SWIRL", "WAVY", "DASHED", "DOTTED" };
        private static AnimationCurve brushWidthCurve;

        // The swatches; the first is replaced by the seat's colour when the panel is shown.
        private static readonly Color[] DrawPalette =
        {
            new Color(0.878f, 0.325f, 0.122f, 1f),
            new Color(0.114f, 0.114f, 0.122f, 1f),
            new Color(0.98f, 0.97f, 0.93f, 1f),
            new Color(0.86f, 0.2f, 0.18f, 1f),
            new Color(0.95f, 0.66f, 0.11f, 1f),
            new Color(0.18f, 0.65f, 0.4f, 1f),
            new Color(0.2f, 0.45f, 0.85f, 1f),
            new Color(0.55f, 0.3f, 0.75f, 1f),
        };

        // Board 17 (owner, 2026-10-30): the HUD's Draw bar. Its LINE buttons in the board's order, its three sizes, and
        // its colours (the first is your seat's colour).
        private static readonly TableMarkStyle[] BarStyleOrder =
        {
            TableMarkStyle.Plain, TableMarkStyle.Dashed, TableMarkStyle.Dotted, TableMarkStyle.Wavy, TableMarkStyle.Brush,
            TableMarkStyle.Swirl,
        };

        private static readonly float[] DrawSizeScales = { 0.6f, 1f, 1.7f };

        private static readonly Color[] HudDrawPalette =
        {
            new Color(1f, 0.231f, 0.231f, 1f), // replaced by the seat's colour
            new Color(0.910f, 0.925f, 0.929f, 1f),
            new Color(1f, 0.788f, 0.231f, 1f),
            new Color(0.024f, 0.937f, 0.941f, 1f),
            new Color(0.184f, 0.482f, 1f, 1f),
            new Color(0.184f, 0.831f, 0.420f, 1f),
        };

        private const float ClearAskSeconds = 4f; // CLEAR asks again in place this long

        private readonly Color[] drawSwatches = new Color[8];
        private readonly Vector3[] strokePoints = new Vector3[MaximumStrokePoints];
        private readonly Vector3[] styledPoints = new Vector3[MaximumStyledPoints];
        private readonly RaycastHit[] markHits = new RaycastHit[16];
        private readonly List<TableMark> shownMarks = new List<TableMark>(32);
        private readonly List<GameObject> shownMarkObjects = new List<GameObject>(32);
        private TableMarkSet tableMarks = TableMarkSet.Empty;
        private BoardFeedbackSet markSet;
        private bool markSetLooked;
        private GameObject markRoot;
        private int drawMode = DrawModePen;
        private int drawShape = ShapeCircle; // owner, 2026-12-26: J's button shows a circle, so J starts with the circle
        private Vector3 shapeAnchor;
        private int drawColour;
        private int drawSize = 1;
        private float clearAskedAt = -100f;
        private TableMarkStyle drawStyle = TableMarkStyle.Plain;
        private LineRenderer strokeLine;
        private int strokeCount;
        private int strokeShownCount;
        private float strokeWidth;
        private bool strokeActive;
        private bool eraseActive;
        private int erasedCount;
        private bool labelPressActive;
        private string keysDraw;

        // SYNC-1 (owner's test, 2026-11-02: "drawing is only syncing when you finish drawing; it should be live"): the
        // line being drawn here goes to the others a few times a second, and the lines others are drawing show here.
        private const float LiveStrokeSendSeconds = 0.08f;
        private int liveStrokeSerial;
        private int liveStrokeSent;
        private float liveStrokeSentAt;
        private readonly List<RemoteStroke> remoteStrokes = new List<RemoteStroke>(4);

        private sealed class RemoteStroke
        {
            public PlayerId Player;
            public int Serial;
            public LineRenderer Line;
            public readonly Vector3[] Points = new Vector3[MaximumStrokePoints];
            public int Count;
            public TableMarkStyle Style;
            public float Width;
            public bool Ended;
        }

        /// <summary>The drawings on the table now (kept in each Undo step).</summary>
        internal TableMarkSet TableMarks => tableMarks;

        // ---------- The Draw tool's readiness and panel ----------

        // The line and label prefabs (in the board feedback set) and the panel on the tool bar.
        private bool DrawToolReady()
        {
            ToolBarView bar = runtimeUi != null ? runtimeUi.ShownToolBar : null;
            return (HudDrawBar != null || (bar != null && bar.HasDrawPanel)) && EnsureMarkSet();
        }

        // Board 17: the HUD's Draw bar beside the rail (null without it: the tool bar's panel is used).
        private TableDrawBarView HudDrawBar => runtimeUi != null ? runtimeUi.ShownDrawBar : null;

        private Color[] ActiveDrawPalette => HudDrawBar != null ? HudDrawPalette : DrawPalette;

        private bool EnsureMarkSet()
        {
            if (!markSetLooked)
            {
                markSetLooked = true;
                markSet = Resources.Load<BoardFeedbackSet>(BoardFeedbackSet.ResourcePath);
            }

            return markSet != null && markSet.TableMarkLine != null && markSet.TableMarkLabel != null;
        }

        // Called with the tool bar (RefreshToolBar): binds the panel's buttons and shows it while Draw is chosen.
        private void RefreshDrawPanel()
        {
            ToolBarView bar = runtimeUi != null ? runtimeUi.ShownToolBar : null;
            TableDrawBarView hud = HudDrawBar;
            if (hud != null)
            {
                hud.Bind(ChooseDrawMode, ChooseBarStyle, ChooseDrawSize, ChooseDrawColour, UndoDrawLine, PressDrawClear,
                    CloseDrawBar, ChooseDrawShape);
                if (bar != null && bar.HasDrawPanel) bar.ShowDraw(false); // the HUD's bar stands in for it
                ShowDrawPanel(activeTool == TableToolKind.Draw);
                return;
            }

            if (bar == null || !bar.HasDrawPanel) return;
            bar.BindDraw(ChooseDrawMode, ChooseDrawColour, ClearTableMarksByPlayer, CycleDrawStyle);
            ShowDrawPanel(activeTool == TableToolKind.Draw);
        }

        private void ShowDrawPanel(bool shown)
        {
            TableDrawBarView hud = HudDrawBar;
            if (hud != null)
            {
                hud.Show(shown);
                if (!shown)
                {
                    clearAskedAt = -100f;
                    return;
                }

                hud.SetMode(drawMode);
                hud.SetShape(drawShape);
                hud.SetStyle(Array.IndexOf(BarStyleOrder, drawStyle));
                hud.SetSize(drawSize);
                int hudCount = Mathf.Min(drawSwatches.Length, HudDrawPalette.Length);
                for (int i = 0; i < hudCount; i++) drawSwatches[i] = HudDrawPalette[i];
                drawSwatches[0] = FeedbackColour(localPlayerId); // your seat's colour
                hud.SetSwatches(drawSwatches, Mathf.Clamp(drawColour, 0, hudCount - 1));
                hud.SetClearAsking(Time.unscaledTime - clearAskedAt <= ClearAskSeconds);
                return;
            }

            ToolBarView bar = runtimeUi != null ? runtimeUi.ShownToolBar : null;
            if (bar == null || !bar.HasDrawPanel) return;
            bar.ShowDraw(shown);
            if (!shown) return;
            bar.SetDrawMode(drawMode);
            bar.SetDrawStyle(DrawStyleNames[(int)drawStyle]);
            int count = Mathf.Min(drawSwatches.Length, DrawPalette.Length);
            for (int i = 0; i < count; i++) drawSwatches[i] = DrawPalette[i];
            drawSwatches[0] = FeedbackColour(localPlayerId); // your seat's colour
            bar.SetDrawSwatches(drawSwatches, drawColour);
        }

        private void ChooseDrawMode(int mode)
        {
            if (mode < DrawModePen || mode > DrawModeShape) return;
            CancelDraw();
            drawMode = mode;
            ShowDrawPanel(true);
            RefreshToolBarState();
            if (mode == DrawModeLabel) ShowMessage("Type the label's words in the box, then click the table where it goes.");
            if (mode == DrawModeShape) ShowShapeHint();
        }

        // Doc 62: a shape button under the bar (square, rectangle, circle, hexagon, hex grid); it picks the shape tool.
        private void ChooseDrawShape(int shape)
        {
            if (shape < 0 || shape >= ShapeCount) return;
            CancelDraw();
            drawShape = shape;
            drawMode = DrawModeShape;
            ShowDrawPanel(true);
            RefreshToolBarState();
            ShowShapeHint();
        }

        private void ShowShapeHint()
        {
            ShowMessage(drawShape == ShapeHexGrid
                ? "Drag across the area to fill it with hexagons (SIZE sets how big they are)."
                : drawShape == ShapeRectangle
                    ? "Drag from one corner to the other."
                    : "Drag from the centre out to the size you want.");
        }

        private void ChooseDrawColour(int colour)
        {
            if (colour < 0 || colour >= drawSwatches.Length) return;
            drawColour = colour;
            if (drawMode == DrawModeEraser) drawMode = DrawModePen; // a colour while erasing: back to the pen

            ShowDrawPanel(true);
            RefreshToolBarState();
        }

        // STYLE: Plain → Brush → Swirl → Wavy → Dashed → Dotted → Plain. Choosing a style while erasing or labelling
        // goes back to the pen.
        private void CycleDrawStyle()
        {
            CancelDraw();
            drawStyle = (TableMarkStyle)(((int)drawStyle + 1) % DrawStyleNames.Length);
            if (drawMode == DrawModeEraser || drawMode == DrawModeLabel) drawMode = DrawModePen;
            ShowDrawPanel(true);
            RefreshToolBarState();
        }

        // Board 17: a LINE button of the HUD's bar (in the board's order).
        private void ChooseBarStyle(int index)
        {
            if (index < 0 || index >= BarStyleOrder.Length) return;
            CancelDraw();
            drawStyle = BarStyleOrder[index];
            if (drawMode == DrawModeEraser || drawMode == DrawModeLabel) drawMode = DrawModePen;
            ShowDrawPanel(true);
            RefreshToolBarState();
        }

        // Board 17: thin, medium or thick (lines drawn from now on).
        private void ChooseDrawSize(int size)
        {
            if (size < 0 || size >= DrawSizeScales.Length) return;
            drawSize = size;
            if (drawMode == DrawModeEraser) drawMode = DrawModePen;
            ShowDrawPanel(true);
            RefreshToolBarState();
        }

        // Board 17: the bar's Undo is the table's Undo (each line is one step).
        private void UndoDrawLine()
        {
            CancelDraw();
            SessionService.HandleUndoButtonPressed();
        }

        // Board 17: CLEAR asks again in place (CLEAR ALL?); a second press within a few seconds clears your drawings.
        private void PressDrawClear()
        {
            if (Time.unscaledTime - clearAskedAt <= ClearAskSeconds)
            {
                clearAskedAt = -100f;
                ClearTableMarksByPlayer();
            }
            else
            {
                clearAskedAt = Time.unscaledTime;
            }

            ShowDrawPanel(activeTool == TableToolKind.Draw);
        }

        // Board 17: ✕, I or Esc closes the bar and goes back to Select.
        private void CloseDrawBar() => ChooseTool(TableToolKind.Grab);

        // Per frame (UpdateTools): CLEAR stops asking after a while.
        private void UpdateDrawBar()
        {
            if (clearAskedAt < 0f || Time.unscaledTime - clearAskedAt <= ClearAskSeconds) return;
            clearAskedAt = -100f;
            HudDrawBar?.SetClearAsking(false);
        }

        // Board 17 keys (owner, 2026-10-30: 1, 2, 3 are the camera's, and W A S D, Q and E are taken too): I opens and
        // closes Draw; while it is chosen N, K, O and X choose the pen, highlighter (marker), label and eraser. True
        // when a key was used.
        private bool HandleDrawKeys(Keyboard keyboard)
        {
            if (keyboard.iKey.wasPressedThisFrame)
            {
                ChooseTool(activeTool == TableToolKind.Draw ? TableToolKind.Grab : TableToolKind.Draw);
                return true;
            }

            if (activeTool != TableToolKind.Draw) return false;
            if (keyboard.nKey.wasPressedThisFrame) ChooseDrawMode(DrawModePen);
            else if (keyboard.kKey.wasPressedThisFrame) ChooseDrawMode(DrawModeHighlighter);
            else if (keyboard.oKey.wasPressedThisFrame) ChooseDrawMode(DrawModeLabel);
            else if (keyboard.xKey.wasPressedThisFrame) ChooseDrawMode(DrawModeEraser);
            else if (keyboard.jKey.wasPressedThisFrame) ChooseDrawMode(DrawModeShape); // doc 62
            else return false;
            return true;
        }

        private Color CurrentDrawColour(TableMarkKind kind)
        {
            Color[] palette = ActiveDrawPalette;
            Color colour = drawColour == 0 ? FeedbackColour(localPlayerId) : palette[Mathf.Clamp(drawColour, 0, palette.Length - 1)];
            if (kind == TableMarkKind.Highlighter) colour.a = HighlighterAlpha;
            return colour;
        }

        private float MarkUnit()
        {
            return FindClassicTable() ? classicFrame.WorldPerTableUnit : 1f;
        }

        // ---------- ITabletopDrawHandler ----------

        bool ITabletopDrawHandler.WantsDraw()
        {
            return IsInitialized
                && activeTool == TableToolKind.Draw
                && tableModeStart == null
                && (componentPlacementController == null || !componentPlacementController.IsActive)
                && EnsureMarkSet();
        }

        bool ITabletopDrawHandler.TryBeginDraw(Vector2 screenPosition)
        {
            ContextMenus.CloseContextMenu();
            switch (drawMode)
            {
                case DrawModeEraser:
                    eraseActive = true;
                    erasedCount = 0;
                    EraseAt(screenPosition);
                    return true;
                case DrawModeLabel:
                    labelPressActive = true;
                    return true;
                default:
                    if (tableMarks.Count >= MaximumTableMarks)
                    {
                        ShowMessage($"The table holds up to {MaximumTableMarks} drawings. Erase some or Clear all first.");
                        return true;
                    }

                    strokeActive = true;
                    strokeCount = 0;
                    AddStrokePoint(screenPosition);
                    return true;
            }
        }

        void ITabletopDrawHandler.UpdateDraw(Vector2 screenPosition)
        {
            if (strokeActive) AddStrokePoint(screenPosition);
            else if (eraseActive) EraseAt(screenPosition);
        }

        void ITabletopDrawHandler.ReleaseDraw(Vector2 screenPosition)
        {
            if (strokeActive)
            {
                FinishStroke();
            }
            else if (eraseActive)
            {
                FinishErase();
            }
            else if (labelPressActive)
            {
                labelPressActive = false;
                PlaceLabel(screenPosition);
            }
        }

        void ITabletopDrawHandler.CancelDraw()
        {
            CancelDraw();
        }

        // A line being drawn goes away; drawings already erased stay erased (one Undo step brings them back).
        private void CancelDraw()
        {
            if (strokeActive && strokeLine != null && IsOnlineTable) online.SendStrokeEnd(localPlayerId, liveStrokeSerial, false);
            if (strokeLine != null) Destroy(strokeLine.gameObject);
            strokeLine = null;
            strokeActive = false;
            strokeCount = 0;
            labelPressActive = false;
            if (eraseActive) FinishErase();
        }

        // ---------- Lines ----------

        private void AddStrokePoint(Vector2 screenPosition)
        {
            if (strokeCount >= MaximumStrokePoints || !TryMarkPoint(screenPosition, out Vector3 point, out Vector3 normal)) return;
            bool highlighter = drawMode == DrawModeHighlighter;
            float unit = MarkUnit();
            point += normal * ((highlighter ? HighlighterLift : PenLift) * unit);
            if (drawMode == DrawModeShape)
            {
                AddShapePoint(point);
                return;
            }

            if (strokeCount > 0 && Keys.ActionModifierHeld)
            {
                // Shift held (owner, 2026-10-20): a straight line from where the line started to the pointer.
                strokePoints[1] = point;
                strokeCount = 2;
                ShowStroke(strokeLine, strokePoints, strokeCount, drawStyle, strokeWidth, true);
                liveStrokeSent = Mathf.Min(liveStrokeSent, 1); // the end point moved: it goes again
                SendLiveStroke(false);
                return;
            }

            float spacing = StrokePointSpacing * unit;
            if (strokeCount > 0 && (point - strokePoints[strokeCount - 1]).sqrMagnitude < spacing * spacing) return;
            if (strokeLine == null)
            {
                TableMarkKind kind = highlighter ? TableMarkKind.Highlighter : TableMarkKind.Pen;
                strokeWidth = LineWidth(kind);
                strokeLine = NewMarkLine(kind, CurrentDrawColour(kind), strokeWidth, drawStyle);
                strokeShownCount = 0;
                liveStrokeSerial++;
                liveStrokeSent = 0;
                liveStrokeSentAt = -1f;
                if (strokeLine == null)
                {
                    strokeActive = false;
                    return;
                }
            }

            strokePoints[strokeCount] = point;
            strokeCount++;
            ShowStroke(strokeLine, strokePoints, strokeCount, drawStyle, strokeWidth, false);
            SendLiveStroke(false);
        }

        // ---------- Shapes (doc 62) ----------

        // The first point is where the shape starts (its centre, or a corner); each move draws the whole shape again,
        // flat at that height, along the table's own directions. A hex grid shows the area it will fill.
        private void AddShapePoint(Vector3 point)
        {
            if (strokeLine == null)
            {
                shapeAnchor = point;
                strokeWidth = LineWidth(TableMarkKind.Pen);
                strokeLine = NewMarkLine(TableMarkKind.Pen, CurrentDrawColour(TableMarkKind.Pen), strokeWidth, drawStyle);
                strokeShownCount = 0;
                liveStrokeSerial++;
                liveStrokeSent = 0;
                liveStrokeSentAt = -1f;
                strokeCount = 0;
                if (strokeLine == null) strokeActive = false;
                return;
            }

            float dx = point.x - shapeAnchor.x;
            float dz = point.z - shapeAnchor.z;
            float spacing = StrokePointSpacing * MarkUnit();
            if ((dx * dx) + (dz * dz) < spacing * spacing)
            {
                strokeCount = 0; // too small to keep yet
                strokeLine.positionCount = 0;
                return;
            }

            strokeCount = BuildShape(drawShape == ShapeHexGrid ? ShapeRectangle : drawShape, shapeAnchor, dx, dz, strokePoints, 0);
            ShowStroke(strokeLine, strokePoints, strokeCount, drawStyle, strokeWidth, true);
            liveStrokeSent = 0; // every point moved: all of them go again
            SendLiveStroke(false);
        }

        // Writes one closed outline into points from start on; returns how many points it took.
        private static int BuildShape(int shape, Vector3 anchor, float dx, float dz, Vector3[] points, int start)
        {
            int n = start;
            float y = anchor.y;
            switch (shape)
            {
                case ShapeRectangle:
                    points[n++] = anchor;
                    points[n++] = new Vector3(anchor.x + dx, y, anchor.z);
                    points[n++] = new Vector3(anchor.x + dx, y, anchor.z + dz);
                    points[n++] = new Vector3(anchor.x, y, anchor.z + dz);
                    points[n++] = anchor;
                    break;
                case ShapeSquare:
                {
                    float half = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz));
                    points[n++] = new Vector3(anchor.x - half, y, anchor.z - half);
                    points[n++] = new Vector3(anchor.x + half, y, anchor.z - half);
                    points[n++] = new Vector3(anchor.x + half, y, anchor.z + half);
                    points[n++] = new Vector3(anchor.x - half, y, anchor.z + half);
                    points[n++] = points[start];
                    break;
                }
                case ShapeCircle:
                {
                    float radius = Mathf.Sqrt((dx * dx) + (dz * dz));
                    for (int i = 0; i <= CircleSegments; i++)
                    {
                        float angle = 2f * Mathf.PI * i / CircleSegments;
                        points[n++] = new Vector3(anchor.x + (radius * Mathf.Cos(angle)), y, anchor.z + (radius * Mathf.Sin(angle)));
                    }

                    break;
                }
                default:
                    n = BuildHexagon(anchor, Mathf.Sqrt((dx * dx) + (dz * dz)), points, start);
                    break;
            }

            return n - start;
        }

        // A hexagon with its points to the near and far sides (like a hexagon board's spaces); returns the end index.
        private static int BuildHexagon(Vector3 centre, float radius, Vector3[] points, int start)
        {
            int n = start;
            for (int i = 0; i <= 6; i++)
            {
                float angle = (Mathf.PI * 0.5f) - (i * Mathf.PI / 3f);
                points[n++] = new Vector3(centre.x + (radius * Mathf.Cos(angle)), centre.y, centre.z + (radius * Mathf.Sin(angle)));
            }

            return n;
        }

        // Doc 62: the area dragged becomes hexagons, rows shifted half a hexagon, each its own drawing (erased one by
        // one) and all of them one Undo step. False when none fit.
        private bool FinishHexGrid(Color colour)
        {
            float radius = HexGridSizes[Mathf.Clamp(drawSize, 0, HexGridSizes.Length - 1)] * MarkUnit();
            float width = radius * 1.7320508f;
            float pitchZ = radius * 1.5f;
            Vector3 corner = strokePoints[2]; // the rectangle's far corner
            float minX = Mathf.Min(shapeAnchor.x, corner.x);
            float maxX = Mathf.Max(shapeAnchor.x, corner.x);
            float minZ = Mathf.Min(shapeAnchor.z, corner.z);
            float maxZ = Mathf.Max(shapeAnchor.z, corner.z);
            int room = Mathf.Min(MaximumHexGridSpaces, MaximumTableMarks - tableMarks.Count);
            int made = 0;
            List<TableMark> hexes = new List<TableMark>();
            int row = 0;
            for (float z = minZ + radius; z <= maxZ - radius + 1e-4f && made < room; z += pitchZ, row++)
            {
                for (float x = minX + (width * ((row & 1) == 1 ? 1f : 0.5f)); x <= maxX - (width * 0.5f) + 1e-4f && made < room; x += width)
                {
                    Vector3[] points = new Vector3[7];
                    BuildHexagon(new Vector3(x, shapeAnchor.y, z), radius, points, 0);
                    hexes.Add(new TableMark(TableMarkKind.Pen, colour, strokeWidth, points, null, 0f, drawStyle));
                    made++;
                }
            }

            if (made == 0) return false;
            for (int i = 0; i < hexes.Count; i++)
            {
                GameObject shown = NewMarkObject(hexes[i]);
                if (shown == null) continue;
                tableMarks = tableMarks.With(hexes[i]);
                shownMarks.Add(hexes[i]);
                shownMarkObjects.Add(shown);
            }

            if (made >= room)
            {
                ShowMessage(room < MaximumHexGridSpaces
                    ? $"The table holds up to {MaximumTableMarks} drawings: the grid stops at {made} hexagons."
                    : $"A hex grid holds up to {MaximumHexGridSpaces} hexagons: drag again for more.");
            }

            return true;
        }

        // SYNC-1: the points not sent yet, at most a few times a second (all of them when <paramref name="now"/>).
        private void SendLiveStroke(bool now)
        {
            if (!IsOnlineTable || strokeLine == null || strokeCount == 0) return;
            float time = Time.unscaledTime;
            if (!now && liveStrokeSentAt >= 0f && time - liveStrokeSentAt < LiveStrokeSendSeconds) return;
            int from = Mathf.Min(liveStrokeSent, strokeCount - 1); // the last point sent goes again: it may have moved
            TableMarkKind kind = drawMode == DrawModeHighlighter ? TableMarkKind.Highlighter : TableMarkKind.Pen;
            online.SendStrokePoints(localPlayerId, liveStrokeSerial, kind, drawStyle, strokeLine.startColor, strokeWidth,
                strokePoints, Mathf.Max(0, from), strokeCount);
            liveStrokeSent = strokeCount;
            liveStrokeSentAt = time;
        }

        /// <summary>SYNC-1: points of a line another player is drawing, from <paramref name="start"/> on.</summary>
        internal void ShowRemoteStroke(PlayerId player, int serial, TableMarkKind kind, TableMarkStyle style, Color colour,
            float width, int start, Vector3[] points, int count)
        {
            RemoteStroke stroke = null;
            for (int i = 0; i < remoteStrokes.Count; i++)
            {
                if (remoteStrokes[i].Player == player) stroke = remoteStrokes[i];
            }

            if (stroke == null)
            {
                stroke = new RemoteStroke { Player = player };
                remoteStrokes.Add(stroke);
            }

            if (stroke.Line == null || stroke.Serial != serial)
            {
                if (stroke.Line != null) Destroy(stroke.Line.gameObject);
                stroke.Line = NewMarkLine(kind, colour, width, style);
                stroke.Serial = serial;
                stroke.Count = 0;
                stroke.Style = style;
                stroke.Width = width;
                stroke.Ended = false;
                if (stroke.Line == null) return;
            }

            if (start < 0 || start > stroke.Count) return; // an earlier part has not come yet: wait for it
            int end = Mathf.Min(MaximumStrokePoints, start + count);
            for (int i = start; i < end; i++) stroke.Points[i] = points[i - start];
            stroke.Count = end;
            if (stroke.Count > 0) ShowStroke(stroke.Line, stroke.Points, stroke.Count, stroke.Style, stroke.Width, true);
        }

        /// <summary>SYNC-1: another player let go: a kept line stays until the table brings it; a given-up one goes.</summary>
        internal void EndRemoteStroke(PlayerId player, int serial, bool kept)
        {
            for (int i = remoteStrokes.Count - 1; i >= 0; i--)
            {
                RemoteStroke stroke = remoteStrokes[i];
                if (stroke.Player != player || stroke.Serial != serial) continue;
                if (kept)
                {
                    stroke.Ended = true;
                    continue;
                }

                if (stroke.Line != null) Destroy(stroke.Line.gameObject);
                remoteStrokes.RemoveAt(i);
            }
        }

        /// <summary>SYNC-1: no lines from other computers (the table is no longer shared).</summary>
        internal void ClearRemoteStrokes()
        {
            for (int i = 0; i < remoteStrokes.Count; i++)
            {
                if (remoteStrokes[i].Line != null) Destroy(remoteStrokes[i].Line.gameObject);
            }

            remoteStrokes.Clear();
        }

        // The table's drawings came: lines others finished are now among them, so the live copies go.
        private void DropEndedRemoteStrokes()
        {
            for (int i = remoteStrokes.Count - 1; i >= 0; i--)
            {
                if (!remoteStrokes[i].Ended) continue;
                if (remoteStrokes[i].Line != null) Destroy(remoteStrokes[i].Line.gameObject);
                remoteStrokes.RemoveAt(i);
            }
        }

        // Puts the line's shape into the Line Renderer: the path itself (Plain, Brush, Dashed, Dotted) or a swirl or
        // wave made around it. While drawing only the new points are written (the earlier ones never change), unless
        // the path was redrawn (a straight line with Shift). No allocation.
        private void ShowStroke(LineRenderer line, Vector3[] path, int count, TableMarkStyle style, float width, bool rewriteAll)
        {
            int shown = BuildStyledPath(path, count, style, width);
            int from = rewriteAll || line != strokeLine ? 0 : Mathf.Min(strokeShownCount, shown);
            if (from > 0 && from == shown) from = shown - 1; // the end point may have moved
            line.positionCount = shown;
            for (int i = Mathf.Max(0, from - 1); i < shown; i++) line.SetPosition(i, styledPoints[i]);
            if (line == strokeLine) strokeShownCount = shown;
        }

        // The points the Line Renderer shows for a path, into styledPoints. A swirl loops around the path and a wave
        // swings across it, both lying flat; their size follows the line's width.
        private int BuildStyledPath(Vector3[] path, int count, TableMarkStyle style, float width)
        {
            if (style != TableMarkStyle.Swirl && style != TableMarkStyle.Wavy || count < 2)
            {
                int plain = Mathf.Min(count, MaximumStyledPoints);
                Array.Copy(path, styledPoints, plain);
                return plain;
            }

            bool swirl = style == TableMarkStyle.Swirl;
            float size = Mathf.Max(0.001f, width);
            float radius = swirl ? 2.5f * size : 1.6f * size; // loop radius, or wave height
            float period = swirl ? 3f * radius : 7f * size; // path length per loop or per wave
            float step = period / 16f;
            int written = 0;
            float travelled = 0f; // path length walked so far
            float next = 0f; // where the next styled point goes
            for (int i = 1; i < count && written < MaximumStyledPoints; i++)
            {
                Vector3 a = path[i - 1];
                Vector3 b = path[i];
                Vector3 along = b - a;
                float length = along.magnitude;
                if (length < 1e-6f) continue;
                Vector3 flat = new Vector3(along.x, 0f, along.z);
                Vector3 tangent = flat.sqrMagnitude > 1e-10f ? flat.normalized : Vector3.forward;
                Vector3 side = new Vector3(tangent.z, 0f, -tangent.x);
                while (next <= travelled + length && written < MaximumStyledPoints)
                {
                    Vector3 onPath = Vector3.Lerp(a, b, (next - travelled) / length);
                    float angle = 2f * Mathf.PI * next / period;
                    styledPoints[written++] = swirl
                        ? onPath + (side * (radius * Mathf.Sin(angle))) - (tangent * (radius * (1f - Mathf.Cos(angle))))
                        : onPath + (side * (radius * Mathf.Sin(angle)));
                    next += step;
                }

                travelled += length;
            }

            if (written == 0) styledPoints[written++] = path[0];
            return written;
        }

        private float LineWidth(TableMarkKind kind)
        {
            float unit = MarkUnit();
            return (kind == TableMarkKind.Highlighter ? markSet.HighlighterWidth : markSet.PenWidth) * unit
                * DrawSizeScales[Mathf.Clamp(drawSize, 0, DrawSizeScales.Length - 1)]; // board 17: SIZE
        }

        // The line is kept: one Undo step. A click without moving leaves a dot.
        private void FinishStroke()
        {
            strokeActive = false;
            if (drawMode == DrawModeShape)
            {
                FinishShape();
                return;
            }

            if (strokeLine == null || strokeCount == 0)
            {
                if (strokeLine != null) Destroy(strokeLine.gameObject);
                strokeLine = null;
                strokeCount = 0;
                return;
            }

            if (strokeCount == 1)
            {
                strokePoints[1] = strokePoints[0] + new Vector3(0.002f, 0f, 0f);
                strokeCount = 2;
                ShowStroke(strokeLine, strokePoints, strokeCount, drawStyle, strokeWidth, true);
            }

            SendLiveStroke(true);
            if (IsOnlineTable) online.SendStrokeEnd(localPlayerId, liveStrokeSerial, true);
            Vector3[] points = new Vector3[strokeCount];
            Array.Copy(strokePoints, points, strokeCount);
            bool highlighter = drawMode == DrawModeHighlighter;
            TableMarkKind kind = highlighter ? TableMarkKind.Highlighter : TableMarkKind.Pen;
            TableMark mark = new TableMark(kind, strokeLine.startColor, strokeWidth, points, null, 0f, drawStyle);
            tableMarks = tableMarks.With(mark);
            shownMarks.Add(mark);
            shownMarkObjects.Add(strokeLine.gameObject);
            strokeLine = null;
            strokeCount = 0;
            SessionService.RecordTableMarkStep(highlighter ? "highlighted on the table" : "drew a line");
        }

        // Doc 62: a shape is kept like a line (a pen drawing, one Undo step); a hex grid becomes its hexagons. A click
        // without dragging leaves nothing.
        private void FinishShape()
        {
            bool grid = drawShape == ShapeHexGrid;
            if (strokeLine == null || strokeCount < 2)
            {
                if (strokeLine != null)
                {
                    if (IsOnlineTable) online.SendStrokeEnd(localPlayerId, liveStrokeSerial, false);
                    Destroy(strokeLine.gameObject);
                }

                strokeLine = null;
                strokeCount = 0;
                return;
            }

            if (grid)
            {
                if (IsOnlineTable) online.SendStrokeEnd(localPlayerId, liveStrokeSerial, false); // the area outline goes
                Color colour = strokeLine.startColor;
                Destroy(strokeLine.gameObject);
                strokeLine = null;
                bool made = FinishHexGrid(colour);
                strokeCount = 0;
                if (made) SessionService.RecordTableMarkStep("drew a hex grid");
                else ShowMessage("Drag a bigger area for the hex grid (or pick a smaller SIZE).");
                return;
            }

            SendLiveStroke(true);
            if (IsOnlineTable) online.SendStrokeEnd(localPlayerId, liveStrokeSerial, true);
            Vector3[] points = new Vector3[strokeCount];
            Array.Copy(strokePoints, points, strokeCount);
            TableMark mark = new TableMark(TableMarkKind.Pen, strokeLine.startColor, strokeWidth, points, null, 0f, drawStyle);
            tableMarks = tableMarks.With(mark);
            shownMarks.Add(mark);
            shownMarkObjects.Add(strokeLine.gameObject);
            strokeLine = null;
            strokeCount = 0;
            SessionService.RecordTableMarkStep(drawShape == ShapeCircle ? "drew a circle"
                : drawShape == ShapeHexagon ? "drew a hexagon"
                : drawShape == ShapeSquare ? "drew a square" : "drew a rectangle");
        }

        // ---------- Labels ----------

        private void PlaceLabel(Vector2 screenPosition)
        {
            ToolBarView bar = runtimeUi != null ? runtimeUi.ShownToolBar : null;
            TableDrawBarView hud = HudDrawBar;
            string words = hud != null ? hud.LabelText : bar != null ? bar.DrawLabelText : string.Empty;
            words = words != null ? words.Trim() : string.Empty;
            if (words.Length == 0)
            {
                ShowMessage("Type the label's words in the box first, then click the table.");
                return;
            }

            if (tableMarks.Count >= MaximumTableMarks)
            {
                ShowMessage($"The table holds up to {MaximumTableMarks} drawings. Erase some or Clear all first.");
                return;
            }

            if (!TryMarkPoint(screenPosition, out Vector3 point, out Vector3 normal))
            {
                ShowMessage("Click on the table (or a mat or board) to place the label.");
                return;
            }

            float unit = MarkUnit();
            point += normal * (LabelLift * unit);
            float yaw = cameraInputAdapter != null && cameraInputAdapter.CameraController != null
                ? cameraInputAdapter.CameraController.YawDegrees
                : 0f;
            TableMark mark = new TableMark(
                TableMarkKind.Label,
                CurrentDrawColour(TableMarkKind.Label),
                markSet.LabelHeight * unit,
                new[] { point },
                words,
                yaw);
            GameObject shown = NewMarkObject(mark);
            if (shown == null) return;
            tableMarks = tableMarks.With(mark);
            shownMarks.Add(mark);
            shownMarkObjects.Add(shown);
            SessionService.RecordTableMarkStep("placed a label");
        }

        // ---------- Erasing ----------

        // Every line or label the eraser touches goes, whole (owner's choice).
        private void EraseAt(Vector2 screenPosition)
        {
            if (shownMarks.Count == 0 || !TryMarkPoint(screenPosition, out Vector3 point, out _)) return;
            float radius = markSet.EraserRadius * MarkUnit();
            for (int i = shownMarks.Count - 1; i >= 0; i--)
            {
                TableMark mark = shownMarks[i];
                if (IsToyMark(mark.Kind) ? !ToyTouches(mark, point, radius) : !MarkTouches(mark, point, radius)) continue;
                if (shownMarkObjects[i] != null) Destroy(shownMarkObjects[i]);
                shownMarks.RemoveAt(i);
                shownMarkObjects.RemoveAt(i);
                tableMarks = tableMarks.Without(mark);
                erasedCount++;
            }
        }

        private void FinishErase()
        {
            eraseActive = false;
            PruneToyVisuals();
            int erased = erasedCount;
            erasedCount = 0;
            if (erased == 0) return;
            SessionService.RecordTableMarkStep(erased == 1 ? "erased a drawing" : $"erased {erased} drawings");
        }

        // Flat distance (seen from above) from the eraser to the line or label.
        private static bool MarkTouches(TableMark mark, Vector3 point, float radius)
        {
            Vector3[] points = mark.Points;
            if (points.Length == 0) return false;
            if (mark.Kind == TableMarkKind.Label)
            {
                float reach = Mathf.Max(radius + (0.5f * mark.Width), 0.3f * mark.Width * mark.Text.Length);
                return FlatDistanceSquared(points[0], point) <= reach * reach;
            }

            float spread = mark.Style == TableMarkStyle.Swirl ? 2.5f : mark.Style == TableMarkStyle.Wavy ? 1.6f : 0.5f;
            float touch = radius + (spread * mark.Width);
            float touchSquared = touch * touch;
            if (points.Length == 1) return FlatDistanceSquared(points[0], point) <= touchSquared;
            for (int i = 1; i < points.Length; i++)
            {
                if (FlatSegmentDistanceSquared(points[i - 1], points[i], point) <= touchSquared) return true;
            }

            return false;
        }

        private static float FlatDistanceSquared(Vector3 a, Vector3 b)
        {
            float x = a.x - b.x;
            float z = a.z - b.z;
            return (x * x) + (z * z);
        }

        private static float FlatSegmentDistanceSquared(Vector3 a, Vector3 b, Vector3 point)
        {
            float abX = b.x - a.x;
            float abZ = b.z - a.z;
            float lengthSquared = (abX * abX) + (abZ * abZ);
            float t = lengthSquared <= 1e-8f
                ? 0f
                : Mathf.Clamp01((((point.x - a.x) * abX) + ((point.z - a.z) * abZ)) / lengthSquared);
            float x = a.x + (abX * t) - point.x;
            float z = a.z + (abZ * t) - point.z;
            return (x * x) + (z * z);
        }

        // ---------- Clear all ----------

        private void ClearTableMarksByPlayer()
        {
            CancelDraw();
            if (tableMarks.Count == 0)
            {
                ShowMessage("Nothing is drawn on the table.");
                return;
            }

            // Doc 58: zones and toys stay (each has its own Remove).
            List<TableMark> kept = new List<TableMark>();
            for (int i = 0; i < tableMarks.Count; i++)
            {
                if (IsToyMark(tableMarks[i].Kind)) kept.Add(tableMarks[i]);
            }

            int count = tableMarks.Count - kept.Count;
            if (count == 0)
            {
                ShowMessage("Nothing is drawn on the table.");
                return;
            }

            ShowTableMarks(TableMarkSet.Of(kept));
            SessionService.RecordTableMarkStep("cleared the drawings");
            ShowMessage(count == 1 ? "Cleared 1 drawing (Undo brings it back)." : $"Cleared {count} drawings (Undo brings them back).");
        }

        // ---------- Where the pen touches ----------

        // The nearest surface under the pointer that can be drawn on: the table, a mat or a board, and a game's fixed
        // board tiles (anything else that is not a piece, a pile, a Console or the hand).
        private bool TryMarkPoint(Vector2 screenPosition, out Vector3 point, out Vector3 normal)
        {
            point = Vector3.zero;
            normal = Vector3.up;
            UnityCamera camera = targetCamera;
            if (camera == null) return false;
            Ray ray = camera.ScreenPointToRay(screenPosition);
            int count = Physics.RaycastNonAlloc(ray, markHits, MarkRayLength, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            float nearest = float.MaxValue;
            bool found = false;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = markHits[i];
                if (hit.distance >= nearest || !IsDrawSurface(hit.collider)) continue;
                nearest = hit.distance;
                point = hit.point;
                normal = hit.normal.y > 0.1f ? hit.normal : Vector3.up;
                found = true;
            }

            return found;
        }

        private bool IsDrawSurface(Collider collider)
        {
            if (collider == null) return false;
            TabletopObjectView piece = collider.GetComponentInParent<TabletopObjectView>();
            if (piece != null)
            {
                // A game's board tiles never move, so they are part of the board (Trap Floor's floor).
                return piece is CardView
                    && piece.IsBound
                    && piece.BoundState != null
                    && ActiveCartridge.IsFixedBoardPiece(piece.BoundState.Id);
            }

            return collider.GetComponentInParent<IContainerLayoutView>() == null
                && collider.GetComponentInParent<IContainerView>() == null
                && collider.GetComponentInParent<ConsoleView>() == null
                && collider.GetComponentInParent<PileBayView>() == null
                && collider.GetComponentInParent<HandTrayRig>() == null;
        }

        // ---------- What is shown ----------

        /// <summary>
        /// Shows exactly these drawings (Undo and Redo, a new or reset table, a game laid out). Drawings already shown
        /// stay; the others are made or taken away. Event-time only.
        /// </summary>
        internal void ShowTableMarks(TableMarkSet marks)
        {
            DropEndedRemoteStrokes(); // SYNC-1
            // SYNC-1: a table from another computer leaves a line being drawn here alone (it is added when let go).
            if (!(IsOnlineTable && online.ApplyingTable))
            {
                if (strokeLine != null) Destroy(strokeLine.gameObject);
                strokeLine = null;
                strokeActive = false;
                strokeCount = 0;
                eraseActive = false;
                erasedCount = 0;
                labelPressActive = false;
            }

            tableMarks = marks ?? TableMarkSet.Empty;
            for (int i = shownMarks.Count - 1; i >= 0; i--)
            {
                if (tableMarks.Contains(shownMarks[i])) continue;
                if (shownMarkObjects[i] != null) Destroy(shownMarkObjects[i]);
                shownMarks.RemoveAt(i);
                shownMarkObjects.RemoveAt(i);
            }

            for (int i = 0; i < tableMarks.Count; i++)
            {
                TableMark mark = tableMarks[i];
                if (shownMarks.Contains(mark)) continue;
                GameObject shown = NewMarkObject(mark);
                if (shown == null) continue;
                shownMarks.Add(mark);
                shownMarkObjects.Add(shown);
            }

            PruneToyVisuals(); // doc 58: toys taken away
            toyCheckPending = true;
        }

        private GameObject NewMarkObject(TableMark mark)
        {
            if (IsToyMark(mark.Kind)) return NewToyObject(mark); // doc 58
            if (mark.Kind == TableMarkKind.Label)
            {
                if (!EnsureMarkSet() || mark.Points.Length == 0) return null;
                TextMesh label = Instantiate(markSet.TableMarkLabel, MarkRoot());
                label.text = mark.Text;
                label.color = mark.Colour;
                label.transform.SetPositionAndRotation(mark.Points[0], Quaternion.Euler(90f, mark.Yaw, 0f));
                float scale = mark.Width / LabelPrefabLetterHeight;
                label.transform.localScale = new Vector3(scale, scale, scale);
                return label.gameObject;
            }

            LineRenderer line = NewMarkLine(mark.Kind, mark.Colour, mark.Width, mark.Style);
            if (line == null) return null;
            ShowStroke(line, mark.Points, mark.Points.Length, mark.Style, mark.Width, true);
            return line.gameObject;
        }

        // A flat line from the prefab, in this colour, width and style (a highlighter lies under pen lines). A brush is
        // thick in the middle and thin at its ends; dashes and dots come from their own repeating pictures.
        private LineRenderer NewMarkLine(TableMarkKind kind, Color colour, float width, TableMarkStyle style)
        {
            if (!EnsureMarkSet()) return null;
            LineRenderer line = Instantiate(markSet.TableMarkLine, MarkRoot());
            line.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            line.useWorldSpace = true;
            line.alignment = LineAlignment.TransformZ;
            line.positionCount = 0;
            line.widthMultiplier = width;
            line.startColor = colour;
            line.endColor = colour;
            line.sortingOrder = kind == TableMarkKind.Highlighter ? 0 : 1;
            if (style == TableMarkStyle.Brush)
            {
                brushWidthCurve ??= new AnimationCurve(
                    new Keyframe(0f, 0.2f), new Keyframe(0.12f, 1f), new Keyframe(0.88f, 1f), new Keyframe(1f, 0.2f));
                line.widthCurve = brushWidthCurve;
                line.widthMultiplier = 2f * width;
            }

            Material pattern = style == TableMarkStyle.Dashed ? markSet.TableMarkDashMaterial
                : style == TableMarkStyle.Dotted ? markSet.TableMarkDotMaterial
                : null;
            if (pattern != null)
            {
                // One dash (plus its gap) is four widths long; one dot (plus its gap) two.
                line.sharedMaterial = pattern;
                line.textureMode = LineTextureMode.Tile;
                float repeat = style == TableMarkStyle.Dashed ? 4f * width : 2f * width;
                line.textureScale = new Vector2(1f / Mathf.Max(0.0001f, repeat), 1f);
            }

            return line;
        }

        private Transform MarkRoot()
        {
            if (markRoot == null)
            {
                markRoot = new GameObject("Table Drawings");
                SceneManager.MoveGameObjectToScene(markRoot, gameObject.scene);
            }

            return markRoot.transform;
        }

        // The table is going away for good (OnDestroy).
        private void DestroyTableMarks()
        {
            shownMarks.Clear();
            shownMarkObjects.Clear();
            toyVisuals.Clear();
            tableMarks = TableMarkSet.Empty;
            strokeLine = null;
            if (markRoot != null) Destroy(markRoot);
            markRoot = null;
        }

        // ---------- Saving with the table ("Save table as a game") ----------

        /// <summary>Writes the drawings into a saved table: table coordinates and a height above the table's top.</summary>
        internal void SaveTableMarks(List<SavedMark> saved)
        {
            if (saved == null || coordinateConverter == null) return;
            Vector3 up = coordinateConverter.WorldUp;
            for (int i = 0; i < tableMarks.Count; i++)
            {
                TableMark mark = tableMarks[i];
                SavedMark entry = new SavedMark
                {
                    kind = IsToyMark(mark.Kind)
                        ? ToySavedKindPrefix + ((int)mark.Kind).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : mark.Kind == TableMarkKind.Label
                        ? SavedMark.Label
                        : mark.Kind == TableMarkKind.Highlighter ? SavedMark.Highlighter : SavedMark.Pen,
                    r = mark.Colour.r,
                    g = mark.Colour.g,
                    b = mark.Colour.b,
                    a = mark.Colour.a,
                    width = mark.Width / Mathf.Max(0.0001f, MarkUnit()),
                    text = mark.Text,
                    yaw = mark.Yaw,
                    style = (int)mark.Style,
                };
                for (int p = 0; p < mark.Points.Length; p++)
                {
                    Vector3 world = mark.Points[p];
                    TableCoordinate coordinate = coordinateConverter.ToTableCoordinate(world);
                    float height = Vector3.Dot(world - coordinateConverter.ToWorldPosition(coordinate), up);
                    entry.points.Add((float)coordinate.X);
                    entry.points.Add((float)coordinate.Y);
                    entry.points.Add(height);
                }

                saved.Add(entry);
            }
        }

        /// <summary>
        /// Puts a saved table's drawings on the table, as part of its start (no Undo step of their own). Drawings
        /// already there stay.
        /// </summary>
        internal void LoadTableMarks(List<SavedMark> saved)
        {
            if (saved == null || saved.Count == 0 || coordinateConverter == null) return;
            Vector3 up = coordinateConverter.WorldUp;
            float unit = MarkUnit();
            List<TableMark> marks = new List<TableMark>(tableMarks.Count + saved.Count);
            for (int i = 0; i < tableMarks.Count; i++) marks.Add(tableMarks[i]);
            for (int i = 0; i < saved.Count && marks.Count < MaximumTableMarks; i++)
            {
                SavedMark entry = saved[i];
                if (entry == null || entry.points == null || entry.points.Count < 3) continue;
                int count = Mathf.Min(entry.points.Count / 3, MaximumStrokePoints);
                Vector3[] points = new Vector3[count];
                for (int p = 0; p < count; p++)
                {
                    TableCoordinate coordinate = new TableCoordinate(entry.points[3 * p], entry.points[(3 * p) + 1]);
                    points[p] = coordinateConverter.ToWorldPosition(coordinate) + (up * entry.points[(3 * p) + 2]);
                }

                TableMarkKind kind = entry.kind == SavedMark.Label
                    ? TableMarkKind.Label
                    : entry.kind == SavedMark.Highlighter ? TableMarkKind.Highlighter : TableMarkKind.Pen;
                if (entry.kind != null && entry.kind.StartsWith(ToySavedKindPrefix, StringComparison.Ordinal)
                    && int.TryParse(entry.kind.Substring(ToySavedKindPrefix.Length), out int toyKind)
                    && toyKind >= (int)TableMarkKind.HiddenZone && toyKind <= (int)TableMarkKind.PieceLook)
                {
                    kind = (TableMarkKind)toyKind; // doc 58: a zone or toy
                }
                if (kind == TableMarkKind.Label && string.IsNullOrWhiteSpace(entry.text)) continue;
                marks.Add(new TableMark(
                    kind,
                    new Color(entry.r, entry.g, entry.b, entry.a),
                    Mathf.Max(0.001f, entry.width) * unit,
                    points,
                    entry.text,
                    entry.yaw,
                    (TableMarkStyle)Mathf.Clamp(entry.style, 0, DrawStyleNames.Length - 1)));
            }

            ShowTableMarks(TableMarkSet.Of(marks));
            SessionService.FoldTableMarksIntoCurrentStep();
        }
    }
}
