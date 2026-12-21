using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using ConsoleCards.Application.Authority;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// N1 (owner approval 2026-12-12): the link figures, the census, and the static inventory of every source line that
    /// can reach the whole-table fallback (spec §10 and §17 C5). Pure: no scene, no network.
    /// </summary>
    public sealed class NetworkObservabilityTests
    {
        // ---------- quality and staleness ----------

        [Test]
        public void Quality_FollowsTheSpecThresholds()
        {
            Assert.AreEqual(NetworkLinkQuality.Unknown, NetworkLinkPolicy.Classify(-1, -1, false));
            Assert.AreEqual(NetworkLinkQuality.Good, NetworkLinkPolicy.Classify(79, 19, false));
            Assert.AreEqual(NetworkLinkQuality.Fair, NetworkLinkPolicy.Classify(80, 0, false));
            Assert.AreEqual(NetworkLinkQuality.Fair, NetworkLinkPolicy.Classify(40, 20, false), "jitter alone lowers a fast link");
            Assert.AreEqual(NetworkLinkQuality.Poor, NetworkLinkPolicy.Classify(150, 0, false));
            Assert.AreEqual(NetworkLinkQuality.Poor, NetworkLinkPolicy.Classify(60, 40, false));
            Assert.AreEqual(NetworkLinkQuality.Fair, NetworkLinkPolicy.Classify(100, -1, false), "unknown jitter counts as none");
        }

        [Test]
        public void Quality_StaleMeasurementIsPoorWhateverTheLastFigure()
        {
            Assert.AreEqual(NetworkLinkQuality.Poor, NetworkLinkPolicy.Classify(20, 0, true));
            Assert.AreEqual(NetworkLinkQuality.Poor, NetworkLinkPolicy.Classify(-1, -1, true));
        }

        [Test]
        public void ConnectedPeer_SilentPastTheStaleTime_IsUnresponsive()
        {
            Assert.AreEqual(NetworkLinkState.Connected, NetworkLinkPolicy.ConnectedState(NetworkLinkPolicy.StaleSeconds));
            Assert.AreEqual(NetworkLinkState.Unresponsive, NetworkLinkPolicy.ConnectedState(NetworkLinkPolicy.StaleSeconds + 0.1f));
        }

        [Test]
        public void DisplayRtt_PrefersTheApplicationFigure()
        {
            NetworkLinkStatus status = NetworkLinkStatus.None;
            Assert.AreEqual(-1, status.DisplayRttMs);
            status.TransportRttMs = 70;
            Assert.AreEqual(70, status.DisplayRttMs);
            status.AppRttMs = 84;
            Assert.AreEqual(84, status.DisplayRttMs);
        }

        // ---------- round trips ----------

        [Test]
        public void RoundTripWindow_JitterIsMeanAbsoluteChange()
        {
            RoundTripWindow window = new RoundTripWindow();
            Assert.AreEqual(-1, window.Latest);
            Assert.AreEqual(-1, window.Jitter());
            window.Add(100);
            Assert.AreEqual(-1, window.Jitter(), "one sample has no jitter");
            window.Add(120);
            window.Add(100);
            Assert.AreEqual(100, window.Latest);
            Assert.AreEqual(20, window.Jitter());
        }

        [Test]
        public void RoundTripWindow_KeepsOnlyTheNewestEight()
        {
            RoundTripWindow window = new RoundTripWindow();
            for (int i = 0; i < 4; i++) window.Add(500); // these four fall out
            for (int i = 0; i < RoundTripWindow.Size; i++) window.Add(50);
            Assert.AreEqual(RoundTripWindow.Size, window.Count);
            Assert.AreEqual(0, window.Jitter());
            Assert.AreEqual(50, window.Latest);
        }

        [Test]
        public void AliveEcho_MatchesItsNumberAndTimesTheRoundTrip()
        {
            AliveEchoTracker tracker = new AliveEchoTracker();
            ushort number = tracker.NextSent(10f);
            Assert.AreEqual(120, tracker.Answered(number, 10.12f));
            Assert.AreEqual(-1, tracker.Answered(number, 10.2f), "the same echo twice counts once");
        }

        [Test]
        public void AliveEcho_RejectsStaleAndUnknownSamples()
        {
            AliveEchoTracker tracker = new AliveEchoTracker();
            ushort first = tracker.NextSent(1f);
            ushort second = tracker.NextSent(3f);
            Assert.AreEqual(50, tracker.Answered(second, 3.05f));
            Assert.AreEqual(-1, tracker.Answered(first, 3.1f), "an echo older than the newest answered one is stale");
            Assert.AreEqual(-1, tracker.Answered(unchecked((ushort)(second + 5)), 3.2f), "a number never sent");
        }

        [Test]
        public void AliveEcho_SurvivesTheSixteenBitWrap()
        {
            AliveEchoTracker tracker = new AliveEchoTracker();
            double now = 0d; // past 36 hours of session time
            for (int i = 0; i < ushort.MaxValue + 3; i++)
            {
                now += 2d;
                ushort number = tracker.NextSent(now);
                Assert.AreEqual(10, tracker.Answered(number, now + 0.01d), $"sample {i}");
            }
        }

        [Test]
        public void AliveEcho_ResetForgetsWhatWasSent()
        {
            AliveEchoTracker tracker = new AliveEchoTracker();
            ushort number = tracker.NextSent(1f);
            tracker.Reset();
            Assert.AreEqual(-1, tracker.Answered(number, 1.1f));
        }

        // ---------- the room's figures on the wire ----------

        [Test]
        public void LinkWire_RoundTripsEveryField()
        {
            Guid player = Guid.NewGuid();
            NetworkLinkStatus sent = new NetworkLinkStatus
            {
                State = NetworkLinkState.Unresponsive,
                Quality = NetworkLinkQuality.Fair,
                TransportRttMs = 97,
                AppRttMs = 112,
                JitterMs = -1,
                Relayed = true,
                IsStale = true,
                MeasurementAgeSeconds = 7.3f,
            };

            byte[] bytes;
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                writer.Write((byte)99); // something before it
                NetworkLinkWire.Write(writer, player, sent);
                writer.Flush();
                bytes = stream.ToArray();
            }

            Assert.AreEqual(1 + NetworkLinkWire.EntryBytes, bytes.Length);
            Assert.IsTrue(NetworkLinkWire.TryRead(bytes, 1, out Guid readPlayer, out NetworkLinkStatus read));
            Assert.AreEqual(player, readPlayer);
            Assert.AreEqual(sent.State, read.State);
            Assert.AreEqual(sent.Quality, read.Quality);
            Assert.AreEqual(97, read.TransportRttMs);
            Assert.AreEqual(112, read.AppRttMs);
            Assert.AreEqual(-1, read.JitterMs);
            Assert.IsTrue(read.Relayed);
            Assert.IsTrue(read.IsStale);
            Assert.AreEqual(7.3f, read.MeasurementAgeSeconds, 0.001f);
            Assert.IsFalse(NetworkLinkWire.TryRead(bytes, 2, out _, out _), "a cut entry is not read");
        }

        [Test]
        public void LinkWire_ClampsHugeFiguresAndKeepsUnknown()
        {
            Assert.AreEqual(ushort.MaxValue - 1, NetworkLinkWire.ToWire(int.MaxValue));
            Assert.AreEqual(-1, NetworkLinkWire.FromWire(NetworkLinkWire.ToWire(-5)));
            Assert.AreEqual(0, NetworkLinkWire.FromWire(NetworkLinkWire.ToWire(0)));
        }

        // ---------- room-loss signal (reported only) ----------

        [Test]
        public void RoomCloudWatch_NeverValidNeverRaisesAnAlarm()
        {
            RoomCloudWatch watch = new RoomCloudWatch();
            for (float t = 0f; t < 60f; t += 1f) watch.Sample(true, false, t);
            Assert.IsFalse(watch.IsOffline);
        }

        [Test]
        public void RoomCloudWatch_ReportsOnlyAfterTheConfirmTime()
        {
            RoomCloudWatch watch = new RoomCloudWatch();
            watch.Sample(true, true, 0f);
            Assert.IsFalse(watch.Sample(true, false, 1f));
            Assert.IsFalse(watch.Sample(true, false, 1f + RoomCloudWatch.ConfirmSeconds - 0.1f));
            Assert.IsTrue(watch.Sample(true, false, 1f + RoomCloudWatch.ConfirmSeconds), "a change is reported once");
            Assert.IsTrue(watch.IsOffline);
            Assert.IsFalse(watch.Sample(true, false, 20f));
            Assert.IsTrue(watch.Sample(true, true, 21f), "valid again is reported too");
            Assert.IsFalse(watch.IsOffline);
        }

        [Test]
        public void RoomCloudWatch_ABriefBlipIsNotALoss()
        {
            RoomCloudWatch watch = new RoomCloudWatch();
            watch.Sample(true, true, 0f);
            watch.Sample(true, false, 1f);
            watch.Sample(true, true, 3f);
            watch.Sample(true, false, 4f);
            watch.Sample(true, false, 8f);
            Assert.IsFalse(watch.IsOffline, "the confirm time restarts after each valid sample");
        }

        [Test]
        public void RoomCloudWatch_LeavingTheRoomClearsIt()
        {
            RoomCloudWatch watch = new RoomCloudWatch();
            watch.Sample(true, true, 0f);
            watch.Sample(true, false, 10f);
            watch.Sample(true, false, 20f);
            Assert.IsTrue(watch.IsOffline);
            watch.Sample(false, false, 21f);
            Assert.IsFalse(watch.IsOffline);
            watch.Sample(true, false, 40f);
            Assert.IsFalse(watch.IsOffline, "a new room starts unseen");
        }

        // ---------- census ----------

        [Test]
        public void Census_CountsTablesByCauseAndDirection()
        {
            NetSyncCensus census = new NetSyncCensus();
            census.NoteTableOut(WholeTableCause.TurnEnd, 9000, false);
            census.NoteTableOut(WholeTableCause.TurnEnd, 9000, false);
            census.NoteTableOut(WholeTableCause.DirtyChange, 8000, true);
            census.NoteTableRequested(WholeTableCause.HashMismatch);
            Assert.AreEqual(2, census.SentCount(WholeTableCause.TurnEnd));
            Assert.AreEqual(1, census.PushedCount(WholeTableCause.DirtyChange));
            Assert.AreEqual(1, census.RequestedCount(WholeTableCause.HashMismatch));
            Assert.AreEqual(3, census.TotalTables);
            string window = census.TakeWindow();
            StringAssert.Contains("TurnEnd 2 out", window);
            StringAssert.Contains("DirtyChange 1 pushed", window);
            StringAssert.Contains("HashMismatch 1 asked", window);
            Assert.AreEqual("none", census.TakeWindow(), "the window clears");
            Assert.AreEqual(2, census.SentCount(WholeTableCause.TurnEnd), "the totals stay");
        }

        [Test]
        public void Census_OneDirtyCycleCountsARepeatingSiteOnce()
        {
            NetSyncCensus census = new NetSyncCensus();
            Assert.IsTrue(census.NoteMutation("C:/x/OnlinePlayPresenter.Table.cs", 428, NetSyncCensus.SilentRevisionKind, false));
            for (int frame = 0; frame < 30; frame++)
                Assert.IsFalse(census.NoteMutation("C:/x/OnlinePlayPresenter.Table.cs", 428, NetSyncCensus.SilentRevisionKind, true));
            Assert.AreEqual(1, census.MutationCount("OnlinePlayPresenter.Table.cs", 428));
            census.DirtyCycleEnded();
            census.NoteMutation("C:/x/OnlinePlayPresenter.Table.cs", 428, NetSyncCensus.SilentRevisionKind, true);
            Assert.AreEqual(2, census.MutationCount("OnlinePlayPresenter.Table.cs", 428), "a new cycle counts again");
        }

        [Test]
        public void Census_DifferentSitesAndKindsAreKeptApart()
        {
            NetSyncCensus census = new NetSyncCensus();
            census.NoteMutation("a/TableSessionService.cs", 1013, NetSyncCensus.NoKind, false);
            census.NoteMutation("a/TableSessionService.cs", 1013, NetSyncCensus.NoKind, true); // same site, still dirty: one
            census.NoteMutation("a/OnlinePlayPresenter.Table.cs", 477, 3, true);
            census.NoteMutation("a/OnlinePlayPresenter.Table.cs", 477, 4, true);
            Assert.AreEqual(3, census.MutationSiteCount);
            string text = census.DescribeMutations(kind => "kind" + kind);
            StringAssert.Contains("TableSessionService.cs:1013 no kind ×1", text);
            StringAssert.Contains("OnlinePlayPresenter.Table.cs:477 kind3 ×1", text);
            StringAssert.Contains("OnlinePlayPresenter.Table.cs:477 kind4 ×1", text);
        }

        // ---------- static inventory (spec §10 and §17 C5) ----------

        // Every source file that calls MarkDirty / MarkDirtyFrom, and how many times. A new call is a new way into the
        // whole-table fallback: classify it in spec §10 (M1–M12), then update this list.
        private static readonly Dictionary<string, int> MarkDirtyCallers = new Dictionary<string, int>
        {
            { "OnlinePlayPresenter.Table.cs", 4 }, // M5 silent revision, M7 out-of-door acceptance, M8, the forwarding overload
            // M1/M2 (marks and toys, TableSessionService) and M9 (KeepUnsentMarks): N2a, drawings changes (MsgMarks)
            // R4 (doc 78): M3 (the floor handed to the players) is a command of the table's stream now, not a dirty table.
            { "TrapFloorDevFixtures.cs", 1 },      // M11 development fixtures
        };

        // Revision changes that raise no event: only the per-frame revision check sees them (spec §10 M5).
        private static readonly Dictionary<string, int> SilentRevisionCallers = new Dictionary<string, int>
        {
            { "TrapFloorFloorfall.cs", 2 },
            { "TrapFloorFloormasterLifecycle.cs", 2 },
            { "TrapFloorRoundOrchestration.cs", 3 },
            { "SharedTableChanges.cs", 1 }, // N3b: a joined computer takes the host's revision with a turn's outcome
        };

        // Presentation code that advances the revision itself, outside a command (spec §10 M6).
        private static readonly Dictionary<string, int> PresentationRevisionCallers = new Dictionary<string, int>
        {
            { "TrapFloorCartridge.cs", 1 },
        };

        [Test]
        public void Inventory_MarkDirtyCallSitesAreAllClassified()
        {
            AssertInventory(@"\bMarkDirty(From)?\s*\(", MarkDirtyCallers, null, "MarkDirty");
        }

        [Test]
        public void Inventory_SilentRevisionChangesAreAllClassified()
        {
            AssertInventory(@"\.AdvanceRevision\(\s*\)", SilentRevisionCallers, null, "AdvanceRevision()");
        }

        [Test]
        public void Inventory_PresentationRevisionChangesAreAllClassified()
        {
            AssertInventory(@"\.AdvanceRevision\(", PresentationRevisionCallers, "/Presentation/", "AdvanceRevision( in Presentation");
        }

        [Test]
        public void Inventory_EveryWholeTableSendNamesARealCause()
        {
            Regex call = new Regex(@"\b(SendWholeTable|SendTable|BroadcastTable|PushTableToHost|RequestTable)\s*\(");
            List<string> missing = new List<string>();
            int calls = 0;
            foreach (SourceLine line in CodeLines())
            {
                if (!call.IsMatch(line.Code) || line.Code.Contains("private void ")) continue;
                if (!line.File.Contains("OnlinePlayPresenter")) continue;
                calls++;
                bool forwards = line.Code.Contains("(null, cause)") || line.Code.Contains("(cause)");
                if (line.Code.Contains("WholeTableCause.Unspecified") || (!line.Code.Contains("WholeTableCause.") && !forwards))
                    missing.Add($"{Path.GetFileName(line.File)}:{line.Number}: {line.Code.Trim()}");
            }

            Assert.Greater(calls, 20, "the scan found the whole-table call sites");
            Assert.IsEmpty(missing, "each whole-table send or request names its cause:\n" + string.Join("\n", missing));
        }

        private static void AssertInventory(string pattern, Dictionary<string, int> expected, string folder, string what)
        {
            Regex regex = new Regex(pattern);
            Dictionary<string, int> found = new Dictionary<string, int>();
            foreach (SourceLine line in CodeLines())
            {
                if (folder != null && !line.File.Replace('\\', '/').Contains(folder)) continue;
                if (Regex.IsMatch(line.Code, @"\b(void|long|int)\s+(MarkDirty|MarkDirtyFrom|AdvanceRevision)\b")) continue; // a definition
                int count = regex.Matches(line.Code).Count;
                if (count == 0) continue;
                string name = Path.GetFileName(line.File);
                found[name] = (found.TryGetValue(name, out int before) ? before : 0) + count;
            }

            List<string> problems = new List<string>();
            foreach (KeyValuePair<string, int> pair in found)
            {
                if (!expected.TryGetValue(pair.Key, out int want)) problems.Add($"{pair.Key}: {pair.Value} new {what} call(s), not in the inventory");
                else if (want != pair.Value) problems.Add($"{pair.Key}: {pair.Value} {what} call(s), the inventory says {want}");
            }

            foreach (KeyValuePair<string, int> pair in expected)
            {
                if (!found.ContainsKey(pair.Key)) problems.Add($"{pair.Key}: no {what} call any more (update the inventory and spec §10)");
            }

            Assert.IsEmpty(problems, $"{what} inventory (spec §10):\n" + string.Join("\n", problems));
        }

        private struct SourceLine
        {
            public string File;
            public int Number;
            public string Code;
        }

        // Every non-comment line of the game's own C# (tests excluded), with // comments and string literals removed.
        private static IEnumerable<SourceLine> CodeLines()
        {
            string root = Path.Combine(UnityEngine.Application.dataPath, "ConsoleCards");
            foreach (string file in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                string normalized = file.Replace('\\', '/');
                if (normalized.Contains("/Tests/")) continue;
                string[] lines = File.ReadAllLines(file);
                bool inBlock = false;
                for (int i = 0; i < lines.Length; i++)
                {
                    string code = lines[i];
                    if (inBlock)
                    {
                        int end = code.IndexOf("*/", StringComparison.Ordinal);
                        if (end < 0) continue;
                        code = code.Substring(end + 2);
                        inBlock = false;
                    }

                    code = Regex.Replace(code, "\"(?:[^\"\\\\]|\\\\.)*\"", "\"\"");
                    int comment = code.IndexOf("//", StringComparison.Ordinal);
                    if (comment >= 0) code = code.Substring(0, comment);
                    int block = code.IndexOf("/*", StringComparison.Ordinal);
                    if (block >= 0)
                    {
                        inBlock = code.IndexOf("*/", block, StringComparison.Ordinal) < 0;
                        code = code.Substring(0, block);
                    }

                    if (code.Trim().Length == 0) continue;
                    yield return new SourceLine { File = file, Number = i + 1, Code = code };
                }
            }
        }
    }
}
