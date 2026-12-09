using System;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    public sealed class InteractionGuideView : ReusableUiView
    {
        [SerializeField] private GameObject guidePanel;
        [Tooltip("The always-on controls strip; hidden while Hints are off (doc 23, R1).")]
        [SerializeField] private GameObject controlsStrip;
        [SerializeField] private Button toggleButton;
        [SerializeField] private Text toggleButtonLabel;
        [SerializeField] private Button closeButton;
        [SerializeField] private Text titleLabel;
        [SerializeField] private Text bodyLabel;
        [SerializeField] private GameObject bookPanel;
        [SerializeField] private Button bookCloseButton;
        [SerializeField] private Button[] chapterTabs = Array.Empty<Button>();
        [SerializeField] private GameObject[] chapterPages = Array.Empty<GameObject>();
        [SerializeField] private Color activeChapter = new Color32(240, 103, 0, 255);
        [SerializeField] private Color inactiveChapter = new Color32(35, 39, 45, 255);
        [SerializeField] private string title = "Console Cards";
        [SerializeField, TextArea(8, 20)] private string guideText =
            "Click Card, Pawn, or Token: select\n"
            + "Click empty table: clear selection\n"
            + "Drag tabletop Card, Pawn, or Token: move\n"
            + "Drag contained Card: transfer or play to table\n"
            + "Drag tabletop Card onto Container: place in Container\n"
            + "Right-click Component: actions\n"
            + "Drag Hand Card left/right: reorder Hand\n"
            + "Esc: cancel / rollback\n"
            + "Mouse wheel + selection: rotate 15 degrees\n"
            + "Mouse wheel during placement: rotate preview 15 degrees\n"
            + "Mouse wheel + no selection: camera zoom\n"
            + "Scroll during drag: no zoom or rotation\n"
            + "F + selected Card: flip face\n"
            + "F + Pawn or Token: rejected, no visible change\n"
            + "WASD / Arrow keys: camera pan\n"
            + "Middle mouse drag: camera pan";

        private Action onGuideClosed;
        private bool showBook;
        private bool BookVisible => bookPanel != null && bookPanel.activeSelf;
        public bool IsGuideOpen => IsAcquired && gameObject.activeInHierarchy
            && (BookVisible || guidePanel != null && guidePanel.activeSelf);

        public void ValidateReferences()
        {
            if (guidePanel == null
                || toggleButton == null
                || toggleButtonLabel == null
                || closeButton == null
                || titleLabel == null
                || bodyLabel == null)
            {
                throw new InvalidOperationException(
                    "InteractionGuideView requires its authored panel, buttons, and text references.");
            }
        }

        public void Bind()
        {
            RequireAcquired();
            ValidateReferences();
            Unbind();
            titleLabel.text = title;
            bodyLabel.text = guideText;
            toggleButton.onClick.AddListener(ToggleGuide);
            closeButton.onClick.AddListener(HideGuide);
            if (bookPanel != null)
            {
                bookCloseButton.onClick.AddListener(HideGuide);
                for (int i = 0; i < chapterTabs.Length; i++)
                {
                    int chapter = i;
                    chapterTabs[i].onClick.AddListener(() => ShowChapter(chapter));
                }
            }
            // Starts closed (UI-1b): the controls strip covers everyday play; the full help opens on demand.
            SetGuideVisible(false);
        }

        /// <summary>Shows or hides the controls strip (Hints switch). The help card stays reachable from the Table menu.</summary>
        public void SetStripVisible(bool visible)
        {
            // Older prefabs were built without this reference, so the strip could never be hidden (owner, 2026-10-30:
            // it showed under HUD-B's END TURN). The builder names it ControlsStrip, a child of the root.
            if (controlsStrip == null)
            {
                Transform strip = transform.Find("ControlsStrip");
                if (strip != null) controlsStrip = strip.gameObject;
            }

            if (controlsStrip != null)
            {
                controlsStrip.SetActive(visible);
            }
        }

        /// <summary>Opens the help card (Table menu > Help).</summary>
        public void OpenGuide(Action onClosed = null, bool openBook = false)
        {
            if (guidePanel != null && toggleButtonLabel != null)
            {
                onGuideClosed = onClosed;
                showBook = openBook && bookPanel != null;
                SetGuideVisible(true);
            }
        }

        public void SelectCloseButton()
        {
            (BookVisible ? bookCloseButton : closeButton).Select();
        }

        public bool TryCloseGuide()
        {
            if (!IsGuideOpen) return false;
            HideGuide();
            return true;
        }

        public override void Unbind()
        {
            onGuideClosed = null;
            if (toggleButton != null)
            {
                toggleButton.onClick.RemoveAllListeners();
            }

            if (closeButton != null)
            {
                closeButton.onClick.RemoveAllListeners();
            }
            if (bookCloseButton != null) bookCloseButton.onClick.RemoveAllListeners();
            foreach (Button tab in chapterTabs) tab.onClick.RemoveAllListeners();
        }

        private void ToggleGuide()
        {
            if (BookVisible || guidePanel.activeSelf) HideGuide();
            else
            {
                showBook = false;
                SetGuideVisible(true);
            }
        }

        private void HideGuide()
        {
            SetGuideVisible(false);
            Action closed = onGuideClosed;
            onGuideClosed = null;
            closed?.Invoke();
        }

        private void SetGuideVisible(bool visible)
        {
            guidePanel.SetActive(visible && !showBook);
            if (bookPanel != null)
            {
                bookPanel.SetActive(visible && showBook);
                if (BookVisible) ShowChapter(0);
            }
            toggleButtonLabel.text = visible ? "Close help" : "? Help";
        }

        private void ShowChapter(int chapter)
        {
            for (int i = 0; i < chapterTabs.Length; i++)
            {
                bool selected = i == chapter;
                chapterTabs[i].image.color = selected ? activeChapter : inactiveChapter;
                chapterPages[i].SetActive(selected);
            }
        }
    }
}
