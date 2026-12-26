using ConsoleCards.Presentation.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using static ConsoleCards.Editor.UI.UiKit;

namespace ConsoleCards.Editor.UI
{
    /// <summary>
    /// Board 17 "Draw tool (right rail + bar)" (owner, 2026-10-30): the Draw bar, built into the table HUD. It opens to the
    /// left of the rail, level with the Draw icon (I) (the rail's fifth button), 50 board px high: TOOL | LINE | SIZE | COLOUR |
    /// Undo, CLEAR, ✕; under it one line of keys (or the label's words box, or the shapes). Measured from the board (x1.5).
    /// Doc 62 (owner, 2026-11-21): a fifth tool, shapes (J): square, rectangle, circle, hexagon and hex grid.
    /// </summary>
    public static partial class TableHudBuilder
    {
        private static readonly string[] DrawIcons =
        {
            "HudDraw", "DrawHighlighter", "DrawLabel", "DrawEraser", "DrawLinePlain", "DrawLineDashed", "DrawLineDotted",
            "DrawLineWavy", "DrawLineBrush", "DrawLineSwirl",
        };

        private static readonly Color DrawGroupWords = Hex("9ba4a7");
        private static readonly Color DrawClearWords = Hex("ff7a6b");
        private static readonly Color DrawHintWords = Hex("9ba4a7");

        // Owner, 2026-12-27: the bar's sizes (UI units), shared with the menu that applies them to the built HUD.
        internal const float ToolWidth17 = 46f;
        internal const float LineWidth17 = 50f;
        internal const float SizeWidth17 = 40f;
        internal const float SwatchSize17 = 36f;
        internal const float ClearWidth17 = 84f;
        internal static readonly Color BarFace17 = new Color(0.078f, 0.094f, 0.098f, 0.97f);

