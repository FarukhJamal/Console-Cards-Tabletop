using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>What the Esc menu's rows do. A null action hides its row.</summary>
    public sealed class TablePauseActions
    {
        public Action Resume;
        public Action OpenRules;
        public Action OpenHowToPlay;
        public Action SaveAsGame;
        public Action OpenSettings;
        public Action NewTable;
        public Action ResetTable;
        public Action ClearTable;
        public Action MainMenu;
        public Action ExitGame;
        /// <summary>Designer feedback 09 (2026-12-26): the game's END GAME, off the action bar; null hides the row.</summary>
        public Action EndGame;
        public bool EndGameEnabled = true;
        public Action OpenSaves;
        /// <summary>Doc 58: one more row under SAVE TABLE AS A GAME (the table menu: save, load, zones and toys).</summary>
        public Action Extra;
        public string ExtraLabel;
        /// <summary>Settings › Ask before Reset: Reset and Clear need a second press.</summary>
        public bool AskBeforeReset = true;
    }

    /// <summary>
    /// MENU-1 (owner, 2026-10-30, design board 5 "In game · Esc menu"; doc 38): the Esc menu replaces the Table menu.
    /// A small card in the middle of the dimmed table: RESUME, RULES, HOW TO PLAY, SAVE TABLE AS A GAME, SETTINGS, the
    /// table rows (NEW TABLE, RESET, CLEAR) and MAIN MENU / EXIT GAME. Rows that undo work (Reset, Clear, Main menu, Exit)
    /// ask for a second press. Every size and colour is on the prefab (Final UI/Notices).
    /// </summary>
    public sealed class TablePauseMenuView : ReusableUiView
    {
        [SerializeField] private Text titleLabel;
        [SerializeField] private Text subtitleLabel;
        [SerializeField] private Button backdropButton;
        [SerializeField] private Button resumeButton;
        [SerializeField] private Button rulesButton;
        [SerializeField] private Button howToPlayButton;
        [SerializeField] private Button saveGameButton;
        [SerializeField] private Button settingsButton;
        [SerializeField] private GameObject tableSection;
        [SerializeField] private Button newTableButton;
        [SerializeField] private Button resetButton;
        [SerializeField] private Button clearButton;
        [SerializeField] private Button mainMenuButton;
        [SerializeField] private Button exitButton;
        [SerializeField] private Button extraButton;
        [SerializeField] private Button savesButton;
        [SerializeField] private GameObject menuCard;
        [SerializeField] private GameObject exitCard;
        [SerializeField] private Button cancelExitButton;
        [SerializeField] private Button confirmExitButton;
        [SerializeField] private TableProgressPanel progressPanel;
        [SerializeField] private Button loadButton;
        [SerializeField] private Button guidanceButton;
        [SerializeField] private Button optionsButton;
        [SerializeField] private GameObject guidanceCard;
        [SerializeField] private GameObject optionsCard;
        [SerializeField] private Button guidanceBack;
        [SerializeField] private Button optionsBack;
        [Tooltip("How long a row that undoes work waits for its second press.")]
        [SerializeField] private float confirmSeconds = 3f;
        [SerializeField] private string confirmWords = "PRESS AGAIN";

        private TablePauseActions actions;
        // Designer feedback 09: END GAME is a row of its own under the card's MAIN MENU / EXIT GAME row and note, made
        // from the MAIN MENU button the first time a game offers it; the card grows by that row.
        private Button endGameButton;
        private float cardBaseHeight = -1f;
        private Button armed;
        private bool confirmingExit;
        // Owner, 2026-12-23: MAIN MENU asks on the same card as EXIT GAME, with its own heading, question and button.
        private Action confirmAction;
        private Text exitHeading, exitQuestion, exitConfirmLabel;
        private string exitHeadingText, exitQuestionText, exitConfirmText;
        private GameObject openSubmenu;
        public bool HasProgressPanel => progressPanel != null;
        private string armedText;
        private float armedUntil;
        private int ignoreKeysUntilFrame;

        public bool IsComplete =>
            titleLabel != null && subtitleLabel != null && backdropButton != null && resumeButton != null
            && rulesButton != null && howToPlayButton != null && saveGameButton != null && settingsButton != null
            && tableSection != null && newTableButton != null && resetButton != null && clearButton != null
            && mainMenuButton != null && exitButton != null;

        public void ValidateReferences()
        {
            if (!IsComplete)
            {
                throw new InvalidOperationException("TablePauseMenuView requires its authored rows and labels.");
            }
        }

        public void Bind(string title, string subtitle, TablePauseActions pauseActions)
        {
            RequireAcquired();
            ValidateReferences();
            Unbind();
            actions = pauseActions ?? throw new ArgumentNullException(nameof(pauseActions));
            titleLabel.text = string.IsNullOrEmpty(title) ? "GAME MENU" : title;
            subtitleLabel.text = subtitle ?? string.Empty;
            subtitleLabel.gameObject.SetActive(!string.IsNullOrEmpty(subtitle));
            Wire(backdropButton, Back, false);
            Wire(resumeButton, actions.Resume, false);
            Wire(rulesButton, actions.OpenRules, false);
            Wire(howToPlayButton, actions.OpenHowToPlay, false);
            Wire(saveGameButton, actions.SaveAsGame, false);
            Wire(extraButton, actions.Extra, false);
            if (extraButton != null && !string.IsNullOrEmpty(actions.ExtraLabel))
                extraButton.GetComponentInChildren<Text>(true).text = actions.ExtraLabel;
            Wire(savesButton, actions.OpenSaves, false);
            Wire(loadButton, actions.OpenSaves, false);
            Wire(guidanceButton, actions.OpenRules != null || actions.OpenHowToPlay != null
                ? () => OpenSubmenu(guidanceCard) : null, false);
            Wire(optionsButton, actions.Extra != null || actions.SaveAsGame != null || actions.NewTable != null
                || actions.ResetTable != null || actions.ClearTable != null ? () => OpenSubmenu(optionsCard) : null, false);
            Wire(guidanceBack, CloseSubmenu, false);
            Wire(optionsBack, CloseSubmenu, false);
            if (exitCard != null)
            {
                Wire(cancelExitButton, CancelExit, false);
                Wire(confirmExitButton, ConfirmExit, false);
                CancelExit();
            }
            Wire(settingsButton, actions.OpenSettings, false);
            Wire(newTableButton, actions.NewTable, false);
            Wire(resetButton, actions.ResetTable, actions.AskBeforeReset);
            Wire(clearButton, actions.ClearTable, actions.AskBeforeReset);
            Wire(mainMenuButton, exitCard != null && actions.MainMenu != null ? OpenMainMenuCard : actions.MainMenu, exitCard == null);
            Wire(exitButton, exitCard != null && actions.ExitGame != null ? OpenExitCard : actions.ExitGame, exitCard == null);
            PlaceEndGame(actions.EndGame != null);
            Wire(endGameButton, actions.EndGame, false);
            if (endGameButton != null) endGameButton.interactable = actions.EndGameEnabled;
            tableSection.SetActive(actions.NewTable != null || actions.ResetTable != null || actions.ClearTable != null);
            backdropButton.gameObject.SetActive(true);
            ignoreKeysUntilFrame = Time.frameCount + 1; // the Esc that opened it does not close it
        }

        public override void Unbind()
        {
            Disarm();
            if (progressPanel != null) progressPanel.Close();
            if (openSubmenu != null) CloseSubmenu();
            if (exitCard != null) CancelExit();
            actions = null;
            Clear(backdropButton);
            Clear(resumeButton);
            Clear(rulesButton);
            Clear(howToPlayButton);
            Clear(saveGameButton);
            Clear(extraButton);
            Clear(savesButton);
            Clear(loadButton);
            Clear(guidanceButton);
            Clear(optionsButton);
            Clear(guidanceBack);
            Clear(optionsBack);
            Clear(cancelExitButton);
            Clear(confirmExitButton);
            Clear(settingsButton);
            Clear(newTableButton);
            Clear(resetButton);
            Clear(clearButton);
            Clear(mainMenuButton);
            Clear(exitButton);
            Clear(endGameButton);
        }

        public override void Hide()
        {
            Disarm();
            base.Hide();
        }

        private void Update()
        {
            if (armed != null && Time.unscaledTime > armedUntil) Disarm();
            if (actions == null || Keyboard.current == null || Time.frameCount <= ignoreKeysUntilFrame) return;
            // Esc resumes; while the menu is open R and H are its RULES and HOW TO PLAY (board 5's key chips).
            if (Keyboard.current.escapeKey.wasPressedThisFrame) Back();
            else if (confirmingExit || (progressPanel != null && progressPanel.IsOpen) || (openSubmenu != null && openSubmenu == optionsCard)) return;
            else if (Keyboard.current.rKey.wasPressedThisFrame && actions.OpenRules != null) actions.OpenRules();
            else if (Keyboard.current.hKey.wasPressedThisFrame && actions.OpenHowToPlay != null) actions.OpenHowToPlay();
        }

        public void ShowProgress(TableProgressModel model)
        {
            if (progressPanel == null) return;
            menuCard.SetActive(false);
            progressPanel.Open(model, CloseProgress);
        }

        private void CloseProgress()
        {
            progressPanel.Close();
            menuCard.SetActive(true);
        }

        private void Back()
        {
            if (confirmingExit) CancelExit();
            else if (progressPanel != null && progressPanel.IsOpen) CloseProgress();
            else if (openSubmenu != null) CloseSubmenu();
            else actions?.Resume?.Invoke();
        }

        private void OpenSubmenu(GameObject submenu)
        {
            Disarm();
            openSubmenu = submenu;
            menuCard.SetActive(false);
            submenu.SetActive(true);
        }

        private void CloseSubmenu()
        {
            Disarm();
            if (openSubmenu != null) openSubmenu.SetActive(false);
            openSubmenu = null;
            menuCard.SetActive(true);
        }

        private void OpenExitCard() => OpenExit(actions?.ExitGame, null, null, null);

        private void OpenMainMenuCard() => OpenExit(
            actions?.MainMenu,
            "MAIN MENU?",
            "Are you sure you want to go to the main menu?",
            "Main menu");

        // The card's own words (EXIT GAME?) unless a heading, question and button are given; event-time only.
        private void OpenExit(Action confirm, string heading, string question, string button)
        {
            Disarm();
            FindExitTexts();
            SetExitText(exitHeading, heading ?? exitHeadingText);
            SetExitText(exitQuestion, question ?? exitQuestionText);
            SetExitText(exitConfirmLabel, button ?? exitConfirmText);
            confirmAction = confirm;
            confirmingExit = true;
            menuCard.SetActive(false);
            exitCard.SetActive(true);
        }

        private void FindExitTexts()
        {
            if (exitConfirmLabel != null) return;
            if (confirmExitButton != null) exitConfirmLabel = confirmExitButton.GetComponentInChildren<Text>(true);
            exitConfirmText = exitConfirmLabel != null ? exitConfirmLabel.text : null;
            foreach (Text text in exitCard.GetComponentsInChildren<Text>(true))
            {
                if (text.GetComponentInParent<Button>(true) != null) continue;
                if (exitHeading == null && text.text == text.text.ToUpperInvariant() && text.text.EndsWith("?")) exitHeading = text;
                else if (exitQuestion == null && text.text.EndsWith("?")) exitQuestion = text;
            }

            exitHeadingText = exitHeading != null ? exitHeading.text : null;
            exitQuestionText = exitQuestion != null ? exitQuestion.text : null;
        }

        private static void SetExitText(Text label, string text)
        {
            if (label != null && text != null) label.text = text;
        }

        private void CancelExit()
        {
            confirmingExit = false;
            confirmAction = null;
            exitCard.SetActive(false);
            menuCard.SetActive(true);
        }

        private void ConfirmExit()
        {
            if (!confirmingExit) return;
            Action exit = confirmAction;
            Action close = actions?.Resume;
            CancelExit();
            close?.Invoke();
            exit?.Invoke();
        }

        private void Wire(Button button, Action action, bool askTwice)
        {
            if (button == null) return;
            button.onClick.RemoveAllListeners();
            if (button != backdropButton) button.gameObject.SetActive(action != null);
            if (action == null) return;
            if (askTwice) button.onClick.AddListener(() => PressTwice(button, action));
            else button.onClick.AddListener(() => action());
        }

        // The first press arms the row ("PRESS AGAIN"); a second press within confirmSeconds runs it.
        private void PressTwice(Button button, Action action)
        {
            if (armed == button)
            {
                Disarm();
                action();
                return;
            }

            Disarm();
            Text label = button.GetComponentInChildren<Text>(true);
            if (label == null)
            {
                action();
                return;
            }

            armed = button;
            armedText = label.text;
            armedUntil = Time.unscaledTime + confirmSeconds;
            label.text = confirmWords;
        }

        private void Disarm()
        {
            if (armed == null) return;
            Text label = armed.GetComponentInChildren<Text>(true);
            if (label != null) label.text = armedText;
            armed = null;
            armedText = null;
        }

        private void PlaceEndGame(bool shown)
        {
            RectTransform card = menuCard != null ? menuCard.transform as RectTransform : null;
            if (card == null || mainMenuButton == null) return;
            if (cardBaseHeight < 0f) cardBaseHeight = card.sizeDelta.y;
            if (endGameButton == null)
            {
                if (!shown) return;
                RectTransform below = card.Find("Note") as RectTransform;
                RectTransform row = mainMenuButton.transform.parent as RectTransform;
                if (below == null) below = row;
                endGameButton = Instantiate(mainMenuButton, card, false);
                endGameButton.name = "EndGame";
                endGameButton.onClick.RemoveAllListeners();
                RectTransform rect = (RectTransform)endGameButton.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
                rect.pivot = new Vector2(0f, 1f);
                float width = row != null ? row.sizeDelta.x : rect.sizeDelta.x;
                rect.sizeDelta = new Vector2(width, rect.sizeDelta.y);
                rect.anchoredPosition = new Vector2(below.anchoredPosition.x, below.anchoredPosition.y - below.sizeDelta.y - EndGameGap);
                Text label = endGameButton.GetComponentInChildren<Text>(true);
                if (label != null)
                {
                    label.text = "End game";
                    RectTransform labelRect = label.rectTransform;
                    labelRect.sizeDelta = new Vector2(width, labelRect.sizeDelta.y);
                }
            }

            endGameButton.gameObject.SetActive(shown);
            float grow = shown ? ((RectTransform)endGameButton.transform).sizeDelta.y + EndGameGap : 0f;
            card.sizeDelta = new Vector2(card.sizeDelta.x, cardBaseHeight + grow);
        }

        private const float EndGameGap = 18f;

        private static void Clear(Button button)
        {
            if (button != null) button.onClick.RemoveAllListeners();
        }
    }
}
