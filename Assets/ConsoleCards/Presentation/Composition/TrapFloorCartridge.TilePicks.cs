using System;
using System.Collections.Generic;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.Results;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Events;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Definitions;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.GameTemplates.Definitions;
using ConsoleCards.Games.TrapFloor;
using ConsoleCards.Presentation.Interaction;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.Views;
using static ConsoleCards.Presentation.Composition.TabletopComposition;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// Rules v1.151126, step 5 (owner, 2026-11-17): the Abilities that act on a tile the player picks. Arm and Disarm
    /// (any tile on the floor; the Engineer: 1 or 2 next to each other) and Safe Search (a face-down tile next to the
    /// pawn; the Clairvoyant looks at up to 3 and keeps 1 face up). The tiles that can be picked light up; the player
    /// right-clicks one and chooses it in the tile's menu. Arm and Disarm then lights the triggered Traps next to the
    /// picked tile and the player clicks the one to rearm (owner, 2026-12-20); the Clairvoyant's choice of the tile to
    /// keep is asked in a popup. The use goes to the table as one command with the picked tiles; every
    /// table works out the result for itself and turns the same tiles. Event-time only.
    /// </summary>
    internal sealed partial class TrapFloorCartridge
    {
        private sealed class TilePick
        {
            public ConsoleCardInserted Insertion;
            public CardDefinition Definition;
            public TrapFloorAbilityEffect Effect;
            public PlayerId Player;
            public int Round;
            public TrapFloorAvatarSpecial Special;
            public int MaxPicks;
            public readonly List<TabletopObjectId> Picks = new List<TabletopObjectId>(3);
            // Arm and Disarm (owner, 2026-12-20): after the tiles, the triggered Traps the player clicks to rearm.
            public bool Rearming;
            public int MaxRearm;
            // Owner, 2026-12-20: a popup is open (the Engineer: a 2nd tile?; the Clairvoyant: what the 3 picks do); while it
            // is open no tile is lit or clickable (the Engineer's lit tiles looked like the rearm step).
            public bool Asking;
            public readonly List<TabletopObjectId> Rearms = new List<TabletopObjectId>(2);
        }

        private TilePick tilePick;
        private readonly List<TabletopObjectId> tilePickCandidates = new List<TabletopObjectId>(48);

        /// <summary>
        /// The tiles the pick in progress may choose; null when no pick is in progress. Owner, 2026-12-19: they are shown
        /// with the board's target markers at every level (the tint below sits on face plates the card model hides).
        /// </summary>
        internal IReadOnlyList<TabletopObjectId> CurrentTilePickTargets =>
            tilePick != null && IsTilePickCurrent() ? tilePickCandidates : null;

        // Owner, 2026-12-19: what a pick asks for, and what it did, is shown (in the Log only, a pick looked like nothing
        // happened). It goes to the Log as before and to the message stack.
        private void ShowPickLine(string line)
        {
            host.FeedbackLine(line, FeedbackSeverity.Info);
            host.runtimeUi?.ShowFeedbackMessage(line, FeedbackSeverity.Info);
            // Owner, 2026-12-20 ("all the notifications are on the left side, not in front of the face"): each step and
            // result of a pick is also shown in the middle of the screen, as a turn or an elimination is ("TITLE — what to
            // do" or "who used it: what happened"). Event-time only.
            if (host.runtimeUi == null || string.IsNullOrEmpty(line)) return;
            int split = line.IndexOf(" — ", StringComparison.Ordinal);
            int skip = 3;
            if (split <= 0)
            {
                split = line.IndexOf(": ", StringComparison.Ordinal);
                skip = 2;
            }

            string title = split > 0 ? line.Substring(0, split) : line;
            string body = split > 0 ? line.Substring(split + skip) : string.Empty;
            host.runtimeUi.ShowFeedbackBanner(new FeedbackBannerModel(FeedbackEventKind.General, title.ToUpperInvariant(), body, PickBannerColour));
        }

        private static readonly UnityEngine.Color PickBannerColour = new UnityEngine.Color(0.25f, 0.85f, 0.9f, 1f);

        private static bool NeedsTilePick(TrapFloorAbilityEffect effect) =>
            effect == TrapFloorAbilityEffect.Disarm || effect == TrapFloorAbilityEffect.SafeSearch;

        private static string AbilityName(TrapFloorAbilityEffect effect)
        {
            switch (effect)
            {
                case TrapFloorAbilityEffect.Disarm: return "Arm and Disarm";
                case TrapFloorAbilityEffect.SafeSearch: return "Safe Search";
                case TrapFloorAbilityEffect.Rush: return "Run";
                default: return effect.ToString();
            }
        }

        // A pick still belongs to this turn (Undo, an ended turn or a new floor cancel it).
        private bool IsTilePickCurrent() =>
            tilePick != null
            && host.trapFloorTurnState != null
            && host.trapFloorTurnState.Phase == TrapFloorTurnPhase.PlayerTurn
            && host.trapFloorTurnState.ActivePlayerId == tilePick.Player
            && host.trapFloorTurnState.CurrentRound == tilePick.Round
            && host.matchState != null
            && host.matchState.Cards.TryGetValue(tilePick.Insertion.CardInstanceId, out CardInstanceState card)
            && card.BaseState.ContainerId == tilePick.Insertion.SlotContainerId;

        private void BeginTilePick(ConsoleCardInserted insertion, CardDefinition definition, TrapFloorAbilityEffect effect)
        {
            PlayerId player = insertion.ConsoleOwnerPlayerId.IsEmpty ? insertion.ActorPlayerId : insertion.ConsoleOwnerPlayerId;
            TrapFloorAvatarSpecial special = TrapFloorAbilityRules.SpecialOf(host.matchState, host.trapFloorTemplate, player);
            tilePick = new TilePick
            {
                Insertion = insertion,
                Definition = definition,
                Effect = effect,
                Player = player,
                Round = host.trapFloorTurnState.CurrentRound,
                Special = special,
                MaxPicks = effect == TrapFloorAbilityEffect.SafeSearch
                    ? (special == TrapFloorAvatarSpecial.Clairvoyant ? 3 : 1)
                    : (special == TrapFloorAvatarSpecial.Engineer ? 2 : 1),
            };

            CollectTilePickCandidates(tilePickCandidates);
            if (tilePickCandidates.Count == 0)
            {
                tilePick = null;
                ShowPickLine(effect == TrapFloorAbilityEffect.SafeSearch
                    ? "Safe Search: no face-down tile next to your pawn. Nothing was used."
                    : "Arm and Disarm: no floor tile to pick. Nothing was used.");
                return;
            }

            host.ContextMenus.CloseContextMenu();
            host.CardInspectPanel.CloseCardInspect();
            // The Clairvoyant looks at every tile next to them when there are 3 or fewer: no pick is needed.
            if (special == TrapFloorAvatarSpecial.Clairvoyant && tilePickCandidates.Count <= 3)
            {
                tilePick.Picks.AddRange(tilePickCandidates);
                FinishTilePick();
                return;
            }

            // More than 3 tiles next to the Clairvoyant: say first what the 3 clicks do (owner, 2026-12-20: ask first).
            if (special == TrapFloorAvatarSpecial.Clairvoyant && effect == TrapFloorAbilityEffect.SafeSearch)
            {
                AskClairvoyantStart(tilePick, tilePickCandidates.Count);
                return;
            }

            ShowTilePickTargets();
            ShowPickLine(TilePickInstruction()); // an instruction: always shown
        }

        // The Clairvoyant with 4 tiles next to them: what the picks do, before any tile is lit. The popup shows the Safe
        // Search card (the tiles are face down).
        private void AskClairvoyantStart(TilePick pick, int tileCount)
        {
            pick.Asking = true;
            CollectTilePickCandidates(tilePickCandidates); // empty while asking: nothing lit
            host.abilityTargetPresenter?.Show(tilePickCandidates);
            if (host.runtimeUi == null)
            {
                pick.Asking = false;
                ShowTilePickTargets();
                ShowPickLine(TilePickInstruction());
                return;
            }

            TabletopObjectId cardId = pick.Insertion.CardInstanceId;
            List<FocusedCardOptionModel> options = new List<FocusedCardOptionModel>(1)
            {
                new FocusedCardOptionModel(cardId, pick.Definition.DisplayName, "Clairvoyant", host.FrontArt(pick.Definition), true, true),
            };
            ShowSelectionFor(pick.Player, new FocusedCardSelectionModel(
                "CLAIRVOYANT — SAFE SEARCH",
                $"{tileCount} face-down tiles are next to you: click 3 of them (they light up). Then only you see what they are, "
                    + "and you keep 1 face up (a Trap kept face up is disarmed). The other 2 stay face down.",
                "Nothing is turned over until you choose the one to keep.",
                "Pick 3 tiles",
                options,
                1,
                selected => true,
                selected =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    if (tilePick != pick) return;
                    pick.Asking = false;
                    ShowTilePickTargets();
                    ShowPickLine(TilePickInstruction());
                },
                () =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    if (tilePick != pick) return;
                    tilePick = null;
                    RefreshMovementAssistancePresentation();
                    ShowPickLine($"{pick.Definition.DisplayName} stays in your Console; nothing was used.");
                },
                "Not now"));
        }

        private string TilePickInstruction()
        {
            // Owner, 2026-12-19: a click on a lit tile picks it (the tile's right-click menu still offers it too).
            if (tilePick.Effect == TrapFloorAbilityEffect.SafeSearch)
            {
                return tilePick.Special == TrapFloorAvatarSpecial.Clairvoyant
                    ? $"SAFE SEARCH (Clairvoyant) — {tilePick.Picks.Count} of 3 picked: click {3 - tilePick.Picks.Count} more lit "
                        + $"tile{(tilePick.Picks.Count == 2 ? string.Empty : "s")}. Then only you see them, and you keep 1 face up."
                    : "SAFE SEARCH — click a lit tile next to you to search it. A Trap there does not affect you.";
            }

            if (tilePick.Rearming)
                return tilePick.MaxRearm > 1
                    ? $"ARM AND DISARM, STEP 2: REARM — click a lit triggered Trap next to your tiles to rearm it ({tilePick.Rearms.Count} of "
                        + $"{tilePick.MaxRearm}). It turns back face down. Only a Trap you disarmed lets you rearm one; a tile that "
                        + "is not a Trap does nothing."
                    : "ARM AND DISARM, STEP 2: REARM — click the lit triggered Trap next to your tile to rearm it (it turns back face down). "
                        + "If your tile is not a Trap, nothing happens and the turn is used.";
            if (tilePick.Picks.Count == 1)
                return "ARM AND DISARM, STEP 1: DISARM (Engineer) — click a lit face-down tile next to the first to disarm it too "
                    + "(or click the first tile again to disarm just that one). Rearming comes after.";
            return tilePick.Special == TrapFloorAvatarSpecial.Engineer
                ? "ARM AND DISARM, STEP 1: DISARM (Engineer) — click a lit face-down tile to disarm it. You are then asked whether to disarm "
                    + "a 2nd one next to it."
                : "ARM AND DISARM, STEP 1: DISARM — click a lit face-down tile to disarm it. Then you rearm a triggered Trap next to it.";
        }

        private void CollectTilePickCandidates(List<TabletopObjectId> into)
        {
            into.Clear();
            if (tilePick == null || host.trapFloorTemplate == null || host.matchState == null) return;
            if (tilePick.Asking) return; // a question is open
            TrapFloorTemplateDefinition template = host.trapFloorTemplate;
            if (tilePick.Rearming)
            {
                CollectRearmCandidates(into);
                return;
            }

            if (tilePick.Effect == TrapFloorAbilityEffect.SafeSearch)
            {
                if (!TryGetTrapFloorPlayerSetup(tilePick.Player, out TrapFloorPlayerSetupDefinition setup)
                    || !TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate origin))
                {
                    return;
                }

                TrapFloorAbilityRules.SafeSearchCandidates(host.matchState, template, host.trapFloorCollapseState, origin, into);
                for (int i = into.Count - 1; i >= 0; i--)
                {
                    if (tilePick.Picks.Contains(into[i])) into.RemoveAt(i);
                }

                return;
            }

            for (int y = TrapFloorCoordinate.MinimumAxisValue; y <= template.GridRows; y++)
            {
                for (int x = TrapFloorCoordinate.MinimumAxisValue; x <= template.GridColumns; x++)
                {
                    // Owner, 2026-12-20: only a face-down tile is disarmed (a face-up triggered Trap is for rearming).
                    if (!TrapFloorAbilityRules.IsStandable(host.matchState, template, host.trapFloorCollapseState, x, y)
                        || !template.TryGetFloorCardId(new TrapFloorCoordinate(x, y), out TabletopObjectId id)
                        || tilePick.Picks.Contains(id)
                        || (template.TryGetFloorCardState(host.matchState, id, out TrapFloorFloorCardState face) && face.IsRevealed))
                    {
                        continue;
                    }

                    if (tilePick.Picks.Count == 1
                        && (!template.TryGetFloorCoordinate(tilePick.Picks[0], out TrapFloorCoordinate first)
                            || TrapFloorAbilityRules.Distance(first, new TrapFloorCoordinate(x, y)) != 1))
                    {
                        continue; // the Engineer's 2nd tile is next to the first
                    }

                    into.Add(id);
                }
            }
        }

        private void ShowTilePickTargets()
        {
            if (host.abilityTargetPresenter == null || tilePick == null) return;
            CollectTilePickCandidates(tilePickCandidates);
            host.abilityTargetPresenter.Show(tilePickCandidates);
        }

        // RefreshMovementAssistancePresentation: a pick in progress keeps its tiles lit (false: no pick, or it ended).
        private bool RefreshTilePickPresentation()
        {
            if (tilePick == null) return false;
            if (!IsTilePickCurrent())
            {
                tilePick = null;
                return false;
            }

            ShowTilePickTargets();
            return true;
        }

        // Owner, 2026-12-19 ("it highlighted the two tiles, but I was unable to click it and reveal it"): a plain left click
        // on a lit tile picks it, as the tile menu's entry does; the Engineer's click on the first tile again keeps just
        // that one. A drag, or a click over the UI, does nothing here. Each frame: a few checks, no allocation.
        private bool tilePickPressed;
        private UnityEngine.Vector2 tilePickPressAt;

        internal void TickTilePickClick()
        {
            if (tilePick == null)
            {
                tilePickPressed = false;
                return;
            }

            UnityEngine.InputSystem.Mouse mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null || host.hitResolver == null) return;
            UnityEngine.EventSystems.EventSystem events = UnityEngine.EventSystems.EventSystem.current;
            bool overUi = events != null && events.IsPointerOverGameObject();
            if (mouse.leftButton.wasPressedThisFrame)
            {
                tilePickPressed = !overUi;
                tilePickPressAt = mouse.position.ReadValue();
                return;
            }

            if (!mouse.leftButton.wasReleasedThisFrame || !tilePickPressed) return;
            tilePickPressed = false;
            if (tilePick.Asking) return; // a question is open
            UnityEngine.Vector2 at = mouse.position.ReadValue();
            if (overUi || (at - tilePickPressAt).sqrMagnitude > 64f) return; // released over the UI, or a drag
            if (!IsTilePickCurrent()
                || !host.hitResolver.TryResolve(at, out TabletopObjectView resolved)
                || !(resolved is CardView card)
                || !card.IsBound)
            {
                return;
            }

            if (tilePick.Effect == TrapFloorAbilityEffect.Disarm && !tilePick.Rearming
                && tilePick.Picks.Count == 1 && tilePick.Picks[0] == card.ObjectId)
            {
                host.ContextMenus.CloseContextMenu();
                FinishTilePick(); // the Engineer keeps just the first tile
                return;
            }

            CollectTilePickCandidates(tilePickCandidates);
            if (tilePickCandidates.Contains(card.ObjectId)) PickTile(card.ObjectId);
        }

        // The floor tile's menu while a pick is in progress.
        private void AddTilePickActions(TabletopObjectId tileId, List<PopupActionOption> actions)
        {
            if (tilePick == null) return;
            if (!IsTilePickCurrent())
            {
                tilePick = null;
                return;
            }

            CollectTilePickCandidates(tilePickCandidates);
            string verb = tilePick.Effect == TrapFloorAbilityEffect.SafeSearch
                ? "Search this tile"
                : tilePick.Rearming ? "Rearm this Trap" : "Disarm this tile";
            if (tilePickCandidates.Contains(tileId))
                actions.Insert(0, new PopupActionOption(verb, true, () => PickTile(tileId)));
            if (tilePick.Effect == TrapFloorAbilityEffect.Disarm && !tilePick.Rearming && !tilePick.Asking
                && tilePick.Picks.Count == 1 && tilePick.Picks[0] == tileId)
                actions.Insert(0, new PopupActionOption("Disarm just this tile", true, () =>
                {
                    host.ContextMenus.CloseContextMenu();
                    FinishTilePick();
                }));
            actions.Add(new PopupActionOption($"Cancel {AbilityName(tilePick.Effect)}", true, CancelTilePick));
        }

        private void CancelTilePick()
        {
            host.ContextMenus.CloseContextMenu();
            if (tilePick == null) return;
            string name = tilePick.Definition.DisplayName;
            tilePick = null;
            RefreshMovementAssistancePresentation();
            ShowPickLine($"{name} stays in your Console; nothing was used.");
        }

        private void PickTile(TabletopObjectId tileId)
        {
            host.ContextMenus.CloseContextMenu();
            if (!IsTilePickCurrent())
            {
                tilePick = null;
                RefreshMovementAssistancePresentation();
                return;
            }

            if (tilePick.Rearming)
            {
                tilePick.Rearms.Add(tileId);
                CollectTilePickCandidates(tilePickCandidates);
                if (tilePick.Rearms.Count >= tilePick.MaxRearm || tilePickCandidates.Count == 0)
                {
                    FinishTilePick();
                    return;
                }

                ShowTilePickTargets();
                ShowPickLine(TilePickInstruction());
                return;
            }

            tilePick.Picks.Add(tileId);
            CollectTilePickCandidates(tilePickCandidates);
            if (tilePick.Picks.Count >= tilePick.MaxPicks || tilePickCandidates.Count == 0)
            {
                FinishTilePick();
                return;
            }

            if (tilePick.Effect == TrapFloorAbilityEffect.Disarm)
            {
                AskEngineerSecondTile(tilePick);
                return;
            }

            ShowTilePickTargets();
            ShowPickLine(TilePickInstruction());
        }

        // The Engineer (owner, 2026-12-20: the lit tiles after the first click were taken for the rearm step): ask first.
        // The popup shows the Arm and Disarm card, never the picked tile (it is still face down).
        private void AskEngineerSecondTile(TilePick pick)
        {
            pick.Asking = true;
            CollectTilePickCandidates(tilePickCandidates); // empty while asking: nothing lit
            host.abilityTargetPresenter?.Show(tilePickCandidates);
            if (host.runtimeUi == null)
            {
                pick.Asking = false;
                FinishTilePick();
                return;
            }

            TabletopObjectId cardId = pick.Insertion.CardInstanceId;
            List<FocusedCardOptionModel> options = new List<FocusedCardOptionModel>(1)
            {
                new FocusedCardOptionModel(cardId, pick.Definition.DisplayName, "Engineer", host.FrontArt(pick.Definition), true, true),
            };
            ShowSelectionFor(pick.Player, new FocusedCardSelectionModel(
                "ENGINEER — DISARM A 2ND TILE?",
                "You may disarm one more face-down tile next to the one you picked. After that you rearm triggered Traps next "
                    + "to them (one for each Trap disarmed).",
                "The lit tiles are for the 2nd DISARM, not for rearming.",
                "Pick a 2nd tile",
                options,
                1,
                selected => true,
                selected =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    if (tilePick != pick) return;
                    pick.Asking = false;
                    ShowTilePickTargets();
                    ShowPickLine(TilePickInstruction());
                },
                () =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    if (tilePick != pick) return;
                    pick.Asking = false;
                    FinishTilePick(); // just the first tile: on to the rearm step
                },
                "No, just this one"));
        }

        // Every pick is made: ask what is still to choose, then use the Ability.
        private void FinishTilePick()
        {
            TilePick pick = tilePick;
            if (pick == null) return;
            if (pick.Effect == TrapFloorAbilityEffect.SafeSearch)
            {
                if (pick.Special == TrapFloorAvatarSpecial.Clairvoyant && pick.Picks.Count > 1)
                {
                    ShowClairvoyantKeep(pick);
                    return;
                }

                SubmitTilePick(pick, pick.Picks.ToArray(), null);
                return;
            }

            // Owner, 2026-12-20 (the automatic rearm confused players): the player rearms by hand. The triggered Traps next
            // to the picked tile light up and the player clicks the one to turn back face down; it happens only if the
            // picked tile is a Trap (the table checks). None next to it: a line says so and the Ability is used at once.
            if (!pick.Rearming)
            {
                pick.Rearming = true;
                pick.MaxRearm = TrapFloorAbilityRules.RearmCount(pick.Picks.Count, pick.Special == TrapFloorAvatarSpecial.Engineer);
                CollectTilePickCandidates(tilePickCandidates);
                if (tilePickCandidates.Count == 0)
                {
                    ShowPickLine(pick.Picks.Count == 1
                        ? "ARM AND DISARM — no triggered (face-up) Trap is next to that tile, so there is nothing to rearm."
                        : "ARM AND DISARM — no triggered (face-up) Trap is next to those tiles, so there is nothing to rearm.");
                    SubmitTilePick(pick, pick.Picks.ToArray(), null);
                    return;
                }

                ShowTilePickTargets();
                ShowPickLine(TilePickInstruction());
                return;
            }

            SubmitTilePick(pick, pick.Picks.ToArray(), pick.Rearms.ToArray());
        }

        // The triggered Traps the pick may rearm: next to a picked tile (owner, 2026-12-20), not yet clicked.
        private readonly List<TrapFloorCoordinate> rearmPawnTiles = new List<TrapFloorCoordinate>(4);

        private void CollectRearmCandidates(List<TabletopObjectId> into)
        {
            rearmPawnTiles.Clear();
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                if (TryReadPawnTile(host.trapFloorTemplate.Players[i].PawnId, out TrapFloorCoordinate tile)) rearmPawnTiles.Add(tile);
            }

            TrapFloorAbilityRules.RearmCandidatesNextTo(
                host.matchState, host.trapFloorTemplate, host.trapFloorCollapseState, host.trapFloorAbilityResolutionState,
                tilePick.Picks, tilePick.Picks, rearmPawnTiles, into);
            for (int i = into.Count - 1; i >= 0; i--)
            {
                if (tilePick.Rearms.Contains(into[i])) into.RemoveAt(i);
            }
        }

        // The Clairvoyant sees the tiles they searched (only on their own screen) and keeps 1 face up; the others are
        // never turned over on the table.
        private void ShowClairvoyantKeep(TilePick pick)
        {
            List<FocusedCardOptionModel> options = new List<FocusedCardOptionModel>(pick.Picks.Count);
            for (int i = 0; i < pick.Picks.Count; i++)
            {
                if (!host.trapFloorTemplate.TryGetFloorCardState(host.matchState, pick.Picks[i], out TrapFloorFloorCardState floor)) continue;
                options.Add(new FocusedCardOptionModel(
                    pick.Picks[i],
                    floor.Content.DisplayName,
                    $"Floor {floor.Coordinate}",
                    FloorArt(pick.Picks[i]),
                    true));
            }

            ShowSelectionFor(pick.Player, new FocusedCardSelectionModel(
                "SAFE SEARCH — KEEP 1 FACE UP",
                "You see these tiles. Pick the one that stays face up; a Trap there is disarmed. The others stay face down.",
                "Only you see this.",
                "Keep",
                options,
                1,
                selected => selected.Count == 1,
                selected =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    SubmitTilePick(pick, new[] { selected[0] }, null);
                },
                () =>
                {
                    host.runtimeUi?.CloseFocusedCardSelection();
                    if (tilePick == pick) tilePick = null;
                    RefreshMovementAssistancePresentation();
                    ShowPickLine($"{pick.Definition.DisplayName} stays in your Console; nothing was used.");
                },
                "Cancel"));
        }

        private UnityEngine.Texture2D FloorArt(TabletopObjectId floorCardId) =>
            host.matchState.Cards.TryGetValue(floorCardId, out CardInstanceState card)
            && host.TryGetAuthoredCardDefinition(card.BaseState.DefinitionId, out CardDefinition definition)
                ? host.FrontArt(definition)
                : null;

        private void SubmitTilePick(TilePick pick, TabletopObjectId[] tiles, TabletopObjectId[] rearmChoices)
        {
            if (tilePick == pick) tilePick = null;
            if (!IsCurrentFor(pick))
            {
                RefreshMovementAssistancePresentation();
                ShowPickLine($"{pick.Definition.DisplayName} could not be used: the turn has changed.");
                return;
            }

            ActivateAbility(pick.Insertion, pick.Definition, pick.Effect, tiles, rearmChoices);
            RefreshMovementAssistancePresentation();
        }

        private bool IsCurrentFor(TilePick pick)
        {
            TilePick kept = tilePick;
            tilePick = pick;
            bool current = IsTilePickCurrent();
            tilePick = kept;
            return current;
        }

        /// <summary>
        /// Step 5: the tiles a use turned over are turned on the screen (every computer: the result is worked out on each
        /// table). A rearmed tile turns back face down.
        /// </summary>
        internal void ShowAbilityTileChanges(TrapFloorAbilityTileChanges tiles)
        {
            if (tiles == null || host.Registry == null) return;
            bool any = false;
            for (int i = 0; i < tiles.Revealed.Count; i++)
            {
                if (!host.Registry.TryGetCardView(tiles.Revealed[i], out CardView view)) continue;
                RevealFloorCardView(view);
                any = true;
            }

            for (int i = 0; i < tiles.Rearmed.Count; i++)
            {
                if (!host.Registry.TryGetCardView(tiles.Rearmed[i], out CardView view)) continue;
                view.ApplyAcceptedState();
                host.BeginCardFlipTurn(view);
                any = true;
            }

            if (any) host.RefreshCardContentVisibility();
        }

        /// <summary>Step 5: the text that says what a use of a tile Ability did.</summary>
        private string TileChangesText(PlayerId actor, TrapFloorAbilityEffect effect, TrapFloorAbilityTileChanges tiles)
        {
            string who = FormatPlayerShortName(actor);
            if (tiles == null) return $"{who} used {AbilityName(effect)}.";
            if (effect == TrapFloorAbilityEffect.SafeSearch)
            {
                string found = tiles.Revealed.Count == 1 && host.trapFloorTemplate.TryGetFloorCardState(
                        host.matchState, tiles.Revealed[0], out TrapFloorFloorCardState floor)
                    ? floor.Content.DisplayName
                    : "a tile";
                return tiles.Disarmed.Count > 0
                    ? $"{who} used Safe Search: {found} is face up and disarmed."
                    : $"{who} used Safe Search: {found} is face up. A Trap there does not affect them; a Key or Ability there "
                        + "can be claimed on a later turn.";
            }

            if (tiles.Disarmed.Count == 0)
                return $"{who} used Arm and Disarm: not a Trap, no effect. The turn is used.";
            string text = $"{who} used Arm and Disarm: {tiles.Disarmed.Count} Trap{(tiles.Disarmed.Count == 1 ? string.Empty : "s")} disarmed";
            if (tiles.NotTrap.Count > 0) text += $" ({tiles.NotTrap.Count} picked tile was not a Trap)";
            text += tiles.Rearmed.Count == 0
                ? "; no triggered Trap was rearmed."
                : $"; {tiles.Rearmed.Count} triggered Trap{(tiles.Rearmed.Count == 1 ? " was" : "s were")} rearmed (face down).";
            return text;
        }
    

        // ---------- Can it work now? (step 5) ----------

        // Jump and Safe Search: is there a tile for them now (the turn rules were checked by the caller)?
        private bool CanUseFloorActionNow(TrapFloorAbilityEffect effect, PlayerId player, out string what)
        {
            if (!TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate origin))
            {
                what = $"{AbilityName(effect)} is used from a floor tile: put your pawn on the floor first.";
                return false;
            }

            TrapFloorAvatarSpecial special = TrapFloorAbilityRules.SpecialOf(host.matchState, host.trapFloorTemplate, player);
            List<TabletopObjectId> tiles = new List<TabletopObjectId>(8);
            if (effect == TrapFloorAbilityEffect.Jump)
            {
                TrapFloorAbilityRules.JumpTargets(
                    host.matchState, host.trapFloorTemplate, host.trapFloorCollapseState, origin,
                    special == TrapFloorAvatarSpecial.Athlete, tiles);
                what = tiles.Count == 0
                    ? (special == TrapFloorAvatarSpecial.Athlete
                        ? "Jump needs 1 or 2 missing tiles in a row next to you, with a tile to land on behind them."
                        : "Jump needs a missing tile next to you, with a tile to land on behind it.")
                    : "Jump over the hole to a lit tile, instead of your normal move.";
                return tiles.Count > 0;
            }

            TrapFloorAbilityRules.SafeSearchCandidates(host.matchState, host.trapFloorTemplate, host.trapFloorCollapseState, origin, tiles);
            what = tiles.Count == 0
                ? "Safe Search needs a face-down tile next to you (no diagonals)."
                : special == TrapFloorAvatarSpecial.Clairvoyant
                ? "Look at up to 3 face-down tiles next to you and keep 1 face up (a Trap there is disarmed). "
                    + "A Key or Ability there can be claimed on a later turn."
                : "Flip 1 face-down tile next to you. A Trap there does not affect you; a Key or Ability there can be "
                    + "claimed on a later turn.";
            return tiles.Count > 0;
        }

        // Lasso (Team Play): a teammate who played no Action Ability this round (owner, 2026-11-17), while the turn
        // player's Trap waits. (It also saves a teammate whose tile collapses: by itself, TrySaveByLasso.)
        private bool CanUseLassoNow(TabletopObjectId cardId, PlayerId player, out string what)
        {
            TrapFloorTurnState turn = host.trapFloorTurnState;
            TrapFloorAbilityResolutionState state = host.trapFloorAbilityResolutionState;
            if (turn == null || state == null || turn.IsCurrentFloorFailed || turn.Phase != TrapFloorTurnPhase.PlayerTurn)
            {
                what = "Lasso is used during a teammate's turn.";
                return false;
            }

            PlayerId active = turn.ActivePlayerId;
            if (player == active)
            {
                what = "Lasso is used on a teammate: when they trigger a Trap on their turn, pull them to your tile. "
                    + "It also saves them by itself when their tile collapses.";
                return false;
            }

            if (!TrapFloorAbilityRules.AreTeammates(host.matchState, host.trapFloorTemplate, player, active))
            {
                what = $"Lasso is used only on a teammate; {FormatPlayerShortName(active)} is on the other team.";
                return false;
            }

            if (turn.GetPlayerState(player) == TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound)
            {
                what = "You are out for this floor.";
                return false;
            }

            if (UsedActionThisTurn(player, cardId))
            {
                what = "Lasso works only if you have played no Action Ability this round.";
                return false;
            }

            if (!TryGetWaitingTrap(active, false, out TrapFloorTrapResolutionRecord trap))
            {
                what = $"Lasso works when {FormatPlayerShortName(active)} triggers a Trap. Keep it until then.";
                return false;
            }

            if (!TryGetTrapFloorPlayerSetup(player, out TrapFloorPlayerSetupDefinition setup)
                || !TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate tile)
                || !TrapFloorAbilityRules.IsStandable(host.matchState, host.trapFloorTemplate, host.trapFloorCollapseState, tile.X, tile.Y))
            {
                what = "Your pawn must stand on a floor tile to pull a teammate to it.";
                return false;
            }

            what = $"Pull {FormatPlayerShortName(active)} to your tile {tile}: {trap.Content.DisplayName} does not apply to them.";
            return true;
        }

        // ---------- Lasso (Team Play) ----------

        // The Lasso cards the players on this computer (not the turn player) could use now on the turn player's Trap.
        // includeOtherComputers (2026-12-20): also a teammate on another computer, from a Lasso lying face up beside
        // their Console only (their hand is secret here).
        private void CollectUsableLassos(
            List<PlayerId> users, List<TabletopObjectId> cards, List<CardDefinition> definitions, bool includeOtherComputers = false)
        {
            if (host.trapFloorTemplate == null || host.trapFloorTurnState == null || host.matchState == null) return;
            PlayerId active = host.trapFloorTurnState.ActivePlayerId;
            List<TabletopObjectId> held = new List<TabletopObjectId>(4);
            List<CardDefinition> heldDefinitions = new List<CardDefinition>(4);
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                if (!host.matchState.Seats.TryGetValue(host.trapFloorTemplate.Players[i].SeatId, out var seat)) continue;
                PlayerId player = seat.OccupantPlayerId;
                bool local = host.IsPlayerOnThisComputer(player);
                if (player.IsEmpty || player == active || (!local && !includeOtherComputers)) continue;
                held.Clear();
                heldDefinitions.Clear();
                if (local) CollectHeldAbilities(player, false, held, heldDefinitions);
                // A bought Lasso lies beside the player's Console, out of any pile.
                foreach (KeyValuePair<TabletopObjectId, CardInstanceState> pair in host.matchState.Cards)
                {
                    if (held.Contains(pair.Key) // LOOSE-REACTION: CollectHeldAbilities already lists a loose one
                        || !TrapFloorAbilityRules.IsLooseAbilityOf(host.matchState, host.trapFloorTemplate, player, pair.Key, pair.Value)
                        || !host.TryGetAuthoredCardDefinition(pair.Value.BaseState.DefinitionId, out CardDefinition loose))
                    {
                        continue;
                    }

                    held.Add(pair.Key);
                    heldDefinitions.Add(loose);
                }
                for (int c = 0; c < held.Count; c++)
                {
                    if (TrapFloorAbilityResolutionService.ResolveEffect(heldDefinitions[c].EffectMetadata) != TrapFloorAbilityEffect.Lasso
                        || !CanUseAbilityNow(TrapFloorAbilityEffect.Lasso, held[c], player, out _))
                    {
                        continue;
                    }

                    users.Add(player);
                    cards.Add(held[c]);
                    definitions.Add(heldDefinitions[c]);
                }
            }
        }

        // The Trap tile's menu: a teammate on this computer may Lasso the turn player off it.
        private void AddLassoActions(TabletopObjectId tileId, List<PopupActionOption> actions)
        {
            if (host.trapFloorAbilityResolutionState == null
                || host.trapFloorTurnState == null
                || !host.trapFloorAbilityResolutionState.TryGetTrap(tileId, out TrapFloorTrapResolutionRecord trap)
                || !trap.IsPending
                || trap.AffectedPlayerId != host.trapFloorTurnState.ActivePlayerId)
            {
                return;
            }

            List<PlayerId> users = new List<PlayerId>(2);
            List<TabletopObjectId> cards = new List<TabletopObjectId>(2);
            List<CardDefinition> definitions = new List<CardDefinition>(2);
            CollectUsableLassos(users, cards, definitions);
            for (int i = 0; i < cards.Count; i++)
            {
                TabletopObjectId card = cards[i];
                CardDefinition definition = definitions[i];
                actions.Insert(0, new PopupActionOption($"Lasso ({FormatPlayerShortName(users[i])})", true, () =>
                {
                    host.ContextMenus.CloseContextMenu();
                    BeginAbilityUse(card, definition);
                    // Owner's test, 2026-12-23: the Trap's own popup (Apply) stayed up after the Lasso stopped it.
                    if (!IsTrapFloorTrapPending(tileId)) CloseFocusedSearchReveal();
                }));
            }
        }

        // A Trap of the turn player waits: say so to a teammate on this computer who could Lasso them.
        internal void HintLasso(TabletopObjectId trapTileId)
        {
            if (host.Replicated.Replaying)
            {
                QueueLassoHint(trapTileId); // its offer is a command: sent after the replay (TickFallAsks)
                return;
            }

            List<PlayerId> users = new List<PlayerId>(2);
            List<TabletopObjectId> cards = new List<TabletopObjectId>(2);
            List<CardDefinition> definitions = new List<CardDefinition>(2);
            CollectUsableLassos(users, cards, definitions);
            if (users.Count == 0
                || host.trapFloorAbilityResolutionState == null
                || !host.trapFloorAbilityResolutionState.TryGetTrap(trapTileId, out TrapFloorTrapResolutionRecord trap)
                || !trap.IsPending
                || host.trapFloorAbilityResolutionState.IsFallSaveDeclined(trap.AffectedPlayerId, trapTileId, cards[0]))
            {
                return;
            }

            // Owner, 2026-12-23: every computer is told this teammate's Lasso could save the turn player (their hand is
            // secret there), and Full and Reminders ask the teammate on their own screen (Use / Not now; owner's test,
            // 23 Dec evening: Reminders showed a line only). The turn player's own screen asks before its Trap popup
            // (AskLassoBeforeTrapPopup).
            if (!PlayAssist.IsFree) OfferLasso(trap, users[0], cards[0]);
            if (!PlayAssist.IsFree)
            {
                // Asked once per Trap on this screen (the hint can come from the landing and from its replay).
                if (!host.IsPlayerOnThisComputer(trap.AffectedPlayerId) && lassoAskedForTrap != trapTileId)
                {
                    lassoAskedForTrap = trapTileId;
                    ShowLassoQuestion(trap, users[0], cards[0], definitions[0], null);
                }

                return;
            }

            // QA 2026-12-20 (owner: "proper messaging and notification"): it went to the Log only, so nobody saw it.
            string line = $"LASSO — {FormatPlayerShortName(users[0])} can pull {FormatPlayerShortName(trap.AffectedPlayerId)} off "
                + $"this Trap to their own tile: right-click the Trap tile › Lasso ({FormatPlayerShortName(users[0])}).";
            host.FeedbackLine(line, FeedbackSeverity.Info);
            host.runtimeUi?.ShowFeedbackMessage(line, FeedbackSeverity.Warning);
        }

        // The turn player's Trap popup (QA 2026-12-20): a teammate who can Lasso them, so they wait before pressing Apply.
        private string TeammateLassoText(PlayerId active)
        {
            if (host.trapFloorTurnState == null || host.trapFloorTurnState.ActivePlayerId != active) return string.Empty;
            List<PlayerId> users = new List<PlayerId>(2);
            List<TabletopObjectId> cards = new List<TabletopObjectId>(2);
            List<CardDefinition> definitions = new List<CardDefinition>(2);
            CollectUsableLassos(users, cards, definitions, true);
            PlayerId holder = PlayerId.Empty;
            for (int i = 0; i < users.Count && holder.IsEmpty; i++)
            {
                // A teammate who said "Not now" to this Trap is not waited for (owner's test, 2026-12-23).
                if (TryGetWaitingTrap(active, false, out TrapFloorTrapResolutionRecord waiting)
                    && host.trapFloorAbilityResolutionState.IsFallSaveDeclined(active, waiting.FloorCardId, cards[i]))
                    continue;
                holder = users[i];
            }

            if (holder.IsEmpty) holder = LassoOfferedBy(active);
            if (holder.IsEmpty) return string.Empty;
            return $"Your teammate {FormatPlayerShortName(holder)} holds a LASSO and can pull you off this Trap to their tile. "
                + "Give them a moment before you Apply.\n\n";
        }

        // A teammate on another computer told every computer their Lasso could save this player from the waiting Trap
        // (and has not said no); empty: none.
        private PlayerId LassoOfferedBy(PlayerId active)
        {
            if (host.trapFloorAbilityResolutionState == null || !TryGetWaitingTrap(active, false, out TrapFloorTrapResolutionRecord trap))
                return PlayerId.Empty;
            IReadOnlyList<TrapFloorFallChoice> choices = host.trapFloorAbilityResolutionState.FallChoices;
            for (int i = 0; i < choices.Count; i++)
            {
                TrapFloorFallChoice offer = choices[i];
                if (!offer.Declined && !offer.IsCollapse && offer.IsLasso && offer.PlayerId == active && offer.FloorCardId == trap.FloorCardId)
                    return offer.LassoPlayerId;
            }

            return PlayerId.Empty;
        }

        // Once per Trap and Lasso: the offer goes to every computer (rules state).
        private void OfferLasso(TrapFloorTrapResolutionRecord trap, PlayerId holder, TabletopObjectId lasso)
        {
            if (host.Replicated.Replaying) return; // never a command inside another's replay
            IReadOnlyList<TrapFloorFallChoice> choices = host.trapFloorAbilityResolutionState.FallChoices;
            for (int i = 0; i < choices.Count; i++)
            {
                if (choices[i].PlayerId == trap.AffectedPlayerId && choices[i].FloorCardId == trap.FloorCardId && choices[i].CardInstanceId == lasso)
                    return;
            }

            host.TableAuthority.Submit<TrapFloorFallChoiceCommand, TrapFloorEffectResult>(new TrapFloorFallChoiceCommand(
                host.CreateCommandContext(holder), TrapFloorFallChoiceKind.Offer, trap.AffectedPlayerId, trap.FloorCardId, lasso, holder, false));
        }

        // USE LASSO? on the teammate's own screen: Use pulls the turn player off the Trap; Not now leaves it waiting.
        private void ShowLassoQuestion(
            TrapFloorTrapResolutionRecord trap, PlayerId holder, TabletopObjectId lasso, CardDefinition definition, Action afterNotNow)
        {
            if (host.runtimeUi == null) return;
            PlayerId active = trap.AffectedPlayerId;
            TabletopObjectId trapId = trap.FloorCardId;
            string where = TryGetTrapFloorPlayerSetup(holder, out TrapFloorPlayerSetupDefinition setup)
                && TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate tile)
                    ? $" {tile}"
                    : string.Empty;
            ShowFallQuestion(trapId, lasso, holder, definition.DisplayName, $"Save {FormatPlayerShortName(active)}",
                $"Your teammate {FormatPlayerName(active)} landed on {trap.Content.DisplayName}: {TrapEffectText(trap.Content.TrapEffect)} "
                    + $"Your {definition.DisplayName} pulls them off it to your tile{where}, and the Trap does not apply to them.\n\n"
                    + $"{FormatPlayerName(holder)}: Use pulls {FormatPlayerShortName(active)} off the {trap.Content.DisplayName} to your "
                    + $"tile{where} (the {definition.DisplayName} is used). Not now: the Trap waits for {FormatPlayerShortName(active)}.",
                () =>
                {
                    CloseFocusedSearchReveal();
                    BeginAbilityUse(lasso, definition);
                },
                () =>
                {
                    CloseFocusedSearchReveal();
                    host.TableAuthority.Submit<TrapFloorFallChoiceCommand, TrapFloorEffectResult>(new TrapFloorFallChoiceCommand(
                        host.CreateCommandContext(holder), TrapFloorFallChoiceKind.Decline, active, trapId, lasso, holder, false));
                    afterNotNow?.Invoke();
                },
                "SAVE YOUR TEAMMATE?",
                "Not now");
        }

        // The turn player and a teammate with a usable Lasso share this screen (hot-seat): Full and Reminders ask the
        // teammate first, and the Trap's own popup follows a "Not now" (a "Use" stops the Trap). False: nothing to ask.
        private bool AskLassoBeforeTrapPopup(TrapFloorFloorCardState floor, Action showTrapPopup)
        {
            if (PlayAssist.IsFree
                || host.trapFloorAbilityResolutionState == null
                || host.trapFloorTurnState == null
                || !host.trapFloorAbilityResolutionState.TryGetTrap(floor.ObjectId, out TrapFloorTrapResolutionRecord trap)
                || !trap.IsPending
                || trap.AffectedPlayerId != host.trapFloorTurnState.ActivePlayerId
                || !host.IsPlayerOnThisComputer(trap.AffectedPlayerId))
            {
                return false;
            }

            List<PlayerId> users = new List<PlayerId>(2);
            List<TabletopObjectId> cards = new List<TabletopObjectId>(2);
            List<CardDefinition> definitions = new List<CardDefinition>(2);
            CollectUsableLassos(users, cards, definitions);
            for (int i = 0; i < users.Count; i++)
            {
                if (host.trapFloorAbilityResolutionState.IsFallSaveDeclined(trap.AffectedPlayerId, trap.FloorCardId, cards[i])) continue;
                OfferLasso(trap, users[i], cards[i]);
                ShowLassoQuestion(trap, users[i], cards[i], definitions[i], showTrapPopup);
                return true;
            }

            return false;
        }

        // The player who holds this card (hand, beside the Console, or a Console slot); empty: nobody.
        private PlayerId HolderOf(TabletopObjectId cardId)
        {
            if (host.trapFloorTemplate == null || host.matchState == null
                || !host.matchState.Cards.TryGetValue(cardId, out CardInstanceState card))
            {
                return PlayerId.Empty;
            }

            ContainerId at = card.BaseState.ContainerId;
            if (at.IsEmpty) return card.BaseState.OwnerPlayerId; // a bought card lying beside its owner's Console
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition setup = host.trapFloorTemplate.Players[i];
                if (at != setup.HandContainerId && at != setup.ActionAbilityAreaContainerId && !IsConsoleSlotOf(setup, at)) continue;
                return host.matchState.Seats.TryGetValue(setup.SeatId, out var seat) ? seat.OccupantPlayerId : PlayerId.Empty;
            }

            return PlayerId.Empty;
        }

        // ---------- Saved from a fall (Insurance; a teammate's Lasso; never Shield, SHIELD-ALL 2026-11-26) ----------

        // The tile under the player collapsed: a card of theirs keeps them (they stay on the hole and step off on their
        // next turn), else a teammate's Lasso pulls them to the teammate's tile (owner, 2026-11-17). False: nothing saves them.
        private bool TrySaveFromCollapse(PlayerId player, TrapFloorCoordinate tile, PlayerId actor)
        {
            if (host.trapFloorTemplate == null || !host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId hole)) return false;
            TabletopObjectId card = EffectExecutor().SaveCardOf(host.matchState, player);
            if (card.IsEmpty) return TrySaveByLasso(player, tile, hole, actor);
            TrapFloorEffectResult saved = host.TableAuthority.Submit<TrapFloorSaveFromFallCommand, TrapFloorEffectResult>(
                new TrapFloorSaveFromFallCommand(LocalContextFor(actor), player, hole, card));
            if (!saved.Succeeded) return false;
            AnnounceFallSaved(player, card, $"the floor collapsed under them at {tile}; they stay on the hole and step off next turn");
            ShowSavedPopup(player, card, hole, false, PlayerId.Empty); // SAVEPOPUP
            return true;
        }

        // A teammate who holds a Lasso, used no Action Ability this round and stands on a tile pulls the player there.
        private bool TrySaveByLasso(PlayerId player, TrapFloorCoordinate tile, TabletopObjectId hole, PlayerId actor)
        {
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition setup = host.trapFloorTemplate.Players[i];
                if (!host.matchState.Seats.TryGetValue(setup.SeatId, out var seat)) continue;
                PlayerId holder = seat.OccupantPlayerId;
                TabletopObjectId lasso = EffectExecutor().LassoSaverOf(host.matchState, player, holder);
                if (lasso.IsEmpty
                    || !TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate holderTile)
                    || !host.trapFloorTemplate.TryGetFloorCardId(holderTile, out TabletopObjectId target))
                {
                    continue;
                }

                TrapFloorEffectResult saved = host.TableAuthority.Submit<TrapFloorSaveFromFallCommand, TrapFloorEffectResult>(
                    new TrapFloorSaveFromFallCommand(LocalContextFor(actor), player, hole, lasso, holder, target));
                if (!saved.Succeeded) continue;
                AnnounceFallSaved(player, lasso,
                    $"{FormatPlayerShortName(holder)} pulls them off the collapsing tile at {tile} to {holderTile}");
                ShowSavedPopup(player, lasso, target, true, holder); // SAVEPOPUP
                PullToLassoTile(player, target);
                return true;
            }

            return false;
        }

        // The computer that plays the pulled player moves the pawn to the Lasso holder's tile.
        private void PullToLassoTile(PlayerId player, TabletopObjectId target)
        {
            if (!host.IsPlayerOnThisComputer(player)) return;
            if (!TryAutoMovePawnToFloor(player, target, out _))
                host.FeedbackLine($"Move {FormatPlayerName(player)}'s pawn to the Lasso's tile by hand.", FeedbackSeverity.Warning);
        }

        private void AnnounceFallSaved(PlayerId player, TabletopObjectId card, string why)
        {
            string name = SaveCardName(card, "An Ability");
            string line = $"{name.ToUpperInvariant()} saves {FormatPlayerName(player).ToUpperInvariant()}: {why}.";
            host.FeedbackLine(line, FeedbackSeverity.Gain);
            // Owner, 2026-12-20 ("a tile collapsed under the player, but he was not eliminated"): a save is automatic, so it
            // pops up; a Gain line alone only reaches the Log, and the player seemed to survive for no reason.
            host.runtimeUi?.ShowFeedbackMessage(line, FeedbackSeverity.Gain);
            if (PlayAssist.Level == PlayAssistLevel.Full) QueueUsedAbilityDiscard(card);
            else if (PlayAssist.Level == PlayAssistLevel.Reminders)
                host.FeedbackLine($"Reminder: {name} is used now: put it on the ABILITY DISCARD pile.", FeedbackSeverity.Info);
            RefreshTrapFloorStatusUi();
        }

        // A save made on another computer: this screen says so too.
        private void OnFallSaved(TrapFloorSaveFromFallCommand command, TrapFloorEffectResult result)
        {
            if (!result.Succeeded || !host.ViewSync.Ready || !host.Replicated.Replaying) return;
            string name = SaveCardName(command.CardInstanceId, null); // SAVEPOPUP: the card is named here too
            string line = name == null
                ? $"{FormatPlayerName(command.PlayerId).ToUpperInvariant()} is saved from the fall."
                : $"{name.ToUpperInvariant()} saves {FormatPlayerName(command.PlayerId).ToUpperInvariant()} from the fall.";
            host.FeedbackLine(line, FeedbackSeverity.Gain);
            host.runtimeUi?.ShowFeedbackMessage(line, FeedbackSeverity.Gain); // seen on every computer (2026-12-20)
            ShowSavedPopup(command.PlayerId, command.CardInstanceId,
                command.IsLasso ? command.TargetFloorCardId : command.HoleFloorCardId, command.IsLasso, command.LassoPlayerId);
            if (command.IsLasso) PullToLassoTile(command.PlayerId, command.TargetFloorCardId);
            RefreshTrapFloorStatusUi();
        }

        private string SaveCardName(TabletopObjectId card, string fallback) =>
            host.matchState.Cards.TryGetValue(card, out CardInstanceState state)
            && host.TryGetAuthoredCardDefinition(state.BaseState.DefinitionId, out CardDefinition definition)
                ? definition.DisplayName
                : fallback;

        // SAVEPOPUP (owner, 2026-12-21: "there should be a pop-up that you have used Shield, so you are saved, because if
        // there's not, it seems like a bug"): the saved player's own screen (every computer that plays them, hot-seat
        // too) shows the card that saved them beside the tile, at every assist level, until Got it.
        private void ShowSavedPopup(PlayerId player, TabletopObjectId card, TabletopObjectId tile, bool lasso, PlayerId holder, string why = null)
        {
            if (host.runtimeUi == null || player.IsEmpty || !host.IsPlayerOnThisComputer(player)) return;
            string name = SaveCardName(card, "Ability");
            UnityEngine.Texture front = host.matchState.Cards.TryGetValue(card, out CardInstanceState state)
                && host.TryGetAuthoredCardDefinition(state.BaseState.DefinitionId, out CardDefinition definition)
                    ? host.FrontArt(definition)
                    : null;
            string body = why != null
                ? $"{why} Their {name} saved {FormatPlayerName(player)}: they stay in. The {name} is used."
                : lasso
                ? $"The floor collapsed under {FormatPlayerName(player)}. {FormatPlayerShortName(holder)}'s {name} pulled them to "
                    + "their tile, so they stay in."
                : $"The floor collapsed under {FormatPlayerName(player)}. Their {name} saved them: they stay in, standing on the "
                    + $"hole, and step off it on their next turn. The {name} is used.";
            host.runtimeUi.ShowFocusedCardReveal(new FocusedCardRevealModel(
                tile.IsEmpty ? card : tile,
                host.CurrentBoardCardBack(),
                front,
                "SAVED FROM THE FALL",
                name.ToUpperInvariant() + " USED",
                name,
                $"{FormatPlayerName(player)} is saved",
                body,
                "Got it",
                CloseFocusedSearchReveal)
            {
                AlwaysAsk = true, // Free and Reminders too: a save the player did not see looks like a bug
            });
        }

        // ---------- Asked before a fall save (owner, 2026-12-23: Full asks; "Use will use it", "Don't use will not") ----------

        private TrapFloorFallChoice shownFallAsk;
        private bool fallAskShown;
        private TrapFloorFallChoice announcedFallAsk;
        private bool fallAskAnnounced;
        private long fallFollowUpRefusedRevision = -1;
        private TabletopObjectId launchAskTile; // the Spring or Crane whose drop onto a hole is asked about
        private bool launchAskAnswered;
        private int launchAskRound = -1;
        private TabletopObjectId pendingLassoHint;
        private TabletopObjectId lassoAskedForTrap;

        internal void QueueLassoHint(TabletopObjectId trapTileId) => pendingLassoHint = trapTileId;

        // Each frame (no allocation): the answerer's own screen shows the open ask, the other screens say whom the turn
        // waits for, and the rules computer goes on after a "Don't use" (the next card that could save them, or the fall).
        private void TickFallAsks()
        {
            TrapFloorAbilityResolutionState state = host.trapFloorAbilityResolutionState;
            if (state == null || host.matchState == null || host.trapFloorTemplate == null || !host.ViewSync.Ready) return;
            if (!pendingLassoHint.IsEmpty)
            {
                TabletopObjectId trapTile = pendingLassoHint;
                pendingLassoHint = TabletopObjectId.Empty;
                HintLasso(trapTile);
            }

            IReadOnlyList<TrapFloorFallChoice> choices = state.FallChoices;
            if (choices.Count == 0)
            {
                fallAskShown = false;
                fallAskAnnounced = false;
                return;
            }

            if (MakesRuleSteps && FollowUpDeclinedFallSave(choices)) return;
            for (int i = 0; i < choices.Count; i++)
            {
                TrapFloorFallChoice ask = choices[i];
                if (ask.Declined || !ask.IsCollapse) continue;
                if (host.IsPlayerOnThisComputer(ask.Answerer))
                {
                    if (fallAskShown && shownFallAsk.SameAs(ask)) return;
                    shownFallAsk = ask;
                    fallAskShown = true;
                    ShowFallAskPopup(ask);
                    return;
                }

                if (fallAskAnnounced && announcedFallAsk.SameAs(ask)) return;
                announcedFallAsk = ask;
                fallAskAnnounced = true;
                string line = $"Waiting for {FormatPlayerName(ask.Answerer)}: does {SaveCardName(ask.CardInstanceId, "their card")} "
                    + $"save {FormatPlayerName(ask.PlayerId)} from the fall?";
                host.FeedbackLine(line, FeedbackSeverity.Info);
                host.runtimeUi?.ShowFeedbackMessage(line, FeedbackSeverity.Warning);
                return;
            }
        }

        // The first card that could save the player from the fall into this hole and was not declined for it: their own
        // Insurance, then a teammate's Lasso (seat order).
        private bool NextFallSaveOption(PlayerId player, TabletopObjectId hole, out TabletopObjectId card, out PlayerId holder)
        {
            TrapFloorAbilityResolutionState state = host.trapFloorAbilityResolutionState;
            TrapFloorEffectExecutor executor = EffectExecutor();
            holder = PlayerId.Empty;
            card = executor.SaveCardOf(host.matchState, player);
            if (!card.IsEmpty && !state.IsFallSaveDeclined(player, hole, card)) return true;
            for (int i = 0; i < host.trapFloorTemplate.Players.Count; i++)
            {
                TrapFloorPlayerSetupDefinition setup = host.trapFloorTemplate.Players[i];
                if (!host.matchState.Seats.TryGetValue(setup.SeatId, out var seat)) continue;
                card = executor.LassoSaverOf(host.matchState, player, seat.OccupantPlayerId);
                if (card.IsEmpty
                    || state.IsFallSaveDeclined(player, hole, card)
                    || !TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate holderTile)
                    || !host.trapFloorTemplate.TryGetFloorCardId(holderTile, out _))
                {
                    continue;
                }

                holder = seat.OccupantPlayerId;
                return true;
            }

            card = TabletopObjectId.Empty;
            return false;
        }

        // The rules computer asks whether a card saves the player whose tile collapsed. False: no card could.
        private bool TryAskFallSave(PlayerId player, TrapFloorCoordinate tile, PlayerId actor)
        {
            return host.trapFloorTemplate.TryGetFloorCardId(tile, out TabletopObjectId hole) && TryAskFallSave(player, hole, actor);
        }

        private bool TryAskFallSave(PlayerId player, TabletopObjectId hole, PlayerId actor)
        {
            if (!NextFallSaveOption(player, hole, out TabletopObjectId card, out PlayerId holder)) return false;
            return host.TableAuthority.Submit<TrapFloorFallChoiceCommand, TrapFloorEffectResult>(new TrapFloorFallChoiceCommand(
                LocalContextFor(actor), TrapFloorFallChoiceKind.Ask, player, hole, card, holder, true)).Succeeded;
        }

        // The rules computer, after a "Don't use": the next card is asked about, or the player falls. One step a frame.
        private bool FollowUpDeclinedFallSave(IReadOnlyList<TrapFloorFallChoice> choices)
        {
            if (host.trapFloorTurnState == null || fallFollowUpRefusedRevision == host.matchState.Revision) return false;
            for (int i = 0; i < choices.Count; i++)
            {
                TrapFloorFallChoice declined = choices[i];
                if (!declined.Declined || !declined.IsCollapse || HasOpenCollapseAsk(choices, declined.PlayerId)) continue;
                PlayerId player = declined.PlayerId;
                bool stillThere = host.trapFloorTurnState.GetPlayerState(player) != TrapFloorCurrentFloorPlayerState.EliminatedForCurrentRound
                    && !host.trapFloorTurnState.IsCurrentFloorFailed
                    && HostSeesPawnOnTile(player, declined.FloorCardId);
                if (stillThere && TryAskFallSave(player, declined.FloorCardId, player)) return true;
                if (stillThere)
                {
                    TrapFloorTurnAdvanceResult knocked = SubmitElimination(player, TrapFloorEliminationReason.Fell, player);
                    if (!knocked.Succeeded)
                    {
                        fallFollowUpRefusedRevision = host.matchState.Revision;
                        UnityEngine.Debug.LogWarning($"[Collapse] {FormatPlayerName(player)} declined the save, but the fall was refused "
                            + $"({knocked.Error}): the player stays in.", host);
                        return false;
                    }

                    string line = $"{FormatPlayerName(player).ToUpperInvariant()} fell with the collapsing floor: ELIMINATED for this floor.";
                    host.FeedbackLine(line, FeedbackSeverity.Loss); // a Loss line pops up by itself
                }

                host.TableAuthority.Submit<TrapFloorFallChoiceCommand, TrapFloorEffectResult>(new TrapFloorFallChoiceCommand(
                    LocalContextFor(player), TrapFloorFallChoiceKind.Clear, player, declined.FloorCardId,
                    TabletopObjectId.Empty, PlayerId.Empty, true));
                RefreshTrapFloorStatusUi();
                return true;
            }

            return false;
        }

        private static bool HasOpenCollapseAsk(IReadOnlyList<TrapFloorFallChoice> choices, PlayerId player)
        {
            for (int i = 0; i < choices.Count; i++)
            {
                if (!choices[i].Declined && choices[i].IsCollapse && choices[i].PlayerId == player) return true;
            }

            return false;
        }

        // Use / Don't use, on the answerer's own screen (hot-seat: named, as everyone sees it).
        private void ShowFallAskPopup(TrapFloorFallChoice ask)
        {
            if (host.runtimeUi == null) return;
            string name = SaveCardName(ask.CardInstanceId, ask.IsLasso ? "Lasso" : "Insurance");
            string tile = host.trapFloorTemplate.TryGetFloorCardState(host.matchState, ask.FloorCardId, out TrapFloorFloorCardState hole)
                ? $" at {hole.Coordinate}"
                : string.Empty;
            string falling = FormatPlayerName(ask.PlayerId);
            // The chip beside the tile shows the second paragraph only: it names who answers and what each button does.
            string answerer = FormatPlayerName(ask.Answerer);
            string body = ask.IsLasso
                ? $"The floor collapsed under your teammate {falling}{tile}. Your {name} pulls them to your tile, so they stay in.\n\n"
                    + $"{answerer}: Use pulls {falling} to your tile (the {name} is used). Don't use: {falling} falls and is out for this floor."
                : $"The floor collapsed under {falling}{tile}. Your {name} saves you: you stay in, standing on the hole, and step "
                    + $"off it on your next turn.\n\n{answerer}: Use keeps you in (the {name} is used). Don't use: you fall and are "
                    + "out for this floor.";
            ShowFallQuestion(ask.FloorCardId, ask.CardInstanceId, ask.Answerer, name,
                ask.IsLasso ? $"Save {FormatPlayerShortName(ask.PlayerId)}" : "Save yourself", body,
                () => AnswerFallAsk(ask, true), () => AnswerFallAsk(ask, false));
        }

        private void ShowFallQuestion(
            TabletopObjectId tile,
            TabletopObjectId card,
            PlayerId answerer,
            string name,
            string subtitle,
            string body,
            Action use,
            Action dontUse,
            string question = "SAVE FROM THE FALL?",
            string noLabel = "Don't use")
        {
            UnityEngine.Texture front = host.matchState.Cards.TryGetValue(card, out CardInstanceState state)
                && host.TryGetAuthoredCardDefinition(state.BaseState.DefinitionId, out CardDefinition definition)
                    ? host.FrontArt(definition)
                    : null;
            host.runtimeUi.ShowFocusedCardReveal(new FocusedCardRevealModel(
                tile.IsEmpty ? card : tile,
                host.CurrentBoardCardBack(),
                front,
                $"{FormatPlayerName(answerer).ToUpperInvariant()}: {question}",
                $"USE {name.ToUpperInvariant()}?",
                name,
                subtitle,
                body,
                "Use",
                use,
                noLabel,
                dontUse)
            {
                AlwaysAsk = true,
            });
        }

        private void AnswerFallAsk(TrapFloorFallChoice ask, bool use)
        {
            CloseFocusedSearchReveal();
            if (host.trapFloorAbilityResolutionState == null || !IsOpenFallAsk(ask)) return;
            CommandContext context = host.CreateCommandContext(ask.Answerer);
            if (!use)
            {
                host.TableAuthority.Submit<TrapFloorFallChoiceCommand, TrapFloorEffectResult>(new TrapFloorFallChoiceCommand(
                    context, TrapFloorFallChoiceKind.Decline, ask.PlayerId, ask.FloorCardId, ask.CardInstanceId, ask.LassoPlayerId, true));
                return;
            }

            TabletopObjectId target = TabletopObjectId.Empty;
            if (ask.IsLasso
                && (!TryGetTrapFloorPlayerSetup(ask.LassoPlayerId, out TrapFloorPlayerSetupDefinition setup)
                    || !TryReadPawnTile(setup.PawnId, out TrapFloorCoordinate holderTile)
                    || !host.trapFloorTemplate.TryGetFloorCardId(holderTile, out target)))
            {
                host.ShowMessage("The Lasso needs your pawn on a floor tile.");
                fallAskShown = false;
                return;
            }

            TrapFloorSaveFromFallCommand save = ask.IsLasso
                ? new TrapFloorSaveFromFallCommand(context, ask.PlayerId, ask.FloorCardId, ask.CardInstanceId, ask.LassoPlayerId, target)
                : new TrapFloorSaveFromFallCommand(context, ask.PlayerId, ask.FloorCardId, ask.CardInstanceId);
            TrapFloorEffectResult saved = host.TableAuthority.Submit<TrapFloorSaveFromFallCommand, TrapFloorEffectResult>(save);
            if (SentToHost) return; // the host saves them; OnFallSaved says so here when it comes back
            if (!saved.Succeeded)
            {
                host.ShowMessage($"{SaveCardName(ask.CardInstanceId, "The card")} could not be used ({saved.Error}).");
                return;
            }

            AnnounceFallSaved(ask.PlayerId, ask.CardInstanceId, ask.IsLasso
                ? $"{FormatPlayerShortName(ask.LassoPlayerId)} pulls them off the collapsing tile to their own tile"
                : "the floor collapsed under them; they stay on the hole and step off next turn");
            ShowSavedPopup(ask.PlayerId, ask.CardInstanceId, ask.IsLasso ? target : ask.FloorCardId, ask.IsLasso, ask.LassoPlayerId);
            if (ask.IsLasso) PullToLassoTile(ask.PlayerId, target);
        }

        private bool IsOpenFallAsk(TrapFloorFallChoice ask)
        {
            IReadOnlyList<TrapFloorFallChoice> choices = host.trapFloorAbilityResolutionState.FallChoices;
            for (int i = 0; i < choices.Count; i++)
            {
                if (choices[i].SameAs(ask)) return true;
            }

            return false;
        }

        // An ask, answer or Lasso offer made on another computer: this screen says what it means for its players.
        private void OnFallChoice(TrapFloorFallChoiceCommand command, TrapFloorEffectResult result)
        {
            if (!result.Succeeded || !host.ViewSync.Ready) return;
            RefreshTrapFloorStatusUi();
            if (!ReplayedFromElsewhere || command.IsCollapse || !command.IsLasso) return;
            // A teammate's Lasso on the turn player's waiting Trap (change 3): the turn player's screen is told.
            if (!host.IsPlayerOnThisComputer(command.PlayerId) || !IsTrapFloorTrapPending(command.FloorCardId)) return;
            string line = command.Kind == TrapFloorFallChoiceKind.Offer
                ? $"LASSO — your teammate {FormatPlayerShortName(command.LassoPlayerId)} can pull {FormatPlayerShortName(command.PlayerId)} "
                    + "off this Trap to their tile: wait for their answer before you Apply."
                : command.Kind == TrapFloorFallChoiceKind.Decline
                ? $"{FormatPlayerShortName(command.LassoPlayerId)} chose not to use their Lasso: the Trap waits for you."
                : null;
            if (line == null) return;
            host.FeedbackLine(line, FeedbackSeverity.Info);
            host.runtimeUi?.ShowFeedbackMessage(line, FeedbackSeverity.Warning);
        }

        // Full, before a Spring or Crane drops the player onto a hole while they hold Insurance: Use (it saves them) or
        // Don't use (they fall). True while the question waits.
        private bool AskBeforeLaunchFall(TabletopObjectId trapId, TrapFloorFloorContentDefinition content, PlayerId player)
        {
            int round = host.trapFloorTurnState != null ? host.trapFloorTurnState.CurrentRound : -1;
            if (launchAskTile == trapId && launchAskRound == round)
            {
                if (!launchAskAnswered) return true;
                launchAskTile = TabletopObjectId.Empty; // answered: this launch goes on
                return false;
            }

            if (!LaunchDropsOntoHole(trapId, content, out TrapFloorCoordinate at)) return false;
            TabletopObjectId card = EffectExecutor().UndeclinedSaveCard(host.matchState, player, trapId);
            if (card.IsEmpty || host.runtimeUi == null) return false;
            launchAskTile = trapId;
            launchAskRound = round;
            launchAskAnswered = false;
            string name = SaveCardName(card, "Insurance");
            ShowFallQuestion(trapId, card, player, name, "Save yourself",
                $"The {content.DisplayName} drops {FormatPlayerName(player)} onto the hole at {at}. Your {name} saves you: you stay "
                    + $"where you are.\n\n{FormatPlayerName(player)}: Use keeps you in (the {name} is used). Don't use: you fall onto the "
                    + $"hole at {at} and are out for this floor.",
                () =>
                {
                    CloseFocusedSearchReveal();
                    launchAskAnswered = true;
                    ResolveTrapFloorLaunchTrap(trapId, content);
                },
                () =>
                {
                    CloseFocusedSearchReveal();
                    host.TableAuthority.Submit<TrapFloorFallChoiceCommand, TrapFloorEffectResult>(new TrapFloorFallChoiceCommand(
                        host.CreateCommandContext(player), TrapFloorFallChoiceKind.Decline, player, trapId, card, PlayerId.Empty, false));
                    launchAskAnswered = true;
                    ResolveTrapFloorLaunchTrap(trapId, content);
                });
            return true;
        }

        // Where this Spring or Crane would put the pawn is a hole (the same reading the rules make: the Spring's direction,
        // the Crane's dice as they lie).
        private bool LaunchDropsOntoHole(TabletopObjectId trapId, TrapFloorFloorContentDefinition content, out TrapFloorCoordinate at)
        {
            at = default;
            if (host.trapFloorTemplate == null
                || host.trapFloorCollapseState == null
                || !host.trapFloorTemplate.TryGetFloorCardState(host.matchState, trapId, out TrapFloorFloorCardState trapTile))
            {
                return false;
            }

            int x = trapTile.Coordinate.X;
            int y = trapTile.Coordinate.Y;
            if (content.TrapEffect == TrapFloorTrapEffectCategory.SpringLaunch)
            {
                switch (content.LaunchDirection)
                {
                    case TrapFloorBlindMovementDirection.Up: y += 1; break;
                    case TrapFloorBlindMovementDirection.Down: y -= 1; break;
                    case TrapFloorBlindMovementDirection.Left: x -= 1; break;
                    case TrapFloorBlindMovementDirection.Right: x += 1; break;
                    default: return false;
                }
            }
            else
            {
                if (!TryGetFloorDice(out ConsoleCards.Core.Domain.Dice.DieState column, out ConsoleCards.Core.Domain.Dice.DieState row)) return false;
                x = column.CurrentValue;
                y = row.CurrentValue;
            }

            if (x < TrapFloorCoordinate.MinimumAxisValue || y < TrapFloorCoordinate.MinimumAxisValue
                || x > host.trapFloorTemplate.GridColumns || y > host.trapFloorTemplate.GridRows)
            {
                return false;
            }

            at = new TrapFloorCoordinate(x, y);
            return host.trapFloorTemplate.TryGetFloorCardId(at, out TabletopObjectId target) && host.trapFloorCollapseState.IsCollapsed(target);
        }

        // An explicit "no" to the Reactions while a Fall Trap waits ("Let it happen", "Apply (no Reaction)"): the Insurance
        // that would have saved the player is declined for that Trap, so applying it lets them fall (owner, 2026-12-23).
        internal void DeclineFallTrapInsurance(PlayerId player)
        {
            if (host.trapFloorAbilityResolutionState == null
                || !host.IsPlayerOnThisComputer(player)
                || !TryGetWaitingFallTrap(player, out TrapFloorTrapResolutionRecord fall))
            {
                return;
            }

            TabletopObjectId card = EffectExecutor().UndeclinedSaveCard(host.matchState, player, fall.FloorCardId);
            if (card.IsEmpty) return;
            host.TableAuthority.Submit<TrapFloorFallChoiceCommand, TrapFloorEffectResult>(new TrapFloorFallChoiceCommand(
                host.CreateCommandContext(player), TrapFloorFallChoiceKind.Decline, player, fall.FloorCardId, card, PlayerId.Empty, false));
        }

        // A use made on another computer: the tiles it turned over are turned here too.
        private void OnAbilityUsed(TrapFloorUseAbilityCommand command, TrapFloorAbilityActivationResult result)
        {
            OnEffectAccepted();
            // Online test, 2026-12-24: a teammate's Lasso used on another computer left the pulled player's Trap popup
            // (Apply) up here, with no word of the pull. The host runs a joined computer's use itself (no replay), so this
            // runs before the replay check.
            if (result.Succeeded && host.ViewSync.Ready && result.Effect == TrapFloorAbilityEffect.Lasso && result.Trap != null
                && host.IsPlayerOnThisComputer(result.Trap.AffectedPlayerId)
                && !host.IsPlayerOnThisComputer(command.Context.RequestedByPlayerId)
                && !IsTrapFloorTrapPending(result.Trap.FloorCardId))
            {
                CloseFocusedSearchReveal();
                RefreshMovementAssistancePresentation();
                string line = $"LASSO — {FormatPlayerShortName(command.Context.RequestedByPlayerId)} pulls you off "
                    + $"{result.Trap.Content.DisplayName}: it does not apply. Move your pawn to the lit tile.";
                host.FeedbackLine(line, FeedbackSeverity.Info);
                host.runtimeUi?.ShowFeedbackMessage(line, FeedbackSeverity.Info);
            }

            if (!result.Succeeded || !host.ViewSync.Ready || !ReplayedFromElsewhere) return; // R4: not this screen's own use coming back
            if (TrapFloorAbilityResolutionService.IsFriendEffect(result.Effect)) // Friends (2026-12-20), on the other computers
            {
                ShowFriendResult(command.Context.RequestedByPlayerId, result.Effect, result.Tiles, command.TargetPlayerId, false);
                return;
            }

            ShowAbilityTileChanges(result.Tiles);
            RefreshNeutralizedTrapPresentation();
            if (NeedsTilePick(result.Effect))
                ShowPickLine(TileChangesText(command.Context.RequestedByPlayerId, result.Effect, result.Tiles));
        }
    }
}
