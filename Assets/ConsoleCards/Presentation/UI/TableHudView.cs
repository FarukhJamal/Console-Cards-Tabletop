using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>What the HUD-B buttons do. Null members hide their buttons.</summary>
    public sealed class TableHudActions
    {
        public Action OpenMenu;
        public Action OpenSettings;
        public Action Undo;
        public Action Redo;
        public Action<TableToolKind> ChooseTool;
        public Action OpenRulebook;
        public Action OpenToolbox;
        public Action ToggleLog;
        public Action OpenHelp;
        public Action OpenShop;
        public Action ToggleHandStyle;
        /// <summary>True while the log is on screen at all (open or folded): then L is the log's own key.</summary>
        public Func<bool> IsLogShown;
        public Func<bool> ChatCueEnded; // CHAT-CUE: true once the unread chat cue is over (the Log was opened)
        /// <summary>Board 7B: true while a menu, panel or popup is open; then B and Enter are not the HUD's.</summary>
        public Func<bool> KeysBlocked;
    }

    /// <summary>
    /// HUD-B (owner, 2026-10-29: "minimise the UI so we look at the table"; colour B approved): the table's HUD on the
    /// screen edges only.
    /// <list type="bullet">
    /// <item>Top left: the logo (opens the Table menu), ROUND n in orange, whose turn in white and the turn pips.</item>
    /// <item>Under it: the teal hint bar with a dark-teal tag (it turns orange at the end of a round).</item>
    /// <item>Right edge: the rail. Tools, Undo and Redo, Shop, Log, Help, Settings, Menu. The chosen tool is orange
    /// and a hovered one teal.</item>
    /// <item>Bottom left: the Rulebook and Toolbox buttons and the turn player's chip (keys, status).</item>
    /// <item>Bottom right: END TURN in orange, the turn's other actions as small chips above it.</item>
    /// </list>
    /// It replaces the look of the session bar, the Trap Floor turn strip and player card, the rules card, the hint
    /// strip and the tool bar's buttons; their menus and panels (Table menu, Settings, Toolbox panel, Draw panel, Log,
    /// Help) keep working and are opened from here. Layout and colours are on the prefab (Final UI/Notices/TableHud).
    /// </summary>
    public sealed class TableHudView : ReusableUiView
    {
        [Serializable]
        public sealed class RailTool
        {
            public TableToolKind kind;
            public Button button;
            public Image fill;
            public Image icon;
        }

        [Serializable]
        private sealed class PlayerRow
        {
            public GameObject root;
            public Text label;
            public Image dot;
            [Tooltip("Optional: this seat's ping (Console Cards > Network > Add Ping To Rosters).")]
            public NetworkPingIndicator ping;
        }

        [Header("Status strip")]
        [SerializeField] private Button logoButton;
        [SerializeField] private GameObject roundGroup;
        [SerializeField] private Text roundWord;
        [SerializeField] private Text roundNumber;
        [SerializeField] private Text turnLabel;
        [SerializeField] private Image[] pips = new Image[0];
        [SerializeField] private Image[] pipRings = new Image[0];
        [SerializeField] private Text gameLabel;
        [SerializeField] private float activePipScale = 1.45f;

        [Header("Players panel (optional)")]
        [SerializeField] private GameObject playersPanel;
        [SerializeField] private GameObject playersList;
        [SerializeField] private Button playersToggle;
        [SerializeField] private Text playersToggleMark;
        [SerializeField] private PlayerRow[] playerRows = new PlayerRow[0];
        [SerializeField] private float compactPlayersWidth;
        private float authoredPlayersWidth;

        [Header("Hint bar")]
        [SerializeField] private GameObject hintBar;
        [SerializeField] private Image hintFill;
        [SerializeField] private Image hintTagFill;
        [SerializeField] private Text hintTag;
        [SerializeField] private Text hintText;
        [SerializeField] private Button hintGotIt;
        [SerializeField] private Button hintClose;
        [Tooltip("Board 7B (optional): the hint is one line, one step at a time; this shows which step (1/3).")]
        [SerializeField] private Text hintCount;
        [Tooltip("Board 7B (optional): a press on the hint shows its next step.")]
        [SerializeField] private Button hintNext;

        [Header("Rail")]
        [SerializeField] private RailTool[] tools = new RailTool[0];
        [SerializeField] private Button undoButton;
        [SerializeField] private Image undoIcon;
        [SerializeField] private Button redoButton;
        [SerializeField] private Image redoIcon;
        [SerializeField] private Button shopButton;
        [SerializeField] private Button logButton;
        [SerializeField] private bool useReviewHud;
        [Tooltip("Optional: the dot on the Log button that marks a chat message nobody has read yet.")]
        [SerializeField] private GameObject logUnread;
        [SerializeField] private Button helpButton;
        [SerializeField] private Button settingsButton;
        [SerializeField] private Button menuButton;
        [Tooltip("Optional: FAN / ROW for the hand tray (the tool bar's button is hidden under this HUD).")]
        [SerializeField] private Button handStyleButton;
        [Tooltip("Board 17 (optional): the Draw tool's bar beside the rail; without it Draw uses the tool bar's panel.")]
        [SerializeField] private TableDrawBarView drawBar;
        [Tooltip("Designer note 05 (optional): the rail's TOOLS header; a press hides or shows the rail's buttons.")]
        [SerializeField] private Button railToggle;
        [Tooltip("Designer note 05 (optional): the header's mark, - while the buttons show and + while they are hidden.")]
        [SerializeField] private Text railToggleMark;
        [Tooltip("Designer note 05 (optional): everything on the rail under its header.")]
        [SerializeField] private GameObject railBody;

        [Header("Bottom left")]
        [SerializeField] private Button rulebookButton;
        [SerializeField] private Button toolboxButton;
        [SerializeField] private GameObject playerChip;
        [SerializeField] private Image playerDot;
        [SerializeField] private Text playerText;
        [Tooltip("Board 7B (optional): the chip's edge, in the player's colour.")]
        [SerializeField] private Graphic playerEdge;
        [Tooltip("Board 7B (optional): the player's state (OVERCHARGED +1) as a yellow tag.")]
        [SerializeField] private GameObject playerStatusTag;
        [SerializeField] private Text playerStatusText;

        [Header("Bottom right: the turn's actions")]
        [SerializeField] private RectTransform actionsRoot;
        [Tooltip("A small chip for each action that is not the main one (cloned at run time, kept).")]
        [SerializeField] private Button actionTemplate;
        [SerializeField] private Button primaryButton;
        [SerializeField] private Text primaryLabel;
        [SerializeField] private bool preserveActionLabelCase;
        [Tooltip("Actions whose label starts with this are the big main button.")]
        [SerializeField] private string primaryActionPrefix = "End";

        [Header("Colours (colour B)")]
        [SerializeField] private Color orange = new Color(0.949f, 0.463f, 0.180f, 1f);
        [SerializeField] private Color hintTeal = new Color(0.075f, 0.541f, 0.549f, 1f);
        [SerializeField] private Color hintTagTeal = new Color(0.039f, 0.208f, 0.216f, 1f);
        [SerializeField] private Color hintTagWords = new Color(0.024f, 0.937f, 0.941f, 1f);
        [SerializeField] private Color roundEndTag = new Color(0.102f, 0.071f, 0.024f, 1f);
        [SerializeField] private Color railIdleFill = new Color(0f, 0f, 0f, 0f);
        [SerializeField] private Color railActiveFill = new Color(0.949f, 0.463f, 0.180f, 1f);
        [SerializeField] private Color railIdleIcon = new Color(0.788f, 0.816f, 0.824f, 1f);
        [SerializeField] private Color railActiveIcon = new Color(0.102f, 0.071f, 0.024f, 1f);
        [SerializeField, Range(0f, 1f)] private float disabledAlpha = 0.35f;
        [Tooltip("Designer feedback 04 (2026-12-26): the fill of a bottom button the player can press now (the purchase "
            + "window's blue); grey stays for what cannot be pressed.")]
        [SerializeField] private Color availableBlue = new Color32(18, 74, 90, 255);

        [Header("News (boards 7B and 14v2: top centre, fades after a few seconds; optional)")]
        [SerializeField] private CanvasGroup newsGroup;
        [SerializeField] private Text newsLabel;
        [SerializeField] private Image newsDot;
        [SerializeField, Min(0.5f)] private float newsSeconds = 4f;
        [SerializeField, Min(0.05f)] private float newsFadeSeconds = 0.6f;
        private float newsShownAt = -100f;

        private readonly List<Button> actionChips = new List<Button>();
        private readonly List<Text> actionChipLabels = new List<Text>();
        private readonly List<CanvasGroup> actionChipGroups = new List<CanvasGroup>();
        private CanvasGroup primaryGroup;
        private readonly List<PopupActionOption> secondaryActions = new List<PopupActionOption>();
        private readonly Dictionary<Image, Vector3> pipScales = new Dictionary<Image, Vector3>();
        private TableHudActions actions;
        private PopupActionOption primaryAction;
        private bool hasPrimary;
        private bool tipShown;
        private string statusHint = string.Empty;
        private bool roundEnded;
        private Action tipGotIt;
        private Action tipLater;
        private string tipKind = string.Empty;
        private string tipText = string.Empty;
        private bool[] toolEnabled = new bool[0];
        private bool toolsShown = true;

        public bool IsTipShown => tipShown;

        /// <summary>Board 17: the Draw tool's bar when the prefab has it whole, else null.</summary>
        public TableDrawBarView DrawBar => drawBar != null && drawBar.IsComplete ? drawBar : null;

        public void ValidateReferences()
        {
            if (logoButton == null || roundGroup == null || roundWord == null || roundNumber == null || turnLabel == null
                || gameLabel == null || hintBar == null || hintFill == null || hintTagFill == null || hintTag == null
                || hintText == null || hintGotIt == null || hintClose == null || tools == null || undoButton == null
                || redoButton == null || shopButton == null || logButton == null || helpButton == null
                || settingsButton == null || menuButton == null || rulebookButton == null || toolboxButton == null
                || playerChip == null || playerDot == null || playerText == null || actionsRoot == null
                || actionTemplate == null || primaryButton == null || primaryLabel == null)
            {
                throw new InvalidOperationException(
                    "TableHudView is missing an authored part. Run Console Cards > UI > Create Missing Table HUD (HUD-B).");
            }

            if (playersPanel != null && (playersList == null || playersToggle == null || playersToggleMark == null
                || playerRows.Length == 0 || Array.Exists(playerRows, row => row?.root == null || row.label == null || row.dot == null)))
            {
                throw new InvalidOperationException("TableHudView is missing an authored Players panel reference.");
            }
        }

        public void Bind(TableHudActions hudActions, string gameTitle)
        {
            RequireAcquired();
            ValidateReferences();
            RemoveListeners();
            actions = hudActions ?? new TableHudActions();
            Wire(logoButton, actions.OpenMenu);
            Wire(menuButton, actions.OpenMenu);
            Wire(settingsButton, actions.OpenSettings);
            Wire(undoButton, actions.Undo);
            Wire(redoButton, actions.Redo);
            Wire(rulebookButton, actions.OpenRulebook);
            Wire(toolboxButton, actions.OpenToolbox);
            PaintAvailable(rulebookButton, actions.OpenRulebook != null && rulebookButton.interactable);
            PaintAvailable(toolboxButton, actions.OpenToolbox != null && toolboxButton.interactable);
            Wire(logButton, actions.ToggleLog);
            if (useReviewHud) logButton.gameObject.SetActive(false);
            Wire(helpButton, actions.OpenHelp);
            if (handStyleButton != null)
            {
                Wire(handStyleButton, actions.ToggleHandStyle);
                handStyleButton.gameObject.SetActive(false); // shown by SetHandStyleVisible when the table has a hand tray
            }
            // The Shop comes and goes with its rule (doc 18 §15.4): SetShopVisible shows it, the action is read on press.
            shopButton.onClick.AddListener(() => actions?.OpenShop?.Invoke());
            shopButton.gameObject.SetActive(actions.OpenShop != null);
            for (int i = 0; i < tools.Length; i++)
            {
                RailTool tool = tools[i];
                if (tool?.button == null) continue;
                TableToolKind kind = tool.kind;
                tool.button.gameObject.SetActive(actions.ChooseTool != null && toolsShown);
                tool.button.onClick.AddListener(() => actions?.ChooseTool?.Invoke(kind));
            }

            if (toolEnabled.Length != tools.Length) toolEnabled = new bool[tools.Length];
            for (int i = 0; i < toolEnabled.Length; i++) toolEnabled[i] = true;

            if (railToggle != null && railBody != null)
            {
                railToggle.onClick.AddListener(ToggleRail);
                ShowRail(!RailHiddenPreference());
            }
            FitRail();

            hintGotIt.onClick.AddListener(PressGotIt);
            hintClose.onClick.AddListener(PressLater);
            if (hintNext != null) hintNext.onClick.AddListener(NextHintStep);
            primaryButton.onClick.AddListener(PressPrimary);
            primaryGroup = primaryButton.GetComponent<CanvasGroup>();
            actionTemplate.gameObject.SetActive(false);
            if (playersToggle != null)
            {
                playersToggle.onClick.AddListener(TogglePlayers);
                SetPlayersExpanded(true);
                PlacePlayersPanel();
            }
            gameLabel.text = gameTitle ?? string.Empty;
            ClearStatus();
            SetActiveTool(TableToolKind.Grab);
        }

        public override void Unbind()
        {
            ForgetClosedHint();
            RemoveListeners();
            actions = null;
            tipGotIt = null;
            tipLater = null;
            tipShown = false;
            hasPrimary = false;
        }

        // ---------- the status ----------

        /// <summary>The game's turn: round, whose turn, the pips, the hint line, the turn player's chip, the actions.</summary>
        public void ShowStatus(
            TrapFloorStatusModel status,
            FloorfallStatusModel floorfall,
            IReadOnlyList<PopupActionOption> turnActions)
        {
            RequireAcquired();
            SplitRound(status.Round, out string word, out string number);
            roundGroup.SetActive(word.Length > 0 || number.Length > 0);
            // Owner, 2026-12-23 ("Color Clash… is going in double line"): a game's name in the round's place stays on
            // one line (non-breaking spaces) and best fit sizes it down to the width instead.
            roundWord.text = number.Length == 0 ? word.Replace(' ', '\u00A0') : word;
            roundNumber.text = number;
            FitTitle(number.Length == 0); // HUD-GENERIC: a game's name in the round's place
            roundEnded = status.Phase.IndexOf("FLOOR TURN", StringComparison.OrdinalIgnoreCase) >= 0;
            hintTurnIdentity = status.Phase;
            bool anyPlayers = status.Players != null && status.Players.Count > 0;
            turnLabel.text = useReviewHud ? (anyPlayers ? "PLAYER\nTURN" : string.Empty)
                : roundEnded ? "END OF ROUND · ANYONE ROLLS" : status.Phase;
            turnLabel.gameObject.SetActive(turnLabel.text.Length > 0);
            gameLabel.gameObject.SetActive(false);
            ShowPips(status.Players);
            ShowPlayers(status.Players);
            ShowPlayer(status.Card, status.PlayerColor);

            string hint = status.ActionHelp;
            if (floorfall.Visible)
            {
                string dice = string.IsNullOrEmpty(floorfall.Dice) ? string.Empty : floorfall.Dice;
                string target = string.IsNullOrEmpty(floorfall.Target) ? floorfall.Coordinate : floorfall.Target;
                string roll = (dice + " " + target).Trim();
                if (roll.Length > 0) hint = hint.Length > 0 ? $"{roll} · {hint}" : roll;
            }

            statusHint = hint ?? string.Empty;
            // A closed hint comes back on the next turn or round, even with the same words.
            if (dismissedHint.Length > 0 && (hintTurnIdentity != dismissedTurn || roundNumber.text != dismissedRound))
            {
                dismissedHint = string.Empty;
            }

            ShowActions(turnActions);
            RefreshHint();
        }

        // HUD-GENERIC (owner, 2026-12-22: "the title of the game is wrongly placed"): a game's name stands where the
        // round is, which is sized for "ROUND"; a longer name is fitted down (on one line) instead of cut off.
        private int roundWordSize;

        private void FitTitle(bool title)
        {
            if (roundWordSize == 0) roundWordSize = roundWord.fontSize;
            if (roundWord.resizeTextForBestFit == title) return;
            roundWord.resizeTextForBestFit = title;
            roundWord.resizeTextMinSize = Mathf.Max(10, roundWordSize / 3);
            roundWord.resizeTextMaxSize = roundWordSize;
        }

        /// <summary>The objective view (Keys, collapse, victory) from the older Trap Floor flow.</summary>
        public void ShowObjective(string keyProgress, string collapseStatus, bool isWon, IReadOnlyList<PopupActionOption> turnActions)
        {
            RequireAcquired();
            roundGroup.SetActive(false);
            roundEnded = false;
            turnLabel.text = isWon ? "VICTORY" : (keyProgress ?? string.Empty);
            hintTurnIdentity = turnLabel.text;
            turnLabel.gameObject.SetActive(turnLabel.text.Length > 0);
            gameLabel.gameObject.SetActive(false);
            ShowPips(null);
            ShowPlayers(null);
            ShowPlayer(null, null);
            statusHint = collapseStatus ?? string.Empty;
            ShowActions(turnActions);
            RefreshHint();
        }

        /// <summary>No game turn (an Empty Table): the strip shows the table's name, no turn and no actions.</summary>
        public void ClearStatus()
        {
            roundGroup.SetActive(false);
            roundEnded = false;
            turnLabel.gameObject.SetActive(false);
            gameLabel.gameObject.SetActive(gameLabel.text.Length > 0);
            ShowPips(null);
            ShowPlayers(null);
            ShowPlayer(null, null);
            statusHint = string.Empty;
            ForgetClosedHint();
            ShowActions(null);
            RefreshHint();
        }

        public void SetGameTitle(string title)
        {
            gameLabel.text = title ?? string.Empty;
            if (!roundGroup.activeSelf && !turnLabel.gameObject.activeSelf)
            {
                gameLabel.gameObject.SetActive(gameLabel.text.Length > 0);
            }
        }

        // ---------- tips (doc 23 §10) ----------

        /// <summary>A tip in the hint bar, with GOT IT (never again) and × (later). It shows over the turn's hint.</summary>
        public void ShowTip(string kind, string text, Action gotIt, Action later)
        {
            tipKind = string.IsNullOrEmpty(kind) ? "TIP" : kind.ToUpperInvariant();
            tipText = FitText.Concise(text, 110);
            tipGotIt = gotIt;
            tipLater = later;
            tipShown = true;
            RefreshHint();
        }

        public void HideTip()
        {
            tipShown = false;
            tipGotIt = null;
            tipLater = null;
            RefreshHint();
        }

        /// <summary>
        /// Hides the hint bar while something else uses its place (the Toolbox panel, which has its own guidance and
        /// sits under the HUD's layer); the hint and any tip come back when it is shown again.
        /// </summary>
        public void SetHintHidden(bool hidden)
        {
            if (hintHidden == hidden) return;
            hintHidden = hidden;
            RefreshHint();
        }

        private bool hintHidden;

        private void RefreshHint()
        {
            string tag;
            string text;
            if (tipShown)
            {
                tag = tipKind;
                text = tipText;
            }
            else if (hintCount != null)
            {
                // Board 7B: one step of the turn's hint at a time, its tag naming the step.
                SplitHintSteps();
                int step = hintSteps.Count > 0 ? Mathf.Clamp(hintStep, 0, hintSteps.Count - 1) : 0;
                text = hintSteps.Count > 0 ? hintSteps[step] : string.Empty;
                tag = roundEnded ? "ROUND END" : StepTag(text);
            }
            else
            {
                tag = roundEnded ? "ROUND END" : "HINT";
                text = useReviewHud ? FirstHintLine(statusHint) : statusHint;
            }

            if (useReviewHud && tipShown) text = FirstHintLine(text);

            // Owner, 2026-10-30: "you can't close the hints": × hides the turn's hint until the next one.
            bool dismissed = !tipShown && dismissedHint.Length > 0;
            bool shown = text.Length > 0 && !hintHidden && !dismissed;
            if (hintBar.activeSelf != shown) hintBar.SetActive(shown);
            if (!shown) return;
            hintTag.text = tag;
            hintText.text = useReviewHud ? FitHintWidth(text) : text;
            hintFill.color = roundEnded && !tipShown ? orange : hintTeal;
            hintTagFill.color = roundEnded && !tipShown ? roundEndTag : hintTagTeal;
            hintTag.color = roundEnded && !tipShown ? orange : hintTagWords;
            hintGotIt.gameObject.SetActive(tipShown && tipGotIt != null);
            hintClose.gameObject.SetActive(true);
            if (hintCount != null)
            {
                bool counted = !tipShown && hintSteps.Count > 1;
                if (hintCount.gameObject.activeSelf != counted) hintCount.gameObject.SetActive(counted);
                if (counted) hintCount.text = $"{Mathf.Clamp(hintStep, 0, hintSteps.Count - 1) + 1}/{hintSteps.Count}";
            }

            if (hintNext != null) hintNext.interactable = !tipShown && hintSteps.Count > 1;
        }

        // ---------- the one-line hint's steps (board 7B) ----------

        private readonly List<string> hintSteps = new List<string>();
        private string splitHint;
        private int hintStep;

        private static string FirstHintLine(string text)
        {
            int lineBreak = text.IndexOf('\n');
            return FitText.Concise(lineBreak >= 0 ? text.Substring(0, lineBreak).TrimEnd('\r') : text, 56);
        }

        private string FitHintWidth(string text)
        {
            float width = hintText.rectTransform.rect.width * hintText.pixelsPerUnit;
            if (width <= 0f) return text;

            TextGenerationSettings settings = hintText.GetGenerationSettings(Vector2.zero);
            settings.horizontalOverflow = HorizontalWrapMode.Overflow;
            var generator = hintText.cachedTextGeneratorForLayout;
            while (generator.GetPreferredWidth(text, settings) > width)
            {
                int word = text.LastIndexOf(' ');
                if (word <= 0) return text;
                text = text.Substring(0, word).TrimEnd(',', '.', ':', ';') + "…";
            }

            return text;
        }

        // The turn's hint, one step per line, each made short (brackets dropped, one sentence, ~64 letters).
        private void SplitHintSteps()
        {
            if (string.Equals(splitHint, statusHint, StringComparison.Ordinal)) return;
            splitHint = statusHint;
            hintStep = 0;
            hintSteps.Clear();
            if (string.IsNullOrEmpty(statusHint)) return;
            string[] lines = statusHint.Replace("\r", string.Empty).Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = FitText.Concise(WithoutBrackets(lines[i]), useReviewHud ? 56 : 64).Trim().TrimEnd('.');
                if (line.Length > 0) hintSteps.Add(line);
            }
        }

        // "Draw up to 10 if needed (hover the deck)" → "Draw up to 10 if needed".
        private static string WithoutBrackets(string line)
        {
            int open = line.IndexOf('(');
            while (open >= 0)
            {
                int close = line.IndexOf(')', open);
                if (close < 0) break;
                line = line.Remove(open, close - open + 1);
                open = line.IndexOf('(');
            }

            return line.Replace("  ", " ").Replace(" ;", ";").Replace(" ,", ",").Replace(" .", ".").Trim();
        }

        private void NextHintStep()
        {
            if (tipShown || hintSteps.Count < 2) return;
            hintStep = (hintStep + 1) % hintSteps.Count;
            RefreshHint();
        }

        // DRAW PHASE, MOVE PHASE…: named by the step's first word.
        private static string StepTag(string step)
        {
            if (string.IsNullOrEmpty(step)) return "HINT";
            int end = 0;
            while (end < step.Length && char.IsLetter(step[end])) end++;
            string verb = end > 0 ? step.Substring(0, end).ToLowerInvariant() : string.Empty;
            switch (verb)
            {
                case "draw": return "DRAW PHASE";
                case "move": return "MOVE PHASE";
                case "roll": return "ROLL PHASE";
                case "buy": return "SHOP PHASE";
                case "play": return "PLAY PHASE";
                case "deal": return "DEAL PHASE";
                case "take":
                case "claim":
                case "collect": return "PRIZE";
                case "end": return "END TURN";
                case "game": return "GAME OVER"; // QA F9: a won game's or floor's hint is not a turn
                case "floor":
                case "everyone": return "FLOOR OVER";
                default: return "YOUR TURN";
            }
        }

        private void PressGotIt()
        {
            Action gotIt = tipGotIt;
            HideTip();
            gotIt?.Invoke();
        }

        private string dismissedHint = string.Empty;

        private void ForgetClosedHint()
        {
            dismissedHint = string.Empty;
            dismissedTurn = string.Empty;
            dismissedRound = string.Empty;
        }
        private string dismissedTurn = string.Empty;
        private string hintTurnIdentity = string.Empty;
        private string dismissedRound = string.Empty;

        private void PressLater()
        {
            if (!tipShown)
            {
                dismissedHint = statusHint;
                dismissedTurn = hintTurnIdentity;
                dismissedRound = roundNumber.text;
                RefreshHint();
                return;
            }

            Action later = tipLater;
            HideTip();
            later?.Invoke();
        }

        // ---------- rail ----------

        // Designer note 05 (2026-11-17): the rail's buttons hide under its TOOLS header and come back; the choice is
        // kept for the next table on this computer. Their keys keep working while they are hidden.
        private const string RailHiddenKey = "ConsoleCards.Hud.ToolsHidden";

        public bool IsRailOpen => railBody == null || railBody.activeSelf;

        private void ToggleRail()
        {
            bool open = !IsRailOpen;
            ShowRail(open);
            try
            {
                PlayerPrefs.SetInt(RailHiddenKey, open ? 0 : 1);
            }
            catch (Exception)
            {
                // The choice is only for this session then.
            }

            if (!open && IsToolActive(TableToolKind.Draw)) actions?.ChooseTool?.Invoke(TableToolKind.Grab); // its bar sits beside the hidden button
        }

        // Designer feedback 03 (2026-12-26): the rail covered part of the right player's portrait and name. Its width,
        // buttons and spacing shrink together (one scale about its top right corner); the Draw bar and its rows, which
        // open beside the rail, keep their gap to its left edge. Done once per HUD.
        private const float RailScale = 0.8f;
        private const float DrawLineGap = 8f; // between the Draw bar and the line of keys (or words, or shapes) under it

        private void FitRail()
        {
            if (railBody == null || !(railBody.transform.parent is RectTransform rail) || !(transform is RectTransform hud)
                || Mathf.Approximately(rail.localScale.x, RailScale)) return;
            Vector2 railBefore = LeftTop(rail, hud);
            rail.localScale = new Vector3(RailScale, RailScale, 1f);
            if (drawBar == null || !(drawBar.transform is RectTransform bars)) return;
            bars.anchoredPosition += new Vector2(LeftTop(rail, hud).x - railBefore.x, 0f);
            drawBar.TuckLinesUnderBar(DrawLineGap);
        }

        private static Vector2 LeftTop(RectTransform part, RectTransform hud)
        {
            part.GetWorldCorners(Corners);
            return hud.InverseTransformPoint(Corners[1]);
        }

        private void ShowRail(bool open)
        {
            if (railBody == null) return;
            if (railBody.activeSelf != open) railBody.SetActive(open);
            if (railToggleMark != null) railToggleMark.text = open ? "-" : "+";
        }

        private void TogglePlayers() => SetPlayersExpanded(!playersList.activeSelf);

        // Designer feedback 02 (2026-12-26): the players list sat far down the screen. Its top goes just below the round
        // bar: below the lower of the logo and the turn guidance line, with a small gap. Recomputed when the screen
        // changes size (the panel's anchor is a share of the height); event-time only.
        private const float PlayersGap = 12f;
        private static readonly Vector3[] Corners = new Vector3[4];

        private void PlacePlayersPanel()
        {
            if (playersPanel == null || !(playersPanel.transform is RectTransform panel) || !(transform is RectTransform hud)) return;
            float bottom = float.MaxValue;
            LowestEdge(logoButton != null ? logoButton.transform as RectTransform : null, hud, ref bottom);
            LowestEdge(hintBar != null ? hintBar.transform as RectTransform : null, hud, ref bottom);
            if (bottom == float.MaxValue) return;
            panel.GetWorldCorners(Corners);
            float top = hud.InverseTransformPoint(Corners[1]).y;
            float shift = (bottom - PlayersGap) - top;
            if (Mathf.Abs(shift) > 0.5f) panel.anchoredPosition += new Vector2(0f, shift);
        }

        private static void LowestEdge(RectTransform part, RectTransform hud, ref float bottom)
        {
            if (part == null) return;
            part.GetWorldCorners(Corners);
            bottom = Mathf.Min(bottom, hud.InverseTransformPoint(Corners[0]).y);
        }

        private void OnRectTransformDimensionsChange()
        {
            PlacePlayersPanel();
            if (compactPlayersWidth <= 0f || playersPanel == null || !(transform is RectTransform hud)
                || !(playersPanel.transform is RectTransform panel) || hud.rect.height <= 0f) return;

            if (authoredPlayersWidth <= 0f) authoredPlayersWidth = panel.sizeDelta.x;
            float aspect = hud.rect.width / hud.rect.height;
            float width = Mathf.Lerp(compactPlayersWidth, authoredPlayersWidth,
                Mathf.InverseLerp(1.6f, 16f / 9f, aspect));
            if (!Mathf.Approximately(panel.sizeDelta.x, width))
                panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        }

        private void SetPlayersExpanded(bool expanded)
        {
            playersList.SetActive(expanded);
            playersToggleMark.text = expanded ? "−" : "+";
        }

        private Color?[] rowWords;

        private static Color Opaque(Color colour) => new Color(colour.r, colour.g, colour.b, 1f);

        private void ShowPlayers(IReadOnlyList<TrapFloorHudPlayer> players)
        {
            if (playersPanel == null) return;
            int count = players?.Count ?? 0;
            if (playersPanel.activeSelf != (count > 0)) playersPanel.SetActive(count > 0);
            for (int i = 0; i < playerRows.Length; i++)
            {
                PlayerRow row = playerRows[i];
                if (row.root.activeSelf != (i < count)) row.root.SetActive(i < count);
                if (i >= count) continue;
                FitRowName(i, players[i]);
                row.dot.color = players[i].Color;
                // HUD-GENERIC: the turn player's row is lit in their colour (the authored colour otherwise).
                if (rowWords == null || rowWords.Length != playerRows.Length) rowWords = new Color?[playerRows.Length];
                if (!rowWords[i].HasValue) rowWords[i] = row.label.color;
                // Play mode 2026-12-23: Blue on the dark, see-through panel could hardly be read; the turn player's
                // name is its seat colour, lightened.
                row.label.color = players[i].Active ? Color.Lerp(Opaque(players[i].Color), Color.white, 0.35f) : rowWords[i].Value;
                if (row.ping != null) row.ping.BindTableSeat(players[i].Player);
            }
        }

        /// <summary>The colour this computer plays at a shared table (its row says "(You)"); null offline or watching.</summary>
        public Color? OwnColour { get; set; }

        // Owner, 2026-12-27 (Figma "In Game"): a row reads "Player 1 · Blue", this computer's own seat
        // "Player 2 · Red (You)". Always one line inside the row: the words shrink to its width (down to 65%), then the
        // name is shortened with "…". Online the ping chip's room is kept. Fitted only when the words or the width change.
        private const float RowPingRoom = 57f;
        private const float RowMinScale = 0.65f;
        private string[] rowNames;
        private string[] rowColourWords;
        private bool[] rowYou;
        private float[] rowWidths;
        private int[] rowSizes;

        private void FitRowName(int index, TrapFloorHudPlayer player)
        {
            Text label = playerRows[index].label;
            if (rowNames == null || rowNames.Length != playerRows.Length)
            {
                rowNames = new string[playerRows.Length];
                rowColourWords = new string[playerRows.Length];
                rowYou = new bool[playerRows.Length];
                rowWidths = new float[playerRows.Length];
                rowSizes = new int[playerRows.Length];
            }

            if (rowSizes[index] == 0) rowSizes[index] = label.fontSize;
            if (label.rectTransform.rect.width <= 0f && playersList != null && playersList.transform is RectTransform list)
                LayoutRebuilder.ForceRebuildLayoutImmediate(list); // a row just shown has no width until laid out
            bool you = OwnColour.HasValue && SameColour(OwnColour.Value, player.Color);
            float width = label.rectTransform.rect.width - (OwnColour.HasValue && playerRows[index].ping != null ? RowPingRoom : 0f);
            if (rowNames[index] == player.Name && rowColourWords[index] == player.ColourWord && rowYou[index] == you
                && Mathf.Approximately(rowWidths[index], width)) return;
            rowNames[index] = player.Name;
            rowColourWords[index] = player.ColourWord;
            rowYou[index] = you;
            rowWidths[index] = width;

            string tail = player.ColourWord.Length == 0 ? (you ? " (You)" : string.Empty)
                : you ? " · " + player.ColourWord + " (You)" : " · " + player.ColourWord;
            string name = PlayerNameLimit.Apply(player.Name);
            label.resizeTextForBestFit = false;
            label.horizontalOverflow = HorizontalWrapMode.Overflow; // never a second line
            label.text = name + tail;
            if (width <= 0f) return; // not laid out yet: fitted on the next change
            int full = rowSizes[index];
            int least = Mathf.Max(8, Mathf.RoundToInt(full * RowMinScale));
            int size = full;
            label.fontSize = size;
            while (size > least && label.preferredWidth > width) label.fontSize = --size;
            for (int cut = name.Length - 1; cut > 0 && label.preferredWidth > width; cut--)
                label.text = name.Substring(0, cut).TrimEnd() + "…" + tail;
        }

        private static bool SameColour(Color a, Color b) =>
            Mathf.Abs(a.r - b.r) < 0.01f && Mathf.Abs(a.g - b.g) < 0.01f && Mathf.Abs(a.b - b.b) < 0.01f;

        private static bool RailHiddenPreference()
        {
            try
            {
                return PlayerPrefs.GetInt(RailHiddenKey, 0) == 1;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private bool IsToolActive(TableToolKind kind)
        {
            for (int i = 0; i < tools.Length; i++)
            {
                RailTool tool = tools[i];
                if (tool != null && tool.kind == kind) return tool.fill != null && tool.fill.color == railActiveFill;
            }

            return false;
        }

        public void SetActiveTool(TableToolKind kind)
        {
            for (int i = 0; i < tools.Length; i++)
            {
                RailTool tool = tools[i];
                if (tool == null) continue;
                bool active = tool.kind == kind;
                if (tool.fill != null) tool.fill.color = active ? railActiveFill : railIdleFill;
                if (tool.kind == TableToolKind.Draw && tool.button != null)
                {
                    // MENU-1: the Draw bar opens beside this button, so its tip stays away while Draw is on.
                    HudHoverTip tip = tool.button.GetComponent<HudHoverTip>();
                    if (tip != null) tip.SetQuiet(active);
                }
                if (tool.icon != null)
                {
                    Color c = active ? railActiveIcon : railIdleIcon;
                    bool enabled = i >= toolEnabled.Length || toolEnabled[i];
                    tool.icon.color = new Color(c.r, c.g, c.b, enabled ? c.a : disabledAlpha);
                }
            }
        }

        public void SetHandStyleVisible(bool visible)
        {
            if (handStyleButton != null && handStyleButton.gameObject.activeSelf != visible)
            {
                handStyleButton.gameObject.SetActive(visible);
            }
        }

        /// <summary>The rail's tools show only when the table has its tool bar behind them.</summary>
        public void SetToolsVisible(bool visible)
        {
            toolsShown = visible;
            for (int i = 0; i < tools.Length; i++)
            {
                if (tools[i]?.button != null) tools[i].button.gameObject.SetActive(visible);
            }
        }

        public void SetToolEnabled(TableToolKind kind, bool enabled)
        {
            for (int i = 0; i < tools.Length; i++)
            {
                RailTool tool = tools[i];
                if (tool?.button == null || tool.kind != kind) continue;
                if (i < toolEnabled.Length) toolEnabled[i] = enabled;
                tool.button.interactable = enabled;
                if (tool.icon != null)
                {
                    bool active = tool.fill != null && tool.fill.color == railActiveFill;
                    Color c = active ? railActiveIcon : railIdleIcon;
                    tool.icon.color = new Color(c.r, c.g, c.b, enabled ? c.a : disabledAlpha);
                }
            }
        }

        public void SetUndoEnabled(bool enabled) => SetIconButton(undoButton, undoIcon, enabled);

        public void SetRedoEnabled(bool enabled) => SetIconButton(redoButton, redoIcon, enabled);

        /// <summary>Owner, 2026-11-20 ("no chat option"): marks the rail's Log button while a chat message is unread.</summary>
        public void SetLogUnread(bool unread)
        {
            if (logUnread != null && logUnread.activeSelf != unread) logUnread.SetActive(unread);
            // CHAT-CUE (owner, 2026-11-26): the dot above needs an object the prefab may not have, so the Log button (and the
            // rail's +/- button, when the rail is folded) also pulses while a message is unread. No object is made here.
            if (useReviewHud || logUnreadPulsing == unread || logButton == null) return;
            logUnreadPulsing = unread;
            if (unread)
            {
                logButtonScale = logButton.transform.localScale;
                if (railToggle != null) railToggleScale = railToggle.transform.localScale;
                return;
            }

            logButton.transform.localScale = logButtonScale;
            if (railToggle != null) railToggle.transform.localScale = railToggleScale;
        }

        private bool logUnreadPulsing;
        private Vector3 logButtonScale = Vector3.one;
        private Vector3 railToggleScale = Vector3.one;
        private const float LogUnreadPulseScale = 0.16f;

        // CHAT-CUE: a steady pulse on the Log button while a chat message from another player is unread. No allocation.
        private void PulseLogUnread()
        {
            if (!logUnreadPulsing || logButton == null) return;
            if (actions != null && actions.ChatCueEnded != null && actions.ChatCueEnded())
            {
                SetLogUnread(false);
                return;
            }

            float k = 1f + (LogUnreadPulseScale * (0.5f + (0.5f * Mathf.Sin(Time.unscaledTime * 6f))));
            logButton.transform.localScale = logButtonScale * k;
            if (railToggle != null) railToggle.transform.localScale = railToggleScale * k;
        }

        public void SetShopVisible(bool visible)
        {
            if (shopButton.gameObject.activeSelf != visible) shopButton.gameObject.SetActive(visible);
        }

        public void SetRulebookAvailable(bool available)
        {
            rulebookButton.interactable = available;
            PaintAvailable(rulebookButton, available);
        }

        // Designer feedback 04: grey bottom buttons looked disabled while they could be pressed. A button that can be
        // pressed has the blue fill; one that cannot keeps its authored grey. The authored fill is kept on first use.
        private readonly Dictionary<Graphic, Color> idleFills = new Dictionary<Graphic, Color>();

        private void PaintAvailable(Button button, bool available)
        {
            if (button == null || button.targetGraphic == null) return;
            Graphic fill = button.targetGraphic;
            if (!idleFills.TryGetValue(fill, out Color idle))
            {
                idle = fill.color;
                idleFills.Add(fill, idle);
            }

            Color wanted = available ? availableBlue : idle;
            if (fill.color != wanted) fill.color = wanted;
            // Owner, 2026-12-26 ("an oval line with the buttons"): an action chip's grey pill outline (its Edge) is rounder
            // than its rounded fill, so on the blue fill it showed as an oval ring around the button. A blue chip drops it.
            if (button.transform.Find("Edge") is Transform edge && edge.TryGetComponent(out Image outline)
                && outline.sprite != null && outline.sprite.name.Contains("PillFrame") && outline.enabled == available)
                outline.enabled = !available;
        }

        // ---------- the turn's actions ----------

        private void ShowActions(IReadOnlyList<PopupActionOption> turnActions)
        {
            hasPrimary = false;
            hasEndGame = false;
            secondaryActions.Clear();
            if (turnActions != null)
            {
                for (int i = 0; i < turnActions.Count; i++)
                {
                    PopupActionOption action = turnActions[i];
                    if (string.Equals(action.Label, "End Game…", StringComparison.Ordinal))
                    {
                        endGameAction = action;
                        hasEndGame = true;
                    }

                    if (!hasPrimary && IsPrimary(action))
                    {
                        primaryAction = action;
                        hasPrimary = true;
                    }
                    else
                    {
                        secondaryActions.Add(action);
                    }
                }
            }

            primaryButton.gameObject.SetActive(hasPrimary);
            if (hasPrimary)
            {
                string label = primaryAction.Label;
                if (useReviewHud)
                    label = string.Equals(label, "End Floor Turn", StringComparison.Ordinal)
                        ? "End Turn" : label.TrimEnd('…', '.');
                primaryLabel.text = preserveActionLabelCase ? label : label.ToUpperInvariant();
                primaryButton.interactable = primaryAction.Enabled;
                // UX-HOST-CHIP: END TURN on a computer that does not play the turn seat is greyed out clearly too.
                if (primaryGroup != null) primaryGroup.alpha = primaryAction.Enabled ? 1f : DisabledChipAlpha;
                PaintAvailable(primaryButton, primaryAction.Enabled);
            }

            while (actionChips.Count < secondaryActions.Count)
            {
                Button chip = Instantiate(actionTemplate, actionsRoot, false);
                chip.name = "Action" + actionChips.Count;
                int index = actionChips.Count;
                chip.onClick.AddListener(() => PressSecondary(index));
                actionChips.Add(chip);
                actionChipLabels.Add(chip.GetComponentInChildren<Text>(true));
                actionChipGroups.Add(chip.GetComponent<CanvasGroup>());
            }

            bool anyShown = false;
            for (int i = 0; i < actionChips.Count; i++)
            {
                bool shown = i < secondaryActions.Count && IsKeptBesideEndTurn(secondaryActions[i]);
                if (actionChips[i].gameObject.activeSelf != shown) actionChips[i].gameObject.SetActive(shown);
                if (!shown) continue;
                anyShown = true;
                if (actionChipLabels[i] != null)
                    actionChipLabels[i].text = useReviewHud
                        ? secondaryActions[i].Label.TrimEnd('…', '.')
                        : secondaryActions[i].Label.ToUpperInvariant();
                actionChips[i].interactable = secondaryActions[i].Enabled;
                // UX-HOST-CHIP (2026-11-06): a chip for an action that belongs to another computer's seat (or is not
                // available yet) is greyed out clearly: the button's own disabled tint left it looking pressable.
                if (actionChipGroups[i] != null)
                    actionChipGroups[i].alpha = secondaryActions[i].Enabled ? 1f : DisabledChipAlpha;
                PaintAvailable(actionChips[i], secondaryActions[i].Enabled);
            }

            // Owner, 2026-11-03: "remove the next step from the END TURN button for now": the row stays hidden...
            // Stabilization, 2026-11-05 (owner decision D): ...except the payment and prize choices, which have no other
            // way in. Without them a costed prize could be neither paid nor cancelled (Confirm and Cancel Payment
            // lived only in this row).
            actionsRoot.gameObject.SetActive(anyShown);
        }

        private const float DisabledChipAlpha = 0.4f; // UX-HOST-CHIP

        // Designer feedback 09 (2026-12-26): END GAME… is no longer kept beside END TURN; the Esc menu has it.
        private PopupActionOption endGameAction;
        private bool hasEndGame;

        /// <summary>The turn's END GAME… action, for the Esc menu's own row.</summary>
        public bool TryGetEndGame(out PopupActionOption action)
        {
            action = endGameAction;
            return hasEndGame;
        }

        private static bool IsKeptBesideEndTurn(PopupActionOption action) =>
            string.Equals(action.Label, "End Floor…", StringComparison.Ordinal) // Free mode's manual floor end (2026-11-05)
            || action.Label.StartsWith("Done Buying", StringComparison.Ordinal)
            || (action.Label.StartsWith("Draw ", StringComparison.Ordinal)
                && action.Label.EndsWith(" Ability Cards", StringComparison.Ordinal)) // designer feedback 08
            || action.Label.StartsWith("Ability Draw (", StringComparison.Ordinal) // feedback 08: reopens this draw
            || action.Label.StartsWith("Confirm Payment", StringComparison.OrdinalIgnoreCase)
            || action.Label.StartsWith("Cancel Payment", StringComparison.OrdinalIgnoreCase)
            || (action.Label.StartsWith("Take ", StringComparison.OrdinalIgnoreCase)
                && !action.Label.StartsWith("Take Key", StringComparison.OrdinalIgnoreCase));

        // QA F1/F14 (2026-12-22): "End Game…" and "End Floor…" open a question; they are never the Enter button (in the
        // Buy Phase, after Done Buying, End Game… had become it).
        private bool IsPrimary(PopupActionOption action) =>
            !string.IsNullOrEmpty(primaryActionPrefix)
            && action.Label.StartsWith(primaryActionPrefix, StringComparison.OrdinalIgnoreCase)
            && !action.Label.EndsWith("…", StringComparison.Ordinal);

        private void PressPrimary()
        {
            if (hasPrimary && primaryAction.Enabled) primaryAction.Selected.Invoke();
        }

        private void PressSecondary(int index)
        {
            if (index < 0 || index >= secondaryActions.Count) return;
            PopupActionOption action = secondaryActions[index];
            if (action.Enabled) action.Selected.Invoke();
        }

        // ---------- players ----------

        private void ShowPips(IReadOnlyList<TrapFloorHudPlayer> players)
        {
            for (int i = 0; i < pips.Length; i++)
            {
                Image pip = pips[i];
                if (pip == null) continue;
                bool shown = players != null && i < players.Count;
                if (pip.gameObject.activeSelf != shown) pip.gameObject.SetActive(shown);
                if (!shown) continue;
                if (!pipScales.TryGetValue(pip, out Vector3 normal))
                {
                    normal = pip.rectTransform.localScale;
                    pipScales[pip] = normal;
                }

                TrapFloorHudPlayer player = players[i];
                Color colour = player.Color;
                pip.color = useReviewHud || player.Active ? colour : new Color(colour.r, colour.g, colour.b, 0.45f);
                pip.rectTransform.localScale = player.Active ? normal * activePipScale : normal;
                // Board 7B: the turn player's pip has a ring in its colour (a "Ring" behind it, when the prefab has one).
                Image ring = i < pipRings.Length ? pipRings[i] : null;
                if (ring != null)
                {
                    if (ring.gameObject.activeSelf != player.Active) ring.gameObject.SetActive(player.Active);
                    ring.color = colour;
                }
            }
        }

        private void ShowPlayer(TrapFloorPlayerCardModel card, Color? colour)
        {
            bool shown = !useReviewHud && card != null;
            if (playerChip.activeSelf != shown) playerChip.SetActive(shown);
            if (!shown) return;
            // SMOOTH-1 (owner, 2026-10-31): a new turn player's chip swells once, so the change of turn is seen.
            if (!string.Equals(card.Title, lastPlayerTitle, StringComparison.Ordinal))
            {
                if (lastPlayerTitle != null) playerPulseAt = Time.unscaledTime;
                lastPlayerTitle = card.Title;
            }

            playerDot.color = colour ?? Color.white;
            if (playerEdge != null) playerEdge.color = colour ?? Color.white;
            if (playerStatusTag != null)
            {
                // Board 7B: NAME · Keys 1/3, and the state as its own yellow tag.
                string line = $"<b>{card.Title}</b>";
                if (!string.IsNullOrEmpty(card.Keys))
                {
                    line += $"  <color=#9BA4A7>· Keys</color>  <b>{card.Keys.Replace(" / ", "/")}</b>";
                }

                playerText.text = line;
                bool status = !string.IsNullOrEmpty(card.Status);
                if (playerStatusTag.activeSelf != status) playerStatusTag.SetActive(status);
                if (status && playerStatusText != null) playerStatusText.text = card.Status.ToUpperInvariant();
                return;
            }

            string text = card.Title;
            if (!string.IsNullOrEmpty(card.Avatar)) text += $"  ·  {card.Avatar}";
            if (!string.IsNullOrEmpty(card.Keys)) text += $"  ·  Keys {card.Keys}";
            if (!string.IsNullOrEmpty(card.Status))
            {
                text += $"  ·  <b><color=#{ColorUtility.ToHtmlStringRGB(orange)}>{card.Status.ToUpperInvariant()}</color></b>";
            }

            playerText.text = text;
        }

        /// <summary>
        /// Boards 7B and 14v2: news ("Blue found a Key.") as a small pill at the top centre that fades after a few
        /// seconds; the full log keeps it.
        /// </summary>
        public void ShowNews(string text, Color dot)
        {
            if (newsGroup == null || newsLabel == null || string.IsNullOrEmpty(text)) return;
            newsLabel.text = text;
            if (newsDot != null) newsDot.color = dot;
            newsShownAt = Time.unscaledTime;
            newsGroup.gameObject.SetActive(true);
            newsGroup.alpha = 1f;
            newsGroup.transform.localScale = new Vector3(1f + NewsPopScale, 1f + NewsPopScale, 1f);
        }

        // N1 (owner's test, 2026-11-02: "notifications are not that good: you have to tell them there's a notification
        // up there"): news pops in big, settles, and nudges once more a moment later, so the eye goes to it.
        private const float NewsPopScale = 0.3f;
        private const float NewsPopSeconds = 0.4f;
        private const float NewsNudgeAt = 1.1f;
        private const float NewsNudgeSeconds = 0.35f;
        private const float NewsNudgeScale = 0.1f;

        private void PopNews()
        {
            if (newsGroup == null || !newsGroup.gameObject.activeSelf) return;
            float age = Time.unscaledTime - newsShownAt;
            float scale = 1f;
            if (age < NewsPopSeconds)
            {
                float t = age / NewsPopSeconds;
                scale = 1f + (NewsPopScale * (1f - t) * Mathf.Cos(t * Mathf.PI * 1.5f)); // big, a little under, settled
            }
            else if (age >= NewsNudgeAt && age < NewsNudgeAt + NewsNudgeSeconds)
            {
                scale = 1f + (NewsNudgeScale * Mathf.Sin(Mathf.PI * (age - NewsNudgeAt) / NewsNudgeSeconds));
            }

            if (!Mathf.Approximately(newsGroup.transform.localScale.x, scale))
            {
                newsGroup.transform.localScale = new Vector3(scale, scale, 1f);
            }
        }

        private void FadeNews()
        {
            if (newsGroup == null || !newsGroup.gameObject.activeSelf) return;
            float age = Time.unscaledTime - newsShownAt;
            if (age < newsSeconds) return;
            float alpha = 1f - ((age - newsSeconds) / newsFadeSeconds);
            if (alpha <= 0f)
            {
                newsGroup.gameObject.SetActive(false);
                return;
            }

            newsGroup.alpha = alpha;
        }

        // L opens the log while it is hidden (an open log handles L itself). LateUpdate, so the log shown here does
        // not also read the same key press in its own Update this frame.
        private const float PlayerPulseSeconds = 0.6f;
        private const float PlayerPulseScale = 0.14f;
        private string lastPlayerTitle;
        private float playerPulseAt = -1f;

        private void PulsePlayer()
        {
            if (playerPulseAt < 0f || playerChip == null) return;
            float t = (Time.unscaledTime - playerPulseAt) / PlayerPulseSeconds;
            float scale = t >= 1f ? 1f : 1f + (PlayerPulseScale * Mathf.Sin(Mathf.PI * t));
            playerChip.transform.localScale = new Vector3(scale, scale, 1f);
            if (t >= 1f) playerPulseAt = -1f;
        }

        private void LateUpdate()
        {
            FadeNews();
            PopNews(); // N1
            PulsePlayer();
            PulseLogUnread(); // CHAT-CUE
            Keyboard keyboard = Keyboard.current;
            if (actions == null || keyboard == null) return;
            bool l = keyboard.lKey.wasPressedThisFrame;
            bool b = keyboard.bKey.wasPressedThisFrame;
            bool enter = keyboard.enterKey.wasPressedThisFrame || keyboard.numpadEnterKey.wasPressedThisFrame;
            if (!l && !b && !enter) return;
            if (keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed) return;
            if (keyboard.leftAltKey.isPressed || keyboard.rightAltKey.isPressed) return; // QA: Alt+Enter (full screen) is not END TURN
            EventSystem current = EventSystem.current;
            GameObject selected = current != null ? current.currentSelectedGameObject : null;
            if (selected != null && selected.GetComponent<InputField>() != null) return;
            if (l && actions.ToggleLog != null && (actions.IsLogShown == null || !actions.IsLogShown())) actions.ToggleLog();
            // Board 7B: B opens the Toolbox, Enter is END TURN (not while a menu, panel or popup is open).
            if ((!b && !enter) || (actions.KeysBlocked != null && actions.KeysBlocked())) return;
            if (b && actions.OpenToolbox != null && toolboxButton.gameObject.activeInHierarchy) actions.OpenToolbox();
            if (enter && primaryButton.gameObject.activeInHierarchy && primaryButton.interactable) PressPrimary();
        }

        // ---------- helpers ----------

        // "ROUND 3" → "ROUND" and "3"; anything else stays whole in the word.
        private static void SplitRound(string round, out string word, out string number)
        {
            word = string.Empty;
            number = string.Empty;
            if (string.IsNullOrWhiteSpace(round)) return;
            string text = round.Trim();
            int colon = text.IndexOf(':');
            if (colon > 0)
            {
                word = text.Substring(0, colon).Trim().ToUpperInvariant();
                number = text.Substring(colon + 1).Trim();
                return;
            }

            int space = text.LastIndexOf(' ');
            if (space > 0 && int.TryParse(text.Substring(space + 1), out _))
            {
                word = text.Substring(0, space).ToUpperInvariant();
                number = text.Substring(space + 1);
                return;
            }

            word = text.ToUpperInvariant();
        }

        private void SetIconButton(Button button, Image icon, bool enabled)
        {
            if (button == null) return;
            button.interactable = enabled;
            if (icon != null)
            {
                Color c = icon.color;
                icon.color = new Color(c.r, c.g, c.b, enabled ? 1f : disabledAlpha);
            }
        }

        private static void Wire(Button button, Action action)
        {
            if (button == null) return;
            button.gameObject.SetActive(action != null);
            if (action != null) button.onClick.AddListener(() => action());
        }

        private void RemoveListeners()
        {
            if (playersToggle != null) playersToggle.onClick.RemoveListener(TogglePlayers);
            Button[] buttons =
            {
                logoButton, menuButton, settingsButton, undoButton, redoButton, rulebookButton, toolboxButton,
                logButton, helpButton, shopButton, hintGotIt, hintClose, primaryButton, handStyleButton, hintNext, railToggle,
            };
            for (int i = 0; i < buttons.Length; i++)
            {
                if (buttons[i] != null) buttons[i].onClick.RemoveAllListeners();
            }

            for (int i = 0; tools != null && i < tools.Length; i++)
            {
                if (tools[i]?.button != null) tools[i].button.onClick.RemoveAllListeners();
            }
        }
    }
}
