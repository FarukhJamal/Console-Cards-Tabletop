using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

namespace ConsoleCards.Editor.UI
{
    /// <summary>
    /// FR (owner, 2026-12-27: "we used images to mimic buttons ... compare that with Figma"): the front-end screens follow
    /// the Figma "Flow | Revision" frames (1440 x 810; one Figma pixel is 4/3 of a UI unit on the 1920 x 1080 canvas,
    /// doc 85). Words that were pictures (PlayTitle.png, GuideLabel.png ...) become real text, and parts move to their
    /// Figma place. The screens are hand-laid layouts, so each step changes only the named parts it lists; running it
    /// again changes nothing.
    /// Titles in Figma use Good Timing; its free licence does not allow putting the font inside an app, so the words use
    /// Oxanium until the owner has an app licence (then only <see cref="TitleFont"/> changes).
    /// </summary>
    public static partial class FigmaRestyle
    {
        public const float K = 4f / 3f; // Figma pixels to UI units
        private const string FontFolder = "Assets/ConsoleCards/Content/UI/Fonts/";
        private const string FrontEndFolder = "Assets/ConsoleCards/Content/Prefabs/Final/UI/FrontEnd/";

        private static Font titleFont;
        private static Font bodyFont;

        /// <summary>The font standing in for Good Timing.</summary>
        private static Font TitleFont => titleFont != null ? titleFont : titleFont = LoadFont("Oxanium-Bold.ttf");
        private static Font BodyFont => bodyFont != null ? bodyFont : bodyFont = LoadFont("Oxanium-Medium.ttf");

        private static Font LoadFont(string file)
        {
            Font font = AssetDatabase.LoadAssetAtPath<Font>(FontFolder + file);
            if (font == null) throw new System.InvalidOperationException("[FR] Missing font " + FontFolder + file);
            return font;
        }

        [MenuItem("Console Cards/UI/Figma Restyle: Home and Nav (FR-1)")]
        public static void RestyleHomeAndNav()
        {
            Edit(FrontEndFolder + "FE_MainMenu.prefab", RestyleHome);
            Edit(FrontEndFolder + "FE_TopBar.prefab", RestyleNav);
            AssetDatabase.SaveAssets();
            Debug.Log("[FR-1] Home and the nav bar use real text in their Figma places.");
        }

        [MenuItem("Console Cards/UI/Figma Restyle: Play, Create and Online Titles (FR-2)")]
        public static void RestylePlayCreateOnline()
        {
            Edit(FrontEndFolder + "FE_Library.prefab", RestyleLibrary);
            Edit(FrontEndFolder + "FE_Create.prefab", RestyleCreate);
            Edit(FrontEndFolder + "FE_Lobby.prefab", root => BigTitle(root.transform.Find("Board/Title"), "CHOOSE A GAME"));
            Edit(FrontEndFolder + "FE_Room.prefab", root => BigTitle(root.transform.Find("Board/Title"), "CHOOSE A GAME"));
            Edit(FrontEndFolder + "FE_Profile.prefab", root => BigTitle(root.transform.Find("Title"), "PROFILES"));
            AssetDatabase.SaveAssets();
            Debug.Log("[FR-2] The Play screen, Create and the online screens use real text.");
        }

        private const string EditorFolder = "Assets/ConsoleCards/Content/Prefabs/Final/UI/Notices/";

        [MenuItem("Console Cards/UI/Figma Restyle: Card Studio, Decks and Table (FR-3)")]
        public static void RestyleEditors()
        {
            Edit(EditorFolder + "CardStudio10.prefab", root =>
            {
                EditorTitle(root, "CARD STUDIO");
                // Duplicate | Reset | DELETE side by side in the Figma row (y 708 in the right panel); DELETE sat on Reset.
                Place(root.transform.Find("Settings/Duplicate"), 41.33f, -708f, 150f, 44f);
                Place(root.transform.Find("Settings/Reset"), 203.33f, -708f, 210f, 44f);
                Place(root.transform.Find("Settings/Delete"), 425.33f, -708f, 142.67f, 44f);
            });
            Edit(EditorFolder + "DeckBuilder11.prefab", root => EditorTitle(root, "DECKS"));
            Edit(EditorFolder + "TablePanel12.prefab", root => EditorTitle(root, "TABLE"));
            AssetDatabase.SaveAssets();
            Debug.Log("[FR-3] Card Studio, Decks and Table use real titles; Card Studio's bottom row no longer overlaps.");
        }

