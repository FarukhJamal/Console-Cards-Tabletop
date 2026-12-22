using System;
using System.Collections.Generic;
using System.IO;
using ConsoleCards.Definitions;
using ConsoleCards.Presentation.Art;
using UnityEngine;

namespace ConsoleCards.Presentation.Content
{
    /// <summary>One replaceable picture of the active game, for the Card Art panel.</summary>
    public sealed class ContentArtEntry
    {
        public ContentArtEntry(string key, string label, Texture2D builtIn)
        {
            Key = key;
            Label = label;
            BuiltIn = builtIn;
        }

        public string Key { get; }
        public string Label { get; }
        public Texture2D BuiltIn { get; }
    }

    /// <summary>
    /// The content system's single entry point (doc 24): it owns the art lookup (A2), knows the active game's
    /// replaceable pictures, activates game packs (A3) and keeps the player's own pictures (A4). The table only
    /// asks it for pictures by key; where a picture came from never reaches gameplay.
    /// </summary>
    public sealed class ContentArtService
    {
        private readonly List<ContentArtEntry> entries = new List<ContentArtEntry>();
        private readonly HashSet<string> entryKeys = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> gameCardIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase); // ART-LOCK
        private List<ContentPackInfo> packs = new List<ContentPackInfo>();
        private ContentUploadIndex uploads = new ContentUploadIndex();
        private GameDefinition game;

        public ContentArtService(ContentPackStore store)
        {
            Store = store ?? throw new ArgumentNullException(nameof(store));
            GameDataStore = store.IsGameData ? null : ContentPackStore.GameData();
        }

        /// <summary>
        /// GAMEDATA-1: the game's own edits kept in the project, under the player's (null when <see cref="Store"/> is
        /// that folder itself, as in the Unity editor).
        /// </summary>
        public ContentPackStore GameDataStore { get; }

        // Doc 63 (owner, 2026-11-21): "Your cards" has no game edits in the project under it.
        private bool UsesGameData => GameDataStore != null && !PlayerLibrary.IsLibrary(GameId);

        // ART-LOCK (owner, 2026-12-22: "we don't allow Trap Floor or the default games or the DLC games to change their
        // art; you can only change the art for your own games"): a game that ships with the platform keeps its own
        // pictures. A player's or a pack's picture for one of its keys, or a card change that points one of its cards at
        // another picture, is not used. Only the project's game edits (StreamingAssets/GameData, made in the Unity editor)
        // change them. "Your cards" (the player's own cards and games) is never locked.
        private bool LocksGameArt => game != null && !PlayerLibrary.IsLibrary(GameId) && !Store.IsGameData;

        /// <summary>What the player is told when they try to change a locked game's picture.</summary>
        public const string GameArtLockedMessage =
            "This game's pictures are part of the game and can't be changed. You can change the pictures of your own cards.";

        /// <summary>True when the player may not change this game's own pictures (<see cref="LocksGameArt"/>).</summary>
        public bool GameArtIsLocked => LocksGameArt;

        private bool IsLockedKey(string normalizedKey) =>
            LocksGameArt && (entryKeys.Contains(normalizedKey) || IsGameCardPictureKey(normalizedKey));

        // ART-LOCK: "<game folder>/player/<card id>/front|back" where the id is one of the game's own cards: the key a
        // card change gives that card's picture (PlayerContent.DefaultArtKey). A player's new card has an id of its own.
        private bool IsGameCardPictureKey(string normalizedKey)
        {
            const string Marker = "/player/";
            int start = normalizedKey.IndexOf(Marker, StringComparison.Ordinal);
            if (start < 0) return false;
            start += Marker.Length;
            int end = normalizedKey.IndexOf('/', start);
            return end > start && gameCardIds.Contains(normalizedKey.Substring(start, end - start));
        }

