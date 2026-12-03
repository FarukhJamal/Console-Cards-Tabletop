using System;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Presentation.UI
{
    public sealed class FrontEndHomeView : MonoBehaviour
    {
        [SerializeField] private Button play;
        [SerializeField] private Button create;
        [SerializeField] private Button sandbox;
        [SerializeField] private GameObject sessionCard;
        [SerializeField] private Text sessionCaption;
        [SerializeField] private Text sessionName;
        [SerializeField] private Button resume;
        [SerializeField] private Button playAgain;

        internal void Bind(Action<Button, Action> bind, Action onPlay, Action onCreate, GameSelectActions actions)
        {
            bind(play, onPlay);
            bind(create, onCreate);
            bind(sandbox, actions.Sandbox);
            bind(resume, actions.Close);
            bind(playAgain, actions.PlayAgain);
        }

        internal void Render(GameSelectModel model, GameSelectActions actions)
        {
            bool canResume = model.ContinueInProgress && actions.Close != null;
            bool canRestart = actions.PlayAgain != null;
            bool show = model.ContinueShown && (canResume || canRestart);
            sessionCard.SetActive(show);
            if (!show) return;

            sessionCaption.text = model.ContinueInProgress ? "TABLE IN PROGRESS" : "PLAYED LAST";
            sessionName.text = model.ContinueName;
            resume.gameObject.SetActive(canResume);
            playAgain.gameObject.SetActive(canRestart);
        }

        internal void ValidateReferences()
        {
            if (!play || !create || !sandbox || !sessionCard || !sessionCaption || !sessionName || !resume || !playAgain)
                throw new InvalidOperationException($"{name} is missing an authored Home reference.");
        }
    }
}
