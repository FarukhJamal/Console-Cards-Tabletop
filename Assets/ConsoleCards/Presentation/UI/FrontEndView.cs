using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>The front end's screens, in the order of the Milanote user journey.</summary>
    public enum FrontEndPage
    {
        Home = 0,
        Create = 1,
        Profile = 2,
        Library = 3,
        Details = 4,
        Setup = 5,
        Players = 6,
        Review = 7,

        // MP-2: online play (FE_Lobby, FE_Room). A front end made before them has neither; it works as before.
        Lobby = 8,
        Room = 9,

        // Owner, 2026-10-29: the main menu's SETTINGS (FE_Settings: light, colours, quality, room sound). Optional:
        // a front end made before it opens the player profile there, as before.
        Settings = 10,
    }

    /// <summary>
    /// UI-2 (owner, 2026-10-24: the Milanote user journey): the front end. Main menu (PLAY, CREATE, SANDBOX), Player
    /// profile (profiles and avatar), Game library, Game details, then three setup steps (Game setup, Players,
    /// Review) and START GAME. It shows the same model and actions as the New table… window
    /// (<see cref="GameSelectModel"/>), so choosing a game, a mode or a player count works exactly as before.
    /// An authored Final UI prefab (Console Cards > UI > Apply Kit Look builds it); the parts are found by name once,
    /// when the view is first used.
    /// </summary>
    public sealed partial class FrontEndView : ReusableUiView
    {
        public const int ProfileRowCount = 4;
        public const int PlayerRowCount = 8;
        public const int BoxRowCount = 6;
        public const int GalleryThumbCount = 3;
        public const int FeatureTileCount = 3;
        private const float ProfileRowTop = 296f;
        private const float ProfileRowPitch = 109f;

        [Header("Art (set by the builder)")]
        [SerializeField] private Sprite gameEntry;
        [SerializeField] private Sprite selectedGameEntry;
        [SerializeField] private Sprite profileEntry;
        [SerializeField] private Sprite selectedProfileEntry;
        [SerializeField] private Sprite ringSprite;
        [SerializeField] private Sprite discSprite;
        [SerializeField] private Texture fallbackAvatar;
        [SerializeField] private Color activeTab = new Color(0.024f, 0.937f, 0.941f, 1f);
        [SerializeField] private Color idleTab = new Color(0.91f, 0.925f, 0.929f, 1f);
        [SerializeField, HideInInspector] private int builtVersion;

        private readonly GameObject[] pages = new GameObject[Enum.GetNames(typeof(FrontEndPage)).Length];
        private readonly List<GameEntryParts> gameEntries = new List<GameEntryParts>();
        private readonly ProfileRowParts[] profileRows = new ProfileRowParts[ProfileRowCount];
        private readonly PlayerRowParts[] playerRows = new PlayerRowParts[PlayerRowCount];
        private readonly PlayerRowParts[] reviewPlayers = new PlayerRowParts[PlayerRowCount];
        private readonly Dictionary<string, Button> buttons = new Dictionary<string, Button>();
        private readonly Dictionary<string, Text> texts = new Dictionary<string, Text>();
        private readonly Dictionary<string, GameObject> objects = new Dictionary<string, GameObject>();
        private readonly Dictionary<string, RawImage> pictures = new Dictionary<string, RawImage>();

        [Header("Application Exit")]
        [SerializeField] private GameObject exitDialog;
        [SerializeField] private Button cancelExitButton;
        [SerializeField] private Button confirmExitButton;

        [Header("Platform Guide")]
        [SerializeField] private GameObject platformGuideOverlay;
        [SerializeField] private InteractionGuideView platformGuide;

        private GameObject selectionBeforeModal;
        private bool resolved;
        private FrontEndPage page = FrontEndPage.Home;
        private GameSelectModel model;
        private GameSelectActions actions;
        private Action openGuide;
        private RectTransform libraryContent;
        private GameObject gameEntryTemplate;
        private RectTransform tabHighlight;
        private RectTransform addProfileRow;
        private string highlightTab;
        private readonly List<Image> avatarDots = new List<Image>();
        private readonly Dictionary<string, Image> detailIcons = new Dictionary<string, Image>();
        private int galleryFirst;
        private int galleryChosen;
        private string galleryGame;
        // The Players step rows (inside Viewport since FE_Players design 3, scrollable).
        private string playerRowsPath = "Pages/Players/Rows";

        private sealed class GameEntryParts
        {
            public GameObject root;
            public Button button;
            public Image plate;
            public RawImage picture;
            public Text name;
            public Text detail;
            public Text players;
        }

        private sealed class ProfileRowParts
        {
            public GameObject root;
            public Button button;
            public RawImage avatar;
            public Text small;
            public Text name;
        }

        private sealed class PlayerRowParts
        {
            public GameObject root;
            public Text badge;
            public Image badgePlate;
            public RawImage avatar;
            public Text name;
            public Text controller;
            public Image dot;
            public Image pawn;
        }

        public FrontEndPage Page => page;

        /// <summary>The builder's version this prefab was made with (an older one is built again).</summary>
        public int BuiltVersion => builtVersion;

        public void ValidateReferences() => Resolve();

        /// <summary>Shows the front end with the New table… model; <paramref name="guide"/> opens the help.</summary>
        public void Bind(GameSelectModel selectModel, GameSelectActions selectActions, Action guide)
        {
            RequireAcquired();
            Resolve();
            if (model == null) StartFadeIn(); // SMOOTH-1: the front end fades in over the table instead of cutting to it
            model = selectModel ?? throw new ArgumentNullException(nameof(selectModel));
            actions = selectActions ?? throw new ArgumentNullException(nameof(selectActions));
            openGuide = guide;
            ShowBackdropOnly(false);
            if (model.OpenAt.HasValue)
            {
                page = model.OpenAt.Value;
                ResetRoomGamePickerOnEntry(page);
            }
            if (page >= FrontEndPage.Details && page <= FrontEndPage.Review && model.IsEmptyTable) page = FrontEndPage.Library;
            if (pages[(int)page] == null) page = FrontEndPage.Home; // an online screen this front end does not have
            BindButtons();
            Render();
        }

        public override void Unbind()
        {
            embeddedSettings?.RequestBack();
            ClearAuthoredNavigation();
            authoredGameSheet?.ResetSelection();
            ShowSwitch(false);
            profileCaller = settingsCaller = FrontEndPage.Home;
            choosingRoomGame = false;
            foreach (Button button in buttons.Values)
            {
                if (button != null) button.onClick.RemoveAllListeners();
            }

            for (int i = 0; i < gameEntries.Count; i++) gameEntries[i].button.onClick.RemoveAllListeners();
            for (int i = 0; i < boardTiles.Count; i++) boardTiles[i].button.onClick.RemoveAllListeners();
            for (int i = 0; i < profileRows.Length; i++)
            {
                if (profileRows[i] != null && profileRows[i].button != null) profileRows[i].button.onClick.RemoveAllListeners();
            }

            ClearModal();
            SetAuthoringChrome(false);
            selectionBeforeModal = null;
            model = null;
            actions = null;
            openGuide = null;
        }

        /// <summary>Goes to a screen (BACK, CONTINUE, the tabs).</summary>
        public void Go(FrontEndPage target)
        {
            if (model == null) return;
            if (pages[(int)target] == null)
            {
                SetText("Status", "The online screens are not in the front end yet: run Console Cards > UI > Apply Kit Look (UI-1).");
                return;
            }

            CloseOpenModal();
            if (page == FrontEndPage.Profile && target != FrontEndPage.Profile)
                embeddedSettings?.RequestBack();
            if (page == FrontEndPage.Library && target == FrontEndPage.Details)
                authoredGameSheet?.ResetSelection();
            ResetRoomGamePickerOnEntry(target);
            page = target;
            ShowSwitch(false); // PROFILE-2: the switch list closes when the screen changes
            Render();
        }

        /// <summary>
        /// CREATE's editors can keep the shared navigation above the editor and the background below it.
        /// </summary>
        public void ShowBackdropOnly(bool backdrop, bool showAuthoringChrome = false, bool showBackground = true)
        {
            if (backdrop)
            {
                CloseOpenModal();
                ShowSwitch(false);
                embeddedSettings?.RequestBack();
            }
            backdropOnly = backdrop;
            showAuthoringBackground = showBackground;
            SetAuthoringChrome(backdrop && showAuthoringChrome);
            if (backdrop && gameSheetBackdrop != null) gameSheetBackdrop.color = defaultBackdropColour;
            if (authoredNavbar != null) authoredNavbar.gameObject.SetActive(!backdrop || authoringChrome);
            else SetActive("TopBar", !backdrop);
            SetActive("Pages", !backdrop && !SettingsOnTop);
            SetActive("Status", !backdrop);
            SetActive("Background", showBackground);
            UpdateOnlineProfileBackdrop();
        }

        private void UpdateOnlineProfileBackdrop()
        {
            bool showPage = !backdropOnly && !SettingsOnTop;
            bool showJoinLobby = showPage && HasRevisedOnline && page == FrontEndPage.Lobby && !showCreateLobby;
            SetActive("Background/Picture/JoinLobbyBackdrop", showJoinLobby);
            SetActive("Background/Picture/OnlineProfileShade", showPage && !showJoinLobby &&
                (HasRevisedOnline && IsOnlinePage(page) || HasRevisedProfile && page == FrontEndPage.Profile));
            authoredNavbar?.ShowSettingsSelected(SettingsOnTop, showJoinLobby);
        }

        private Image gameSheetBackdrop;
        private Color defaultBackdropColour;
        private bool backdropOnly;
        private bool authoringChrome;
        private bool showAuthoringBackground;
        private int authoringOverlayClosedFrame = -1;
        internal bool AuthoringOverlayOwnsEscape => authoringChrome &&
            (OpenModal != null || SwitchOpen || SettingsOnTop || authoringOverlayClosedFrame == Time.frameCount);

        private void SetAuthoringChrome(bool shown)
        {
            if (authoringChrome == shown || authoredNavbar == null) return;
            authoringChrome = shown;
            int sortingOrder = GetComponentInParent<Canvas>().sortingOrder;
            SetOverlayCanvas(authoredNavbar.gameObject, shown, sortingOrder + 2);
            authoredNavbar.SetAuthoringMode(shown);
        }

        private void RefreshAuthoringLayer()
        {
            if (!authoringChrome) return;
            bool hasModal = OpenModal != null;
            bool aboveEditor = hasModal || SettingsOnTop;
            if (aboveEditor) transform.SetAsLastSibling();
            else transform.SetAsFirstSibling();
            SetActive("Background", showAuthoringBackground && !aboveEditor);
            authoredNavbar.gameObject.SetActive(!hasModal);
        }

        private static void SetOverlayCanvas(GameObject root, bool shown, int order)
        {
            if (root == null) return;
            Canvas canvas = root.GetComponent<Canvas>();
            GraphicRaycaster raycaster = root.GetComponent<GraphicRaycaster>();
            if (shown)
            {
                if (canvas == null) canvas = root.AddComponent<Canvas>();
                if (raycaster == null) raycaster = root.AddComponent<GraphicRaycaster>();
                canvas.overrideSorting = true;
                canvas.sortingOrder = order;
            }
            // Graphics stay registered with the nested Canvas after returning to Create.
            if (canvas != null) canvas.overrideSorting = shown;
        }
        private bool libraryAfterLeavingRoom;
        private bool choosingRoomGame;

        private void OpenRoomGamePicker()
        {
            if (!InOnlineRoom || !model.Online.IsHost) return;
            choosingRoomGame = true;
            Go(FrontEndPage.Library);
        }

        private void ResetRoomGamePickerOnEntry(FrontEndPage target)
        {
            if (target == FrontEndPage.Home || target == FrontEndPage.Create || IsOnlinePage(target))
                choosingRoomGame = false;
        }

        // Owner, 2026-10-26: leaving the game's window (Esc to free the mouse, clicking another window) must never
        // take the player to the table. Esc counts only while the game has focus, and not just after it comes back.
        private int ignoreEscapeUntilFrame;

        private void OnApplicationFocus(bool hasFocus)
        {
            ignoreEscapeUntilFrame = Time.frameCount + 2;
        }

        // SMOOTH-1 (owner, 2026-10-31): a quarter-second fade when the front end opens (leaving a game, the first menu).
        private const float FadeInSeconds = 0.25f;
        [SerializeField] private CanvasGroup fadeGroup;
        private float fadeElapsed = -1f;

        private void StartFadeIn()
        {
            if (fadeGroup == null) fadeGroup = GetComponent<CanvasGroup>();
            if (fadeGroup == null) return; // Legacy prefabs without a group open without a fade.
            fadeGroup.alpha = 0f;
            fadeElapsed = 0f;
        }

        private void UpdateFadeIn()
        {
            if (fadeElapsed < 0f || fadeGroup == null) return;
            fadeElapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(fadeElapsed / FadeInSeconds);
            fadeGroup.alpha = t * t * (3f - (2f * t));
            if (t >= 1f) fadeElapsed = -1f;
        }

        private void Update()
        {
            UpdateFadeIn();
            if (model == null || (backdropOnly && !authoringChrome)) return;
            Keyboard keyboard = Keyboard.current;
            bool escape = keyboard != null && keyboard.escapeKey.wasPressedThisFrame
                && UnityEngine.Application.isFocused && Time.frameCount > ignoreEscapeUntilFrame;
            if (escape && AuthoringOverlayOwnsEscape) authoringOverlayClosedFrame = Time.frameCount;
            if (OpenModal != null)
            {
                if (escape) CloseOpenModal();
                return;
            }

            if (escape && SwitchOpen)
            {
                ShowSwitch(false);
                return;
            }

            if (SettingsOnTop)
            {
                if (escape) BackFromMountedSettings();
                return;
            }

            if (backdropOnly) return;
            if (highlightTab != null) PlaceHighlight();
            UpdateBoard(); // boards 1–3: a click on a Library tile opens its sheet a moment later
            if (escape) Back();
        }

        private void OpenExitConfirmation()
        {
            if (actions?.Exit == null) return;
            if (exitDialog == null)
            {
                actions.Exit(); // Compatibility with the older front-end prefab.
                return;
            }

            if (OpenModal != null) return;
            OpenFrontEndModal(exitDialog);
            cancelExitButton.Select();
        }

        private void OpenPlatformGuide()
        {
            if (platformGuideOverlay == null)
            {
                openGuide?.Invoke();
                return;
            }

            if (OpenModal != null) return;
            OpenFrontEndModal(platformGuideOverlay);
            platformGuide.Acquire();
            platformGuide.Bind();
            platformGuide.SetStripVisible(false);
            platformGuide.Show();
            platformGuide.OpenGuide(CloseOpenModal, openBook: true);
            platformGuide.SelectCloseButton();
        }

        private GameObject OpenModal =>
            exitDialog != null && exitDialog.activeSelf ? exitDialog :
            platformGuideOverlay != null && platformGuideOverlay.activeSelf ? platformGuideOverlay :
            editGamesSheet != null && editGamesSheet.activeSelf ? editGamesSheet : null;

        private void OpenFrontEndModal(GameObject overlay)
        {
            ShowSwitch(false);
            sheetPending = false;
            clickedTile = null;
            EventSystem input = EventSystem.current;
            selectionBeforeModal = input != null ? input.currentSelectedGameObject : null;
            overlay.SetActive(true);
            RefreshAuthoringLayer();
        }

        private void CloseOpenModal()
        {
            if (OpenModal == null) return;
            ClearModal();
            if (EventSystem.current != null)
                EventSystem.current.SetSelectedGameObject(selectionBeforeModal);
            selectionBeforeModal = null;
        }

        private void ClearModal()
        {
            ClearCreateModal();
            if (platformGuide != null && platformGuide.IsAcquired) platformGuide.Release();
            if (platformGuideOverlay != null) platformGuideOverlay.SetActive(false);
            if (exitDialog != null) exitDialog.SetActive(false);
            RefreshAuthoringLayer();
        }

        private void ConfirmExit()
        {
            if (exitDialog == null || !exitDialog.activeSelf) return;
            CloseOpenModal();
            actions?.Exit?.Invoke();
        }

        private void Back()
        {
            switch (page)
            {
                case FrontEndPage.Home:
                    break; // owner, 2026-10-26: the main menu is the first screen; the table is reached with TABLE
                case FrontEndPage.Create:
                    Go(FrontEndPage.Home);
                    break;
                case FrontEndPage.Profile:
                    if (embeddedSettings != null && !SettingsOnTop)
                    {
                        page = profileCaller;
                        Render();
                        ShowMountedSettings();
                    }
                    else Go(profileCaller);
                    break;
                case FrontEndPage.Settings:
                    Go(settingsCaller);
                    break;
                case FrontEndPage.Lobby:
                    Go(HasBoardOnline ? FrontEndPage.Library : FrontEndPage.Profile);
                    break;
                case FrontEndPage.Room:
                    if (CanGoBackToTable) actions?.BackToTable?.Invoke(); // N1: during a game, Esc goes back to the table
                    break; // LEAVE leaves the room; Esc does not
                case FrontEndPage.Library:
                    if (choosingRoomGame) Go(InOnlineRoom ? FrontEndPage.Room : FrontEndPage.Lobby);
                    else Go(HasBoardLibrary ? FrontEndPage.Home : PlayPage);
                    break;
                default:
                    Go(page - 1);
                    break;
            }
        }

        // ---------- Wiring ----------

        private void BindButtons()
        {
            ClearAuthoredNavigation();
            foreach (Button button in buttons.Values)
            {
                if (button != null) button.onClick.RemoveAllListeners();
            }

            BindAuthoredNavigation();
            if (authoredNavbar == null)
            {
                On("TopBar/Tabs/Play", () => Go(PlayPage));
                On("TopBar/Tabs/Create", () => Go(FrontEndPage.Create));
                On("TopBar/Tabs/Sandbox", () => actions?.Sandbox?.Invoke());
                On("TopBar/Right/Guide", OpenPlatformGuide);
                On("TopBar/Right/Settings", OpenSettings);
                On("TopBar/Right/Table", () => actions?.Close?.Invoke());
                On("TopBar/Right/Exit", OpenExitConfirmation);
            }
            if (exitDialog != null)
            {
                cancelExitButton.onClick.AddListener(CloseOpenModal);
                confirmExitButton.onClick.AddListener(ConfirmExit);
            }

            if (authoredHome == null)
            {
                On("Pages/Home/Menu/Play", () => Go(PlayPage));
                On("Pages/Home/Menu/Create", () => Go(FrontEndPage.Create));
                On("Pages/Home/Menu/Sandbox", () => actions?.Sandbox?.Invoke());
            }

            On("Pages/Create/Menu/CardArt", () => actions?.OpenCardArt?.Invoke());
            On("Pages/Create/Menu/CardEditor", () => actions?.OpenCardEditor?.Invoke());
            On("Pages/Create/Menu/DeckEditor", () => actions?.OpenDeckEditor?.Invoke());
            On("Pages/Create/Menu/Table", () => actions?.OpenTableTools?.Invoke());
            if (createBack == null) On("Pages/Create/Back", Back);

            On("Pages/Profile/Panel/Active", () => actions?.OpenProfile?.Invoke());
            On("Pages/Profile/Panel/Active/NameBox", () => actions?.OpenProfile?.Invoke());
            On("Pages/Profile/Panel/Active/Customize", Customize);
            On("Pages/Profile/Panel/Add", () => actions?.OpenProfile?.Invoke());
            On("Pages/Profile/Avatar/Previous", () => actions?.CycleAvatar?.Invoke(-1));
            On("Pages/Profile/Avatar/Next", () => actions?.CycleAvatar?.Invoke(1));
            if (profileBack == null) On("Pages/Profile/Back", Back);
            On("Pages/Profile/Continue", () => Go(FrontEndPage.Library));

            if (libraryBack == null) On("Pages/Library/Back", Back);
            On("Pages/Library/Select", SelectFromLibrary);

            if (detailsBack == null) On("Pages/Details/Back", Back);
            if (authoredGameSheet == null) On("Pages/Details/Start", () =>
            {
                if (HasBoardSheet) actions?.Start?.Invoke(); // board 3: the sheet has the whole setup
                else Go(FrontEndPage.Setup);
            });
            for (int i = 0; i < PlayerRowCount; i++)
            {
                int seat = i;
                On(playerRowsPath + "/Row" + i + "/PawnBox/Previous", () => actions?.CycleSeatColour?.Invoke(seat, -1));
                On(playerRowsPath + "/Row" + i + "/PawnBox/Next", () => actions?.CycleSeatColour?.Invoke(seat, 1));
            }

            On("Pages/Details/Media/Previous", () => StepGallery(-1));
            On("Pages/Details/Media/Next", () => StepGallery(1));
            for (int i = 0; i < GalleryThumbCount; i++)
            {
                int thumb = i;
                On("Pages/Details/Media/Thumb" + i, () => ChooseThumb(thumb));
            }

            On("Pages/Setup/Back", () => Go(FrontEndPage.Details));
            Picker("Pages/Setup/Options/Column/Mode", step => actions?.CycleMode?.Invoke(step));
            Picker("Pages/Setup/Options/Column/Players", step => actions?.CyclePlayers?.Invoke(step));
            Picker("Pages/Setup/Options/Column/WinMode", step => actions?.CycleWinMode?.Invoke(step));
            Picker("Pages/Setup/Options/Column/Turns", step => actions?.CycleTurns?.Invoke(step));
            Picker("Pages/Setup/Options/Column/Deck", step => actions?.CycleDeck?.Invoke(step));
            On("Pages/Setup/Continue", () => Go(FrontEndPage.Players));

            On("Pages/Players/Back", () => Go(FrontEndPage.Setup));
            On(playerRowsPath + "/AddRow/Add", () => actions?.CyclePlayers?.Invoke(1));
            On(playerRowsPath + "/AddRow/Remove", () => actions?.CyclePlayers?.Invoke(-1));
            On("Pages/Players/Continue", () => Go(FrontEndPage.Review));

            On("Pages/Review/Back", () => Go(FrontEndPage.Players));
            On("Pages/Review/Settings/Edit", () => Go(FrontEndPage.Setup));
            On("Pages/Review/Players/Edit", () => Go(FrontEndPage.Players));
            On("Pages/Review/Start", () => actions?.Start?.Invoke());
            BindOnlineButtons(); // MP-2
            BindSettingsButtons();
            BindCreateButtons(); // CREATE (board 4)
            BindBoardButtons(); // boards 1–3
            BindOnlineBoard(); // board 2b
        }

        private void On(string path, Action click)
        {
            if (buttons.TryGetValue(path, out Button button) && button != null) button.onClick.AddListener(() => click());
        }

        private void Picker(string row, Action<int> cycle)
        {
            On(row + "/Picker/Previous", () => cycle(-1));
            On(row + "/Picker/Next", () => cycle(1));
        }

        // CUSTOMIZE AVATAR: the character customizer when the game has one, else the next avatar picture.
        private void Customize()
        {
            if (actions?.Customize != null) actions.Customize();
            else actions?.CycleAvatar?.Invoke(1);
        }

        private void SelectFromLibrary()
        {
            if (model == null) return;
            if (model.IsEmptyTable) actions?.Start?.Invoke(); // the Empty Table needs no setup
            else Go(FrontEndPage.Details);
        }

        // ---------- Drawing ----------

        private void Render()
        {
            if (model == null) return;
            if (libraryAfterLeavingRoom && !InOnlineRoom)
            {
                libraryAfterLeavingRoom = false;
                choosingRoomGame = false;
                page = FrontEndPage.Library; // ON THIS COMPUTER pressed twice in a room: the room is left, now the games
            }

            for (int i = 0; i < pages.Length; i++)
            {
                if (pages[i] != null) pages[i].SetActive(i == (int)page);
            }

            // BRAND-2 (owner, 2026-10-31: "that background image everywhere on the menus"): behind every screen.
            SetActive("Background/Picture", true);
            UpdateOnlineProfileBackdrop();
            if (gameSheetBackdrop != null)
                gameSheetBackdrop.color = page == FrontEndPage.Details && !backdropOnly
                    ? defaultBackdropColour * authoredGameSheet.BackdropTint : defaultBackdropColour;
            bool stepped = page >= FrontEndPage.Setup && page <= FrontEndPage.Review;
            SetActive("Pages/Stepper", stepped);
            if (stepped) RenderStepper();
            RenderTabs();
            SetText("Status", model.Status);
            // QA Q13: the online board has its own status line; the front end's one sat on top of it.
            if (!backdropOnly) SetActive("Status", !(HasBoardOnline && IsOnlinePage(page)));
            switch (page)
            {
                case FrontEndPage.Home:
                    RenderBoardHome();
                    break;
                case FrontEndPage.Profile:
                    if (HasBoardProfile) RenderProfileBoard(); // PROFILE-2: board 19
                    else RenderProfile();
                    break;
                case FrontEndPage.Library:
                    if (HasBoardLibrary) RenderBoardLibrary();
                    else RenderLibrary();
                    break;
                case FrontEndPage.Details:
                    if (HasBoardSheet) RenderBoardSheet();
                    else RenderDetails();
                    break;
                case FrontEndPage.Setup:
                    RenderSetup();
                    break;
                case FrontEndPage.Players:
                    RenderStepTitle("Players");
                    RenderPlayersIntro();
                    RenderPlayers(playerRows);
                    SetActive(playerRowsPath + "/AddRow", model.CanChangePlayers);
                    break;
                case FrontEndPage.Review:
                    RenderReview();
                    break;
                case FrontEndPage.Lobby:
                    if (HasBoardOnline) RenderOnlineBoard();
                    else RenderLobby();
                    break;
                case FrontEndPage.Room:
                    if (HasBoardOnline) RenderOnlineBoard();
                    else RenderRoom();
                    break;
                case FrontEndPage.Settings:
                    RenderSettings();
                    break;
                case FrontEndPage.Create:
                    RenderCreate();
                    break;
            }
        }

        private void RenderStepper()
        {
            int current = (int)page - (int)FrontEndPage.Setup;
            for (int step = 0; step < 3; step++)
            {
                bool now = step == current;
                string at = "Pages/Stepper/Step" + step;
                Transform circle = transform.Find(at + "/Circle");
                Image image = circle != null ? circle.GetComponent<Image>() : null;
                if (image != null)
                {
                    image.sprite = now && discSprite != null ? discSprite : ringSprite != null ? ringSprite : image.sprite;
                    image.color = now ? activeTab : idleTab;
                }

                Tint(at + "/Circle/Number", now ? new Color(0.086f, 0.098f, 0.102f, 1f) : idleTab);
                Tint(at + "/Label", now ? activeTab : idleTab);
            }
        }

        private void RenderTabs()
        {
            if (authoredNavbar != null)
            {
                authoredNavbar.RenderPlayer(model.ProfileName, model.AvatarPicture);
                if (SwitchOpen) RenderSwitch();
                return;
            }

            string active = page == FrontEndPage.Create ? "Create" : "Play";
            foreach (string tab in new[] { "Play", "Create", "Sandbox" })
            {
                Tint("TopBar/Tabs/" + tab + "/Label", tab == active ? activeTab : idleTab);
            }

            // Placed on the next frame the view is shown: while it is being bound it is still hidden, and hidden tabs
            // are not laid out (the underline sat left of PLAY on the first show).
            highlightTab = "TopBar/Tabs/" + active;
            if (isActiveAndEnabled) PlaceHighlight();
            RenderBoardTabs();
        }

        private void PlaceHighlight()
        {
            if (tabHighlight == null || !buttons.TryGetValue(highlightTab, out Button tabButton) || tabButton == null) return;
            RectTransform tabs = (RectTransform)tabHighlight.parent;
            LayoutRebuilder.ForceRebuildLayoutImmediate(tabs);
            RectTransform tabRect = (RectTransform)tabButton.transform;
            tabHighlight.anchoredPosition = new Vector2(tabRect.localPosition.x, tabHighlight.anchoredPosition.y);
            // Board top bar (no layout): the underline is as wide as its tab.
            if (tabHighlight.GetComponent<LayoutElement>() == null)
            {
                tabHighlight.sizeDelta = new Vector2(tabRect.rect.width, tabHighlight.sizeDelta.y);
            }

            highlightTab = null;
        }

        private void RenderProfile()
        {
            IReadOnlyList<ProfileRowModel> profiles = model.Profiles;
            // The profile playing now (first in the list) fills the cyan row.
            ProfileRowParts active = profileRows[0];
            if (profiles.Count > 0)
            {
                active.small.text = "PLAYER 1  ·  PLAYING NOW";
                active.name.text = profiles[0].Name;
            }

            ShowAvatar(active.avatar, model.AvatarPicture, activeTab);
            SetText("Pages/Profile/Panel/Active/Customize/Label",
                string.IsNullOrEmpty(model.AvatarName) ? "CUSTOMIZE AVATAR" : "CUSTOMIZE AVATAR  ·  " + Upper(model.AvatarName));

            int others = 0;
            for (int i = 1; i < profileRows.Length; i++)
            {
                ProfileRowParts row = profileRows[i];
                bool shown = i < profiles.Count;
                row.root.SetActive(shown);
                row.button.onClick.RemoveAllListeners();
                if (!shown) continue;
                others++;
                ProfileRowModel profile = profiles[i];
                row.small.text = $"PLAYER {i + 1}";
                row.name.text = Upper(profile.Name);
                ShowAvatar(row.avatar, null, idleTab);
                string id = profile.Id;
                row.button.onClick.AddListener(() => actions?.PlayAs?.Invoke(id));
            }

            if (addProfileRow != null)
            {
                bool room = others < ProfileRowCount - 1;
                addProfileRow.gameObject.SetActive(room);
                if (room) addProfileRow.anchoredPosition = new Vector2(addProfileRow.anchoredPosition.x, -(ProfileRowTop + others * ProfileRowPitch));
            }

            SetText("Pages/Profile/Avatar/Name", Upper(model.ProfileName));
            ShowAvatar(Picture("Pages/Profile/Avatar/Picture"), model.AvatarPicture != null ? model.AvatarPicture : fallbackAvatar, idleTab);
            SetText("Pages/Profile/Avatar/AvatarName", model.AvatarName);
            ShowAvatarDots();
            SetActive("Pages/Profile/Avatar/Previous", model.CanChangeAvatar);
            SetActive("Pages/Profile/Avatar/Next", model.CanChangeAvatar);
        }

        // The page dots under the avatar: one per avatar (copies of the prefab's first dot are added when there are more
        // avatars than dots, up to MaxAvatarDots), the current one cyan; each arrow click moves it one dot.
        private const int MaxAvatarDots = 12;

        private void ShowAvatarDots()
        {
            if (avatarDots.Count == 0) return;
            int count = Mathf.Clamp(model.AvatarCount, 1, MaxAvatarDots);
            while (avatarDots.Count < count)
            {
                Image copy = Instantiate(avatarDots[0], avatarDots[0].transform.parent, false);
                copy.name = "Dot" + avatarDots.Count;
                avatarDots.Add(copy);
            }

            int current = model.AvatarCount <= MaxAvatarDots
                ? model.AvatarIndex
                : model.AvatarIndex * MaxAvatarDots / model.AvatarCount;
            for (int i = 0; i < avatarDots.Count; i++)
            {
                Image dot = avatarDots[i];
                bool visible = i < count;
                if (dot.gameObject.activeSelf != visible) dot.gameObject.SetActive(visible);
                dot.color = i == current ? activeTab : new Color(idleTab.r, idleTab.g, idleTab.b, 0.35f);
            }
        }

        private void RenderLibrary()
        {
            IReadOnlyList<CardEditorRowModel> games = model.Games;
            while (gameEntries.Count < games.Count) gameEntries.Add(NewGameEntry());
            for (int i = 0; i < gameEntries.Count; i++)
            {
                GameEntryParts entry = gameEntries[i];
                bool shown = i < games.Count;
                entry.root.SetActive(shown);
                entry.button.onClick.RemoveAllListeners();
                if (!shown) continue;
                CardEditorRowModel game = games[i];
                entry.name.text = Upper(game.Name);
                SplitDetail(game.Detail, out string players, out string rest);
                entry.detail.text = rest;
                entry.players.text = players;
                entry.picture.texture = game.Thumbnail;
                entry.picture.color = game.Thumbnail != null ? Color.white : new Color(1f, 1f, 1f, 0.06f);
                entry.plate.sprite = game.IsSelected ? selectedGameEntry : gameEntry;
                string id = game.Id;
                entry.button.onClick.AddListener(() => actions?.SelectGame?.Invoke(id));
            }

            SetText("Pages/Library/Detail/Name", Upper(model.GameName));
            SetText("Pages/Library/Detail/Text", model.Rules);
            ShowPicture(Picture("Pages/Library/Detail/Picture"), model.Picture);
            SplitDetail(model.Detail, out string count, out string modes);
            Stat("Pages/Library/Detail/Stats/Cell0", count.Replace(" players", string.Empty), "PLAYERS");
            Stat("Pages/Library/Detail/Stats/Cell1", model.ShowMode ? model.ModeName : "Free", model.ShowMode ? "MODE" : "PLAY");
            Stat("Pages/Library/Detail/Stats/Cell2", "CONSOLE", "CONTROLLER CARDS");
            SetText("Pages/Library/Select/Label", model.IsEmptyTable ? "START EMPTY TABLE" : "SELECT " + Upper(model.GameName));
            SetInteractable("Pages/Library/Select", model.CanStart || !model.IsEmptyTable);
        }

        private void RenderDetails()
        {
            SetText("Pages/Details/Title", Upper(model.GameName));
            SplitDetail(model.Detail, out string count, out string modes);
            SetText("Pages/Details/Tagline", Spaced(Upper(modes.Length > 0 ? modes : count)));
            SetText("Pages/Details/Text", model.Rules);
            SetText("Pages/Details/Stats/Cell0/Label", model.PlayersText.Length > 0 ? model.PlayersText : count);
            SetText("Pages/Details/Stats/Cell1/Label", model.ShowMode ? model.ModeName : "Free play");
            SetText("Pages/Details/Stats/Cell2/Label", model.ShowWinMode ? model.WinModeText : "Tabletop");
            RenderBox();
            RenderGallery();
            RenderFeatures();
            SetText("Pages/Details/Start/Line", $"Configure your {model.GameName} session.");
            SetInteractable("Pages/Details/Start", model.CanStart);
        }

        private void RenderSetup()
        {
            RenderStepTitle("Setup");
            Row("Pages/Setup/Options/Column/Mode", model.ShowMode, model.ModeName, model.CanChangeMode);
            Row("Pages/Setup/Options/Column/Players", model.ShowPlayers, model.PlayersText, model.CanChangePlayers);
            Row("Pages/Setup/Options/Column/WinMode", model.ShowWinMode, model.WinModeText, model.ShowWinMode);
            Row("Pages/Setup/Options/Column/Turns", model.ShowTurns, model.TurnsText, model.ShowTurns);
            Row("Pages/Setup/Options/Column/Deck", true, DeckShort(), model.CanChangeDeck);
            SetText("Pages/Setup/Options/Column/Deck/Hint", model.DeckDetail.Length > 0 ? model.DeckDetail : "Choose the card set to use.");
            Summary("Pages/Setup/Summary/Rows/Row");
            SetInteractable("Pages/Setup/Continue", model.CanStart);
        }

        private void RenderReview()
        {
            RenderStepTitle("Review");
            Summary("Pages/Review/Settings/Grid/Cell", true);
            RenderPlayers(reviewPlayers);
            RenderComponents();
            SetText("Pages/Review/Start/Line", $"Load {model.GameName} and begin playing.");
            SetInteractable("Pages/Review/Start", model.CanStart);
        }

        private void RenderStepTitle(string name)
        {
            SetText("Pages/" + name + "/Title", Upper(model.GameName));
            ShowPicture(Picture("Pages/" + name + "/Thumb"), model.Picture);
        }

        // Mode, Players, Win mode, Turns, Deck (setup order) or Mode, Players, Win mode, Deck, Turns (review grid).
        private void Summary(string prefix, bool reviewOrder = false)
        {
            string[] values = reviewOrder
                ? new[] { model.ModeName, model.PlayersText, model.WinModeText, DeckShort(), model.TurnsText }
                : new[] { model.ModeName, model.PlayersText, model.WinModeText, model.TurnsText, DeckShort() };
            bool[] shown = reviewOrder
                ? new[] { model.ShowMode, model.ShowPlayers, model.ShowWinMode, true, model.ShowTurns }
                : new[] { model.ShowMode, model.ShowPlayers, model.ShowWinMode, model.ShowTurns, true };
            for (int i = 0; i < values.Length; i++)
            {
                SetActive(prefix + i, shown[i]);
                SetText(prefix + i + "/Value", values[i]);
            }
        }

        private string DeckShort() => model.DeckName.Length > 0 ? model.DeckName : model.Deck;

        // COMPONENTS IN TABLE: the same items as IN THE BOX, side by side; the deck line when there are none.
        private void RenderComponents()
        {
            IReadOnlyList<FrontEndBoxItem> items = model.BoxItems;
            bool listed = transform.Find("Pages/Review/Components/Items") != null;
            for (int i = 0; i < BoxRowCount; i++)
            {
                string item = "Pages/Review/Components/Items/Item" + i;
                bool shown = i < items.Count;
                SetActive(item, shown);
                if (!shown) continue;
                SetText(item + "/Label", items[i].Label);
                SetText(item + "/Count", "x " + items[i].Count);
                ShowIcon(item + "/Icon", items[i].Icon);
            }

            SetActive("Pages/Review/Components/Text", items.Count == 0 || !listed);
            SetText("Pages/Review/Components/Text", model.Deck);
        }

        private void RenderPlayers(PlayerRowParts[] rows)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                PlayerRowParts row = rows[i];
                if (row == null) continue;
                bool shown = i < model.PlayerCount;
                row.root.SetActive(shown);
                if (!shown) continue;
                Color colour = i < model.PlayerColors.Count ? model.PlayerColors[i] : Color.grey;
                string colourName = i < model.PlayerColorNames.Count ? model.PlayerColorNames[i] : string.Empty;
                if (row.badge != null) row.badge.text = "P" + (i + 1);
                if (row.badgePlate != null) row.badgePlate.color = colour;
                if (row.name != null)
                {
                    row.name.text = i < model.PlayerNames.Count ? model.PlayerNames[i] : $"Player {i + 1}";
                    FitText.Shrink(row.name); // NAME-LIMIT (owner, 2026-11-26)
                }
                if (row.controller != null) row.controller.text = row.pawn != null ? "Controller: " + colourName : colourName;
                if (row.dot != null) row.dot.color = colour;
                if (row.pawn != null) row.pawn.color = colour;
                if (rows == playerRows)
                {
                    SetInteractable(playerRowsPath + "/Row" + i + "/PawnBox/Previous", model.CanChangeColours);
                    SetInteractable(playerRowsPath + "/Row" + i + "/PawnBox/Next", model.CanChangeColours);
                }
                if (row.avatar != null) ShowAvatar(row.avatar, i == 0 ? model.AvatarPicture : null, colour);
            }
        }

        private void Row(string path, bool shown, string value, bool canChange)
        {
            SetActive(path, shown);
            if (!shown) return;
            SetText(path + "/Picker/Value", value);
            SetInteractable(path + "/Picker/Previous", canChange);
            SetInteractable(path + "/Picker/Next", canChange);
        }

        private void Stat(string cell, string value, string label)
        {
            SetText(cell + "/Words/Value", value);
            SetText(cell + "/Words/Label", label);
        }

        // "2–4 players · 3 modes" → "2–4 players" and "3 modes".
        private static void SplitDetail(string detail, out string first, out string rest)
        {
            detail = detail ?? string.Empty;
            int dot = detail.IndexOf(" · ", StringComparison.Ordinal);
            first = dot < 0 ? detail : detail.Substring(0, dot);
            rest = dot < 0 ? string.Empty : detail.Substring(dot + 3);
        }

        private static string Spaced(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            char[] letters = new char[text.Length * 2 - 1];
            for (int i = 0; i < text.Length; i++)
            {
                letters[i * 2] = text[i];
                if (i < text.Length - 1) letters[i * 2 + 1] = ' ';
            }

            return new string(letters);
        }

        // ---------- Parts ----------

        private void Resolve()
        {
            if (resolved) return;
            if (exitDialog != null && (cancelExitButton == null || confirmExitButton == null))
                throw new InvalidOperationException("FrontEndView requires both authored Exit dialog buttons.");
            if (platformGuideOverlay != null)
            {
                if (platformGuide == null)
                    throw new InvalidOperationException("FrontEndView requires its authored Platform Guide view.");
                platformGuide.ValidateReferences();
            }
            string[] names = Enum.GetNames(typeof(FrontEndPage));
            for (int i = 0; i < names.Length; i++)
            {
                // MP-2: the online screens are optional (a front end made before them works without them).
                bool isOptional = IsOnlinePage((FrontEndPage)i) || (FrontEndPage)i == FrontEndPage.Settings;
                Transform optional = isOptional ? transform.Find("Pages/" + names[i]) : null;
                pages[i] = isOptional ? (optional != null ? optional.gameObject : null) : Require("Pages/" + names[i]).gameObject;
            }

            authoredGameSheet = pages[(int)FrontEndPage.Details].GetComponent<FrontEndGameSheetView>();
            authoredGameSheet?.ValidateReferences();
            if (authoredGameSheet != null)
            {
                gameSheetBackdrop = Find("Background/Picture")?.GetComponent<Image>();
                if (gameSheetBackdrop != null) defaultBackdropColour = gameSheetBackdrop.color;
            }
            foreach (Button button in GetComponentsInChildren<Button>(true))
            {
                if (platformGuide != null && button.transform.IsChildOf(platformGuide.transform)) continue;
                if (authoredNavbar != null && button.transform.IsChildOf(authoredNavbar.transform)) continue;
                if (authoredHome != null && button.transform.IsChildOf(authoredHome.transform)) continue;
                string path = PathOf(button.transform);
                if (!buttons.ContainsKey(path)) buttons.Add(path, button);
            }

            foreach (Text text in GetComponentsInChildren<Text>(true))
            {
                string path = PathOf(text.transform);
                if (!texts.ContainsKey(path)) texts.Add(path, text);
            }

            foreach (RawImage picture in GetComponentsInChildren<RawImage>(true))
            {
                string path = PathOf(picture.transform);
                if (!pictures.ContainsKey(path)) pictures.Add(path, picture);
            }

            libraryContent = (RectTransform)Require("Pages/Library/List/Viewport/Content");
            gameEntryTemplate = Require("Pages/Library/List/Viewport/Content/Template").gameObject;
            gameEntryTemplate.SetActive(false);
            authoredHome?.ValidateReferences();
            authoredNavbar?.ValidateReferences();
            if (authoredNavbar == null) tabHighlight = Find("TopBar/Tabs/Highlight") as RectTransform;
            if (!HasBoardProfile) ResolveOldProfile(); // PROFILE-2: board 19 has its own parts (FrontEndView.Profile.cs)
            if (transform.Find("Pages/Players/Viewport/Rows") != null) playerRowsPath = "Pages/Players/Viewport/Rows";
            for (int i = 0; i < PlayerRowCount; i++)
            {
                // Seats 7 and 8 exist once Apply Kit Look has added them; until then the screen shows six.
                playerRows[i] = PlayerRow(transform.Find(playerRowsPath + "/Row" + i));
                reviewPlayers[i] = PlayerRow(transform.Find("Pages/Review/Players/Tiles/Tile" + i));
            }

            resolved = true;
        }

        // The Player profile screen before board 19.
        private void ResolveOldProfile()
        {
            addProfileRow = Require("Pages/Profile/Panel/Add") as RectTransform;
            Transform dotsRow = transform.Find("Pages/Profile/Avatar/Dots");
            if (dotsRow != null)
            {
                foreach (Transform dot in dotsRow)
                {
                    Image image = dot.GetComponent<Image>();
                    if (image == null) continue;
                    // One white dot for all (the exported dots have their colour baked in, so a tint could not
                    // switch them); the colour says which one is current.
                    if (discSprite != null) image.sprite = discSprite;
                    avatarDots.Add(image);
                }
            }
            Transform active = Require("Pages/Profile/Panel/Active");
            profileRows[0] = new ProfileRowParts
            {
                root = active.gameObject,
                button = active.GetComponent<Button>(),
                avatar = Require(active, "Avatar").GetComponent<RawImage>(),
                small = Require(active, "Small").GetComponent<Text>(),
                name = Require(active, "NameBox/Name").GetComponent<Text>(),
            };
            for (int i = 1; i < ProfileRowCount; i++)
            {
                Transform row = Require("Pages/Profile/Panel/Row" + i);
                profileRows[i] = new ProfileRowParts
                {
                    root = row.gameObject,
                    button = row.GetComponent<Button>(),
                    avatar = Require(row, "Avatar").GetComponent<RawImage>(),
                    small = Require(row, "Small").GetComponent<Text>(),
                    name = Require(row, "NameBox/Name").GetComponent<Text>(),
                };
            }
        }

        private static PlayerRowParts PlayerRow(Transform row)
        {
            if (row == null) return null;
            Transform badge = row.Find("Badge");
            Transform avatar = row.Find("Avatar");
            Transform name = row.Find("NameBox/Name") ?? row.Find("Name");
            Transform controller = row.Find("Controller");
            Transform dot = row.Find("Dot");
            Transform pawn = row.Find("PawnBox/Pawn");
            return new PlayerRowParts
            {
                root = row.gameObject,
                badgePlate = badge != null ? badge.GetComponent<Image>() : null,
                badge = badge != null ? badge.GetComponentInChildren<Text>(true) : null,
                avatar = avatar != null ? avatar.GetComponent<RawImage>() : null,
                name = name != null ? name.GetComponent<Text>() : null,
                controller = controller != null ? controller.GetComponent<Text>() : null,
                dot = dot != null ? dot.GetComponent<Image>() : null,
                pawn = pawn != null ? pawn.GetComponent<Image>() : null,
            };
        }

        private GameEntryParts NewGameEntry()
        {
            GameObject copy = Instantiate(gameEntryTemplate, libraryContent, false);
            copy.name = "Game" + gameEntries.Count;
            copy.SetActive(true);
            Transform t = copy.transform;
            return new GameEntryParts
            {
                root = copy,
                button = copy.GetComponent<Button>(),
                plate = copy.GetComponent<Image>(),
                picture = Require(t, "Picture").GetComponent<RawImage>(),
                name = Require(t, "Name").GetComponent<Text>(),
                detail = Require(t, "Detail").GetComponent<Text>(),
                players = Require(t, "PlayersRow/Players").GetComponent<Text>(),
            };
        }

        private Transform Require(string path) => Require(transform, path);

        private static Transform Require(Transform root, string path)
        {
            Transform found = root.Find(path);
            if (found == null)
            {
                throw new InvalidOperationException(
                    $"The front end has no '{path}': run Console Cards > UI > Apply Kit Look (UI-1) to build it again.");
            }

            return found;
        }

        private string PathOf(Transform t)
        {
            string path = t.name;
            for (Transform at = t.parent; at != null && at != transform; at = at.parent) path = at.name + "/" + path;
            return path;
        }

        // IN THE BOX: a row per kind of component (icon from the screen's IconSet); a game the player made shows its deck line.
        private void RenderBox()
        {
            IReadOnlyList<FrontEndBoxItem> items = model.BoxItems;
            for (int i = 0; i < BoxRowCount; i++)
            {
                string row = "Pages/Details/Box/Row" + i;
                bool shown = i < items.Count;
                SetActive(row, shown);
                if (!shown) continue;
                SetText(row + "/Label", items[i].Label);
                SetText(row + "/Count", "x " + items[i].Count);
                ShowIcon(row + "/Icon", items[i].Icon);
            }

            // A Details screen built before the list (FE_Details older than design 2) has only the text and one picture.
            bool listed = transform.Find("Pages/Details/Box/Row0") != null;
            SetActive("Pages/Details/Box/Text", items.Count == 0 || !listed);
            SetText("Pages/Details/Box/Text", model.Deck);
            ShowPicture(Picture("Pages/Details/Media/Picture"), model.Picture);
        }

        // Three pictures at a time; the arrows move the chosen one (cyan outline) and scroll when it leaves the strip.
        private void RenderGallery()
        {
            IReadOnlyList<Texture> gallery = model.Gallery;
            if (!string.Equals(galleryGame, model.GameName, StringComparison.Ordinal))
            {
                galleryGame = model.GameName;
                galleryFirst = 0;
                galleryChosen = 0;
            }

            if (gallery.Count == 0 && model.Picture != null) gallery = new[] { model.Picture };
            galleryChosen = Mathf.Clamp(galleryChosen, 0, Mathf.Max(0, gallery.Count - 1));
            galleryFirst = Mathf.Clamp(galleryFirst, 0, Mathf.Max(0, gallery.Count - GalleryThumbCount));
            for (int i = 0; i < GalleryThumbCount; i++)
            {
                string thumb = "Pages/Details/Media/Thumb" + i;
                int index = galleryFirst + i;
                bool shown = index < gallery.Count || (i == 0 && gallery.Count == 0);
                SetActive(thumb, shown);
                if (!shown) continue;
                ShowPicture(Picture(thumb + "/Mask/Picture"), index < gallery.Count ? gallery[index] : null);
                SetActive(thumb + "/Selected", index == galleryChosen && gallery.Count > 0);
            }

            SetInteractable("Pages/Details/Media/Previous", galleryChosen > 0);
            SetInteractable("Pages/Details/Media/Next", galleryChosen < gallery.Count - 1);
        }

        private void StepGallery(int step)
        {
            int count = model.Gallery.Count;
            if (count == 0) return;
            galleryChosen = Mathf.Clamp(galleryChosen + step, 0, count - 1);
            if (galleryChosen < galleryFirst) galleryFirst = galleryChosen;
            if (galleryChosen >= galleryFirst + GalleryThumbCount) galleryFirst = galleryChosen - GalleryThumbCount + 1;
            RenderGallery();
        }

        private void ChooseThumb(int thumb)
        {
            if (galleryFirst + thumb >= model.Gallery.Count) return;
            galleryChosen = galleryFirst + thumb;
            RenderGallery();
        }

        private void RenderFeatures()
        {
            IReadOnlyList<FrontEndFeature> features = model.Features;
            for (int i = 0; i < FeatureTileCount; i++)
            {
                string tile = "Pages/Details/Media/Feature" + i;
                bool shown = i < features.Count;
                SetActive(tile, shown);
                if (!shown) continue;
                SetText(tile + "/Title", features[i].Title);
                SetText(tile + "/Line", features[i].Line);
                ShowIcon(tile + "/Icon", features[i].Icon);
            }
        }

        // Copies a picture (sprite and colour) from Pages/Details/Box/IconSet, so the icons are edited in the prefab.
        private void ShowIcon(string path, string icon)
        {
            Transform target = transform.Find(path);
            Image image = target != null ? target.GetComponent<Image>() : null;
            if (image == null) return;
            if (!detailIcons.TryGetValue(icon, out Image source))
            {
                Transform found = transform.Find("Pages/Details/Box/IconSet/" + icon);
                source = found != null ? found.GetComponent<Image>() : null;
                detailIcons[icon] = source;
            }

            if (source == null) return;
            image.sprite = source.sprite;
            image.color = source.color;
        }

        private RawImage Picture(string path) => pictures.TryGetValue(path, out RawImage image) ? image : null;

        private void SetText(string path, string value)
        {
            if (texts.TryGetValue(path, out Text text) && text != null) text.text = value ?? string.Empty;
        }

        private void Tint(string path, Color color)
        {
            if (texts.TryGetValue(path, out Text text) && text != null) text.color = color;
        }

        private void SetActive(string path, bool active)
        {
            if (!objects.TryGetValue(path, out GameObject go))
            {
                Transform found = transform.Find(path);
                go = found != null ? found.gameObject : null;
                objects[path] = go;
            }

            if (go != null && go.activeSelf != active) go.SetActive(active);
        }

        private void SetInteractable(string path, bool interactable)
        {
            if (buttons.TryGetValue(path, out Button button) && button != null) button.interactable = interactable;
        }

        private static void ShowPicture(RawImage image, Texture picture)
        {
            if (image == null) return;
            image.texture = picture;
            image.color = picture != null ? Color.white : new Color(1f, 1f, 1f, 0.06f);
            CropToFill(image, picture);
        }

        /// <summary>COVER-1: a picture of another shape fills its place cropped, never stretched.</summary>
        internal static void CropToFill(RawImage image, Texture picture)
        {
            Rect uv = new Rect(0f, 0f, 1f, 1f);
            Rect place = image.rectTransform.rect;
            if (picture != null && picture.width > 0 && picture.height > 0 && place.width > 0f && place.height > 0f)
            {
                float box = place.width / place.height;
                float shape = (float)picture.width / picture.height;
                if (shape > box)
                {
                    float width = box / shape;
                    uv = new Rect((1f - width) * 0.5f, 0f, width, 1f);
                }
                else if (shape < box)
                {
                    // COVER-2 (owner's Trap Floor cover, 2026-12-23): a cover's title is at its top, so a wide place keeps
                    // the picture's top (a centred crop cut "TRAP FLOOR" off the game list).
                    float height = shape / box;
                    uv = new Rect(0f, 1f - height, 1f, height);
                }
            }

            image.uvRect = uv;
        }

        // A face picture, or a soft tile in the given colour when there is none.
        private static void ShowAvatar(RawImage image, Texture picture, Color tint)
        {
            if (image == null) return;
            image.texture = picture;
            image.color = picture != null ? Color.white : new Color(tint.r, tint.g, tint.b, 0.35f);
        }

        private static string Upper(string text) => string.IsNullOrEmpty(text) ? string.Empty : text.ToUpperInvariant();
    }
}
