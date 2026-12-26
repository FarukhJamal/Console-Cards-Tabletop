using System;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>
    /// Board 17 "Draw tool (right rail + bar)" (owner, 2026-10-30): the Draw tool's bar, part of the table HUD. It opens to
    /// the left of the rail, level with the Draw icon, while Draw is chosen: TOOL (pen N, highlighter K, label O,
    /// eraser X; I opens and closes it) | LINE (plain, dashed, dotted, wavy, brush, swirl) | SIZE (thin, medium, thick) | COLOUR (your seat's
    /// colour first) | Undo, CLEAR (asks again in place: CLEAR ALL?) and ✕ (back to Select). Under it one line of keys,
    /// the label's words box while the label tool is chosen, or (doc 62, owner 2026-11-21) the shapes while the shape
    /// tool (J) is chosen. Built by Console Cards > UI > Create Missing Table HUD.
    /// </summary>
    public sealed class TableDrawBarView : MonoBehaviour
    {
        [SerializeField] private GameObject barRoot;
        [SerializeField] private Button[] modeButtons = new Button[0];
        [SerializeField] private Image[] modeFills = new Image[0];
        [SerializeField] private Button[] styleButtons = new Button[0];
        [SerializeField] private Image[] styleFills = new Image[0];
        [SerializeField] private Button[] sizeButtons = new Button[0];
        [SerializeField] private Image[] sizeFills = new Image[0];
        [SerializeField] private Button[] swatchButtons = new Button[0];
        [SerializeField] private Image[] swatchImages = new Image[0];
        [SerializeField] private Image[] swatchRings = new Image[0];
        [SerializeField] private Button undoButton;
        [SerializeField] private Button clearButton;
        [SerializeField] private Text clearLabel;
        [SerializeField] private Image clearFill;
        [SerializeField] private Button closeButton;
        [SerializeField] private GameObject keysLine;
        [SerializeField] private InputField labelInput;
        [SerializeField] private GameObject shapesLine;
        [SerializeField] private Button[] shapeButtons = new Button[0];
        [SerializeField] private Image[] shapeFills = new Image[0];

        [Header("Colours")]
        [SerializeField] private Color onFill = new Color(0.110f, 0.235f, 0.239f, 1f);
        [SerializeField] private Color offFill = new Color(0f, 0f, 0f, 0f);
        [SerializeField] private Color clearWords = new Color(1f, 0.478f, 0.420f, 1f);
        [SerializeField] private Color askWords = new Color(1f, 1f, 1f, 1f);
        [SerializeField] private Color askFill = new Color(0.851f, 0.204f, 0.165f, 1f);

        private Action<int> chooseMode;
        private Action<int> chooseStyle;
        private Action<int> chooseSize;
        private Action<int> chooseColour;
        private Action undo;
        private Action clear;
        private Action close;
        private Action<int> chooseShape;
        private bool bound;

        public bool IsComplete => barRoot != null
            && modeButtons != null && modeButtons.Length >= 4
            && styleButtons != null && styleButtons.Length >= 6
            && sizeButtons != null && sizeButtons.Length >= 3
            && swatchButtons != null && swatchButtons.Length > 0
            && clearButton != null && closeButton != null && labelInput != null;

        public bool IsShown => barRoot != null && barRoot.activeSelf;

        public int SwatchCount => swatchButtons != null ? swatchButtons.Length : 0;

        /// <summary>The words typed for the next label.</summary>
        public string LabelText => labelInput != null ? labelInput.text : string.Empty;

        public void Bind(Action<int> mode, Action<int> style, Action<int> size, Action<int> colour, Action undoLine,
            Action clearAll, Action closeBar, Action<int> shape = null)
        {
            chooseShape = shape;
            chooseMode = mode;
            chooseStyle = style;
            chooseSize = size;
            chooseColour = colour;
            undo = undoLine;
            clear = clearAll;
            close = closeBar;
            if (bound) return; // the listeners call through the fields above
            bound = true;
            Listen(modeButtons, i => chooseMode?.Invoke(i));
            Listen(styleButtons, i => chooseStyle?.Invoke(i));
            Listen(sizeButtons, i => chooseSize?.Invoke(i));
            Listen(swatchButtons, i => chooseColour?.Invoke(i));
            if (shapeButtons != null) Listen(shapeButtons, i => chooseShape?.Invoke(i));
            if (undoButton != null) undoButton.onClick.AddListener(() => undo?.Invoke());
            clearButton.onClick.AddListener(() => clear?.Invoke());
            closeButton.onClick.AddListener(() => close?.Invoke());
        }

        // Owner, 2026-12-26 (screenshot: the keys line lay over the right player's name and could not be read): the line
        // under the bar (keys, the label's words or the shapes) sits just under the bar, right-aligned with it, and the keys line gets the
        // shapes line's backing. Done once, when the HUD fits its rail.
        public void TuckLinesUnderBar(float gap)
        {
            if (!(barRoot != null && barRoot.transform is RectTransform bar)) return;
            float top = bar.anchoredPosition.y - bar.rect.height - gap;
            float right = bar.anchoredPosition.x; // right-aligned with the bar, clear of the rail
            Tuck(keysLine, right, top);
            Tuck(labelInput != null ? labelInput.gameObject : null, right, top);
            Tuck(shapesLine, right, top);
            if (keysLine == null || keysLine.GetComponent<Graphic>() != null) return;
            Image backing = shapesLine != null ? shapesLine.GetComponent<Image>() : null;
            Image keysBacking = keysLine.AddComponent<Image>();
            keysBacking.raycastTarget = false;
            if (backing != null)
            {
                keysBacking.sprite = backing.sprite;
                keysBacking.type = backing.type;
                keysBacking.pixelsPerUnitMultiplier = backing.pixelsPerUnitMultiplier;
                keysBacking.color = backing.color;
            }
            else
            {
                keysBacking.color = new Color(0.05f, 0.07f, 0.08f, 0.9f);
            }
        }

        private static void Tuck(GameObject line, float right, float top)
        {
            if (line != null && line.transform is RectTransform rect)
                rect.anchoredPosition = new Vector2(right, top); // its pivot is its top right corner, as the bar's
        }

        private static void Listen(Button[] buttons, Action<int> press)
        {
            for (int i = 0; i < buttons.Length; i++)
            {
                if (buttons[i] == null) continue;
                int index = i;
                buttons[i].onClick.AddListener(() => press(index));
            }
        }

        public void Show(bool shown)
        {
            if (barRoot != null && barRoot.activeSelf != shown) barRoot.SetActive(shown);
            if (keysLine != null && keysLine.activeSelf != shown) keysLine.SetActive(shown);
            if (!shown && labelInput != null && labelInput.gameObject.activeSelf) labelInput.gameObject.SetActive(false);
            if (!shown && shapesLine != null && shapesLine.activeSelf) shapesLine.SetActive(false);
        }

        /// <summary>
        /// Lights the tool (0 pen, 1 highlighter, 2 label, 3 eraser, 4 shape); the words box shows for labels and the
        /// shapes for the shape tool, in place of the keys.
        /// </summary>
        public void SetMode(int mode)
        {
            Light(modeFills, mode);
            bool label = mode == 2 && IsShown;
            bool shape = mode == 4 && IsShown && shapesLine != null;
            if (labelInput != null && labelInput.gameObject.activeSelf != label) labelInput.gameObject.SetActive(label);
            if (shapesLine != null && shapesLine.activeSelf != shape) shapesLine.SetActive(shape);
            bool keys = !label && !shape;
            if (keysLine != null && IsShown && keysLine.activeSelf != keys) keysLine.SetActive(keys);
        }

        /// <summary>Doc 62: lights the shape (0 square, 1 rectangle, 2 circle, 3 hexagon, 4 hex grid).</summary>
        public void SetShape(int shape) => Light(shapeFills, shape);

        public void SetStyle(int index) => Light(styleFills, index);

        public void SetSize(int index) => Light(sizeFills, index);

        public void SetSwatches(Color[] colours, int chosen)
        {
            for (int i = 0; i < swatchButtons.Length; i++)
            {
                bool used = colours != null && i < colours.Length;
                if (swatchButtons[i] != null && swatchButtons[i].gameObject.activeSelf != used)
                {
                    swatchButtons[i].gameObject.SetActive(used);
                }

                if (!used) continue;
                if (i < swatchImages.Length && swatchImages[i] != null) swatchImages[i].color = colours[i];
                if (i < swatchRings.Length && swatchRings[i] != null) swatchRings[i].enabled = i == chosen;
            }
        }

        /// <summary>CLEAR asks again in place: red, CLEAR ALL?</summary>
        public void SetClearAsking(bool asking)
        {
            if (clearLabel != null)
            {
                clearLabel.text = asking ? "CLEAR ALL?" : "CLEAR";
                clearLabel.color = asking ? askWords : clearWords;
            }

            if (clearFill != null) clearFill.color = asking ? askFill : offFill;
        }

        private void Light(Image[] fills, int chosen)
        {
            for (int i = 0; fills != null && i < fills.Length; i++)
            {
                if (fills[i] != null) fills[i].color = i == chosen ? onFill : offFill;
            }
        }
    }
}
