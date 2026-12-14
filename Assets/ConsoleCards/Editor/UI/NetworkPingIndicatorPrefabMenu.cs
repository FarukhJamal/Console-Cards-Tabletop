using ConsoleCards.Presentation.UI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Editor.UI
{
    /// <summary>
    /// N1 (owner approval 2026-12-12): makes the default ping chip prefab once, so the component is used from a prefab
    /// (never built at runtime). Restyle the prefab freely; it is not overwritten when it exists. Not placed in any screen:
    /// the owner's UI wires it into the roster when that screen is stable.
    /// </summary>
    internal static class NetworkPingIndicatorPrefabMenu
    {
        private const string Folder = "Assets/ConsoleCards/Content/Prefabs/UI";
        private const string PrefabPath = Folder + "/NetworkPingIndicator.prefab";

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
