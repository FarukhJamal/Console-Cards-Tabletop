using UnityEditor;
using UnityEngine;

namespace ConsoleCards.Editor.UI
{
    /// <summary>
    /// SERVER-TOP (owner playtest, 2026-12-22: "you have to select a server after you switch to the create lobbies tab…
    /// switch it beside the online button and on this computer tab, so that it can be changed anytime"). Moves the
    /// Lobby's server picker (its label, the button and the region list) out of the Create details into one
    /// "ServerPicker" beside ON THIS COMPUTER / ONLINE, so Join can use it too, and closes the gap it leaves in the
    /// details. The objects are moved, not rebuilt: their looks, references and file ids stay. Run it once; a lobby
    /// that already has its "ServerPicker" is left as it is.
    /// </summary>
    internal static class LobbyServerPickerMenu
    {
        private const string LobbyPath = "Assets/ConsoleCards/Content/Prefabs/Final/UI/FrontEnd/FE_Lobby.prefab";
        private const string DetailsPath = "Board/Host/Scroll/Viewport/Content/Details";
        private const float LabelWidth = 110f;
        private const float ButtonWidth = 420f;
        private const float Gap = 32f;

        [MenuItem("Console Cards/UI/Move Lobby Server Picker To Top")]
        public static void MoveServerPicker()
        {
            GameObject root = PrefabUtility.LoadPrefabContents(LobbyPath);
            try
            {
                RectTransform board = root.transform.Find("Board") as RectTransform;
                RectTransform where = board != null ? board.Find("Where") as RectTransform : null;
                Transform details = root.transform.Find(DetailsPath);
                RectTransform label = details != null ? details.Find("ServerLabel") as RectTransform : null;
                RectTransform server = details != null ? details.Find("Server") as RectTransform : null;
                RectTransform regions = details != null ? details.Find("Regions") as RectTransform : null;
                if (board == null || where == null || board.Find("ServerPicker") != null)
                {
                    Debug.Log(board != null && board.Find("ServerPicker") != null
                        ? "[UI] The Lobby's server picker is already beside ON THIS COMPUTER / ONLINE."
                        : "[UI] FE_Lobby has no Board/Where: nothing moved.");
                    return;
                }

                if (label == null || server == null || regions == null)
                {
                    Debug.LogError("[UI] FE_Lobby's Create details have no ServerLabel, Server and Regions: nothing moved.");
                    return;
                }

                float rowHeight = where.sizeDelta.y;
                float serverTop = server.anchoredPosition.y;
                float submitShift = server.sizeDelta.y + 13.33333f; // the Server row and the gap under it

                var picker = new GameObject("ServerPicker", typeof(RectTransform));
                RectTransform pickerRect = (RectTransform)picker.transform;
                pickerRect.SetParent(board, false);
                pickerRect.SetAsLastSibling(); // drawn last: the open region list covers the panels under it
                TopLeft(pickerRect, new Vector2(where.anchoredPosition.x + where.sizeDelta.x + Gap, where.anchoredPosition.y),
                    new Vector2(LabelWidth + ButtonWidth, rowHeight));

                label.SetParent(pickerRect, false);
                TopLeft(label, new Vector2(0f, -(rowHeight - label.sizeDelta.y) * 0.5f), new Vector2(LabelWidth, label.sizeDelta.y));

                float buttonTop = -(rowHeight - server.sizeDelta.y) * 0.5f;
                server.SetParent(pickerRect, false);
                TopLeft(server, new Vector2(LabelWidth, buttonTop), new Vector2(ButtonWidth, server.sizeDelta.y));
                Narrow(server.Find("Label") as RectTransform, ButtonWidth - 86f);
                if (server.Find("Chevron") is RectTransform chevron)
                    chevron.anchoredPosition = new Vector2(ButtonWidth - 60f, chevron.anchoredPosition.y);

                regions.SetParent(pickerRect, false);
                TopLeft(regions, new Vector2(LabelWidth, buttonTop - server.sizeDelta.y), new Vector2(ButtonWidth, regions.sizeDelta.y));
                for (int i = 0; i < regions.childCount; i++)
                {
                    RectTransform child = regions.GetChild(i) as RectTransform;
                    if (child == null) continue;
                    if (child.name == "Fill") Narrow(child, ButtonWidth - 2.666667f);
                    else if (child.name.StartsWith("Region"))
                    {
                        Narrow(child, ButtonWidth);
                        Narrow(child.Find("Label") as RectTransform, ButtonWidth);
                    }
                }

                // The rows under the old Server row move up, and the details panel gets shorter by as much.
                for (int i = 0; i < details.childCount; i++)
                {
                    RectTransform child = details.GetChild(i) as RectTransform;
                    if (child == null || child.anchorMin != child.anchorMax || child.anchoredPosition.y >= serverTop) continue;
                    child.anchoredPosition = new Vector2(child.anchoredPosition.x, child.anchoredPosition.y + submitShift);
                }

                RectTransform detailsRect = (RectTransform)details;
                detailsRect.sizeDelta = new Vector2(detailsRect.sizeDelta.x, detailsRect.sizeDelta.y - submitShift);
                PrefabUtility.SaveAsPrefabAsset(root, LobbyPath);
                Debug.Log("[UI] Moved the Lobby's server picker beside ON THIS COMPUTER / ONLINE.");
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }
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