        // FR-4 (owner, 2026-12-27): the Players panel grows towards the Figma "In Game" width (227 px) so "Player 4 · Yellow"
        // fits on one line at the Figma size (16 px). 210 px, not 227: at 16:9 the full width ran under the left seat's
        // portrait. The ping chip sits nearer the colour dot, leaving the name more room.
        [MenuItem("Console Cards/UI/Figma Restyle: In-game Players Panel (FR-4)")]
        public static void RestylePlayersPanel()
        {
            Edit(EditorFolder + "TableHud.prefab", root =>
            {
                RectTransform panel = root.transform.Find("Players") as RectTransform;
                if (panel == null) return;
                panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 210f * K);
                Component hud = root.GetComponentInChildren<ConsoleCards.Presentation.UI.TableHudView>(true);
                if (hud != null)
                {
                    SerializedObject serialized = new SerializedObject(hud);
                    SerializedProperty compact = serialized.FindProperty("compactPlayersWidth");
                    if (compact != null) compact.floatValue = 188f; // the narrow-screen width, grown in the same ratio
                    serialized.ApplyModifiedPropertiesWithoutUndo();
                }

                Transform list = panel.Find("List");
                for (int i = 0; list != null && i < list.childCount; i++)
                    if (list.GetChild(i).Find("Ping") is RectTransform ping)
                        ping.anchoredPosition = new Vector2(-30f, ping.anchoredPosition.y);
            });
            AssetDatabase.SaveAssets();
            Debug.Log("[FR-4] The Players panel is wider; rows read \"Player 1 · Blue\" on one line.");
        }

        // FR-5 (owner, 2026-12-27): the guidebook's chapter tabs spilled past their art ("GAMEPLAY", "CONSOLE") and
        // "TIPS & TRICKS" broke onto a second line over its page text. Every tab now has the same words box inside its art,
        // one word per line at one size (the longest word fits), and GET STARTED uses the same tab art and real words
        // instead of its own picture with small printed words. Chapter headings stay on one line.
        private const string GuidePath = "Assets/ConsoleCards/Content/Prefabs/Final/UI/InteractionGuide.prefab";

        [MenuItem("Console Cards/UI/Figma Restyle: Guidebook Tabs and Headings (FR-5)")]
        public static void RestyleGuidebook()
        {
            Edit(GuidePath, root =>
            {
                Transform spread = root.transform.Find("Console Cards Guidebook/Book Spread");
                if (spread == null) return;
                string[,] tabs =
                {
                    { "Get Started", "GET\nSTARTED" }, { "Player Profile", "PLAYER\nPROFILE" },
                    { "Gameplay Basics", "GAMEPLAY\nBASICS" }, { "Console Cards", "CONSOLE\nCARDS" },
                    { "Modes", "MODES" }, { "Tips & Tricks", "TIPS &\nTRICKS" },
                };
                for (int i = 0; i < tabs.GetLength(0); i++)
                {
                    Transform words = spread.Find(tabs[i, 0] + " Tab/Tab Text");
                    if (words == null) continue;
                    words.gameObject.SetActive(true);
                    Text text = words.GetComponent<Text>();
                    text.text = tabs[i, 1];
                    text.fontSize = 18;
                    text.resizeTextForBestFit = false;
                    text.alignment = TextAnchor.MiddleLeft;
                    text.horizontalOverflow = HorizontalWrapMode.Overflow; // the line breaks above decide the lines
                    text.verticalOverflow = VerticalWrapMode.Overflow;
                    text.lineSpacing = 0.95f;
                    RectTransform rect = (RectTransform)words;
                    rect.anchoredPosition = new Vector2(30f, rect.anchoredPosition.y);
                    rect.sizeDelta = new Vector2(126f, rect.sizeDelta.y);

                    Transform heading = spread.Find(tabs[i, 0] + " Pages/Chapter Heading");
                    Text title = heading != null ? heading.GetComponent<Text>() : null;
                    if (title == null) continue;
                    title.text = title.text.Replace("\n", " ");
                    title.horizontalOverflow = HorizontalWrapMode.Overflow;
                }

                Component view = root.GetComponent<ConsoleCards.Presentation.UI.InteractionGuideView>();
                if (view != null)
                {
                    SerializedObject serialized = new SerializedObject(view);
                    Object active = serialized.FindProperty("activeTabArt").objectReferenceValue;
                    Object inactive = serialized.FindProperty("inactiveTabArt").objectReferenceValue;
                    if (active != null && inactive != null)
                    {
                        serialized.FindProperty("activeGetStartedArt").objectReferenceValue = active;
                        serialized.FindProperty("inactiveGetStartedArt").objectReferenceValue = inactive;
                        serialized.ApplyModifiedPropertiesWithoutUndo();
                        Image first = spread.Find("Get Started Tab")?.GetComponent<Image>();
                        if (first != null) first.sprite = (Sprite)active;
                    }
                }
            });
            AssetDatabase.SaveAssets();
            Debug.Log("[FR-5] Guidebook tabs keep their words inside the art; chapter headings stay on one line.");
        }

