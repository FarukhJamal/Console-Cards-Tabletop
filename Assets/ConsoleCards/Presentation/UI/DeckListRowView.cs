using System;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>A deck or part in the authoring board's indented list.</summary>
    public sealed class DeckListRowView : MonoBehaviour
    {
        [SerializeField] private Button selectButton;
        [SerializeField] private Image surface;
        [SerializeField] private Text nameLabel;
        [SerializeField] private Text detailLabel;
        [SerializeField] private GameObject[] indentSteps;
        [SerializeField] private GameObject disclosureGutter;
        [SerializeField] private Button disclosure;
        [SerializeField] private RectTransform disclosureIcon;
        [SerializeField] private Sprite selectedSurface;
        [SerializeField] private Sprite idleSurface;

        private string id;
        private Action<string> select;
        private Action<string> toggle;

        private void Awake()
        {
            selectButton.onClick.AddListener(Select);
            disclosure.onClick.AddListener(Toggle);
        }

        internal void Render(CardEditorRowModel row, bool collapsed, Action<string> selectDeck, Action<string> toggleChildren)
        {
            id = row.Id;
            select = selectDeck;
            toggle = toggleChildren;
            nameLabel.text = row.Name.ToUpperInvariant();
            detailLabel.text = row.Detail;
            surface.sprite = row.IsSelected ? selectedSurface : idleSurface;
            for (int i = 0; i < indentSteps.Length; i++) indentSteps[i].SetActive(i < row.Depth);
            disclosure.gameObject.SetActive(row.HasChildren);
            disclosureGutter.SetActive(row.HasChildren);
            disclosureIcon.localEulerAngles = new Vector3(0f, 0f, collapsed ? 90f : 0f);
            gameObject.SetActive(true);
        }

        internal void Hide()
        {
            select = null;
            toggle = null;
            gameObject.SetActive(false);
        }

        private void Select() => select?.Invoke(id);
        private void Toggle() => toggle?.Invoke(id);
    }
}
