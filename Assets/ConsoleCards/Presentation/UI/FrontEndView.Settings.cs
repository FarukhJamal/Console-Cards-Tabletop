using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    /// <summary>
    /// Owner, 2026-10-29: the main menu's SETTINGS screen (FE_Settings): Light, Colours, Quality and Room sound, each
    /// with &lt; &gt;. They are kept on this computer and used at every table (they are no longer in the table's menu).
    /// </summary>
    public sealed partial class FrontEndView
    {
        private const string SettingsRows = "Pages/Settings/Panel/";
        [SerializeField] private RectTransform settingsLayer;
        [SerializeField] private Button settingsBack;
        private TableSettingsView embeddedSettings;

        private bool SettingsOnTop => embeddedSettings != null && settingsLayer.gameObject.activeSelf;

        internal void MountSettings(TableSettingsView settings)
        {
            if (settingsLayer == null || settingsBack == null || (backdropOnly && !authoringChrome)) return;
            if (!settings.TryUseFrontEndChrome(this, settingsLayer)) return;
            embeddedSettings = settings;
            ShowMountedSettings();
        }

        private void ShowMountedSettings()
        {
            if (embeddedSettings == null) return;
            settingsLayer.gameObject.SetActive(true);
            settingsBack.gameObject.SetActive(true);
            authoredNavbar?.ShowSettingsSelected(true);
            SetActive("Pages", false);
            UpdateOnlineProfileBackdrop();
            RefreshAuthoringLayer();
            settingsBack.Select();
        }

        internal void UnmountSettings(TableSettingsView settings)
        {
            if (embeddedSettings != settings) return;
            embeddedSettings = null;
            settingsLayer.gameObject.SetActive(false);
            settingsBack.gameObject.SetActive(false);
            authoredNavbar?.ShowSettingsSelected(false);
            SetActive("Pages", !backdropOnly);
            UpdateOnlineProfileBackdrop();
            RefreshAuthoringLayer();
        }

        private void BackFromMountedSettings() => embeddedSettings?.RequestBack();

        private void OpenSettings()
        {
            if (SettingsOnTop) return;
            if (embeddedSettings != null)
            {
                ShowMountedSettings();
                return;
            }

            // Board 6 (owner, 2026-10-30): the same Settings page as in a game (GAME, LOOK, CONTROLS, SOUND,
            // PROFILES); BACK comes back here.
            if (actions?.OpenBoardSettings != null && actions.OpenBoardSettings()) return;
            // A front end made before FE_Settings: SETTINGS opens the player profile, as before.
            if (pages[(int)FrontEndPage.Settings] == null) actions?.OpenProfile?.Invoke();
            else
            {
                if (page != FrontEndPage.Settings) settingsCaller = page;
                Go(FrontEndPage.Settings);
            }
        }

        private void BindSettingsButtons()
        {
            BindAuthored(settingsBack, BackFromMountedSettings);
            Arrows(SettingsRows + "Light", step => actions?.CycleLight?.Invoke(step));
            Arrows(SettingsRows + "Colours", step => actions?.CycleColours?.Invoke(step));
            Arrows(SettingsRows + "Quality", step => actions?.CycleQuality?.Invoke(step));
            Arrows(SettingsRows + "RoomSound", step => actions?.CycleRoomSound?.Invoke(step));
            On("Pages/Settings/Back", Back);
        }

        // The settings rows have their arrows straight on the row (Previous, Next), not in a Picker box.
        private void Arrows(string row, System.Action<int> cycle)
        {
            On(row + "/Previous", () => cycle(-1));
            On(row + "/Next", () => cycle(1));
        }

        private void RenderSettings()
        {
            SetActive(SettingsRows + "Light", ConsoleCards.Presentation.Settings.LookSettings.LightChoiceEnabled); // LIGHT-OFF
            SetText(SettingsRows + "Light/Value", model.LightText);
            SetText(SettingsRows + "Colours/Value", model.ColoursText);
            SetText(SettingsRows + "Quality/Value", model.QualityText);
            SetText(SettingsRows + "RoomSound/Value", model.RoomSoundText);
        }
    }
}