        // FR-6 (owner, 2026-12-27: the Draw bar "is still very long ... the only thing that is custom that we made"): the
        // same parts and look, packed tighter (about a fifth shorter), on a nearly solid face so the table's printed
        // words do not show through. The sizes are the builder's (TableHudBuilder.Draw17).
        [MenuItem("Console Cards/UI/Figma Restyle: Shorter Draw Bar (FR-6)")]
        public static void ShortenDrawBar()
        {
            Edit(EditorFolder + "TableHud.prefab", root =>
            {
                Transform bar = root.transform.Find("Draw/Bar");
                if (bar == null) return;
                bar.GetComponent<HorizontalLayoutGroup>().spacing = 8f;
                Image face = bar.GetComponent<Image>();
                if (face != null) face.color = TableHudBuilder.BarFace17;
                Pack(bar.Find("Tool"), 2f, TableHudBuilder.ToolWidth17, -1f, null);
                Pack(bar.Find("Line"), 2f, TableHudBuilder.LineWidth17, -1f, new Vector2(38f, 16f));
                Pack(bar.Find("Size"), 2f, TableHudBuilder.SizeWidth17, -1f, null);
                Transform colours = bar.Find("Colour");
                Pack(colours, 4f, TableHudBuilder.SwatchSize17, TableHudBuilder.SwatchSize17, null);
                for (int i = 0; colours != null && i < colours.childCount; i++)
                {
                    Transform swatch = colours.GetChild(i);
                    if (swatch.Find("Ring") is RectTransform ring) ring.sizeDelta = Vector2.one * TableHudBuilder.SwatchSize17;
                    if (swatch.Find("Colour") is RectTransform dot) dot.sizeDelta = Vector2.one * (TableHudBuilder.SwatchSize17 - 9f);
                }

                Widen(bar.Find("Undo"), TableHudBuilder.ToolWidth17, -1f);
                Widen(bar.Find("Clear"), TableHudBuilder.ClearWidth17, -1f);
                if (bar.Find("Clear/Label") is RectTransform clear) clear.sizeDelta = new Vector2(TableHudBuilder.ClearWidth17 - 4f, clear.sizeDelta.y);
                Widen(bar.Find("Close"), TableHudBuilder.ToolWidth17, -1f);
                if (bar.Find("Close/Label") is RectTransform close) close.sizeDelta = new Vector2(TableHudBuilder.ToolWidth17 - 2f, close.sizeDelta.y);
            });
            AssetDatabase.SaveAssets();
            Debug.Log("[FR-6] The Draw bar is shorter; its parts and look are unchanged.");
        }

        // A bar group: the gap between its buttons and each button's width (its title tag is left as it is).
        private static void Pack(Transform group, float spacing, float width, float height, Vector2? icon)
        {
            if (group == null) return;
            HorizontalLayoutGroup row = group.GetComponent<HorizontalLayoutGroup>();
            if (row != null) row.spacing = spacing;
            for (int i = 0; i < group.childCount; i++)
            {
                Transform button = group.GetChild(i);
                if (button.name == "Title") continue;
                Widen(button, width, height);
                if (icon.HasValue && button.Find("Icon") is RectTransform picture) picture.sizeDelta = icon.Value;
            }
        }

