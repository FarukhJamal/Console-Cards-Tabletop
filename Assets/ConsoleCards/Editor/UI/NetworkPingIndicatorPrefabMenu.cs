using ConsoleCards.Presentation.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Editor.UI
{
    /// <summary>
    /// N1 (owner approval 2026-12-12): makes the default ping chip prefab once, so the component is used from a prefab
    /// (never built at runtime). Restyle the prefab freely; it is not overwritten when it exists.
    /// "Add Ping To Rosters" (owner, 2026-12-15) puts one instance of it in each Room seat row (FE_Room) and each players
    /// panel row (TableHud). Run it again any time: rows that already have their "Ping" are left as they are.
    /// </summary>
    internal static class NetworkPingIndicatorPrefabMenu
    {
        private const string Folder = "Assets/ConsoleCards/Content/Prefabs/UI";
        private const string PrefabPath = Folder + "/NetworkPingIndicator.prefab";
        private const string RoomPath = "Assets/ConsoleCards/Content/Prefabs/Final/UI/FrontEnd/FE_Room.prefab";
        private const string HudPath = "Assets/ConsoleCards/Content/Prefabs/Final/UI/Notices/TableHud.prefab";
        private const string PingName = "Ping";

        [MenuItem("Console Cards/Network/Add Ping To Rosters")]
        public static void AddPingToRosters()
        {
            GameObject chip = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (chip == null)
            {
                Debug.LogError($"[Network] {PrefabPath} is missing: run Console Cards > Network > Create Ping Indicator Prefab first.");
                return;
            }

            int room = AddToRoomSeats(chip);
            int hud = AddToHudRows(chip);
            Debug.Log($"[Network] Ping added to {room} Room seat row(s) and {hud} players panel row(s).");
        }

        // The Room's seats (the owner's revised lobby, 1306 x 68 rows): the chip sits in the free space between the name
        // (with its Host badge) and the State text, in the State text's font and colour.
        private static int AddToRoomSeats(GameObject chip)
        {
            GameObject root = PrefabUtility.LoadPrefabContents(RoomPath);
            int added = 0;
            try
            {
                foreach (Transform seats in root.GetComponentsInChildren<Transform>(true))
                {
                    if (seats.name != "Seats") continue;
                    for (int i = 0; i < seats.childCount; i++)
                    {
                        Transform seat = seats.GetChild(i);
                        Text state = seat.Find("State")?.GetComponent<Text>();
                        if (!seat.name.StartsWith("Seat") || state == null || seat.Find(PingName) != null) continue;
                        Place(chip, seat, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(840f, -20f), new Vector2(160f, 28f),
                            state, 22, 14f, 140f, false);
                        added++;
                    }
                }

                if (added > 0) PrefabUtility.SaveAsPrefabAsset(root, RoomPath);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }

            return added;
        }

        // The table's players panel (TableHudView.playerRows): the chip sits left of the seat's colour dot, in the name's
        // font and colour; the row's own parts are not moved.
        private static int AddToHudRows(GameObject chip)
        {
            GameObject root = PrefabUtility.LoadPrefabContents(HudPath);
            int added = 0;
            try
            {
                TableHudView hud = root.GetComponentInChildren<TableHudView>(true);
                SerializedObject serialized = hud != null ? new SerializedObject(hud) : null;
                SerializedProperty rows = serialized?.FindProperty("playerRows");
                for (int i = 0; rows != null && i < rows.arraySize; i++)
                {
                    SerializedProperty row = rows.GetArrayElementAtIndex(i);
                    GameObject rowRoot = row.FindPropertyRelative("root").objectReferenceValue as GameObject;
                    Text name = row.FindPropertyRelative("label").objectReferenceValue as Text;
                    SerializedProperty ping = row.FindPropertyRelative("ping");
                    if (rowRoot == null || name == null || ping == null || ping.objectReferenceValue != null) continue;
                    Transform existing = rowRoot.transform.Find(PingName);
                    NetworkPingIndicator indicator = existing != null ? existing.GetComponent<NetworkPingIndicator>()
                        : Place(chip, rowRoot.transform, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-46f, 0f),
                            new Vector2(74f, 24f), name, 14, 8f, 50f, true);
                    ping.objectReferenceValue = indicator;
                    added++;
                }

                if (added > 0)
                {
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                    PrefabUtility.SaveAsPrefabAsset(root, HudPath);
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(root);
            }

            return added;
        }

        // One chip instance (it stays linked to the prefab; every value set here is an Inspector override). A narrow row
        // (the players panel) gets short state words so "Disconnected" and the like are never cut.
        private static NetworkPingIndicator Place(GameObject chip, Transform row, Vector2 anchor, Vector2 pivot, Vector2 position,
            Vector2 size, Text styleFrom, int fontSize, float markSize, float labelWidth, bool shortTexts)
        {
            GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(chip, row);
            instance.name = PingName;
            RectTransform rect = (RectTransform)instance.transform;
            rect.anchorMin = anchor;
            rect.anchorMax = anchor;
            rect.pivot = pivot;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            if (pivot.x >= 1f) instance.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleRight;

            NetworkPingIndicator indicator = instance.GetComponent<NetworkPingIndicator>();
            SerializedObject serialized = new SerializedObject(indicator);
            serialized.FindProperty("findTableSource").boolValue = false; // a row shows its seat, never this computer's link
            serialized.FindProperty("hideWhenNoLink").boolValue = true;   // hidden outside online play
            if (shortTexts)
            {
                serialized.FindProperty("disconnectedText").stringValue = "Offline";
                serialized.FindProperty("reconnectingText").stringValue = "Rejoin";
                serialized.FindProperty("resyncingText").stringValue = "Sync";
                serialized.FindProperty("roomOfflineText").stringValue = "No room";
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();

            Text label = serialized.FindProperty("label").objectReferenceValue as Text;
            if (label != null)
            {
                label.font = styleFrom.font;
                label.color = styleFrom.color;
                label.fontSize = fontSize;
                label.rectTransform.sizeDelta = new Vector2(labelWidth, size.y);
                label.alignment = pivot.x >= 1f ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
                label.horizontalOverflow = HorizontalWrapMode.Overflow; // never wrapped onto a hidden second line
            }

            GameObject stale = serialized.FindProperty("staleMark").objectReferenceValue as GameObject;
            Text staleText = stale != null ? stale.GetComponent<Text>() : null;
            if (staleText != null)
            {
                staleText.font = styleFrom.font;
                staleText.color = styleFrom.color;
                staleText.fontSize = fontSize;
                staleText.rectTransform.sizeDelta = new Vector2(Mathf.Max(10f, fontSize * 0.6f), size.y);
                staleText.horizontalOverflow = HorizontalWrapMode.Overflow;
            }

            Graphic mark = serialized.FindProperty("qualityMark").objectReferenceValue as Graphic;
            if (mark != null) mark.rectTransform.sizeDelta = new Vector2(markSize, markSize);
            return indicator;
        }

        [MenuItem("Console Cards/Network/Create Ping Indicator Prefab")]
        private static void Create()
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath) != null)
            {
                Debug.Log($"[Network] {PrefabPath} already exists: it was left as it is.");
                Selection.activeObject = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
                return;
            }

            if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/ConsoleCards/Content/Prefabs", "UI");
            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            GameObject root = new GameObject("NetworkPingIndicator", typeof(RectTransform), typeof(CanvasGroup));
            try
            {
                RectTransform rootRect = (RectTransform)root.transform;
                rootRect.sizeDelta = new Vector2(120f, 28f);
                HorizontalLayoutGroup layout = root.AddComponent<HorizontalLayoutGroup>();
                layout.spacing = 6f;
                layout.childAlignment = TextAnchor.MiddleLeft;
                layout.childControlWidth = false;
                layout.childControlHeight = false;
                layout.childForceExpandWidth = false;
                layout.childForceExpandHeight = false;

                GameObject mark = new GameObject("QualityMark", typeof(RectTransform), typeof(Image));
                mark.transform.SetParent(root.transform, false);
                ((RectTransform)mark.transform).sizeDelta = new Vector2(12f, 12f);
                mark.GetComponent<Image>().raycastTarget = false;

                GameObject text = new GameObject("Label", typeof(RectTransform), typeof(Text));
                text.transform.SetParent(root.transform, false);
                ((RectTransform)text.transform).sizeDelta = new Vector2(96f, 24f);
                Text label = text.GetComponent<Text>();
                label.font = font;
                label.fontSize = 16;
                label.alignment = TextAnchor.MiddleLeft;
                label.raycastTarget = false;
                label.text = "-- ms";

                GameObject stale = new GameObject("StaleMark", typeof(RectTransform), typeof(Text));
                stale.transform.SetParent(root.transform, false);
                ((RectTransform)stale.transform).sizeDelta = new Vector2(12f, 24f);
                Text staleText = stale.GetComponent<Text>();
                staleText.font = font;
                staleText.fontSize = 16;
                staleText.text = "?";
                staleText.raycastTarget = false;
                stale.SetActive(false);

                NetworkPingIndicator indicator = root.AddComponent<NetworkPingIndicator>();
                SerializedObject serialized = new SerializedObject(indicator);
                serialized.FindProperty("label").objectReferenceValue = label;
                serialized.FindProperty("qualityMark").objectReferenceValue = mark.GetComponent<Image>();
                serialized.FindProperty("staleMark").objectReferenceValue = stale;
                serialized.FindProperty("visibility").objectReferenceValue = root.GetComponent<CanvasGroup>();
                serialized.ApplyModifiedPropertiesWithoutUndo();

                GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                Debug.Log($"[Network] Made {PrefabPath}.");
                Selection.activeObject = saved;
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }
    }
}
