using System;
using System.Collections.Generic;
using System.Text;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.Random;
using ConsoleCards.Application.Results;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Boards;
using ConsoleCards.Core.Domain.Cards;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.Consoles;
using ConsoleCards.Core.Domain.Dice;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Domain.PlayAreas;
using ConsoleCards.Core.Domain.PlayerLayouts;
using ConsoleCards.Core.Domain.Seats;
using ConsoleCards.Core.Events;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Definitions;
using ConsoleCards.GameTemplates;
using ConsoleCards.GameTemplates.ControllerInputs;
using ConsoleCards.GameTemplates.Definitions;
using ConsoleCards.Presentation.Art;
using ConsoleCards.Presentation.Camera;
using ConsoleCards.Presentation.Content;
using ConsoleCards.Presentation.Catalog;
using ConsoleCards.Presentation.Coordinates;
using ConsoleCards.Presentation.Feedback;
using ConsoleCards.Presentation.Hints;
using ConsoleCards.Presentation.Input;
using ConsoleCards.Presentation.Interaction;
using ConsoleCards.Presentation.Saving;
using ConsoleCards.Presentation.Settings;
using ConsoleCards.Presentation.UI;
using ConsoleCards.Presentation.UI.Toolbox;
using ConsoleCards.Presentation.Views;
using ConsoleCards.Presentation.Views.Containers;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityCamera = UnityEngine.Camera;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>Console mats: sides, flipping, duplicating, symbol slots and dice on the mat. (R1a: moved here unchanged from TabletopComposition.cs.)</summary>
    public sealed partial class TabletopComposition
    {
        // ---- C3d: the double-sided Console mat (doc 22 §14) ----
        // The side facing up is Runtime State (ConsoleState.ShowsBack). Slots on the side facing down keep their
        // cards under the mat, out of sight, and cannot be used; slots on the side facing up work as before.

        private static ConsoleState ResolveConsoleState(RuntimeConsoleInstance instance)
        {
            return instance != null && instance.View != null && instance.View.IsBound
                ? instance.View.ConsoleState
                : null;
        }

        internal bool ConsoleMatHasBackSide()
        {
            return catalogConsolePrefab != null
                && Registry.runtimeConsoleInstances.Count > 0
                && GetConsoleLayout().HasBackSide;
        }

        private void ApplyAllConsoleSides()
        {
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                ApplyConsoleSide(Registry.runtimeConsoleInstances[i]);
            }
        }

        // Shows the side facing up: its slots take cards, the other side's cards rest out of sight under the mat.
        private void ApplyConsoleSide(RuntimeConsoleInstance instance)
        {
            ConsoleState console = ResolveConsoleState(instance);
            if (console == null)
            {
                return;
            }

            ConsoleLayoutData layout = GetConsoleLayout();
            bool back = console.ShowsBack;
            for (int i = 0; i < instance.SlotViews.Length && i < layout.CardSlots.Count; i++)
            {
                ConsoleSlotView slotView = instance.SlotViews[i];
                if (slotView == null || !slotView.IsBound)
                {
                    continue;
                }

                bool hidden = (layout.CardSlots[i].Side == ConsoleMatSide.Back) != back;
                slotView.SetSideHidden(hidden ? consoleHiddenCardDepth : 0f);
                ConsoleSlotVisual slotVisual = i < instance.SlotVisuals.Length ? instance.SlotVisuals[i] : null;
                if (slotVisual != null)
                {
                    slotVisual.TargetCollider.enabled = !hidden;
                    slotVisual.DropTarget.enabled = !hidden;
                    slotVisual.SetEmptyStateHidden(hidden || HidesTableVisual(TableVisualHide.EmptySlotPlate));
                    if (hidden)
                    {
                        slotVisual.ClearFeedback();
                    }
                }

                if (hidden)
                {
                    hiddenConsoleSlotIds.Add(slotView.ContainerId);
                }
                else
                {
                    hiddenConsoleSlotIds.Remove(slotView.ContainerId);
                }
            }

            ConsoleMatFaces faces = instance.View.GetComponent<ConsoleMatFaces>();
            if (faces != null && !faces.IsTurning)
            {
                faces.SetSideImmediate(back);
            }
        }

        // Before a Console's presentation is released: a running turn ends and its slots leave the hidden set.
        private void ForgetConsoleSide(RuntimeConsoleInstance instance)
        {
            if (instance == null)
            {
                return;
            }

            ConsoleMatFaces faces = instance.View != null ? instance.View.GetComponent<ConsoleMatFaces>() : null;
            faces?.CompleteTurn();
            for (int i = 0; i < instance.SlotViews.Length; i++)
            {
                if (instance.SlotViews[i] != null && instance.SlotViews[i].IsBound)
                {
                    hiddenConsoleSlotIds.Remove(instance.SlotViews[i].ContainerId);
                }
            }
        }

        // Cards under a mat's side facing down cannot be picked, although their colliders are still there.
        private bool IsUnderConsoleMat(TabletopObjectView view)
        {
            return hiddenConsoleSlotIds.Count > 0
                && view is CardView card
                && card.BoundState != null
                && hiddenConsoleSlotIds.Contains(card.BoundState.ContainerId);
        }

        private RuntimeConsoleInstance FindConsoleInstanceBySlot(ContainerId slotContainerId)
        {
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                RuntimeConsoleInstance instance = Registry.runtimeConsoleInstances[i];
                for (int s = 0; s < instance.SlotViews.Length; s++)
                {
                    ConsoleSlotView slotView = instance.SlotViews[s];
                    if (slotView != null && slotView.IsBound && slotView.ContainerId == slotContainerId)
                    {
                        return instance;
                    }
                }
            }

            return null;
        }

        // The Console whose mat (plus a small margin) is under the pointer, whichever side faces up.
        internal bool TryFindConsoleUnderPointer(Vector2 screenPosition, out RuntimeConsoleInstance found)
        {
            found = null;
            if (pointerProjector == null
                || coordinateConverter == null
                || catalogConsolePrefab == null
                || Registry.runtimeConsoleInstances.Count == 0
                || !pointerProjector.TryProjectScreenPoint(screenPosition, out TableCoordinate coordinate))
            {
                return false;
            }

            Vector3 world = coordinateConverter.ToWorldPosition(new TabletopPose(coordinate, 0f, 0, 0));
            ConsoleLayoutData layout = GetConsoleLayout();
            float halfWidth = (layout.MatWidth * 0.5f) + 0.2f;
            float halfDepth = (layout.MatDepth * 0.5f) + 0.2f;
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                RuntimeConsoleInstance instance = Registry.runtimeConsoleInstances[i];
                if (instance.Root == null
                    || !instance.Root.activeInHierarchy
                    || instance.SlotViews.Length == 0
                    || ResolveConsoleState(instance) == null)
                {
                    continue;
                }

                Vector3 local = instance.View.transform.InverseTransformPoint(world);
                if (Mathf.Abs(local.x) <= halfWidth && Mathf.Abs(local.z) <= halfDepth)
                {
                    found = instance;
                    return true;
                }
            }

            return false;
        }

        // F turns the Console under the pointer over, unless a card is selected (then F turns that card).
        private void HandleConsoleFlipShortcut()
        {
            Keyboard keyboard = Keyboard.current;
            Mouse mouse = Mouse.current;
            if (!IsInitialized
                || keyboard == null
                || mouse == null
                || !keyboard.fKey.wasPressedThisFrame
                || keyboard.leftCtrlKey.isPressed
                || keyboard.rightCtrlKey.isPressed
                || (interactionRouter != null && interactionRouter.HasActiveInteraction)
                || (selectionState != null && selectionState.HasSelection && selectionState.SelectedView is CardView)
                || !ConsoleMatHasBackSide()
                || !TryFindConsoleUnderPointer(mouse.position.ReadValue(), out RuntimeConsoleInstance instance))
            {
                return;
            }

            FlipConsoleFromSlot(instance.SlotViews[0].ContainerId);
        }

        internal void FlipConsoleFromSlot(ContainerId slotContainerId)
        {
            RuntimeConsoleInstance instance = FindConsoleInstanceBySlot(slotContainerId);
            ConsoleState console = ResolveConsoleState(instance);
            if (console == null || !ConsoleMatHasBackSide())
            {
                ShowMessage("Flip rejected: Console unavailable.");
                ContextMenus.CloseContextMenu();
                return;
            }

            ConsoleMatFaces faces = instance.View.GetComponent<ConsoleMatFaces>();
            faces?.CompleteTurn();
            bool toBack = !console.ShowsBack;
            CommandResult result = TableAuthority.Submit<FlipConsoleCommand, CommandResult>(
                new FlipConsoleCommand(CreateCommandContext(), slotContainerId, toBack));
            if (!result.Succeeded)
            {
                ShowMessage($"Flip rejected: {result.Status}.");
                return;
            }

            ContextMenus.CloseContextMenu();
            ShowMessage(toBack ? "Console turned over: controller side up." : "Console turned over: symbol side up.");
            if (faces == null || faces.TurnPivot == null)
            {
                ApplyConsoleSide(instance);
                return;
            }

            faces.BeginTurn(
                toBack,
                () => OnConsoleTurnMidpoint(instance, faces),
                () => OnConsoleTurnLanded(instance));
            AddConsoleSideRiders(instance, faces, !toBack, false);
        }

        // The mat stands on edge: the side facing up changes, so its cards come up with it.
        private void OnConsoleTurnMidpoint(RuntimeConsoleInstance instance, ConsoleMatFaces faces)
        {
            ConsoleState console = ResolveConsoleState(instance);
            if (console == null)
            {
                return;
            }

            ApplyConsoleSide(instance);
            AddConsoleSideRiders(instance, faces, console.ShowsBack, true);
        }

        private void OnConsoleTurnLanded(RuntimeConsoleInstance instance)
        {
            if (ResolveConsoleState(instance) == null)
            {
                return;
            }

            for (int i = 0; i < instance.SlotViews.Length; i++)
            {
                if (instance.SlotViews[i] != null && instance.SlotViews[i].IsBound)
                {
                    instance.SlotViews[i].ApplyAcceptedLayout();
                }
            }

            ApplyConsoleSide(instance);
            FlashFlipAt(instance.View.transform.position);
        }

        // Cards in the slots of one side turn with the mat: the outgoing side up to the midpoint, the incoming
        // side from it.
        private void AddConsoleSideRiders(RuntimeConsoleInstance instance, ConsoleMatFaces faces, bool backSide, bool incoming)
        {
            ConsoleLayoutData layout = GetConsoleLayout();
            for (int i = 0; i < instance.SlotViews.Length && i < layout.CardSlots.Count; i++)
            {
                ConsoleSlotView slotView = instance.SlotViews[i];
                if (slotView == null
                    || !slotView.IsBound
                    || (layout.CardSlots[i].Side == ConsoleMatSide.Back) != backSide)
                {
                    continue;
                }

                IReadOnlyList<TabletopObjectId> cardIds = slotView.ContainerState.ObjectIds;
                for (int c = 0; c < cardIds.Count; c++)
                {
                    if (!Registry.TryGetCardView(cardIds[c], out CardView cardView))
                    {
                        continue;
                    }

                    if (incoming)
                    {
                        faces.AddIncomingRider(cardView.transform);
                    }
                    else
                    {
                        faces.AddRider(cardView.transform);
                    }
                }
            }
        }

        // The same landing flash as a Trap Floor reveal, where board feedback is available.
        private void FlashFlipAt(Vector3 position)
        {
            if (!playerFeedback || !EnsureBoardFeedback())
            {
                return;
            }

            boardFeedback.Flash(position, new Color(0.34f, 0.94f, 0.86f, 1f));
        }

        /// <summary>
        /// SYNC-1 (owner's test, 2026-11-02: "the flip animations are not synced"): a card turned over on another
        /// computer (or by its replayed command) lifts and turns here too, instead of changing face in place.
        /// </summary>
        internal void TurnCardOverFromElsewhere(TabletopObjectId cardId)
        {
            if (Registry.TryGetCardView(cardId, out CardView card) && card.IsBound && card.isActiveAndEnabled)
            {
                BeginCardFlipTurn(card);
            }
        }

        /// <summary>SYNC-1: a Console turned over on another computer turns over here as it did there, with its cards.</summary>
        internal void TurnConsoleOverFromElsewhere(ContainerId slotContainerId, bool toBack)
        {
            RuntimeConsoleInstance instance = FindConsoleInstanceBySlot(slotContainerId);
            if (instance == null) return;
            ConsoleMatFaces faces = instance.View != null ? instance.View.GetComponent<ConsoleMatFaces>() : null;
            if (faces == null || faces.TurnPivot == null)
            {
                ApplyConsoleSide(instance);
                return;
            }

            faces.CompleteTurn();
            faces.BeginTurn(
                toBack,
                () => OnConsoleTurnMidpoint(instance, faces),
                () => OnConsoleTurnLanded(instance));
            AddConsoleSideRiders(instance, faces, !toBack, false);
        }

        internal void BeginCardFlipTurn(CardView card)
        {
            if (cardFlipTurns == null)
            {
                cardFlipTurns = new CardFlipTurnPresenter
                {
                    Landed = FlashFlipAt,
                };
            }

            cardFlipTurns.Begin(card, Time.unscaledTime);
        }

        // Duplicate places a second Console with the other side up, where the player puts it.
        internal void BeginConsoleDuplicate(ContainerId slotContainerId)
        {
            EnsureInitialized();
            RuntimeConsoleInstance instance = FindConsoleInstanceBySlot(slotContainerId);
            ConsoleState console = ResolveConsoleState(instance);
            if (console == null
                || componentPlacementController == null
                || !TryResolveConsolePlacement(slotContainerId, out TabletopPose sourcePose, out _, out _))
            {
                ShowMessage("Duplicate rejected: Console unavailable.");
                ContextMenus.CloseContextMenu();
                return;
            }

            bool otherSideUp = !console.ShowsBack;
            componentPlacementController.Cancel();
            GameObject previewRoot = CreateToolboxPlacementPreview(TabletopComponentKind.Console, 0);
            ConsoleMatFaces previewFaces = previewRoot.GetComponentInChildren<ConsoleMatFaces>(true);
            previewFaces?.SetSideImmediate(otherSideUp);
            ContextMenus.CloseContextMenu();
            componentPlacementController.BeginCustomComponentPlacement(
                TabletopComponentKind.Console,
                previewRoot,
                sourcePose.RotationDegrees,
                0,
                toolboxSpawnSequence * ToolboxPhysicalOrderStride,
                pose => CommitConsoleDuplicate(pose, otherSideUp));
            ShowPlacementHint(otherSideUp ? "Duplicate Console (controller side up)" : "Duplicate Console (symbol side up)");
            KeepToolboxPlacing(false);
        }

        private bool CommitConsoleDuplicate(TabletopPose requestedPose, bool showsBack)
        {
            CreateTabletopComponentResult result = TableAuthority.Submit<CreateTabletopComponentRequest, CreateTabletopComponentResult>(
                new CreateTabletopComponentRequest(
                    CreateCommandContext(),
                    TabletopComponentKind.Console,
                    requestedPose,
                    actionKind: AuthoritativeActionKind.DuplicateComponent,
                    consoleShowsBack: showsBack));
            if (!result.Succeeded)
            {
                ShowMessage($"Duplicate rejected: {result.Error}.");
                return false;
            }

            toolboxSpawnSequence++;
            // R2: the Console got its view from the table's view sync.
            ShowMessage(showsBack
                ? "Duplicated the Console with the controller side up."
                : "Duplicated the Console with the symbol side up.");
            return true;
        }

        // ---- Carry hints (SLOT-HINT, 2026-11-06) ----
        // While a card is carried, the Console slots that would take it are outlined with the slots' own "valid" look
        // on this screen's own Console, so the real slot places are visible (the slots' "source" look was not used: its
        // material renders as a solid magenta block). The card snaps into the slot under the pointer as its preview, and
        // a slot that would refuse it turns red; the slot under
        // the pointer then shows the usual valid (green) or refused (red) look on top. Only bound slots on the side
        // facing up with an enabled, configured drop target count; a full slot, the card's own slot and a slot whose
        // symbol the card does not carry (the magnet refuses it) are left out. A side slot that already holds cards
        // and still has room is marked: it stacks. Presentation only: the drop still goes through the resolver and the
        // transfer command, and the marks go with the drag's feedback when it is released or cancelled.
        private readonly List<ContainerId> carrySlotHintIds = new List<ContainerId>(16);
        private bool carrySlotHintsShown;
        private CardView carrySlotHintCard;

        internal void ShowCarrySlotHints()
        {
            if (!IsInitialized || catalogConsolePrefab == null || !TryGetDraggedCard(out CardView card)) return;
            if (carrySlotHintsShown && ReferenceEquals(carrySlotHintCard, card)) return;
            carrySlotHintIds.Clear();
            carrySlotHintsShown = true;
            carrySlotHintCard = card;
            CardDefinition definition = ConsoleCardDefinition(card);
            bool hasSymbols = CardHasConsoleSymbols(definition);
            ContainerId cardContainer = card.CardState != null ? card.CardState.BaseState.ContainerId : ContainerId.Empty;
            ConsoleLayoutData layout = GetConsoleLayout();
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                RuntimeConsoleInstance instance = Registry.runtimeConsoleInstances[i];
                for (int s = 0; s < instance.SlotViews.Length && s < instance.SlotVisuals.Length && s < layout.CardSlots.Count; s++)
                {
                    ConsoleSlotView slotView = instance.SlotViews[s];
                    ConsoleSlotVisual slotVisual = instance.SlotVisuals[s];
                    if (slotView == null
                        || slotVisual == null
                        || !slotView.IsBound
                        || slotView.IsSideHidden
                        || slotView.ContainerState == null
                        || slotView.ContainerState.IsFull
                        || slotView.ContainerId == cardContainer
                        || slotVisual.DropTarget == null
                        || !slotVisual.DropTarget.isActiveAndEnabled
                        || !slotVisual.DropTarget.IsConfigured
                        || slotVisual.TargetCollider == null
                        || !slotVisual.TargetCollider.enabled)
                    {
                        continue;
                    }

                    // Only this screen's own Console (and Consoles nobody owns) is marked, so the table is not covered
                    // in outlines; other Consoles still light up under the pointer as before.
                    SeatId ownerSeat = slotView.ContainerState.OwnerSeatId;
                    if (!ownerSeat.IsEmpty
                        && !localPlayerId.IsEmpty
                        && matchState.Seats.TryGetValue(ownerSeat, out SeatState ownerState)
                        && ownerState.OccupantPlayerId != localPlayerId)
                    {
                        continue;
                    }

                    ConsoleSymbol symbol = layout.CardSlots[s].Symbol;
                    if (hasSymbols && symbol != ConsoleSymbol.None && !definition.CarriesSymbol(symbol)) continue;
                    carrySlotHintIds.Add(slotView.ContainerId);
                }
            }

            Debug.Log($"[SlotHint] {carrySlotHintIds.Count} Console slot(s) marked for the carried card.");
        }

        // Called right after the drag feedback is cleared each frame: the marks first, the source and the slot under
        // the pointer after (so those keep their own look).
        private void ApplyCarrySlotHints()
        {
            if (!carrySlotHintsShown) return;
            for (int i = 0; i < carrySlotHintIds.Count; i++)
            {
                if (feedbackTargetsByContainerId.TryGetValue(carrySlotHintIds[i], out ContainerFeedbackTarget target)) target.SetValid();
            }
        }

        internal void HideCarrySlotHints()
        {
            carrySlotHintsShown = false;
            carrySlotHintCard = null;
            carrySlotHintIds.Clear();
        }

        // ---- Symbol magnet (ICardDropMagnet) ----
        // A card fits the Console slots marked with its Console symbol or any of its icons (ICON-1) and is pulled
        // into the nearest one; a card without symbols fits any slot.

        bool ICardDropMagnet.IsActive => IsInitialized
            && catalogConsolePrefab != null
            && Registry.runtimeConsoleInstances.Count > 0
            && TryGetDraggedCard(out CardView card)
            && CardHasConsoleSymbols(ConsoleCardDefinition(card));

        bool ICardDropMagnet.TryAdjust(
            ContainerId directContainerId,
            bool hasPoint,
            TableCoordinate point,
            out ContainerId adjustedContainerId)
        {
            adjustedContainerId = directContainerId;
            if (catalogConsolePrefab == null
                || Registry.runtimeConsoleInstances.Count == 0
                || !TryGetDraggedCard(out CardView card))
            {
                return false;
            }

            CardDefinition definition = ConsoleCardDefinition(card);
            if (!CardHasConsoleSymbols(definition))
            {
                return false;
            }

            bool directIsSlot = TryGetConsoleSlotSymbol(directContainerId, out ConsoleSymbol directSymbol);
            if (!directContainerId.IsEmpty && !directIsSlot)
            {
                return false; // a Deck, Stack, pile or Hand under the pointer keeps the card
            }

            if (directIsSlot && (directSymbol == ConsoleSymbol.None || definition.CarriesSymbol(directSymbol)))
            {
                return false;
            }

            ContainerId nearest = hasPoint ? FindNearestSymbolSlot(definition, point) : ContainerId.Empty;
            // QA F7 (2026-12-22: "the Console's middle looks like slots; cards dropped there land on the table and don't
            // pay"): a card let go over a Console's middle goes into that Console's nearest free slot that fits.
            if (nearest.IsEmpty && hasPoint && directContainerId.IsEmpty) nearest = FindSlotOnConsoleUnder(definition, point);
            adjustedContainerId = nearest; // Empty: a slot with another symbol refuses the card; it stays on the table
            return directIsSlot || !nearest.IsEmpty;
        }

        private bool TryGetDraggedCard(out CardView card)
        {
            card = previewSession != null && previewSession.IsActive ? previewSession.ActiveView as CardView : null;
            if (card != null)
            {
                return true;
            }

            for (int i = 0; i < Registry.cardViews.Count; i++)
            {
                CardView candidate = Registry.cardViews[i];
                // SYNCCARDS (owner test, 2026-12-21): a card in ANOTHER computer's hand is held here too (its accepted
                // state is Held) but is not this computer's drag. Counted as one, the card-on-card stack watcher made
                // the other player's stack a second time on this computer when they let go: a second stack and two
                // transfers the host refused, and the host's own changes then did not fit this table (whole tables).
                if (candidate != null && candidate.PhysicalObject != null && candidate.PhysicalObject.IsHeld
                    && !candidate.PhysicalObject.IsFollowingRemote)
                {
                    card = candidate;
                    return true;
                }
            }

            return false;
        }

        // The card's definition, cached by definition ID (looked up again when the cached one is gone, for example
        // after a new table made the game's runtime cards again).
        private CardDefinition ConsoleCardDefinition(CardView card)
        {
            if (card == null || card.CardState == null)
            {
                return null;
            }

            ObjectDefinitionId definitionId = card.CardState.BaseState.DefinitionId;
            if (!consoleCardsByDefinition.TryGetValue(definitionId, out CardDefinition definition) || definition == null)
            {
                definition = TryGetCardLook(definitionId, out CardDefinition found) ? found : null;
                consoleCardsByDefinition[definitionId] = definition;
            }

            return definition;
        }

        private static bool CardHasConsoleSymbols(CardDefinition definition) =>
            definition != null && (definition.ConsoleSymbol != ConsoleSymbol.None || definition.HasEdgeSymbols);

        private bool TryGetConsoleSlotSymbol(ContainerId slotContainerId, out ConsoleSymbol symbol)
        {
            symbol = ConsoleSymbol.None;
            if (slotContainerId.IsEmpty)
            {
                return false;
            }

            ConsoleLayoutData layout = GetConsoleLayout();
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                ConsoleSlotView[] slotViews = Registry.runtimeConsoleInstances[i].SlotViews;
                for (int s = 0; s < slotViews.Length && s < layout.CardSlots.Count; s++)
                {
                    if (slotViews[s] != null && slotViews[s].IsBound && slotViews[s].ContainerId == slotContainerId)
                    {
                        symbol = layout.CardSlots[s].Symbol;
                        return true;
                    }
                }
            }

            return false;
        }

        // The nearest free, shown slot whose symbol the card carries (its Console symbol or any icon).
        private ContainerId FindNearestSymbolSlot(CardDefinition definition, TableCoordinate point)
        {
            ConsoleLayoutData layout = GetConsoleLayout();
            ContainerId nearest = ContainerId.Empty;
            double nearestDistance = consoleSymbolMagnetDistance;
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                ConsoleSlotView[] slotViews = Registry.runtimeConsoleInstances[i].SlotViews;
                for (int s = 0; s < slotViews.Length && s < layout.CardSlots.Count; s++)
                {
                    ConsoleSlotView slotView = slotViews[s];
                    if (slotView == null
                        || !slotView.IsBound
                        || slotView.IsSideHidden
                        || !definition.CarriesSymbol(layout.CardSlots[s].Symbol)
                        || slotView.ContainerState.IsFull
                        || slotView.LayoutAnchor == null)
                    {
                        continue;
                    }

                    TableCoordinate centre = coordinateConverter.ToTableCoordinate(slotView.LayoutAnchor.position);
                    double dx = centre.X - point.X;
                    double dy = centre.Y - point.Y;
                    double distance = Math.Sqrt((dx * dx) + (dy * dy));
                    if (distance < nearestDistance)
                    {
                        nearestDistance = distance;
                        nearest = slotView.ContainerId;
                    }
                }
            }

            return nearest;
        }

        // QA F7: the nearest free slot that fits on the Console whose slots surround the point (no distance limit there).
        // Empty when the point is not inside any Console's ring of slots. No allocation.
        private ContainerId FindSlotOnConsoleUnder(CardDefinition definition, TableCoordinate point)
        {
            ConsoleLayoutData layout = GetConsoleLayout();
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                ConsoleSlotView[] slotViews = Registry.runtimeConsoleInstances[i].SlotViews;
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                int shown = 0;
                for (int s = 0; s < slotViews.Length && s < layout.CardSlots.Count; s++)
                {
                    ConsoleSlotView slotView = slotViews[s];
                    if (slotView == null || !slotView.IsBound || slotView.IsSideHidden || slotView.LayoutAnchor == null) continue;
                    TableCoordinate centre = coordinateConverter.ToTableCoordinate(slotView.LayoutAnchor.position);
                    minX = Math.Min(minX, centre.X);
                    minY = Math.Min(minY, centre.Y);
                    maxX = Math.Max(maxX, centre.X);
                    maxY = Math.Max(maxY, centre.Y);
                    shown++;
                }

                if (shown < 2 || point.X < minX || point.X > maxX || point.Y < minY || point.Y > maxY) continue;
                ContainerId nearest = ContainerId.Empty;
                double nearestDistance = double.MaxValue;
                for (int s = 0; s < slotViews.Length && s < layout.CardSlots.Count; s++)
                {
                    ConsoleSlotView slotView = slotViews[s];
                    if (slotView == null
                        || !slotView.IsBound
                        || slotView.IsSideHidden
                        || !definition.CarriesSymbol(layout.CardSlots[s].Symbol)
                        || slotView.ContainerState.IsFull
                        || slotView.LayoutAnchor == null)
                    {
                        continue;
                    }

                    TableCoordinate centre = coordinateConverter.ToTableCoordinate(slotView.LayoutAnchor.position);
                    double dx = centre.X - point.X;
                    double dy = centre.Y - point.Y;
                    double distance = (dx * dx) + (dy * dy);
                    if (distance < nearestDistance)
                    {
                        nearestDistance = distance;
                        nearest = slotView.ContainerId;
                    }
                }

                return nearest;
            }

            return ContainerId.Empty;
        }

        // ---- Icon turn (ICON-1) ----

        // Card-local directions of the 8 icon places (CardIconPlace order): +z is the top of the card, +x its right.
        private static readonly Vector3[] CardIconDirections =
        {
            new Vector3(0f, 0f, 1f),
            new Vector3(1f, 0f, 0f),
            new Vector3(0f, 0f, -1f),
            new Vector3(-1f, 0f, 0f),
            new Vector3(0.7071068f, 0f, 0.7071068f),
            new Vector3(0.7071068f, 0f, -0.7071068f),
            new Vector3(-0.7071068f, 0f, -0.7071068f),
            new Vector3(-0.7071068f, 0f, 0.7071068f),
        };

        private static readonly float[] SquareSlotTurns = { 0f, 90f, 180f, 270f };
        private static readonly float[] LongSlotTurns = { 0f, 180f };

        private Func<CardView, ConsoleSlotView, float> ConsoleCardTurn =>
            consoleCardTurn ?? (consoleCardTurn = CardTurnInSlot);

        // How far a card turns in a Console slot on top of the slot orientation: the turn (0/180 in a long slot, any
        // quarter turn in a square one) that points the card's icon matching the slot's symbol most toward the mat's
        // middle. SIGN-1 (owner, 2026-12-22): the sign printed on the card's edge faces the mat, so a Star on an
        // Ability's right edge keeps the card upright in the left Star slot. 0 when the card has no matching icon (a
        // card matched by its Console symbol alone keeps the slot orientation).
        private float CardTurnInSlot(CardView card, ConsoleSlotView slot)
        {
            // A landscape card (owner, 2026-10-23) is already wide: in a landscape slot it lies straight, picture upright.
            if (slot != null && slot.OrientationOffsetDegrees != 0f && card != null && card.CardState != null
                && IsLandscapeCard(card.CardState.BaseState.DefinitionId))
            {
                return -slot.OrientationOffsetDegrees;
            }

            CardDefinition definition = ConsoleCardDefinition(card);
            if (definition == null || !definition.HasEdgeSymbols || !TryGetSlotLayout(slot, out ConsoleLayoutSlotData data))
            {
                return 0f;
            }

            ConsoleSymbol symbol = data.Symbol;
            if (symbol == ConsoleSymbol.None || !TryGetSlotOutward(data, out Vector3 outward))
            {
                return 0f;
            }

            float[] turns = IsSquareSlot(data) ? SquareSlotTurns : LongSlotTurns;
            float bestTurn = 0f;
            float bestScore = float.NegativeInfinity;
            for (int t = 0; t < turns.Length; t++)
            {
                Quaternion relative = Quaternion.Euler(0f, slot.OrientationOffsetDegrees + turns[t], 0f);
                for (int place = 0; place < CardDefinition.EdgeIconCount; place++)
                {
                    if (definition.EdgeSymbol((CardIconPlace)place) != symbol)
                    {
                        continue;
                    }

                    float score = -Vector3.Dot(relative * CardIconDirections[place], outward); // toward the mat
                    if (score > bestScore + 0.001f)
                    {
                        bestScore = score;
                        bestTurn = turns[t];
                    }
                }
            }

            return float.IsNegativeInfinity(bestScore) ? 0f : bestTurn;
        }

        private bool TryGetSlotLayout(ConsoleSlotView slot, out ConsoleLayoutSlotData data)
        {
            data = null;
            if (slot == null)
            {
                return false;
            }

            ConsoleLayoutData layout = GetConsoleLayout();
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                ConsoleSlotView[] slotViews = Registry.runtimeConsoleInstances[i].SlotViews;
                for (int s = 0; s < slotViews.Length && s < layout.CardSlots.Count; s++)
                {
                    if (ReferenceEquals(slotViews[s], slot))
                    {
                        data = layout.CardSlots[s];
                        return true;
                    }
                }
            }

            return false;
        }

        // Console-local direction from the mat's middle out through the slot: corner slots ("Corners" group) point
        // diagonally, other slots across the nearest mat edge (positions measured against the farthest slot each way).
        private bool TryGetSlotOutward(ConsoleLayoutSlotData data, out Vector3 outward)
        {
            outward = Vector3.zero;
            float x = data.X;
            float z = data.Z;
            if (Mathf.Abs(x) < 0.0001f && Mathf.Abs(z) < 0.0001f)
            {
                return false;
            }

            if (string.Equals(data.Group, "Corners", StringComparison.OrdinalIgnoreCase))
            {
                outward = new Vector3(Mathf.Sign(x), 0f, Mathf.Sign(z)).normalized;
                return true;
            }

            ConsoleLayoutData layout = GetConsoleLayout();
            float reachX = 0.0001f;
            float reachZ = 0.0001f;
            for (int i = 0; i < layout.CardSlots.Count; i++)
            {
                reachX = Mathf.Max(reachX, Mathf.Abs(layout.CardSlots[i].X));
                reachZ = Mathf.Max(reachZ, Mathf.Abs(layout.CardSlots[i].Z));
            }

            outward = Mathf.Abs(x) / reachX >= Mathf.Abs(z) / reachZ
                ? new Vector3(Mathf.Sign(x), 0f, 0f)
                : new Vector3(0f, 0f, Mathf.Sign(z));
            return true;
        }

        private static bool IsSquareSlot(ConsoleLayoutSlotData data) =>
            data.FootprintWidth > 0f
            && Mathf.Abs(data.FootprintWidth - data.FootprintDepth) <= 0.05f * data.FootprintWidth;

        // ---- Dice on the D-pad (back side) ----

        // A die that comes to rest on a D-pad arrow of a Console showing its back is set on the arrow, and the number
        // picker opens. PAD-1 (owner, 2026-10-20): an arrow holds up to 3 dice (for example 2d6): the first sits on
        // the arrow, the next ones beside it. One die at a time; a die already in its place is left alone.
        private void CompleteConsoleDieSnaps()
        {
            if (!consoleDieCheckPending || !IsInitialized || matchState == null)
            {
                return;
            }

            consoleDieCheckPending = false;
            CompleteConsoleTokenSnaps(); // the small track squares hold tokens (mana, health, stamina…)
            if (!ConsoleMatHasBackSide())
            {
                return;
            }

            for (int d = 0; d < Registry.dieViews.Count; d++)
            {
                DieView dieView = Registry.dieViews[d];
                if (dieView == null || !dieView.IsBound || dieView.DieState == null)
                {
                    continue;
                }

                TabletopObjectId dieId = dieView.ObjectId;
                if (!TryFindDieSpot(dieView, out RuntimeConsoleInstance instance, out ConsoleLayoutSlotData spot, out Vector3 spotWorld, out _, out int place))
                {
                    diceOnConsoleSpots.Remove(dieId);
                    continue;
                }

                TabletopObjectState state = dieView.DieState.BaseState;
                if (state.PhysicalState == null
                    || state.PhysicalState.Mode != PhysicalObjectMode.Sleeping
                    || (dieView.PhysicalObject != null && dieView.PhysicalObject.IsHeld))
                {
                    continue;
                }

                if (diceOnConsoleSpots.TryGetValue(dieId, out string placeKey) && placeKey == DiePlaceKey(instance, spot, place))
                {
                    continue; // already set in this place
                }

                int free = FreeDiePlace(instance, spot, place, dieId);
                if (free < 0)
                {
                    ShowMessage(IsDiceSquare(spot)
                        ? $"The {DescribeDieSpot(spot)} already holds a die."
                        : $"The {DescribeDieSpot(spot)} already holds {MaxDicePerArrow} dice.");
                    diceOnConsoleSpots.Remove(dieId);
                    continue;
                }

                spotWorld = DieSpotPlace(instance, spot, free, DieSpacing(dieView));
                if (!TryPlaceDieOnSpot(dieView, instance, spotWorld, null))
                {
                    continue;
                }

                diceOnConsoleSpots[dieId] = DiePlaceKey(instance, spot, free);
                OpenDieNumberPicker(dieView);
                return;
            }
        }

        private bool TryFindDieSpot(
            DieView dieView,
            out RuntimeConsoleInstance foundInstance,
            out ConsoleLayoutSlotData foundSpot,
            out Vector3 foundWorld,
            out float foundDistance,
            out int foundPlace)
        {
            foundInstance = null;
            foundSpot = null;
            foundWorld = Vector3.zero;
            foundDistance = float.MaxValue;
            foundPlace = 0;
            if (dieView == null || !dieView.IsBound || !dieView.BoundState.ContainerId.IsEmpty)
            {
                return false;
            }

            Vector3 diePosition = dieView.PhysicalObject != null && dieView.PhysicalObject.Body != null
                ? dieView.PhysicalObject.Body.position
                : dieView.transform.position;
            float spacing = DieSpacing(dieView);
            ConsoleLayoutData layout = GetConsoleLayout();
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                RuntimeConsoleInstance instance = Registry.runtimeConsoleInstances[i];
                ConsoleState console = ResolveConsoleState(instance);
                if (console == null || instance.Root == null || !instance.Root.activeInHierarchy)
                {
                    continue;
                }

                for (int s = 0; s < layout.Slots.Count; s++)
                {
                    ConsoleLayoutSlotData slot = layout.Slots[s];
                    if ((slot.Kind != ConsoleLayoutSlotKind.Die && !IsDiceSquare(slot))
                        || (slot.Side == ConsoleMatSide.Back) != console.ShowsBack)
                    {
                        continue;
                    }

                    // PAD-1: each arrow has a place on it and two beside it; the nearest place wins. A big square of
                    // the front's 3×3 grid holds one die.
                    int places = IsDiceSquare(slot) ? 1 : MaxDicePerArrow;
                    for (int place = 0; place < places; place++)
                    {
                        Vector3 world = DieSpotPlace(instance, slot, place, spacing);
                        float dx = world.x - diePosition.x;
                        float dz = world.z - diePosition.z;
                        float distance = Mathf.Sqrt((dx * dx) + (dz * dz));
                        if (distance <= consoleDieSpotRadius && distance < foundDistance)
                        {
                            foundInstance = instance;
                            foundSpot = slot;
                            foundWorld = world;
                            foundDistance = distance;
                            foundPlace = place;
                        }
                    }
                }
            }

            return foundInstance != null;
        }

        // Puts the die on the spot's centre through physical authority. value null keeps the die's own turn;
        // a value turns that number up. The die then settles and the number is read from how it lies.
        private bool TryPlaceDieOnSpot(DieView dieView, RuntimeConsoleInstance instance, Vector3 spotWorld, int? value)
        {
            TabletopObjectState state = dieView.DieState.BaseState;
            if (physicalAuthority == null
                || dieView.PhysicalObject == null
                || dieView.PhysicalObject.IsHeld
                || state.IsUserLocked
                || activeSession == null)
            {
                return false;
            }

            TabletopPose spotPose = new TabletopPose(coordinateConverter.ToTableCoordinate(spotWorld), 0f, 0, 0);
            if (!physicalAuthority.Surfaces.TryResolveAuthoredLooseObject(
                    spotPose,
                    localPlayerId,
                    dieView.PhysicalObject.PhysicalCollider,
                    false,
                    out PhysicalObjectState placed))
            {
                return false;
            }

            Quaternion rotation;
            if (value.HasValue)
            {
                if (!dieView.TryGetValueRotation(value.Value, instance.View.transform.eulerAngles.y, out rotation))
                {
                    return false;
                }
            }
            else
            {
                rotation = dieView.PhysicalObject.Body != null ? dieView.PhysicalObject.Body.rotation : dieView.transform.rotation;
            }

            placed = placed.WithRotation(new PhysicalRotation(rotation.x, rotation.y, rotation.z, rotation.w));
            CommandResult result = TableAuthority.Submit<CommitPhysicalObjectCommand, CommandResult>(
                new CommitPhysicalObjectCommand(
                    CreateCommandContext(),
                    state.Id,
                    placed,
                    state.PhysicalRevision,
                    null,
                    AuthoritativeActionRecordMode.Transaction));
            if (!result.Succeeded)
            {
                return false;
            }

            dieView.ApplyAcceptedState();
            return true;
        }

        private void OpenDieNumberPicker(DieView dieView)
        {
            UnityCamera camera = hitResolver != null ? hitResolver.TargetCamera : null;
            if (camera == null || runtimeUi == null)
            {
                return;
            }

            Vector3 screen = camera.WorldToScreenPoint(dieView.transform.position);
            selectionState.Select(dieView);
            selectionPresenter.Refresh();
            ContextMenus.OpenDieNumberMenu(new Vector2(screen.x, screen.y), dieView.ObjectId); // DIE-MENU: the numbers first
        }

        /// <summary>
        /// DIE-MENU (owner, 2026-12-22: "a way of organizing the menu when a die is placed on a console mat square"): the
        /// Die menu used to list one "Show N (big square)" row per face between Roll and the piece rows (twenty for a d20).
        /// The numbers now have their own short menu, opened when the die lands on a square or arrow; the Die menu keeps
        /// one row for it. False when the die is not on a Console's square or arrow.
        /// </summary>
        internal bool TryGetDieSpotName(DieView dieView, out string spotName)
        {
            spotName = string.Empty;
            if (dieView == null
                || dieView.DieState == null
                || !ConsoleMatHasBackSide()
                || !TryFindDieSpot(dieView, out _, out ConsoleLayoutSlotData spot, out _, out _, out _))
            {
                return false;
            }

            spotName = DescribeDieSpot(spot);
            return true;
        }

        // DIE-MENU: the number rows first..last (the face it shows now is marked and greyed).
        internal void AddDieNumberActions(List<PopupActionOption> actions, DieView dieView, int first, int last)
        {
            if (!TryGetDieSpotName(dieView, out _)) return;
            TabletopObjectId dieId = dieView.ObjectId;
            int faces = Math.Min(last, Math.Min(dieView.DieState.SideCount, 20));
            for (int value = Math.Max(1, first); value <= faces; value++)
            {
                int chosen = value;
                bool shown = chosen == dieView.DieState.CurrentValue;
                actions.Add(new PopupActionOption(
                    shown ? $"{chosen}  ·  shown now" : chosen.ToString(),
                    !shown,
                    () => SetConsoleDieNumber(dieId, chosen)));
            }
        }

        private void SetConsoleDieNumber(TabletopObjectId dieId, int value)
        {
            if (contextMenuMode != ContextMenuMode.Die || contextMenuDieId != dieId)
            {
                return;
            }

            if (!Registry.TryGetDieView(dieId, out DieView dieView)
                || !TryFindDieSpot(dieView, out RuntimeConsoleInstance instance, out ConsoleLayoutSlotData spot, out Vector3 spotWorld, out _, out int place))
            {
                ShowMessage("Number not set: the die is not on a D-pad arrow.");
                ContextMenus.CloseContextMenu();
                return;
            }

            if (!TryPlaceDieOnSpot(dieView, instance, spotWorld, value))
            {
                ShowMessage("Number not set: the die is held, locked or unavailable.");
                return;
            }

            diceOnConsoleSpots[dieId] = DiePlaceKey(instance, spot, place);
            ContextMenus.CloseContextMenu();
            ShowMessage($"The die on the {DescribeDieSpot(spot)} now shows {value}.");
        }

        // ---- PAD-1: dice sets on the arrows, and what a controller card means ----

        private const int MaxDicePerArrow = 3;
        private readonly List<DieView> padDice = new List<DieView>(MaxDicePerArrow);
        private readonly StringBuilder padText = new StringBuilder(64);

        // Where die place `place` of an arrow is: 0 on the arrow, 1 and 2 on either side of it (across the line from
        // the pad's centre), a die's width apart.
        private Vector3 DieSpotPlace(RuntimeConsoleInstance instance, ConsoleLayoutSlotData spot, int place, float spacing)
        {
            Transform mat = instance.View.transform;
            if (place == 0)
            {
                return mat.TransformPoint(new Vector3(spot.X, 0f, spot.Z));
            }

            ConsoleLayoutData layout = GetConsoleLayout();
            float centreX = 0f;
            float centreZ = 0f;
            int count = 0;
            for (int s = 0; s < layout.Slots.Count; s++)
            {
                ConsoleLayoutSlotData slot = layout.Slots[s];
                if (slot.Kind != ConsoleLayoutSlotKind.Die || slot.Side != spot.Side) continue;
                centreX += slot.X;
                centreZ += slot.Z;
                count++;
            }

            Vector2 outward = count > 0
                ? new Vector2(spot.X - (centreX / count), spot.Z - (centreZ / count))
                : Vector2.right;
            if (outward.sqrMagnitude < 1e-6f) outward = Vector2.right;
            outward.Normalize();
            Vector2 across = new Vector2(-outward.y, outward.x);
            float step = spacing / Mathf.Max(1e-4f, Mathf.Abs(mat.lossyScale.x)) * (place == 1 ? 1f : -1f);
            return mat.TransformPoint(new Vector3(spot.X + (across.x * step), 0f, spot.Z + (across.y * step)));
        }

        // A die's width on the table, with a little room (world units).
        private float DieSpacing(DieView dieView)
        {
            Renderer renderer = dieView != null ? dieView.GetComponentInChildren<Renderer>() : null;
            float width = renderer != null
                ? Mathf.Max(renderer.bounds.size.x, renderer.bounds.size.z)
                : consoleDieSpotRadius * 1.2f;
            return Mathf.Max(0.05f, width * 1.1f);
        }

        private static string DiePlaceKey(RuntimeConsoleInstance instance, ConsoleLayoutSlotData spot, int place) =>
            $"{instance.GetHashCode()}:{spot.Key}:{place}";

        // The place a die gets on an arrow: the one it was brought to if no other die has it, else the first free
        // one; -1 when the arrow is full.
        private int FreeDiePlace(RuntimeConsoleInstance instance, ConsoleLayoutSlotData spot, int wanted, TabletopObjectId dieId)
        {
            if (!DiePlaceTaken(instance, spot, wanted, dieId)) return wanted;
            int places = IsDiceSquare(spot) ? 1 : MaxDicePerArrow;
            for (int place = 0; place < places; place++)
            {
                if (!DiePlaceTaken(instance, spot, place, dieId)) return place;
            }

            return -1;
        }

        private bool DiePlaceTaken(RuntimeConsoleInstance instance, ConsoleLayoutSlotData spot, int place, TabletopObjectId dieId)
        {
            string key = DiePlaceKey(instance, spot, place);
            foreach (KeyValuePair<TabletopObjectId, string> pair in diceOnConsoleSpots)
            {
                if (pair.Key != dieId && pair.Value == key && Registry.TryGetDieView(pair.Key, out DieView other) && other != null)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// PAD-1 (owner, 2026-10-20): a controller card put into a Console slot says what it means on the player's
        /// controller pad (the Console's back): "X = Heavy Kick" (the ability card on the pad's X button) or
        /// "Right = 2d6 (4 + 3)" (the dice on the pad's Right arrow, which stay there). The pad is the same Console's
        /// back for the buttons, else the nearest Console showing its controller side. Never blocks play.
        /// </summary>
        internal void ShowControllerCardMeaning(IConsoleCardInteraction interaction)
        {
            if (!(interaction is ConsoleCardInserted)
                || runtimeUi == null
                || matchState == null
                || !ConsoleMatHasBackSide()
                || !TryGetCardLook(interaction.CardDefinitionId, out CardDefinition definition)
                || !definition.RepresentedControllerInput.HasValue)
            {
                return;
            }

            RuntimeConsoleInstance played = FindConsoleInstanceBySlot(interaction.SlotContainerId);
            if (played == null) return;
            ControllerInput input = definition.RepresentedControllerInput.Value;
            bool arrow = input == ControllerInput.Up || input == ControllerInput.Down
                || input == ControllerInput.Left || input == ControllerInput.Right;
            string text = arrow ? ArrowMeaning(played, input) : ButtonMeaning(played, input);
            if (!string.IsNullOrEmpty(text)) FeedbackLine(text, FeedbackSeverity.Info);
        }

        private string ButtonMeaning(RuntimeConsoleInstance played, ControllerInput input)
        {
            string key = "Btn" + input;
            string ability = ButtonAbilityName(played, key);
            if (ability == null)
            {
                RuntimeConsoleInstance pad = NearestPadConsole(played, true);
                if (pad != null) ability = ButtonAbilityName(pad, key);
            }

            return ability != null ? $"{input} = {ability}" : $"{input}: no ability on the controller pad yet.";
        }

        // The name of the card on a pad button of one Console, or null when the button is empty.
        private string ButtonAbilityName(RuntimeConsoleInstance instance, string key)
        {
            ConsoleLayoutData layout = GetConsoleLayout();
            for (int s = 0; s < instance.SlotViews.Length && s < layout.CardSlots.Count; s++)
            {
                ConsoleSlotView slotView = instance.SlotViews[s];
                if (slotView == null
                    || !slotView.IsBound
                    || !string.Equals(layout.CardSlots[s].Key, key, StringComparison.OrdinalIgnoreCase)
                    || !slotView.ContainerState.TryPeekTop(out TabletopObjectId cardId)
                    || !matchState.Cards.TryGetValue(cardId, out CardInstanceState card))
                {
                    continue;
                }

                return TryGetCardLook(card.BaseState.DefinitionId, out CardDefinition ability)
                    ? ability.DisplayName
                    : "a card";
            }

            return null;
        }

        private string ArrowMeaning(RuntimeConsoleInstance played, ControllerInput input)
        {
            ConsoleState playedState = ResolveConsoleState(played);
            RuntimeConsoleInstance pad = playedState != null && playedState.ShowsBack ? played : NearestPadConsole(played, false);
            if (pad == null) return $"{input}: no controller pad is showing (turn a Console over, or duplicate it).";
            string key = "Pad" + input;
            padDice.Clear();
            for (int d = 0; d < Registry.dieViews.Count && padDice.Count < MaxDicePerArrow; d++)
            {
                DieView dieView = Registry.dieViews[d];
                if (dieView != null
                    && dieView.DieState != null
                    && TryFindDieSpot(dieView, out RuntimeConsoleInstance instance, out ConsoleLayoutSlotData spot, out _, out _, out _)
                    && instance == pad
                    && string.Equals(spot.Key, key, StringComparison.OrdinalIgnoreCase))
                {
                    padDice.Add(dieView);
                }
            }

            if (padDice.Count == 0) return $"{input}: no dice on the arrow.";
            padText.Clear().Append(input).Append(" = ");
            bool sameSize = true;
            for (int i = 1; i < padDice.Count; i++) sameSize &= padDice[i].DieState.SideCount == padDice[0].DieState.SideCount;
            if (sameSize)
            {
                if (padDice.Count > 1) padText.Append(padDice.Count);
                padText.Append('d').Append(padDice[0].DieState.SideCount);
            }
            else
            {
                for (int i = 0; i < padDice.Count; i++)
                {
                    if (i > 0) padText.Append(" + ");
                    padText.Append('d').Append(padDice[i].DieState.SideCount);
                }
            }

            padText.Append(" (");
            for (int i = 0; i < padDice.Count; i++)
            {
                if (i > 0) padText.Append(" + ");
                padText.Append(padDice[i].DieState.CurrentValue);
            }

            padDice.Clear();
            return padText.Append(')').ToString();
        }

        // The nearest other Console showing its controller side (its back), or null.
        private RuntimeConsoleInstance NearestPadConsole(RuntimeConsoleInstance from, bool otherOnly)
        {
            RuntimeConsoleInstance best = null;
            float bestDistance = float.MaxValue;
            Vector3 origin = from.View.transform.position;
            for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
            {
                RuntimeConsoleInstance instance = Registry.runtimeConsoleInstances[i];
                ConsoleState console = ResolveConsoleState(instance);
                if (console == null
                    || !console.ShowsBack
                    || instance.View == null
                    || (otherOnly && instance == from))
                {
                    continue;
                }

                float distance = (instance.View.transform.position - origin).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = instance;
                }
            }

            return best;
        }

        // Owner, 2026-11-04: the 9 big squares beside the Console's screen (layout group "Grid") hold dice, for games
        // that keep dice as turns, counters or the like. The small squares around the screen (the tracks) hold tokens
        // for mana, health, stamina and other bars.
        internal const string DiceGridGroup = "Grid";

        private static bool IsDiceSquare(ConsoleLayoutSlotData slot) =>
            slot != null
            && slot.Kind == ConsoleLayoutSlotKind.Cube
            && string.Equals(slot.Group, DiceGridGroup, StringComparison.OrdinalIgnoreCase);

        private static bool IsTrackSquare(ConsoleLayoutSlotData slot) =>
            slot != null && slot.Kind == ConsoleLayoutSlotKind.Cube && !IsDiceSquare(slot);

        // A token at rest within reach of a track square of a Console showing its front is set on the square's centre.
        // Event-time only (after an accepted action); no allocation.
        private void CompleteConsoleTokenSnaps()
        {
            if (Registry.tokenViews.Count == 0 || Registry.runtimeConsoleInstances.Count == 0) return;
            ConsoleLayoutData layout = GetConsoleLayout();
            for (int t = 0; t < Registry.tokenViews.Count; t++)
            {
                TokenView token = Registry.tokenViews[t];
                if (token == null || !token.IsBound || token.BoundState == null) continue;
                TabletopObjectState state = token.BoundState;
                if (!state.ContainerId.IsEmpty
                    || state.IsUserLocked
                    || state.PhysicalState == null
                    || state.PhysicalState.Mode != PhysicalObjectMode.Sleeping
                    || (token.PhysicalObject != null && token.PhysicalObject.IsHeld))
                {
                    continue;
                }

                bool hasBody = token.PhysicalObject != null && token.PhysicalObject.Body != null;
                Vector3 at = hasBody ? token.PhysicalObject.Body.position : token.transform.position;
                Quaternion lying = hasBody ? token.PhysicalObject.Body.rotation : token.transform.rotation;
                bool found = false;
                Vector3 best = Vector3.zero;
                float bestDistance = float.MaxValue;
                float bestMatYaw = 0f;
                for (int i = 0; i < Registry.runtimeConsoleInstances.Count; i++)
                {
                    RuntimeConsoleInstance instance = Registry.runtimeConsoleInstances[i];
                    ConsoleState console = ResolveConsoleState(instance);
                    if (console == null || console.ShowsBack || instance.View == null || !instance.Root.activeInHierarchy) continue;
                    Transform mat = instance.View.transform;
                    float scale = Mathf.Abs(mat.lossyScale.x);
                    for (int s = 0; s < layout.Slots.Count; s++)
                    {
                        ConsoleLayoutSlotData slot = layout.Slots[s];
                        if (!IsTrackSquare(slot) || slot.Side == ConsoleMatSide.Back) continue;
                        Vector3 world = mat.TransformPoint(new Vector3(slot.X, 0f, slot.Z));
                        float dx = world.x - at.x;
                        float dz = world.z - at.z;
                        float distance = Mathf.Sqrt((dx * dx) + (dz * dz));
                        float reach = Mathf.Max(slot.FootprintWidth, slot.FootprintDepth) * scale * 0.75f;
                        if (distance <= reach && distance < bestDistance)
                        {
                            found = true;
                            best = world;
                            bestDistance = distance;
                            bestMatYaw = mat.eulerAngles.y;
                        }
                    }
                }

                if (!found) continue; // not near a square
                // Owner, 2026-12-23: the square token lies flat in its square, edges along the Console's. The move keeps
                // the body's turn, so a token that went to rest tipped (on another piece, or mid-rock) stayed on a slope.
                Vector3 facing = lying * Vector3.forward;
                float yaw = (facing.x * facing.x) + (facing.z * facing.z) > 1e-4f
                    ? Mathf.Atan2(facing.x, facing.z) * Mathf.Rad2Deg
                    : bestMatYaw;
                yaw = bestMatYaw + (Mathf.Round(Mathf.DeltaAngle(bestMatYaw, yaw) / 90f) * 90f);
                Quaternion square = Quaternion.Euler(0f, yaw, 0f);
                if (bestDistance < 0.01f && Quaternion.Angle(lying, square) < 1f) continue; // already on it
                TabletopPose pose = state.Pose;
                MoveLoosePiece(token, state, new TabletopPose(
                    coordinateConverter.ToTableCoordinate(best), pose.RotationDegrees, pose.Layer, pose.LocalOrder), square);
            }
        }

        private static string DescribeDieSpot(ConsoleLayoutSlotData spot)
        {
            if (IsDiceSquare(spot)) return "big square";
            switch (spot.Key)
            {
                case "PadUp": return "Up arrow";
                case "PadLeft": return "Left arrow";
                case "PadRight": return "Right arrow";
                case "PadDown": return "Down arrow";
                default: return spot.Key;
            }
        }
    }
}
