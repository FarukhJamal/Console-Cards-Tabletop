using System;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>An authored disclosure item reused for the selected game's read-only rules.</summary>
    public sealed class FrontEndGameSheetRuleView : MonoBehaviour
    {
        [SerializeField] private Button header;
        [SerializeField] private Text title;
        [SerializeField] private Text body;
        [SerializeField] private GameObject bodyPanel;
        [SerializeField] private RectTransform arrow;

        internal void ValidateReferences()
        {
            if (header == null || title == null || body == null || bodyPanel == null || arrow == null)
                throw new InvalidOperationException("The Game Sheet rule disclosure is missing required references.");
        }

        private void Awake() => header.onClick.AddListener(Toggle);
        private void OnDestroy() => header.onClick.RemoveListener(Toggle);

        internal void Render(string heading, string content, bool open, bool richText)
        {
            title.text = heading;
            body.supportRichText = richText;
            body.text = content;
            SetOpen(open);
        }

        private void Toggle() => SetOpen(!bodyPanel.activeSelf);

        private void SetOpen(bool open)
        {
            bodyPanel.SetActive(open);
            arrow.localEulerAngles = new Vector3(0f, 0f, open ? -90f : 0f);
        }
    }
}