        public ArtLibrary Library { get; } = new ArtLibrary();
        public ContentPackStore Store { get; }
        public string GameId { get; private set; } = string.Empty;
        public IReadOnlyList<ContentArtEntry> Entries => entries;
        public IReadOnlyList<ContentPackInfo> Packs => packs;
        public string ActivePackId { get; private set; } = string.Empty;
        public bool HasGame => game != null;

        public string ActivePackName
        {
            get
            {
                ContentPackInfo active = FindPack(ActivePackId);
                return active != null ? active.DisplayName : "Built-in";
            }
        }

        /// <summary>The active pack, or null for built-in only.</summary>
        public ContentPackInfo ActivePack => FindPack(ActivePackId);

        /// <summary>
        /// The cards to play with (doc 27 L2-1): the active pack's cards with the player's own on top (same ID: the
        /// player's wins). Read from the profile each call; call it when a table starts, not every frame.
        /// </summary>
        public PlayerCardsFile LoadPlayerCards()
        {
            if (!HasGame) return new PlayerCardsFile();
            ContentPackInfo pack = ActivePack;
            PlayerCardsFile gameData = UsesGameData ? GameDataStore.LoadCards(GameId) : null;
            PlayerCardsFile under = gameData;
            if (pack != null) under = PlayerCardsFile.Merge(under, pack.Manifest.cards);
            PlayerCardsFile merged = PlayerCardsFile.Merge(under, Store.LoadCards(GameId));
            if (LocksGameArt) KeepGameDataPictures(merged, gameData);
            return merged;
        }

        // ART-LOCK: each change to one of the game's cards takes its pictures, and its Console sign (SIGN-1: printed
        // in the art), from the game's own edits only (none: the card's built-in ones). The rest of the change (name,
        // text, count, cost) is kept. Records are copied first, so a pack's cached cards are not changed.
        private static void KeepGameDataPictures(PlayerCardsFile merged, PlayerCardsFile gameData)
        {
            for (int i = 0; i < merged.changes.Count; i++)
            {
                CardChangeRecord change = merged.changes[i];
                if (change == null) continue;
                CardChangeRecord own = FindChange(gameData, change.cardId);
                bool front = own != null && own.changeFrontArt;
                bool back = own != null && own.changeBackArt;
                string frontKey = front ? own.frontArtKey : string.Empty;
                string backKey = back ? own.backArtKey : string.Empty;
                bool fit = own != null && own.fitPicture;
                bool icons = own != null && own.changeIcons;
                string iconText = icons ? own.icons : string.Empty;
                if (change.changeFrontArt == front && change.frontArtKey == frontKey
                    && change.changeBackArt == back && change.backArtKey == backKey && change.fitPicture == fit
                    && change.changeIcons == icons && change.icons == iconText)
                {
                    continue;
                }

                CardChangeRecord copy = JsonUtility.FromJson<CardChangeRecord>(JsonUtility.ToJson(change));
                copy.changeFrontArt = front;
                copy.frontArtKey = frontKey;
                copy.changeBackArt = back;
                copy.backArtKey = backKey;
                copy.fitPicture = fit;
                copy.changeIcons = icons;
                copy.icons = iconText;
                merged.changes[i] = copy;
            }
        }

        private static CardChangeRecord FindChange(PlayerCardsFile file, string cardId)
        {
            for (int i = 0; file != null && file.changes != null && i < file.changes.Count; i++)
            {
                CardChangeRecord change = file.changes[i];
                if (change != null && string.Equals(change.cardId, cardId, StringComparison.OrdinalIgnoreCase)) return change;
            }

            return null;
        }

        /// <summary>The decks: the active pack's with the player's own on top, as <see cref="LoadPlayerCards"/>.</summary>
        public PlayerDecksFile LoadPlayerDecks()
        {
            if (!HasGame) return new PlayerDecksFile();
            ContentPackInfo pack = ActivePack;
            PlayerDecksFile under = UsesGameData ? GameDataStore.LoadDecks(GameId) : null;
            if (pack != null) under = PlayerDecksFile.Merge(under, pack.Manifest.decks);
            return PlayerDecksFile.Merge(under, Store.LoadDecks(GameId));
        }