        private static void Widen(Transform part, float width, float height)
        {
            LayoutElement element = part != null ? part.GetComponent<LayoutElement>() : null;
            if (element == null) return;
            element.minWidth = width;
            element.preferredWidth = width;
            if (height > 0f) element.preferredHeight = height;
        }

        // FR-7 (owner, 2026-12-27): Settings' old rules-card switch now keeps the rulebook on the table or takes it off.
        [MenuItem("Console Cards/UI/Figma Restyle: Rulebook on the Table Setting (FR-7)")]
        public static void RenameRulebookSetting()
        {
            Edit(EditorFolder + "TableSettings.prefab", root =>
            {
                Transform row = FindDeep(root.transform, "RulesCardRow");
                if (row == null) return;
                Text title = row.Find("Title")?.GetComponent<Text>();
                Text hint = row.Find("Hint")?.GetComponent<Text>();
                if (title != null) title.text = TableHudBuilder.RulebookRowTitle;
                if (hint != null) hint.text = TableHudBuilder.RulebookRowHint;
                Component view = root.GetComponentInChildren<ConsoleCards.Presentation.UI.TableSettingsView>(true);
                if (view == null) return;
                // The switch shows its row's hint as its words (on and off): both read the new line.
                SerializedObject serialized = new SerializedObject(view);
                SerializedProperty rulesCard = serialized.FindProperty("rulesCardSwitch");
                foreach (string field in new[] { "onHint", "offHint" })
                {
                    SerializedProperty words = rulesCard?.FindPropertyRelative(field);
                    if (words != null && words.propertyType == SerializedPropertyType.String) words.stringValue = TableHudBuilder.RulebookRowHint;
                }

                // It still had the old cyan switch: it takes the look of its neighbours (Confirm table reset).
                SerializedProperty like = serialized.FindProperty("askResetSwitch");
                foreach (string field in new[] { "onFill", "offFill", "knobOnColor", "knobOffColor" })
                {
                    SerializedProperty from = like?.FindPropertyRelative(field);
                    SerializedProperty to = rulesCard?.FindPropertyRelative(field);
                    if (from != null && to != null) to.colorValue = from.colorValue;
                }

                SerializedProperty offset = rulesCard?.FindPropertyRelative("knobOffset");
                SerializedProperty likeOffset = like?.FindPropertyRelative("knobOffset");
                if (offset != null && likeOffset != null) offset.floatValue = likeOffset.floatValue;

                serialized.ApplyModifiedPropertiesWithoutUndo();
            });
            AssetDatabase.SaveAssets();
            Debug.Log("[FR-7] Settings has \"Rulebook on the table\".");
        }

        private static Transform FindDeep(Transform parent, string name)
        {
            if (parent.name == name) return parent;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform found = FindDeep(parent.GetChild(i), name);
                if (found != null) return found;
            }