        private static void BuildDrawBar17(RectTransform root, SerializedObject so)
        {
            // The rail's fifth button (Draw): its centre is 14 + 8/1.5 + 4 x 60/1.5 + 18 board px down, below the
            // rail's TOOLS header (designer note 05) and its gap.
            float centre = (14f * K) + 8f + RailHeaderHeight + 6f + (4f * 60f) + 27f;
            float barHeight = 50f * K;
            float right = -((14f * K) + 72f + 12f);
            RectTransform holder = Rect("Draw", root, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero,
                Vector2.zero);
            TableDrawBarView view = holder.gameObject.AddComponent<TableDrawBarView>();

            RectTransform bar = Rect("Bar", holder, Vector2.one, Vector2.one, Vector2.one,
                new Vector2(right, -(centre - (barHeight * 0.5f))), new Vector2(1200f, barHeight));
            // Owner, 2026-12-27 ("still very long"): the same parts, packed tighter (about a fifth shorter), on a nearly
            // solid face so the table's printed words never show through it.
            Fill(bar, BarFace17, round, Orange, 1.5f);
            Row(bar.gameObject, 12, 12, 0, 0, 8f, TextAnchor.MiddleLeft);
            Fit(bar.gameObject, true, false);

            // TOOL: pen N, highlighter K, label O, eraser X (1, 2, 3 and E are the camera's and the table's)
            RectTransform tools = DrawGroup17(bar, "Tool", "TOOL", 2f);
            string[] toolIcons = { "HudDraw", "DrawHighlighter", "DrawLabel", "DrawEraser" };
            string[] toolKeys = { "N", "K", "O", "X" };
            Button[] modeButtons = new Button[5];
            Image[] modeFills = new Image[5];
            for (int i = 0; i < 4; i++)
            {
                modeButtons[i] = DrawButton17(tools, toolIcons[i], ToolWidth17, out modeFills[i], out RectTransform rect);
                DrawIcon17(rect, toolIcons[i], 27f, 27f);
                DrawKey17(rect, toolKeys[i]);
            }

            // Doc 62: shapes (J), drawn as an outlined circle.
            modeButtons[4] = DrawButton17(tools, "DrawShape", ToolWidth17, out modeFills[4], out RectTransform shapeTool);
            Image shapeIcon = Shape(Centred("Icon", shapeTool, 27f, 27f), Soft, ring != null ? ring : circle);
            shapeIcon.raycastTarget = false;
            DrawKey17(shapeTool, "J");

            DrawRule17(bar, "Rule1");

            // LINE: plain, dashed, dotted, wavy, brush, swirl (the board's order)
            RectTransform lines = DrawGroup17(bar, "Line", "LINE", 2f);
            string[] lineIcons = { "DrawLinePlain", "DrawLineDashed", "DrawLineDotted", "DrawLineWavy", "DrawLineBrush", "DrawLineSwirl" };
            Button[] styleButtons = new Button[6];
            Image[] styleFills = new Image[6];
            for (int i = 0; i < 6; i++)
            {
                styleButtons[i] = DrawButton17(lines, lineIcons[i], LineWidth17, out styleFills[i], out RectTransform rect);
                DrawIcon17(rect, lineIcons[i], 38f, 16f);
            }

            DrawRule17(bar, "Rule2");

            // SIZE: thin, medium, thick
            RectTransform sizes = DrawGroup17(bar, "Size", "SIZE", 2f);
            float[] dots = { 9f, 15f, 22f };
            Button[] sizeButtons = new Button[3];
            Image[] sizeFills = new Image[3];
            for (int i = 0; i < 3; i++)
            {
                sizeButtons[i] = DrawButton17(sizes, "Size" + (i + 1), SizeWidth17, out sizeFills[i], out RectTransform rect);
                Image dot = Shape(Centred("Dot", rect, dots[i], dots[i]), Soft, circle);
                dot.raycastTarget = false;
            }

            DrawRule17(bar, "Rule3");

            // COLOUR: your seat's colour first, then white, yellow, teal, blue, green
            RectTransform colours = DrawGroup17(bar, "Colour", "COLOUR", 4f);
            Button[] swatchButtons = new Button[6];
            Image[] swatchImages = new Image[6];
            Image[] swatchRings = new Image[6];
            for (int i = 0; i < 6; i++)
            {
                RectTransform rect = Child("Swatch" + (i + 1), colours);
                Size(rect.gameObject, SwatchSize17, SwatchSize17, SwatchSize17);
                Image catcher = rect.gameObject.AddComponent<Image>();
                catcher.color = new Color(0f, 0f, 0f, 0f);
                swatchRings[i] = Shape(Centred("Ring", rect, SwatchSize17, SwatchSize17), Orange, ring != null ? ring : circle);
                swatchRings[i].raycastTarget = false;
                swatchRings[i].enabled = i == 0;
                swatchImages[i] = Shape(Centred("Colour", rect, SwatchSize17 - 9f, SwatchSize17 - 9f), Words, circle);
                swatchImages[i].raycastTarget = false;
                swatchButtons[i] = rect.gameObject.AddComponent<Button>();
                swatchButtons[i].targetGraphic = swatchImages[i];
            }

            DrawRule17(bar, "Rule4");

            // Undo, CLEAR (asks again), ✕
            Button undo = DrawButton17(bar, "Undo", ToolWidth17, out _, out RectTransform undoRect);
            DrawIcon17(undoRect, "HudUndo", 27f, 27f);
            Button clear = DrawButton17(bar, "Clear", ClearWidth17, out Image clearFill, out RectTransform clearRect);
            Text clearLabel = Label(Centred("Label", clearRect, ClearWidth17 - 4f, 40f), bold, 16, DrawClearWords, TextAnchor.MiddleCenter, "CLEAR");
            clearLabel.raycastTarget = false;
            Button close = DrawButton17(bar, "Close", ToolWidth17, out Image closeFill, out RectTransform closeRect);
            closeFill.color = new Color(0f, 0f, 0f, 0f);
            Outline closeEdge = closeRect.gameObject.AddComponent<Outline>();
            closeEdge.effectColor = Edge;
            closeEdge.effectDistance = new Vector2(1.5f, -1.5f);
            Text closeX = Label(Centred("Label", closeRect, ToolWidth17 - 2f, 50f), bold, 26, Soft, TextAnchor.MiddleCenter, "\u00d7");
            closeX.raycastTarget = false;

            // Under the bar: the keys, or the label's words box.
            float lineTop = centre + (barHeight * 0.5f) + (6f * K);
            RectTransform keys = Rect("Keys", holder, Vector2.one, Vector2.one, Vector2.one, new Vector2(right, -lineTop),
                new Vector2(600f, 26f * K));
            Fill(keys, new Color(0.078f, 0.094f, 0.098f, 0.7f), round, null, 0f).raycastTarget = false;
            Row(keys.gameObject, 15, 15, 0, 0, 9f, TextAnchor.MiddleLeft);
            Fit(keys.gameObject, true, false);
            DrawHintWords17(keys, "Drag to draw  ·");
            DrawHintKey17(keys, "SHIFT");
            DrawHintWords17(keys, "straight line  ·");
            DrawHintKey17(keys, "ESC");
            DrawHintWords17(keys, "back to Select  ·  drawings stay until erased");

            RectTransform wordsRect = Rect("LabelWords", holder, Vector2.one, Vector2.one, Vector2.one,
                new Vector2(right, -lineTop), new Vector2(560f, 26f * K + 6f));
            Fill(wordsRect, GlassStrong, round, Cyan, 1.5f);
            InputField words = wordsRect.gameObject.AddComponent<InputField>();
            words.targetGraphic = wordsRect.GetComponent<Image>();
            Text typed = Label(Rect("Text", wordsRect, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero,
                new Vector2(-30f, 0f)), medium, 17, Words, TextAnchor.MiddleLeft, string.Empty);
            typed.supportRichText = false;
            Text placeholder = Label(Rect("Placeholder", wordsRect, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(-30f, 0f)), medium, 17, DrawHintWords, TextAnchor.MiddleLeft,
                "Type the label's words, then click the table");
            words.textComponent = typed;
            words.placeholder = placeholder;
            words.lineType = InputField.LineType.SingleLine;
            wordsRect.gameObject.SetActive(false);

            // Doc 62: the shapes, in place of the keys while the shape tool is chosen.
            RectTransform shapesRect = Rect("Shapes", holder, Vector2.one, Vector2.one, Vector2.one, new Vector2(right, -lineTop),
                new Vector2(760f, 62f));
            Fill(shapesRect, GlassStrong, round, Orange, 1.5f);
            Row(shapesRect.gameObject, 8, 8, 4, 4, 6f, TextAnchor.MiddleLeft);
            Fit(shapesRect.gameObject, true, false);
            string[] shapeNames = { "SQUARE", "RECTANGLE", "CIRCLE", "HEXAGON", "HEX GRID" };
            Button[] shapeButtons = new Button[shapeNames.Length];
            Image[] shapeFills = new Image[shapeNames.Length];
            for (int i = 0; i < shapeNames.Length; i++)
            {
                shapeButtons[i] = DrawButton17(shapesRect, "Shape" + (i + 1), 132f, out shapeFills[i], out RectTransform rect);
                Text name = Label(Centred("Label", rect, 126f, 40f), bold, 15, Soft, TextAnchor.MiddleCenter, shapeNames[i]);
                name.raycastTarget = false;
            }

            DrawHintWords17(shapesRect, "drag on the table");
            shapesRect.gameObject.SetActive(false);
            bar.gameObject.SetActive(false);
            keys.gameObject.SetActive(false);

            SerializedObject drawSo = new SerializedObject(view);
            drawSo.FindProperty("barRoot").objectReferenceValue = bar.gameObject;
            Assign17(drawSo, "modeButtons", modeButtons);
            Assign17(drawSo, "modeFills", modeFills);
            Assign17(drawSo, "styleButtons", styleButtons);
            Assign17(drawSo, "styleFills", styleFills);
            Assign17(drawSo, "sizeButtons", sizeButtons);
            Assign17(drawSo, "sizeFills", sizeFills);
            Assign17(drawSo, "swatchButtons", swatchButtons);
            Assign17(drawSo, "swatchImages", swatchImages);
            Assign17(drawSo, "swatchRings", swatchRings);
            drawSo.FindProperty("undoButton").objectReferenceValue = undo;
            drawSo.FindProperty("clearButton").objectReferenceValue = clear;
            drawSo.FindProperty("clearLabel").objectReferenceValue = clearLabel;
            drawSo.FindProperty("clearFill").objectReferenceValue = clearFill;
            drawSo.FindProperty("closeButton").objectReferenceValue = close;
            drawSo.FindProperty("keysLine").objectReferenceValue = keys.gameObject;
            drawSo.FindProperty("labelInput").objectReferenceValue = words;
            drawSo.FindProperty("shapesLine").objectReferenceValue = shapesRect.gameObject;
            Assign17(drawSo, "shapeButtons", shapeButtons);
            Assign17(drawSo, "shapeFills", shapeFills);
            drawSo.FindProperty("onFill").colorValue = HoverFill;
            drawSo.FindProperty("clearWords").colorValue = DrawClearWords;
            drawSo.ApplyModifiedPropertiesWithoutUndo();
            so.FindProperty("drawBar").objectReferenceValue = view;
        }