        /// <summary>
        /// Switches to a game: registers its built-in art, lists its pictures, and loads its uploads and active pack.
        /// Does nothing when the game is already in use.
        /// </summary>
        public void UseGame(GameDefinition definition)
        {
            if (ReferenceEquals(game, definition))
            {
                return;
            }

            game = definition;
            GameId = definition != null ? definition.StableId ?? string.Empty : string.Empty;
            Library.BeginBatch();
            try
            {
                SwitchGame(definition);
            }
            finally
            {
                Library.EndBatch();
            }
        }

        private void SwitchGame(GameDefinition definition)
        {
            Library.ClearLayer(ArtLayer.PlayerUpload);
            Library.ClearLayer(ArtLayer.GamePack);
            Library.ClearLayer(ArtLayer.GameData);
            Library.ClearBuiltIn();
            entries.Clear();
            entryKeys.Clear();
            gameCardIds.Clear();
            packs.Clear();
            ActivePackId = string.Empty;
            uploads = new ContentUploadIndex();
            if (definition == null)
            {
                return;
            }

            RegisterBuiltIn(definition);
            ReloadFromDisk();
        }

        /// <summary>Reads packs, the active pack and the uploads again (after files were added by hand).</summary>
        public void ReloadFromDisk()
        {
            if (game == null) return;
            Library.BeginBatch();
            try
            {
                packs = Store.ListPacks(GameId);
                uploads = Store.LoadUploads(GameId);
                LoadUploadLayer();
                LoadGameDataLayer();
                string active = Store.LoadSettings(GameId).activePackId;
                ActivatePack(FindPack(active) != null ? active : string.Empty, out _);
            }
            finally
            {
                Library.EndBatch();
            }
        }

        /// <summary>Makes a pack active (empty id: built-in only) and remembers the choice for this game.</summary>
        public bool ActivatePack(string packId, out string message)
        {
            Library.BeginBatch();
            try
            {
                return ActivatePackInBatch(packId, out message);
            }
            finally
            {
                Library.EndBatch();
            }
        }

        private bool ActivatePackInBatch(string packId, out string message)
        {
            Library.ClearLayer(ArtLayer.GamePack);
            ActivePackId = string.Empty;
            ContentPackInfo pack = FindPack(packId);
            if (pack != null)
            {
                int loaded = 0;
                int failed = 0;
                for (int i = 0; i < pack.Manifest.art.Count; i++)
                {
                    ContentArtFile file = pack.Manifest.art[i];
                    if (IsLockedKey(ArtLibrary.NormalizeKey(file.key))) continue; // ART-LOCK: the game keeps its own picture
                    if (LoadInto(ArtLayer.GamePack, pack.Folder, file, out string error))
                    {
                        loaded++;
                    }
                    else
                    {
                        failed++;
                        Debug.LogWarning($"[Content] Pack '{pack.DisplayName}': {file.key}: {error}");
                    }
                }

                ActivePackId = pack.Id;
                message = failed == 0
                    ? $"Art pack '{pack.DisplayName}' is on ({loaded} pictures)."
                    : $"Art pack '{pack.DisplayName}' is on ({loaded} pictures, {failed} could not be read).";
            }
            else
            {
                message = "Built-in art is on.";
            }

            if (game != null && !Store.IsRoom) // ROOM-MEM: the host's settings are never written here
            {
                // Only the pack changes; other choices in the file (the deck to play with) are kept.
                ContentSettings settings = Store.LoadSettings(GameId);
                settings.activePackId = ActivePackId;
                Store.SaveSettings(GameId, settings);
            }

            return pack != null || string.IsNullOrEmpty(packId);
        }

