using System.Collections.Generic;
using ConsoleCards.Presentation.UI;
using static ConsoleCards.Presentation.Composition.TabletopComposition;

namespace ConsoleCards.Presentation.Composition
{
    internal sealed partial class PlayerGamesPresenter
    {
        private void FillScrollSections(GameSaveModel model, DeckChoice deck, bool deckOnTable)
        {
            var sections = new GameSaveModel[GameSaveModel.SaveStep];
            for (int step = 0; step < sections.Length; step++)
            {
                sections[step] = new GameSaveModel();
                FillSaveStep(sections[step], deck, deckOnTable, step);
            }

            List<DeckChoice> choices = SaveDeckChoices();
            var names = new List<string>(choices.Count);
            foreach (DeckChoice choice in choices)
                names.Add(choice.Game == null ? "No deck selected" : choice.Name);
            model.ScrollSections = sections;
            model.DeckChoices = names;
            model.SelectedDeck = choices.IndexOf(ChosenSaveDeck(choices));
            model.SelectedDeal = CurrentGameSaveDealChoice();
        }

        private int CurrentGameSaveDealChoice() =>
            saveDeal == null ? 0 : saveDeal.DealsAll ? DealRuleChoices - 1 : saveDeal.CountEach;

        private void SelectGameSaveChoice(int section, int index, GameSaveTyped typed)
        {
            KeepTyped(typed);
            saveStep = section;
            if (section == GameSaveModel.DealStep)
            {
                CycleSaveDeal(index - CurrentGameSaveDealChoice());
            }
            else
            {
                List<DeckChoice> choices = SaveDeckChoices();
                if (index < 0 || index >= choices.Count) return;
                DeckChoice choice = choices[index];
                saveDeckGameId = choice.Game?.StableId ?? string.Empty;
                saveDeckId = choice.Game == null ? string.Empty : choice.Id;
            }
            ShowGameSave(string.Empty);
        }

        private void RunGameSaveSectionAction(int section, bool primary, GameSaveTyped typed)
        {
            saveStep = section;
            if (primary) SaveStepActionA(typed);
            else SaveStepActionB(typed);
        }

        private void OpenItemBoxFromGameSave(GameSaveTyped typed)
        {
            TestOnTable(typed);
            host.runtimeUi?.OpenComponentToolbox();
        }

        private void OpenCardStudioFromGameSave(GameSaveTyped typed)
        {
            KeepTyped(typed);
            saveStep = GameSaveModel.CardsStep;
            OpenEditorFromSave(host.CardEditorPanel.OpenCardEditor);
        }
    }
}