        // A group of the bar: its buttons in a row and its name just above the bar.
        private static RectTransform DrawGroup17(RectTransform bar, string name, string title, float spacing)
        {
            RectTransform group = Child(name, bar);
            Row(group.gameObject, 0, 0, 0, 0, spacing, TextAnchor.MiddleLeft);
            Fit(group.gameObject, true, false);
            Size(group.gameObject, -1f, 54f);
            // On a dark tag so it reads over a light table too.
            RectTransform titleRect = Rect("Title", group, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 0f),
                new Vector2(0f, (7f * K) + 4f), new Vector2(80f, 22f));
            titleRect.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Shape7(titleRect, GlassStrong, round).raycastTarget = false;
            Row(titleRect.gameObject, 6, 6, 0, 0, 0f, TextAnchor.MiddleLeft);
            Fit(titleRect.gameObject, true, false);
            Text titleText = FitLabel(Child("Label", titleRect), bold, 14, DrawGroupWords, title);
            titleText.raycastTarget = false;
            return group;
        }

        // A bar button (36 board px high): its chosen fill (set by the view), the hover (dark teal, cyan edge).
        private static Button DrawButton17(RectTransform parent, string name, float width, out Image fill, out RectTransform rect)
        {
            rect = Child(name, parent);
            Size(rect.gameObject, width, 54f, width);
            fill = Shape7(Rect("Fill", rect, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero),
                new Color(0f, 0f, 0f, 0f), round);
            fill.raycastTarget = false;
            RectTransform hoverRect = Rect("Hover", rect, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero,
                Vector2.zero);
            Image hover = Shape7(hoverRect, HoverFill, round);
            hover.raycastTarget = true;
            Outline hoverEdge = hoverRect.gameObject.AddComponent<Outline>();
            hoverEdge.effectColor = HoverEdge;
            hoverEdge.effectDistance = new Vector2(1.5f, -1.5f);
            hoverEdge.useGraphicAlpha = true;
            Button button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = hover;
            ColorBlock colours = button.colors;
            colours.normalColor = new Color(1f, 1f, 1f, 0f);
            colours.highlightedColor = Color.white;
            colours.pressedColor = new Color(0.85f, 0.85f, 0.85f, 1f);
            colours.selectedColor = new Color(1f, 1f, 1f, 0f);
            colours.disabledColor = new Color(1f, 1f, 1f, 0f);
            button.colors = colours;
            return button;
        }

