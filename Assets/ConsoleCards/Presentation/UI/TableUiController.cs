using System;
using System.Collections.Generic;
using ConsoleCards.Presentation.UI.Toolbox;
using UnityEngine;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>
    /// Prototype feature facade. It binds Platform and current Game-specific Views without adding
    /// feature knowledge to the generic root or UI service.
    /// </summary>
    public sealed partial class TableUiController : MonoBehaviour
    {
        [SerializeField] private TableUiRoot root;
        [SerializeField] private GameObject screenLayer;
        [SerializeField] private GameObject hudLayer;
        [SerializeField] private GameObject popupLayer;
        [SerializeField] private GameObject modalLayer;
        [SerializeField] private GameTemplatesPanelView gameTemplatesPanelView;
        [SerializeField] private StatusMessageView statusMessageView;

        private IRuntimeUiService uiService;
        private ComponentToolboxView componentToolboxView;
        private SessionBarView sessionBarView;
        private RulesCardView rulesCardView;
        private bool rulesCardShown;
        private TabletopPopupView tabletopPopupView;
        private QuantityPopupView quantityPopupView;
        private CardInspectView cardInspectPopupView;
        private ActionAbilityPurchasePopupView actionAbilityPurchasePopupView;
        private FocusedCardSelectionView focusedCardSelectionView;
        private TrapFloorHudView trapFloorHudView;
        private InteractionGuideView interactionGuideView;
        private FeedbackBannerView feedbackBannerView;
        private FeedbackMessageStackView feedbackMessageStackView;
        private bool feedbackUnavailable;
        private HotSeatHandoverView hotSeatHandoverView;
        private bool hotSeatHandoverUnavailable;
        private bool playSettingsWarned;
        private bool viewSettingsWarned;
        private ActivityLogView activityLogView;
        private CanvasGroup tableAuthoringActivityVisibility;
        private bool hideTableAuthoringActivity;
        private Action<string> chatSend; // CHAT-1
        private bool chatUnreadFromOthers; // CHAT-CUE (owner, 2026-11-26): a message arrived while the Log was closed
        private string chatText = string.Empty;
        private bool activityLogUnavailable;
        private ContentArtPanelView contentArtPanelView;
        private RuleProposalPanelView ruleProposalPanelView;
        private ProfilePanelView profilePanelView;
        private PersonaPanelView personaPanelView;
        private TablePanelView tablePanelView;
        private CardEditorPanelView cardEditorPanelView;
        private bool cardEditorEntryWarned;
        private DeckEditorPanelView deckEditorPanelView;
        private GameSelectPanelView gameSelectPanelView;
        private FrontEndView frontEndView; // UI-2: the front end shows the New table… choices as the user journey
        private bool frontEndMissing;
        private GameSavePanelView gameSavePanelView;
        private RulesSheetPanelView rulesSheetPanelView; // RULES-SHEET (R2)
        private bool saveGameEntryWarned;
        private bool deckEditorEntryWarned;
        private bool profileEntryWarned;
        private bool tableShapeEntryWarned;
        private bool tableEdgeEntryWarned;
        private bool tableToolsEntryWarned;
        private bool arrangeTableEntryWarned;
        private HintStripView hintStripView;
        private bool hintStripWarned;
        private ToolBarView toolBarView;
        private bool toolBarWarned;
        private TableOverlayView tableOverlayView;
        private bool tableOverlayWarned;
        private bool hintsVisible = true;
        private bool tipsSettingWarned;
        private bool cardArtWarned;
        private bool shopEntryWarned;
        // POP-2 (owner approved Popups v2, 2026-10-29): notices on the table instead of centre popups.
        private TableChoiceChipView choiceChipView;
        private TableWarningView tableWarningView;
        private TableMilestoneView tableMilestoneView;
        private bool choiceChipMissing;
        private bool tableWarningMissing;
        private bool tableMilestoneMissing;
        private UnityEngine.Camera anchorCamera;
        private TableAnchorResolver anchorResolver;
        private Action warningUndo;
        // HUD-B (owner, 2026-10-29: colour B, the table first): the new HUD and the rulebook.
        private TableHudView tableHudView;
        private TableRulebookView rulebookView;
        private bool tableHudMissing;
        private bool rulebookMissing;
        private RulesCardModel rulebookRules;
        private Action<TableToolKind> hudChooseTool;
        private Action hudShop;
        private Action hudHandStyle;
        // Bottom right, the HUD's turn actions; the tool bar's Draw panel and selection buttons move left of them.
        private static readonly Vector2 ToolPanelShift = new Vector2(-300f, 0f);

        public IRuntimeUiService UiService
        {
            get
            {
                EnsureService();
                return uiService;
            }
        }

        public void ValidateReferences()
        {
            if (root == null
                || screenLayer == null
                || hudLayer == null
                || popupLayer == null
                || modalLayer == null
                || gameTemplatesPanelView == null
                || statusMessageView == null)
            {
                throw new InvalidOperationException(
                    "TableUiController requires its authored root, layers, and persistent View references.");
            }

            root.ValidateReferences();
            EnsureService();
            gameTemplatesPanelView.Initialize(uiService);
            gameTemplatesPanelView.ValidateReferences();
            statusMessageView.ValidateReferences();
        }

        public void ShowGameTemplatesPanel(
            Action clearTable,
            IReadOnlyList<GameTemplateOption> templateOptions,
            string errorMessage)
        {
            ValidateReferences();
            CloseTabletopPopup();
            if (!gameTemplatesPanelView.IsAcquired)
            {
                gameTemplatesPanelView.Acquire();
            }

            gameTemplatesPanelView.Bind(clearTable, templateOptions, errorMessage);
            gameTemplatesPanelView.Show();
            screenLayer.SetActive(true);
            root.ClearSelectedUiObject();
        }

        public void HideGameTemplatesPanel()
        {
            // Unity-aware null checks: on leaving Play mode these may already be destroyed (?. does not see that).
            if (gameTemplatesPanelView != null) gameTemplatesPanelView.Release();
            if (screenLayer != null) screenLayer.SetActive(false);
            if (root != null) root.ClearSelectedUiObject();
        }

        /// <summary>
        /// Shows the table's HUD: the session bar (UI-1: game chip, Undo, Redo, Table menu), the Toolbox and the
        /// interaction guide. <paramref name="isGameSession"/> picks the game chip with its mode line.
        /// </summary>
        public void ShowActiveSession(
            string sessionTitle,
            string sessionSubtitle,
            bool isGameSession,
            Action undo,
            Action redo,
            Action openGameTemplates,
            Action resetSession,
            Action clearTable,
            string statusMessage,
            ComponentToolboxBindings componentToolboxBindings)
        {
            ValidateReferences();
            RememberTableRows(sessionTitle, sessionSubtitle, openGameTemplates, resetSession, clearTable); // MENU-1
            EnsureComponentToolboxView();
            EnsureSessionBarView();
            EnsureInteractionGuideView();
            HideGameTemplatesPanel();
            if (keepPanelsOnce)
            {
                // MP-2: the table changed under an open front end or editor (online play): only the table's popups go.
                keepPanelsOnce = false;
                ReleaseView(tabletopPopupView);
                if (popupLayer != null) popupLayer.SetActive(false);
            }
            else
            {
                CloseTabletopPopup();
            }

            hudLayer.SetActive(true);
            sessionBarView.Bind(
                sessionTitle,
                sessionSubtitle,
                isGameSession,
                undo,
                redo,
                openGameTemplates,
                resetSession,
                clearTable,
                BeforeTableMenuOpens);
            sessionBarView.Show();
            componentToolboxView.Bind(componentToolboxBindings, BeforeToolboxOpens);
            componentToolboxView.SetTableTools(kind => hudChooseTool?.Invoke(kind)); // board 8: TABLE TOOLS
            componentToolboxView.SetPanelOpenListener(HandleToolboxPanelOpenChanged);
            componentToolboxView.Show();
            interactionGuideView.Bind();
            interactionGuideView.Show();
            interactionGuideView.SetStripVisible(hintsVisible && !IsVisible(toolBarView)); // the Controls bar has the keys
            HideTrapFloorStatus();
            statusMessageView.SetMessage(statusMessage);
            ShowTableHud(sessionTitle, undo, redo); // HUD-B, when its prefab is there
            root.ClearSelectedUiObject();
        }

        /// <summary>
        /// Binds the Table menu's view settings and applies them (doc 23, R1): the rules card for this table
        /// (null when it has no rules), whether it is shown, and whether Hints are on. Call after ShowActiveSession.
        /// </summary>
        public void ShowTableSettings(
            RulesCardModel rules,
            bool rulesCardOn,
            Action<bool> setRulesCard,
            bool hintsOn,
            Action<bool> setHints)
        {
            RememberHints(hintsOn, setHints); // MENU-1
            RememberRulesCard(setRulesCard != null, rulesCardOn, setRulesCard); // board 6; "Rulebook on the table" is kept for every table
            EnsureSessionBarView();
            sessionBarView.BindTableSettings(rules != null, rulesCardOn, setRulesCard, hintsOn, setHints, OpenHelp);
            ShowRulesCard(rules, rulesCardOn);
            SetHintsVisible(hintsOn);
        }

        /// <summary>
        /// Binds the Table menu's play rows (doc 18 §15.11): the Seat this screen plays and the Hot-seat switch.
        /// Pass available false for tables without seats. Warns once when the SessionBar prefab lacks the rows.
        /// </summary>
        public void ShowPlaySettings(
            bool available,
            string seatText,
            Action nextSeat,
            bool hotSeatOn,
            Action<bool> setHotSeat)
        {
            RememberPlay(available, seatText, nextSeat, hotSeatOn, setHotSeat); // MENU-1
            EnsureSessionBarView();
            if (!sessionBarView.BindPlaySettings(available, seatText, nextSeat, hotSeatOn, setHotSeat)
                && available
                && !playSettingsWarned)
            {
                playSettingsWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Seat or Hot-seat rows: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Binds the Table menu's view rows (doc 25, F3): Hands on table and Full feedback.</summary>
        /// <summary>Binds the Table menu's Tips switch (doc 23 §10); warns once when the prefab lacks the row.</summary>
        public void ShowTipsSetting(bool tipsOn, Action<bool> setTips)
        {
            RememberTips(tipsOn, setTips); // MENU-1
            EnsureSessionBarView();
            if (!sessionBarView.BindTips(tipsOn, setTips) && !tipsSettingWarned)
            {
                tipsSettingWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Tips switch: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>V1/V5/V6/V7: binds the SETTINGS rows Light, Colours, Quality and Room sound.</summary>
        public void ShowLookSettings(
            string light, Action nextLight,
            string colours, Action nextColours,
            string quality, Action nextQuality,
            string roomSound, Action nextRoomSound)
        {
            // Owner, 2026-10-29: these settings are on the main menu's SETTINGS; a SessionBar with the rows hides them
            // (null actions), one without them needs nothing.
            EnsureSessionBarView();
            sessionBarView.BindLookSettings(light, nextLight, colours, nextColours, quality, nextQuality, roomSound, nextRoomSound);
        }

        /// <summary>Settings › Hand (owner, 2026-10-30): show or hide the hand tray; warns once without the row.</summary>
        public void ShowHandTraySetting(bool available, bool shown, Action<bool> setShown)
        {
            RememberHandTray(available, shown, setShown); // MENU-1
            EnsureSessionBarView();
            if (!sessionBarView.BindHandTray(available, shown, setShown) && available && !handTraySettingWarned)
            {
                handTraySettingWarned = true;
                Debug.LogWarning(
                    "Settings has no Hand switch: run Console Cards > UI > Create Missing Table HUD (HUD-B).");
            }
        }

        private bool handTraySettingWarned;

        public void ShowViewSettings(
            bool handsOnTableAvailable,
            bool handsOnTable,
            Action<bool> setHandsOnTable,
            bool fullFeedback,
            Action<bool> setFullFeedback)
        {
            RememberView(handsOnTableAvailable, handsOnTable, setHandsOnTable, fullFeedback, setFullFeedback); // MENU-1
            EnsureSessionBarView();
            if (!sessionBarView.BindViewSettings(handsOnTableAvailable, handsOnTable, setHandsOnTable, fullFeedback, setFullFeedback)
                && !viewSettingsWarned)
            {
                viewSettingsWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Hands on table or Feedback rows: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Binds the Table menu's "Card art…" row (doc 24, A3/A4); null hides it.</summary>
        public void ShowCardArtEntry(Action openCardArt)
        {
            EnsureSessionBarView();
            openCardArt = null; // owner, 2026-10-26: the editors are on the front end's CREATE, not the Table menu
            if (!sessionBarView.BindCardArt(openCardArt) && openCardArt != null && !cardArtWarned)
            {
                cardArtWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Card art row: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Binds the Table menu's "Card editor…" row (L2-2); null hides it.</summary>
        public void ShowCardEditorEntry(Action openCardEditor)
        {
            EnsureSessionBarView();
            openCardEditor = null; // owner, 2026-10-26: CREATE on the front end only
            if (!sessionBarView.BindCardEditor(openCardEditor) && openCardEditor != null && !cardEditorEntryWarned)
            {
                cardEditorEntryWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Card editor row: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Shows or refreshes the card editor (L2-2). False when its prefab is missing.</summary>
        public bool ShowCardEditor(CardEditorModel model, CardEditorActions actions)
        {
            try
            {
                EnsureService();
                if (cardEditorPanelView == null || !cardEditorPanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    cardEditorPanelView = uiService.AcquireCached<CardEditorPanelView>(UiPrefabIds.CardEditorPanel);
                    cardEditorPanelView.Initialize(uiService);
                }

                modalLayer.SetActive(true);
                cardEditorPanelView.Bind(model, actions);
                cardEditorPanelView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The card editor is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public bool IsCardEditorOpen => IsVisible(cardEditorPanelView);

        public void CloseCardEditor()
        {
            ReleaseView(cardEditorPanelView);
            SetModalLayerOffUnlessHandover();
        }

        /// <summary>Shows or refreshes the game selection menu (L2-4). False when its prefab is missing.</summary>
        public bool ShowGameSelect(GameSelectModel model, GameSelectActions actions)
        {
            if (!frontEndMissing && ShowFrontEnd(model, actions)) return true;
            try
            {
                EnsureService();
                if (gameSelectPanelView == null || !gameSelectPanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    HideGameTemplatesPanel();
                    gameSelectPanelView = uiService.AcquireCached<GameSelectPanelView>(UiPrefabIds.GameSelectPanel);
                    gameSelectPanelView.Initialize(uiService);
                }

                modalLayer.SetActive(true);
                gameSelectPanelView.Bind(model, actions);
                gameSelectPanelView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The game selection menu is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public bool IsGameSelectOpen => IsVisible(gameSelectPanelView) || IsVisible(frontEndView);

        // UI-2 (owner, 2026-10-24): the front end (main menu, profile, library, details, setup, players, review).
        // Owner, 2026-10-26: CREATE's editors (card art, card editor, deck editor) open over the front end's
        // background, not over the table: the front end stays, showing only its background, under the editor.
        private bool frontEndBackdrop;

        /// <summary>Keeps the front end open as a background only (true when it is open).</summary>
        public bool ShowFrontEndBackdrop(bool showAuthoringChrome = false, bool showBackground = true)
        {
            if (!IsVisible(frontEndView)) return false;
            frontEndBackdrop = true;
            frontEndView.ShowBackdropOnly(true, showAuthoringChrome, showBackground);
            frontEndView.transform.SetAsFirstSibling();
            return true;
        }

        /// <summary>True when the front end shows only its background and nothing has opened over it.</summary>
        public bool IsFrontEndBackdropAlone => frontEndBackdrop && IsVisible(frontEndView)
            && !IsVisible(contentArtPanelView) && !IsVisible(cardEditorPanelView) && !IsVisible(deckEditorPanelView)
            && !IsVisible(profilePanelView) && !IsVisible(personaPanelView) && !IsVisible(gameSavePanelView)
            && !IsVisible(rulesSheetPanelView) && !IsVisible(tablePanelView);

        public bool AuthoringOverlayOwnsEscape => frontEndView != null && frontEndView.AuthoringOverlayOwnsEscape;

        private bool ShowFrontEnd(GameSelectModel model, GameSelectActions actions)
        {
            frontEndBackdrop = false;
            try
            {
                EnsureService();
                if (frontEndView == null || !frontEndView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    HideGameTemplatesPanel();
                    frontEndView = uiService.AcquireCached<FrontEndView>(UiPrefabIds.FrontEnd);
                    frontEndView.ValidateReferences();
                }

                modalLayer.SetActive(true);
                frontEndView.Bind(model, actions, OpenGuideFromFrontEnd);
                frontEndView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                frontEndMissing = true;
                Debug.LogWarning("The front end is missing: run Console Cards > UI > Apply Kit Look (UI-1). " + exception.Message);
                return false;
            }
        }

        private void OpenGuideFromFrontEnd()
        {
            ReleaseView(frontEndView);
            SetModalLayerOffUnlessHandover();
            OpenHelp();
        }

        /// <summary>Binds the Table menu's "Save table as a game…" row (doc 29); null hides it.</summary>
        public void ShowSaveGameEntry(Action openSaveGame)
        {
            pauseSaveGame = openSaveGame; // MENU-1: SAVE TABLE AS A GAME in the Esc menu
            EnsureSessionBarView();
            if (!sessionBarView.BindSaveGame(openSaveGame) && openSaveGame != null && !saveGameEntryWarned)
            {
                saveGameEntryWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Save table as a game row: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Shows or refreshes the Save table as a game panel (doc 29). False when its prefab is missing.</summary>
        public bool ShowGameSave(GameSaveModel model, GameSaveActions actions)
        {
            try
            {
                EnsureService();
                if (gameSavePanelView == null || !gameSavePanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    gameSavePanelView = uiService.AcquireCached<GameSavePanelView>(UiPrefabIds.GameSavePanel);
                }

                modalLayer.SetActive(true);
                gameSavePanelView.Bind(model, actions);
                gameSavePanelView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The Save table as a game panel is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public void CloseGameSave()
        {
            ReleaseView(gameSavePanelView);
            SetModalLayerOffUnlessHandover();
        }

        /// <summary>RULES-SHEET (R2): shows or refreshes the Rules sheet panel. False when its prefab is missing.</summary>
        public bool ShowRulesSheet(RulesSheetModel model, RulesSheetActions actions)
        {
            try
            {
                EnsureService();
                if (rulesSheetPanelView == null || !rulesSheetPanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    rulesSheetPanelView = uiService.AcquireCached<RulesSheetPanelView>(UiPrefabIds.RulesSheetPanel);
                }

                modalLayer.SetActive(true);
                rulesSheetPanelView.Bind(model, actions);
                rulesSheetPanelView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The Rules sheet panel is missing: run Console Cards > UI > Create Missing Table HUD (HUD-B). " + exception.Message);
                return false;
            }
        }

        public void CloseRulesSheet()
        {
            ReleaseView(rulesSheetPanelView);
            SetModalLayerOffUnlessHandover();
        }

        public void CloseGameSelect()
        {
            frontEndBackdrop = false;
            ReleaseView(frontEndView);
            ReleaseView(gameSelectPanelView);
            SetModalLayerOffUnlessHandover();
        }

        /// <summary>Binds the Table menu's "Deck editor…" row (L2-3); null hides it.</summary>
        public void ShowDeckEditorEntry(Action openDeckEditor)
        {
            EnsureSessionBarView();
            openDeckEditor = null; // owner, 2026-10-26: CREATE on the front end only
            if (!sessionBarView.BindDeckEditor(openDeckEditor) && openDeckEditor != null && !deckEditorEntryWarned)
            {
                deckEditorEntryWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Deck editor row: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Shows or refreshes the deck editor (L2-3). False when its prefab is missing.</summary>
        public bool ShowDeckEditor(DeckEditorModel model, DeckEditorActions actions)
        {
            try
            {
                EnsureService();
                if (deckEditorPanelView == null || !deckEditorPanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    deckEditorPanelView = uiService.AcquireCached<DeckEditorPanelView>(UiPrefabIds.DeckEditorPanel);
                    deckEditorPanelView.Initialize(uiService);
                }

                modalLayer.SetActive(true);
                deckEditorPanelView.Bind(model, actions);
                deckEditorPanelView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The deck editor is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public bool IsDeckEditorOpen => IsVisible(deckEditorPanelView);

        public void CloseDeckEditor()
        {
            ReleaseView(deckEditorPanelView);
            SetModalLayerOffUnlessHandover();
        }

        /// <summary>Binds the Table menu's "Profile: name…" row (doc 28, P2); null hides it.</summary>
        public void ShowProfileEntry(string profileName, Action openProfiles)
        {
            EnsureSessionBarView();
            openProfiles = null; // owner, 2026-10-26: the profile is chosen on the front end, not during play
            if (!sessionBarView.BindProfile(profileName, openProfiles) && openProfiles != null && !profileEntryWarned)
            {
                profileEntryWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Profile row: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>
        /// Binds the Table menu's "Table: shape" row (T1); each press cycles the shape and shows the new name. Null
        /// hides it.
        /// </summary>
        public void ShowTableShapeEntry(string label, Func<string> cycleShape)
        {
            EnsureSessionBarView();
            cycleShape = null; // owner, 2026-10-26: shape and edge are chosen in one menu (Table tools)
            if (!sessionBarView.BindTableShape(label, cycleShape) && cycleShape != null && !tableShapeEntryWarned)
            {
                tableShapeEntryWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Table shape row: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Binds the Table menu's "Edge: kind" row (T2); each press cycles the edge. Null hides it.</summary>
        public void ShowTableEdgeEntry(string label, Func<string> cycleEdge)
        {
            EnsureSessionBarView();
            cycleEdge = null; // owner, 2026-10-26: shape and edge are chosen in one menu (Table tools)
            if (!sessionBarView.BindTableEdge(label, cycleEdge) && cycleEdge != null && !tableEdgeEntryWarned)
            {
                tableEdgeEntryWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Edge row: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Shows or refreshes the profile panel (doc 28, P2). False when its prefab is missing.</summary>
        public bool ShowProfilePanel(ProfilePanelModel model, ProfilePanelActions actions, bool clearName)
        {
            try
            {
                EnsureService();
                if (profilePanelView == null || !profilePanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    profilePanelView = uiService.AcquireCached<ProfilePanelView>(UiPrefabIds.ProfilePanel);
                    profilePanelView.Initialize(uiService);
                }

                modalLayer.SetActive(true);
                profilePanelView.Bind(model, actions, clearName);
                profilePanelView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The profile panel is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public bool IsProfilePanelOpen => IsVisible(profilePanelView);

        /// <summary>PERSONA-2: shows or refreshes the Persona panel (it replaces the profile panel). False when its prefab is missing.</summary>
        public bool ShowPersonaPanel(PersonaPanelModel model, PersonaPanelActions actions)
        {
            try
            {
                EnsureService();
                if (personaPanelView == null || !personaPanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    personaPanelView = uiService.AcquireCached<PersonaPanelView>(UiPrefabIds.PersonaPanel);
                }

                modalLayer.SetActive(true);
                personaPanelView.Bind(model, actions);
                personaPanelView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The Persona panel is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public bool IsPersonaPanelOpen => IsVisible(personaPanelView);

        public void ClosePersonaPanel()
        {
            ReleaseView(personaPanelView);
            SetModalLayerOffUnlessHandover();
        }

        /// <summary>Binds the Table menu's "Table tools…" row (T3), which opens Table mode; null hides it.</summary>
        public void ShowTableToolsEntry(Action openTableTools)
        {
            openTableTools = null; // owner, 2026-10-26: the table is made from CREATE > TABLE on the front end
            EnsureSessionBarView();
            if (!sessionBarView.BindTableTools(openTableTools) && openTableTools != null && !tableToolsEntryWarned)
            {
                tableToolsEntryWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Table tools row: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Binds the Table menu's "Arrange table…" row (LAYOUT-1); null hides it.</summary>
        public void ShowArrangeTableEntry(Action openArrangeTable)
        {
            EnsureSessionBarView();
            if (!sessionBarView.BindArrangeTable(openArrangeTable) && openArrangeTable != null && !arrangeTableEntryWarned)
            {
                arrangeTableEntryWarned = true;
                Debug.LogWarning(
                    "The Table menu has no Arrange table row: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>
        /// Shows or refreshes the Table mode panel (T3), a side panel that leaves the table in view. False when its
        /// prefab is missing.
        /// </summary>
        public bool ShowTablePanel(TablePanelModel model, TablePanelActions actions)
        {
            try
            {
                EnsureService();
                if (tablePanelView == null || !tablePanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    tablePanelView = uiService.AcquireCached<TablePanelView>(UiPrefabIds.TablePanel);
                }

                modalLayer.SetActive(true);
                tablePanelView.Bind(model, actions);
                tablePanelView.Show();
                SetTableAuthoringActivityHidden(model.HideActivityOverlay);
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The Table panel is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public bool IsTablePanelOpen => IsVisible(tablePanelView);

        public void CloseTablePanel()
        {
            ReleaseView(tablePanelView);
            SetTableAuthoringActivityHidden(false);
            SetModalLayerOffUnlessHandover();
        }

        private void SetTableAuthoringActivityHidden(bool hidden)
        {
            hideTableAuthoringActivity = hidden;
            if (activityLogView == null) return;
            if (hidden && tableAuthoringActivityVisibility == null)
                tableAuthoringActivityVisibility = activityLogView.gameObject.AddComponent<CanvasGroup>();
            if (tableAuthoringActivityVisibility == null) return;

            tableAuthoringActivityVisibility.alpha = hidden ? 0f : 1f;
            tableAuthoringActivityVisibility.blocksRaycasts = !hidden;
            tableAuthoringActivityVisibility.interactable = !hidden;
        }
        public void CloseProfilePanel()
        {
            ReleaseView(profilePanelView);
            SetModalLayerOffUnlessHandover();
        }

        /// <summary>Binds the Shop entry on the session bar (doc 18 §15.4); null hides it.</summary>
        public void ShowShopEntry(Action openShop)
        {
            hudShop = openShop;
            if (UsesTableHud) tableHudView.SetShopVisible(openShop != null);
            EnsureSessionBarView();
            if (!sessionBarView.BindShop(openShop) && openShop != null && !shopEntryWarned)
            {
                shopEntryWarned = true;
                Debug.LogWarning(
                    "The session bar has no Shop entry: run Console Cards > UI > Add Missing Table Menu Rows (Final UI).");
            }
        }

        /// <summary>Shows or refreshes the Card Art panel (doc 24, A3/A4). False when its prefab is missing.</summary>
        public bool ShowContentArtPanel(ContentArtPanelModel model, ContentArtPanelActions actions)
        {
            try
            {
                EnsureService();
                if (contentArtPanelView == null || !contentArtPanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    ReleaseModalViews();
                    componentToolboxView?.CloseToolbox();
                    contentArtPanelView = uiService.AcquireCached<ContentArtPanelView>(UiPrefabIds.ContentArtPanel);
                    contentArtPanelView.Initialize(uiService);
                }

                modalLayer.SetActive(true);
                contentArtPanelView.Bind(model, actions);
                contentArtPanelView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The Card Art panel is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public bool IsContentArtPanelOpen => IsVisible(contentArtPanelView);

        /// <summary>Shows or refreshes the house-rule proposal (doc 23, R3). False when its prefab is missing.</summary>
        public bool ShowRuleProposal(RuleProposalModel model, RuleProposalActions actions)
        {
            try
            {
                EnsureService();
                if (ruleProposalPanelView == null || !ruleProposalPanelView.IsAcquired)
                {
                    ReleaseView(tabletopPopupView);
                    popupLayer.SetActive(false);
                    componentToolboxView?.CloseToolbox();
                    ruleProposalPanelView = uiService.AcquireCached<RuleProposalPanelView>(UiPrefabIds.RuleProposalPanel);
                }

                modalLayer.SetActive(true);
                ruleProposalPanelView.transform.SetAsLastSibling(); // HUD-B: over the rulebook it was opened from
                ruleProposalPanelView.Bind(model, actions);
                ruleProposalPanelView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                Debug.LogWarning(
                    "The rule proposal panel is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public bool IsRuleProposalOpen => IsVisible(ruleProposalPanelView);

        /// <summary>Shows one hint in the hint strip (doc 23 §10). False when its prefab is missing (warned once).</summary>
        public bool ShowHint(string kind, string text, Action gotIt, Action later)
        {
            if (UsesTableHud)
            {
                ReleaseView(hintStripView);
                tableHudView.ShowTip(kind, text, gotIt, later);
                return true;
            }

            try
            {
                EnsureService();
                if (hintStripView == null || !hintStripView.IsAcquired)
                {
                    hintStripView = uiService.AcquireCached<HintStripView>(UiPrefabIds.HintStrip);
                }

                hintStripView.Bind(kind, text, gotIt, later);
                hintStripView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                if (!hintStripWarned)
                {
                    hintStripWarned = true;
                    Debug.LogWarning(
                        "The hint strip is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                        + exception.Message);
                }

                return false;
            }
        }

        public bool IsHintShown => IsVisible(hintStripView) || (UsesTableHud && tableHudView.IsTipShown);

        /// <summary>
        /// Shows the tool bar (TOOLS-1) with its keys strip; while it is shown the old controls strip stays hidden.
        /// False when its prefab is missing (warned once): then the old controls strip carries on as before.
        /// </summary>
        /// <summary>Board 8: the Toolbox's Colour of new pieces (the first swatch is the seat colour).</summary>
        public void ShowPieceColours(Color seatColour, int chosen, Action<int> choose)
        {
            if (componentToolboxView != null) componentToolboxView.SetPieceColours(seatColour, chosen, choose);
        }

        public bool ShowToolBar(
            Action<TableToolKind> chooseTool,
            Action toggleKeysStrip,
            Action groupSelection,
            Action clearSelection,
            Action toggleHandStyle = null)
        {
            try
            {
                EnsureService();
                if (toolBarView == null || !toolBarView.IsAcquired)
                {
                    toolBarView = uiService.AcquireCached<ToolBarView>(UiPrefabIds.ToolBar);
                }

                toolBarView.Bind(chooseTool, toggleKeysStrip, OpenHelp, groupSelection, clearSelection, toggleHandStyle);
                toolBarView.SetKeysAllowed(hintsVisible);
                toolBarView.Show();
                hudChooseTool = chooseTool;
                hudHandStyle = toggleHandStyle;
                if (UsesTableHud)
                {
                    toolBarView.SetButtonsHidden(true, ToolPanelShift); // HUD-B: the rail has the tools
                    tableHudView.SetToolsVisible(true);
                    tableHudView.SetHandStyleVisible(toggleHandStyle != null);
                }
                interactionGuideView?.SetStripVisible(false);
                return true;
            }
            catch (InvalidOperationException exception)
            {
                if (!toolBarWarned)
                {
                    toolBarWarned = true;
                    Debug.LogWarning(
                        "The tool bar is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                        + exception.Message);
                }

                return false;
            }
        }

        public bool IsToolBarShown => IsVisible(toolBarView);

        public void SetActiveTool(TableToolKind kind)
        {
            VisibleToolBar()?.SetActiveTool(kind);
            if (UsesTableHud) tableHudView.SetActiveTool(kind);
        }

        public void SetToolEnabled(TableToolKind kind, bool enabled)
        {
            VisibleToolBar()?.SetToolEnabled(kind, enabled);
            if (UsesTableHud) tableHudView.SetToolEnabled(kind, enabled);
        }

        public void SetToolKeys(string text) => VisibleToolBar()?.SetKeys(text);

        public void SetToolKeysWanted(bool wanted) => VisibleToolBar()?.SetKeysWanted(wanted);

        public void SetSelectionCount(int count) => VisibleToolBar()?.SetSelectionCount(count);

        public void SetHandStyle(bool fan)
        {
            recHandFan = fan; // board 6: LOOK › Hand as a fan
            VisibleToolBar()?.SetHandStyle(fan);
        }

        public void ShowSelectionBox(Vector2 screenA, Vector2 screenB) => VisibleToolBar()?.ShowSelectionBox(screenA, screenB);

        public void HideSelectionBox() => VisibleToolBar()?.HideSelectionBox();

        private ToolBarView VisibleToolBar() => IsVisible(toolBarView) ? toolBarView : null;

        /// <summary>The tool bar while it is shown (the Draw tool's panel is filled through it), or null.</summary>
        public ToolBarView ShownToolBar => VisibleToolBar();

        /// <summary>Board 17: the HUD's Draw bar while the HUD and the tool bar are shown, or null.</summary>
        public TableDrawBarView ShownDrawBar => UsesTableHud && VisibleToolBar() != null ? tableHudView.DrawBar : null;

        /// <summary>
        /// POL-3 / POL-5: the table's information layer (tooltip, card peek, floating labels). False when its prefab is
        /// missing (warned once); then those simply do not show.
        /// </summary>
        public bool ShowTableOverlay(UnityEngine.Camera worldCamera)
        {
            try
            {
                EnsureService();
                if (tableOverlayView == null || !tableOverlayView.IsAcquired)
                {
                    tableOverlayView = uiService.AcquireCached<TableOverlayView>(UiPrefabIds.TableOverlay);
                }

                tableOverlayView.Bind(worldCamera);
                tableOverlayView.Show();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                if (!tableOverlayWarned)
                {
                    tableOverlayWarned = true;
                    Debug.LogWarning(
                        "The table overlay (tooltips, card peek, die results) is missing: run Console Cards > UI > "
                        + "Create Missing Gameplay UI Prefabs (Final UI). " + exception.Message);
                }

                return false;
            }
        }

        public void ShowTooltip(Vector2 screenPosition, string title, string detail) =>
            VisibleOverlay()?.ShowTooltip(screenPosition, title, detail);

        public void HideTooltip() => VisibleOverlay()?.HideTooltip();

        public void ShowPeek(string title, string body, Sprite artwork, Color surface, Color text) =>
            VisibleOverlay()?.ShowPeek(title, body, artwork, surface, text);

        public void HidePeek() => VisibleOverlay()?.HidePeek();

        public void ShowFloatLabel(Vector3 worldPosition, string text, Color colour, float seconds) =>
            VisibleOverlay()?.ShowFloat(worldPosition, text, colour, seconds);

        private TableOverlayView VisibleOverlay() => IsVisible(tableOverlayView) ? tableOverlayView : null;

        public void HideHint()
        {
            ReleaseView(hintStripView);
            if (UsesTableHud) tableHudView.HideTip();
        }

        public void CloseRuleProposal()
        {
            ReleaseView(ruleProposalPanelView);
            SetModalLayerOffUnlessHandover();
        }

        public void CloseContentArtPanel()
        {
            ReleaseView(contentArtPanelView);
            if (!IsVisible(quantityPopupView)
                && !IsVisible(cardInspectPopupView)
                && !IsVisible(actionAbilityPurchasePopupView)
                && !IsVisible(focusedCardSelectionView))
            {
                SetModalLayerOffUnlessHandover();
            }
        }

        /// <summary>Shows the "What happened" log tab with this text (doc 25, F4). False when its prefab is missing.</summary>
        public bool ShowActivityLog(string text)
        {
            if (activityLogUnavailable) return false;
            try
            {
                EnsureService();
                if (activityLogView == null || !activityLogView.IsAcquired)
                {
                    activityLogView = uiService.AcquireCached<ActivityLogView>(UiPrefabIds.ActivityLog);
                    activityLogView.Show();
                    if (hideTableAuthoringActivity) SetTableAuthoringActivityHidden(true);
                    activityLogView.BindChat(chatSend); // CHAT-1
                    if (activityLogView.HasPersistentHeader) activityLogView.BindToggle(ToggleLog, HudKeysBlocked);
                    activityLogView.ChatUnreadChanged = MarkChatUnread;
                    activityLogView.SetChat(chatText, false);
                }

                activityLogView.SetText(text);
                // The legacy HUD keeps the log hidden until the rail opens it.
                if (UsesTableHud && !activityLogView.HasPersistentHeader && !IsLogShown()) activityLogView.Hide();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                activityLogUnavailable = true;
                Debug.LogWarning(
                    "The What happened log is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        /// <summary>CHAT-1 (designer note 03): where a message written in the Log's Chat tab goes.</summary>
        public void BindChat(Action<string> send)
        {
            chatSend = send;
            if (activityLogView != null && activityLogView.IsAcquired) activityLogView.BindChat(send);
        }

        /// <summary>CHAT-1: the table's messages, oldest first; <paramref name="fromOthers"/> marks the Chat tab as new.</summary>
        public void ShowChat(string text, bool fromOthers)
        {
            chatText = text ?? string.Empty;
            if (activityLogView != null && activityLogView.IsAcquired) activityLogView.SetChat(chatText, fromOthers);
            // CHAT-CUE (owner, 2026-11-26: no sign that a message came while the chat was closed): the Log button shows the cue
            // even when the Log view had not raised it itself. Cleared when the Log opens (LateUpdate / ToggleLog).
            if (fromOthers && !IsLogShown())
            {
                chatUnreadFromOthers = true;
                if (IsVisible(tableHudView)) tableHudView.SetLogUnread(true);
            }
        }

        // CHAT-CUE: the Log was opened by any route (its folded tab, the L key): the cue ends. Polled by the HUD while it pulses.
        private bool ChatCueEnded()
        {
            if (!chatUnreadFromOthers || !IsLogShown()) return false;
            chatUnreadFromOthers = false;
            return !activityLogView.ChatUnread;
        }

        /// <summary>Shows the hot-seat handover cover (doc 25, H2). False when its Final UI prefab is missing.</summary>
        public bool ShowHotSeatHandover(HotSeatHandoverModel model, Action confirm)
        {
            if (hotSeatHandoverUnavailable) return false;
            try
            {
                EnsureService();
                if (hotSeatHandoverView == null || !hotSeatHandoverView.IsAcquired)
                {
                    hotSeatHandoverView = uiService.AcquireCached<HotSeatHandoverView>(UiPrefabIds.HotSeatHandover);
                }

                // The handover lives on the Modal layer, which is off unless a modal is up.
                modalLayer.SetActive(true);
                hotSeatHandoverView.Bind(model, confirm);
                hotSeatHandoverView.Show();
                root.ClearSelectedUiObject();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                hotSeatHandoverUnavailable = true;
                Debug.LogWarning(
                    "The hot-seat handover screen is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        /// <summary>Fades the handover cover away, then releases it.</summary>
        public void FadeOutHotSeatHandover()
        {
            if (IsVisible(hotSeatHandoverView))
            {
                hotSeatHandoverView.FadeOut(HideHotSeatHandover);
            }
        }

        public void HideHotSeatHandover()
        {
            ReleaseView(hotSeatHandoverView);
            if (!IsVisible(quantityPopupView)
                && !IsVisible(cardInspectPopupView)
                && !IsVisible(actionAbilityPurchasePopupView)
                && !IsVisible(focusedCardSelectionView))
            {
                SetModalLayerOffUnlessHandover();
            }
        }

        // Closing another modal never hides the hot-seat handover cover that may share the Modal layer.
        private void SetModalLayerOffUnlessHandover()
        {
            if (quitting) return;
            if (modalLayer != null && !IsVisible(hotSeatHandoverView) && !IsVisible(contentArtPanelView)
                && !IsVisible(ruleProposalPanelView) && !IsVisible(profilePanelView) && !IsVisible(personaPanelView)
                && !IsVisible(cardEditorPanelView)
                && !IsVisible(deckEditorPanelView) && !IsVisible(gameSelectPanelView) && !IsVisible(frontEndView)
                && !IsVisible(gameSavePanelView) && !IsVisible(rulesSheetPanelView) && !IsVisible(tablePanelView) && !IsVisible(rulebookView)
                && !IsVisible(pauseMenuView) && !IsVisible(tableSettingsView))
            {
                modalLayer.SetActive(false);
            }
        }

        /// <summary>Shows the rules card with these rules, or hides it (null rules or switched off).</summary>
        public void ShowRulesCard(RulesCardModel rules, bool visible)
        {
            rulebookRules = rules; // HUD-B: the rulebook reads the same rules, shown or not
            if (rules != null) physicalRulebookRules?.Invoke(rules); // BOOK-1: the book on the table, too
            if (UsesTableHud)
            {
                rulesCardShown = false;
                ReleaseView(rulesCardView);
                tableHudView.SetRulebookAvailable(rules != null);
                if (rules == null && IsVisible(rulebookView)) CloseRulebook();
                else if (rules != null && IsVisible(rulebookView)) rulebookView.Refresh(rules);
                return;
            }

            if (rules == null || !visible)
            {
                rulesCardShown = false;
                ReleaseView(rulesCardView);
                return;
            }

            EnsureService();
            rulesCardView = uiService.AcquireCached<RulesCardView>(UiPrefabIds.RulesCard);
            rulesCardView.Initialize(uiService);
            rulesCardView.ValidateReferences();
            rulesCardView.Bind(rules);
            rulesCardView.Show();
            rulesCardShown = true;
            if (componentToolboxView != null && componentToolboxView.IsPanelOpen)
            {
                rulesCardView.Hide();
            }
        }

        /// <summary>Hints switch: the controls strip and the Toolbox placing bar (guidance text only).</summary>
        public void SetHintsVisible(bool on)
        {
            hintsVisible = on;
            bool toolBarShown = IsVisible(toolBarView);
            interactionGuideView?.SetStripVisible(on && !toolBarShown && !UsesTableHud);
            if (toolBarShown) toolBarView.SetKeysAllowed(on);
            componentToolboxView?.SetPlacingHintVisible(on);
        }

        /// <summary>Opens the Toolbox panel (after a table rebuild started from inside it, such as the Hand switch).</summary>
        public void OpenComponentToolbox()
        {
            componentToolboxView?.OpenToolbox();
        }

        public void SetUndoState(bool enabled, string label)
        {
            sessionBarView?.SetUndoState(enabled, label);
            if (UsesTableHud) tableHudView.SetUndoEnabled(enabled);
        }

        public void SetRedoState(bool enabled, string label)
        {
            sessionBarView?.SetRedoState(enabled, label);
            if (UsesTableHud) tableHudView.SetRedoEnabled(enabled);
        }

        public void SetGameTemplatesError(string errorMessage) =>
            gameTemplatesPanelView.SetError(errorMessage);

        /// <summary>Queues an announcement banner (doc 25). False when the Final UI feedback prefabs are missing.</summary>
        public bool ShowFeedbackBanner(FeedbackBannerModel model)
        {
            if (!EnsureFeedbackViews()) return false;
            feedbackBannerView.Enqueue(model);
            return true;
        }

        /// <summary>Adds a message to the message stack (doc 25). False when the prefab is missing.</summary>
        public bool ShowFeedbackMessage(string message, FeedbackSeverity severity)
        {
            // POP-2: a warning is the short yellow line at the top of the table, with UNDO when it asks for Undo.
            if (severity == FeedbackSeverity.Warning && TryShowTableWarning(message)) return true;
            if (!EnsureFeedbackViews()) return false;
            feedbackMessageStackView.Push(message, severity);
            return true;
        }

        private bool EnsureFeedbackViews()
        {
            if (feedbackUnavailable) return false;
            if (feedbackBannerView != null && feedbackBannerView.IsAcquired
                && feedbackMessageStackView != null && feedbackMessageStackView.IsAcquired)
            {
                return true;
            }

            try
            {
                EnsureService();
                feedbackBannerView = uiService.AcquireCached<FeedbackBannerView>(UiPrefabIds.FeedbackBanner);
                feedbackBannerView.ValidateReferences();
                feedbackMessageStackView = uiService.AcquireCached<FeedbackMessageStackView>(
                    UiPrefabIds.FeedbackMessages);
                feedbackMessageStackView.ValidateReferences();
                return true;
            }
            catch (InvalidOperationException exception)
            {
                feedbackUnavailable = true;
                Debug.LogWarning(
                    "Player feedback is off: run Console Cards > UI > Create Missing Gameplay UI Prefabs (Final UI). "
                    + exception.Message);
                return false;
            }
        }

        public void SetStatusMessage(string statusMessage)
        {
            if (hudLayer.activeSelf)
            {
                statusMessageView.SetMessage(statusMessage);
            }
        }

        public void ShowPlacementHint(string placementSubject, float rotationDegrees, Sprite icon = null)
        {
            EnsureComponentToolboxView();
            componentToolboxView.ShowPlacementHint(placementSubject, rotationDegrees, icon);
        }

        public void ClearPlacementHint() => componentToolboxView?.ClearPlacementHint();

        public void ShowContextMenu(
            Vector2 screenPosition,
            string title,
            string body,
            IReadOnlyList<PopupActionOption> actions,
            Action dismiss,
            Action<Vector2> secondaryDismiss)
        {
            EnsureTabletopPopupView();
            ReleaseModalViews();
            componentToolboxView?.CloseToolbox();
            popupLayer.SetActive(true);
            popupShownFrame = Time.frameCount;
            tabletopPopupView.ShowContextMenu(screenPosition, title, body, actions, dismiss, secondaryDismiss);
        }

        public void ShowDrawCountPopup(
            Vector2 screenPosition,
            int selectedCount,
            int availableCount,
            Action decrement,
            Action increment,
            Action confirm,
            Action cancel,
            Action dismiss,
            Action<Vector2> secondaryDismiss)
        {
            EnsureTabletopPopupView();
            ReleaseModalViews();
            componentToolboxView?.CloseToolbox();
            popupLayer.SetActive(true);
            popupShownFrame = Time.frameCount;
            tabletopPopupView.ShowDrawCount(
                screenPosition,
                selectedCount,
                availableCount,
                decrement,
                increment,
                confirm,
                cancel,
                dismiss,
                secondaryDismiss);
        }

        public void SetDrawCountPopupValue(int selectedCount, int availableCount) =>
            tabletopPopupView?.SetDrawCount(selectedCount, availableCount);

        public void ShowQuantityPopup(
            string title,
            string description,
            string confirmText,
            int quantity,
            int minimum,
            int maximum,
            Action decrement,
            Action increment,
            Action confirm,
            Action dismiss)
        {
            ReleaseView(tabletopPopupView);
            popupLayer.SetActive(false);
            ReleaseView(cardInspectPopupView);
            EnsureQuantityPopupView();
            componentToolboxView?.CloseToolbox();
            modalLayer.SetActive(true);
            quantityPopupView.Bind(
                title,
                description,
                confirmText,
                quantity,
                minimum,
                maximum,
                decrement,
                increment,
                confirm,
                dismiss);
            quantityPopupView.Show();
        }

        public void SetQuantityPopupValue(int quantity, int minimum, int maximum) =>
            quantityPopupView?.SetQuantity(quantity, minimum, maximum);

        public void ShowCardInspect(CardInspectModel model, Action dismiss)
        {
            ReleaseView(tabletopPopupView);
            popupLayer.SetActive(false);
            ReleaseView(quantityPopupView);
            EnsureCardInspectPopupView();
            componentToolboxView?.CloseToolbox();
            modalLayer.SetActive(true);
            cardInspectPopupView.Bind(model, dismiss);
            cardInspectPopupView.Show();
        }

        public void RefreshCardInspect(CardInspectModel model) =>
            cardInspectPopupView?.Refresh(model);

        public void CloseCardInspect()
        {
            ReleaseView(cardInspectPopupView);
            if (!IsVisible(quantityPopupView))
            {
                SetModalLayerOffUnlessHandover();
            }
        }

        public void ShowActionAbilityPurchase(
            IReadOnlyList<ActionAbilityPurchaseOption> options,
            Action<string> purchase,
            Action dismiss,
            string statusMessage = "",
            string title = null,
            string listTitle = null)
        {
            OpenAbilityPurchaseView();
            actionAbilityPurchasePopupView.Bind(options, purchase, dismiss, statusMessage, title, listTitle);
            actionAbilityPurchasePopupView.Show();
        }

        public void ShowAbilityDraw(
            IReadOnlyList<ActionAbilityPurchaseOption> options,
            Action<int> purchase,
            Action finishBuying,
            string finishLabel)
        {
            OpenAbilityPurchaseView();
            actionAbilityPurchasePopupView.BindDraw(options, purchase, CloseActionAbilityPurchase, finishBuying, finishLabel);
            actionAbilityPurchasePopupView.Show();
        }

        private void OpenAbilityPurchaseView()
        {
            ReleaseView(tabletopPopupView);
            popupLayer.SetActive(false);
            ReleaseModalViews();
            EnsureActionAbilityPurchasePopupView();
            componentToolboxView?.CloseToolbox();
            modalLayer.SetActive(true);
        }

        public void CloseActionAbilityPurchase()
        {
            ReleaseView(actionAbilityPurchasePopupView);
            if (!IsVisible(quantityPopupView) && !IsVisible(cardInspectPopupView))
            {
                SetModalLayerOffUnlessHandover();
            }
        }

        public void SetActionAbilityPurchaseStatus(string message) =>
            actionAbilityPurchasePopupView?.SetStatus(message);

        public void ShowFocusedCardSelection(FocusedCardSelectionModel model)
        {
            ReleaseView(choiceChipView); // POP-2: a payment replaces a choice chip, as it replaced the reveal
            ReleaseView(tabletopPopupView);
            popupLayer.SetActive(false);
            ReleaseModalViews();
            EnsureFocusedCardSelectionView();
            componentToolboxView?.CloseToolbox();
            modalLayer.SetActive(true);
            focusedCardSelectionView.Show();
            focusedCardSelectionView.Bind(model);
        }

        public void ShowFocusedCardReveal(FocusedCardRevealModel model)
        {
            // Owner, 2026-11-03 (doc 57, Assist FREE / REMINDERS): the game's "you landed on…" and trap popups become a
            // short line at the top; only a real choice (take a prize, collapse the tile, roll for the Crane) still asks.
            if (model != null && !model.AlwaysAsk && PlayAssist.IsQuiet && !IsRealChoice(model))
            {
                ShowTableNews(QuietRevealLine(model), new Color(0.949f, 0.463f, 0.180f, 1f));
                // Picking a Key up is what landing on it does at a real table (owner's playtest, 2026-11-04: the Key
                // was not counted in FREE).
                if (model.CompletionLabel == "OK" || model.CompletionLabel == "Return" || model.CompletionLabel == "Take Key")
                {
                    model.Completed();
                }
                return;
            }

            if ((model == null || !model.IsPrize || !UsesTableHud) && TryShowChoiceChip(model)) return; // POP-2: beside the tile, when the tile is on the table
            ReleaseView(choiceChipView);
            ReleaseView(tabletopPopupView);
            popupLayer.SetActive(false);
            ReleaseModalViews();
            EnsureFocusedCardSelectionView();
            componentToolboxView?.CloseToolbox();
            modalLayer.SetActive(true);
            focusedCardSelectionView.Show();
            focusedCardSelectionView.ShowReveal(model);
        }

        private static bool IsRealChoice(FocusedCardRevealModel model) =>
            model.CompletionLabel == "Take it"
            || model.CompletionLabel == "Collapse"
            || model.CompletionLabel == "Roll the dice";

        private static string QuietRevealLine(FocusedCardRevealModel model)
        {
            string title = model.CardTitle.Length > 0 ? model.CardTitle : model.HeaderTitle;
            return model.ResultState.Length > 0 ? $"{title} · {model.ResultState}" : title;
        }

        public void CloseFocusedCardSelection()
        {
            ReleaseView(choiceChipView);
            ReleaseView(focusedCardSelectionView);
            if (!IsVisible(quantityPopupView)
                && !IsVisible(cardInspectPopupView)
                && !IsVisible(actionAbilityPurchasePopupView))
            {
                SetModalLayerOffUnlessHandover();
            }
        }

        /// <summary>The colour this computer plays at a shared table (the Players panel's "(You)"); null otherwise.</summary>
        public Color? OwnSeatColour { get; set; }

        public void ShowTrapFloorStatus(
            TrapFloorStatusModel status,
            FloorfallStatusModel floorfall,
            IReadOnlyList<PopupActionOption> actions)
        {
            if (!hudLayer.activeSelf)
            {
                return;
            }

            if (UsesTableHud)
            {
                ReleaseView(trapFloorHudView);
                tableHudView.OwnColour = OwnSeatColour;
                tableHudView.ShowStatus(status, floorfall, actions);
                return;
            }

            EnsureTrapFloorHudView();
            trapFloorHudView.Show(status, floorfall, actions);
        }

        public void ShowTrapFloorObjective(
            string keyProgress,
            string collapseStatus,
            bool isWon,
            IReadOnlyList<PopupActionOption> actions)
        {
            if (!hudLayer.activeSelf)
            {
                return;
            }

            if (UsesTableHud)
            {
                ReleaseView(trapFloorHudView);
                tableHudView.ShowObjective(keyProgress, collapseStatus, isWon, actions);
                return;
            }

            EnsureTrapFloorHudView();
            trapFloorHudView.ShowObjective(keyProgress, collapseStatus, isWon, actions);
        }

        public void HideTrapFloorStatus()
        {
            ReleaseView(trapFloorHudView);
            if (UsesTableHud) tableHudView.ClearStatus();
        }

        public void ShowMergeDestinationPopup(
            Vector2 screenPosition,
            IReadOnlyList<PopupActionOption> destinations,
            Action back,
            Action dismiss,
            Action<Vector2> secondaryDismiss)
        {
            EnsureTabletopPopupView();
            ReleaseModalViews();
            componentToolboxView?.CloseToolbox();
            popupLayer.SetActive(true);
            tabletopPopupView.ShowMergeDestinations(
                screenPosition,
                destinations,
                back,
                dismiss,
                secondaryDismiss);
        }

        private bool keepPanelsOnce;

        /// <summary>
        /// MP-2: the next <see cref="ShowActiveSession"/> keeps the front end and the editors open (the table was
        /// brought up to date from another computer while this player was looking at a menu).
        /// </summary>
        public void KeepPanelsOnNextRefresh() => keepPanelsOnce = true;

        public void CloseTabletopPopup()
        {
            ReleaseView(tabletopPopupView);
            ReleaseModalViews();
            if (popupLayer != null) popupLayer.SetActive(false); // Unity's null check: gone when Play mode ends
            SetModalLayerOffUnlessHandover();
        }

        public void ClearActiveSessionTransientUi()
        {
            ReleaseView(choiceChipView); // POP-2: a new table, a handover or an Undo rebuild ends a waiting choice
            ReleaseView(tableMilestoneView);
            sessionBarView?.CloseMenu();
            componentToolboxView?.CloseToolbox();
            componentToolboxView?.ClearPlacementHint();
            CloseTabletopPopup();
        }

        public void ReleaseBindings()
        {
            HideGameTemplatesPanel();
            rulesCardShown = false;
            ReleaseView(rulesCardView);
            ReleaseView(sessionBarView);
            ReleaseView(componentToolboxView);
            HideTrapFloorStatus();
            ReleaseView(interactionGuideView);
            ReleaseView(feedbackBannerView);
            ReleaseView(feedbackMessageStackView);
            ReleaseView(hotSeatHandoverView);
            ReleaseView(pauseMenuView); // MENU-1
            ReleaseView(tableSettingsView);
            ReleaseView(activityLogView);
            ReleaseView(contentArtPanelView);
            ReleaseView(ruleProposalPanelView);
            ReleaseView(profilePanelView);
            ReleaseView(personaPanelView);
            ReleaseView(cardEditorPanelView);
            ReleaseView(deckEditorPanelView);
            ReleaseView(gameSelectPanelView);
            ReleaseView(frontEndView);
            ReleaseView(gameSavePanelView);
            ReleaseView(makeGameTestBarView); // doc 63 M1
            ReleaseView(rulesSheetPanelView);
            ReleaseView(tablePanelView);
            SetTableAuthoringActivityHidden(false);
            ReleaseView(hintStripView);
            ReleaseView(toolBarView);
            ReleaseView(tableOverlayView);
            ReleaseView(choiceChipView);
            ReleaseView(tableWarningView);
            ReleaseView(tableMilestoneView);
            ReleaseView(rulebookView);
            ReleaseView(tableHudView);
            CloseTabletopPopup();
        }

        // ---------- HUD-B: the table HUD in colour B and the rulebook (owner, 2026-10-29; doc 40) ----------

        public bool UsesTableHud => tableHudView != null && tableHudView.IsAcquired; // HUD-GENERIC: the game's status asks

        private void ShowTableHud(string title, Action undo, Action redo)
        {
            if (tableHudMissing) return;
            try
            {
                EnsureService();
                if (tableHudView == null || !tableHudView.IsAcquired)
                {
                    tableHudView = uiService.AcquireCached<TableHudView>(UiPrefabIds.TableHud);
                }

                tableHudView.ValidateReferences();
            }
            catch (InvalidOperationException exception)
            {
                ReleaseView(tableHudView); // a half-made HUD never takes over
                tableHudView = null;
                tableHudMissing = true;
                Debug.LogWarning(
                    "The colour-B table HUD is off (the V5 HUD shows): run Console Cards > UI > Create Missing Table HUD "
                    + "(HUD-B). " + exception.Message);
                return;
            }

            tableHudView.Bind(
                new TableHudActions
                {
                    OpenMenu = OpenMenuFromHud, // MENU-1: the Esc menu (the old Table menu without its prefab)
                    OpenSettings = OpenSettingsFromHud,
                    Undo = undo,
                    Redo = redo,
                    ChooseTool = kind => hudChooseTool?.Invoke(kind),
                    OpenRulebook = OpenRulebook,
                    OpenToolbox = () => componentToolboxView?.OpenToolbox(),
                    ToggleLog = ToggleLog,
                    OpenHelp = OpenHelp,
                    OpenShop = () => hudShop?.Invoke(),
                    ToggleHandStyle = () => hudHandStyle?.Invoke(),
                    IsLogShown = IsLogOnScreen,
                    ChatCueEnded = ChatCueEnded, // CHAT-CUE
                    KeysBlocked = HudKeysBlocked,
                },
                title);
            tableHudView.Show();
            tableHudView.SetShopVisible(hudShop != null);
            tableHudView.SetToolsVisible(hudChooseTool != null && IsVisible(toolBarView));
            tableHudView.SetHandStyleVisible(hudHandStyle != null && IsVisible(toolBarView));
            tableHudView.SetLogUnread(chatUnreadFromOthers
                || (activityLogView != null && activityLogView.IsAcquired && activityLogView.ChatUnread)); // CHAT-CUE
            ApplyTableHudMode();
        }

        // The old HUD's own look steps aside; its menus and panels stay, opened from the new HUD.
        private void ApplyTableHudMode()
        {
            sessionBarView?.SetBarHidden(true);
            componentToolboxView?.SetLauncherHidden(true);
            if (IsVisible(toolBarView)) toolBarView.SetButtonsHidden(true, ToolPanelShift);
            interactionGuideView?.SetStripVisible(false);
            ReleaseView(trapFloorHudView);
            ReleaseView(hintStripView);
            rulesCardShown = false;
            ReleaseView(rulesCardView);
            if (activityLogView != null && activityLogView.IsAcquired && !activityLogView.HasPersistentHeader && !IsLogShown())
                activityLogView.Hide();
            tableHudView.SetRulebookAvailable(rulebookRules != null);
            tableHudView.SetHintHidden(componentToolboxView != null && componentToolboxView.IsPanelOpen);
        }

        private bool IsLogShown() =>
            activityLogView != null && activityLogView.IsAcquired && activityLogView.gameObject.activeSelf
            && activityLogView.IsExpanded;

        // On screen at all (open or folded to its tab): then L belongs to the log itself.
        private bool IsLogOnScreen() =>
            activityLogView != null && activityLogView.IsAcquired && activityLogView.gameObject.activeSelf;

        private void ToggleLog()
        {
            if (activityLogView == null || !activityLogView.IsAcquired) return;
            if (IsLogShown())
            {
                activityLogView.SetExpanded(false);
                if (!activityLogView.HasPersistentHeader) activityLogView.Hide();
            }
            else
            {
                activityLogView.Show();
                // Owner, 2026-11-20: with a message unread, the Log opens on its Chat tab.
                bool unreadChat = activityLogView.ChatUnread || chatUnreadFromOthers; // CHAT-CUE
                chatUnreadFromOthers = false;
                if (unreadChat && activityLogView.HasChat) activityLogView.OpenChat();
                else activityLogView.SetExpanded(true);
                MarkChatUnread(activityLogView.ChatUnread);
            }
        }

        // The rail's Log button carries a dot while a chat message is unread.
        private void MarkChatUnread(bool unread)
        {
            if (IsVisible(tableHudView)) tableHudView.SetLogUnread(unread || chatUnreadFromOthers); // CHAT-CUE
        }

        /// <summary>Opens the reading view from the HUD or keyboard. The tabletop object is opened directly.</summary>
        public void OpenRulebook()
        {
            if (rulebookRules == null || IsRulebookOpen) return;
            // Owner, 2026-12-24: the book on the table rises to the screen first, then opens this rulebook.
            if (physicalRulebookOpen != null && physicalRulebookOpen()) return;
            OpenScreenRulebook();
        }

        /// <summary>The screen rulebook fades in over the risen book.</summary>
        public void PlayRulebookIntro()
        {
            if (IsVisible(rulebookView)) rulebookView.PlayIntro();
        }

        /// <summary>The full screen rulebook (search, tabs, house rules).</summary>
        public void OpenScreenRulebook()
        {
            if (rulebookRules == null || rulebookMissing) return;
            try
            {
                EnsureService();
                if (rulebookView == null || !rulebookView.IsAcquired)
                {
                    rulebookView = uiService.AcquireCached<TableRulebookView>(UiPrefabIds.TableRulebook);
                }

                rulebookView.ValidateReferences();
            }
            catch (InvalidOperationException exception)
            {
                ReleaseView(rulebookView);
                rulebookView = null;
                rulebookMissing = true;
                Debug.LogWarning(
                    "The rulebook is missing: run Console Cards > UI > Create Missing Table HUD (HUD-B). " + exception.Message);
                return;
            }

            componentToolboxView?.CloseToolbox();
            sessionBarView?.CloseMenu();
            ReleaseView(tabletopPopupView);
            if (popupLayer != null) popupLayer.SetActive(false);
            ReleaseModalViews(); // like any panel: the open popups give way to the book
            modalLayer.SetActive(true);
            rulebookView.transform.SetAsLastSibling();
            rulebookView.Show();
            rulebookView.Bind(rulebookRules, CloseRulebook);
        }

        public bool IsRulebookOpen => IsVisible(rulebookView);

        public void CloseRulebook()
        {
            ReleaseView(rulebookView);
            if (!IsVisible(quantityPopupView)
                && !IsVisible(cardInspectPopupView)
                && !IsVisible(actionAbilityPurchasePopupView)
                && !IsVisible(focusedCardSelectionView))
            {
                SetModalLayerOffUnlessHandover();
            }
        }

        // ---------- POP-2: table notices (owner approved "Popups v2", 2026-10-29; doc 38) ----------

        /// <summary>
        /// Where pieces lie on the table, so reveals can sit beside their tile. Without it (or without the POP-2
        /// prefabs) reveals use the centre popup as before.
        /// </summary>
        public void SetTableAnchors(UnityEngine.Camera worldCamera, TableAnchorResolver resolver)
        {
            anchorCamera = worldCamera;
            anchorResolver = resolver;
        }

        /// <summary>What the warning line's UNDO button does (null: no button).</summary>
        public void SetWarningUndo(Action undo) => warningUndo = undo;

        /// <summary>The floor's end as a chip at the top centre. False when its prefab is missing.</summary>
        public bool ShowTableMilestone(TableMilestoneModel model)
        {
            if (model == null) throw new ArgumentNullException(nameof(model));
            if (tableMilestoneMissing) return false;
            try
            {
                EnsureService();
                if (tableMilestoneView == null || !tableMilestoneView.IsAcquired)
                {
                    tableMilestoneView = uiService.AcquireCached<TableMilestoneView>(UiPrefabIds.TableMilestone);
                }

                tableMilestoneView.Show();
                tableMilestoneView.Bind(model, IsModalLayerOnCheck);
                return true;
            }
            catch (InvalidOperationException exception)
            {
                tableMilestoneMissing = true;
                Debug.LogWarning(
                    "The floor-end chip is missing, so the floor's end uses the old popup: run Console Cards > UI > "
                    + "Create Missing Table Notices (POP-2). " + exception.Message);
                return false;
            }
        }

        public void CloseTableMilestone() => ReleaseView(tableMilestoneView);

        private bool TryShowChoiceChip(FocusedCardRevealModel model)
        {
            if (model == null || choiceChipMissing || anchorResolver == null || anchorCamera == null) return false;
            if (!anchorResolver(model.CardId, out _)) return false;
            try
            {
                EnsureService();
                if (choiceChipView == null || !choiceChipView.IsAcquired)
                {
                    choiceChipView = uiService.AcquireCached<TableChoiceChipView>(UiPrefabIds.TableChoiceChip);
                }

                choiceChipView.ValidateReferences();
            }
            catch (InvalidOperationException exception)
            {
                choiceChipMissing = true;
                Debug.LogWarning(
                    "The choice chip is missing, so reveals use the centre popup: run Console Cards > UI > "
                    + "Create Missing Table Notices (POP-2). " + exception.Message);
                return false;
            }

            ReleaseView(tabletopPopupView);
            popupLayer.SetActive(false);
            ReleaseModalViews();
            componentToolboxView?.CloseToolbox();
            SetModalLayerOffUnlessHandover();
            choiceChipView.Show();
            choiceChipView.Bind(model, anchorCamera, anchorResolver, IsModalLayerOnCheck);
            return true;
        }

        // POP-2: while a modal panel is open (hot-seat cover, payment, a menu screen) the notices wait: Enter does not
        // press them and the floor-end countdown pauses. One cached delegate, so nothing is allocated per frame.
        private Func<bool> modalLayerOnCheck;

        private Func<bool> IsModalLayerOnCheck => modalLayerOnCheck ??= IsModalLayerOn;

        private bool IsModalLayerOn() => modalLayer != null && modalLayer.activeInHierarchy;

        private bool TryShowTableWarning(string message)
        {
            if (tableWarningMissing || string.IsNullOrWhiteSpace(message)) return false;
            try
            {
                EnsureService();
                if (tableWarningView == null || !tableWarningView.IsAcquired)
                {
                    tableWarningView = uiService.AcquireCached<TableWarningView>(UiPrefabIds.TableWarning);
                }

                Action fix = warningUndo != null && TableNoticeText.MentionsUndo(message) ? warningUndo : null;
                tableWarningView.Show();
                tableWarningView.ShowWarning(message, "Undo", fix);
                return true;
            }
            catch (InvalidOperationException exception)
            {
                tableWarningMissing = true;
                Debug.LogWarning(
                    "The yellow warning line is missing, so warnings use the message stack: run Console Cards > UI > "
                    + "Create Missing Table Notices (POP-2). " + exception.Message);
                return false;
            }
        }

        private void EnsureService()
        {
            if (uiService == null)
            {
                uiService = root != null
                    ? root.UiService
                    : throw new InvalidOperationException("TableUiController requires an authored UI root.");
            }
        }

        private void EnsureComponentToolboxView()
        {
            EnsureService();
            componentToolboxView = uiService.AcquireCached<ComponentToolboxView>(
                UiPrefabIds.ComponentToolbox);
            componentToolboxView.ValidateReferences();
        }

        private void EnsureSessionBarView()
        {
            EnsureService();
            sessionBarView = uiService.AcquireCached<SessionBarView>(UiPrefabIds.SessionBar);
            sessionBarView.ValidateReferences();
        }

        // The Toolbox panel and the Table menu close each other; the bar sits beside the open panel.
        private void BeforeToolboxOpens()
        {
            CloseTabletopPopup();
            sessionBarView?.CloseMenu();
        }

        private void BeforeTableMenuOpens()
        {
            // The open menu draws over the rules card that shares the HUD layer.
            sessionBarView?.transform.SetAsLastSibling();
            componentToolboxView?.CloseToolbox();
            CloseTabletopPopup();
        }

        // The open Toolbox panel covers the left column, so the rules card steps aside while it is open.
        private void HandleToolboxPanelOpenChanged(bool open)
        {
            sessionBarView?.SetShiftedForPanel(open);
            if (UsesTableHud) tableHudView.SetHintHidden(open); // the panel sits where the hint bar is
            if (rulesCardShown && rulesCardView != null && rulesCardView.IsAcquired)
            {
                if (open)
                {
                    rulesCardView.Hide();
                }
                else
                {
                    rulesCardView.Show();
                }
            }
        }

        private void OpenHelp()
        {
            if (interactionGuideView == null || interactionGuideView.IsGuideOpen) return;
            sessionBarView?.CloseMenu();
            interactionGuideView.transform.SetAsLastSibling();
            interactionGuideView.OpenGuide(openBook: true);
            interactionGuideView.SelectCloseButton();
        }

        public bool TryCloseHelp() => interactionGuideView != null && interactionGuideView.TryCloseGuide();

        private void EnsureTabletopPopupView()
        {
            EnsureService();
            tabletopPopupView = uiService.AcquireCached<TabletopPopupView>(
                UiPrefabIds.TabletopPopup);
            tabletopPopupView.Initialize(uiService);
            tabletopPopupView.ValidateReferences();
        }

        private void EnsureQuantityPopupView()
        {
            EnsureService();
            quantityPopupView = uiService.AcquireCached<QuantityPopupView>(
                UiPrefabIds.QuantityPopup);
            quantityPopupView.ValidateReferences();
        }

        private void EnsureCardInspectPopupView()
        {
            EnsureService();
            cardInspectPopupView = uiService.AcquireCached<CardInspectView>(
                UiPrefabIds.CardInspect);
            cardInspectPopupView.ValidateReferences();
        }

        private void EnsureActionAbilityPurchasePopupView()
        {
            EnsureService();
            actionAbilityPurchasePopupView =
                uiService.AcquireCached<ActionAbilityPurchasePopupView>(
                    UiPrefabIds.ActionAbilityPurchase);
            actionAbilityPurchasePopupView.Initialize(uiService);
            actionAbilityPurchasePopupView.ValidateReferences();
        }

        private void EnsureFocusedCardSelectionView()
        {
            EnsureService();
            focusedCardSelectionView =
                uiService.AcquireCached<FocusedCardSelectionView>(
                    UiPrefabIds.FocusedCardSelection);
            focusedCardSelectionView.Initialize(uiService);
            focusedCardSelectionView.ValidateReferences();
        }

        private void EnsureTrapFloorHudView()
        {
            EnsureService();
            trapFloorHudView = uiService.AcquireCached<TrapFloorHudView>(
                UiPrefabIds.TrapFloorHud);
            trapFloorHudView.Initialize(uiService);
            trapFloorHudView.ValidateReferences();
        }

        private void EnsureInteractionGuideView()
        {
            EnsureService();
            interactionGuideView = uiService.AcquireCached<InteractionGuideView>(
                UiPrefabIds.InteractionGuide);
            interactionGuideView.ValidateReferences();
        }

        private void ReleaseModalViews()
        {
            if (quitting) return;
            ReleaseView(contentArtPanelView);
            ReleaseView(profilePanelView);
            ReleaseView(personaPanelView);
            ReleaseView(cardEditorPanelView);
            ReleaseView(deckEditorPanelView);
            ReleaseView(gameSelectPanelView);
            if (!frontEndBackdrop) ReleaseView(frontEndView);
            ReleaseView(gameSavePanelView);
            ReleaseView(rulesSheetPanelView);
            ReleaseView(quantityPopupView);
            ReleaseView(cardInspectPopupView);
            ReleaseView(actionAbilityPurchasePopupView);
            ReleaseView(focusedCardSelectionView);
            SetModalLayerOffUnlessHandover();
        }

        // Known issue fixed (2026-10-20): stopping Play mode tears the scene down in no set order, so a panel (or a part
        // of it) can already be gone when the table closes its panels. Then nothing is released: the scene is going.
        private static bool quitting;

        /// <summary>True while Play mode stops or the game quits (the scene's objects are being destroyed).</summary>
        public static bool IsQuitting => quitting;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetQuitting()
        {
            quitting = false;
            UnityEngine.Application.quitting -= MarkQuitting;
            UnityEngine.Application.quitting += MarkQuitting;
        }

        private static void MarkQuitting() => quitting = true;

        private void ReleaseView(ReusableUiView view)
        {
            if (quitting) return;
            if (view != null && view.IsAcquired)
            {
                uiService.Release(view);
            }
        }

        /// <summary>
        /// COLLAPSE-POPUP (owner playtest, 2026-12-22: "there's no pop-up… you lagged"): true while a choice chip or the
        /// focused card popup is on screen, so a waiting choice that something else closed (a whole table from the host,
        /// another popup) can be shown again.
        /// </summary>
        public bool IsFocusedRevealOpen => IsVisible(choiceChipView) || IsVisible(focusedCardSelectionView);

        private static bool IsVisible(ReusableUiView view) =>
            view != null && view.IsAcquired && view.gameObject.activeSelf;
    }
}
