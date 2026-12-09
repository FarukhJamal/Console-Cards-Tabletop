using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    public sealed class FrontEndNavbarView : MonoBehaviour
    {
        [Serializable]
        private sealed class PlayerRow
        {
            public Button button;
            public Image frame;
            public RawImage portrait;
            public Text playerName;
            public Text description;
            public GameObject tick;
        }

        [SerializeField] private Button player;
        [SerializeField] private Text playerName;
        [SerializeField] private RawImage portrait;
        [SerializeField] private Button guide;
        [SerializeField] private Button settings;
        [SerializeField] private Image settingsLabel;
        [SerializeField] private GameObject settingsIndicator;
        [SerializeField] private GameObject joinLobbySettingsAccent;
        [SerializeField] private Button exit;
        [SerializeField] private Canvas dropdown;
        [SerializeField] private Button outside;
        [SerializeField] private PlayerRow[] players;
        [SerializeField] private Button newPlayer;
        [SerializeField] private Button editProfile;
        private readonly TextGenerator nameMeasure = new TextGenerator();

        internal Canvas Dropdown => dropdown;
        internal Button PlayerButton => player;

        internal void ShowSettingsSelected(bool selected, bool joinLobby = false)
        {
            if (settingsLabel != null) settingsLabel.color = joinLobby
                ? new Color32(246, 159, 36, 255)
                : selected ? new Color32(255, 172, 44, 255) : Color.white;
            if (settingsIndicator != null) settingsIndicator.SetActive(selected && !joinLobby);
            if (joinLobbySettingsAccent != null) joinLobbySettingsAccent.SetActive(joinLobby);
        }

        internal void SelectDropdown() => editProfile.Select();

        internal void SetAuthoringMode(bool editing)
        {
            // Switching profiles replaces the table used by the active authoring session.
            foreach (PlayerRow row in players) row.button.interactable = !editing;
            newPlayer.interactable = !editing;
            editProfile.interactable = !editing;
        }

        internal void Bind(Action<Button, Action> bind, Action openPlayer, Action openGuide,
            Action openSettings, Action openExit, Action closeDropdown, Action<int> pick,
            Action add, Action edit)
        {
            bind(player, openPlayer);
            bind(guide, openGuide);
            bind(settings, openSettings);
            bind(exit, openExit);
            bind(outside, closeDropdown);
            for (int i = 0; i < players.Length; i++)
            {
                int index = i;
                bind(players[i].button, () => pick(index));
            }

            bind(newPlayer, add);
            bind(editProfile, edit);
        }

        internal void RenderPlayer(string currentName, Texture avatar)
        {
            SetName(playerName, currentName);
            SetPortrait(portrait, avatar);
        }

        internal void RenderDropdown(IReadOnlyList<FrontEndProfile> cards)
        {
            for (int i = 0; i < players.Length; i++)
            {
                PlayerRow row = players[i];
                row.button.gameObject.SetActive(i < cards.Count);
                if (i >= cards.Count) continue;

                FrontEndProfile card = cards[i];
                SetName(row.playerName, card.Name);
                row.description.text = card.Line;
                row.frame.color = card.Colour;
                row.tick.SetActive(card.Active);
                SetPortrait(row.portrait, card.Avatar);
            }
        }

        private void SetName(Text label, string value)
        {
            string fullName = (value ?? string.Empty).ToUpperInvariant();
            var settings = label.GetGenerationSettings(label.rectTransform.rect.size);
            settings.resizeTextForBestFit = false;
            settings.fontSize = label.resizeTextMinSize;
            settings.horizontalOverflow = HorizontalWrapMode.Overflow;
            float maxWidth = label.rectTransform.rect.width * label.pixelsPerUnit;
            if (maxWidth <= 0f || nameMeasure.GetPreferredWidth(fullName, settings) <= maxWidth)
            {
                label.text = fullName;
                return;
            }

            int[] characters = StringInfo.ParseCombiningCharacters(fullName);
            for (int i = characters.Length - 1; i >= 0; i--)
            {
                string shortened = fullName.Substring(0, characters[i]) + "…";
                if (nameMeasure.GetPreferredWidth(shortened, settings) > maxWidth) continue;
                label.text = shortened;
                return;
            }

            label.text = string.Empty;
        }

        private static void SetPortrait(RawImage image, Texture avatar)
        {
            image.texture = avatar;
            image.color = avatar ? Color.white : new Color(1, 1, 1, 0.06f);
            FrontEndView.CropToFill(image, avatar);
        }

        internal void ValidateReferences()
        {
            if (!player || !playerName || !portrait || !guide || !settings || !exit || !dropdown ||
                !outside || !newPlayer || !editProfile || players == null || players.Length == 0)
                throw new InvalidOperationException($"{name} is missing an authored navbar reference.");

            foreach (PlayerRow row in players)
            {
                if (row == null || !row.button || !row.frame || !row.portrait ||
                    !row.playerName || !row.description || !row.tick)
                    throw new InvalidOperationException($"{name} is missing an authored player row reference.");
            }
        }
    }
}