        /// <summary>The pack after (step 1) or before (step -1) the active one; built-in sits between the ends.</summary>
        public string NeighbourPackId(int step)
        {
            int count = packs.Count + 1; // index 0 is built-in
            int current = 0;
            for (int i = 0; i < packs.Count; i++)
            {
                if (packs[i].Id == ActivePackId) current = i + 1;
            }

            int next = ((current + step) % count + count) % count;
            return next == 0 ? string.Empty : packs[next - 1].Id;
        }

        /// <summary>Uses the player's own picture for a key (copied into this game's uploads folder).</summary>
        public bool SetUpload(string key, string sourcePath, out string message)
        {
            string normalized = ArtLibrary.NormalizeKey(key);
            if (Store.IsRoom)
            {
                message = ContentIO.ReadOnlyMessage; // NO-KEEP (owner, 2026-11-27)
                return false;
            }

            if (game == null || normalized.Length == 0)
            {
                message = "There is no picture to replace here.";
                return false;
            }

            if (IsLockedKey(normalized))
            {
                message = GameArtLockedMessage; // ART-LOCK
                return false;
            }

            if (!Store.TryStoreUpload(GameId, normalized, sourcePath, out string fileName, out string error))
            {
                message = $"That picture could not be used: {error}.";
                return false;
            }

            ContentArtFile entry = FindUpload(normalized);
            if (entry != null && entry.file != fileName && !FileSharedByAnother(entry))
            {
                Store.DeleteUpload(GameId, entry.file); // the same key saved earlier with another file type
            }

            if (entry == null)
            {
                entry = new ContentArtFile { key = normalized };
                uploads.pictures.Add(entry);
            }

            entry.file = fileName;
            if (!LoadInto(ArtLayer.PlayerUpload, Store.UploadsFolder(GameId), entry, out error))
            {
                uploads.pictures.Remove(entry);
                Store.DeleteUpload(GameId, fileName);
                Store.SaveUploads(GameId, uploads);
                message = $"That picture could not be read: {error}.";
                return false;
            }

            Store.SaveUploads(GameId, uploads);
            message = $"Your picture is now used for {LabelOf(normalized)}.";
            return true;
        }

        /// <summary>Removes the player's own picture for a key; the pack or built-in picture shows again.</summary>
        public bool RemoveUpload(string key, out string message)
        {
            string normalized = ArtLibrary.NormalizeKey(key);
            if (Store.IsRoom)
            {
                message = ContentIO.ReadOnlyMessage; // NO-KEEP
                return false;
            }

            ContentArtFile entry = FindUpload(normalized);
            if (entry == null)
            {
                message = "There is no picture of yours to remove.";
                return false;
            }

            uploads.pictures.Remove(entry);
            Library.Remove(ArtLayer.PlayerUpload, normalized);
            if (!FileSharedByAnother(entry)) Store.DeleteUpload(GameId, entry.file); // ART-FINAL: one card back serves many keys
            Store.SaveUploads(GameId, uploads);
            message = $"{LabelOf(normalized)} uses its {(ActivePackId.Length > 0 ? "pack" : "built-in")} picture again.";
            return true;
        }

        public bool HasUpload(string key) => FindUpload(ArtLibrary.NormalizeKey(key)) != null;

        /// <summary>The file in the profile that holds the player's own picture for a key (Card studio: copies, re-shaping).</summary>
        public bool TryGetUploadPath(string key, out string path)
        {
            ContentArtFile entry = FindUpload(ArtLibrary.NormalizeKey(key));
            path = entry != null && game != null ? Path.Combine(Store.UploadsFolder(GameId), entry.file) : string.Empty;
            return path.Length > 0 && !ContentIO.IsRoomPath(path) && File.Exists(path); // NO-KEEP: the host's pictures are not handed out
        }

