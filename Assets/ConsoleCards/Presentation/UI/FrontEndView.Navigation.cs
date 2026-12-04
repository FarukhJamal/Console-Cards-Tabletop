using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    public sealed partial class FrontEndView
    {
        [SerializeField] private FrontEndHomeView authoredHome;
        [SerializeField] private FrontEndNavbarView authoredNavbar;
        [SerializeField] private Button libraryBack;
        [SerializeField] private Button detailsBack;
        [SerializeField] private Button createBack;
        [SerializeField] private Button profileBack;

        private readonly List<(Button Button, UnityAction Listener)> authoredBindings =
            new List<(Button, UnityAction)>();
        private FrontEndPage profileCaller = FrontEndPage.Home;
        private FrontEndPage settingsCaller = FrontEndPage.Home;

        private void BindAuthoredNavigation()
        {
            authoredHome?.Bind(BindAuthored, () => Go(PlayPage), () => Go(FrontEndPage.Create), actions);
            authoredNavbar?.Bind(BindAuthored, OpenProfileChip, OpenPlatformGuide, OpenSettings,
                OpenExitConfirmation, () => ShowSwitch(false), index => PickProfile(index, true),
                NewProfileFromSwitch, OpenProfileFromSwitch);
            BindAuthored(libraryBack, Back);
            BindAuthored(detailsBack, Back);
            BindAuthored(createBack, Back);
            BindAuthored(profileBack, Back);
        }

        private void BindAuthored(Button button, Action action)
        {
            if (button == null || action == null) return;
            UnityAction listener = () => action();
            button.onClick.AddListener(listener);
            authoredBindings.Add((button, listener));
        }

        private void ClearAuthoredNavigation()
        {
            foreach (var binding in authoredBindings)
            {
                if (binding.Button != null) binding.Button.onClick.RemoveListener(binding.Listener);
            }

            authoredBindings.Clear();
        }

        private void NewProfileFromSwitch()
        {
            ShowSwitch(false);
            embeddedSettings?.RequestBack();
            actions?.NewProfile?.Invoke();
        }

        private void OpenProfileFromSwitch()
        {
            if (SettingsOnTop)
            {
                if (page == FrontEndPage.Profile)
                {
                    ShowSwitch(false);
                    embeddedSettings.RequestBack();
                    return;
                }

                settingsLayer.gameObject.SetActive(false);
                settingsBack.gameObject.SetActive(false);
                authoredNavbar?.ShowSettingsSelected(false);
                SetActive("Pages", true);
            }

            if (page != FrontEndPage.Profile) profileCaller = page;
            ShowSwitch(false);
            Go(FrontEndPage.Profile);
        }
    }
}