        private static void DrawIcon17(RectTransform button, string icon, float width, float height)
        {
            Sprite picture = AssetDatabase.LoadAssetAtPath<Sprite>(HudArt + icon + ".png");
            RectTransform iconRect = Centred("Icon", button, width, height);
            if (picture == null)
            {
                Label(iconRect, bold, 15, Soft, TextAnchor.MiddleCenter, icon.Substring(0, 1)).raycastTarget = false;
                return;
            }

            Image image = iconRect.gameObject.AddComponent<Image>();
            image.sprite = picture;
            image.preserveAspect = true;
            image.color = Soft;
            image.raycastTarget = false;
        }

        // The key chip at the button's top right (1, 2, 3, E).
        private static void DrawKey17(RectTransform button, string key)
        {
            RectTransform chip = Rect("Key", button, Vector2.one, Vector2.one, Vector2.one, new Vector2(5f, 9f),
                new Vector2(22f, 24f));
            chip.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Fill(chip, KeyFill, round, KeyEdge, 1.5f).raycastTarget = false;
            Label(Centred("Label", chip, 22f, 24f), bold, 13, Words, TextAnchor.MiddleCenter, key).raycastTarget = false;
        }

        private static void DrawRule17(RectTransform bar, string name)
        {
            RectTransform rule = Child(name, bar);
            Shape(rule, Edge, null).raycastTarget = false;
            Size(rule.gameObject, 1.5f, 42f, 1.5f);
        }

        private static void DrawHintWords17(RectTransform line, string words)
        {
            Text text = FitLabel(Child("Words", line), medium, 16, DrawHintWords, words);
            text.raycastTarget = false;
        }

        private static void DrawHintKey17(RectTransform line, string key)
        {
            RectTransform chip = Child("Key", line);
            Fill(chip, KeyFill, round, KeyEdge, 1.5f).raycastTarget = false;
            Row(chip.gameObject, 6, 6, 0, 0, 0f, TextAnchor.MiddleCenter);
            Fit(chip.gameObject, true, false);
            Size(chip.gameObject, -1f, 24f);
            FitLabel(Child("Label", chip), bold, 13, Words, key).alignment = TextAnchor.MiddleCenter;
        }

        private static void Assign17(SerializedObject so, string field, Object[] values)
        {
            SerializedProperty property = so.FindProperty(field);
            property.arraySize = values.Length;
            for (int i = 0; i < values.Length; i++) property.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
        }
    }
}