        /// <summary>Where the picture for this key comes from now, in words for the panel.</summary>
        public string SourceText(string key)
        {
            if (!Library.TryResolve(key, out _, out ArtLayer layer)) return "No picture";
            switch (layer)
            {
                case ArtLayer.PlayerUpload: return "Your picture";
                case ArtLayer.GamePack: return $"Pack: {ActivePackName}";
                case ArtLayer.GameData: return "The game's picture";
                default: return "Built-in";
            }
        }

        public Texture2D Resolve(string key, Texture2D fallback) => Library.Resolve(key, fallback);

        public void Dispose()
        {
            Library.Dispose();
            game = null;
        }

        private void RegisterBuiltIn(GameDefinition definition)
        {
            IReadOnlyList<GameContentSet> sets = definition.ContentSets;
            for (int setIndex = 0; sets != null && setIndex < sets.Count; setIndex++)
            {
                IReadOnlyList<CardDefinition> cards = sets[setIndex] != null ? sets[setIndex].Cards : null;
                for (int i = 0; cards != null && i < cards.Count; i++)
                {
                    CardDefinition card = cards[i];
                    if (card == null) continue;
                    if (!string.IsNullOrEmpty(card.StableId)) gameCardIds.Add(card.StableId.Trim());
                    AddEntry(card.FrontArtworkReference, card.DisplayName, card.FrontArtwork);
                    AddEntry(card.BackArtworkReference, $"{card.DisplayName} (back)", card.BackArtwork);
                }
            }

            IReadOnlyList<AvatarDefinition> avatars = definition.Avatars;
            for (int i = 0; avatars != null && i < avatars.Count; i++)
            {
                AvatarDefinition avatar = avatars[i];
                if (avatar != null) AddEntry(avatar.ArtworkReference, $"{AvatarName(avatar)} (avatar)", avatar.Artwork);
            }

            AddEntry(CoverKeyOf(definition), "Title picture", definition.CoverPicture); // COVER-1

            IReadOnlyList<Texture2D> backs = definition.BoardCardBacks;
            IReadOnlyList<string> keys = definition.BoardCardBackReferences;
            for (int i = 0; keys != null && i < keys.Count; i++)
            {
                AddEntry(keys[i], $"Floor back, round {i + 1}", backs != null && i < backs.Count ? backs[i] : null);
            }
        }

        private void AddEntry(string key, string label, Texture2D builtIn)
        {
            string normalized = ArtLibrary.NormalizeKey(key);
            if (normalized.Length == 0) return;
            Library.RegisterBuiltIn(normalized, builtIn);
            if (entryKeys.Add(normalized))
            {
                entries.Add(new ContentArtEntry(normalized, label, builtIn));
            }
        }

        private const string StudioOriginalSuffix = "-source"; // CardEditorPresenter.Studio's SourceSuffix

