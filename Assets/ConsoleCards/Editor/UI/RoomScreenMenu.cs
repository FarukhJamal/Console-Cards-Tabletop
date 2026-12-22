using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Editor.UI
{
    /// <summary>
    /// Owner playtest, 2026-12-22. Updates the online Room screen (FE_Room), moving and copying its own objects:
    /// <list type="bullet">
    /// <item>SERVER-TOP: the server (read-only in a room) moves out of the details to beside ON THIS COMPUTER / ONLINE,
    /// where the Lobby has it, so it does not disappear when the Lobby turns into the Room. The rows under it, the
    /// details panel and the Players panel move up to close the gap.</item>
    /// <item>COLOUR-PICK: "Your colour" shows every seat colour at once (Swatch0..3, one per colour, each with the
    /// selected Ring and Inner and a CanvasGroup to dim a colour another player has), instead of before / yours / after.</item>
    /// <item>The Game panel's header said "Players"; it says "Game".</item>
    /// </list>
    /// Run it once; parts already done are left as they are.
    /// </summary>
    internal static class RoomScreenMenu
    {
        private const string RoomPath = "Assets/ConsoleCards/Content/Prefabs/Final/UI/FrontEnd/FE_Room.prefab";
        private const string ContentPath = "Board/Host/Scroll/Viewport/Content/";
        private const int Colours = 4;
        private const float SwatchStep = 148f;
        private const float SwatchLabelWidth = 100f;

        [MenuItem("Console Cards/UI/Update Room Screen (Server, Colours)")]
        public static void UpdateRoomScreen()
        {
            GameObject root = PrefabUtility.LoadPrefabContents(RoomPath);
            try
            {
                bool server = MoveServer(root);
                bool colours = AllColours(root);
                bool header = RenameGameHeader(root);
                if (server || colours || header) PrefabUtility.SaveAsPrefabAsset(root, RoomPath);
                Debug.Log($"[UI] Room screen: server {(server ? "moved" : "unchanged")}, colours {(colours ? "made" : "unchanged")}, "
                    + $"Game header {(header ? "renamed" : "unchanged")}.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        private static bool MoveServer(GameObject root)
        {
            RectTransform board = root.transform.Find("Board") as RectTransform;
            RectTransform where = board != null ? board.Find("Where") as RectTransform : null;
            Transform details = root.transform.Find(ContentPath + "Details");
            RectTransform players = root.transform.Find(ContentPath + "Players") as RectTransform;
            RectTransform label = details != null ? details.Find("ServerLabel") as RectTransform : null;
            RectTransform server = details != null ? details.Find("Server") as RectTransform : null;
            if (board == null || where == null || board.Find("ServerPicker") != null || label == null || server == null) return false;

            float rowHeight = where.sizeDelta.y;
            float serverTop = server.anchoredPosition.y;
            float shift = server.sizeDelta.y + 13.33333f; // the Server row and the gap under it, as in the Lobby

            var picker = new GameObject("ServerPicker", typeof(RectTransform));
            RectTransform pickerRect = (RectTransform)picker.transform;
            pickerRect.SetParent(board, false);
            pickerRect.SetAsLastSibling();
            TopLeft(pickerRect, new Vector2(where.anchoredPosition.x + where.sizeDelta.x + 32f, where.anchoredPosition.y),
                new Vector2(530f, rowHeight));
            label.SetParent(pickerRect, false);
            TopLeft(label, new Vector2(0f, -(rowHeight - label.sizeDelta.y) * 0.5f), new Vector2(110f, label.sizeDelta.y));
            server.SetParent(pickerRect, false);
            TopLeft(server, new Vector2(110f, -(rowHeight - server.sizeDelta.y) * 0.5f), new Vector2(420f, server.sizeDelta.y));
            Narrow(server.Find("Label") as RectTransform, 420f - 86f);
            if (server.Find("Chevron") is RectTransform chevron)
                chevron.anchoredPosition = new Vector2(420f - 60f, chevron.anchoredPosition.y);

            for (int i = 0; i < details.childCount; i++)
            {
                RectTransform child = details.GetChild(i) as RectTransform;
                if (child == null || child.anchorMin != child.anchorMax || child.anchoredPosition.y >= serverTop) continue;
                child.anchoredPosition = new Vector2(child.anchoredPosition.x, child.anchoredPosition.y + shift);
            }

            RectTransform detailsRect = (RectTransform)details;
            detailsRect.sizeDelta = new Vector2(detailsRect.sizeDelta.x, detailsRect.sizeDelta.y - shift);
            // Players follows the details; the Game panel and the content height are set by the view (FrontEndView).
            if (players != null) players.anchoredPosition = new Vector2(players.anchoredPosition.x, players.anchoredPosition.y + shift);
            return true;
        }

        private static bool AllColours(GameObject root)
        {
            Transform you = root.transform.Find(ContentPath + "Players/You");
            Transform selected = you != null ? you.Find("Swatch1") : null;
            Transform last = you != null ? you.Find("Swatch2") : null;
            if (you == null || selected == null || last == null || you.Find("Swatch" + (Colours - 1)) != null) return false;

            Transform ring = selected.Find("Ring");
            Transform inner = selected.Find("Inner");
            float firstX = ((RectTransform)you.Find("Swatch0")).anchoredPosition.x;
            for (int i = 0; i < Colours; i++)
            {
                Transform swatch = you.Find("Swatch" + i);
                if (swatch == null)
                {
                    swatch = Object.Instantiate(last, you, false);
                    swatch.name = "Swatch" + i;
                    swatch.SetSiblingIndex(last.GetSiblingIndex() + 1);
                    last = swatch;
                }

                RectTransform rect = (RectTransform)swatch;
                rect.anchoredPosition = new Vector2(firstX + i * SwatchStep, rect.anchoredPosition.y);
                Narrow(swatch.Find("Label") as RectTransform, SwatchLabelWidth);
                if (ring != null && swatch.Find("Ring") == null) Copy(ring, swatch);
                if (inner != null && swatch.Find("Inner") == null) Copy(inner, swatch);
                if (!swatch.TryGetComponent(out CanvasGroup _)) swatch.gameObject.AddComponent<CanvasGroup>();
                if (swatch.TryGetComponent(out Button button)) button.interactable = true;
            }

            return true;
        }

        private static bool RenameGameHeader(GameObject root)
        {
            Text title = root.transform.Find(ContentPath + "Game/Header/Title")?.GetComponent<Text>();
            if (title == null || title.text != "Players") return false;
            title.text = "Game";
            return true;
        }

        private static void Copy(Transform part, Transform into)
        {
            Transform copy = Object.Instantiate(part, into, false);
            copy.name = part.name;
        }

        private static void TopLeft(RectTransform rect, Vector2 position, Vector2 size)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
        }

        private static void Narrow(RectTransform rect, float width)
        {
            if (rect != null && rect.anchorMin.x == rect.anchorMax.x) rect.sizeDelta = new Vector2(width, rect.sizeDelta.y);
        }
    }
}
