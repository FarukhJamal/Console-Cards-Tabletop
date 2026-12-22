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
using ConsoleCards.GameTemplates.Privacy;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityCamera = UnityEngine.Camera;
using static ConsoleCards.Presentation.Composition.TabletopComposition;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// Makes the pieces seen on the table from the catalog prefabs: cards, pawns, tokens, dice, decks, Consoles, token trays, stacks and the local hand plate.
    /// (R1c: moved out of TabletopComposition; the table reaches it as <c>Spawner</c> and it
    /// reaches the table through <c>host</c>.)
    /// </summary>
    internal sealed class PieceSpawner
    {
        private readonly TabletopComposition host;

        internal PieceSpawner(TabletopComposition host)
        {
            this.host = host;
        }

        // ---------- from TabletopComposition.Views.cs ----------


        // The local Hand from the catalog Hand entry, at the pose the scene Hand had (it lives in the camera tray;
        // the table plate stays hidden and is never a drop target).
        internal FixedContainerVisual CreateLocalHandVisual()
        {
            FixedContainerVisual visual = UnityEngine.Object.Instantiate(host.catalogHandPrefab);
            GameObject root = PrepareRuntimeRoot(visual.gameObject, "Local Hand");
            root.transform.SetPositionAndRotation(LocalHandRestPosition, Quaternion.identity);
            visual.ValidateReferences();
            host.ApplyFixedContainerVisualHide(visual, true);
            return visual;
        }

        // A card's length over its width (2.5 x 3.5"): a landscape card is that much wider and that much shorter.
        private const float LandscapeCardStretch = 1.4f;

        internal CardView CreateCardView(
            CardInstanceState card,
            string label,
            out TabletopSelectionVisual selectionVisual)
        {
            CardVisualReferences createdVisualReferences = UnityEngine.Object.Instantiate(host.catalogCardPrefab);
            GameObject clone = createdVisualReferences.gameObject;
            if (clone.scene != host.gameObject.scene)
            {
                SceneManager.MoveGameObjectToScene(clone, host.gameObject.scene);
            }

            // SEC-2 (security audit, 2026-11-05): named by id, not by its card name, so a face-down or hidden card's
            // name is not in the scene or the player log.
            clone.name = $"Card {card.BaseState.Id}";
            RuntimeCardInstance runtimeCardInstance = new RuntimeCardInstance(clone);
            host.Registry.runtimeCardInstances.Add(runtimeCardInstance);
            createdVisualReferences.ValidateReferences();
            CardView createdView = createdVisualReferences.CardView;
            selectionVisual = createdVisualReferences.SelectionVisual;
            runtimeCardInstance.SetReferences(createdView, selectionVisual, createdVisualReferences);
            selectionVisual.SetSelected(false);
            host.ApplySelectionHighlightHide(selectionVisual);
            ConfigureCardVisuals(createdVisualReferences, card, label);
            createdView.Bind(card, host.coordinateConverter);
            if (host.ActiveCartridge.IsBoardTile(card.BaseState.Id))
            {
                // CART-1b: the game may mark its board tiles. T-1 (owner, 2026-10-23): a floor tile is a full-size card
                // (2.5 x 3.5"), no longer drawn smaller.
                host.ActiveCartridge.OnBoardPieceViewCreated(card.BaseState.Id, createdVisualReferences);
            }

            else
            {
                // Hero/avatar-size card: wider and longer (model and click box), never taller, so the slot alone decides
                // its height on the Console; it fills the Console's screen (Main slot). Owner, 2026-10-23 ("squished"):
                // a card with a landscape picture (the Avatar cards' new art) is the same card lying on its side, so the
                // picture keeps its shape and stands upright.
                float size = host.CardSizeClassOf(card) == CardSizeClass.Large ? host.largeCardVisualScale : 1f;
                if (host.IsLandscapeCard(card.BaseState.DefinitionId))
                {
                    clone.transform.localScale = new Vector3(size * LandscapeCardStretch, 1f, size / LandscapeCardStretch);
                }
                else if (size != 1f)
                {
                    clone.transform.localScale = new Vector3(size, 1f, size);
                }
            }

            createdView.RecordAuthoredScale(); // TINY-CARD: the card's own size, kept whatever a tween leaves on it
            host.Registry.cardVisualReferences.Add(createdVisualReferences);
            return createdView;
        }

        internal PawnView CreatePawnView(
            PawnState pawn,
            out TabletopSelectionVisual selectionVisual)
        {
            PawnView createdView = UnityEngine.Object.Instantiate(PawnPrefabFor(pawn));
            GameObject root = PrepareRuntimeRoot(createdView.gameObject, "Game Pawn");
            selectionVisual = createdView.GetComponent<TabletopSelectionVisual>();
            ValidateRuntimeSelectionVisual(createdView, selectionVisual);
            selectionVisual.SetSelected(false);
            host.ApplySelectionHighlightHide(selectionVisual);
            createdView.Bind(pawn, host.coordinateConverter);
            host.ApplyPieceColour(createdView); // board 8: the Toolbox colour it was placed with
            host.Registry.runtimePawnInstances.Add(new RuntimeObjectInstance(root, createdView, selectionVisual));
            return createdView;
        }

        // PIECES-1 (owner, 2026-12-23: "we don't have pawns, we have meeples"): a seat's own piece in a game (Trap Floor)
        // is the wooden Console Cards meeple; a pawn placed from the Item Box stays the plain pawn. Only the look
        // differs: the piece is the same pawn underneath (rules, moves, online).
        private const string MeepleResourcePath = "Pieces/Meeple";
        private PawnView meeplePrefab;
        private bool meepleLooked;

        private PawnView PawnPrefabFor(PawnState pawn)
        {
            if (pawn == null || !IsSeatPawn(pawn.BaseState.Id)) return host.catalogPawnPrefab;
            if (!meepleLooked)
            {
                meepleLooked = true;
                meeplePrefab = Resources.Load<PawnView>(MeepleResourcePath);
                if (meeplePrefab == null)
                    Debug.LogWarning("[Pieces] No meeple model: run Console Cards > Pieces > Build Meeple, Pawn and Token Models.");
            }

            return meeplePrefab != null ? meeplePrefab : host.catalogPawnPrefab;
        }

        private bool IsSeatPawn(TabletopObjectId pawnId)
        {
            IReadOnlyList<CartridgeSeat> seats = host.TableSeats;
            for (int i = 0; i < seats.Count; i++)
            {
                if (seats[i].PawnId == pawnId) return true;
            }

            return false;
        }

        internal void ConfigureOfficialPawnPresentation()
        {
            ClearOfficialPawnPresentation();
            // CART-1b: each seat's own pawn. P7 (s155): a private guest's scene has no cartridge seats; its public table
            // template (the host's layout) names each seat's pawn and place, so its pawns get their seats' colours too.
            // Live finding (2026-11-08): a guest's scene can still hold its own cartridge's seats (its own pawn ids,
            // not the host's), so every pawn there kept the default colour. A private guest takes the host's layout.
            List<(TabletopObjectId PawnId, int LayoutSeatIndex)> seats = new List<(TabletopObjectId, int)>();
            if (host.privateViewActive && host.privateViewLayout != null)
            {
                foreach (var layoutSeat in host.privateViewLayout.Seats)
                    if (!layoutSeat.Pawn.IsEmpty && host.matchState != null && host.matchState.Pawns.ContainsKey(layoutSeat.Pawn))
                        seats.Add((layoutSeat.Pawn, layoutSeat.LayoutSeatIndex));
            }
            else
            {
                foreach (CartridgeSeat seat in host.ActiveCartridge.Seats) seats.Add((seat.PawnId, seat.LayoutSeatIndex));
            }
            for (int playerIndex = 0; playerIndex < seats.Count; playerIndex++)
            {
                var player = seats[playerIndex];
                if (player.PawnId.IsEmpty) continue; // a game without pawns
                int playerNumber = player.LayoutSeatIndex + 1;
                PawnView officialView = null;
                for (int viewIndex = 0; viewIndex < host.Registry.pawnViews.Count; viewIndex++)
                {
                    PawnView candidate = host.Registry.pawnViews[viewIndex];
                    if (candidate != null && candidate.IsBound && candidate.ObjectId == player.PawnId)
                    {
                        officialView = candidate;
                        break;
                    }
                }

                if (officialView == null)
                {
                    throw new InvalidOperationException("A seat's official pawn has no bound Presentation View.");
                }

                Color playerColor = PlayerSeatColor(player.LayoutSeatIndex);
                Renderer[] renderers = officialView.GetComponentsInChildren<Renderer>(true);
                for (int rendererIndex = 0; rendererIndex < renderers.Length; rendererIndex++)
                {
                    Renderer renderer = renderers[rendererIndex];
                    if (renderer == null || !renderer.gameObject.name.StartsWith("Pawn", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    MaterialPropertyBlock properties = new MaterialPropertyBlock();
                    renderer.GetPropertyBlock(properties);
                    properties.SetColor("_BaseColor", playerColor);
                    properties.SetColor("_Color", playerColor);
                    renderer.SetPropertyBlock(properties);
                    officialPawnRenderers.Add(renderer);
                }

                GameObject labelRoot = new GameObject($"P{playerNumber} Pawn Label");
                labelRoot.layer = officialView.gameObject.layer;
                labelRoot.transform.SetParent(officialView.transform, false);
                labelRoot.transform.localPosition = new Vector3(0f, 1.02f, 0f);
                labelRoot.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
                labelRoot.transform.localScale = Vector3.one * 0.45f;
                TextMesh label = labelRoot.AddComponent<TextMesh>();
                ConfigureWorldLabel(label, $"P{playerNumber}", 0.16f, 64);
                UprightForViewer.Keep(label); // designer note 02
                host.ApplyLabelRendererHide(label, TableVisualHide.PawnOwnerLabel);
                officialPawnLabels.Add(labelRoot);
            }
        }

        internal void ClearOfficialPawnPresentation()
        {
            for (int i = 0; i < officialPawnRenderers.Count; i++)
            {
                Renderer renderer = officialPawnRenderers[i];
                if (renderer != null)
                {
                    renderer.SetPropertyBlock(null);
                }
            }

            officialPawnRenderers.Clear();
            while (officialPawnLabels.Count > 0)
            {
                int lastIndex = officialPawnLabels.Count - 1;
                GameObject labelRoot = officialPawnLabels[lastIndex];
                officialPawnLabels.RemoveAt(lastIndex);
                host.DestroyRuntimeOwnedGameObject(labelRoot);
            }
        }

        internal TokenView CreateTokenView(
            TokenState token,
            out TabletopSelectionVisual selectionVisual,
            float visualScale)
        {
            TokenView createdView = UnityEngine.Object.Instantiate(host.catalogTokenPrefab);
            GameObject root = PrepareRuntimeRoot(createdView.gameObject, "Token");
            selectionVisual = createdView.GetComponent<TabletopSelectionVisual>();
            ValidateRuntimeSelectionVisual(createdView, selectionVisual);
            selectionVisual.SetSelected(false);
            host.ApplySelectionHighlightHide(selectionVisual);
            createdView.Bind(token, host.coordinateConverter);
            createdView.transform.localScale = Vector3.one * visualScale;
            FitTokenToConsoleSquare(createdView); // owner, 2026-11-05: every token is the box's size
            host.ApplyPieceColour(createdView);
            host.Registry.runtimeTokenInstances.Add(new RuntimeObjectInstance(root, createdView, selectionVisual));
            return createdView;
        }

        // Owner, 2026-11-05 ("the sizes will be the same" as the Console's squares): a token fits one small square of
        // the Console (mana, health, stamina rows) with a little room, however it was made (table, Toolbox, saved
        // game). PIECES-1 (owner, 2026-12-23): a square base-box tile with rounded corners that fills the square.
        private const float ConsoleSmallSquareSize = 0.204f; // layout units (TopTrack / BottomTrack squares)
        private const float TokenSquareFraction = 0.9f; // owner, 2026-12-23: the square token fills its square
        private const float TokenPrefabWidth = 0.6f; // the prefab's visual counter at scale 1
        private const float TokenHeightFraction = 0.22f; // of its width
        private const float TokenChipModelHeight = 0.08f; // the tile model's own thickness (0.6 across)

        private void FitTokenToConsoleSquare(TokenView view)
        {
            float matScale = host.catalogConsolePrefab != null
                ? Mathf.Abs(host.catalogConsolePrefab.transform.localScale.x)
                : 1f;
            if (matScale <= 0f) matScale = 1f;
            float width = ConsoleSmallSquareSize * matScale * TokenSquareFraction;
            view.transform.localScale = Vector3.one * (width / TokenPrefabWidth);
            float height = TokenPrefabWidth * TokenHeightFraction;
            Transform chip = view.transform.Find("VisualRoot/TokenChip");
            if (chip != null)
            {
                chip.localScale = new Vector3(1f, height / TokenChipModelHeight, 1f);
                chip.localPosition = Vector3.zero;
            }

            BoxCollider box = view.GetComponent<BoxCollider>();
            if (box != null)
            {
                box.size = new Vector3(TokenPrefabWidth * 1.04f, height, TokenPrefabWidth * 1.04f);
                box.center = new Vector3(0f, height * 0.5f, 0f);
            }
        }

        internal RuntimeTokenContainerInstance CreateTokenContainerInstance(
            string name,
            ContainerId containerId,
            TabletopPose pose,
            string displayLabel,
            float width,
            float depth,
            int columnCount,
            double columnSpacing,
            double rowSpacing,
            Color color)
        {
            GameObject root = PrepareRuntimeRoot(new GameObject(name), name);
            root.layer = host.catalogTokenPrefab.gameObject.layer;
            TokenContainerView view = root.AddComponent<TokenContainerView>();
            TabletopTokenContainerDropTarget dropTarget =
                root.AddComponent<TabletopTokenContainerDropTarget>();

            GameObject boundary = GameObject.CreatePrimitive(PrimitiveType.Cube);
            if (boundary.scene != host.gameObject.scene)
            {
                SceneManager.MoveGameObjectToScene(boundary, host.gameObject.scene);
            }

            boundary.name = "Coin Area";
            boundary.layer = root.layer;
            boundary.transform.SetParent(root.transform, false);
            boundary.transform.localPosition = new Vector3(0f, 0.0125f, 0f);
            boundary.transform.localScale = new Vector3(width, 0.025f, depth);
            Renderer renderer = boundary.GetComponent<Renderer>();
            renderer.sharedMaterial = host.catalogHandPrefab.FeedbackRenderer.sharedMaterial;
            MaterialPropertyBlock properties = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(properties);
            Color areaColor = new Color(color.r * 0.55f, color.g * 0.55f, color.b * 0.55f, 1f);
            properties.SetColor("_BaseColor", areaColor);
            properties.SetColor("_Color", areaColor);
            properties.SetFloat("_Metallic", 0f);
            properties.SetFloat("_Smoothness", 0.08f);
            renderer.SetPropertyBlock(properties);

            BoxCollider targetCollider = boundary.GetComponent<BoxCollider>();
            targetCollider.enabled = false;
            dropTarget.enabled = false;

            GameObject labelRoot = new GameObject("Coin Count Label");
            labelRoot.layer = root.layer;
            labelRoot.transform.SetParent(root.transform, false);
            labelRoot.transform.localPosition = new Vector3(0f, 0.065f, -(depth * 0.5f) - 0.24f);
            labelRoot.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            labelRoot.transform.localScale = Vector3.one * 0.34f;
            TextMesh label = labelRoot.AddComponent<TextMesh>();
            ConfigureWorldLabel(
                label,
                displayLabel,
                CoinAreaLabelCharacterSize,
                CoinAreaLabelFontSize);
            UprightForViewer.Keep(label); // designer note 02
            view.Configure(label);

            host.ApplyAuthoredPose(root.transform, pose);
            return new RuntimeTokenContainerInstance(
                root,
                view,
                dropTarget,
                targetCollider,
                containerId,
                pose,
                displayLabel,
                columnCount,
                columnSpacing,
                rowSpacing);
        }

        internal DieView CreateDieView(
            DieState die,
            string name,
            out TabletopSelectionVisual selectionVisual)
        {
            DieView createdView = UnityEngine.Object.Instantiate(host.catalogDiePrefab);
            GameObject root = PrepareRuntimeRoot(createdView.gameObject, name);
            ConfigureWorldLabel(createdView.ResultLabel, createdView.ResultLabel.text, 0.18f, 64);
            host.ApplyLabelRendererHide(createdView.ResultLabel, TableVisualHide.DieResultLabel);
            selectionVisual = createdView.GetComponent<TabletopSelectionVisual>();
            ValidateRuntimeSelectionVisual(createdView, selectionVisual);
            selectionVisual.SetSelected(false);
            host.ApplySelectionHighlightHide(selectionVisual);
            createdView.Bind(die, host.coordinateConverter);
            host.ApplyPieceColour(createdView);
            host.Registry.runtimeDieInstances.Add(new RuntimeObjectInstance(root, createdView, selectionVisual));
            return createdView;
        }

        internal RuntimeDeckInstance CreateRuntimeDeckInstance(
            string name,
            string displayLabel,
            ContainerId containerId,
            bool labelIsDecoration)
        {
            FixedContainerVisual visual = UnityEngine.Object.Instantiate(host.catalogDeckPrefab);
            GameObject root = PrepareRuntimeRoot(visual.gameObject, name);
            visual.ValidateReferences();
            DeckView view = visual.GetView<DeckView>();
            ConfigureContainerLabel(visual.Label, displayLabel);
            UprightForViewer.Keep(visual.Label); // designer note 02: the card zones' labels face the camera
            visual.DropTarget.ClearConfiguration();
            visual.DropTarget.enabled = false;
            visual.TargetCollider.enabled = false;
            visual.ClearFeedback();
            host.ApplyFixedContainerVisualHide(visual, labelIsDecoration);
            return new RuntimeDeckInstance(root, visual, view, containerId);
        }

        internal RuntimeConsoleInstance CreateRuntimeConsoleInstance(
            string name,
            int layoutSeatIndex,
            SeatId seatId)
        {
            ConsoleView view = UnityEngine.Object.Instantiate(host.catalogConsolePrefab);
            GameObject root = PrepareRuntimeRoot(view.gameObject, name);
            // PRIVACY-SCENE-2: a private view has no Player Layout object; its seats come from the public table template.
            if (!host.privateViewActive && !host.playerLayout.TryGetSeat(layoutSeatIndex, out _))
            {
                throw new InvalidOperationException("A game Console references a missing Player Layout Seat.");
            }

            SeatState seat = host.matchState.GetSeat(seatId);
            host.ApplyConsolePose(
                root.transform,
                seat.ConsolePose,
                seat.ConsoleSurfaceHeight);
            ConsoleSlotView[] slotViews = view.GetComponentsInChildren<ConsoleSlotView>(true);
            Array.Sort(slotViews, (left, right) => left.transform.GetSiblingIndex().CompareTo(right.transform.GetSiblingIndex()));
            SelectConsoleSlots(
                slotViews,
                seat.Console.SlotCount,
                "Runtime Console Slot visual",
                out ConsoleSlotView[] activeSlotViews,
                out ConsoleSlotVisual[] slotVisuals);

            return new RuntimeConsoleInstance(root, view, layoutSeatIndex, activeSlotViews, slotVisuals);
        }

        internal RuntimeConsoleInstance CreateRuntimeConsoleInstance(
            string name,
            PlacedConsoleState placedConsole)
        {
            ConsoleView view = UnityEngine.Object.Instantiate(host.catalogConsolePrefab);
            GameObject root = PrepareRuntimeRoot(view.gameObject, name);
            host.ApplyConsolePose(root.transform, placedConsole.Pose, placedConsole.SurfaceHeight);
            ConsoleSlotView[] slotViews = view.GetComponentsInChildren<ConsoleSlotView>(true);
            Array.Sort(
                slotViews,
                (left, right) => left.transform.GetSiblingIndex().CompareTo(right.transform.GetSiblingIndex()));
            SelectConsoleSlots(
                slotViews,
                placedConsole.Console.SlotCount,
                "Runtime freeform Console Slot visual",
                out ConsoleSlotView[] visibleSlotViews,
                out ConsoleSlotVisual[] slotVisuals);

            return new RuntimeConsoleInstance(
                root,
                view,
                -1,
                visibleSlotViews,
                slotVisuals,
                placedConsole.Id);
        }

        // Binds every authored Slot in authored order. Every Console Slot is always usable, so a count
        // mismatch is a data error, never a reason to hide Slots. Presentation-only.
        internal static void SelectConsoleSlots(
            ConsoleSlotView[] orderedSlotViews,
            int requiredCount,
            string visualLabel,
            out ConsoleSlotView[] activeSlotViews,
            out ConsoleSlotVisual[] activeSlotVisuals)
        {
            if (orderedSlotViews.Length != requiredCount)
            {
                throw new InvalidOperationException(
                    $"The Console prefab has {orderedSlotViews.Length} authored Slots; its Console state needs {requiredCount}.");
            }

            activeSlotViews = new ConsoleSlotView[requiredCount];
            activeSlotVisuals = new ConsoleSlotVisual[requiredCount];
            for (int i = 0; i < requiredCount; i++)
            {
                activeSlotVisuals[i] = orderedSlotViews[i].GetComponent<ConsoleSlotVisual>();
                RequireReference(activeSlotVisuals[i], $"{visualLabel} {i}");
                activeSlotVisuals[i].ValidateReferences();
                activeSlotViews[i] = orderedSlotViews[i];
            }
        }

        internal GameObject PrepareRuntimeRoot(GameObject root, string name)
        {
            if (root.scene != host.gameObject.scene)
            {
                SceneManager.MoveGameObjectToScene(root, host.gameObject.scene);
            }

            root.name = name;
            return root;
        }

        internal static void ValidateRuntimeSelectionVisual(
            TabletopObjectView view,
            TabletopSelectionVisual selectionVisual)
        {
            if (selectionVisual == null
                || !selectionVisual.IsConfigured
                || !ReferenceEquals(selectionVisual.ObjectView, view))
            {
                throw new InvalidOperationException("A runtime Tabletop Object prefab has invalid selection references.");
            }
        }

        internal void ConfigureCardVisuals(
            CardVisualReferences visualReferences,
            CardInstanceState card,
            string label)
        {
            visualReferences.AlignFaceLabelsToSurface(host.tabletopLocalOrderHeight);
            // PRIVACY-SCENE (s146): a card this computer may not identify is drawn on its own path, never as a missing
            // definition: no face art is looked up, no name is written, the game's card back is shown.
            if (card.BaseState.DefinitionId.Equals(RecipientSnapshotProjection.HiddenDefinition))
            {
                ConfigureHiddenCardVisuals(visualReferences, card);
                return;
            }

            bool isButtonCard = host.IsButtonCard(card);
            bool isBoardPiece = host.ActiveCartridge.IsBoardTile(card.BaseState.Id); // also a lifted collapsed tile
            Color frontColor = isButtonCard
                ? new Color(0.58f, 0.88f, 0.82f)
                : new Color(0.95f, 0.88f, 0.42f);
            string frontLabel = label;
            string backLabel = visualReferences.BackLabel.text;
            bool backLabelIsPlaceholder = true;
            Color backColor = new Color(0.10f, 0.19f, 0.42f);
            Texture2D frontArtwork = null;
            Texture2D backArtwork = null;
            // C3c: real cards look right on any table (a box tile on an Empty Table), not only in their game.
            if (host.TryGetCardLook(card.BaseState.DefinitionId, out CardDefinition authoredDefinition))
            {
                frontLabel = authoredDefinition.DisplayName;
                frontArtwork = host.FrontArt(authoredDefinition);
                backArtwork = host.BackArt(authoredDefinition);
            }
            else if (host.TryGetAvatarLook(card.BaseState.DefinitionId, out AvatarDefinition avatarDefinition))
            {
                frontLabel = avatarDefinition.DisplayName;
                frontArtwork = host.AvatarArt(avatarDefinition);
            }
            else if (host.privateViewActive && !host.ActiveCartridge.IsBoardTile(card.BaseState.Id))
            {
                // PRIVACY-SCENE diagnostics (case 2): an identity was sent but this computer has no such card.
                host.privateViewDiagnostics.Note(host.privateViewDiagnostics.MissingDefinition, card.BaseState.Id);
                Debug.LogError($"[PrivateView] Card {card.BaseState.Id} has definition {card.BaseState.DefinitionId}, which this computer does not know: drawn with the plain fallback. Not a hidden card.");
            }

            if (host.privateViewActive && authoredDefinition != null && frontArtwork == null)
            {
                host.privateViewDiagnostics.Note(host.privateViewDiagnostics.MissingFrontArt, card.BaseState.Id); // case 3: the card is known, its picture is not
                Debug.LogWarning($"[PrivateView] Card {card.BaseState.Id} ({authoredDefinition.DisplayName}) has no front picture here.");
            }
            else if (host.privateViewActive && (authoredDefinition != null || frontArtwork != null)) host.privateViewDiagnostics.Note(host.privateViewDiagnostics.PublicFaces, card.BaseState.Id);
            if (isBoardPiece)
            {
                // CART-1b: the game draws its own board tiles (their face, back, labels and art).
                CardLook look = new CardLook
                {
                    FrontColor = frontColor,
                    BackColor = backColor,
                    FrontLabel = frontLabel,
                    BackLabel = backLabel,
                    BackLabelIsPlaceholder = backLabelIsPlaceholder,
                    FrontArtwork = frontArtwork,
                    BackArtwork = backArtwork,
                };
                host.ActiveCartridge.StyleBoardPiece(card, ref look);
                frontColor = look.FrontColor;
                backColor = look.BackColor;
                frontLabel = look.FrontLabel;
                backLabel = look.BackLabel;
                backLabelIsPlaceholder = look.BackLabelIsPlaceholder;
                frontArtwork = look.FrontArtwork;
                backArtwork = look.BackArtwork;
            }

            // No art (including a hole) puts the plate back on its plain material.
            host.ApplyCardArtwork(visualReferences.FaceUpRenderer, frontArtwork);
            host.ApplyCardArtwork(visualReferences.FaceDownRenderer, backArtwork);
            host.ApplySuppliedModelArtwork(
                visualReferences,
                frontArtwork,
                backArtwork,
                frontArtwork != null ? Color.white : frontColor,
                backArtwork != null ? Color.white : backColor);

            // Art carries its own colours, so the tint stays white wherever art is shown.
            ApplyCardColor(
                visualReferences.FaceUpRenderer,
                frontArtwork != null ? Color.white : frontColor);
            ApplyCardColor(visualReferences.FaceDownRenderer, backArtwork != null ? Color.white : backColor);
            ConfigureWorldLabel(
                visualReferences.FrontLabel,
                frontLabel,
                isBoardPiece
                    ? BoardTileLabelCharacterSize
                    : CardLabelCharacterSize,
                CardLabelFontSize);
            ConfigureWorldLabel(
                visualReferences.BackLabel,
                backLabel,
                CardBackLabelCharacterSize,
                CardLabelFontSize);
            visualReferences.SetBackLabelHidden(
                backLabelIsPlaceholder && host.HidesTableVisual(TableVisualHide.CardPlaceholderLabels));
            TableVisualHide faceLabelPart = backLabelIsPlaceholder
                ? TableVisualHide.CardFaceLabels
                : TableVisualHide.None; // collapsed floor card: HOLE (x,y) stays visible on both sides
            host.ApplyLabelRendererHide(visualReferences.FrontLabel, faceLabelPart);
            host.ApplyLabelRendererHide(visualReferences.BackLabel, faceLabelPart);
            if (frontArtwork != null)
            {
                SetLabelRendererVisible(visualReferences.FrontLabel, false);
            }

            if (backArtwork != null)
            {
                SetLabelRendererVisible(visualReferences.BackLabel, false);
            }

            // ICON-1, FRAME-1: the game's frame on the card front, with a tab and symbol at each icon place.
            host.ApplyCardIcons(visualReferences, isBoardPiece ? null : authoredDefinition, card.BaseState.DefinitionId);
        }

        private static readonly Color HiddenFaceColor = new Color(0.16f, 0.16f, 0.18f);
        private static readonly Color HiddenBackColor = new Color(0.32f, 0.12f, 0.36f); // never the legacy fallback blue

        // PRIVACY-SCENE (s146): the deliberate look of a hidden card (case 1). The back is the game's own card-back
        // picture (public content); without one it is a named error, not the plain fallback.
        private void ConfigureHiddenCardVisuals(CardVisualReferences visualReferences, CardInstanceState card)
        {
            Texture2D back = host.privateViewCardBack;
            if (back == null) Debug.LogError($"[PrivateView] No card-back picture for hidden card {card.BaseState.Id}: shown in the hidden-card colour.");
            host.ApplyCardArtwork(visualReferences.FaceUpRenderer, null);
            host.ApplyCardArtwork(visualReferences.FaceDownRenderer, back);
            host.ApplySuppliedModelArtwork(visualReferences, null, back, HiddenFaceColor, back != null ? Color.white : HiddenBackColor);
            ApplyCardColor(visualReferences.FaceUpRenderer, HiddenFaceColor);
            ApplyCardColor(visualReferences.FaceDownRenderer, back != null ? Color.white : HiddenBackColor);
            ConfigureWorldLabel(visualReferences.FrontLabel, string.Empty, CardLabelCharacterSize, CardLabelFontSize);
            ConfigureWorldLabel(visualReferences.BackLabel, string.Empty, CardBackLabelCharacterSize, CardLabelFontSize);
            SetLabelRendererVisible(visualReferences.FrontLabel, false);
            SetLabelRendererVisible(visualReferences.BackLabel, false);
            host.ApplyCardIcons(visualReferences, null, card.BaseState.DefinitionId);
            host.privateViewDiagnostics.Note(host.privateViewDiagnostics.HiddenBacks, card.BaseState.Id);
        }

        internal static void SetLabelRendererVisible(TextMesh label, bool visible)
        {
            Renderer labelRenderer = label != null ? label.GetComponent<Renderer>() : null;
            if (labelRenderer != null)
            {
                labelRenderer.enabled = visible;
            }
        }

        // Every Stack (template, Toolbox or Split) is the catalog's Stack pile in its bay; pileStyle null uses
        // the kind default (no mark).
        internal StackRuntimeView CreateStackRuntimeView(
            string name,
            ContainerState container,
            ContainerPlacementState placement,
            bool labelIsDecoration,
            GameTemplatePileStyle pileStyle = null)
        {
            FixedContainerVisual visual = UnityEngine.Object.Instantiate(host.catalogStackPrefab);
            GameObject root = visual.gameObject;
            if (root.scene != host.gameObject.scene)
            {
                SceneManager.MoveGameObjectToScene(root, host.gameObject.scene);
            }

            root.name = name;
            host.Registry.runtimeOwnedStackRoots.Add(root);

            visual.ValidateReferences();
            StackView view = visual.GetView<StackView>();
            ConfigureContainerLabel(visual.Label, name);
            UprightForViewer.Keep(visual.Label); // designer note 02
            GameTemplatePileStyle style = pileStyle ?? GameTemplatePileStyle.DefaultFor(container.Kind);
            view.ConfigureTableRest(true, style.MaximumPileHeight);

            view.Bind(container, placement, visual.LayoutAnchor, host.coordinateConverter, host.Registry.cardViews);
            StackRuntimeView stackRuntimeView = new StackRuntimeView(
                StackViewOwnership.RuntimeOwned,
                root,
                visual,
                view,
                container,
                placement,
                visual.DropTarget);
            host.ConfigureFixedContainer(visual, view);
            host.ApplyFixedContainerVisualHide(visual, labelIsDecoration);
            host.ConfigurePileBay(visual, style, container.OwnerSeatId);
            return stackRuntimeView;
        }

        internal ContainerId CreateDeterministicDynamicStackId(int sequence)
        {
            byte[] bytes = host.localSeatId.Value.ToByteArray();
            bytes[0] = (byte)(bytes[0] ^ 0x5a);
            bytes[1] = (byte)(bytes[1] ^ sequence);
            bytes[2] = (byte)(bytes[2] ^ (sequence >> 8));
            return new ContainerId(new Guid(bytes));
        }
        // ---------- from TabletopComposition.cs ----------

        internal const float BoardTileLabelCharacterSize = 0.16f;
        internal static readonly Vector3 LocalHandRestPosition = new Vector3(0f, 0f, -1.86f);
        internal readonly List<GameObject> officialPawnLabels = new List<GameObject>();
        internal readonly List<Renderer> officialPawnRenderers = new List<Renderer>();
    }
}
