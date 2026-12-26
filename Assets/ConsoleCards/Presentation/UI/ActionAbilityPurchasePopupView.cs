using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>
    /// Prefab-authored catalog surface. Game-specific Presentation supplies authored definitions,
    /// affordability, and the authoritative purchase callback.
    /// </summary>
    public sealed class ActionAbilityPurchasePopupView : ReusableUiView
    {
        [SerializeField] private Button dismissOverlayButton;
        [SerializeField] private GameObject panel;
        [SerializeField] private RectTransform catalogRowsRoot;
        [SerializeField] private ScrollRect catalogScrollRect;
        [SerializeField] private Text cardNameLabel;
        [SerializeField] private RawImage artworkImage;
        [SerializeField] private Text descriptionLabel;
        [SerializeField] private Text inputCostLabel;
        [SerializeField] private Text affordabilityLabel;
        [SerializeField] private Text statusLabel;
        [SerializeField] private Button buyButton;
        [SerializeField] private Text buyButtonLabel;
        [SerializeField] private Button closeButton;
        [Header("Optional (added by Create Missing Gameplay UI Prefabs)")]
        [SerializeField] private Text titleLabel;
        [SerializeField] private Text listTitleLabel;
        [Header("Drawn ability picker")]
        [SerializeField] private GameObject drawPanel;
        [SerializeField] private RectTransform drawCards;
        [SerializeField] private DrawCard[] drawSlots = Array.Empty<DrawCard>();
        [SerializeField] private Text drawInstruction;
        [SerializeField] private Text drawStatus;
        [SerializeField] private Button drawBack;
        [SerializeField] private Button drawSkip;
        [SerializeField] private Text drawSkipLabel;
        [SerializeField] private Button drawBuy;
        [SerializeField] private Color drawScrim = new Color32(15, 24, 27, 157);
        [Tooltip("Designer feedback 07 (2026-12-26): the lighter neutral grey behind each drawn card, so a dimmed card "
            + "(the hand cannot pay for it) still stands apart from the window.")]
        [SerializeField] private Color drawTileFill = new Color32(60, 67, 70, 255);

        [Serializable]
        private sealed class DrawCard
        {
            public Button button;
            public RawImage artwork;
            public Text title;
            public GameObject selection;
            public GameObject selectedCaption;
        }

        private readonly List<PopupActionRowView> catalogRows =
            new List<PopupActionRowView>();
        private IReadOnlyList<ActionAbilityPurchaseOption> options;
        private ActionAbilityPurchaseOption selectedOption;
        private IRuntimeUiService uiService;
        private Action<string> purchase;
        private Action<int> buyDrawn;
        private int selectedDraw = -1;
        private static readonly Color UnaffordableTint = new Color(0.45f, 0.45f, 0.45f, 1f);
        private Color drawTitleColour = Color.white;
        private bool drawTitleColourKept;
        private Color? previousScrim;
        private Action dismiss;

        public void Initialize(IRuntimeUiService service)
        {
            uiService = service ?? throw new ArgumentNullException(nameof(service));
        }

        public void ValidateReferences()
        {
            if (dismissOverlayButton == null
                || panel == null
                || catalogRowsRoot == null
                || catalogScrollRect == null
                || cardNameLabel == null
                || artworkImage == null
                || descriptionLabel == null
                || inputCostLabel == null
                || affordabilityLabel == null
                || statusLabel == null
                || buyButton == null
                || buyButtonLabel == null
                || closeButton == null
                || uiService == null)
            {
                throw new InvalidOperationException(
                    "ActionAbilityPurchasePopupView requires its authored catalog, details, controls, and runtime UI service.");
            }
        }

        public void Bind(
            IReadOnlyList<ActionAbilityPurchaseOption> purchaseOptions,
            Action<string> purchaseSelected,
            Action dismissPopup,
            string statusMessage = "",
            string title = null,
            string listTitle = null)
        {
            RequireAcquired();
            if (purchaseOptions == null) throw new ArgumentNullException(nameof(purchaseOptions));

            ValidateReferences();
            Unbind();
            options = purchaseOptions;
            purchase = purchaseSelected ?? throw new ArgumentNullException(nameof(purchaseSelected));
            dismiss = dismissPopup ?? throw new ArgumentNullException(nameof(dismissPopup));
            dismissOverlayButton.interactable = true;
            BindButton(dismissOverlayButton, dismissPopup);
            BindButton(closeButton, dismissPopup);
            BindButton(buyButton, BuySelected);
            buyButtonLabel.text = "Buy";
            if (titleLabel != null && !string.IsNullOrEmpty(title)) titleLabel.text = title;
            if (listTitleLabel != null && !string.IsNullOrEmpty(listTitle)) listTitleLabel.text = listTitle;
            BuildCatalogRows();
            statusLabel.text = statusMessage ?? string.Empty;
            panel.SetActive(true);

            if (options.Count > 0)
            {
                Select(options[0]);
            }
            else
            {
                ClearSelection("There is nothing to buy here.");
            }

            catalogScrollRect.verticalNormalizedPosition = 1f;
            ClearSelectedUiObject();
        }

        public void BindDraw(
            IReadOnlyList<ActionAbilityPurchaseOption> drawn,
            Action<int> purchaseSelected,
            Action dismissPopup,
            Action finishBuying,
            string finishLabel)
        {
            RequireAcquired();
            ValidateReferences();
            if (drawn == null) throw new ArgumentNullException(nameof(drawn));
            if (drawPanel == null)
            {
                Bind(drawn, stableId =>
                {
                    for (int i = 0; i < drawn.Count; i++)
                    {
                        if (drawn[i].CardDefinitionStableId != stableId) continue;
                        purchaseSelected(i);
                        return;
                    }
                }, dismissPopup, "Select an ability from the draw.", "ABILITY DRAW", "DRAWN");
                return;
            }
            if (drawn.Count > drawSlots.Length)
                throw new InvalidOperationException("The drawn ability picker needs an authored slot for every card.");
            if (!drawTitleColourKept && drawSlots.Length > 0)
            {
                drawTitleColour = drawSlots[0].title.color; // the authored colour, restored for cards that can be paid
                drawTitleColourKept = true;
            }

            Unbind();
            options = drawn;
            buyDrawn = purchaseSelected ?? throw new ArgumentNullException(nameof(purchaseSelected));
            dismiss = dismissPopup ?? throw new ArgumentNullException(nameof(dismissPopup));
            dismissOverlayButton.interactable = false;
            Graphic backdrop = dismissOverlayButton.targetGraphic;
            previousScrim = backdrop.color;
            backdrop.color = drawScrim;
            panel.SetActive(false);
            drawPanel.SetActive(true);
            drawInstruction.text = drawn.Count == drawSlots.Length
                ? $"Select an ability from your {drawn.Count} drawn cards."
                : "Select an ability from the remaining draw.";
            BindButton(drawBack, dismiss);
            drawSkip.gameObject.SetActive(finishBuying != null);
            if (finishBuying != null)
            {
                drawSkipLabel.text = finishLabel;
                BindButton(drawSkip, finishBuying);
            }
            BindButton(drawBuy, () =>
            {
                if (selectedDraw >= 0 && options[selectedDraw].ForSale)
                    buyDrawn(selectedDraw);
            });
            for (int i = 0; i < drawn.Count; i++)
            {
                int index = i;
                DrawCard slot = drawSlots[i];
                ActionAbilityPurchaseOption option = drawn[i];
                slot.button.gameObject.SetActive(true);
                slot.artwork.texture = option.Artwork;
                slot.artwork.enabled = option.Artwork != null;
                slot.title.text = option.DisplayName.ToUpperInvariant();
                // To-do 19 (owner, 2026-12-19): a card the hand cannot pay for is greyed (it can still be looked at).
                slot.artwork.color = option.CanAfford ? Color.white : UnaffordableTint;
                slot.title.color = option.CanAfford ? drawTitleColour : UnaffordableTint;
                if (slot.button.transform.Find("Card tile fill") is RectTransform tileRect
                    && tileRect.TryGetComponent(out Graphic tile) && tile.color != drawTileFill)
                {
                    tile.color = drawTileFill; // feedback 07; the teal Selected tile still draws over it
                }

                BindButton(slot.button, () => SelectDrawnCard(index));
            }

            SelectDrawnCard(drawn.Count == 0 ? -1 : 0);
            LayoutRebuilder.ForceRebuildLayoutImmediate(drawCards);
            ClearSelectedUiObject();
        }

        private void SelectDrawnCard(int index)
        {
            selectedDraw = index;
            for (int i = 0; i < options.Count; i++)
            {
                drawSlots[i].selection.SetActive(i == index);
                drawSlots[i].selectedCaption.SetActive(i == index);
            }
            drawBuy.interactable = index >= 0 && options[index].ForSale;
            drawStatus.text = index < 0 ? "Nothing left in this draw."
                : options[index].CanAfford ? string.Empty : options[index].AffordabilityMessage;
        }

        public override void Hide()
        {
            if (panel != null) panel.SetActive(false);
            if (drawPanel != null) drawPanel.SetActive(false);
            base.Hide();
            ClearSelectedUiObject();
        }

        public void SetStatus(string message)
        {
            RequireAcquired();
            (buyDrawn != null ? drawStatus : statusLabel).text = message ?? string.Empty;
        }

        public override void Unbind()
        {
            for (int i = catalogRows.Count - 1; i >= 0; i--)
            {
                PopupActionRowView row = catalogRows[i];
                if (row != null && uiService != null) uiService.Release(row);
            }

            catalogRows.Clear();
            RemoveListeners(dismissOverlayButton);
            RemoveListeners(buyButton);
            RemoveListeners(closeButton);
            RemoveListeners(drawBack);
            RemoveListeners(drawSkip);
            RemoveListeners(drawBuy);
            if (previousScrim.HasValue)
            {
                dismissOverlayButton.targetGraphic.color = previousScrim.Value;
                previousScrim = null;
            }
            foreach (DrawCard slot in drawSlots)
            {
                RemoveListeners(slot.button);
                slot.artwork.texture = null;
                slot.button.gameObject.SetActive(false);
            }
            if (drawStatus != null) drawStatus.text = string.Empty;
            selectedDraw = -1;
            buyDrawn = null;
            options = null;
            selectedOption = null;
            purchase = null;
            dismiss = null;
            if (cardNameLabel != null) cardNameLabel.text = string.Empty;
            if (artworkImage != null)
            {
                artworkImage.texture = null;
                artworkImage.gameObject.SetActive(false);
            }
            if (descriptionLabel != null) descriptionLabel.text = string.Empty;
            if (inputCostLabel != null) inputCostLabel.text = string.Empty;
            if (affordabilityLabel != null) affordabilityLabel.text = string.Empty;
            if (statusLabel != null) statusLabel.text = string.Empty;
            if (buyButtonLabel != null) buyButtonLabel.text = string.Empty;
        }

        private void BuildCatalogRows()
        {
            for (int i = 0; i < options.Count; i++)
            {
                ActionAbilityPurchaseOption option = options[i];
                PopupActionRowView row =
                    uiService.AcquirePooled<PopupActionRowView>(
                        UiPrefabIds.PopupActionRow,
                        catalogRowsRoot);
                row.Bind(new PopupActionOption(
                    RowLabel(option),
                    true,
                    () => Select(option)));
                row.Show();
                catalogRows.Add(row);
            }
        }

        private void Select(ActionAbilityPurchaseOption option)
        {
            selectedOption = option ?? throw new ArgumentNullException(nameof(option));
            cardNameLabel.text = option.DisplayName;
            artworkImage.texture = option.Artwork;
            artworkImage.gameObject.SetActive(option.Artwork != null);
            descriptionLabel.text = option.Description;
            inputCostLabel.text = option.ForSale ? $"Cost: {option.InputCost}" : "Price not set yet";
            affordabilityLabel.text = option.AffordabilityMessage;
            // Affordability is informative; the authoritative service remains the final validator. A card without a
            // price is shown but cannot be bought.
            buyButton.interactable = option.ForSale;
            buyButtonLabel.text = option.ForSale ? "Buy" : "Not for sale";
        }

        // "Rush · Action", with "not for sale" for a card without a price.
        private static string RowLabel(ActionAbilityPurchaseOption option)
        {
            string label = string.IsNullOrEmpty(option.Kind) ? option.DisplayName : $"{option.DisplayName} · {option.Kind}";
            return option.ForSale ? label : $"{label} (not for sale)";
        }

        private void ClearSelection(string message)
        {
            selectedOption = null;
            cardNameLabel.text = "Nothing to buy";
            artworkImage.texture = null;
            artworkImage.gameObject.SetActive(false);
            descriptionLabel.text = message ?? string.Empty;
            inputCostLabel.text = string.Empty;
            affordabilityLabel.text = string.Empty;
            buyButton.interactable = false;
        }

        private void BuySelected()
        {
            if (selectedOption == null) return;
            purchase?.Invoke(selectedOption.CardDefinitionStableId);
        }

        private void Update()
        {
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            {
                dismiss?.Invoke();
            }
        }

        private static void BindButton(Button button, Action callback)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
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

    public sealed class ActionAbilityPurchaseOption
    {
        public ActionAbilityPurchaseOption(
            string cardDefinitionStableId,
            string displayName,
            string description,
            string inputCost,
            Texture artwork,
            bool canAfford,
            string affordabilityMessage,
            bool forSale = true,
            string kind = "")
        {
            if (string.IsNullOrWhiteSpace(cardDefinitionStableId))
                throw new ArgumentException("A purchase option requires a Card Definition ID.", nameof(cardDefinitionStableId));
            if (string.IsNullOrWhiteSpace(displayName))
                throw new ArgumentException("A purchase option requires a display name.", nameof(displayName));

            CardDefinitionStableId = cardDefinitionStableId;
            DisplayName = displayName;
            Description = description ?? string.Empty;
            InputCost = inputCost ?? string.Empty;
            Artwork = artwork;
            CanAfford = canAfford;
            AffordabilityMessage = affordabilityMessage ?? string.Empty;
            ForSale = forSale;
            Kind = kind ?? string.Empty;
        }

        public string CardDefinitionStableId { get; }

        public string DisplayName { get; }

        public string Description { get; }

        public string InputCost { get; }

        public Texture Artwork { get; }

        public bool CanAfford { get; }

        public string AffordabilityMessage { get; }

        /// <summary>False for a card listed without a price yet: shown, but Buy is off.</summary>
        public bool ForSale { get; }

        /// <summary>A short kind word shown with the name (for example Action or Reaction); may be empty.</summary>
        public string Kind { get; }
    }
}
