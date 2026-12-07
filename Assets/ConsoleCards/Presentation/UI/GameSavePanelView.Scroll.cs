using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    public sealed partial class GameSavePanelView
    {
        [SerializeField] private GameObject scrollForm;
        [SerializeField] private GameObject backToScrollForm;

        private ScrollRect authoringScroll;
        private InputField scrollName;
        private InputField scrollRules;
        private GameObject scrollPreview;
        private RectTransform rulesPreviewPanel;
        private Vector2 rulesPreviewPosition;
        private Button[] jumpButtons;
        private Dropdown deckChoice;
        private Dropdown dealChoice;
        private bool openAdvanced;
        private bool boundScroll;
        private int previousScrollStep;


        private bool ScrollFormVisible => scrollForm != null && scrollForm.activeSelf;

        private void BindScrollForm(GameSaveModel model)
        {
            if (scrollForm == null) return;
            bool available = model.ScrollSections != null;
            bool visible = available && !openAdvanced;
            if (available) ResolveScrollForm();
            if (scrollPreview != null && scrollPreview.activeSelf) ToggleScrollPreview();
            scrollForm.SetActive(visible);
            SetLegacyAuthoringVisible(!visible);
            if (backToScrollForm != null) backToScrollForm.SetActive(available && openAdvanced);
            if (!available) return;

            var scrollState = model.ScrollSections;
            scrollName.SetTextWithoutNotify(model.Name);
            scrollRules.SetTextWithoutNotify(model.RulesText == "# How to play\n" ? string.Empty : model.RulesText);

            BindChoices(deckChoice, model.DeckChoices, model.SelectedDeck, GameSaveModel.DeckStep);
            BindChoices(dealChoice, StartingHandChoices, model.SelectedDeal, GameSaveModel.DealStep);
            BindScrollButton("Deck/New", () => RunScrollAction(GameSaveModel.DeckStep, true));
            BindOptionalAction("Deck/Place", scrollState[GameSaveModel.DeckStep].ActionBText, GameSaveModel.DeckStep, false);
            BindScrollButton("Cards/Studio", () => actions?.OpenCardStudio?.Invoke(Typed()));
            BindOptionalAction("Cards/Create", scrollState[GameSaveModel.CardsStep].ActionAText, GameSaveModel.CardsStep, true);
            BindOptionalAction("Cards/Pick", scrollState[GameSaveModel.CardsStep].ActionBText, GameSaveModel.CardsStep, false);
            BindOptionalAction("Deal/Destination", scrollState[GameSaveModel.DealStep].ActionAText, GameSaveModel.DealStep, true);
            BindOptionalAction("Deal/Face", scrollState[GameSaveModel.DealStep].ActionBText, GameSaveModel.DealStep, false);
            BindScrollButton("Rules/Preview", ToggleScrollPreview);
            BindScrollButton("Rules/Edit", () => RunScrollAction(GameSaveModel.RulesStep, true));
            BindScrollButton("Saved/ItemBox", () => actions?.OpenItemBox?.Invoke(Typed()));
            BindScrollButton("Save/Save", model.CanSaveOver ? HandleSaveOver : HandleSaveAsNew);
            BindScrollButton("Save/More", () =>
            {
                openAdvanced = true;
                actions?.GoToStep?.Invoke(GameSaveModel.SaveStep, ScrollTyped());
            });
            if (backToScrollForm != null)
            {
                var button = backToScrollForm.GetComponent<Button>();
                Clear(button);
                button.onClick.AddListener(() =>
                {
                    openAdvanced = false;
                    actions?.GoToStep?.Invoke(GameSaveModel.SaveStep,
                        new GameSaveTyped(nameInput.text, descriptionInput.text, rulesInput.text));
                });
            }

            var saved = ScrollContent("Saved");
            foreach (GameSaveRow row in model.SavedRows)
            {
                var text = saved.Find(row.Label);
                if (text != null) text.GetComponent<Text>().text = row.Value;
            }
            saved.Find("Status").GetComponent<Text>().text = model.Status;
            scrollForm.transform.Find("Header/Test").gameObject.SetActive(actions?.TestOnTable != null);


            if (visible && (!boundScroll || previousScrollStep != model.Step))
            {
                Canvas.ForceUpdateCanvases();
                ScrollToSection(model.Step);
            }

            boundScroll = true;
            previousScrollStep = model.Step;
        }

        private void ResolveScrollForm()
        {
            if (authoringScroll != null) return;
            authoringScroll = scrollForm.transform.Find("Form").GetComponent<ScrollRect>();
            scrollName = ScrollContent("Save/Name").GetComponent<InputField>();
            scrollRules = ScrollContent("Rules/Text").GetComponent<InputField>();
            deckChoice = ScrollContent("Deck/Choice").GetComponent<Dropdown>();
            dealChoice = ScrollContent("Deal/Choice").GetComponent<Dropdown>();
            scrollPreview = scrollForm.transform.Find("PreviewOverlay").gameObject;
            rulesPreviewPanel = (RectTransform)transform.Find("Preview");
            rulesPreviewPosition = rulesPreviewPanel.anchoredPosition;
            jumpButtons = new Button[4];
            for (int i = 0; i < jumpButtons.Length; i++)
            {
                int section = i == 3 ? GameSaveModel.SaveStep : i;
                jumpButtons[i] = scrollForm.transform.Find("Header/Jump" + i).GetComponent<Button>();
                jumpButtons[i].onClick.AddListener(() => ScrollToSection(section));
            }

            scrollForm.transform.Find("Header/Back").GetComponent<Button>().onClick.AddListener(HandleClose);
            scrollForm.transform.Find("Header/Guide").GetComponent<Button>().onClick.AddListener(() => OpenGuide(0));
            scrollForm.transform.Find("Header/Test").GetComponent<Button>().onClick.AddListener(() => actions?.TestOnTable?.Invoke(Typed()));
            scrollPreview.transform.Find("Close").GetComponent<Button>().onClick.AddListener(ToggleScrollPreview);
        }

        private Transform ScrollContent(string path) => authoringScroll.content.Find(path);

        private void SetLegacyAuthoringVisible(bool visible)
        {
            foreach (string path in new[] { "TopBar", "Left", "Steps", "Saved" })
            {
                Transform target = transform.Find(path);
                if (target != null) target.gameObject.SetActive(visible);
            }
            var preview = transform.Find("Preview");
            if (preview != null)
            {
                preview.gameObject.SetActive(visible);
                if (scrollPreview != null) scrollPreview.SetActive(false);
            }
        }

        private void BindChoices(Dropdown dropdown, List<string> items, int selected, int section)
        {
            dropdown.onValueChanged.RemoveAllListeners();
            dropdown.ClearOptions();
            dropdown.AddOptions(items);
            dropdown.SetValueWithoutNotify(Mathf.Max(0, selected));
            dropdown.RefreshShownValue();
            dropdown.onValueChanged.AddListener(index => actions?.SelectChoice?.Invoke(section, index, Typed()));
        }

        private void BindScrollButton(string path, Action invoke)
        {
            var button = ScrollContent(path).GetComponent<Button>();
            Clear(button);
            button.onClick.AddListener(() => invoke());
        }

        private void BindOptionalAction(string path, string label, int section, bool primary)
        {
            var target = ScrollContent(path);
            target.gameObject.SetActive(!string.IsNullOrWhiteSpace(label));
            target.Find("Label").GetComponent<Text>().text = label;
            BindScrollButton(path, () => RunScrollAction(section, primary));
        }

        private void RunScrollAction(int section, bool primary) =>
            actions?.RunSectionAction?.Invoke(section, primary, Typed());

        private void ScrollToSection(int section)
        {
            string[] names = { "Deck", "Cards", "Deal", "Rules", "Save" };
            var target = (RectTransform)ScrollContent(names[section]);
            float range = authoringScroll.content.rect.height - authoringScroll.viewport.rect.height;
            authoringScroll.StopMovement();
            authoringScroll.verticalNormalizedPosition = range <= 0 ? 1f : 1f - Mathf.Clamp01(-target.anchoredPosition.y / range);
            for (int i = 0; i < jumpButtons.Length; i++)
            {
                bool active = i == Mathf.Min(section, 3);
                jumpButtons[i].targetGraphic.color = active ? new Color32(66, 71, 73, 255) : new Color32(41, 46, 47, 255);
            }
        }

        private void ToggleScrollPreview()
        {
            bool showing = !scrollPreview.activeSelf;
            var preview = rulesPreviewPanel;
            if (preview == null) return;
            if (showing)
            {
                string entered = scrollRules.text;
                if (HasRuleList)
                {
                    rules.Clear();
                    foreach (string line in entered.Replace("\r", string.Empty).Split('\n'))
                    {
                        if (!string.IsNullOrWhiteSpace(line)) rules.Add(line.Trim());
                    }
                }
                else rulesInput.SetTextWithoutNotify(entered);
                gameName = scrollName.text;
                ShowPreview();
                preview.SetParent(scrollPreview.transform, false);
                preview.anchoredPosition = new Vector2(675f, -355f);
            }
            else
            {
                preview.SetParent(transform, false);
                preview.anchoredPosition = rulesPreviewPosition;
            }
            preview.gameObject.SetActive(showing);
            scrollPreview.SetActive(showing);
        }

        private GameSaveTyped ScrollTyped() => new GameSaveTyped(scrollName.text, descriptionInput.text, scrollRules.text);

        private void ResetScrollForm()
        {
            if (scrollPreview != null && scrollPreview.activeSelf) ToggleScrollPreview();
            openAdvanced = false;
            boundScroll = false;
        }

        private static readonly List<string> StartingHandChoices = new List<string>
        {
            "No dealing", "Deal 1 card to each player", "Deal 2 cards to each player", "Deal 3 cards to each player",
            "Deal 4 cards to each player", "Deal 5 cards to each player", "Deal 6 cards to each player",
            "Deal 7 cards to each player", "Deal 8 cards to each player", "Deal 9 cards to each player",
            "Deal 10 cards to each player", "Deal 11 cards to each player", "Deal 12 cards to each player",
            "Deal 13 cards to each player", "Deal all the cards, evenly",
        };
    }
}