        private void LoadUploadLayer()
        {
            Library.ClearLayer(ArtLayer.PlayerUpload);
            string folder = Store.UploadsFolder(GameId);
            layerFiles.Clear();
            loadingLayer = true;
            for (int i = uploads.pictures.Count - 1; i >= 0; i--)
            {
                ContentArtFile file = uploads.pictures[i];
                if (IsLockedKey(ArtLibrary.NormalizeKey(file.key))) continue; // ART-LOCK: a picture saved before the lock
                // START-FREEZE (2026-12-22): the Card Studio's untrimmed originals ("…-source") are never drawn; the studio
                // reads them from their file. Loading them doubled the pictures decoded when a made game's table starts.
                if (file.key != null && file.key.EndsWith(StudioOriginalSuffix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!LoadInto(ArtLayer.PlayerUpload, folder, file, out string error))
                {
                    Debug.LogWarning($"[Content] Your picture for {file.key}: {error}");
                }
            }

            loadingLayer = false;
            layerFiles.Clear();
        }

        // GAMEDATA-1: the game's own pictures kept in the project, when the player's pictures are kept elsewhere.
        private void LoadGameDataLayer()
        {
            Library.ClearLayer(ArtLayer.GameData);
            if (!UsesGameData) return;
            ContentUploadIndex own = GameDataStore.LoadUploads(GameId);
            string folder = GameDataStore.UploadsFolder(GameId);
            layerFiles.Clear();
            loadingLayer = true;
            for (int i = own.pictures.Count - 1; i >= 0; i--)
            {
                if (!LoadInto(ArtLayer.GameData, folder, own.pictures[i], out string error))
                {
                    Debug.LogWarning($"[Content] The game's picture for {own.pictures[i].key}: {error}");
                }
            }

            loadingLayer = false;
            layerFiles.Clear();
        }

        // LOAD-ONCE (online test, 2026-12-22): while a layer loads, each picture file is read and decoded once, however
        // many keys name it (the game's one card back serves every card). A guest decoded every GameData picture in the
        // frame the host's content arrived: a 2.2 s frame, after which the host's messages reached that guest ever later.
        private readonly Dictionary<string, Texture2D> layerFiles = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private bool loadingLayer;

        // ART-FINAL: another key's entry names the same file, so the file stays when this key lets go of it.
        private bool FileSharedByAnother(ContentArtFile entry)
        {
            for (int i = 0; i < uploads.pictures.Count; i++)
            {
                ContentArtFile other = uploads.pictures[i];
                if (other != null && !ReferenceEquals(other, entry)
                    && string.Equals(other.file, entry.file, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        /// <summary>COVER-1: the art key of a game's title picture ("trap-floor/cover").</summary>
        public static string CoverKeyOf(GameDefinition definition) => GameContent.ArtFolderOf(definition) + "/cover";

        /// <summary>COVER-1: the game's title picture (yours, the pack's, the game's), or null when it has none.</summary>
        public Texture2D CoverPicture()
        {
            return game != null && Library.TryResolve(CoverKeyOf(game), out Texture2D texture, out _) ? texture : null;
        }

        private bool LoadInto(ArtLayer layer, string folder, ContentArtFile file, out string error)
        {
            string key = ArtLibrary.NormalizeKey(file != null ? file.key : null);
            if (key.Length == 0)
            {
                error = "the entry has no key";
                return false;
            }

            string fileKey = folder + "|" + file.file;
            if (loadingLayer && layerFiles.TryGetValue(fileKey, out Texture2D texture))
            {
                error = string.Empty;
                Library.Set(layer, key, texture, true); // LOAD-ONCE: the same file under another key
                return true;
            }

            byte[] bytes = ContentPackStore.ReadPicture(folder, file.file, out error);
            if (bytes == null) return false;
            texture = ArtLibrary.LoadTexture(bytes, key, ContentIO.IsRoomPath(folder)); // GPU-COMPRESS: the room's pictures only
            if (texture == null)
            {
                error = $"'{file.file}' is not a PNG or JPG picture";
                return false;
            }

            Library.Set(layer, key, texture, true);
            if (loadingLayer) layerFiles[fileKey] = texture; // LOAD-ONCE: only while a layer loads
            return true;
        }

        private ContentPackInfo FindPack(string packId)
        {
            if (string.IsNullOrEmpty(packId)) return null;
            for (int i = 0; i < packs.Count; i++)
            {
                if (string.Equals(packs[i].Id, packId, StringComparison.Ordinal)) return packs[i];
            }

            return null;
        }

        private ContentArtFile FindUpload(string normalizedKey)
        {
            for (int i = 0; i < uploads.pictures.Count; i++)
            {
                if (ArtLibrary.NormalizeKey(uploads.pictures[i].key) == normalizedKey) return uploads.pictures[i];
            }

            return null;
        }

        private string LabelOf(string normalizedKey)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                if (entries[i].Key == normalizedKey) return entries[i].Label;
            }

            return Path.GetFileNameWithoutExtension(normalizedKey);
        }

        private static string AvatarName(AvatarDefinition avatar)
        {
            string name = avatar.DisplayName;
            return string.IsNullOrEmpty(name) ? "Avatar" : name;
        }
    }
}