            return null;
        }

        // The editor's title (40 px Good Timing Bold with a dark edge at 50, 121): the Text under the picture is shown.
        private static void EditorTitle(GameObject root, string words)
        {
            HideArtwork(root.transform.Find("Header/TitleArtwork"));
            Text title = UseText(root.transform.Find("Header/Title"), words, TitleFont, 53, Color.white, TextAnchor.MiddleLeft,
                new Vector2(50f * K, 0f), new Vector2(700f, 70.67f));
            DarkEdge(title);
        }

        private static void Place(Transform part, float x, float y, float width, float height)
        {
            if (!(part is RectTransform rect)) return;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
            // A label stretched over the button follows; one sized to the old button is stretched now.
            Transform label = part.Find("Label");
            if (label is RectTransform labelRect && labelRect.anchorMin == labelRect.anchorMax)
            {
                labelRect.anchorMin = Vector2.zero;
                labelRect.anchorMax = Vector2.one;
                labelRect.pivot = new Vector2(0.5f, 0.5f);
                labelRect.anchoredPosition = Vector2.zero;
                labelRect.sizeDelta = Vector2.zero;
            }
        }

        // ---------- Play screen (Figma 4302:17555) ----------

        private static void RestyleLibrary(GameObject root)
        {
            // All / Built-in games / Your games: 18 px Oxanium Bold, centred in their chips.
            Chip(root.transform.Find("Filters/All/Label"), "All", TitleFont, 24);
            Chip(root.transform.Find("Filters/Ours/Label"), "Built-in games", TitleFont, 24);
            Chip(root.transform.Find("Filters/Yours/Label"), "Your games", TitleFont, 24);
            // On this computer (16 px Good Timing) | Online (14 px Oxanium Medium).
            Chip(root.transform.Find("Where/Local/Label"), "On this computer", TitleFont, 21);
            Chip(root.transform.Find("Where/Online/Label"), "Online", BodyFont, 19);
        }

        private static void Chip(Transform label, string words, Font font, int size) =>
            Words(label, words, font, size, Color.white, TextAnchor.MiddleCenter, Vector2.zero, Vector2.zero, stretch: true);

        // ---------- Create (Figma 4302:15942) ----------

        private static readonly (string Row, string Title, string Line)[] CreateRows =
        {
            ("MakeGame", "MAKE A GAME", "Start a new game."),
            ("EditGame", "EDIT A GAME", "Create your own games."),
            ("Tiles/CardStudio", "CARD STUDIO", "Create and edit cards."),
            ("Tiles/Decks", "DECKS", "Build and organize decks."),
            ("Tiles/Table", "TABLE", "Change the table's shape and size."),
        };

        private static void RestyleCreate(GameObject root)
        {
            // CREATE: 40 px Good Timing Bold with a dark edge, at 80, 101.
            HideArtwork(root.transform.Find("KickerArtwork"));
            Transform kicker = root.transform.Find("Kicker");
            Text title = UseText(kicker, "CREATE", TitleFont, 53, Color.white, TextAnchor.MiddleLeft,
                new Vector2(80f * K, -91f * K), new Vector2(420f * K, 46f * K));
            DarkEdge(title);

            foreach ((string path, string words, string line) in CreateRows)
            {
                Transform row = root.transform.Find(path);
                if (row == null) continue;
                HideArtwork(row.Find("FlowTitleArtwork"));
                HideArtwork(row.Find("FlowCaptionArtwork"));
                // As on Home: the title 24 px at 105.5, 25.8 in the row; the line 14 px at 58.8. The rows are drawn 24 px in
                // from their caps here, so the words keep the row's own left inset.
                UseText(row.Find("FlowTitle"), words, TitleFont, 32, Color.white, TextAnchor.UpperLeft,
                    new Vector2(105.5f * K, -25.8f * K), new Vector2(380f * K, 29f * K));
                UseText(row.Find("FlowCaption"), line, BodyFont, 19, Color.white, TextAnchor.UpperLeft,
                    new Vector2(105.5f * K, -58.8f * K), new Vector2(380f * K, 20f * K));
            }

            // PICK A GAME: 22 px, wide letter spacing (kept as spaced letters), at 80, 396.
            HideArtwork(root.transform.Find("PickGameArtwork"));
            UseText(root.transform.Find("PickGame"), "P I C K   A   G A M E", TitleFont, 29, Color.white, TextAnchor.MiddleLeft,
                new Vector2(80f * K, -396f * K), new Vector2(400f * K, 32f * K));

            // The Edit a game list's title.
            BigTitle(root.transform.Find("Games/Panel/TitleArtwork"), "YOUR GAMES");
        }

        // A screen title: 40 px Good Timing Bold with a dark edge, in the part's own box.
        private static void BigTitle(Transform part, string words)
        {
            if (part == null) return;
            RectTransform rect = (RectTransform)part;
            Text text = Words(part, words, TitleFont, 53, Color.white, TextAnchor.MiddleLeft, rect.anchoredPosition,
                new Vector2(Mathf.Max(rect.sizeDelta.x, 560f), rect.sizeDelta.y));
            DarkEdge(text);
        }

        // ---------- Home (Figma 4302:20234) ----------

        private static readonly (string Button, string Title, string Line)[] HomeRows =
        {
            ("Play", "PLAY", "Pick a game to play online or offline"),
            ("Create", "CREATE", "Create your own games"),
            ("Sandbox", "SANDBOX", "Try out cards and pieces with no rules"),
        };

        private static void RestyleHome(GameObject root)
        {
            foreach ((string button, string title, string line) in HomeRows)
            {
                Transform row = root.transform.Find("Menu/" + button);
                if (row == null) continue;
                // Figma: the title 24 px Good Timing Bold at 105.5, 25.8 in the 540 x 104.5 row; the line 14 px under it at 58.8.
                Words(row.Find("Title"), title, TitleFont, 32, Color.white, TextAnchor.UpperLeft,
                    new Vector2(105.5f * K, -25.8f * K), new Vector2(380f * K, 29f * K));
                Words(row.Find("Text"), line, BodyFont, 19, Color.white, TextAnchor.UpperLeft,
                    new Vector2(105.5f * K, -58.8f * K), new Vector2(380f * K, 20f * K));
            }
        }

        // ---------- Nav bar (Figma 4302:20234, Frame 2) ----------

        private static void RestyleNav(GameObject root)
        {
            // GUIDE / SETTINGS / EXIT: 16 px Good Timing, white, centred in their links.
            foreach (string link in new[] { "Guide", "Settings", "Exit" })
            {
                Transform label = root.transform.Find("Right/" + link + "/Label");
                if (label == null) continue;
                Words(label, link.ToUpperInvariant(), TitleFont, 21, Color.white, TextAnchor.MiddleCenter, Vector2.zero, Vector2.zero,
                    stretch: true);
            }
        }

        // ---------- helpers ----------

        private static void HideArtwork(Transform artwork)
        {
            if (artwork != null) artwork.gameObject.SetActive(false);
        }

        /// <summary>An existing Text part (often switched off under a picture of the same words) is shown and restyled.</summary>
        private static Text UseText(Transform part, string words, Font font, int size, Color colour, TextAnchor align,
            Vector2 topLeft, Vector2 extent)
        {
            if (part == null) return null;
            part.gameObject.SetActive(true);
            Text text = Words(part, words, font, size, colour, align, topLeft, extent);
            if (text != null) text.enabled = true;
            return text;
        }

        // Figma's dark text stroke on big titles.
        private static void DarkEdge(Text text)
        {
            if (text == null) return;
            Outline edge = text.GetComponent<Outline>();
            if (edge == null) edge = text.gameObject.AddComponent<Outline>();
            edge.effectColor = new Color(0.094f, 0.11f, 0.11f, 1f);
            edge.effectDistance = new Vector2(2.5f, -2.5f);
            edge.useGraphicAlpha = true;
        }

        private static void Edit(string path, System.Action<GameObject> change)
        {
            if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
            {
                Debug.LogWarning("[FR] No prefab at " + path);
                return;
            }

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

        /// <summary>
        /// The part shows real words: a picture of words loses its Image and gets a Text; an existing Text is restyled.
        /// Placed from its parent's top left (or stretched over its parent).
        /// </summary>
        private static Text Words(Transform part, string words, Font font, int size, Color colour, TextAnchor align,
            Vector2 topLeft, Vector2 extent, bool stretch = false)
        {
            if (part == null) return null;
            Image picture = part.GetComponent<Image>();
            if (picture != null) Object.DestroyImmediate(picture, true);
            Text text = part.GetComponent<Text>();
            if (text == null) text = part.gameObject.AddComponent<Text>();
            text.text = words;
            text.font = font;
            text.fontSize = size;
            text.fontStyle = FontStyle.Normal;
            text.color = colour;
            text.alignment = align;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.supportRichText = false;
            text.raycastTarget = false;
            RectTransform rect = (RectTransform)part;
            if (stretch)
            {
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = Vector2.zero;
            }
            else
            {
                rect.anchorMin = new Vector2(0f, 1f);
                rect.anchorMax = new Vector2(0f, 1f);
                rect.pivot = new Vector2(0f, 1f);
                rect.anchoredPosition = topLeft;
                rect.sizeDelta = extent;
            }

            return text;
        }
    }
}
