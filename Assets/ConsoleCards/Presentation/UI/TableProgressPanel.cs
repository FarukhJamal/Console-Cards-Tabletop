using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>Presentation data for the existing table save service.</summary>
    public sealed class TableProgressModel
    {
        public IReadOnlyList<Entry> Entries;
        public string DefaultName;
        public string Message;
        public Func<string, TableProgressModel> Save;

        public sealed class Entry
        {
            public string Name;
            public string SavedAt;
            public bool IsAutosave;
            public Action Load;
        }
    }

    public sealed class TableProgressPanel : MonoBehaviour
    {
        [Serializable]
        private sealed class Row
        {
            public Button Button;
            public Text Name;
            public Text SavedAt;
        }

        [SerializeField] private Row[] rows;
        [SerializeField] private InputField newName;
        [SerializeField] private Text status;
        [SerializeField] private Button close;
        [SerializeField] private Button cancel;
        [SerializeField] private Button save;
        [SerializeField] private Button load;
        [SerializeField] private ScrollRect scroll;
        [SerializeField] private GameObject savedHeading;
        [SerializeField] private GameObject autosaveHeading;

        private TableProgressModel model;
        private TableProgressModel.Entry selected;
        private Action goBack;
        private Image selectedImage;
        private Color previousSelectionColor;

        public bool IsOpen => gameObject.activeSelf;

        public void Open(TableProgressModel data, Action back)
        {
            Close();
            goBack = back;
            close.onClick.AddListener(Back);
            cancel.onClick.AddListener(Back);
            load.onClick.AddListener(Load);
            save.onClick.AddListener(Save);
            newName.onValueChanged.AddListener(_ => UpdateActions());
            gameObject.SetActive(true);
            Render(data);
        }

        private void Back()
        {
            if (newName.isFocused) newName.DeactivateInputField();
            goBack?.Invoke();
        }

        public void Close()
        {
            gameObject.SetActive(false);
            goBack = null;
            model = null;
            ClearHighlight();
            selected = null;
            close.onClick.RemoveListener(Back);
            cancel.onClick.RemoveListener(Back);
            load.onClick.RemoveListener(Load);
            save.onClick.RemoveListener(Save);
            newName.onValueChanged.RemoveAllListeners();
            foreach (Row row in rows) row.Button.onClick.RemoveAllListeners();
        }

        private void Render(TableProgressModel data)
        {
            model = data;
            ClearHighlight();
            selected = null;
            newName.SetTextWithoutNotify(data.DefaultName);
            newName.interactable = data.Save != null;
            status.text = data.Message;
            var entries = data.Entries.OrderBy(entry => entry.IsAutosave).ToArray();
            int manualCount = entries.Count(entry => !entry.IsAutosave);
            if (savedHeading != null)
            {
                savedHeading.SetActive(manualCount > 0);
                savedHeading.transform.SetAsFirstSibling();
            }
            if (autosaveHeading != null)
            {
                autosaveHeading.SetActive(manualCount < entries.Length);
                autosaveHeading.transform.SetSiblingIndex(manualCount + 1);
            }
            for (int index = 0; index < rows.Length; index++)
            {
                Row row = rows[index];
                row.Button.onClick.RemoveAllListeners();
                row.Button.gameObject.SetActive(index < entries.Length);
                if (index >= entries.Length) continue;
                TableProgressModel.Entry entry = entries[index];
                row.Name.text = entry.Name;
                row.SavedAt.text = entry.SavedAt;
                row.Button.onClick.AddListener(() => Select(row, entry));
            }

            scroll.verticalNormalizedPosition = 1f;
            UpdateActions();
        }

        private void Select(Row row, TableProgressModel.Entry entry)
        {
            ClearHighlight();
            selected = entry;
            selectedImage = row.Button.image;
            previousSelectionColor = selectedImage.color;
            selectedImage.color = new Color32(21, 75, 81, 255);
            status.text = $"Selected: {entry.Name}";
            UpdateActions();
        }

        private void ClearHighlight()
        {
            if (selectedImage != null) selectedImage.color = previousSelectionColor;
            selectedImage = null;
        }

        private void UpdateActions()
        {
            save.interactable = model?.Save != null && !string.IsNullOrWhiteSpace(newName.text);
            load.interactable = selected?.Load != null;
        }

        private void Save()
        {
            if (save.interactable) Render(model.Save(newName.text));
        }

        private void Load()
        {
            Action action = selected?.Load;
            action?.Invoke();
        }
    }
}
