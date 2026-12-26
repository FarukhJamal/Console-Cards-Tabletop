using System;
using ConsoleCards.Presentation.UI.Toolbox;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>The in-game Settings values and what each switch does. A null action hides its row.</summary>
    public sealed class TableSettingsModel
    {
        public bool HintsOn;
        public Action<bool> SetHints;
        public bool TipsOn;
        public Action<bool> SetTips;
        public bool FeedbackOn;
        public Action<bool> SetFeedback;
        public string SeatText = string.Empty;
        public Action NextSeat;
        public bool HotSeatOn;
        public Action<bool> SetHotSeat;
        public bool HandsOnTableOn;
        public Action<bool> SetHandsOnTable;
        public bool HandShown;
        public Action<bool> SetHandShown;
        /// <summary>BACK: to the Esc menu when opened from it; null closes Settings.</summary>
        public Action Back;
        public Action Close;

        // Board 6 (optional rows; a null action hides its row).
        public bool RulesCardOn;
        public Action<bool> SetRulesCard;
        public bool AskBeforeReset = true;
        public Action<bool> SetAskBeforeReset;
        /// <summary>Tips while placing: 0 first games, 1 always, 2 off.</summary>
        public int TipsMode;
        public Action<int> SetTipsMode;
        public string QualityText = string.Empty;
        public Action<int> CycleQuality;
        public bool ColourBlindOn;
        public Action<bool> SetColourBlind;
        public bool RoomSoundOn;
        public Action<bool> SetRoomSound;
        public bool HandFanOn;
        public Action<bool> SetHandFan;
        public string ProfileText = string.Empty;
    }

    /// <summary>
    /// MENU-1 (owner, 2026-10-30, design board 6 "Settings"): the in-game Settings panel in the middle of the dimmed
    /// table, with tabs GAME (Hints, Tips, Full feedback), TABLE (Seat, Hot-seat, Hands on table, Show hand) and
    /// CONTROLS (the keys). Changes apply at once. Light, colours, quality and sound stay on the main menu's SETTINGS.
    /// </summary>
    public sealed partial class TableSettingsView : ReusableUiView
    {
        [SerializeField] private Button backdropButton;
        [SerializeField] private Button backButton;
        [SerializeField] private Button closeButton;
        [SerializeField] private GameObject legacyTopBar;
        [SerializeField] private GameObject legacyBackNote;
        [SerializeField] private Button[] tabButtons = Array.Empty<Button>();
        [SerializeField] private Image[] tabFills = Array.Empty<Image>();
        [SerializeField] private Text[] tabLabels = Array.Empty<Text>();
        [SerializeField] private GameObject[] pages = Array.Empty<GameObject>();
        [SerializeField] private Color tabOn = new Color(0.949f, 0.463f, 0.180f, 1f);
        [SerializeField] private Color tabOff = new Color(0.133f, 0.145f, 0.153f, 1f);
        [SerializeField] private Color tabOnWords = new Color(0.102f, 0.071f, 0.024f, 1f);
        [SerializeField] private Color tabOffWords = new Color(0.788f, 0.816f, 0.824f, 1f);

        [Header("GAME")]
        [SerializeField] private ToolboxSwitch hintsSwitch = new ToolboxSwitch();
        [SerializeField] private ToolboxSwitch tipsSwitch = new ToolboxSwitch();
        [SerializeField] private ToolboxSwitch feedbackSwitch = new ToolboxSwitch();

        [Header("TABLE")]
        [SerializeField] private GameObject seatRow;
        [SerializeField] private Button seatButton;
        [SerializeField] private Text seatLabel;
        [SerializeField] private ToolboxSwitch hotSeatSwitch = new ToolboxSwitch();
        [SerializeField] private ToolboxSwitch handsOnTableSwitch = new ToolboxSwitch();
        [SerializeField] private ToolboxSwitch handShownSwitch = new ToolboxSwitch();
        [SerializeField] private GameObject tableEmptyNote;

        [Header("Responsive layout")]
        [SerializeField] private RectTransform legacyBoard;
        [SerializeField] private Image responsiveBackdrop;
        [SerializeField] private Color frontEndShade = new Color(.04f, .05f, .055f, .77f);
        [SerializeField] private GameObject gameplayFooter;

        private Color originalBackdropColor;
        private TableSettingsModel model;
        private int page;
        private int ignoreKeysUntilFrame;
        private FrontEndView frontEndHost;
        private Transform normalParent;

        internal bool TryUseFrontEndChrome(FrontEndView host, RectTransform mount)
        {
            if (legacyTopBar == null || legacyBackNote == null) return false;
            frontEndHost = host;
            normalParent = transform.parent;
            transform.SetParent(mount, false);
            if (responsiveBackdrop != null)
            {
                originalBackdropColor = responsiveBackdrop.color;
                responsiveBackdrop.color = frontEndShade;
            }
            legacyTopBar.SetActive(false);
            legacyBackNote.SetActive(false);
            backButton.gameObject.SetActive(false);
            return true;
        }

        protected override void OnRelease()
        {
            if (frontEndHost == null) return;
            frontEndHost.UnmountSettings(this);
            frontEndHost = null;
            transform.SetParent(normalParent, false);
            normalParent = null;
            if (responsiveBackdrop != null) responsiveBackdrop.color = originalBackdropColor;
            legacyTopBar.SetActive(responsiveBackdrop == null);
            legacyBackNote.SetActive(responsiveBackdrop == null);
            backButton.gameObject.SetActive(true);
        }

        public bool IsComplete =>
            backdropButton != null && backButton != null && closeButton != null && tabButtons.Length > 0
            && tabButtons.Length == pages.Length && tabFills.Length == tabButtons.Length
            && tabLabels.Length == tabButtons.Length && hintsSwitch.IsComplete && tipsSwitch.IsComplete
            && feedbackSwitch.IsComplete && seatRow != null && seatButton != null && seatLabel != null
            && hotSeatSwitch.IsComplete && handsOnTableSwitch.IsComplete && handShownSwitch.IsComplete
            && tableEmptyNote != null;

        public void ValidateReferences()
        {
            if (!IsComplete) throw new InvalidOperationException("TableSettingsView requires its authored tabs and rows.");
            if (responsiveBackdrop != null &&
                (gameplayFooter == null || tipsPicker == null || tipsChoices == null || tipsValue == null ||
                 assistRow == null || assistHint == null || assistButtons.Length != 3 ||
                 assistFills.Length != 3 || assistLabels.Length != 3 ||
                 screenRow == null || screenPrevious == null || screenNext == null || screenValue == null))
                throw new InvalidOperationException("The responsive Settings layout is missing its authored controls.");
        }

        // MENU-1 (owner, 2026-11-02: "check every panel"): the page is drawn for 1920 x 1080; on a shorter or narrower
        // screen its top bar ran off the top, so the whole page shrinks to fit (never grows).
        private void FitBoard()
        {
            if (responsiveBackdrop != null || !(transform is RectTransform area)) return;
            RectTransform board = legacyBoard;
            if (board == null) board = transform.Find("Board") as RectTransform;
            if (board == null) return;
            Vector2 size = board.sizeDelta;
            if (size.x <= 0f || size.y <= 0f) return;
            float scale = Mathf.Min(1f, Mathf.Min(area.rect.width / size.x, area.rect.height / size.y));
            board.localScale = new Vector3(scale, scale, 1f);
        }

        /// <summary>Shows the values; keeps the open tab unless <paramref name="firstTab"/>.</summary>
        public void Bind(TableSettingsModel settings, bool firstTab)
        {
            RequireAcquired();
            ValidateReferences();
            model = settings ?? throw new ArgumentNullException(nameof(settings));
            FitBoard();
            Clear(backdropButton);
            Clear(backButton);
            Clear(closeButton);
            backdropButton.onClick.AddListener(PressClose);
            closeButton.onClick.AddListener(PressClose);
            backButton.onClick.AddListener(PressBack);
            for (int i = 0; i < tabButtons.Length; i++)
            {
                int index = i;
                Clear(tabButtons[i]);
                tabButtons[i].onClick.AddListener(() => ShowPage(index));
            }

            BindSwitch(hintsSwitch, model.HintsOn, model.SetHints, FlipHints);
            BindSwitch(tipsSwitch, model.TipsOn, model.SetTips, FlipTips);
            BindSwitch(feedbackSwitch, model.FeedbackOn, model.SetFeedback, FlipFeedback);
            BindSwitch(hotSeatSwitch, model.HotSeatOn, model.SetHotSeat, FlipHotSeat);
            BindSwitch(handsOnTableSwitch, model.HandsOnTableOn, model.SetHandsOnTable, FlipHandsOnTable);
            BindSwitch(handShownSwitch, model.HandShown, model.SetHandShown, FlipHandShown);
            Clear(seatButton);
            seatRow.SetActive(model.NextSeat != null);
            seatLabel.text = model.SeatText ?? string.Empty;
            if (model.NextSeat != null) seatButton.onClick.AddListener(() => model?.NextSeat?.Invoke());
            tableEmptyNote.SetActive(model.NextSeat == null && model.SetHotSeat == null && model.SetHandsOnTable == null
                && model.SetHandShown == null);
            BindBoard(model);
            ShowPage(firstTab ? 0 : Mathf.Clamp(page, 0, pages.Length - 1));
            if (firstTab) ignoreKeysUntilFrame = Time.frameCount + 1;
        }

        public override void Unbind()
        {
            model = null;
            Clear(backdropButton);
            Clear(backButton);
            Clear(closeButton);
            for (int i = 0; i < tabButtons.Length; i++) Clear(tabButtons[i]);
            Clear(seatButton);
            if (hintsSwitch.IsComplete) Clear(hintsSwitch.Button);
            if (tipsSwitch.IsComplete) Clear(tipsSwitch.Button);
            if (feedbackSwitch.IsComplete) Clear(feedbackSwitch.Button);
            if (hotSeatSwitch.IsComplete) Clear(hotSeatSwitch.Button);
            if (handsOnTableSwitch.IsComplete) Clear(handsOnTableSwitch.Button);
            if (handShownSwitch.IsComplete) Clear(handShownSwitch.Button);
            UnbindBoard();
        }

        private void Update()
        {
            if (frontEndHost != null || model == null || Keyboard.current == null ||
                Time.frameCount <= ignoreKeysUntilFrame) return;
            if (Keyboard.current.escapeKey.wasPressedThisFrame) PressBack();
        }

        private void ShowPage(int index)
        {
            if (index != page && tipsChoices != null) tipsChoices.SetActive(false);
            if (gameplayFooter != null) gameplayFooter.SetActive(index == 0);
            page = index;
            for (int i = 0; i < pages.Length; i++)
            {
                bool on = i == index;
                if (pages[i] != null) pages[i].SetActive(on);
                if (tabFills[i] != null) tabFills[i].color = on ? tabOn : tabOff;
                if (tabLabels[i] != null) tabLabels[i].color = on ? tabOnWords : tabOffWords;
                if (i < tabMarks.Length && tabMarks[i] != null) tabMarks[i].SetActive(on);
            }
        }

        private static void BindSwitch(ToolboxSwitch row, bool on, Action<bool> set, UnityEngine.Events.UnityAction flip)
        {
            Clear(row.Button);
            FitSwitch(row);
            row.Row.SetActive(set != null);
            row.Show(on);
            if (set != null) row.Button.onClick.AddListener(flip);
        }

        // Designer feedback 05 (2026-12-26): the switches looked too large beside their labels. Track, knob and word are
        // drawn smaller together (one scale, so both positions stay as clear), the left edge stays where it was and the
        // switch is centred on its row's height. Done once per switch.
        private const float SwitchScale = 0.72f;

        private static void FitSwitch(ToolboxSwitch row)
        {
            RectTransform track = row.Button.transform as RectTransform;
            RectTransform line = row.Row.transform as RectTransform;
            if (track == null || line == null || Mathf.Approximately(track.localScale.x, SwitchScale)) return;
            Vector2 size = track.rect.size;
            Vector2 pivot = track.pivot;
            Vector2 at = track.anchoredPosition;
            float left = at.x - (pivot.x * size.x);
            float anchorY = Mathf.Lerp(track.anchorMin.y, track.anchorMax.y, 0.5f);
            float centre = (0.5f - anchorY) * line.rect.height; // the row's middle, measured from the switch's anchor
            track.localScale = new Vector3(SwitchScale, SwitchScale, 1f);
            track.anchoredPosition = new Vector2(
                left + (pivot.x * size.x * SwitchScale),
                centre - ((0.5f - pivot.y) * size.y * SwitchScale));
            // The press area stays the size the switch had: the drawn track is padded back out by what the scale took.
            if (row.Button.targetGraphic != null && row.Button.targetGraphic.transform == track)
            {
                float padX = size.x * ((1f / SwitchScale) - 1f) * 0.5f;
                float padY = size.y * ((1f / SwitchScale) - 1f) * 0.5f;
                row.Button.targetGraphic.raycastPadding = new Vector4(-padX, -padY, -padX, -padY);
            }
        }

        private void FlipHints() => Flip(hintsSwitch, ref model.HintsOn, model.SetHints);
        private void FlipTips() => Flip(tipsSwitch, ref model.TipsOn, model.SetTips);
        private void FlipFeedback() => Flip(feedbackSwitch, ref model.FeedbackOn, model.SetFeedback);
        private void FlipHotSeat() => Flip(hotSeatSwitch, ref model.HotSeatOn, model.SetHotSeat);
        private void FlipHandsOnTable() => Flip(handsOnTableSwitch, ref model.HandsOnTableOn, model.SetHandsOnTable);
        private void FlipHandShown() => Flip(handShownSwitch, ref model.HandShown, model.SetHandShown);

        private static void Flip(ToolboxSwitch row, ref bool on, Action<bool> set)
        {
            if (set == null) return;
            on = !on;
            row.Show(on);
            set(on);
        }

        private void PressBack()
        {
            if (model == null) return;
            Action back = model.Back ?? model.Close;
            back?.Invoke();
        }

        internal void RequestBack() => PressBack();

        private void PressClose()
        {
            model?.Close?.Invoke();
        }

        private static void Clear(Button button)
        {
            if (button != null) button.onClick.RemoveAllListeners();
        }
    }
}
