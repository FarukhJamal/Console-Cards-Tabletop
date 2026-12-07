using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>
    /// CREATE (design board 4, owner 2026-10-30): MAKE A GAME, the three editors (CARD STUDIO, DECKS, TABLE) and
    /// YOUR GAMES with PLAY, EDIT and ⋯ (Copy, Rename, Delete). The parts are found by name in FE_Create
    /// (Console Cards > UI > Build Board Screens makes it); an older FE_Create without them keeps its Menu rows.
    /// </summary>
    public sealed partial class FrontEndView
    {
        public const int MyGameRowCount = 6;
        private const string CreateGames = "Pages/Create/Games";
        private const string CreateSource = "Pages/Create/From";
        private GameObject editGamesSheet;
        private InputField editGameSearch;
        private ScrollRect editGameScroll;
        private readonly List<EditGameRow> editGameRows = new List<EditGameRow>();
        private string openMenuGameId;
        private string renamingGameId;
        private int openMenuRow = -1;
        private int renamingRow = -1;

        private void BindCreateButtons()
        {
            On("Pages/Create/MakeGame", () => actions?.MakeGame?.Invoke());
            // Doc 63 T1 (owner, 2026-11-21): START FROM < > (an FE_Create built before it has none).
            bool revised = transform.Find("Pages/Create/EditGame") != null;
            string source = revised ? CreateSource : "Pages/Create/MakeGame/From";
            On(source + "/Previous", () => actions?.CycleMakeGameFrom?.Invoke(-1));
            On(source + "/Next", () => actions?.CycleMakeGameFrom?.Invoke(1));
            On("Pages/Create/Tiles/CardStudio", () => actions?.OpenCardEditor?.Invoke());
            On("Pages/Create/Tiles/Decks", () => actions?.OpenDeckEditor?.Invoke());
            On("Pages/Create/Tiles/Table", () => actions?.OpenTableTools?.Invoke());
            if (createBack == null) On("Pages/Create/Footer/Back", Back);
            if (revised)
            {
                BindRevisedCreate();
                return;
            }
            for (int i = 0; i < MyGameRowCount; i++)
            {
                int row = i;
                string at = CreateGames + "/Rows/Row" + i;
                On(at + "/Play", () => WithGame(row, id => actions?.PlayMyGame?.Invoke(id)));
                On(at + "/Edit", () => WithGame(row, id => actions?.EditMyGame?.Invoke(id)));
                On(at + "/More", () => ToggleRowMenu(row));
                On(at + "/Menu/Copy", () => WithGame(row, id => actions?.CopyMyGame?.Invoke(id)));
                On(at + "/Menu/Rename", () => StartRename(row));
                On(at + "/Menu/Delete", () => WithGame(row, id => actions?.DeleteMyGame?.Invoke(id)));
                InputField field = RenameField(row);
                if (field != null)
                {
                    field.onEndEdit.RemoveAllListeners();
                    field.onEndEdit.AddListener(text => FinishRename(row, text));
                }
            }
        }

        private void RenderCreate()
        {
            if (transform.Find(CreateGames) == null) return; // an FE_Create made before board 4
            if (editGamesSheet != null)
            {
                SetText(CreateSource + "/Label", model.MakeGameFromText);
                if (editGamesSheet.activeSelf) RenderEditGames();
                return;
            }
            SetText("Pages/Create/MakeGame/From/Label", model.MakeGameFromText);
            int count = model.MyGames.Count;
            for (int i = 0; i < MyGameRowCount; i++)
            {
                string at = CreateGames + "/Rows/Row" + i;
                bool shown = i < count;
                SetActive(at, shown);
                if (!shown) continue;
                FrontEndMyGame game = model.MyGames[i];
                SetText(at + "/Name", game.Name);
                SetText(at + "/Detail", game.Detail);
                bool menu = openMenuRow == i || game.DeleteArmed;
                SetActive(at + "/Menu", menu);
                SetText(at + "/Menu/Delete/Label", game.DeleteArmed ? "DELETE?" : "DELETE");
                bool renaming = renamingRow == i;
                SetActive(at + "/RenameField", renaming);
                SetActive(at + "/Name", !renaming);
            }

            SetActive(CreateGames + "/Empty", count == 0);
            SetActive(CreateGames + "/More", count > MyGameRowCount);
            SetText(CreateGames + "/More", count > MyGameRowCount
                ? $"+ {count - MyGameRowCount} more in PLAY › Game library"
                : string.Empty);
        }

        private void WithGame(int row, System.Action<string> act)
        {
            if (model == null || row < 0 || row >= model.MyGames.Count) return;
            openMenuRow = -1;
            renamingRow = -1;
            act(model.MyGames[row].Id);
        }

        private void ToggleRowMenu(int row)
        {
            openMenuRow = openMenuRow == row ? -1 : row;
            renamingRow = -1;
            RenderCreate();
        }

        private void StartRename(int row)
        {
            if (model == null || row >= model.MyGames.Count) return;
            openMenuRow = -1;
            renamingRow = row;
            RenderCreate();
            InputField field = RenameField(row);
            if (field == null) return;
            field.SetTextWithoutNotify(model.MyGames[row].Name);
            field.Select();
            field.ActivateInputField();
        }

        private void FinishRename(int row, string text)
        {
            if (renamingRow != row) return;
            renamingRow = -1;
            if (model == null || row >= model.MyGames.Count) return;
            if (string.IsNullOrWhiteSpace(text) || text.Trim() == model.MyGames[row].Name)
            {
                RenderCreate();
                return;
            }

            actions?.RenameMyGame?.Invoke(model.MyGames[row].Id, text);
        }

        private InputField RenameField(int row)
        {
            Transform field = transform.Find(CreateGames + "/Rows/Row" + row + "/RenameField");
            return field != null ? field.GetComponent<InputField>() : null;
        }

        private void BindRevisedCreate()
        {
            if (editGamesSheet == null)
            {
                editGamesSheet = transform.Find(CreateGames).gameObject;
                editGameSearch = editGamesSheet.transform.Find("Search").GetComponent<InputField>();
                editGameScroll = editGamesSheet.transform.Find("Viewport").GetComponent<ScrollRect>();
                AddEditGameRow(editGameScroll.content.Find("Row0"));
            }

            On("Pages/Create/MakeGame/Source", () =>
            {
                Transform source = transform.Find(CreateSource);
                source.gameObject.SetActive(!source.gameObject.activeSelf);
            });
            On("Pages/Create/EditGame", OpenEditGames);
            On(CreateGames + "/Close", CloseOpenModal);
            editGameSearch.onValueChanged.RemoveListener(FilterEditGames);
            editGameSearch.onValueChanged.AddListener(FilterEditGames);
            BindEditGameRowActions();
        }

        private void OpenEditGames()
        {
            SetActive(CreateSource, false);
            editGameSearch.SetTextWithoutNotify(string.Empty);
            OpenFrontEndModal(editGamesSheet);
            FilterEditGames(string.Empty);
            EventSystem.current?.SetSelectedGameObject(editGameSearch.gameObject);
        }

        private void FilterEditGames(string _)
        {
            openMenuGameId = null;
            renamingGameId = null;
            RenderEditGames();
            Canvas.ForceUpdateCanvases();
            editGameScroll.verticalNormalizedPosition = 1f;
        }

        private void RenderEditGames()
        {
            string query = editGameSearch.text.Trim();
            int visible = 0;
            foreach (FrontEndMyGame game in model.MyGames)
            {
                if (query.Length > 0 && game.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0
                    && game.Description.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;

                if (visible == editGameRows.Count)
                {
                    Transform copy = Instantiate(editGameRows[0].Root, editGameScroll.content, false);
                    copy.name = "Game" + visible;
                    AddEditGameRow(copy);
                    BindEditGameRow(editGameRows[visible]);
                }

                EditGameRow row = editGameRows[visible];
                row.Id = game.Id;
                row.Root.anchoredPosition = new Vector2(0f, -29f - visible * 316f);
                row.Root.gameObject.SetActive(true);
                bool renaming = renamingGameId == game.Id;
                row.Name.text = game.Name.ToUpperInvariant();
                row.OriginalName = game.Name;
                row.Name.gameObject.SetActive(!renaming);
                row.Description.text = game.Description;
                row.Detail.text = game.Detail;
                row.RenameField.gameObject.SetActive(renaming);
                row.Menu.gameObject.SetActive(openMenuGameId == game.Id || game.DeleteArmed);
                row.DeleteLabel.text = game.DeleteArmed ? "Delete?" : "Delete";
                visible++;
            }

            for (int i = visible; i < editGameRows.Count; i++)
            {
                editGameRows[i].Id = null;
                editGameRows[i].Root.gameObject.SetActive(false);
            }

            editGameScroll.content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, 29f + visible * 316f);
            editGameScroll.verticalScrollbar.gameObject.SetActive(visible > 2);
            SetActive(CreateGames + "/Empty", visible == 0);
            SetText(CreateGames + "/Empty", query.Length == 0 ? "You haven’t made any games yet." : "No games match your search.");
        }

        private void AddEditGameRow(Transform view) => editGameRows.Add(new EditGameRow((RectTransform)view));

        private void BindEditGameRowActions()
        {
            foreach (EditGameRow row in editGameRows) BindEditGameRow(row);
        }

        private void BindEditGameRow(EditGameRow row)
        {
            row.Bind("Edit", () => InvokeEditGameAction(row, actions?.EditMyGame));
            row.Bind("More", () =>
            {
                openMenuGameId = openMenuGameId == row.Id ? null : row.Id;
                renamingGameId = null;
                RenderEditGames();
            });
            row.Bind("Menu/Play", () => InvokeEditGameAction(row, actions?.PlayMyGame));
            row.Bind("Menu/Copy", () => InvokeEditGameAction(row, actions?.CopyMyGame));
            row.Bind("Menu/Delete", () => InvokeEditGameAction(row, actions?.DeleteMyGame));
            row.Bind("Menu/Rename", () =>
            {
                openMenuGameId = null;
                renamingGameId = row.Id;
                row.RenameField.SetTextWithoutNotify(row.OriginalName);
                RenderEditGames();
                row.RenameField.Select();
                row.RenameField.ActivateInputField();
            });
            row.RenameField.onEndEdit.RemoveAllListeners();
            row.RenameField.onEndEdit.AddListener(text =>
            {
                if (row.Id == null || renamingGameId != row.Id) return;
                renamingGameId = null;
                if (!string.IsNullOrWhiteSpace(text) && text.Trim() != row.OriginalName)
                    actions?.RenameMyGame?.Invoke(row.Id, text);
                else RenderEditGames();
            });
        }

        private void InvokeEditGameAction(EditGameRow row, Action<string> action)
        {
            if (row.Id == null || action == null) return;
            openMenuGameId = null;
            renamingGameId = null;
            action(row.Id);
        }

        private void ClearCreateModal()
        {
            if (editGamesSheet == null) return;
            openMenuGameId = null;
            renamingGameId = null;
            editGamesSheet.SetActive(false);
            SetActive(CreateSource, false);
        }

        private sealed class EditGameRow
        {
            public readonly RectTransform Root;
            public readonly Transform Menu;
            public readonly Text Name;
            public readonly Text Description;
            public readonly Text Detail;
            public readonly Text DeleteLabel;
            public readonly InputField RenameField;
            public string Id;
            public string OriginalName;

            public EditGameRow(RectTransform root)
            {
                Root = root;
                Menu = root.Find("Menu");
                Name = root.Find("Name").GetComponent<Text>();
                Description = root.Find("Description").GetComponent<Text>();
                Detail = root.Find("Detail").GetComponent<Text>();
                DeleteLabel = root.Find("Menu/Delete/Label").GetComponent<Text>();
                RenameField = root.Find("RenameField").GetComponent<InputField>();
            }

            public void Bind(string path, Action action)
            {
                var button = Root.Find(path).GetComponent<Button>();
                button.onClick.RemoveAllListeners();
                button.onClick.AddListener(() => action());
            }
        }    }
}
