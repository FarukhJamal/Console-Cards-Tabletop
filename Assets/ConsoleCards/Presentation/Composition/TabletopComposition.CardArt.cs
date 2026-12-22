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
    /// <summary>Card art, card looks, labels and art materials. (R1a: moved here unchanged from TabletopComposition.cs.)</summary>
    public sealed partial class TabletopComposition
    {
        // ---------- A2: art by key ----------

        private Texture2D Art(string key, Texture2D builtIn)
        {
            if (PlayerLibrary.IsLibraryArtKey(key)) // doc 63: "Your cards" pictures come from the library
            {
                EnsureLibraryLook();
                if (libraryArt != null) return libraryArt.Resolve(key, builtIn);
            }

            EnsureContentArt();
            return contentArt.Resolve(key, builtIn);
        }

        // A card with no front art of its own (built-in, a pack or your picture) shows its stand-in front, when one was
        // made (Console Cards > Content > Create Stand-in Card Fronts; owner 2026-10-20).
        internal Texture2D FrontArt(CardDefinition definition)
        {
            if (definition == null) return null;
            Texture2D stageArt = StageFrontArt(definition.StableId); // STAGES-1: this stage's picture for the card
            if (stageArt != null) return stageArt;
            Texture2D art = Art(definition.FrontArtworkReference, definition.FrontArtwork);
            return art != null ? art : StandInCardFronts.FrontFor(definition.StableId);
        }

        // At a Trap Floor table every card of the game shares the board back (owner, 2026-11-04).
        internal Texture2D BackArt(CardDefinition definition)
        {
            if (definition == null) return null;
            if (trapFloorTemplate != null)
            {
                Texture2D shared = CurrentBoardCardBack();
                if (shared != null) return shared;
            }

            return Art(definition.BackArtworkReference, definition.BackArtwork);
        }

        internal Texture2D AvatarArt(AvatarDefinition avatar) =>
            avatar == null ? null : Art(avatar.ArtworkReference, avatar.Artwork);

        // BOARD-1: a game's playmat picture (its built-in art, or a pack's or your picture with the same key).
        internal Texture2D BoardMatArt(GameDefinition game) =>
            game == null ? null : Art(game.BoardMatPictureReference, game.BoardMatPicture);

        // Owner, 2026-10-23 ("the avatar cards look squished"): a card whose front picture is wider than tall is a
        // landscape card. It is drawn wide with its picture upright, and a landscape Console slot does not turn it again.
        // Worked out once per card kind.
        private readonly Dictionary<ObjectDefinitionId, bool> landscapeCards = new Dictionary<ObjectDefinitionId, bool>();

        internal bool IsLandscapeCard(ObjectDefinitionId definitionId)
        {
            if (landscapeCards.TryGetValue(definitionId, out bool landscape)) return landscape;
            Texture2D art = TryGetCardLook(definitionId, out CardDefinition definition)
                ? FrontArt(definition)
                : TryGetAvatarLook(definitionId, out AvatarDefinition avatar) ? AvatarArt(avatar) : null;
            landscape = art != null && art.width > art.height;
            landscapeCards[definitionId] = landscape;
            return landscape;
        }

        // The player profile (doc 28): the one used last, or a new "Player 1". Choosing another profile comes with the
        // profile screen; until then the stores are made once for this profile.
        internal ProfileService EnsureProfile()
        {
            if (profiles == null) profiles = ProfileService.CreateDefault();
            profiles.EnsureActive();
            return profiles;
        }

        // The content service for this table's game: built-in art, the active pack and your pictures (A2–A4).
        internal void EnsureContentArt()
        {
            if (contentArt == null)
            {
                contentArt = new ContentArtService(ContentPackStore.ForCards(EnsureProfile()));
                contentArt.Library.Changed += HandleArtChanged;
                contentArt.Library.TextureReleased += HandleArtTextureReleased;
            }

            if (!contentArt.HasGame && TableGame != null)
            {
                contentArt.UseGame(TableGame);
            }
        }

        // A picture changed: re-apply art on every card in place (no table rebuild).
        private void HandleArtChanged(string key)
        {
            RefreshAllCardArt();
        }

        private void RefreshAllCardArt()
        {
            if (!IsInitialized || matchState == null || artRefreshing) return;
            artRefreshing = true;
            try
            {
                for (int i = 0; i < Registry.cardVisualReferences.Count; i++)
                {
                    CardVisualReferences references = Registry.cardVisualReferences[i];
                    CardView view = references != null ? references.CardView : null;
                    if (view == null || !view.IsBound || view.CardState == null) continue;
                    Spawner.ConfigureCardVisuals(references, view.CardState, ResolveCardLabel(view.CardState));
                    references.SetCardContentVisible(ShouldShowCardContent(view.CardState));
                }
            }
            finally
            {
                artRefreshing = false;
            }
        }

        // ---------- Card Art panel (doc 24, A3/A4) ----------

        internal void OpenCardArtPanel()
        {
            // Audit C-5 (owner, 2026-11-14): nothing changes the online game while it is played. A picture chosen here
            // shows at once on this computer only, so it waits for the next table (the card editor saves for it).
            if (IsOnlineTable)
            {
                ShowNotice("Card pictures can't change during an online game. Change them in the card editor; the host's pictures are used from the next table.");
                return;
            }

            if (ContentPackStore.InSomeoneElsesRoom)
            {
                ShowNotice(ContentIO.ReadOnlyMessage); // NO-KEEP (owner, 2026-11-27): the panel would change the host's copy
                return;
            }

            EnsureContentArt();
            if (!contentArt.HasGame)
            {
                ShowMessage("This table has no card art to change.");
                return;
            }

            ShowCardArtPanel(string.Empty);
        }

        private void ShowCardArtPanel(string status)
        {
            if (runtimeUi == null || contentArt == null) return;
            IReadOnlyList<ContentArtEntry> entries = contentArt.Entries;
            List<ContentArtRowModel> rows = new List<ContentArtRowModel>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
            {
                ContentArtEntry entry = entries[i];
                rows.Add(new ContentArtRowModel(
                    entry.Key,
                    entry.Label,
                    contentArt.SourceText(entry.Key),
                    contentArt.Resolve(entry.Key, entry.BuiltIn),
                    contentArt.HasUpload(entry.Key)));
            }

            string text = status;
            if (string.IsNullOrEmpty(text))
            {
                text = entries.Count == 0
                    ? "No pictures have art keys yet: run Console Cards > Content > Fill Missing Art Keys."
                    : PictureFilePicker.IsAvailable
                        ? "Choose a picture for any card. Your pictures are saved in your profile."
                        : $"Choosing pictures is not available here. Packs go in {contentArt.Store.PacksFolder(contentArt.GameId)}.";
            }

            if (cardArtActions == null)
            {
                cardArtActions = new ContentArtPanelActions
                {
                    CyclePack = CycleArtPack,
                    OpenFolder = OpenArtPacksFolder,
                    Reload = ReloadContent,
                    ChoosePicture = ChooseOwnPicture,
                    ResetPicture = ResetOwnPicture,
                    Close = GameSelectPanel.CloseCardArtPanel,
                };
            }

            if (!runtimeUi.ShowContentArtPanel(
                    new ContentArtPanelModel(contentArt.ActivePackName, contentArt.Packs.Count, text, rows,
                        PictureFilePicker.IsAvailable),
                    cardArtActions))
            {
                ShowMessage("The Card Art panel is missing: run Console Cards > UI > Create Missing Gameplay UI Prefabs.");
            }
        }

        private void CycleArtPack(int step)
        {
            contentArt.ActivatePack(contentArt.NeighbourPackId(step), out string message);
            ShowMessage(message);
            ShowCardArtPanel(message);
        }

        private void OpenArtPacksFolder()
        {
            string folder = contentArt.Store.PacksFolder(contentArt.GameId);
            if (contentArt.Store.IsRoom) // NO-KEEP: the host's content is in memory; there is no folder to open or fill
            {
                ShowCardArtPanel(ContentIO.ReadOnlyMessage);
                return;
            }

            try
            {
                System.IO.Directory.CreateDirectory(folder);
                UnityEngine.Application.OpenURL(new Uri(folder).AbsoluteUri);
                ShowCardArtPanel($"Packs folder: {folder}. Put a pack folder there, then press Reload.");
            }
            catch (Exception exception)
            {
                ShowCardArtPanel($"Could not open {folder}: {exception.Message}");
            }
        }

        private void ReloadContent()
        {
            contentArt.ReloadFromDisk();
            int packs = contentArt.Packs.Count;
            ShowCardArtPanel($"Found {packs} pack{(packs == 1 ? string.Empty : "s")}. Active: {contentArt.ActivePackName}.");
        }

        private void ChooseOwnPicture(string key)
        {
            if (!PictureFilePicker.TryPick("Choose a picture (PNG or JPG)", out string path))
            {
                return;
            }

            contentArt.SetUpload(key, path, out string message);
            ShowMessage(message);
            ShowCardArtPanel(message);
        }

        private void ResetOwnPicture(string key)
        {
            contentArt.RemoveUpload(key, out string message);
            ShowMessage(message);
            ShowCardArtPanel(message);
        }

        // A texture the library loaded is about to be destroyed: drop the card materials built from it.
        private void HandleArtTextureReleased(Texture2D texture)
        {
            List<(Material, Texture2D)> stale = null;
            foreach (KeyValuePair<(Material, Texture2D), Material> pair in cardArtMaterials)
            {
                if (ReferenceEquals(pair.Key.Item2, texture))
                {
                    if (stale == null) stale = new List<(Material, Texture2D)>(2);
                    stale.Add(pair.Key);
                }
            }

            for (int i = 0; stale != null && i < stale.Count; i++)
            {
                Material material = cardArtMaterials[stale[i]];
                cardArtMaterials.Remove(stale[i]);
                if (material == null) continue;
                PutBackBaseMaterial(material, stale[i].Item1); // ART-MAGENTA
                cardArtBaseMaterials.Remove(material);
                Destroy(material);
            }
        }

        // ART-MAGENTA (owner, 2026-12-22: "after host leaves, the color of the cards are pink, magenta"): a card kept a
        // material destroyed with its picture (the host's pictures go when a guest leaves the room), and a destroyed
        // material is drawn magenta. Nothing put the card back: the art pass skips a slot whose material is gone. Every
        // card using the material goes back to its plain one first. Only when a picture is let go, never per frame.
        private void PutBackBaseMaterial(Material material, Material baseMaterial)
        {
            for (int i = 0; i < Registry.cardVisualReferences.Count; i++)
            {
                CardVisualReferences references = Registry.cardVisualReferences[i];
                if (references == null) continue;
                PutBackBaseMaterial(references.FaceUpRenderer, material, baseMaterial);
                PutBackBaseMaterial(references.FaceDownRenderer, material, baseMaterial);
                IReadOnlyList<Renderer> supplied = references.SuppliedModelRenderers;
                for (int r = 0; supplied != null && r < supplied.Count; r++) PutBackBaseMaterial(supplied[r], material, baseMaterial);
            }
        }

        private static void PutBackBaseMaterial(Renderer renderer, Material material, Material baseMaterial)
        {
            if (renderer == null) return;
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int slot = 0; slot < materials.Length; slot++)
            {
                if (!ReferenceEquals(materials[slot], material)) continue;
                materials[slot] = baseMaterial;
                changed = true;
            }

            if (changed) renderer.sharedMaterials = materials;
        }

        [ContextMenu("Apply Art Test")]
        private void ApplyArtTest()
        {
            if (string.IsNullOrWhiteSpace(artTestKey) || artTestTexture == null)
            {
                Debug.LogWarning("[Art] Set Art Test Key and Art Test Texture first.", this);
                return;
            }

            EnsureContentArt();
            contentArt.Library.Set(ArtLayer.PlayerUpload, artTestKey, artTestTexture, false);
            Debug.Log($"[Art] {ArtLibrary.NormalizeKey(artTestKey)} now shows {artTestTexture.name} (upload layer).", this);
        }

        [ContextMenu("Clear Art Test")]
        private void ClearArtTest()
        {
            EnsureContentArt();
            if (!contentArt.Library.Remove(ArtLayer.PlayerUpload, artTestKey))
            {
                Debug.Log("[Art] Nothing to clear for that key.", this);
            }
        }

        private bool TryGetAuthoredAvatar(ObjectDefinitionId definitionId, out AvatarDefinition avatar)
        {
            avatar = null;
            GameDefinition game = ActiveCartridge.Game; // a game's table: its own avatars
            if (game == null)
            {
                return false;
            }

            IReadOnlyList<AvatarDefinition> avatars = game.Avatars;
            for (int i = 0; i < avatars.Count; i++)
            {
                AvatarDefinition candidate = avatars[i];
                if (candidate != null
                    && Guid.TryParse(candidate.StableId, out Guid avatarGuid)
                    && new ObjectDefinitionId(avatarGuid) == definitionId)
                {
                    avatar = candidate;
                    return true;
                }
            }

            return false;
        }

        internal CardSizeClass CardSizeClassOf(CardInstanceState card)
        {
            if (TryGetCardLook(card.BaseState.DefinitionId, out CardDefinition definition))
            {
                return definition.SizeClass;
            }

            return TryGetAvatarLook(card.BaseState.DefinitionId, out AvatarDefinition avatar)
                ? avatar.CardSize
                : CardSizeClass.Standard;
        }

        // The table's own picture service (contentArt) belongs to the default game (CART-1b); any other game gets a
        // short-lived one.
        internal bool UsesTableArt(GameDefinition game) => game != null && ReferenceEquals(game, Cartridges.DefaultGame);

        // How a card looks (name, art, size): its game's card definition, found in this table's game or in any
        // game box of the library. Presentation only; game rules keep using TryGetAuthoredCardDefinition.
        internal bool TryGetCardLook(ObjectDefinitionId definitionId, out CardDefinition definition)
        {
            if (TryGetAuthoredCardDefinition(definitionId, out definition)) return true;
            definition = null;
            if (definitionId.IsEmpty) return false;
            if (tableContent != null && tableContent.TryGetCard(definitionId, out definition)) return true;
            if (TableGame != null && TableGame.TryGetCard(definitionId, out definition)) return true;
            if (TryGetLibraryCard(definitionId, out definition)) return true; // doc 63: "Your cards"
            IReadOnlyList<ComponentCatalog> boxes = componentLibrary != null ? componentLibrary.GameBoxes : null;
            for (int i = 0; boxes != null && i < boxes.Count; i++)
            {
                GameDefinition game = boxes[i] != null ? boxes[i].Game : null;
                if (game != null && game.TryGetCard(definitionId, out definition)) return true;
            }

            definition = null;
            return false;
        }

        // ---------- doc 63 (owner, 2026-11-21): "Your cards" ----------

        private GameDefinition libraryGame;
        private GameContent libraryContent;
        private ContentArtService libraryArt;
        private bool libraryLookBuilt;

        /// <summary>
        /// The "Your cards" library as a runtime game (made once). The one-time move of the cards made in Trap Floor
        /// into the library runs the first time it is asked for.
        /// </summary>
        internal GameDefinition LibraryGame
        {
            get
            {
                if (libraryGame != null) return libraryGame;
                libraryGame = PlayerLibrary.CreateDefinition(LibraryLookCard());
                PlayerLibraryMigration.RunOnce(EnsureProfile(), Cartridges.DefaultGame);
                return libraryGame;
            }
        }

        // The plain card borrows the look (back, orientation) of the default game's first standard card.
        private CardDefinition LibraryLookCard()
        {
            GameDefinition game = Cartridges.DefaultGame;
            for (int s = 0; game != null && s < game.ContentSets.Count; s++)
            {
                GameContentSet set = game.ContentSets[s];
                for (int c = 0; set != null && c < set.Cards.Count; c++)
                {
                    CardDefinition card = set.Cards[c];
                    if (card != null && card.RepresentedControllerInput == null && card.SizeClass == CardSizeClass.Standard) return card;
                }
            }

            return null;
        }

        // The library's cards and pictures as played here (in someone else's room: the host's), read once until
        // RefreshLibraryLook. Lookups after that allocate nothing.
        private void EnsureLibraryLook()
        {
            if (libraryLookBuilt) return;
            libraryLookBuilt = true;
            try
            {
                GameDefinition library = LibraryGame;
                ContentPackStore store = ContentPackStore.ForLibrary(EnsureProfile(), false);
                libraryArt = new ContentArtService(store);
                libraryArt.Library.TextureReleased += HandleArtTextureReleased; // card materials let go of its pictures
                libraryArt.UseGame(library);
                libraryContent = new GameContent(library, store.LoadCards(PlayerLibrary.Id), store.LoadDecks(PlayerLibrary.Id));
                for (int i = 0; i < libraryContent.Warnings.Count; i++)
                {
                    Debug.LogWarning($"[Your cards] {libraryContent.Warnings[i]}", this);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Your cards] Your cards could not be read: {exception.Message}", this);
            }
        }

        internal bool TryGetLibraryCard(ObjectDefinitionId definitionId, out CardDefinition definition)
        {
            definition = null;
            if (definitionId.IsEmpty) return false;
            EnsureLibraryLook();
            return libraryContent != null && libraryContent.TryGetCard(definitionId, out definition);
        }

        /// <summary>Doc 63: "Your cards" changed (studio, deck builder, a room's content): read again and redraw.</summary>
        internal void RefreshLibraryLook()
        {
            DestroyLibraryLook();
            landscapeCards.Clear();
            RefreshAllCardArt();
        }

        internal void DestroyLibraryLook()
        {
            libraryContent?.Destroy();
            libraryContent = null;
            libraryArt?.Dispose();
            libraryArt = null;
            libraryLookBuilt = false;
        }

        internal void DestroyLibrary()
        {
            DestroyLibraryLook();
            PlayerLibrary.Destroy(libraryGame);
            libraryGame = null;
        }

        internal bool TryGetAvatarLook(ObjectDefinitionId definitionId, out AvatarDefinition avatar)
        {
            if (TryGetAuthoredAvatar(definitionId, out avatar)) return true;
            if (definitionId.IsEmpty) return false;
            if (FindAvatar(TableGame, definitionId, out avatar)) return true;
            IReadOnlyList<ComponentCatalog> boxes = componentLibrary != null ? componentLibrary.GameBoxes : null;
            for (int i = 0; boxes != null && i < boxes.Count; i++)
            {
                if (boxes[i] != null && FindAvatar(boxes[i].Game, definitionId, out avatar)) return true;
            }

            avatar = null;
            return false;
        }

        private static bool FindAvatar(GameDefinition game, ObjectDefinitionId definitionId, out AvatarDefinition avatar)
        {
            avatar = null;
            IReadOnlyList<AvatarDefinition> avatars = game != null ? game.Avatars : null;
            for (int i = 0; avatars != null && i < avatars.Count; i++)
            {
                if (avatars[i] != null
                    && Guid.TryParse(avatars[i].StableId, out Guid avatarGuid)
                    && new ObjectDefinitionId(avatarGuid) == definitionId)
                {
                    avatar = avatars[i];
                    return true;
                }
            }

            return false;
        }

        internal bool HidesTableVisual(TableVisualHide part)
        {
            return (tableVisualHide & part) != 0;
        }

        internal void ApplyFixedContainerVisualHide(FixedContainerVisual visual, bool labelIsDecoration)
        {
            visual.Label.gameObject.SetActive(
                !labelIsDecoration || !HidesTableVisual(TableVisualHide.ContainerLabels));
            visual.SetBasePlateHidden(HidesTableVisual(TableVisualHide.ContainerPlates));
        }

        internal void ApplySelectionHighlightHide(TabletopSelectionVisual selectionVisual)
        {
            bool visible = !HidesTableVisual(TableVisualHide.SelectionHighlight);
            Renderer[] renderers = selectionVisual.HighlightRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                renderers[i].enabled = visible;
            }
        }

        internal void ApplyLabelRendererHide(TextMesh label, TableVisualHide part)
        {
            Renderer labelRenderer = label != null ? label.GetComponent<Renderer>() : null;
            if (labelRenderer != null)
            {
                labelRenderer.enabled = !HidesTableVisual(part);
            }
        }

        internal static void ConfigureContainerLabel(TextMesh label, string text)
        {
            ConfigureWorldLabel(
                label,
                text,
                ContainerLabelCharacterSize,
                ContainerLabelFontSize);
        }

        internal static void ConfigureWorldLabel(
            TextMesh label,
            string text,
            float characterSize,
            int fontSize)
        {
            label.text = text;
            label.characterSize = characterSize;
            label.fontSize = fontSize;
            label.anchor = TextAnchor.MiddleCenter;
            label.alignment = TextAlignment.Center;
            label.lineSpacing = 0.8f;
            WorldTextDepth.Apply(label);
        }

        internal static void ApplyCardColor(Renderer renderer, Color color)
        {
            MaterialPropertyBlock properties = new MaterialPropertyBlock();
            renderer.GetPropertyBlock(properties);
            properties.SetColor("_BaseColor", color);
            properties.SetColor("_Color", color);
            properties.SetFloat("_Metallic", 0f);
            properties.SetFloat("_Smoothness", 0.12f);
            renderer.SetPropertyBlock(properties);
        }

        internal void ApplyCardArtwork(Renderer renderer, Texture2D artwork)
        {
            Material current = renderer.sharedMaterial;
            if (current == null)
            {
                return;
            }

            Material wanted = CardArtMaterial(CardArtBaseMaterial(current), artwork);
            if (!ReferenceEquals(current, wanted))
            {
                renderer.sharedMaterial = wanted;
            }
        }

        // The supplied card model (Trading Card FBX) has a "back" material slot and a "face" slot.
        // The face slot carries the front art, the back slot the back art; each slot is tinted on its own.
        internal void ApplySuppliedModelArtwork(
            CardVisualReferences visualReferences,
            Texture2D frontArtwork,
            Texture2D backArtwork,
            Color frontTint,
            Color backTint)
        {
            if (cardSlotProperties == null)
            {
                cardSlotProperties = new MaterialPropertyBlock();
            }

            IReadOnlyList<Renderer> renderers = visualReferences.SuppliedModelRenderers;
            for (int rendererIndex = 0; rendererIndex < renderers.Count; rendererIndex++)
            {
                Renderer renderer = renderers[rendererIndex];
                if (renderer == null)
                {
                    continue;
                }

                Material[] materials = renderer.sharedMaterials;
                bool changed = false;
                for (int slot = 0; slot < materials.Length; slot++)
                {
                    if (materials[slot] == null)
                    {
                        continue;
                    }

                    Material baseMaterial = CardArtBaseMaterial(materials[slot]);
                    bool isBackSlot = IsCardBackMaterial(baseMaterial, slot);
                    Material wanted = CardArtMaterial(baseMaterial, isBackSlot ? backArtwork : frontArtwork);
                    if (!ReferenceEquals(materials[slot], wanted))
                    {
                        materials[slot] = wanted;
                        changed = true;
                    }

                    Color tint = isBackSlot ? backTint : frontTint;
                    renderer.GetPropertyBlock(cardSlotProperties, slot);
                    cardSlotProperties.SetColor("_BaseColor", tint);
                    cardSlotProperties.SetColor("_Color", tint);
                    renderer.SetPropertyBlock(cardSlotProperties, slot);
                    cardSlotProperties.Clear();
                }

                if (changed)
                {
                    renderer.sharedMaterials = materials;
                }
            }
        }

        // Slots are told apart by the model's material names ("back" / "face"); slot 0 is the back otherwise.
        private static bool IsCardBackMaterial(Material baseMaterial, int slot)
        {
            string name = baseMaterial.name;
            if (name.IndexOf("back", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }

            if (name.IndexOf("face", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return false;
            }

            return slot == 0;
        }

        private Material CardArtBaseMaterial(Material material)
        {
            return cardArtBaseMaterials.TryGetValue(material, out Material knownBase) ? knownBase : material;
        }

        private Material CardArtMaterial(Material baseMaterial, Texture2D artwork)
        {
            if (artwork == null)
            {
                return baseMaterial;
            }

            if (!cardArtMaterials.TryGetValue((baseMaterial, artwork), out Material material))
            {
                material = new Material(baseMaterial) { name = $"{baseMaterial.name} ({artwork.name})" };
                material.SetTexture("_BaseMap", artwork);
                material.SetTexture("_MainTex", artwork);
                cardArtMaterials.Add((baseMaterial, artwork), material);
                cardArtBaseMaterials.Add(material, baseMaterial);
            }

            return material;
        }

        private void ReleaseCardArtMaterials()
        {
            foreach (Material material in cardArtMaterials.Values)
            {
                if (material != null)
                {
                    Destroy(material);
                }
            }

            cardArtMaterials.Clear();
            cardArtBaseMaterials.Clear();
        }

        internal bool TryGetAuthoredCardDefinition(
            ObjectDefinitionId definitionId,
            out CardDefinition definition)
        {
            GameDefinition game = ActiveCartridge.Game; // CART-1b: rules read the cards of the game in play
            if (game != null
                && tableContent != null
                && tableContent.TryGetCard(definitionId, out definition))
            {
                return true;
            }

            if (game != null
                && game.TryGetCard(definitionId, out definition))
            {
                return true;
            }

            definition = null;
            return false;
        }
    }
}
