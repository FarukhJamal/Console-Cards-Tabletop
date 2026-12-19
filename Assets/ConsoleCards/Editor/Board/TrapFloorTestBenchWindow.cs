using System.Collections.Generic;
using ConsoleCards.Presentation.Composition;
using UnityEditor;
using UnityEngine;

namespace ConsoleCards.Editor.Board
{
    /// <summary>
    /// Owner, 2026-12-19 ("a debug where I can get all the Ability cards so I can test them"): one Editor window for the
    /// Trap Floor card tests, in Play mode, on the computer that deals (offline, or the online host).
    /// <list type="bullet">
    /// <item>Give: any Ability the Ability deck holds, or one of each, into a chosen seat's hand, owned like a bought card
    /// (TrapFloorDevFixtures.GiveSeatAbility: the normal transfer command).</item>
    /// <item>Stage: puts the turn player's pawn next to a named floor tile (a Friend, Trap, Key, exit or floor Ability),
    /// so the step onto it is the next move, made by hand through the normal rules.</item>
    /// <item>Ability deck: its order from the top (shown here only, never logged), and a shuffle through the normal
    /// shuffle command, to check the deck is random.</item>
    /// </list>
    /// Editor only (this assembly and the fixture are both Editor-only), so no player build contains it.
    /// </summary>
    internal sealed class TrapFloorTestBenchWindow : EditorWindow
    {
        private int seat;
        private bool showDeck;
        private Vector2 scroll;
        private string last = string.Empty;

        [MenuItem("Console Cards/Debug/Trap Floor Test Bench…")]
        private static void Open() => GetWindow<TrapFloorTestBenchWindow>("Trap Floor Test Bench");

        private void OnGUI()
        {
            if (!UnityEngine.Application.isPlaying)
            {
                EditorGUILayout.HelpBox(
                    "Enter Play mode and start a Trap Floor game (offline, or as the online host). Then pick a seat and give it cards.",
                    MessageType.Info);
                return;
            }

            TabletopComposition host = Object.FindFirstObjectByType<TabletopComposition>();
            int seats = TrapFloorDevFixtures.SeatCount(host);
            if (seats == 0)
            {
                EditorGUILayout.HelpBox("No Trap Floor table in play yet.", MessageType.Info);
                return;
            }

            scroll = EditorGUILayout.BeginScrollView(scroll);
            string[] seatLabels = new string[seats];
            for (int i = 0; i < seats; i++) seatLabels[i] = $"Seat {i + 1}";
            seat = Mathf.Clamp(seat, 0, seats - 1);
            EditorGUILayout.LabelField("Seat that gets the cards", EditorStyles.boldLabel);
            seat = GUILayout.Toolbar(seat, seatLabels);

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Give an Ability (taken from the Ability deck)", EditorStyles.boldLabel);
            List<KeyValuePair<string, int>> abilities = TrapFloorDevFixtures.AbilityDeckCounts(host);
            if (abilities.Count == 0) EditorGUILayout.HelpBox("The Ability deck is empty.", MessageType.None);
            for (int i = 0; i < abilities.Count; i++)
            {
                if (GUILayout.Button($"{abilities[i].Key}   ({abilities[i].Value} in the deck)"))
                    Done(TrapFloorDevFixtures.GiveSeatAbility(host, seat, abilities[i].Key));
            }

            if (abilities.Count > 0 && GUILayout.Button("Give one of every Ability"))
                Done(TrapFloorDevFixtures.GiveSeatEveryAbility(host, seat));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Put the turn player's pawn next to a tile", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Only the tiles on this floor are listed (Friends are dealt at random, so not every Friend is on every floor). "
                    + "Then make the step onto the tile yourself.",
                MessageType.None);
            List<string> tiles = TrapFloorDevFixtures.FloorTileNames(host);
            for (int i = 0; i < tiles.Count; i++)
            {
                if (GUILayout.Button($"Next to: {tiles[i]}")) Done(TrapFloorDevFixtures.StageActivePawnNextTo(host, tiles[i]));
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button(TrapFloorDevFixtures.IsFloorPeekOn ? "Peek at floor: ON" : "Peek at floor: off"))
                Done(TrapFloorDevFixtures.ToggleFloorPeek(host));
            if (GUILayout.Button("Report state")) Done(TrapFloorDevFixtures.Report(host));
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space();
            showDeck = EditorGUILayout.Foldout(showDeck, "Ability deck order (top first)", true);
            if (showDeck)
            {
                List<string> order = TrapFloorDevFixtures.AbilityDeckOrder(host, 40);
                for (int i = 0; i < order.Count; i++) EditorGUILayout.LabelField($"{i + 1}.  {order[i]}");
                if (GUILayout.Button("Shuffle the Ability deck now")) Done(TrapFloorDevFixtures.ShuffleAbilityDeck(host));
            }

            if (!string.IsNullOrEmpty(last))
            {
                EditorGUILayout.Space();
                EditorGUILayout.HelpBox(last, MessageType.None);
            }

            EditorGUILayout.EndScrollView();
        }

        private void Done(string result)
        {
            last = result ?? string.Empty;
            Debug.Log(last);
            Repaint();
        }
    }
}
