using System;
using System.Collections;
using ConsoleCards.Core.Identifiers;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>
    /// Generic, prefab-authored representation of one authoritative Card identity in a
    /// focused card-selection interaction. It owns only hover/selection/reveal presentation.
    /// </summary>
    public sealed class FocusedCardOptionView : ReusableUiView,
        IPointerEnterHandler,
        IPointerExitHandler
    {
        [SerializeField] private RectTransform cardTransform;
        [SerializeField] private Image surface;
        [SerializeField] private RawImage artwork;
        [SerializeField] private RawImage paymentArtwork;
        [SerializeField] private RawImage avatarArtwork;
        [SerializeField] private Image selectionOutline;
        [SerializeField] private GameObject paymentTick;
        [SerializeField] private Text avatarLabel;
        [SerializeField] private Image avatarOutline;
        [SerializeField] private Sprite avatarCardSprite;
        [SerializeField] private Color avatarCardSurface = new Color32(55, 61, 63, 255);
        [SerializeField] private Color avatarTakenSurface = new Color32(36, 37, 37, 255);
        [SerializeField] private Color flatSelectedSurface = new Color32(19, 73, 81, 255);
        [SerializeField] private Button button;
        [SerializeField] private Text label;
        [SerializeField] private LayoutElement layoutElement;
        [Tooltip("Card size in a fan (canvas units). Edit on the Final UI prefab.")]
        [SerializeField] private Vector2 cardSize = new Vector2(148f, 214f);

        [Header("Card colours (set by the prefab builder, UI-1c)")]
        [SerializeField] private Color eligibleSurface = new Color(0.16f, 0.25f, 0.36f, 1f);
        [SerializeField] private Color selectedSurface = new Color(0.20f, 0.62f, 0.78f, 1f);
        [SerializeField] private Color ineligibleSurface = new Color(0.075f, 0.09f, 0.12f, 0.92f);
        [SerializeField] private Color eligibleArtwork = Color.white;
        [SerializeField] private Color ineligibleArtwork = new Color(0.30f, 0.30f, 0.30f, 0.72f);
        [SerializeField] private Color eligibleText = Color.white;
        [SerializeField] private Color ineligibleText = new Color(0.50f, 0.54f, 0.60f, 1f);

        private TabletopObjectId cardId;
        private bool eligible;
        private bool selected;
        private bool hovered;
        private bool flat;
        private bool avatarStyle;
        private Vector2 restingPosition;
        private float restingRotation;
        private Action<TabletopObjectId> selectedCallback;
        private Coroutine revealRoutine;

        public TabletopObjectId CardId => cardId;

        public void ValidateReferences()
        {
            if (cardTransform == null
                || surface == null
                || artwork == null
                || button == null
                || label == null
                || layoutElement == null)
            {
                throw new InvalidOperationException(
                    "FocusedCardOptionView requires its authored Card surface, artwork, label, Button, and layout references.");
            }
        }

        public void Bind(FocusedCardOptionModel model, Action<TabletopObjectId> choose)
        {
            RequireAcquired();
            if (model == null) throw new ArgumentNullException(nameof(model));
            ValidateReferences();
            Unbind();

            cardId = model.CardId;
            eligible = model.Eligible;
            selected = model.Selected;
            selectedCallback = choose ?? throw new ArgumentNullException(nameof(choose));
            artwork.texture = model.Artwork;
            artwork.enabled = model.Artwork != null;
            SetFlatStyle(false, false);
            label.text = string.IsNullOrWhiteSpace(model.Subtitle)
                ? model.Title
                : $"{model.Title}\n<size=12>{model.Subtitle}</size>";
            if (avatarLabel != null)
                avatarLabel.text = string.IsNullOrWhiteSpace(model.Subtitle)
                    ? model.Title
                    : $"{model.Title}\n<size=21>{model.Subtitle}</size>";
            layoutElement.preferredWidth = cardSize.x;
            layoutElement.preferredHeight = cardSize.y;
            button.interactable = eligible;
            button.onClick.AddListener(Choose);
            ApplyVisualState(immediate: true);
        }

        /// <summary>Overrides the card size until the next Bind (the reveal shows one larger card).</summary>
        public void SetCardSize(Vector2 size)
        {
            if (size.x <= 0f || size.y <= 0f) return;
            layoutElement.preferredWidth = size.x;
            layoutElement.preferredHeight = size.y;
        }

        public void SetFanPose(Vector2 anchoredPosition, float rotationDegrees, bool animateEntry)
        {
            restingPosition = anchoredPosition;
            restingRotation = rotationDegrees;
            cardTransform.sizeDelta = new Vector2(
                layoutElement.preferredWidth,
                layoutElement.preferredHeight);
            cardTransform.localRotation = Quaternion.Euler(0f, 0f, rotationDegrees);
            if (animateEntry)
            {
                cardTransform.anchoredPosition = anchoredPosition + new Vector2(0f, -44f);
                cardTransform.localScale = Vector3.one * 0.94f;
            }
            else
            {
                ApplyVisualState(immediate: true);
            }
        }

        public void SetFlatStyle(bool purchase, bool avatar)
        {
            flat = purchase || avatar;
            avatarStyle = avatar;
            if (avatarCardSprite != null) surface.overrideSprite = avatar ? avatarCardSprite : null;
            if (paymentArtwork != null)
            {
                if (paymentTick != null) paymentTick.SetActive(purchase);
                paymentArtwork.texture = purchase ? artwork.texture : null;
                paymentArtwork.gameObject.SetActive(purchase && artwork.texture != null);
            }
            if (avatarArtwork != null)
            {
                avatarArtwork.texture = avatar ? artwork.texture : null;
                avatarArtwork.gameObject.SetActive(avatar && artwork.texture != null);
            }
            artwork.enabled = artwork.texture != null && (!purchase || paymentArtwork == null) && (!avatar || avatarArtwork == null);
            label.gameObject.SetActive((!purchase || artwork.texture == null) && (!avatar || avatarLabel == null));
            if (avatarLabel != null) avatarLabel.gameObject.SetActive(avatar);
        }

        public void SetSelected(bool value)
        {
            selected = value;
            ApplyVisualState(immediate: false);
        }

        public void ShowReveal(
            Texture backArtwork,
            Texture frontArtwork,
            string frontTitle,
            string frontSubtitle,
            Action completed)
        {
            if (revealRoutine != null) StopCoroutine(revealRoutine);
            eligible = false;
            selected = false;
            hovered = false;
            button.interactable = false;
            surface.color = eligibleSurface;
            artwork.texture = backArtwork;
            artwork.enabled = backArtwork != null;
            artwork.color = eligibleArtwork;
            label.text = "MYSTERY";
            label.color = eligibleText;
            revealRoutine = StartCoroutine(RevealSequence(
                frontArtwork,
                frontTitle,
                frontSubtitle,
                completed));
        }

        public override void Unbind()
        {
            if (revealRoutine != null)
            {
                StopCoroutine(revealRoutine);
                revealRoutine = null;
            }

            if (button != null)
            {
                button.onClick.RemoveAllListeners();
                button.interactable = false;
            }

            cardId = TabletopObjectId.Empty;
            eligible = false;
            selected = false;
            hovered = false;
            restingPosition = Vector2.zero;
            restingRotation = 0f;
            selectedCallback = null;
            if (artwork != null)
            {
                artwork.texture = null;
                artwork.enabled = false;
                artwork.color = Color.white;
            }
            if (label != null) label.text = string.Empty;
            if (cardTransform != null)
            {
                cardTransform.localScale = Vector3.one;
                cardTransform.localRotation = Quaternion.identity;
            }
        }

        public void OnPointerEnter(PointerEventData _)
        {
            if (!IsAcquired || !eligible) return;
            hovered = true;
            cardTransform.SetAsLastSibling();
        }

        public void OnPointerExit(PointerEventData _)
        {
            if (!IsAcquired) return;
            hovered = false;
        }

        private void Update()
        {
            if (!IsAcquired || revealRoutine != null || cardTransform == null) return;
            Vector2 targetPosition = restingPosition + new Vector2(0f, flat ? 0f : selected ? 28f : hovered ? 13f : 0f);
            float targetScale = flat ? 1f : selected ? 1.08f : hovered ? 1.035f : 1f;
            cardTransform.anchoredPosition = Vector2.Lerp(
                cardTransform.anchoredPosition,
                targetPosition,
                1f - Mathf.Exp(-18f * Time.unscaledDeltaTime));
            cardTransform.localScale = Vector3.Lerp(
                cardTransform.localScale,
                Vector3.one * targetScale,
                1f - Mathf.Exp(-18f * Time.unscaledDeltaTime));
            cardTransform.localRotation = Quaternion.Lerp(
                cardTransform.localRotation,
                Quaternion.Euler(0f, 0f, restingRotation),
                1f - Mathf.Exp(-18f * Time.unscaledDeltaTime));
        }

        private void Choose()
        {
            if (eligible) selectedCallback?.Invoke(cardId);
        }

        private void ApplyVisualState(bool immediate)
        {
            Color available = avatarStyle ? avatarCardSurface : eligibleSurface;
            Color unavailable = avatarStyle ? avatarTakenSurface : ineligibleSurface;
            surface.color = !eligible ? unavailable : selected ? (flat ? flatSelectedSurface : selectedSurface) : available;
            artwork.color = eligible ? eligibleArtwork : ineligibleArtwork;
            label.color = eligible ? eligibleText : ineligibleText;
            if (avatarLabel != null) avatarLabel.color = label.color;
            if (paymentArtwork != null) paymentArtwork.color = artwork.color;
            if (avatarArtwork != null) avatarArtwork.color = artwork.color;
            if (selectionOutline != null) selectionOutline.gameObject.SetActive(flat && selected && (!avatarStyle || avatarOutline == null));
            if (avatarOutline != null) avatarOutline.gameObject.SetActive(avatarStyle && selected);
            if (!flat && (selected || hovered)) cardTransform.SetAsLastSibling();
            if (!immediate) return;
            cardTransform.anchoredPosition = restingPosition + new Vector2(0f, selected && !flat ? 28f : 0f);
            cardTransform.localScale = Vector3.one * (selected && !flat ? 1.08f : 1f);
        }

        private IEnumerator RevealSequence(
            Texture frontArtwork,
            string frontTitle,
            string frontSubtitle,
            Action completed)
        {
            const float raiseDuration = 0.12f;
            const float halfFlipDuration = 0.16f;
            Vector2 start = restingPosition;
            Vector2 raised = restingPosition + new Vector2(0f, 34f);
            yield return Animate(raiseDuration, value =>
            {
                cardTransform.anchoredPosition = Vector2.Lerp(start, raised, value);
                cardTransform.localScale = Vector3.Lerp(Vector3.one, Vector3.one * 1.12f, value);
            });
            yield return Animate(halfFlipDuration, value =>
            {
                cardTransform.localRotation = Quaternion.Euler(
                    0f,
                    Mathf.Lerp(0f, 90f, value),
                    restingRotation);
            });

            artwork.texture = frontArtwork;
            artwork.enabled = frontArtwork != null;
            label.text = string.IsNullOrWhiteSpace(frontSubtitle)
                ? frontTitle
                : $"{frontTitle}\n<size=12>{frontSubtitle}</size>";

            yield return Animate(halfFlipDuration, value =>
            {
                cardTransform.localRotation = Quaternion.Euler(
                    0f,
                    Mathf.Lerp(-90f, 0f, value),
                    restingRotation);
            });
            yield return Animate(0.12f, value =>
            {
                cardTransform.anchoredPosition = Vector2.Lerp(raised, restingPosition, value);
                cardTransform.localScale = Vector3.Lerp(Vector3.one * 1.12f, Vector3.one, value);
            });
            revealRoutine = null;
            completed?.Invoke();
        }

        private static IEnumerator Animate(float duration, Action<float> apply)
        {
            float elapsed = 0f;
            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                apply(Mathf.Clamp01(elapsed / duration));
                yield return null;
            }
            apply(1f);
        }
    }
}
