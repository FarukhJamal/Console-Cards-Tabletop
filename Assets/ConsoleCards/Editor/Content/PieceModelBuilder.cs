using System.IO;
using UnityEditor;
using UnityEngine;

namespace ConsoleCards.Editor.Content
{
    /// <summary>
    /// PIECES-1 (owner, 2026-12-23): the base box's piece models, from the pictures and models in Content/Art/Pieces.
    /// <list type="bullet">
    /// <item>Meeple (Resources/Pieces/Meeple.prefab): the wooden Console Cards meeple with a gamepad carved in its
    /// chest; each game seat's own piece (Trap Floor). A copy of the Pawn prefab with the meeple model, so it is the
    /// same pawn underneath.</item>
    /// <item>Pawn (Prefabs/Base/Pawn.prefab): one plain classic pawn for games players build (the Item Box pawn).</item>
    /// <item>Token (Prefabs/Base/Token.prefab): the square base-box tile (rounded corners) with its picture on top, sized to fill a Console square.</item>
    /// </list>
    /// Each model is one smooth mesh. Running the menu again rebuilds all three from the files (nothing else changes).
    /// </summary>
    public static class PieceModelBuilder
    {
        private const string ArtPath = "Assets/ConsoleCards/Content/Art/Pieces/";
        private const string MaterialPath = "Assets/ConsoleCards/Content/Materials/Pieces/";
        private const string PawnPrefabPath = "Assets/ConsoleCards/Content/Prefabs/Base/Pawn.prefab";
        private const string TokenPrefabPath = "Assets/ConsoleCards/Content/Prefabs/Base/Token.prefab";
        private const string MeeplePrefabPath = "Assets/ConsoleCards/Content/Resources/Pieces/Meeple.prefab";
        private const string PawnMaterialPath = "Assets/ConsoleCards/Content/Materials/Base/Pawn.mat";

        private static readonly string[] OldPawnParts = { "PawnBase", "PawnBody", "PawnHead", "PawnShape", "PawnMeeple" };
        private static readonly string[] OldTokenParts = { "TokenDisc", "TokenChip" };

        [MenuItem("Console Cards/Pieces/Build Meeple, Pawn and Token Models")]
        public static void Build()
        {
            Mesh meeple = LoadMesh("Meeple.obj");
            Mesh pawn = LoadMesh("Pawn.obj");
            Mesh token = LoadMesh("Token.obj");
            Material pawnMaterial = AssetDatabase.LoadAssetAtPath<Material>(PawnMaterialPath);
            if (meeple == null || pawn == null || token == null || pawnMaterial == null)
            {
                Debug.LogError($"[Pieces] The models in {ArtPath} or {PawnMaterialPath} are missing; nothing was changed.");
                return;
            }

            Material wood = MakeMaterial("MeepleWood.mat", "MeepleWood.png", 0.22f);
            Material chip = MakeMaterial("TokenChip.mat", "TokenTop.png", 0.35f);

            GameObject pawnRoot = PrefabUtility.LoadPrefabContents(PawnPrefabPath);
            try
            {
                ReplaceVisual(pawnRoot, OldPawnParts, "PawnShape", pawn, pawnMaterial);
                SetBox(pawnRoot, new Vector3(0.56f, 0.86f, 0.56f));
                PrefabUtility.SaveAsPrefabAsset(pawnRoot, PawnPrefabPath);

                // The meeple: the same pawn (rules, selection, physics) with the meeple model. Its renderer's name starts
                // with "Pawn", so a seat's colour tints it like the pawn.
                ReplaceVisual(pawnRoot, OldPawnParts, "PawnMeeple", meeple, wood);
                SetBox(pawnRoot, new Vector3(0.56f, 0.6f, 0.34f));
                pawnRoot.name = "Meeple";
                Directory.CreateDirectory(Path.GetDirectoryName(MeeplePrefabPath));
                PrefabUtility.SaveAsPrefabAsset(pawnRoot, MeeplePrefabPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(pawnRoot);
            }

            GameObject tokenRoot = PrefabUtility.LoadPrefabContents(TokenPrefabPath);
            try
            {
                ReplaceVisual(tokenRoot, OldTokenParts, "TokenChip", token, chip);
                SetBox(tokenRoot, new Vector3(0.6f, 0.08f, 0.6f));
                PrefabUtility.SaveAsPrefabAsset(tokenRoot, TokenPrefabPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(tokenRoot);
            }

            AssetDatabase.SaveAssets();
            Debug.Log("[Pieces] Built the meeple (Resources/Pieces/Meeple), the pawn and the token models.");
        }

        private static Mesh LoadMesh(string file)
        {
            string path = ArtPath + file;
            if (AssetImporter.GetAtPath(path) is ModelImporter importer)
            {
                bool changed = importer.materialImportMode != ModelImporterMaterialImportMode.None
                    || importer.importNormals != ModelImporterNormals.Import
                    || importer.importAnimation
                    || importer.importCameras
                    || importer.importLights;
                if (changed)
                {
                    importer.materialImportMode = ModelImporterMaterialImportMode.None;
                    importer.importNormals = ModelImporterNormals.Import;
                    importer.importAnimation = false;
                    importer.importCameras = false;
                    importer.importLights = false;
                    importer.SaveAndReimport();
                }
            }

            foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (asset is Mesh mesh) return mesh;
            }

            return null;
        }

        private static Material MakeMaterial(string file, string picture, float smoothness)
        {
            Directory.CreateDirectory(MaterialPath);
            string path = MaterialPath + file;
            Material material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                Shader lit = Shader.Find("Universal Render Pipeline/Lit");
                material = new Material(lit);
                AssetDatabase.CreateAsset(material, path);
            }

            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(ArtPath + picture);
            material.SetTexture("_BaseMap", texture);
            material.mainTexture = texture;
            material.SetColor("_BaseColor", Color.white);
            material.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(material);
            return material;
        }

        private static void ReplaceVisual(GameObject root, string[] oldParts, string name, Mesh mesh, Material material)
        {
            Transform visual = root.transform.Find("VisualRoot");
            if (visual == null) visual = root.transform;
            for (int i = visual.childCount - 1; i >= 0; i--)
            {
                Transform child = visual.GetChild(i);
                if (System.Array.IndexOf(oldParts, child.name) >= 0) Object.DestroyImmediate(child.gameObject);
            }

            GameObject part = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer));
            part.layer = root.layer;
            part.transform.SetParent(visual, false);
            part.GetComponent<MeshFilter>().sharedMesh = mesh;
            part.GetComponent<MeshRenderer>().sharedMaterial = material;
        }

        private static void SetBox(GameObject root, Vector3 size)
        {
            BoxCollider box = root.GetComponent<BoxCollider>();
            if (box == null) return;
            box.size = size;
            box.center = new Vector3(0f, size.y * 0.5f, 0f);
        }
    }
}
