using System;
using System.Collections.Generic;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.GameTemplates.Definitions;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>
    /// Generic focused card-choice surface. Game Presentation supplies exact Card identities,
    /// eligibility, confirmation rules, and meaning; this View owns only representations and input.
    /// </summary>
    public sealed class FocusedCardSelectionView : ReusableUiView
    {
        [SerializeField] private Button dismissOverlayButton;
        [SerializeField] private GameObject panel;
        [SerializeField] private RectTransform optionsRoot;
        [SerializeField] private ScrollRect optionsScrollRect;
        [SerializeField] private Text titleLabel;
        [SerializeField] private Text instructionLabel;
        [SerializeField] private Text statusLabel;
        [SerializeField] private Button confirmButton;
        [SerializeField] private Text confirmButtonLabel;
        [SerializeField] private Button cancelButton;
        [SerializeField] private Text cancelButtonLabel;
        [SerializeField] private GameObject[] unusedAuthoredRoots = Array.Empty<GameObject>();
        // Fan layout (UI-F). The panel, card area and options root are laid out in the prefab; code only
        // places the cards along the fan. Edit these on the Final UI prefab.
        [SerializeField] private GameObject purchaseSummary;
        [SerializeField] private RawImage purchaseArtwork;
        [SerializeField] private Text purchaseName;
        [SerializeField] private Text purchaseCost;
        [SerializeField] private Text purchaseHand;
        [SerializeField] private GameObject prizePanel;
        [SerializeField] private RawImage prizeArtwork;
        [SerializeField] private Text prizeType;
        [SerializeField] private Text prizeName;
        [SerializeField] private Text prizeBody;
        [SerializeField] private ScrollRect prizeDescriptionScroll;
        [SerializeField] private Button rejectPrize;
        [SerializeField] private Button takePrize;
        [SerializeField] private Vector2 purchaseCardSize = new Vector2(86f, 125f);
        [SerializeField] private Vector2 avatarCardSize = new Vector2(218f, 196f);
        [SerializeField] private float straightSpacing = 14f;
        [SerializeField] private GameObject standardDimensions;
        [SerializeField] private GameObject avatarDimensions;
        [SerializeField] private Text avatarInstruction;
        [SerializeField] private GameObject avatarWell;
        [SerializeField] private GameObject purchaseLegend;
        [SerializeField] private GameObject purchasePanel;
        [SerializeField] private ScrollRect purchaseScroll;
        [SerializeField] private Text purchaseStatus;
        [SerializeField] private Button purchaseConfirm;
        [SerializeField] private Button purchaseCancel;
        [SerializeField] private Text purchaseConfirmLabel;
        [SerializeField] private Text purchaseCancelLabel;
        [SerializeField] private GameObject purchaseCostIcons;
        [SerializeField] private GameObject purchaseCostChoice;
        [SerializeField] private GameObject purchaseCostPlus;
        [SerializeField] private Text purchaseCostChoiceLabel;
        [SerializeField] private Image[] purchaseCostSlots = Array.Empty<Image>();
        [SerializeField] private Sprite[] faceButtonSprites = Array.Empty<Sprite>();
        [SerializeField] private Sprite[] directionSprites = Array.Empty<Sprite>();
        [SerializeField] private ScrollRect purchaseCostScroll;
        [SerializeField] private bool usePurchaseScrim;
        [SerializeField] private Color purchaseScrim = new Color32(35, 41, 42, 204);
        private int ignoreSubmitUntilFrame;
        private Color? previousScrim;

        private readonly List<Image> costRowIcons = new List<Image>();
        private readonly List<Text> costRowMarks = new List<Text>();
        private int markFontSize;

        private bool UsesPurchasePanel => model?.Purchase != null && purchasePanel != null;
        private string PurchaseVerb => string.IsNullOrWhiteSpace(model?.Purchase?.Verb) ? "buy" : model.Purchase.Verb;
        private ScrollRect CardScroll => UsesPurchasePanel ? purchaseScroll : optionsScrollRect;
        private RectTransform CardsRoot => UsesPurchasePanel ? purchaseScroll.content : optionsRoot;

        [Header("Card fan")]
        [SerializeField] private float fanSpacing = 126f;
        [SerializeField] private float fanMinimumWidth = 620f;
        [SerializeField] private float fanHeight = 260f;
        [SerializeField] private float fanDropPerCard = 2.5f;
        [SerializeField] private float fanTiltPerCard = 2.4f;
        [Tooltip("Size of the single card in a reveal (YOU LANDED ON).")]
        [SerializeField] private Vector2 revealCardSize = new Vector2(196f, 284f);

        private readonly List<FocusedCardOptionView> optionViews =
            new List<FocusedCardOptionView>();
        private readonly List<TabletopObjectId> selectedCardIds = new List<TabletopObjectId>();
        private FocusedCardSelectionModel model;
        private FocusedCardRevealModel revealModel;
        private IRuntimeUiService uiService;

        public void Initialize(IRuntimeUiService service)
        {
            uiService = service ?? throw new ArgumentNullException(nameof(service));
        }

        public void ValidateReferences()
        {
            if (dismissOverlayButton == null
                || panel == null
                || optionsRoot == null
                || optionsScrollRect == null
                || titleLabel == null
                || instructionLabel == null
                || statusLabel == null
                || confirmButton == null
                || confirmButtonLabel == null
                || cancelButton == null
                || cancelButtonLabel == null
                || uiService == null)
            {
                throw new InvalidOperationException(
                    "FocusedCardSelectionView requires its authored overlay, Card area, labels, controls, and runtime UI service.");
            }
        }

        public void Bind(FocusedCardSelectionModel selectionModel)
        {
            RequireAcquired();
            if (selectionModel == null) throw new ArgumentNullException(nameof(selectionModel));
            ValidateReferences();
            Unbind();
            model = selectionModel;
            titleLabel.text = model.Title;
            instructionLabel.text = model.Instruction;
            SetLayoutMode(model.Spread);
            if (avatarInstruction != null) avatarInstruction.text = model.Instruction;
            if (purchaseLegend != null) purchaseLegend.SetActive(model.Purchase != null);
            statusLabel.text = model.Status;
            confirmButtonLabel.text = model.ConfirmLabel;
            if (purchaseSummary != null)
            {
                bool buying = model.Purchase != null;
                purchaseSummary.SetActive(buying);
                if (buying)
                {
                    titleLabel.text = $"{PurchaseVerb.ToUpperInvariant()} CARD";
                    instructionLabel.text = $"Spend cards from your hand to {PurchaseVerb} this card.";
                    purchaseName.text = model.Purchase.Name;
                    purchaseArtwork.texture = model.Purchase.Artwork;
                    purchaseCost.text = model.Purchase.Cost;
                    purchaseHand.text = $"<b>Your hand</b> · {model.Options.Count} {(model.Options.Count == 1 ? "card" : "cards")}";
                    RefreshPurchaseCost(model.Purchase.Requirements);
                }
            }
            cancelButtonLabel.text = string.IsNullOrWhiteSpace(model.CancelLabel) ? "Cancel" : model.CancelLabel;
            BindButton(dismissOverlayButton, model.Dismiss);
            BindButton(cancelButton, model.Dismiss);
            BindButton(confirmButton, Confirm);
            if (UsesPurchasePanel)
            {
                ShowPurchaseScrim();
                purchaseCancelLabel.text = cancelButtonLabel.text;
                int count = model.MaximumSelectionCount;
                purchaseConfirmLabel.text = $"Spend {count} {(count == 1 ? "card" : "cards")} & {PurchaseVerb}";
                // The panel's subtitle is authored text with no field of its own (owner's Buy Card design, 2026-12-24).
                if (purchasePanel.transform.Find("Instructions") is Transform subtitle
                    && subtitle.TryGetComponent(out Text subtitleText))
                    subtitleText.text = $"Spend cards from your hand to {PurchaseVerb} this card.";
                // So are its title and the caption under the card's name.
                if (purchasePanel.transform.Find("Title") is Transform heading && heading.TryGetComponent(out Text headingText))
                    headingText.text = $"{PurchaseVerb.ToUpperInvariant()} CARD";
                if (purchasePanel.transform.Find("PurchaseSummary/Card/Caption") is Transform caption
                    && caption.TryGetComponent(out Text captionText))
                    captionText.text = $"Card to {PurchaseVerb}";
                BindButton(purchaseCancel, model.Dismiss);
                BindButton(purchaseConfirm, Confirm);
                purchasePanel.SetActive(true);
                LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)purchasePanel.transform);
            }
            else
            {
                panel.SetActive(true);
                if (avatarDimensions != null) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)panel.transform);
            }
            SetUnusedRootsActive(false);
            BuildOptions();
            RefreshSelectionState();
            ClearSelectedUiObject();
        }

        // Owner's Buy Card design, 2026-12-24: the whole cost on one line in the COST panel, no scrolling: the parts
        // joined by "+", the cards that can pay one part joined by "/" ("X + A / Y / B"), "2×" before a part that
        // takes two of them. A cost wider than the panel is drawn smaller. Built when the panel opens, not per frame.
        private void RefreshPurchaseCost(InputCostData cost)
        {
            if (!UsesPurchasePanel || purchaseCostIcons == null) return;
            purchaseCostIcons.SetActive(false);
            bool shown = BuildCostRow(cost?.Requirements);
            if (purchaseCostScroll != null)
            {
                purchaseCostScroll.gameObject.SetActive(shown);
                purchaseCostScroll.horizontal = false;
                purchaseCostScroll.vertical = false;
                if (purchaseCostScroll.horizontalScrollbar != null)
                    purchaseCostScroll.horizontalScrollbar.gameObject.SetActive(false);
            }
            purchaseCost.gameObject.SetActive(!shown);
        }

        private bool BuildCostRow(IReadOnlyList<InputRequirementData> requirements)
        {
            if (purchaseCostScroll == null || purchaseCostSlots.Length == 0 || purchaseCostPlus == null
                || requirements == null || requirements.Count == 0) return false;
            foreach (InputRequirementData requirement in requirements)
            {
                foreach (ControllerInput input in requirement.Inputs)
                    if (CostIcon(input) == null) return false;
            }

            const float iconSize = 64f;
            const float gap = 6f;
            RectTransform content = purchaseCostScroll.content;
            int icons = 0;
            int marks = 0;
            float x = 0f;
            for (int i = 0; i < requirements.Count; i++)
            {
                InputRequirementData part = requirements[i];
                // "X ×2" is two X icons; "2 of A/B" says 2× before the choice.
                int repeat = part.IsChoice ? 1 : part.Count;
                if (part.IsChoice && part.Count > 1) x = PlaceMark(content, ref marks, x, $"{part.Count}\u00d7", 44f, 0.8f, 1f);
                for (int r = 0; r < repeat; r++)
                {
                    if (i > 0 || r > 0) x = PlaceMark(content, ref marks, x, "+", 30f, 1f, 1f);
                    for (int j = 0; j < part.Inputs.Count; j++)
                    {
                        if (j > 0) x = PlaceMark(content, ref marks, x, "/", 22f, 0.8f, 0.55f);
                        Image icon = CostRowIcon(content, icons++);
                        icon.sprite = CostIcon(part.Inputs[j]);
                        PlaceInRow(icon.rectTransform, x + gap, iconSize);
                        x += iconSize + gap * 2f;
                    }
                }
            }

            for (int i = icons; i < costRowIcons.Count; i++) costRowIcons[i].gameObject.SetActive(false);
            for (int i = marks; i < costRowMarks.Count; i++) costRowMarks[i].gameObject.SetActive(false);
            float viewportWidth = purchaseCostScroll.viewport.rect.width;
            float viewportHeight = purchaseCostScroll.viewport.rect.height;
            float fit = x > viewportWidth && viewportWidth > 0f ? viewportWidth / x : 1f;
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(0f, 1f);
            content.pivot = new Vector2(0f, 1f);
            content.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, x);
            content.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, viewportHeight);
            content.localScale = new Vector3(fit, fit, 1f);
            content.anchoredPosition = new Vector2((viewportWidth - x * fit) * 0.5f, -(viewportHeight - viewportHeight * fit) * 0.5f);
            purchaseCostScroll.StopMovement();
            return true;
        }

        private Image CostRowIcon(RectTransform content, int index)
        {
            while (costRowIcons.Count <= index)
            {
                Image icon = Instantiate(purchaseCostSlots[0], content, false);
                icon.name = "Cost icon";
                icon.preserveAspect = true;
                costRowIcons.Add(icon);
            }
            costRowIcons[index].gameObject.SetActive(true);
            return costRowIcons[index];
        }

        private float PlaceMark(RectTransform content, ref int index, float x, string text, float width, float size, float alpha)
        {
            while (costRowMarks.Count <= index)
            {
                Text mark = Instantiate(purchaseCostPlus, content, false).GetComponent<Text>();
                mark.name = "Cost mark";
                mark.alignment = TextAnchor.MiddleCenter;
                mark.horizontalOverflow = HorizontalWrapMode.Overflow;
                costRowMarks.Add(mark);
            }
            Text label = costRowMarks[index++];
            label.gameObject.SetActive(true);
            label.text = text;
            if (markFontSize == 0) markFontSize = label.fontSize;
            label.fontSize = Mathf.RoundToInt(markFontSize * size);
            Color color = label.color;
            color.a = alpha;
            label.color = color;
            PlaceInRow(label.rectTransform, x, width, 60f);
            return x + width;
        }

        private static void PlaceInRow(RectTransform item, float left, float width, float height = -1f)
        {
            item.anchorMin = new Vector2(0f, 0.5f);
            item.anchorMax = new Vector2(0f, 0.5f);
            item.pivot = new Vector2(0f, 0.5f);
            item.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            item.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height < 0f ? width : height);
            item.anchoredPosition = new Vector2(left, 0f);
        }

        private Sprite CostIcon(ControllerInput input)
        {
            int direction = (int)input - (int)ControllerInput.Up;
            if (direction >= 0 && direction <= (int)ControllerInput.Right - (int)ControllerInput.Up
                && direction < directionSprites.Length) return directionSprites[direction];
            if (faceButtonSprites.Length < 4) return null;
            switch (input)
            {
                case ControllerInput.X: return faceButtonSprites[0];
                case ControllerInput.A: return faceButtonSprites[1];
                case ControllerInput.Y: return faceButtonSprites[2];
                case ControllerInput.B: return faceButtonSprites[3];
                default: return null;
            }
        }

        private void ShowPurchaseScrim()
        {
            if (!usePurchaseScrim) return;
            Graphic backdrop = dismissOverlayButton.targetGraphic;
            previousScrim = backdrop.color;
            backdrop.color = purchaseScrim;
        }

        public void ShowReveal(FocusedCardRevealModel cardReveal)
        {
            RequireAcquired();
            ValidateReferences();
            Unbind();
            revealModel = cardReveal ?? throw new ArgumentNullException(nameof(cardReveal));
            panel.SetActive(true);
            SetUnusedRootsActive(false);
            titleLabel.text = revealModel.HeaderTitle;
            instructionLabel.text = revealModel.ResultState;
            statusLabel.text = revealModel.Body;
            bool hasSecondary = revealModel.Secondary != null;
            cancelButton.gameObject.SetActive(hasSecondary);
            if (hasSecondary)
            {
                cancelButtonLabel.text = revealModel.SecondaryLabel;
                BindButton(cancelButton, CompleteRevealSecondary);
            }
            dismissOverlayButton.interactable = false;
            if (prizePanel != null && revealModel.IsPrize)
            {
                panel.SetActive(false);
                prizePanel.SetActive(true);
                prizeArtwork.texture = revealModel.FrontArtwork;
                ShowPurchaseScrim();
                prizeType.text = usePurchaseScrim && revealModel.ResultState == "ABILITY · PRIZE"
                    ? "Ability · Prize" : revealModel.ResultState;
                prizeName.text = revealModel.CardTitle;
                prizeBody.text = revealModel.Body;
                if (prizeDescriptionScroll != null)
                {
                    LayoutRebuilder.ForceRebuildLayoutImmediate(prizeDescriptionScroll.content);
                    prizeDescriptionScroll.StopMovement();
                    prizeDescriptionScroll.verticalNormalizedPosition = 1f;
                }
                BindButton(rejectPrize, CompleteRevealSecondary);
                BindButton(takePrize, CompleteReveal);
                ignoreSubmitUntilFrame = Time.frameCount + 1;
                ClearSelectedUiObject();
                return;
            }
            confirmButtonLabel.text = revealModel.CompletionLabel;
            confirmButton.interactable = true;
            BindButton(confirmButton, CompleteReveal);

            FocusedCardOptionView card = uiService.AcquirePooled<FocusedCardOptionView>(
                UiPrefabIds.FocusedCardOption,
                optionsRoot);
            card.Bind(new FocusedCardOptionModel(
                revealModel.CardId,
                "MYSTERY",
                string.Empty,
                revealModel.BackArtwork,
                false), IgnoreChoice);
            optionsRoot.sizeDelta = new Vector2(fanMinimumWidth, fanHeight);
            RectTransform cardTransform = card.GetComponent<RectTransform>();
            cardTransform.anchorMin = new Vector2(0f, 0.5f);
            cardTransform.anchorMax = new Vector2(0f, 0.5f);
            cardTransform.pivot = new Vector2(0.5f, 0.5f);
            card.SetCardSize(revealCardSize);
            card.SetFanPose(new Vector2(fanMinimumWidth * 0.5f, 0f), 0f, false);
            card.Show();
            optionViews.Add(card);
            optionsScrollRect.horizontalNormalizedPosition = 0.5f;
            card.ShowReveal(
                revealModel.BackArtwork,
                revealModel.FrontArtwork,
                revealModel.CardTitle,
                revealModel.CardSubtitle,
                null);
            ClearSelectedUiObject();
        }

        public override void Hide()
        {
            if (panel != null) panel.SetActive(false);
            if (purchasePanel != null) purchasePanel.SetActive(false);
            if (prizePanel != null) prizePanel.SetActive(false);
            base.Hide();
            ClearSelectedUiObject();
        }

        public override void Unbind()
        {
            ReleaseOptions();
            selectedCardIds.Clear();
            model = null;
            revealModel = null;
            RemoveListeners(dismissOverlayButton);
            RemoveListeners(confirmButton);
            RemoveListeners(cancelButton);
            RemoveListeners(rejectPrize);
            RemoveListeners(takePrize);
            RemoveListeners(purchaseConfirm);
            RemoveListeners(purchaseCancel);
            if (previousScrim.HasValue)
            {
                dismissOverlayButton.targetGraphic.color = previousScrim.Value;
                previousScrim = null;
            }
            if (purchasePanel != null) purchasePanel.SetActive(false);
            if (prizePanel != null) prizePanel.SetActive(false);
            if (purchaseSummary != null) purchaseSummary.SetActive(false);
            if (purchaseLegend != null) purchaseLegend.SetActive(false);
            SetLayoutMode(false);
            if (dismissOverlayButton != null) dismissOverlayButton.interactable = true;
            if (cancelButton != null) cancelButton.gameObject.SetActive(true);
            if (confirmButton != null) confirmButton.interactable = false;
            if (panel != null) panel.SetActive(false);
            if (titleLabel != null) titleLabel.text = string.Empty;
            if (instructionLabel != null) instructionLabel.text = string.Empty;
            if (statusLabel != null) statusLabel.text = string.Empty;
            if (confirmButtonLabel != null) confirmButtonLabel.text = string.Empty;
            if (cancelButtonLabel != null) cancelButtonLabel.text = string.Empty;
            SetUnusedRootsActive(true);
        }

        private void SetLayoutMode(bool avatar)
        {
            if (avatarDimensions == null) return;
            avatarDimensions.SetActive(avatar);
            standardDimensions.SetActive(!avatar);
            avatarInstruction.gameObject.SetActive(avatar);
            instructionLabel.gameObject.SetActive(!avatar);
            avatarWell.SetActive(avatar);
        }

        private void BuildOptions()
        {
            for (int i = 0; i < model.Options.Count; i++)
            {
                FocusedCardOptionModel option = model.Options[i];
                FocusedCardOptionView view =
                    uiService.AcquirePooled<FocusedCardOptionView>(
                        UiPrefabIds.FocusedCardOption,
                        CardsRoot);
                view.Bind(option, ToggleSelection);
                if (option.Selected) selectedCardIds.Add(option.CardId);
                view.Show();
                optionViews.Add(view);
            }
            ArrangeFan(animateEntry: true);
        }

        private void ToggleSelection(TabletopObjectId cardId)
        {
            int index = selectedCardIds.IndexOf(cardId);
            if (index >= 0)
            {
                selectedCardIds.RemoveAt(index);
            }
            else
            {
                if (model.MaximumSelectionCount == 1) selectedCardIds.Clear();
                if (selectedCardIds.Count >= model.MaximumSelectionCount) return;
                selectedCardIds.Add(cardId);
            }
            RefreshSelectionState();
        }

        // To-do 18 (owner, 2026-12-19): while a payment cannot be confirmed, say what is missing.
        private string PaymentHint()
        {
            if (confirmButton.interactable) return model.Status;
            int missing = model.MaximumSelectionCount - selectedCardIds.Count;
            if (missing > 0) return $"choose {missing} more {(missing == 1 ? "card" : "cards")} · {model.Status}";
            return "these cards do not match the cost: each part of the cost needs its own matching card";
        }

        private void RefreshSelectionState()
        {
            for (int i = 0; i < optionViews.Count; i++)
                optionViews[i].SetSelected(selectedCardIds.Contains(optionViews[i].CardId));
            confirmButton.interactable = model != null && model.CanConfirm(selectedCardIds.AsReadOnly());
            if (UsesPurchasePanel)
            {
                purchaseConfirm.interactable = confirmButton.interactable;
                purchaseStatus.text = $"{selectedCardIds.Count} of {model.MaximumSelectionCount} selected · "
                    + (confirmButton.interactable ? "These cards will be spent." : PaymentHint());
            }
            else if (model?.Purchase != null && purchaseSummary != null)
            {
                int needed = model.MaximumSelectionCount;
                statusLabel.text = $"{selectedCardIds.Count} of {needed} selected · {PaymentHint()}";
                confirmButtonLabel.text = "Confirm cards";
            }
        }

        private void Confirm()
        {
            if (model == null || !model.CanConfirm(selectedCardIds.AsReadOnly())) return;
            model.Confirm(new List<TabletopObjectId>(selectedCardIds).AsReadOnly());
        }

        private void CompleteReveal()
        {
            Action completed = revealModel?.Completed;
            completed?.Invoke();
        }

        private void CompleteRevealSecondary()
        {
            Action secondary = revealModel?.Secondary;
            secondary?.Invoke();
        }

        private static void IgnoreChoice(TabletopObjectId _)
        {
        }

        private void ArrangeFan(bool animateEntry)
        {
            bool spread = model != null && model.Spread;
            bool purchase = model?.Purchase != null && purchaseSummary != null;
            SetHandWindowWidth(-1f); // feedback 06: only a hand pick widens the window
            if (purchase || spread && purchaseSummary != null)
            {
                ArrangeStraight(purchase ? purchaseCardSize : avatarCardSize, purchase);
                return;
            }
            float spacing = spread ? fanSpacing * 1.75f : fanSpacing;
            float width = Mathf.Max(fanMinimumWidth, ((optionViews.Count - 1) * spacing) + 170f);
            if (!spread) width = FitHandRow(width, ref spacing);
            optionsRoot.sizeDelta = new Vector2(width, fanHeight);
            float center = (optionViews.Count - 1) * 0.5f;
            for (int i = 0; i < optionViews.Count; i++)
            {
                float offset = i - center;
                RectTransform card = optionViews[i].GetComponent<RectTransform>();
                card.anchorMin = new Vector2(0f, 0.5f);
                card.anchorMax = new Vector2(0f, 0.5f);
                card.pivot = new Vector2(0.5f, 0.5f);
                optionViews[i].SetFanPose(
                    new Vector2((width * 0.5f) + (offset * spacing), spread ? 0f : -Mathf.Abs(offset) * fanDropPerCard),
                    spread ? 0f : -offset * fanTiltPerCard,
                    animateEntry);
            }
            optionsScrollRect.horizontalNormalizedPosition = 0.5f;
        }

        // Designer feedback 06 (2026-12-26): with a full hand the first and last cards were cut off while the screen beside
        // the window was empty. The window widens into that space (keeping a margin to the screen's edges); if the hand
        // still does not fit, the cards overlap a little more. The row then fills the card area, so the cards sit centred
        // with even margins. Every pick from the hand uses this layout. Event-time only.
        // The window's size comes from its layout (the standard dimensions' layout element), so that is what widens.
        private const float HandRowScreenMargin = 60f;
        private LayoutElement standardSize;
        private float standardAuthoredWidth = -1f;

        // A width below zero puts the authored width back.
        private void SetHandWindowWidth(float width)
        {
            if (standardSize == null && standardDimensions != null) standardSize = standardDimensions.GetComponent<LayoutElement>();
            if (standardSize == null) return;
            if (standardAuthoredWidth < 0f) standardAuthoredWidth = standardSize.preferredWidth;
            if (width < 0f) width = standardAuthoredWidth;
            if (Mathf.Approximately(standardSize.preferredWidth, width)) return;
            standardSize.minWidth = width;
            standardSize.preferredWidth = width;
            LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)panel.transform);
        }

        private float FitHandRow(float needed, ref float spacing)
        {
            RectTransform strip = panel.transform as RectTransform;
            RectTransform area = optionsScrollRect.viewport != null
                ? optionsScrollRect.viewport : optionsScrollRect.transform as RectTransform;
            RectTransform screen = strip != null ? strip.parent as RectTransform : null;
            if (strip == null || area == null || screen == null) return needed;
            float view = area.rect.width;
            if (needed > view && view > 0f && standardAuthoredWidth > 0f)
            {
                float share = view / Mathf.Max(1f, strip.rect.width); // how much of the window the card area spans
                float room = screen.rect.width - (2f * HandRowScreenMargin);
                float wanted = standardAuthoredWidth + ((needed - view) / Mathf.Max(0.1f, share));
                SetHandWindowWidth(Mathf.Clamp(wanted, standardAuthoredWidth, Mathf.Max(standardAuthoredWidth, room)));
                view = area.rect.width;
            }

            int count = optionViews.Count;
            if (needed > view && count > 1)
            {
                spacing = Mathf.Max(24f, (view - 170f) / (count - 1));
                needed = ((count - 1) * spacing) + 170f;
            }

            return Mathf.Max(needed, view);
        }

        private void ArrangeStraight(Vector2 size, bool purchase)
        {
            float spacing = size.x + straightSpacing;
            float cardsWidth = Mathf.Max(0, optionViews.Count - 1) * spacing + size.x;
            if (UsesPurchasePanel)
            {
                spacing = size.x + 4f;
                cardsWidth = Mathf.Max(0, optionViews.Count - 1) * spacing + size.x;
            }
            float width = Mathf.Max(CardScroll.GetComponent<RectTransform>().rect.width, cardsWidth + 24f);
            CardsRoot.sizeDelta = new Vector2(width, size.y + (UsesPurchasePanel ? 12f : 30f));
            float firstCard = (UsesPurchasePanel ? 4f : purchase ? 12f : (width - cardsWidth) * 0.5f) + size.x * 0.5f;
            for (int i = 0; i < optionViews.Count; i++)
            {
                FocusedCardOptionView item = optionViews[i];
                RectTransform card = item.GetComponent<RectTransform>();
                card.anchorMin = card.anchorMax = new Vector2(0f, 0.5f);
                card.pivot = new Vector2(0.5f, 0.5f);
                item.SetCardSize(size);
                item.SetFlatStyle(purchase, !purchase);
                float y = UsesPurchasePanel ? 0f : purchase ? -45f : -6f;
                item.SetFanPose(new Vector2(firstCard + spacing * i, y), 0f, false);
            }
            CardScroll.horizontalNormalizedPosition = 0f;
        }

        private void ReleaseOptions()
        {
            for (int i = optionViews.Count - 1; i >= 0; i--)
            {
                if (optionViews[i] != null && uiService != null) uiService.Release(optionViews[i]);
            }
            optionViews.Clear();
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null) return;
            if (keyboard.escapeKey.wasPressedThisFrame && model != null) model.Dismiss();
            else if (prizePanel != null && prizePanel.activeSelf
                && Time.frameCount > ignoreSubmitUntilFrame
                && EventSystem.current?.currentSelectedGameObject == null
                && keyboard.enterKey.wasPressedThisFrame) CompleteReveal();
        }

        private void SetUnusedRootsActive(bool active)
        {
            if (unusedAuthoredRoots == null) return;
            for (int i = 0; i < unusedAuthoredRoots.Length; i++)
                if (unusedAuthoredRoots[i] != null) unusedAuthoredRoots[i].SetActive(active);
        }

        private static void BindButton(Button button, Action callback)
        {
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(callback.Invoke);
        }

        private static void RemoveListeners(Button button)
        {
            if (button != null) button.onClick.RemoveAllListeners();
        }

        private void ClearSelectedUiObject()
        {
            EventSystem current = EventSystem.current;
            if (current != null
                && current.currentSelectedGameObject != null
                && current.currentSelectedGameObject.transform.IsChildOf(transform))
            {
                current.SetSelectedGameObject(null);
            }
        }
    }

    public sealed class FocusedCardOptionModel
    {
        public FocusedCardOptionModel(
            TabletopObjectId cardId,
            string title,
            string subtitle,
            Texture artwork,
            bool eligible,
            bool selected = false)
        {
            if (cardId.IsEmpty) throw new ArgumentException("A focused Card option requires an authoritative Card ID.", nameof(cardId));
            if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A focused Card option requires a title.", nameof(title));
            CardId = cardId;
            Title = title;
            Subtitle = subtitle ?? string.Empty;
            Artwork = artwork;
            Eligible = eligible;
            Selected = selected;
        }

        public TabletopObjectId CardId { get; }
        public string Title { get; }
        public string Subtitle { get; }
        public Texture Artwork { get; }
        public bool Eligible { get; }
        public bool Selected { get; }
    }

    public sealed class FocusedCardSelectionModel
    {
        public FocusedCardSelectionModel(
            string title,
            string instruction,
            string status,
            string confirmLabel,
            IReadOnlyList<FocusedCardOptionModel> options,
            int maximumSelectionCount,
            Func<IReadOnlyList<TabletopObjectId>, bool> canConfirm,
            Action<IReadOnlyList<TabletopObjectId>> confirm,
            Action dismiss,
            string cancelLabel = null)
        {
            if (string.IsNullOrWhiteSpace(title)) throw new ArgumentException("A focused Card selection requires a title.", nameof(title));
            if (string.IsNullOrWhiteSpace(confirmLabel)) throw new ArgumentException("A focused Card selection requires a confirm label.", nameof(confirmLabel));
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (maximumSelectionCount <= 0) throw new ArgumentOutOfRangeException(nameof(maximumSelectionCount));
            Title = title;
            Instruction = instruction ?? string.Empty;
            Status = status ?? string.Empty;
            ConfirmLabel = confirmLabel;
            Options = options;
            MaximumSelectionCount = maximumSelectionCount;
            CanConfirm = canConfirm ?? throw new ArgumentNullException(nameof(canConfirm));
            Confirm = confirm ?? throw new ArgumentNullException(nameof(confirm));
            Dismiss = dismiss ?? throw new ArgumentNullException(nameof(dismiss));
            CancelLabel = cancelLabel ?? string.Empty;
        }

        public string Title { get; }
        public string Instruction { get; }
        public string Status { get; }
        public string ConfirmLabel { get; }
        public IReadOnlyList<FocusedCardOptionModel> Options { get; }
        public int MaximumSelectionCount { get; }
        public Func<IReadOnlyList<TabletopObjectId>, bool> CanConfirm { get; }
        public Action<IReadOnlyList<TabletopObjectId>> Confirm { get; }
        public Action Dismiss { get; }

        /// <summary>The cancel button's words ("Not now", "Let it happen"); empty: "Cancel".</summary>
        public string CancelLabel { get; }

        /// <summary>P8A: the cards side by side at full size (no fan, no overlap), e.g. the Avatar draft.</summary>
        public bool Spread { get; set; }
        public PurchaseSummary Purchase { get; set; }

        public sealed class PurchaseSummary
        {
            public string Name;
            public Texture Artwork;
            public string Cost;
            public InputCostData Requirements;
            // Owner, 2026-12-26 ("when you take a card from the floor… it should be same as when we're buying"): a card
            // taken from the floor uses this panel too, with its own word ("take").
            public string Verb = "buy";
        }

        /// <summary>Choices shown spread (side by side): the Avatar draft. A guest rebuilds the model from its title.</summary>
        public const string AvatarDraftTitle = "CHOOSE YOUR AVATAR";
        public static bool IsSpreadTitle(string title) => string.Equals(title, AvatarDraftTitle, StringComparison.Ordinal);
    }

    public sealed class FocusedCardRevealModel
    {
        public FocusedCardRevealModel(
            TabletopObjectId cardId,
            Texture backArtwork,
            Texture frontArtwork,
            string headerTitle,
            string resultState,
            string cardTitle,
            string cardSubtitle,
            string body,
            string completionLabel,
            Action completed,
            string secondaryLabel = null,
            Action secondary = null)
        {
            if (cardId.IsEmpty) throw new ArgumentException("A focused reveal requires an authoritative Card ID.", nameof(cardId));
            CardId = cardId;
            BackArtwork = backArtwork;
            FrontArtwork = frontArtwork;
            HeaderTitle = string.IsNullOrWhiteSpace(headerTitle) ? "RESULT" : headerTitle;
            ResultState = resultState ?? string.Empty;
            CardTitle = cardTitle ?? string.Empty;
            CardSubtitle = cardSubtitle ?? string.Empty;
            Body = body ?? string.Empty;
            CompletionLabel = string.IsNullOrWhiteSpace(completionLabel) ? "Return" : completionLabel;
            Completed = completed ?? throw new ArgumentNullException(nameof(completed));
            SecondaryLabel = secondaryLabel ?? string.Empty;
            Secondary = secondary;
        }

        public TabletopObjectId CardId { get; }
        /// <summary>P7: shown in full even where the quiet levels turn popups into a line (a popup the host relays to the player it belongs to).</summary>
        public bool AlwaysAsk { get; set; }

        public Texture BackArtwork { get; }
        public Texture FrontArtwork { get; }
        public string HeaderTitle { get; }
        public string ResultState { get; }
        public string CardTitle { get; }
        public string CardSubtitle { get; }
        public string Body { get; }
        public string CompletionLabel { get; }
        internal bool IsPrize => CompletionLabel == "Take it" && SecondaryLabel == "Reject" && Secondary != null;
        public Action Completed { get; }

        /// <summary>Optional second button (for example "Return to Tabletop" beside "Resolve Trap").</summary>
        public string SecondaryLabel { get; }
        public Action Secondary { get; }
    }
}
