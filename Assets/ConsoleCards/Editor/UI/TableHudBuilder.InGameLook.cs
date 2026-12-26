using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Editor.UI
{
    /// <summary>
    /// Owner, 2026-12-26 ("update the inspect panel or any panel which I missed ... to the new game design"): the board-9
    /// panels (Inspect, the piece menu, Draw how many and Merge into) and the Item Box (board 8) still had the older flat
    /// grey card with a thin outline. This gives them the in-game frame the Game menu uses (FlowReview2/InGameFrame: the
    /// dark plate with the cyan corner screws) and the quiet button face, and keeps their titles and close buttons clear of
    /// the screws. Inspect also moves left of the Tools rail. The Item Box is a hand-laid layout, so only its plate changes
    /// (its fill takes the frame, its separate edge is hidden). Running it again changes nothing.
    /// </summary>
    public static partial class TableHudBuilder
    {
        private const string FlowArtFolder = "Assets/ConsoleCards/Content/UI/Figma/FlowReview2/";
        private const float PanelFrameScale = 0.75f; // as the Game menu's card
        private const float MenuFrameScale = 1f; // the small menus: the screws a little smaller
        private const float InspectClearOfRail = -156f; // the Tools rail ends about 138 in from the right edge
        private const float InspectWidth = 340f * P;
        private const float ScrewInset = 48f; // a title or close button starts past the corner screw

        [MenuItem("Console Cards/UI/In-game Look: Inspect and Piece Menus")]
        public static void ApplyInGameLookToPieceMenus()
        {
            Sprite frameArt = AssetDatabase.LoadAssetAtPath<Sprite>(FlowArtFolder + "InGameFrame.png");
            Sprite quietArt = AssetDatabase.LoadAssetAtPath<Sprite>(FlowArtFolder + "QuietButton.png");
            if (frameArt == null || quietArt == null)
            {
                Debug.LogWarning("[IN-GAME LOOK] FlowReview2/InGameFrame.png or QuietButton.png is missing; nothing changed.");
                return;
            }

            Restyle(Inspect9Path, root => InspectInGameLook(root, frameArt, quietArt));
            Restyle(Popup9Path, root => MenusInGameLook(root, frameArt, quietArt));
            Restyle(ToolboxPath, root => ItemBoxInGameLook(root, frameArt));
            AssetDatabase.SaveAssets();
            Debug.Log("[IN-GAME LOOK] Inspect, the piece menu, Draw how many, Merge into and the Item Box use the in-game frame.");
        }

        private static void Restyle(string path, System.Action<GameObject> change)
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null) return;
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                change(root);
                PrefabUtility.SaveAsPrefabAsset(root, path);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static void InspectInGameLook(GameObject root, Sprite frameArt, Sprite quietArt)
        {
            if (!(root.transform.Find("CardInspectPanel") is RectTransform panel)) return;
            FrameWith(panel, frameArt, PanelFrameScale);
            panel.anchoredPosition = new Vector2(InspectClearOfRail, panel.anchoredPosition.y);

            if (panel.Find("Kicker") is RectTransform kicker && kicker.GetComponent<Text>() is Text title)
            {
                kicker.anchoredPosition = new Vector2(ScrewInset, -30f);
                kicker.sizeDelta = new Vector2(240f, 42f);
                title.fontSize = 22;
                title.color = Words;
            }

            if (panel.Find("CloseButton") is RectTransform close)
            {
                close.anchoredPosition = new Vector2(InspectWidth - ScrewInset - close.sizeDelta.x, -28f);
                QuietFace(close, quietArt);
            }

            if (panel.Find("ViewOtherSideButton") is RectTransform other) QuietFace(other, quietArt);
        }

        private static void MenusInGameLook(GameObject root, Sprite frameArt, Sprite quietArt)
        {
            foreach (string name in new[] { "ContextMenuPanel", "DrawCountPanel", "MergeDestinationPanel" })
            {
                if (!(root.transform.Find(name) is RectTransform menu)) continue;
                FrameWith(menu, frameArt, MenuFrameScale);
                VerticalLayoutGroup column = menu.GetComponent<VerticalLayoutGroup>();
                if (column == null) continue;
                RectOffset padding = column.padding;
                column.padding = new RectOffset(Mathf.Max(padding.left, 14), Mathf.Max(padding.right, 14),
                    Mathf.Max(padding.top, 18), Mathf.Max(padding.bottom, 16));
            }
        }

        private static void ItemBoxInGameLook(GameObject root, Sprite frameArt)
        {
            Transform panel = root.transform.Find("PanelGroup/Panel");
            if (panel == null) return;
            if (panel.Find("Fill") is RectTransform fillRect) FrameWith(fillRect, frameArt, PanelFrameScale);
            Image edge = panel.Find("Edge") != null ? panel.Find("Edge").GetComponent<Image>() : null;
            if (edge != null) edge.enabled = false;
        }

        // The panel's own fill becomes the in-game frame; its thin drawn outline goes (the soft drop shadow stays).
        private static void FrameWith(RectTransform panel, Sprite frameArt, float scale)
        {
            Image fill = panel.GetComponent<Image>();
            if (fill == null) return;
            fill.sprite = frameArt;
            fill.type = Image.Type.Sliced;
            fill.pixelsPerUnitMultiplier = scale;
            fill.color = Color.white;
            foreach (Outline outline in panel.GetComponents<Outline>()) Object.DestroyImmediate(outline, true);
        }

        private static void QuietFace(RectTransform button, Sprite quietArt)
        {
            Image face = button.GetComponent<Image>();
            if (face == null) return;
            face.sprite = quietArt;
            face.type = Image.Type.Sliced;
            face.pixelsPerUnitMultiplier = 1f;
            face.color = Color.white;
            foreach (Outline outline in button.GetComponents<Outline>()) Object.DestroyImmediate(outline, true);
        }
    }
}
