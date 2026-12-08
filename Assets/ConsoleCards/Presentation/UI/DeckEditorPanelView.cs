using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>One card in the deck editor: its picture, name and kind, and its copies in the selected deck.</summary>
    public readonly struct DeckEditorCardRowModel
    {
        public DeckEditorCardRowModel(string cardId, string name, string detail, Texture thumbnail, int copies, bool isSetting = false)
        {
            CardId = cardId ?? string.Empty;
            Name = name ?? string.Empty;
            Detail = detail ?? string.Empty;
            Thumbnail = thumbnail;
            Copies = copies;
            IsSetting = isSetting;
        }

        /// <summary>STAGE-3: a number of the game's setup (a floor deck count), not a card: always shown, never counted.</summary>
        public bool IsSetting { get; }

        public string CardId { get; }
        public string Name { get; }
        public string Detail { get; }
        public Texture Thumbnail { get; }
        public int Copies { get; }
    }

    /// <summary>What the deck editor shows (doc 27 List 2, L2-3).</summary>
    public sealed class DeckEditorModel
    {
        public string Title = "DECK EDITOR";
        public string GameName = string.Empty;
        public bool CanChangeGame;
        public IReadOnlyList<CardEditorRowModel> Decks = Array.Empty<CardEditorRowModel>();
        public string DeckName = string.Empty;
        public bool CanRename;
        public bool CanDelete;
        public string Summary = string.Empty;
        public string FilterText = string.Empty;
        public IReadOnlyList<DeckEditorCardRowModel> Cards = Array.Empty<DeckEditorCardRowModel>();
        public bool HasChanges;
        /// <summary>The last change was written (auto-save): the header shows its SAVED tick.</summary>
        public bool Saved;
        /// <summary>The size the deck should have; 0 and 0: no range (board 11: "Size 32 / 30–40").</summary>
        public int RangeMinimum;
        public int RangeMaximum;
        /// <summary>BACK OF CARDS: the back of the deck's first card.</summary>
        public Texture BackPicture;
        public bool CanChangeBack;
        /// <summary>STAGES-1: the words on the button under the deck when the actions give it another use.</summary>
        public string ExtraButtonText = string.Empty;
        public string Status = string.Empty;
        /// <summary>Doc 63 (owner, 2026-11-21): SPLIT INTO PARTS / ONE DECK on the selected deck, and ADD PART.</summary>
        public bool CanSplit;
        public string SplitText = "SPLIT INTO PARTS";
        public bool CanAddPart;
    }

    /// <summary>The deck editor's actions, supplied by the game.</summary>
    public sealed class DeckEditorActions
    {
        public Action<int> CycleGame;
        public Action<string> SelectDeck;
        public Action NewDeck;
        public Action CopyDeck;
        public Action<string> RenameDeck;
        public Action DeleteDeck;
        public Action ToggleFilter;
        public Action<string, int> ChangeCopies;
        public Action Undo;
        public Action Save;
        public Action Close;
        /// <summary>The size range as typed ("30-40"); empty clears it.</summary>
        public Action<string> SetRange;
        /// <summary>BACK OF CARDS · CHANGE…: one picture for the back of every card in the deck.</summary>
        public Action ChangeBack;
        /// <summary>
        /// STAGES-1: when set, the button under the deck (SHUFFLE TEST · DRAW 5) does this instead, with
        /// <see cref="DeckEditorModel.ExtraButtonText"/> on it (a stage: IMPORT FRONTS…).
        /// </summary>
        public Action ExtraButton;
        /// <summary>Doc 63: split the selected deck into parts, or make it one deck again.</summary>
        public Action ToggleParts;
        public Action AddPart;
    }

    /// <summary>
    /// Deck editor (doc 27 List 2, L2-3): pick a game; its decks (the game's own deck, then yours); and the selected
    /// deck's cards with copies. Decks are made, copied, renamed and deleted here. An authored Final UI prefab; the
    /// deck list uses the card editor's row prefab and the cards use the deck editor's card row. Changes are kept
    /// until Save.
    /// </summary>
    public sealed class DeckEditorPanelView : ReusableUiView
    {
        [SerializeField] private Button dismissOverlayButton;
        [SerializeField] private Button closeButton;
        [SerializeField] private Text titleLabel;

        [Header("Game")]
        [SerializeField] private Button previousGameButton;
        [SerializeField] private Button nextGameButton;
        [SerializeField] private Text gameLabel;

        [Header("Decks")]
        [SerializeField] private RectTransform deckRowsRoot;
        [SerializeField] private ScrollRect deckScroll;
        [SerializeField] private InputField deckNameInput;
        [SerializeField] private Button newDeckButton;
        [SerializeField] private Button copyDeckButton;
        [SerializeField] private Button renameDeckButton;
        [SerializeField] private Button deleteDeckButton;

        [Header("Cards in the deck")]
        [SerializeField] private Text summaryLabel;
        [SerializeField] private Button filterButton;
        [SerializeField] private Text filterLabel;
        [SerializeField] private RectTransform cardRowsRoot;
        [SerializeField] private ScrollRect cardScroll;

        [Header("Footer")]
        [SerializeField] private Text statusLabel;
        [Tooltip("Auto-save: the SAVED tick in the header, shown after each change is written.")]
        [SerializeField] private GameObject savedTick;
        [SerializeField] private Button undoButton;
        [SerializeField] private Button saveButton;

        // Board 11 "Deck builder" (owner, 2026-10-30). Optional: a panel made before board 11 works as before.
        [Header("Deck builder (board 11)")]
        [Tooltip("ADD CARDS on the right: one row per card (made from this hidden row: Thumb, Name, Count, Add).")]
        [SerializeField] private RectTransform addRowsRoot;
        [SerializeField] private GameObject addRowTemplate;
        [SerializeField] private InputField addSearch;
        [Tooltip("The deck's size, over the deck.")]
        [SerializeField] private Text sizeLabel;
        [Tooltip("The size range after the size (\"30–40\"): typed, saved when the field is left.")]
        [SerializeField] private InputField rangeInput;
        [Tooltip("The bar under the deck's name: how full the deck is against its range.")]
        [SerializeField] private GameObject sizeBar;
        [SerializeField] private RectTransform sizeBarFill;
        [SerializeField] private Image sizeBarFillImage;
        [SerializeField] private RawImage backThumb;
        [SerializeField] private Button changeBackButton;
        [SerializeField] private Color barInRange = new Color(0.024f, 0.937f, 0.941f, 1f);
        [SerializeField] private Color barShort = new Color(1f, 0.698f, 0.118f, 1f);
        [SerializeField] private Color barOver = new Color(1f, 0.478f, 0.420f, 1f);
        [SerializeField] private Button shuffleTestButton;
        [Tooltip("DONE: saves and closes.")]
        [SerializeField] private Button doneButton;

        // Doc 63 (owner, 2026-11-21). Optional: a panel made before it works as before, without parts.
        [Header("Deck parts (doc 63)")]
        [SerializeField] private Button splitPartsButton;
        [SerializeField] private Text splitPartsLabel;
        [SerializeField] private Button addPartButton;
        [SerializeField] private DeckListRowView deckListRowTemplate;

        private readonly List<GameObject> addRows = new List<GameObject>();
        private readonly List<DeckEditorCardRowModel> boardCards = new List<DeckEditorCardRowModel>();
        private readonly System.Text.StringBuilder testWords = new System.Text.StringBuilder(128);

        private bool IsBoard => addRowTemplate != null && addRowsRoot != null;

        private readonly List<CardEditorRowView> deckRowViews = new List<CardEditorRowView>();
        private readonly List<DeckListRowView> boardDeckRows = new List<DeckListRowView>();
        private readonly HashSet<string> collapsedDecks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private IReadOnlyList<CardEditorRowModel> boardDecks = Array.Empty<CardEditorRowModel>();
        private string boardDeckGame;
        private readonly List<DeckEditorCardRowView> cardRowViews = new List<DeckEditorCardRowView>();
        private IRuntimeUiService uiService;
        private DeckEditorActions actions;

        public void Initialize(IRuntimeUiService service)
        {
            uiService = service ?? throw new ArgumentNullException(nameof(service));
        }

        public void ValidateReferences()
        {
            if (dismissOverlayButton == null || closeButton == null || titleLabel == null || previousGameButton == null
                || nextGameButton == null || gameLabel == null || deckRowsRoot == null || deckScroll == null
                || deckNameInput == null || newDeckButton == null || copyDeckButton == null || renameDeckButton == null
                || deleteDeckButton == null || summaryLabel == null || filterButton == null || filterLabel == null
                || cardRowsRoot == null || cardScroll == null || statusLabel == null || undoButton == null
                || saveButton == null || uiService == null)
            {
                throw new InvalidOperationException("DeckEditorPanelView requires its authored references.");
            }
        }

        /// <summary>Shows the panel; call again with a new model to refresh it (keeps both lists' scroll places).</summary>
        public void Bind(DeckEditorModel model, DeckEditorActions panelActions)
        {
            RequireAcquired();
            ValidateReferences();
            if (model == null) throw new ArgumentNullException(nameof(model));
            actions = panelActions ?? throw new ArgumentNullException(nameof(panelActions));
            RemoveListeners();

            titleLabel.text = model.Title;
            gameLabel.text = model.GameName;
            previousGameButton.interactable = model.CanChangeGame;
            nextGameButton.interactable = model.CanChangeGame;
            deckNameInput.text = model.DeckName;
            deckNameInput.interactable = model.CanRename;
            renameDeckButton.interactable = model.CanRename;
            deleteDeckButton.interactable = model.CanDelete;
            summaryLabel.text = model.Summary;
            filterLabel.text = model.FilterText;
            undoButton.interactable = model.HasChanges;
            statusLabel.text = model.Status;
            if (savedTick != null && savedTick.activeSelf != model.Saved) savedTick.SetActive(model.Saved);

            dismissOverlayButton.onClick.AddListener(HandleClose);
            closeButton.onClick.AddListener(HandleClose);
            previousGameButton.onClick.AddListener(HandlePreviousGame);
            nextGameButton.onClick.AddListener(HandleNextGame);
            newDeckButton.onClick.AddListener(HandleNewDeck);
            copyDeckButton.onClick.AddListener(HandleCopyDeck);
            renameDeckButton.onClick.AddListener(HandleRename);
            deleteDeckButton.onClick.AddListener(HandleDelete);
            filterButton.onClick.AddListener(HandleFilter);
            undoButton.onClick.AddListener(HandleUndo);
            saveButton.onClick.AddListener(HandleSave);
            if (splitPartsButton != null)
            {
                splitPartsButton.onClick.AddListener(HandleToggleParts);
                splitPartsButton.interactable = model.CanSplit;
            }

            if (splitPartsLabel != null) splitPartsLabel.text = model.SplitText;
            if (addPartButton != null)
            {
                addPartButton.onClick.AddListener(HandleAddPart);
                addPartButton.interactable = model.CanAddPart;
            }

            float deckPlace = deckScroll.verticalNormalizedPosition;
            float cardPlace = cardScroll.verticalNormalizedPosition;
            int previousDeckCount = deckListRowTemplate != null ? boardDecks.Count : deckRowViews.Count;
            bool keepDecks = previousDeckCount == model.Decks.Count && previousDeckCount > 0;
            bool keepCards = cardRowViews.Count == model.Cards.Count && cardRowViews.Count > 0;
            ReleaseRows();
            if (deckListRowTemplate != null)
            {
                if (boardDeckGame != model.GameName) collapsedDecks.Clear();
                boardDeckGame = model.GameName;
                boardDecks = model.Decks;
                RenderDeckList();
            }
            else for (int i = 0; i < model.Decks.Count; i++)
            {
                CardEditorRowView row = uiService.AcquirePooled<CardEditorRowView>(UiPrefabIds.CardEditorRow, deckRowsRoot);
                row.Bind(model.Decks[i], HandleSelectDeck, showTree: !IsBoard);
                if (IsBoard) row.ShowThumbnail(false);
                row.Show();
                deckRowViews.Add(row);
            }

            for (int i = 0; i < model.Cards.Count; i++)
            {
                if (IsBoard && model.Cards[i].Copies <= 0 && !model.Cards[i].IsSetting) continue; // board 11: the deck shows the cards in it
                DeckEditorCardRowView row =
                    uiService.AcquirePooled<DeckEditorCardRowView>(UiPrefabIds.DeckEditorCardRow, cardRowsRoot);
                row.Bind(model.Cards[i], HandleCopies);
                row.Show();
                cardRowViews.Add(row);
            }

            if (IsBoard)
            {
                BindBoard(model);
            }

            Canvas.ForceUpdateCanvases();
            deckScroll.verticalNormalizedPosition = keepDecks ? deckPlace : 1f;
            cardScroll.verticalNormalizedPosition = keepCards ? cardPlace : 1f;
        }

        public override void Unbind()
        {
            RemoveListeners();
            ReleaseRows();
            boardDecks = Array.Empty<CardEditorRowModel>();
            collapsedDecks.Clear();
            foreach (DeckListRowView row in boardDeckRows) row.Hide();
            actions = null;
        }

        private void RenderDeckList()
        {
            int visible = 0;
            int collapsedDepth = int.MaxValue;
            foreach (CardEditorRowModel deck in boardDecks)
            {
                if (collapsedDepth != int.MaxValue && deck.Depth > collapsedDepth) continue;
                bool collapsed = deck.HasChildren && collapsedDecks.Contains(deck.Id);
                collapsedDepth = collapsed ? deck.Depth : int.MaxValue;
                if (visible == boardDeckRows.Count)
                    boardDeckRows.Add(Instantiate(deckListRowTemplate, deckRowsRoot));
                boardDeckRows[visible++].Render(deck, collapsed, HandleSelectDeck, ToggleDeckChildren);
            }

            for (int i = visible; i < boardDeckRows.Count; i++) boardDeckRows[i].Hide();
        }

        private void ToggleDeckChildren(string id)
        {
            if (!collapsedDecks.Add(id)) collapsedDecks.Remove(id);
            RenderDeckList();
        }

        private void ReleaseRows()
        {
            for (int i = 0; i < deckRowViews.Count; i++)
            {
                if (deckRowViews[i] != null && uiService != null) uiService.Release(deckRowViews[i]);
            }

            for (int i = 0; i < cardRowViews.Count; i++)
            {
                if (cardRowViews[i] != null && uiService != null) uiService.Release(cardRowViews[i]);
            }

            deckRowViews.Clear();
            cardRowViews.Clear();
        }

        private void RemoveListeners()
        {
            Clear(dismissOverlayButton);
            Clear(closeButton);
            Clear(previousGameButton);
            Clear(nextGameButton);
            Clear(newDeckButton);
            Clear(copyDeckButton);
            Clear(renameDeckButton);
            Clear(deleteDeckButton);
            Clear(filterButton);
            Clear(undoButton);
            Clear(saveButton);
            Clear(splitPartsButton);
            Clear(addPartButton);
        }

        private static void Clear(Button button)
        {
            if (button != null) button.onClick.RemoveAllListeners();
        }

        // ---------- board 11 ----------

        // The range after the size, the bar (teal in range, yellow short, red over) and BACK OF CARDS.
        private void BindRange(DeckEditorModel model, int total)
        {
            if (rangeInput != null)
            {
                rangeInput.onEndEdit.RemoveAllListeners();
                rangeInput.text = model.RangeMaximum <= 0
                    ? string.Empty
                    : model.RangeMinimum == model.RangeMaximum ? model.RangeMaximum.ToString() : $"{model.RangeMinimum}–{model.RangeMaximum}";
                rangeInput.onEndEdit.AddListener(typed => actions?.SetRange?.Invoke(typed));
            }

            if (sizeBar != null)
            {
                bool shown = model.RangeMaximum > 0;
                if (sizeBar.activeSelf != shown) sizeBar.SetActive(shown);
                if (shown && sizeBarFill != null)
                {
                    float full = Mathf.Clamp01(total / (float)model.RangeMaximum);
                    sizeBarFill.anchorMin = Vector2.zero;
                    sizeBarFill.anchorMax = new Vector2(full, 1f);
                    sizeBarFill.offsetMin = Vector2.zero;
                    sizeBarFill.offsetMax = Vector2.zero;
                    if (sizeBarFillImage != null)
                    {
                        sizeBarFillImage.color = total > model.RangeMaximum ? barOver : total < model.RangeMinimum ? barShort : barInRange;
                    }
                }
            }

            if (backThumb != null)
            {
                backThumb.texture = model.BackPicture;
                backThumb.color = model.BackPicture != null ? Color.white : new Color(1f, 1f, 1f, 0.15f);
            }

            if (changeBackButton != null)
            {
                changeBackButton.onClick.RemoveAllListeners();
                changeBackButton.onClick.AddListener(() => actions?.ChangeBack?.Invoke());
                changeBackButton.interactable = model.CanChangeBack;
            }
        }

        private void BindBoard(DeckEditorModel model)
        {
            boardCards.Clear();
            int total = 0;
            for (int i = 0; i < model.Cards.Count; i++)
            {
                if (model.Cards[i].IsSetting) continue; // STAGE-3: not a card to add or count
                boardCards.Add(model.Cards[i]);
                total += model.Cards[i].Copies;
            }

            if (sizeLabel != null) sizeLabel.text = $"Size: {total}";
            if (summaryLabel != null) summaryLabel.text = total == 1 ? "1 card" : $"{total} cards";
            BindRange(model, total);
            titleLabel.text = "DECKS";
            filterButton.gameObject.SetActive(false); // every card is on the right
            while (addRows.Count < boardCards.Count)
            {
                GameObject made = Instantiate(addRowTemplate, addRowsRoot, false);
                made.name = "Card";
                addRows.Add(made);
            }

            addRowTemplate.SetActive(false);
            for (int i = 0; i < addRows.Count; i++)
            {
                bool shown = i < boardCards.Count;
                if (!shown)
                {
                    addRows[i].SetActive(false);
                    continue;
                }

                DeckEditorCardRowModel card = boardCards[i];
                Transform row = addRows[i].transform;
                RawImage thumb = row.Find("Thumb")?.GetComponent<RawImage>();
                if (thumb != null)
                {
                    thumb.texture = card.Thumbnail;
                    thumb.color = card.Thumbnail != null ? Color.white : new Color(1f, 1f, 1f, 0.2f);
                }

                Text name = row.Find("Name")?.GetComponent<Text>();
                if (name != null) name.text = card.Name;
                Text count = row.Find("Count")?.GetComponent<Text>();
                if (count != null) count.text = card.Copies + " in";

                Button add = row.Find("Add")?.GetComponent<Button>();
                if (add != null)
                {
                    string id = card.CardId;
                    add.onClick.RemoveAllListeners();
                    add.onClick.AddListener(() => actions?.ChangeCopies?.Invoke(id, 1));
                }
            }

            if (addSearch != null)
            {
                addSearch.onValueChanged.RemoveAllListeners();
                addSearch.onValueChanged.AddListener(_ => FilterAddRows());
            }

            FilterAddRows();
            if (shuffleTestButton != null)
            {
                shuffleTestButton.onClick.RemoveAllListeners();
                Text shuffleLabel = shuffleTestButton.GetComponentInChildren<Text>(true);
                if (shuffleLabel != null && shuffleTestWords == null) shuffleTestWords = shuffleLabel.text;
                DeckEditorActions extra = actions;
                if (extra?.ExtraButton != null && !string.IsNullOrEmpty(model.ExtraButtonText))
                {
                    shuffleTestButton.onClick.AddListener(() => extra.ExtraButton());
                    if (shuffleLabel != null) shuffleLabel.text = model.ExtraButtonText;
                }
                else
                {
                    shuffleTestButton.onClick.AddListener(ShuffleTest);
                    if (shuffleLabel != null && shuffleTestWords != null) shuffleLabel.text = shuffleTestWords;
                }
            }

            if (doneButton != null)
            {
                doneButton.onClick.RemoveAllListeners();
                doneButton.onClick.AddListener(() =>
                {
                    DeckEditorActions now = actions;
                    if (model.HasChanges) now?.Save?.Invoke();
                    now?.Close?.Invoke();
                });
            }
        }

        private void FilterAddRows()
        {
            string find = addSearch != null ? addSearch.text.Trim() : string.Empty;
            for (int i = 0; i < addRows.Count && i < boardCards.Count; i++)
            {
                bool shown = find.Length == 0 || boardCards[i].Name.IndexOf(find, StringComparison.OrdinalIgnoreCase) >= 0;
                if (addRows[i].activeSelf != shown) addRows[i].SetActive(shown);
            }
        }

        private string shuffleTestWords; // the button's own words, put back when it is SHUFFLE TEST again

        // SHUFFLE TEST · DRAW 5: five cards drawn from the deck as it is now (nothing on the table changes).
        private void ShuffleTest()
        {
            int total = 0;
            for (int i = 0; i < boardCards.Count; i++) total += boardCards[i].Copies;
            testWords.Clear();
            if (total == 0)
            {
                statusLabel.text = "The deck is empty: add cards with + on the right.";
                return;
            }

            testWords.Append("Drew: ");
            int draws = Mathf.Min(5, total);
            int[] left = new int[boardCards.Count];
            for (int i = 0; i < boardCards.Count; i++) left[i] = boardCards[i].Copies;
            int remaining = total;
            for (int d = 0; d < draws; d++)
            {
                int pick = UnityEngine.Random.Range(0, remaining);
                for (int i = 0; i < left.Length; i++)
                {
                    if (pick < left[i])
                    {
                        left[i]--;
                        remaining--;
                        if (d > 0) testWords.Append(", ");
                        testWords.Append(boardCards[i].Name);
                        break;
                    }

                    pick -= left[i];
                }
            }

            statusLabel.text = testWords.ToString();
        }

        private void HandleClose() => actions?.Close?.Invoke();
        private void HandlePreviousGame() => actions?.CycleGame?.Invoke(-1);
        private void HandleNextGame() => actions?.CycleGame?.Invoke(1);
        private void HandleSelectDeck(string deckId) => actions?.SelectDeck?.Invoke(deckId);
        private void HandleNewDeck() => actions?.NewDeck?.Invoke();
        private void HandleCopyDeck() => actions?.CopyDeck?.Invoke();
        private void HandleRename() => actions?.RenameDeck?.Invoke(deckNameInput.text);
        private void HandleDelete() => actions?.DeleteDeck?.Invoke();
        private void HandleFilter() => actions?.ToggleFilter?.Invoke();
        private void HandleCopies(string cardId, int step) => actions?.ChangeCopies?.Invoke(cardId, step);
        private void HandleUndo() => actions?.Undo?.Invoke();
        private void HandleSave() => actions?.Save?.Invoke();
        private void HandleToggleParts() => actions?.ToggleParts?.Invoke();
        private void HandleAddPart() => actions?.AddPart?.Invoke();
    }
}
