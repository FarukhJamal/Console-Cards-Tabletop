using UnityEditor;
using UnityEngine;

namespace ConsoleCards.Editor.Content
{
    /// <summary>
    /// Card pictures stay sharp on the table (owner, 2026-10-23: "everything looks pixelated, low quality"). Every
    /// texture (not sprites) in the card art folders imports at up to 4096 px with high-quality compression,
    /// trilinear filtering, 8x anisotropic filtering and slightly sharper mipmaps, so a card seen small or at an angle
    /// keeps its detail. It applies whenever a picture is imported: reimport the folders once (right-click the folder >
    /// Reimport) to update the pictures already there.
    /// </summary>
    internal sealed class CardArtImportSettings : AssetPostprocessor
    {
        private const int CardArtMaximumSize = 4096;
        private const int CardArtAnisoLevel = 8;
        private const float CardArtMipMapBias = -0.5f;

        private static readonly string[] CardArtFolders =
        {
            "Assets/ConsoleCards/Content/Art/",
            "Assets/3D Models/CARD/",
        };

        // The games' card pictures (fronts, backs, avatars): each keeps its own shape (see OnPreprocessTexture).
        private static readonly string[] CardPictureFolders =
        {
            "Assets/ConsoleCards/Content/Art/TrapFloor/",
            "Assets/ConsoleCards/Content/Art/StandIn/",
        };

        private void OnPreprocessTexture()
        {
            if (!IsCardArt(assetPath) || !(assetImporter is TextureImporter importer)) return;
            if (importer.textureType != TextureImporterType.Default) return; // UI sprites keep their own settings

            importer.maxTextureSize = Mathf.Max(importer.maxTextureSize, CardArtMaximumSize);
            importer.textureCompression = TextureImporterCompression.CompressedHQ;
            importer.mipmapEnabled = true;
            importer.mipmapFilter = TextureImporterMipFilter.KaiserFilter;
            importer.mipMapBias = CardArtMipMapBias;
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = CardArtAnisoLevel;
            // Owner, 2026-12-22 (the Card Studio showed cards cut and too big): a card picture keeps its own shape. It
            // is never rescaled to a power of two (1500 x 2100 became 1024 x 2048), its edges are not repeated, and
            // its see-through corners take no colour from outside the card. Only the card picture folders: other art
            // (felt, boards) may tile.
            if (!IsIn(assetPath, CardPictureFolders)) return;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.wrapMode = TextureWrapMode.Clamp;
            importer.alphaIsTransparency = true;
        }

        private static bool IsCardArt(string path) => IsIn(path, CardArtFolders);

        private static bool IsIn(string path, string[] folders)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string normalised = path.Replace('\\', '/');
            for (int i = 0; i < folders.Length; i++)
            {
                if (normalised.StartsWith(folders[i], System.StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }
    }
}
