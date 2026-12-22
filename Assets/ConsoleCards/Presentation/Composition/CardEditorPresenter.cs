using System;
using System.Collections.Generic;
using ConsoleCards.Definitions;
using ConsoleCards.GameTemplates.Definitions;
using ConsoleCards.Presentation.Art;
using ConsoleCards.Presentation.Catalog;
using ConsoleCards.Presentation.Content;
using ConsoleCards.Presentation.UI;
using UnityEngine;
using System.Text;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.Random;
using ConsoleCards.Application.Results;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Boards;
using ConsoleCards.Core.Domain.Cards;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.Consoles;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Domain.PlayAreas;
using ConsoleCards.Core.Domain.PlayerLayouts;
using ConsoleCards.Core.Domain.Seats;
using ConsoleCards.Core.Events;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.Presentation.Camera;
using ConsoleCards.Presentation.Coordinates;
using ConsoleCards.Presentation.Feedback;
using ConsoleCards.Presentation.Hints;
using ConsoleCards.Presentation.Input;
using ConsoleCards.Presentation.Interaction;
using ConsoleCards.Presentation.Saving;
using ConsoleCards.Presentation.Settings;
using ConsoleCards.Presentation.UI.Toolbox;
using ConsoleCards.Presentation.Views;
using ConsoleCards.Presentation.Views.Containers;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityCamera = UnityEngine.Camera;
using static ConsoleCards.Presentation.Composition.TabletopComposition;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// The card editor panel: your new cards and changes to the default cards.
    /// (R1d: moved out of TabletopComposition; the table reaches it as <c>CardEditorPanel</c> and it
    /// reaches the table through <c>host</c>.)
    /// </summary>
    internal sealed partial class CardEditorPresenter
    {
        private readonly TabletopComposition host;

        internal CardEditorPresenter(TabletopComposition host)
        {
            this.host = host;
        }

        // ---------- from TabletopComposition.CardEditor.cs ----------

        internal const int CardEditorMaximumCopies = 20;
        internal const int CardEditorMaximumCodeLength = 8;
        internal const string CardEditorHint =
            "Saved cards are used from the next table you start. A cost set as a house rule on the rules card wins over the cost here.";
        // Audit C-1: a guest in someone else's room edits its own saves; the room plays the host's cards.
        internal const string CardEditorRoomHint =
            "Your own cards, saved on this computer. This room plays the host's cards: right-click the table › Send my cards to the host.";
        // The deck ID the "In decks" list uses for the game's own deck (the card's copies in the game).
        internal const string GameDeckId = "game";

        internal readonly List<GameDefinition> editorGames = new List<GameDefinition>();
        internal readonly List<CardDefinition> editorGameCards = new List<CardDefinition>();
        internal GameDefinition editorGame;
        // Owner, 2026-11-21: the studio and the deck builder open on "Your cards" unless the player chose another game
        // with < > (other code loads a game's cards too, e.g. to put a deck on the table; that is not the player's pick).
        internal GameDefinition editorGamePicked;
        // Pictures for a game other than this table's (the table's own art service is used for the table's game).
        internal ContentArtService editorOtherArt;
        internal PlayerCardsFile editorCards;
        internal PlayerDecksFile editorDecks;
        internal CardEditorDraft editorDraft;
        internal CardEditorActions cardEditorActions;
        internal string editorArtFolder = string.Empty;
        // Doc 63 (owner, 2026-11-21): the plain card of "Your cards" while the library is edited; null for a game.
        internal CardDefinition editorPlainModel;
        internal bool EditingLibrary => editorPlainModel != null;

        // The card editor opens from the game selection menu (L2-4) and, so cards can be looked at without starting
        // a new table, straight from the Table menu row "Card editor…" (2026-10-18, owner request).
        internal void RefreshCardEditorEntry()
        {
            host.runtimeUi?.ShowCardEditorEntry(OpenCardEditorFromTableMenu);
        }

        // From the Table menu: Close just closes (no return to the game selection menu or a Save table as a game step).
        internal void OpenCardEditorFromTableMenu()
        {
            host.GameSelectPanel.returnToGameSelect = false;
            host.PlayerGamesPanel.returnToGameSave = false;
            OpenCardEditor();
        }

        internal ContentArtService EditorArt => editorOtherArt ?? host.contentArt;

        internal void OpenCardEditor()
        {
            host.EnsureContentArt();
            CollectEditorGames();
            if (editorGames.Count == 0)
            {
                host.ShowMessage("There are no games with cards to edit.");
                return;
            }

            GameDefinition start = StartEditorGame();
            ContentArtService previous = UseEditorGame(start);
            TakeEditorUndo();
            ShowCardEditor(string.Empty);
            previous?.Dispose();
        }

        // The game the studio or the deck builder opens on: the one the player last chose, else "Your cards" (first).
        internal GameDefinition StartEditorGame()
        {
            return editorGamePicked != null && editorGames.Contains(editorGamePicked) ? editorGamePicked : editorGames[0];
        }

        // Every game the platform has: this table's game, then each game box in the component library (DLC games
        // arrive as more game boxes).
        internal void CollectEditorGames()
        {
            editorGames.Clear();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            GameDefinition library = host.LibraryGame; // doc 63: "Your cards" first, not tied to any game
            if (library != null && seen.Add(library.StableId ?? string.Empty)) editorGames.Add(library);
            IReadOnlyList<IGameCartridge> cartridges = host.Cartridges.CodeCartridges; // CART-1b: the games with code first
            for (int i = 0; i < cartridges.Count; i++)
            {
                GameDefinition game = cartridges[i].Game;
                if (game != null && seen.Add(game.StableId ?? string.Empty)) editorGames.Add(game);
            }

            IReadOnlyList<ComponentCatalog> boxes = host.componentLibrary != null ? host.componentLibrary.GameBoxes : null;
            for (int i = 0; boxes != null && i < boxes.Count; i++)
            {
                GameDefinition game = boxes[i] != null ? boxes[i].Game : null;
                if (game != null && seen.Add(game.StableId ?? string.Empty)) editorGames.Add(game);
            }
        }

        // Loads one game's cards and decks from the profile. Returns the picture service no longer needed (dispose it
        // once the panel shows the new game).
        internal ContentArtService UseEditorGame(GameDefinition game)
        {
            ContentArtService previous = editorOtherArt;
            editorOtherArt = null;
            // Audit C-1: a guest in someone else's room always edits its own saves, never the room's copy.
            bool library = PlayerLibrary.IsLibrary(game);
            if (library || !host.UsesTableArt(game) || ContentPackStore.InSomeoneElsesRoom)
            {
                editorOtherArt = new ContentArtService(library
                    ? ContentPackStore.ForLibrary(host.EnsureProfile(), true) // doc 63: always the profile
                    : ContentPackStore.ForOwnEdits(host.EnsureProfile()));
                editorOtherArt.UseGame(game);
            }

            editorPlainModel = library ? PlayerLibrary.PlainModelOf(game) : null;

            editorGame = game;
            editorCards = EditorArt.Store.LoadCards(EditorArt.GameId);
            editorDecks = EditorArt.Store.LoadDecks(EditorArt.GameId);
            editorArtFolder = GameContent.ArtFolderOf(game);
            editorGameCards.Clear();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int s = 0; !library && s < game.ContentSets.Count; s++)
            {
                GameContentSet set = game.ContentSets[s];
                for (int c = 0; set != null && c < set.Cards.Count; c++)
                {
                    CardDefinition card = set.Cards[c];
                    // Controller input cards are part of the controller, not of the game's deck.
                    if (card != null && card.RepresentedControllerInput == null && seen.Add(card.StableId)) editorGameCards.Add(card);
                }
            }

            editorDraft = editorGameCards.Count > 0 ? DraftForGameCard(editorGameCards[0]) : FirstRecordDraft();
            return previous;
        }

        internal void CycleEditorGame(int step, CardEditorTyped typed)
        {
            if (editorGames.Count < 2) return;
            DropUnsavedNewCard();
            int index = Math.Max(0, editorGames.IndexOf(editorGame));
            GameDefinition next = editorGames[((index + step) % editorGames.Count + editorGames.Count) % editorGames.Count];
            editorGamePicked = next;
            ContentArtService previous = UseEditorGame(next);
            TakeEditorUndo();
            ShowCardEditor(PlayerLibrary.IsLibrary(next) ? "Now editing your own cards (Your cards)." : $"Now editing {next.DisplayName}'s cards.");
            previous?.Dispose();
        }

        // The table is going away: the picture service made for another game goes with it.
        internal void DisposeCardEditor()
        {
            editorOtherArt?.Dispose();
            editorOtherArt = null;
        }

        internal void ShowCardEditor(string status)
        {
            if (host.runtimeUi == null || editorCards == null) return;
            if (cardEditorActions == null)
            {
                cardEditorActions = new CardEditorActions
                {
                    CycleGame = CycleEditorGame,
                    Select = SelectEditorCard,
                    NewCard = NewEditorCard,
                    CycleWorksLike = (step, typed) => { CycleEditorWorksLike(step, typed); AutoSaveAfterChange(); },
                    ToggleDeck = (deck, typed) => { ToggleEditorDeck(deck, typed); AutoSaveAfterChange(); },
                    ChangeDeckCopies = (deck, step, typed) => { ChangeEditorDeckCopies(deck, step, typed); AutoSaveAfterChange(); },
                    NewDeck = NewEditorDeck,
                    // Auto-save (owner, 2026-10-30): every change to the card is written at once.
                    ChoosePicture = (front, typed) => { ChooseEditorPicture(front, typed); AutoSaveAfterChange(); },
                    ClearPicture = (front, typed) => { ClearEditorPicture(front, typed); AutoSaveAfterChange(); },
                    CycleIcon = (place, typed) => { CycleEditorIcon(place, typed); AutoSaveAfterChange(); },
                    CycleSign = (step, typed) => { CycleEditorSign(step, typed); AutoSaveAfterChange(); },
                    CycleSignPlace = (step, typed) => { CycleEditorSignPlace(step, typed); AutoSaveAfterChange(); },
                    CycleFrame = (step, typed) => { CycleEditorFrame(step, typed); AutoSaveAfterChange(); },
                    AutoSave = AutoSaveEditorCard,
                    SetSize = (large, typed) => { SetEditorSize(large, typed); AutoSaveAfterChange(); },
                    SetFit = (fit, typed) => { SetEditorFit(fit, typed); AutoSaveAfterChange(); },
                    SetWholeCard = (whole, typed) => { SetEditorWholeCard(whole, typed); AutoSaveAfterChange(); },
                    Duplicate = DuplicateEditorCard,
                    ImportFolder = ImportEditorFolder,
                    Undo = UndoEditorCard,
                    Save = SaveEditorCard,
                    Reset = ResetEditorCard,
                    Delete = DeleteEditorCard,
                    Close = CloseCardEditor,
                };
            }

            string gameName = editorGame.DisplayName ?? string.Empty;
            CardEditorModel model = new CardEditorModel
            {
                Title = "CARD EDITOR",
                GameName = gameName,
                CanChangeGame = editorGames.Count > 1,
                DeckSummary = EditorDeckSummary(gameName),
                Rows = BuildEditorRows(),
                Status = string.IsNullOrEmpty(status)
                    ? ContentPackStore.InSomeoneElsesRoom ? CardEditorRoomHint
                        : EditorArt.GameArtIsLocked ? ContentArtService.GameArtLockedMessage // ART-LOCK: why Replace is off
                        : CardEditorHint
                    : status,
                Saved = editorAutoSaved,
                CanImport = PictureFilePicker.IsAvailable && !EditorArt.GameArtIsLocked, // ART-LOCK: not into a shipped game
                ShowWorksLike = !EditingLibrary, // doc 63
            };
            editorLastStatus = status ?? string.Empty;

            CardEditorDraft draft = editorDraft;
            if (draft != null)
            {
                CardDefinition model0 = FindEditorGameCard(draft.WorksLikeId);
                bool changed = !draft.IsNew && FindEditorChange(draft.Id) != null;
                model.Heading = draft.IsNew
                    ? (draft.IsSaved ? "YOUR CARD" : "NEW CARD (NOT SAVED YET)")
                    : (changed ? "GAME CARD (CHANGED)" : "GAME CARD");
                model.IdText = $"ID {draft.Id}";
                model.Code = draft.Code;
                model.CodeEditable = draft.IsNew;
                model.Name = draft.Name;
                model.Description = draft.Description;
                model.Cost = draft.Cost;
                model.WorksLike = EditingLibrary
                    ? "A plain card: no game rules" // doc 63: "Your cards" need no "Works like"
                    : model0 == null
                    ? "?"
                    : draft.IsNew ? $"{model0.DisplayName} ({model0.Category})" : $"Itself ({model0.Category})";
                model.CanChangeWorksLike = draft.IsNew && editorGameCards.Count > 1;
                model.Front = DraftPicture(draft.FrontKey, model0, true);
                // Owner, 2026-12-22: at a Trap Floor table every card shows the game's shared back (BackArt), so the
                // studio shows that back for the game's cards, as in play.
                Texture2D sharedBack = EditorSharedBack();
                model.Back = sharedBack != null ? sharedBack : DraftPicture(draft.BackKey, model0, false);
                // ART-LOCK (owner, 2026-12-22): a shipped game's own cards keep their pictures; your new cards are yours.
                bool picturesLocked = EditorArt.GameArtIsLocked && !draft.IsNew;
                model.CanChoosePictures = PictureFilePicker.IsAvailable && !picturesLocked;
                model.CanClearFront = !picturesLocked
                    && (draft.IsNew ? draft.FrontKey.Length > 0 : !SameArtKey(draft.FrontKey, model0?.FrontArtworkReference));
                model.CanClearBack = !picturesLocked && sharedBack == null && !SameArtKey(draft.BackKey, model0?.BackArtworkReference);
                model.CanReset = true;
                model.ResetText = draft.IsNew ? "Undo edits" : "Reset to the game's card";
                model.CanDelete = draft.IsNew;
                model.Decks = BuildEditorDeckRows(draft, gameName);
                CardFrameStyle frameStyle = EditorFrameStyle;
                model.IconAtlas = frameStyle != null && frameStyle.SymbolAtlas != null ? frameStyle.SymbolAtlas : CardIconAtlas.Texture;
                model.IconCells = EditorIconCells(draft);
                model.CanChangeIcons = !picturesLocked;
                int signPlace = SignPlace(draft.Icons);
                model.SignName = signPlace < 0 ? "None: any slot" : draft.Icons[signPlace].ToString();
                model.SignPlace = signPlace < 0 ? "-" : IconPlaceName((CardIconPlace)signPlace);
                model.CanChangeSign = !picturesLocked; // the sign belongs to the art: locked with it
                FillEditorFrame(model, frameStyle, draft);
                model.Large = draft.Large;
                model.FitPicture = draft.FitPicture;
                model.WholeCard = draft.WholeCard;
                model.CanDuplicate = true;
            }

            if (!host.runtimeUi.ShowCardEditor(model, cardEditorActions))
            {
                host.ShowMessage("The card editor is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs.");
            }
        }

        internal List<CardEditorRowModel> BuildEditorRows()
        {
            List<CardEditorRowModel> rows = new List<CardEditorRowModel>(editorGameCards.Count + editorCards.cards.Count + 1);
            for (int i = 0; i < editorGameCards.Count; i++)
            {
                CardDefinition card = editorGameCards[i];
                CardChangeRecord change = FindEditorChange(card.StableId);
                string name = change != null && change.changeName ? change.name : card.DisplayName;
                int copies = change != null && change.changeQuantity ? change.quantity : card.Quantity;
                string front = change != null && change.changeFrontArt ? change.frontArtKey : card.FrontArtworkReference;
                rows.Add(new CardEditorRowModel(
                    card.StableId,
                    name,
                    $"{(change != null ? "Changed" : "Game card")} · {card.Category} · {CopiesText(copies)}",
                    DraftPicture(front, card, true),
                    editorDraft != null && !editorDraft.IsNew && editorDraft.Id == card.StableId));
            }

            for (int i = 0; i < editorCards.cards.Count; i++)
            {
                PlayerCardRecord record = editorCards.cards[i];
                if (record == null) continue;
                CardDefinition model = FindEditorModel(record.behavesLike);
                string code = string.IsNullOrWhiteSpace(record.code) ? string.Empty : $"{record.code} · ";
                string kind = EditingLibrary ? "Your card" : $"Your card · works like {(model != null ? model.DisplayName : "?")}";
                rows.Add(new CardEditorRowModel(
                    record.id,
                    string.IsNullOrWhiteSpace(record.name) ? "(no name)" : record.name,
                    $"{code}{kind} · {CopiesText(record.quantity)}",
                    DraftPicture(FrontKeyOf(record), model, true),
                    editorDraft != null && editorDraft.IsNew && editorDraft.Id == record.id));
            }

            if (editorDraft != null && editorDraft.IsNew && !editorDraft.IsSaved)
            {
                rows.Add(new CardEditorRowModel(editorDraft.Id, string.IsNullOrWhiteSpace(editorDraft.Name) ? "New card" : editorDraft.Name,
                    "New card · not saved yet", DraftPicture(editorDraft.FrontKey, FindEditorGameCard(editorDraft.WorksLikeId), true), true));
            }

            return rows;
        }

        // ---------- actions ----------

        internal void SelectEditorCard(string cardId)
        {
            DropUnsavedNewCard();
            editorAutoSaved = false;
            CardDefinition card = FindEditorGameCard(cardId);
            if (card != null)
            {
                editorDraft = DraftForGameCard(card);
            }
            else
            {
                PlayerCardRecord record = FindEditorRecord(cardId);
                if (record != null) editorDraft = DraftForRecord(record);
            }

            TakeEditorUndo();
            ShowCardEditor(string.Empty);
        }

        internal void NewEditorCard(CardEditorTyped typed)
        {
            // RULES-SHEET (R3): client limit, the cards one player may make in all games together.
            HashSet<string> made = host.PlayerGamesPanel.MadeCardIds(out bool counted);
            if (counted && made.Count >= PlayerGamesPresenter.MaximumMadeCards)
            {
                ShowCardEditor($"You have made {made.Count} cards, the most a player can have ({PlayerGamesPresenter.MaximumMadeCards}). "
                    + "Delete one to make a new card.");
                return;
            }

            DropUnsavedNewCard();
            editorAutoSaved = false;
            CardDefinition model = editorDraft != null ? FindEditorGameCard(editorDraft.WorksLikeId) : null;
            if (model == null && editorGameCards.Count > 0) model = editorGameCards[0];
            if (model == null) model = editorPlainModel; // doc 63: a card of yours in "Your cards"
            if (model == null) return;
            editorDraft = new CardEditorDraft
            {
                IsNew = true,
                Id = PlayerCardsFile.NewCardId(),
                Name = "New card",
                Copies = 1,
                WorksLikeId = model.StableId,
                BackKey = model.BackArtworkReference ?? string.Empty,
                // Owner, 2026-11-21: a new card's picture is the whole card (a card from a bought game), fitted whole.
                WholeCard = true,
                FitPicture = true,
            };
            CopyIcons(model, editorDraft.Icons); // a new card starts with the icons of the card it works like
            editorDraft.Frame = model.FrameVariant; // and its frame
            editorDraft.Large = ModelIsLarge(model); // and its size
            TakeEditorUndo();
            ShowCardEditor(EditingLibrary
                ? "A new card. Give it a name, a cost if it has one and its pictures; each change is saved as you make it."
                : "A new card. Give it a name, pick the card it works like and its pictures; each change is saved as you make it.");
        }

        // In a deck or not: the tick puts one copy in, or takes every copy out.
        internal void ToggleEditorDeck(string deckId, CardEditorTyped typed)
        {
            if (editorDraft == null) return;
            ApplyTyped(typed);
            SetDraftDeckCopies(deckId, DraftDeckCopies(deckId) > 0 ? 0 : 1);
        }

        internal void ChangeEditorDeckCopies(string deckId, int step, CardEditorTyped typed)
        {
            if (editorDraft == null) return;
            ApplyTyped(typed);
            SetDraftDeckCopies(deckId, DraftDeckCopies(deckId) + step);
        }

        internal void SetDraftDeckCopies(string deckId, int copies)
        {
            copies = Mathf.Clamp(copies, 0, CardEditorMaximumCopies);
            if (deckId == GameDeckId)
            {
                editorDraft.Copies = copies;
                ShowCardEditor(copies == 0 ? "Out of the game's deck: the card is not used in play." : string.Empty);
                return;
            }

            editorDraft.DeckCopies[deckId] = copies;
            ShowCardEditor(string.Empty);
        }

        internal int DraftDeckCopies(string deckId) =>
            deckId == GameDeckId
                ? editorDraft.Copies
                : editorDraft.DeckCopies.TryGetValue(deckId, out int copies) ? copies : 0;

        // A new deck of yours for this game; the card being edited is ticked into it (Save keeps it there).
        internal void NewEditorDeck(CardEditorTyped typed)
        {
            if (editorDraft == null) return;
            ApplyTyped(typed);
            PlayerDeckRecord deck = new PlayerDeckRecord
            {
                id = PlayerCardsFile.NewCardId(),
                name = $"My deck {editorDecks.decks.Count + 1}",
            };
            editorDecks.decks.Add(deck);
            EditorArt.Store.SaveDecks(EditorArt.GameId, editorDecks);
            editorDraft.DeckCopies[deck.id] = 1;
            ShowCardEditor($"Added {deck.name} with this card ticked in it; decks are renamed in Decks.");
        }

        internal void CycleEditorWorksLike(int step, CardEditorTyped typed)
        {
            if (editorDraft == null || !editorDraft.IsNew || editorGameCards.Count == 0) return;
            ApplyTyped(typed);
            int index = 0;
            for (int i = 0; i < editorGameCards.Count; i++)
            {
                if (editorGameCards[i].StableId == editorDraft.WorksLikeId) index = i;
            }

            CardDefinition previous = editorGameCards[index];
            CardDefinition next = editorGameCards[((index + step) % editorGameCards.Count + editorGameCards.Count) % editorGameCards.Count];
            editorDraft.WorksLikeId = next.StableId;
            if (SameArtKey(editorDraft.BackKey, previous.BackArtworkReference))
            {
                editorDraft.BackKey = next.BackArtworkReference ?? string.Empty; // the back follows the model unless chosen
            }

            ShowCardEditor($"Works like {next.DisplayName}: in play it does what {next.DisplayName} does.");
        }

        internal void ChooseEditorPicture(bool front, CardEditorTyped typed)
        {
            if (editorDraft == null) return;
            ApplyTyped(typed);
            if (EditorArt.GameArtIsLocked && !editorDraft.IsNew) // ART-LOCK: the game's own card keeps its pictures
            {
                ShowCardEditor(ContentArtService.GameArtLockedMessage);
                return;
            }

            if (!PictureFilePicker.TryPick(front ? "Choose the card's front picture" : "Choose the card's back picture", out string path))
            {
                ShowCardEditor(string.Empty);
                return;
            }

            string key = PlayerContent.DefaultArtKey(editorArtFolder, editorDraft.Id, front);
            if (!StoreShapedPicture(key, path, editorDraft.FitPicture, out string message))
            {
                ShowCardEditor(message);
                return;
            }

            if (front) editorDraft.FrontKey = key;
            else editorDraft.BackKey = key;
            ShowCardEditor(message);
        }

        internal void ClearEditorPicture(bool front, CardEditorTyped typed)
        {
            if (editorDraft == null) return;
            ApplyTyped(typed);
            if (EditorArt.GameArtIsLocked && !editorDraft.IsNew) // ART-LOCK
            {
                ShowCardEditor(ContentArtService.GameArtLockedMessage);
                return;
            }

            CardDefinition model = FindEditorGameCard(editorDraft.WorksLikeId);
            if (front)
            {
                editorDraft.FrontKey = editorDraft.IsNew ? string.Empty : model?.FrontArtworkReference ?? string.Empty;
            }
            else
            {
                editorDraft.BackKey = model?.BackArtworkReference ?? string.Empty;
            }

            ShowCardEditor(editorDraft.IsNew
                ? "Picture cleared."
                : "The game's picture is back.");
        }

        // ICON-1: a click on an icon place shows the next icon there (None, Square ... Minus, None).
        internal void CycleEditorIcon(int place, CardEditorTyped typed)
        {
            if (editorDraft == null || place < 0 || place >= CardDefinition.EdgeIconCount) return;
            ApplyTyped(typed);
            ConsoleSymbol next = (ConsoleSymbol)(((int)editorDraft.Icons[place] + 1) % IconChoiceCount);
            editorDraft.Icons[place] = next;
            string where = IconPlaceName((CardIconPlace)place);
            ShowCardEditor(next == ConsoleSymbol.None
                ? $"No icon at the {where}."
                : $"{next} at the {where}: the card fits Console slots marked {next} and turns so this icon faces the mat.");
        }

        // SIGN-1 (owner, 2026-12-22): a card's Console sign is data, not drawn (the art prints it): one symbol on one
        // edge or corner, kept in the card's icon places (ICON-1), so snapping and saving are unchanged. No sign: the
        // card fits any Console slot.
        internal void CycleEditorSign(int step, CardEditorTyped typed)
        {
            if (editorDraft == null || SignLocked()) return;
            ApplyTyped(typed);
            int place = SignPlace(editorDraft.Icons);
            ConsoleSymbol current = place < 0 ? ConsoleSymbol.None : editorDraft.Icons[place];
            ConsoleSymbol next = (ConsoleSymbol)(((((int)current + step) % IconChoiceCount) + IconChoiceCount) % IconChoiceCount);
            SetSign(editorDraft.Icons, place < 0 ? (int)CardIconPlace.Right : place, next);
            ShowCardEditor(next == ConsoleSymbol.None
                ? "No sign: the card fits any Console slot."
                : $"{next} sign: the card snaps only to Console slots marked {next}, its sign facing the mat.");
        }

        internal void CycleEditorSignPlace(int step, CardEditorTyped typed)
        {
            if (editorDraft == null || SignLocked()) return;
            ApplyTyped(typed);
            int place = SignPlace(editorDraft.Icons);
            if (place < 0)
            {
                ShowCardEditor("Choose a sign first: with none, the card fits any Console slot.");
                return;
            }

            int count = CardDefinition.EdgeIconCount;
            int next = (((place + step) % count) + count) % count;
            SetSign(editorDraft.Icons, next, editorDraft.Icons[place]);
            ShowCardEditor($"The sign is on the {IconPlaceName((CardIconPlace)next)}.");
        }

        private bool SignLocked()
        {
            if (!EditorArt.GameArtIsLocked || editorDraft.IsNew) return false;
            ShowCardEditor(ContentArtService.GameArtLockedMessage);
            return true;
        }

        // The first icon place with a symbol, or -1.
        internal static int SignPlace(ConsoleSymbol[] icons)
        {
            for (int i = 0; icons != null && i < icons.Length; i++)
            {
                if (icons[i] != ConsoleSymbol.None) return i;
            }

            return -1;
        }

        private static void SetSign(ConsoleSymbol[] icons, int place, ConsoleSymbol symbol)
        {
            for (int i = 0; i < icons.Length; i++) icons[i] = ConsoleSymbol.None;
            if (place >= 0 && place < icons.Length) icons[place] = symbol;
        }

        // ---------- frame (FRAME-1) ----------

        // The frame style of the game being edited (its own, else the platform's default).
        internal CardFrameStyle EditorFrameStyle => editorGame != null ? editorGame.CardFrameStyle : CardFrameStyle.Default;

        internal void FillEditorFrame(CardEditorModel model, CardFrameStyle style, CardEditorDraft draft)
        {
            // NOFRAME (owner, 2026-12-22: "I really don't need custom borders for Trap Floor or any"): every card's picture
            // is the whole card, as on the table (TabletopComposition.ApplyCardIcons): no frame, no tabs, nothing to pick.
            model.FrameTexture = null;
            model.FrameColor = Color.white;
            model.SideTabTexture = null;
            model.CornerTabTexture = null;
            model.TabColor = Color.white;
            model.TabShown = new bool[CardDefinition.EdgeIconCount];
            model.FrameName = "No frame: the picture is the whole card";
            model.CanChangeFrame = false;
        }

        internal static string EditorFrameName(CardFrameStyle style, string frame)
        {
            if (style == null) return "No frame style yet (Console Cards > Cards > Create Missing Card Frame Style)";
            CardFrameVariant variant = style.Variant(frame);
            if (variant == null) return "This game's frame style has no frames";
            if (string.IsNullOrEmpty(frame)) return $"Game default ({variant.DisplayName})";
            return style.IndexOf(frame) >= 0 ? variant.DisplayName : $"{frame} (not found: game default)";
        }

        // Game default, then each frame of the game's style, round and round.
        internal void CycleEditorFrame(int step, CardEditorTyped typed)
        {
            CardFrameStyle style = EditorFrameStyle;
            if (editorDraft == null || style == null || style.Variants.Count == 0) return;
            ApplyTyped(typed);
            int count = style.Variants.Count + 1;
            int index = string.IsNullOrEmpty(editorDraft.Frame) ? 0 : style.IndexOf(editorDraft.Frame) + 1;
            index = (((index + step) % count) + count) % count;
            editorDraft.Frame = index == 0 ? string.Empty : style.Variants[index - 1].Id;
            ShowCardEditor($"Frame: {EditorFrameName(style, editorDraft.Frame)}.");
        }

        // None plus the 8 symbols.
        internal const int IconChoiceCount = 9;

        internal Rect[] EditorIconCells(CardEditorDraft draft)
        {
            Rect[] cells = new Rect[CardDefinition.EdgeIconCount];
            for (int i = 0; i < cells.Length; i++) cells[i] = CardIconAtlas.Cell(draft.Icons[i]);
            return cells;
        }

        internal static string IconPlaceName(CardIconPlace place)
        {
            switch (place)
            {
                case CardIconPlace.Top: return "top";
                case CardIconPlace.Right: return "right side";
                case CardIconPlace.Bottom: return "bottom";
                case CardIconPlace.Left: return "left side";
                case CardIconPlace.TopRight: return "top right corner";
                case CardIconPlace.BottomRight: return "bottom right corner";
                case CardIconPlace.BottomLeft: return "bottom left corner";
                default: return "top left corner";
            }
        }

        internal static void CopyIcons(ConsoleSymbol[] from, ConsoleSymbol[] into)
        {
            for (int i = 0; i < into.Length; i++) into[i] = from != null && i < from.Length ? from[i] : ConsoleSymbol.None;
        }

        internal static void CopyIcons(CardDefinition card, ConsoleSymbol[] into)
        {
            for (int i = 0; i < into.Length; i++) into[i] = card != null ? card.EdgeSymbol((CardIconPlace)i) : ConsoleSymbol.None;
        }

        internal void SaveEditorCard(CardEditorTyped typed)
        {
            CardEditorDraft draft = editorDraft;
            if (draft == null) return;
            ApplyTyped(typed);
            if (!TrySaveEditorDraft(draft, out string problem))
            {
                editorAutoSaved = false;
                ShowCardEditor(problem);
                return;
            }

            editorAutoSaved = true;
            ShowCardEditor($"Saved {draft.Name}. Start a new table (Table > New table…) to play with it.");
        }

        // ---------- auto-save (owner, 2026-10-30: "do the saving part too") ----------

        internal bool editorAutoSaved;
        internal string editorLastStatus = string.Empty;

        // Typing (when a field is left), choosing another card and leaving the studio save the card as it is typed. No
        // panel refresh here: the view shows the tick itself, and the list catches up on the next refresh.
        internal bool AutoSaveEditorCard(CardEditorTyped typed)
        {
            CardEditorDraft draft = editorDraft;
            if (draft == null) return false;
            ApplyTyped(typed);
            if (IsUntouchedNewCard(draft)) return false;
            editorAutoSaved = TrySaveEditorDraft(draft, out _);
            return editorAutoSaved;
        }

        // After a picture, icon, frame, model or deck change: save and show the panel again with the tick (or why not).
        internal void AutoSaveAfterChange()
        {
            CardEditorDraft draft = editorDraft;
            if (draft == null || IsUntouchedNewCard(draft)) return;
            if (TrySaveEditorDraft(draft, out string problem))
            {
                editorAutoSaved = true;
                ShowCardEditor(editorLastStatus);
                return;
            }

            editorAutoSaved = false;
            ShowCardEditor("Not saved yet: " + problem);
        }

        // A new card nobody has named, described or given a picture yet is not saved on its own.
        internal static bool IsUntouchedNewCard(CardEditorDraft draft) =>
            draft.IsNew && !draft.IsSaved && string.Equals(draft.Name, "New card", StringComparison.Ordinal)
            && string.IsNullOrEmpty(draft.FrontKey) && string.IsNullOrEmpty(draft.Description);

        // Checks the card and writes it with its decks; false with the reason when it cannot be saved.
        internal bool TrySaveEditorDraft(CardEditorDraft draft, out string problem)
        {
            string name = draft.Name.Trim();
            if (name.Length == 0)
            {
                problem = "Give the card a name first.";
                return false;
            }

            draft.Name = name;
            if (EditingLibrary)
            {
                draft.Cost = (draft.Cost ?? string.Empty).Trim(); // doc 63: plain words, kept as typed ("2 gems")
            }
            else if (!InputCostNotation.TryParse(draft.Cost, out InputCostData costData, out string costError))
            {
                problem = $"The cost could not be read: {costError}. Write it like Up + A/B/X/Y.";
                return false;
            }
            else
            {
                draft.Cost = InputCostNotation.Format(costData);
            }

            draft.Copies = Mathf.Clamp(draft.Copies, 0, CardEditorMaximumCopies);
            if (draft.IsNew && !TryCleanCode(draft, out string codeError))
            {
                problem = codeError;
                return false;
            }

            if (draft.IsNew) SaveNewCardRecord(draft);
            else SaveGameCardChange(draft);
            if (!EditorArt.Store.SaveCards(EditorArt.GameId, editorCards))
            {
                problem = "Your cards could not be saved; the console says why.";
                return false;
            }

            SaveDraftDecks(draft);

            draft.IsSaved = true;
            RemoveUnusedEditorPictures(draft.Id);
            problem = string.Empty;
            return true;
        }

        internal void ResetEditorCard()
        {
            CardEditorDraft draft = editorDraft;
            if (draft == null) return;
            if (!draft.IsNew)
            {
                CardChangeRecord change = FindEditorChange(draft.Id);
                if (change != null)
                {
                    editorCards.changes.Remove(change);
                    EditorArt.Store.SaveCards(EditorArt.GameId, editorCards);
                }

                RemoveUnusedEditorPictures(draft.Id);
                CardDefinition card = FindEditorGameCard(draft.Id);
                editorDraft = card != null ? DraftForGameCard(card) : null;
                ShowCardEditor(change != null ? "Back to the game's own card." : "Edits undone.");
                return;
            }

            PlayerCardRecord record = FindEditorRecord(draft.Id);
            if (record != null)
            {
                editorDraft = DraftForRecord(record);
                ShowCardEditor("Edits undone.");
                return;
            }

            string worksLike = draft.WorksLikeId;
            DropUnsavedNewCard();
            CardDefinition model = FindEditorGameCard(worksLike);
            editorDraft = DraftAfterDrop(model);
            ShowCardEditor("The new card was dropped.");
        }

        internal void DeleteEditorCard()
        {
            CardEditorDraft draft = editorDraft;
            if (draft == null || !draft.IsNew) return;
            string name = string.IsNullOrWhiteSpace(draft.Name) ? "the card" : draft.Name;
            PlayerCardRecord record = FindEditorRecord(draft.Id);
            if (record != null)
            {
                editorCards.cards.Remove(record);
                EditorArt.Store.SaveCards(EditorArt.GameId, editorCards);
                RemoveFromDecks(draft.Id);
            }

            RemoveEditorPicture(PlayerContent.DefaultArtKey(editorArtFolder, draft.Id, true));
            RemoveEditorPicture(PlayerContent.DefaultArtKey(editorArtFolder, draft.Id, false));
            CardDefinition model = FindEditorGameCard(draft.WorksLikeId);
            editorDraft = DraftAfterDrop(model);
            ShowCardEditor($"Deleted {name}.");
        }

        internal void CloseCardEditor()
        {
            DropUnsavedNewCard();
            host.runtimeUi?.CloseCardEditor();
            DisposeCardEditor();
            host.RefreshLibraryLook(); // doc 63: the table shows "Your cards" as just saved
            host.GameSelectPanel.ReturnToGameSelect();
        }

        // ---------- saving ----------

        internal void SaveNewCardRecord(CardEditorDraft draft)
        {
            PlayerCardRecord record = FindEditorRecord(draft.Id);
            if (record == null)
            {
                record = new PlayerCardRecord { id = draft.Id };
                editorCards.cards.Add(record);
            }

            CardDefinition model = FindEditorGameCard(draft.WorksLikeId);
            record.code = draft.Code;
            record.name = draft.Name;
            record.description = draft.Description;
            record.behavesLike = EditingLibrary ? string.Empty : draft.WorksLikeId; // doc 63: library cards are plain
            record.quantity = draft.Copies;
            record.cost = draft.Cost;
            record.frontArtKey = draft.FrontKey;
            record.backArtKey = SameArtKey(draft.BackKey, model?.BackArtworkReference) ? string.Empty : draft.BackKey;
            record.icons = CardDefinition.FormatEdgeSymbols(draft.Icons);
            record.frame = draft.Frame ?? string.Empty;
            record.size = draft.Large == ModelIsLarge(model) ? string.Empty : PlayerContent.SizeWord(draft.Large ? CardSizeClass.Large : CardSizeClass.Standard);
            record.fitPicture = draft.FitPicture;
            record.wholeCard = draft.WholeCard;
        }

        // Only what differs from the game's card is kept; with nothing different the change is removed.
        internal void SaveGameCardChange(CardEditorDraft draft)
        {
            CardDefinition card = FindEditorGameCard(draft.Id);
            if (card == null) return;
            CardChangeRecord change = new CardChangeRecord { cardId = card.StableId };
            if (!string.Equals(draft.Name, card.DisplayName, StringComparison.Ordinal))
            {
                change.changeName = true;
                change.name = draft.Name;
            }

            if (!string.Equals(draft.Description ?? string.Empty, card.Description ?? string.Empty, StringComparison.Ordinal))
            {
                change.changeDescription = true;
                change.description = draft.Description;
            }

            if (draft.Copies != card.Quantity)
            {
                change.changeQuantity = true;
                change.quantity = draft.Copies;
            }

            if (!string.Equals(draft.Cost, CostText(card), StringComparison.Ordinal))
            {
                change.changeCost = true;
                change.cost = draft.Cost;
            }

            if (!SameArtKey(draft.FrontKey, card.FrontArtworkReference))
            {
                change.changeFrontArt = true;
                change.frontArtKey = draft.FrontKey;
            }

            if (!SameArtKey(draft.BackKey, card.BackArtworkReference))
            {
                change.changeBackArt = true;
                change.backArtKey = draft.BackKey;
            }

            string icons = CardDefinition.FormatEdgeSymbols(draft.Icons);
            if (!string.Equals(icons, card.EdgeSymbolsText, StringComparison.Ordinal))
            {
                change.changeIcons = true;
                change.icons = icons;
            }

            if (!string.Equals(draft.Frame ?? string.Empty, card.FrameVariant, StringComparison.OrdinalIgnoreCase))
            {
                change.changeFrame = true;
                change.frame = draft.Frame ?? string.Empty;
            }

            if (draft.Large != ModelIsLarge(card))
            {
                change.changeSize = true;
                change.size = PlayerContent.SizeWord(draft.Large ? CardSizeClass.Large : CardSizeClass.Standard);
            }

            change.fitPicture = draft.FitPicture;

            // STUDIO-ORDER (2026-12-22): a card's change keeps its place in cards.json. It was taken out and added at the
            // end on every save, so choosing a card (which saves the one left) reordered the file and showed as an edit.
            CardChangeRecord existing = FindEditorChange(card.StableId);
            int at = existing != null ? editorCards.changes.IndexOf(existing) : -1;
            if (at >= 0) editorCards.changes.RemoveAt(at);
            if (!change.HasAnyChange) return;
            if (at >= 0) editorCards.changes.Insert(at, change);
            else editorCards.changes.Add(change);
        }

        internal bool TryCleanCode(CardEditorDraft draft, out string error)
        {
            error = string.Empty;
            string code = draft.Code.Trim().ToUpperInvariant();
            if (code.Length > CardEditorMaximumCodeLength)
            {
                error = $"A short code has at most {CardEditorMaximumCodeLength} letters.";
                return false;
            }

            for (int i = 0; i < code.Length; i++)
            {
                char c = code[i];
                if (!char.IsLetterOrDigit(c) && c != '-')
                {
                    error = "A short code uses letters, digits and '-' only.";
                    return false;
                }
            }

            for (int i = 0; code.Length > 0 && i < editorCards.cards.Count; i++)
            {
                PlayerCardRecord other = editorCards.cards[i];
                if (other != null && other.id != draft.Id && string.Equals(other.code, code, StringComparison.OrdinalIgnoreCase))
                {
                    error = $"{other.name} already uses the code {code}.";
                    return false;
                }
            }

            draft.Code = code;
            return true;
        }

        internal void RemoveFromDecks(string cardId)
        {
            bool changed = false;
            for (int d = 0; d < editorDecks.decks.Count; d++)
            {
                if (editorDecks.decks[d] == null) continue;
                changed |= editorDecks.decks[d].cards.RemoveAll(entry => entry != null && entry.cardId == cardId) > 0;
                List<PlayerDeckPart> parts = editorDecks.decks[d].parts; // doc 63
                for (int p = 0; parts != null && p < parts.Count; p++)
                {
                    if (parts[p]?.cards != null) changed |= parts[p].cards.RemoveAll(entry => entry != null && entry.cardId == cardId) > 0;
                }
            }

            if (changed) EditorArt.Store.SaveDecks(EditorArt.GameId, editorDecks);
        }

        // The card's copies in each of your decks, as the draft says.
        internal void SaveDraftDecks(CardEditorDraft draft)
        {
            bool changed = false;
            for (int d = 0; d < editorDecks.decks.Count; d++)
            {
                PlayerDeckRecord deck = editorDecks.decks[d];
                if (deck == null) continue;
                int saved = SavedDeckCopies(deck, draft.Id);
                int wanted = draft.DeckCopies.TryGetValue(deck.id, out int copies) ? copies : 0;
                if (saved == wanted) continue;
                deck.SetWholeCopies(draft.Id, wanted); // doc 63: a deck split into parts keeps its parts
                changed = true;
            }

            if (changed) EditorArt.Store.SaveDecks(EditorArt.GameId, editorDecks);
        }

        internal static int SavedDeckCopies(PlayerDeckRecord deck, string cardId)
        {
            int copies = 0;
            for (int i = 0; i < deck.cards.Count; i++)
            {
                PlayerDeckEntry entry = deck.cards[i];
                if (entry != null && string.Equals(entry.cardId, cardId, StringComparison.OrdinalIgnoreCase)) copies += entry.count;
            }

            return copies;
        }

        // ---------- the game's deck and the "In decks" list ----------

        // "TRAP FLOOR DECK · 48 CARDS": every card's copies in the game, as edited now (yours included).
        internal string EditorDeckSummary(string gameName)
        {
            int total = 0;
            int yours = 0;
            for (int i = 0; i < editorGameCards.Count; i++)
            {
                CardDefinition card = editorGameCards[i];
                if (editorDraft != null && !editorDraft.IsNew && editorDraft.Id == card.StableId)
                {
                    total += editorDraft.Copies;
                    continue;
                }

                CardChangeRecord change = FindEditorChange(card.StableId);
                total += change != null && change.changeQuantity ? change.quantity : card.Quantity;
            }

            for (int i = 0; i < editorCards.cards.Count; i++)
            {
                PlayerCardRecord record = editorCards.cards[i];
                if (record == null) continue;
                int copies = editorDraft != null && editorDraft.IsNew && editorDraft.Id == record.id ? editorDraft.Copies : record.quantity;
                total += copies;
                yours += copies;
            }

            if (editorDraft != null && editorDraft.IsNew && !editorDraft.IsSaved)
            {
                total += editorDraft.Copies;
                yours += editorDraft.Copies;
            }

            if (EditingLibrary) return $"YOUR CARDS · {total} CARD{(total == 1 ? string.Empty : "S")}"; // doc 63
            string own = yours > 0 ? $" ({yours} of yours)" : string.Empty;
            return $"{gameName.ToUpperInvariant()} DECK · {total} CARD{(total == 1 ? string.Empty : "S")}{own}";
        }

        internal List<CardEditorDeckRowModel> BuildEditorDeckRows(CardEditorDraft draft, string gameName)
        {
            List<CardEditorDeckRowModel> rows = new List<CardEditorDeckRowModel>(1 + editorDecks.decks.Count)
            {
                EditingLibrary
                    ? new CardEditorDeckRowModel(GameDeckId, "All your cards", "Every card of yours, with its copies", draft.Copies) // doc 63
                    : new CardEditorDeckRowModel(GameDeckId, $"{gameName} deck", "The game's own deck: copies in play", draft.Copies),
            };
            for (int d = 0; d < editorDecks.decks.Count; d++)
            {
                PlayerDeckRecord deck = editorDecks.decks[d];
                if (deck == null || string.IsNullOrWhiteSpace(deck.id)) continue;
                int copies = draft.DeckCopies.TryGetValue(deck.id, out int value) ? value : 0;
                int size = 0;
                for (int i = 0; i < deck.cards.Count; i++) size += deck.cards[i] != null ? deck.cards[i].count : 0;
                size += copies - SavedDeckCopies(deck, draft.Id);
                rows.Add(new CardEditorDeckRowModel(deck.id, string.IsNullOrWhiteSpace(deck.name) ? "My deck" : deck.name,
                    $"{(deck.stage > 0 ? "Floor deck" : "Your deck")} · {size} card{(size == 1 ? string.Empty : "s")}", copies));
            }

            return rows;
        }

        internal void FillDeckCopies(CardEditorDraft draft)
        {
            draft.DeckCopies.Clear();
            for (int d = 0; editorDecks != null && d < editorDecks.decks.Count; d++)
            {
                PlayerDeckRecord deck = editorDecks.decks[d];
                if (deck == null || string.IsNullOrWhiteSpace(deck.id)) continue;
                int copies = SavedDeckCopies(deck, draft.Id);
                if (copies > 0) draft.DeckCopies[deck.id] = copies;
            }
        }

        // A card's own pictures (its player art keys) that its saved card no longer uses are removed.
        internal void RemoveUnusedEditorPictures(string cardId)
        {
            string front = PlayerContent.DefaultArtKey(editorArtFolder, cardId, true);
            string back = PlayerContent.DefaultArtKey(editorArtFolder, cardId, false);
            PlayerCardRecord record = FindEditorRecord(cardId);
            CardChangeRecord change = FindEditorChange(cardId);
            if (!SavedUses(record, change, front)) RemoveEditorPicture(front);
            if (!SavedUses(record, change, back)) RemoveEditorPicture(back);
        }

        internal static bool SavedUses(PlayerCardRecord record, CardChangeRecord change, string key) =>
            (record != null && (SameArtKey(record.frontArtKey, key) || SameArtKey(record.backArtKey, key)))
            || (change != null && ((change.changeFrontArt && SameArtKey(change.frontArtKey, key))
                || (change.changeBackArt && SameArtKey(change.backArtKey, key))));

        internal void RemoveEditorPicture(string key)
        {
            if (EditorArt.HasUpload(key)) EditorArt.RemoveUpload(key, out _);
            RemoveEditorPictureSource(key);
        }

        internal void DropUnsavedNewCard()
        {
            if (editorDraft != null && editorDraft.IsNew && !editorDraft.IsSaved)
            {
                RemoveUnusedEditorPictures(editorDraft.Id);
            }
        }

        // ---------- drafts and lookups ----------

        internal CardEditorDraft DraftForGameCard(CardDefinition card)
        {
            CardChangeRecord change = FindEditorChange(card.StableId);
            CardEditorDraft draft = new CardEditorDraft
            {
                IsNew = false,
                IsSaved = true,
                Id = card.StableId,
                Name = change != null && change.changeName ? change.name : card.DisplayName,
                Description = (change != null && change.changeDescription ? change.description : card.Description) ?? string.Empty,
                Copies = change != null && change.changeQuantity ? change.quantity : card.Quantity,
                Cost = change != null && change.changeCost ? change.cost : CostText(card),
                WorksLikeId = card.StableId,
                FrontKey = change != null && change.changeFrontArt ? change.frontArtKey : card.FrontArtworkReference ?? string.Empty,
                BackKey = change != null && change.changeBackArt ? change.backArtKey : card.BackArtworkReference ?? string.Empty,
            };
            if (change != null && change.changeIcons)
            {
                CardDefinition.TryParseEdgeSymbols(change.icons, out ConsoleSymbol[] icons);
                CopyIcons(icons, draft.Icons);
            }
            else
            {
                CopyIcons(card, draft.Icons);
            }

            draft.Frame = change != null && change.changeFrame ? change.frame ?? string.Empty : card.FrameVariant;
            draft.Large = change != null && change.changeSize && PlayerContent.TryReadSize(change.size, out CardSizeClass changed)
                ? changed == CardSizeClass.Large
                : ModelIsLarge(card);
            draft.FitPicture = change != null && change.fitPicture;

            FillDeckCopies(draft);
            return draft;
        }

        // Doc 63: after a card is dropped or deleted, the model's game card; in "Your cards" the first card of yours.
        internal CardEditorDraft DraftAfterDrop(CardDefinition model) =>
            model != null && !ReferenceEquals(model, editorPlainModel) ? DraftForGameCard(model) : FirstRecordDraft();

        internal CardEditorDraft FirstRecordDraft()
        {
            for (int i = 0; editorCards != null && i < editorCards.cards.Count; i++)
            {
                if (editorCards.cards[i] != null && !string.IsNullOrWhiteSpace(editorCards.cards[i].id)) return DraftForRecord(editorCards.cards[i]);
            }

            return null;
        }

        internal CardEditorDraft DraftForRecord(PlayerCardRecord record)
        {
            CardDefinition model = FindEditorModel(record.behavesLike);
            CardEditorDraft draft = new CardEditorDraft
            {
                IsNew = true,
                IsSaved = true,
                Id = record.id,
                Code = record.code ?? string.Empty,
                Name = record.name ?? string.Empty,
                Description = record.description ?? string.Empty,
                Copies = record.quantity,
                Cost = record.cost ?? string.Empty,
                WorksLikeId = model != null ? model.StableId : record.behavesLike ?? string.Empty,
                FrontKey = FrontKeyOf(record),
                BackKey = string.IsNullOrWhiteSpace(record.backArtKey)
                    ? model?.BackArtworkReference ?? string.Empty
                    : record.backArtKey,
            };
            CardDefinition.TryParseEdgeSymbols(record.icons, out ConsoleSymbol[] icons);
            CopyIcons(icons, draft.Icons);
            draft.Frame = record.frame ?? string.Empty;
            draft.Large = PlayerContent.TryReadSize(record.size, out CardSizeClass size) ? size == CardSizeClass.Large : ModelIsLarge(model);
            draft.FitPicture = record.fitPicture;
            draft.WholeCard = record.wholeCard;
            FillDeckCopies(draft);
            return draft;
        }

        // A saved new card shows the picture under its own key (the same key the game uses for it, doc 24 L2-1).
        internal string FrontKeyOf(PlayerCardRecord record)
        {
            if (!string.IsNullOrWhiteSpace(record.frontArtKey)) return record.frontArtKey;
            string key = PlayerContent.DefaultArtKey(editorArtFolder, record.id, true);
            return EditorArt.HasUpload(key) ? key : string.Empty;
        }

        internal void ApplyTyped(CardEditorTyped typed)
        {
            if (editorDraft == null) return;
            if (editorDraft.IsNew) editorDraft.Code = typed.Code.Trim();
            editorDraft.Name = typed.Name;
            editorDraft.Description = typed.Description;
            editorDraft.Cost = typed.Cost.Trim();
        }

        // The picture for a key: yours or a pack's by key, else the model card's own texture when the key is its own.
        internal Texture2D DraftPicture(string key, CardDefinition model, bool front)
        {
            if (string.IsNullOrEmpty(key)) return null;
            Texture2D own = null;
            if (model != null)
            {
                own = front
                    ? (SameArtKey(key, model.FrontArtworkReference) ? model.FrontArtwork : null)
                    : (SameArtKey(key, model.BackArtworkReference) ? model.BackArtwork : null);
            }

            return EditorArt.Resolve(key, own);
        }

        // The back every card of the studio's game shows in play: its first board back (Trap Floor), else null.
        private Texture2D EditorSharedBack()
        {
            GameDefinition game = editorGame;
            if (game == null || EditingLibrary || game.BoardCardBacks == null || game.BoardCardBacks.Count == 0) return null;
            string key = game.BoardCardBackReferences != null && game.BoardCardBackReferences.Count > 0
                ? game.BoardCardBackReferences[0]
                : string.Empty;
            return key.Length > 0 ? EditorArt.Resolve(key, game.BoardCardBacks[0]) : game.BoardCardBacks[0];
        }

        internal CardDefinition FindEditorGameCard(string cardId)
        {
            for (int i = 0; i < editorGameCards.Count; i++)
            {
                if (string.Equals(editorGameCards[i].StableId, cardId, StringComparison.OrdinalIgnoreCase)) return editorGameCards[i];
            }

            // Doc 63: in "Your cards" the plain card is every card's model.
            if (editorPlainModel != null && string.Equals(editorPlainModel.StableId, cardId, StringComparison.OrdinalIgnoreCase)) return editorPlainModel;
            return null;
        }

        // The model of a card of yours by its "works like"; in "Your cards" (no "works like") the plain card.
        internal CardDefinition FindEditorModel(string behavesLike) => FindEditorGameCard(behavesLike) ?? editorPlainModel;

        internal CardChangeRecord FindEditorChange(string cardId)
        {
            for (int i = 0; editorCards != null && i < editorCards.changes.Count; i++)
            {
                CardChangeRecord change = editorCards.changes[i];
                if (change != null && string.Equals(change.cardId, cardId, StringComparison.OrdinalIgnoreCase)) return change;
            }

            return null;
        }

        internal PlayerCardRecord FindEditorRecord(string cardId)
        {
            for (int i = 0; editorCards != null && i < editorCards.cards.Count; i++)
            {
                PlayerCardRecord record = editorCards.cards[i];
                if (record != null && string.Equals(record.id, cardId, StringComparison.OrdinalIgnoreCase)) return record;
            }

            return null;
        }

        internal static string CostText(CardDefinition card) => InputCostNotation.Format(card.ToData().InputCost);

        internal static string CopiesText(int copies) => copies == 1 ? "1 copy" : $"{copies} copies";

        internal static bool SameArtKey(string a, string b) =>
            string.Equals(ArtLibrary.NormalizeKey(a), ArtLibrary.NormalizeKey(b), StringComparison.Ordinal);
    }
}
