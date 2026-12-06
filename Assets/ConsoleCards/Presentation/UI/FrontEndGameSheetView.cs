using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>The authored Game Sheet. Its tabs and disclosures are local to the view.</summary>
    public sealed class FrontEndGameSheetView : MonoBehaviour
    {
        [Serializable]
        private sealed class Choice
        {
            [SerializeField] private Button previous;
            [SerializeField] private Button next;
            [SerializeField] private Text value;
            [SerializeField] private GameObject row;

            public void Bind(Action<Button, Action> bind, Func<Action<int>> step)
            {
                bind(previous, () => step()?.Invoke(-1));
                bind(next, () => step()?.Invoke(1));
            }

            public void Render(bool shown, string label, bool canChange)
            {
                row.SetActive(shown);
                value.text = label;
                previous.interactable = next.interactable = canChange;
            }

            public bool IsValid => previous != null && next != null && value != null && row != null;
        }

        [Serializable]
        private sealed class Seat
        {
            public Button button;
            public Image dot;
            public Text name;
            public Text colour;
            public bool IsValid => button != null && dot != null && name != null && colour != null;
        }

        [Serializable]
        private sealed class MenuChoice
        {
            [SerializeField] private Dropdown dropdown;
            [SerializeField] private GameObject row;

            public bool IsValid => dropdown != null && row != null;

            public void Bind(Func<Action<int>> step)
            {
                dropdown.onValueChanged.RemoveAllListeners();
                dropdown.onValueChanged.AddListener(index => step()?.Invoke(index - selected));
            }

            private int selected;

            public void Render(bool shown, IReadOnlyList<string> options, int index, bool canChange)
            {
                row.SetActive(shown);
                if (!shown) return;

                selected = index;
                dropdown.interactable = canChange;
                dropdown.ClearOptions();
                dropdown.AddOptions(new List<string>(options));
                dropdown.SetValueWithoutNotify(index);
            }

            public void Close() => dropdown.Hide();
        }

        [SerializeField] private Text title, playersTag, tagline, playerTitle, playerCount, hotSeatLabel, moreHint, moreSummary;
        [SerializeField] private Button changePicture, start, setupTab, rulesTab, lessPlayers, morePlayers, hotSeat, more;
        [SerializeField] private RawImage cover;
        [SerializeField] private GameObject playerRow, seatList, seatSecondRow, setupNote, setupPanel, rulesPanel, rulesEmpty;
        [SerializeField] private RectTransform moreArrow;
        [SerializeField] private MenuChoice difficultyMenu, winModeMenu;
        [SerializeField] private Choice tiles, turns, deck;
        [SerializeField] private Seat[] seats;
        [SerializeField] private ScrollRect setupScroll, rulesScroll;
        [SerializeField] private FrontEndGameSheetRuleView ruleTemplate;
        [SerializeField] private Color activeTab = new Color32(40, 45, 46, 255);
        [SerializeField] private Color idleTab = new Color32(64, 68, 69, 255);

        [SerializeField] private Color backdropTint = new Color(.44f, .44f, .44f, 1f);
        internal Color BackdropTint => backdropTint;

        private readonly List<FrontEndGameSheetRuleView> ruleRows = new List<FrontEndGameSheetRuleView>();
        private GameSelectModel rulesModel;
        private bool showRules = true;
        private bool moreOpen;

        internal void ValidateReferences()
        {
            if (title == null || playersTag == null || tagline == null || playerTitle == null || playerCount == null
                || hotSeatLabel == null || moreHint == null || moreSummary == null || changePicture == null || start == null
                || setupTab == null || rulesTab == null || lessPlayers == null || morePlayers == null || hotSeat == null
                || more == null || cover == null || playerRow == null || seatList == null || seatSecondRow == null
                || setupNote == null || setupPanel == null || rulesPanel == null || rulesEmpty == null || moreArrow == null
                || setupScroll == null || rulesScroll == null || ruleTemplate == null
                || difficultyMenu?.IsValid != true || winModeMenu?.IsValid != true || tiles?.IsValid != true
                || turns?.IsValid != true || deck?.IsValid != true || seats == null
                || seats.Length != FrontEndView.BoardSeatCount || Array.Exists(seats, seat => seat?.IsValid != true))
                throw new InvalidOperationException("The authored Game Sheet is missing required references.");

            ruleTemplate.ValidateReferences();
        }

        internal void Bind(Action<Button, Action> bind, Func<GameSelectActions> currentActions, Action refresh)
        {
            bind(start, () => currentActions()?.Start?.Invoke());
            bind(changePicture, () => currentActions()?.ChangeGamePicture?.Invoke());
            bind(setupTab, () =>
            {
                difficultyMenu.Close();
                winModeMenu.Close();
                showRules = true;
                refresh();
            });
            bind(rulesTab, () => { showRules = false; refresh(); });
            bind(lessPlayers, () => currentActions()?.CyclePlayers?.Invoke(-1));
            bind(morePlayers, () => currentActions()?.CyclePlayers?.Invoke(1));
            bind(hotSeat, () => currentActions()?.CycleHotSeat?.Invoke(1));
            bind(more, () => { moreOpen = !moreOpen; refresh(); });
            difficultyMenu.Bind(() => currentActions()?.CycleMode);
            winModeMenu.Bind(() => currentActions()?.CycleWinMode);
            tiles.Bind(bind, () => currentActions()?.CycleTiles);
            turns.Bind(bind, () => currentActions()?.CycleTurns);
            deck.Bind(bind, () => currentActions()?.CycleDeck);
            for (int i = 0; i < seats.Length; i++)
            {
                int index = i;
                bind(seats[i].button, () => currentActions()?.CycleSeatColour?.Invoke(index, 1));
            }
        }

        internal void ResetSelection()
        {
            difficultyMenu.Close();
            winModeMenu.Close();
            showRules = true;
            moreOpen = false;
            rulesModel = null;
            setupScroll.StopMovement();
            rulesScroll.StopMovement();
            setupScroll.verticalNormalizedPosition = rulesScroll.verticalNormalizedPosition = 1f;
        }

        internal void Render(GameSelectModel model, string playerRange, string deckName, bool inRoom)
        {
            title.text = model.GameName.ToUpperInvariant();
            playersTag.text = playerRange;
            tagline.text = model.Tagline;
            cover.texture = model.Picture;
            cover.color = model.Picture != null ? Color.white : Color.clear;
            FrontEndView.CropToFill(cover, model.Picture);
            changePicture.gameObject.SetActive(model.CanChangeGamePicture);

            setupPanel.SetActive(!showRules);
            setupNote.SetActive(!showRules);
            start.gameObject.SetActive(!showRules);
            start.interactable = model.CanStart;
            rulesPanel.SetActive(showRules);
            setupTab.image.color = showRules ? activeTab : idleTab;
            rulesTab.image.color = showRules ? idleTab : activeTab;
            if (showRules)
            {
                if (!ReferenceEquals(model, rulesModel)) RenderRules(model);
                return;
            }

            playerRow.SetActive(model.ShowPlayers);
            playerTitle.text = inRoom ? "Players in this room" : "Players on this computer";
            playerCount.text = model.PlayerCount.ToString();
            lessPlayers.interactable = morePlayers.interactable = model.CanChangePlayers;
            hotSeat.gameObject.SetActive(model.ShowHotSeat);
            hotSeatLabel.text = "HOT SEAT: " + model.HotSeatText.ToUpperInvariant();
            seatList.SetActive(model.PlayerCount > 0);
            seatSecondRow.SetActive(model.PlayerCount > 4);
            for (int i = 0; i < seats.Length; i++)
            {
                Seat seat = seats[i];
                seat.button.gameObject.SetActive(i < model.PlayerCount);
                seat.button.interactable = model.CanChangeColours;
                seat.name.text = i < model.PlayerNames.Count ? model.PlayerNames[i] : $"Player {i + 1}";
                if (i == 0) seat.name.text += " (you)";
                seat.dot.color = i < model.PlayerColors.Count ? model.PlayerColors[i] : Color.grey;
                seat.colour.text = i < model.PlayerColorNames.Count ? model.PlayerColorNames[i] : string.Empty;
            }

            difficultyMenu.Render(model.ShowMode, model.DifficultyOptions, model.SelectedDifficulty, model.CanChangeMode);
            winModeMenu.Render(model.ShowWinMode, model.WinModeOptions, model.SelectedWinMode, model.ShowWinMode);
            tiles.Render(moreOpen && model.ShowTiles, model.TilesText, model.ShowTiles);
            turns.Render(moreOpen && model.ShowTurns, model.TurnsText, model.ShowTurns);
            deck.Render(moreOpen, deckName, model.CanChangeDeck);
            moreArrow.localEulerAngles = new Vector3(0f, 0f, moreOpen ? -90f : 0f);
            moreHint.text = model.ShowTurns ? "Turns · Decks" : "Decks";
            moreSummary.text = model.ShowTurns ? $"{model.TurnsText} · {deckName}" : deckName;
        }

        private void RenderRules(GameSelectModel model)
        {
            rulesModel = model;
            int count = 0;
            if (model.GameSheetRules.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(model.WrittenGameSheetRules))
                    RenderRuleSection(count++, "Rules", model.WrittenGameSheetRules, true, false);
            }
            else
            {
                string goal = FeatureLine(model, "Keys");
                string cards = FeatureLine(model, "Cards");
                string floor = FeatureLine(model, "Tiles");
                if (goal.Length > 0) RenderRuleSection(count++, "Goal", goal, true, false);
                if (cards.Length > 0)
                    RenderRuleSection(count++, "Playing cards", (cards + " " + floor).TrimEnd(), true, false);

                var sections = ReadRuleSections(model.GameSheetRules);
                // The cartridge's setup and scoring details follow the shorter introductions.
                if (goal.Length > 0 && cards.Length > 0)
                {
                    RenderNamedSection("Setup", "Floor setup");
                    RenderNamedSection("Goal", "Game modes");
                }

                foreach (var section in sections)
                {
                    RenderRuleSection(count, section.Heading, section.Content, count == 0, true);
                    count++;
                }

                void RenderNamedSection(string heading, string label)
                {
                    int index = sections.FindIndex(section => section.Heading == heading);
                    if (index < 0) return;
                    RenderRuleSection(count++, label, sections[index].Content, false, true);
                    sections.RemoveAt(index);
                }
            }

            for (int i = count; i < ruleRows.Count; i++) ruleRows[i].gameObject.SetActive(false);
            rulesEmpty.SetActive(count == 0);
        }

        private static string FeatureLine(GameSelectModel model, string icon)
        {
            foreach (FrontEndFeature feature in model.Features)
            {
                if (feature.Icon == icon) return feature.Line;
            }

            return string.Empty;
        }

        private static List<(string Heading, string Content)> ReadRuleSections(IReadOnlyList<RulesCardLine> lines)
        {
            var sections = new List<(string, string)>();
            string heading = "Rules";
            var body = new StringBuilder();
            foreach (RulesCardLine line in lines)
            {
                if (line.Kind == RulesCardLineKind.Heading)
                {
                    Flush();
                    heading = line.Text;
                }
                else
                {
                    if (body.Length > 0) body.AppendLine();
                    body.Append(line.Number).Append(' ').Append(line.Text);
                }
            }

            Flush();
            return sections;

            void Flush()
            {
                if (body.Length == 0) return;
                sections.Add((heading, body.ToString()));
                body.Clear();
            }
        }

        private void RenderRuleSection(int index, string heading, string content, bool open, bool richText)
        {
            if (index == ruleRows.Count)
                ruleRows.Add(Instantiate(ruleTemplate, ruleTemplate.transform.parent));
            FrontEndGameSheetRuleView row = ruleRows[index];
            row.Render(heading, content, open, richText);
            row.gameObject.SetActive(true);
        }
    }
}
