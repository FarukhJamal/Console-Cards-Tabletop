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

            // Owner, 2026-12-23: test Lasso (and Insurance) with a teammate in Team Play.
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Team Play: Lasso and Insurance", EditorStyles.boldLabel);
            int turnSeat = TrapFloorDevFixtures.TurnSeat(host);
            int teammate = TrapFloorDevFixtures.TeammateSeatOfTurnPlayer(host);
            EditorGUILayout.HelpBox(
                (turnSeat < 0 ? "No player turn now." : $"Turn: seat {turnSeat + 1}.")
                    + (teammate < 0 ? " (Teams only in Team Play: seats 1+3 are TEAM 1, 2+4 TEAM 2, on the name tags.)" : $" Teammate: seat {teammate + 1}.")
                    + "\nLasso: give it to the teammate and put the teammate on the floor (Lasso pulls to the holder's tile, so they "
                    + "must stand on a tile, not at their start corner). Then put the turn player next to a Fall Trap (or a Spring off "
                    + "the floor) and step on it: right-click the Trap tile › Lasso. For a collapse: roll the floor dice in the floor "
                    + "turn, put the seat on the tile waiting for Collapse, then Collapse.",
                MessageType.None);
            EditorGUI.BeginDisabledGroup(teammate < 0);
            if (GUILayout.Button(teammate < 0 ? "Give Lasso to the turn player's teammate" : $"Give Lasso to the turn player's teammate (seat {teammate + 1})"))
                Done(TrapFloorDevFixtures.GiveTeammateLasso(host));
            if (teammate >= 0 && GUILayout.Button($"Put the teammate (seat {teammate + 1}) on the floor"))
                Done(TrapFloorDevFixtures.PutSeatPawnOnFloor(host, teammate));
            EditorGUI.EndDisabledGroup();
            EditorGUI.BeginDisabledGroup(turnSeat < 0);
            if (GUILayout.Button(turnSeat < 0 ? "Give Insurance to the turn player" : $"Give Insurance to the turn player (seat {turnSeat + 1})"))
                Done(TrapFloorDevFixtures.GiveSeatAbility(host, turnSeat, "Insurance"));
            if (GUILayout.Button("Turn player: next to a face-down Fall Trap")) Done(TrapFloorDevFixtures.StageActivePawnNextToFaceDown(host, "Fall Trap"));
            if (GUILayout.Button("Turn player: next to a Spring that throws off the floor"))
                Done(TrapFloorDevFixtures.StageActivePawnNextToEdgeSpring(host));
            EditorGUI.EndDisabledGroup();
            if (GUILayout.Button($"Seat {seat + 1} (picked above): onto the tile waiting for Collapse"))
                Done(TrapFloorDevFixtures.PutSeatPawnOnCollapseTile(host, seat));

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
