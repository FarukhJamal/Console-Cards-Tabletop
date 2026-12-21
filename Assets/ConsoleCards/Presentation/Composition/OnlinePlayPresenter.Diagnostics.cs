using System.Collections.Generic;
using System.Text;
using ConsoleCards.Application.Authority;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Presentation.Interaction;
using UnityEngine;

namespace ConsoleCards.Presentation.Composition
{
    /// <summary>
    /// NET-DIAG (doc 37 §9): test-only counters of the table's own sync, written as one [NetDiag] table line every 5 s
    /// while <see cref="NetDiagnosticsSwitch"/> is on (a development build with netdiag.txt); counted always (a few int
    /// adds at events), written never otherwise. What each number means:
    /// <list type="bullet">
    /// <item>confirm: a guest's own command, from sending it to the host until the host's ordered copy comes back
    /// (the delay a player feels for an action; includes queueing behind tables and content).</item>
    /// <item>tables in / out: whole tables received / sent (with their size); pushes: whole tables a guest sent the host.</item>
    /// <item>piece fixes, replay refused, hash mismatches, gap skips: each way the tables went apart and were set right.</item>
    /// <item>poses: held-piece pose messages received, and the longest wait between two (10 a second is 100 ms).</item>
    /// <item>remote snaps: moving pieces another computer controls, set to its accepted state here (count, average and
    /// largest jump in world units); dice face changed: a die resting here on another face than the one its controller reported.</item>
    /// </list>
    /// No room code, chat, card or name is written.
    /// </summary>
    internal sealed partial class OnlinePlayPresenter
    {
        private readonly Dictionary<CommandId, float> diagSentAt = new Dictionary<CommandId, float>(64);
        private readonly StringBuilder diagLine = new StringBuilder(320);
        private float diagNextLog = -1f;
        private int diagConfirms;
        private float diagConfirmSum;
        private float diagConfirmMax;
        private int diagTablesIn;
        private int diagTablesOut;
        private int diagTablePushes;
        private long diagTableBytes;
        private int diagPieceFixes;
        private int diagReplayRefused;
        private int diagHashMismatches;
        private int diagGapSkips;
        private int diagPoseMessages;
        private float diagLastPoseAt = -1f;
        private float diagLongestPoseGap;

        // N1 (spec §10): whole tables by cause, and every change that reached MarkDirty (source line, accepted action kind).
        private readonly NetSyncCensus census = new NetSyncCensus();
        private int diagCensusLogs;

        private void CensusDirty(string callerFile, int callerLine, int kind)
        {
            if (!NetDiagnosticsSwitch.Enabled || !sharedTable || applying) return;
            if (census.NoteMutation(callerFile, callerLine, kind, dirty))
                Debug.Log($"[NetDiag] census: new whole-table change site {System.IO.Path.GetFileName(callerFile)}:{callerLine} "
                    + $"({CensusKindName(kind)}), {(hosting ? "host" : "guest")}, tick {NetDiagnosticsSwitch.Tick}.");
        }

        private static string CensusKindName(int kind) =>
            kind == NetSyncCensus.SilentRevisionKind ? "silent revision"
            : kind == NetSyncCensus.NoKind ? "no kind"
            : ((ConsoleCards.Core.Domain.Match.AuthoritativeActionKind)kind).ToString();

        // R1 (doc 78): a step that took long enough to be felt (a frame is 16 ms) gets one line, with diagnostics on only.
        private const double DiagSlowStepMs = 15d;

        private static long DiagStart() => NetDiagnosticsSwitch.Enabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

        private void DiagEnd(long started, string what)
        {
            if (started == 0L) return;
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000d / System.Diagnostics.Stopwatch.Frequency;
            if (ms >= DiagSlowStepMs)
                Debug.Log($"[NetDiag] slow step ({(hosting ? "host" : "guest")}): {what} took {ms:0} ms, tick {NetDiagnosticsSwitch.Tick}.");
        }

        private void DiagCommandSent(object command)
        {
            if (!NetDiagnosticsSwitch.Enabled) return;
            CommandId id = Replicated.ContextOf(command).Id;
            if (id.IsEmpty) return;
            if (diagSentAt.Count >= 256) diagSentAt.Clear(); // commands the host never sent back (a table replaced them)
            diagSentAt[id] = Time.unscaledTime;
        }

        // R4: a command the host answered with "not run" is no longer waited for.
        private void DiagCommandDropped(CommandId id)
        {
            if (NetDiagnosticsSwitch.Enabled) diagSentAt.Remove(id);
        }

        private void DiagCommandConfirmed(object command)
        {
            if (!NetDiagnosticsSwitch.Enabled) return;
            CommandId id = Replicated.ContextOf(command).Id;
            if (!diagSentAt.TryGetValue(id, out float sent)) return;
            diagSentAt.Remove(id);
            float ms = (Time.unscaledTime - sent) * 1000f;
            diagConfirms++;
            diagConfirmSum += ms;
            if (ms > diagConfirmMax) diagConfirmMax = ms;
        }

        private void DiagTableOut(int bytes, bool push, WholeTableCause cause)
        {
            census.NoteTableOut(cause, bytes, push); // N1: by cause (counted always; written only with netdiag.txt)
            if (push) diagTablePushes++;
            else diagTablesOut++;
            diagTableBytes += bytes;
        }

        private void DiagTableIn(int bytes)
        {
            diagTablesIn++;
            diagTableBytes += bytes;
        }

        private void DiagPoses(float now)
        {
            diagPoseMessages++;
            if (diagLastPoseAt >= 0f && now - diagLastPoseAt > diagLongestPoseGap && now - diagLastPoseAt < 2f)
                diagLongestPoseGap = now - diagLastPoseAt; // a pause between two drags is not a gap
            diagLastPoseAt = now;
        }

        // ---------- M0 (doc 37 §11): stages of a confirm, whole-table applies, clicks ----------

        private int diagInboxCount;
        private float diagInboxSum;
        private float diagInboxMax;
        private int diagHostCommands;
        private double diagHostCommandSum;
        private double diagHostCommandMax;
        private string diagApplyPurchaseBefore;
        private bool diagApplyPaymentBefore;
        private long diagApplyRevisionBefore;
        private long diagApplyFrom;
        private readonly List<UnityEngine.EventSystems.RaycastResult> diagHits = new List<UnityEngine.EventSystems.RaycastResult>(16);
        private UnityEngine.EventSystems.PointerEventData diagPointer;

        // Stage: a message's wait in this computer's inbox before the table read it (frames, a rebuild, the 64-a-frame budget).
        private void DiagInboxWait(float seconds)
        {
            if (!NetDiagnosticsSwitch.Enabled) return;
            float ms = seconds * 1000f;
            diagInboxCount++;
            diagInboxSum += ms;
            if (ms > diagInboxMax) diagInboxMax = ms;
        }

        // Stage: the host's own work on a guest's command (checks, replay, send on), from the Stopwatch timestamp taken before.
        private void DiagHostCommand(long startTimestamp)
        {
            if (!NetDiagnosticsSwitch.Enabled) return;
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - startTimestamp) * 1000d / System.Diagnostics.Stopwatch.Frequency;
            diagHostCommands++;
            diagHostCommandSum += ms;
            if (ms > diagHostCommandMax) diagHostCommandMax = ms;
        }

        // A whole table is about to replace this computer's table (it rebuilds every view): what was open here before.
        private void DiagTableApplyBegin(OnlineTableSetup setup)
        {
            if (!NetDiagnosticsSwitch.Enabled) return;
            diagApplyPurchaseBefore = host.pendingPurchaseDefinitionStableId;
            diagApplyPaymentBefore = host.pendingControllerPurchaseState != null && host.pendingControllerPurchaseState.IsActive;
            diagApplyRevisionBefore = host.matchState != null ? host.matchState.Revision : -1;
            diagApplyFrom = setup != null ? setup.Revision : -1;
        }

        private void DiagTableApplyEnd(bool ok)
        {
            if (!NetDiagnosticsSwitch.Enabled) return;
            bool hadPick = !string.IsNullOrEmpty(diagApplyPurchaseBefore);
            bool hasPick = !string.IsNullOrEmpty(host.pendingPurchaseDefinitionStableId);
            bool hasPayment = host.pendingControllerPurchaseState != null && host.pendingControllerPurchaseState.IsActive;
            Debug.Log($"[NetDiag] whole table applied ({(hosting ? "a guest's push, on the host" : "from the host")}, {(ok ? "shown" : "failed")}): "
                + $"revision {diagApplyRevisionBefore} -> {(host.matchState != null ? host.matchState.Revision : -1)} (packet {diagApplyFrom}), tick {NetDiagnosticsSwitch.Tick}; "
                + $"purchase card pick {(hadPick ? "open" : "none")} -> {(hasPick ? "kept" : hadPick ? "LOST" : "none")}; "
                + $"payment {(diagApplyPaymentBefore ? "active" : "none")} -> {(hasPayment ? "active" : "none")}.");
        }

        // F (doc 37 §11): where a left click landed in the UI, and how many EventSystems there are. Only on a click.
        private void DiagClick()
        {
            UnityEngine.InputSystem.Mouse mouse = UnityEngine.InputSystem.Mouse.current;
            if (mouse == null || !mouse.leftButton.wasPressedThisFrame) return;
            UnityEngine.EventSystems.EventSystem events = UnityEngine.EventSystems.EventSystem.current;
            int systems = Object.FindObjectsByType<UnityEngine.EventSystems.EventSystem>().Length;
            Vector2 at = mouse.position.ReadValue();
            string top = "nothing";
            int hits = 0;
            if (events != null)
            {
                diagPointer ??= new UnityEngine.EventSystems.PointerEventData(events);
                diagPointer.position = at;
                diagHits.Clear();
                events.RaycastAll(diagPointer, diagHits);
                hits = diagHits.Count;
                if (hits > 0)
                {
                    GameObject first = diagHits[0].gameObject;
                    top = $"'{first.name}' under '{first.transform.root.name}'";
                }
            }

            Debug.Log($"[NetDiag] click at ({at.x:0},{at.y:0}): top UI {top}, {hits} UI hit(s); event systems {systems}, "
                + $"current {(events != null ? (events.isActiveAndEnabled ? "on" : "OFF") : "none")}, "
                + $"selected '{(events != null && events.currentSelectedGameObject != null ? events.currentSelectedGameObject.name : "none")}'.");
        }

        private void TickNetDiagnostics(float now)
        {
            if (NetDiagnosticsSwitch.Enabled) DiagClick(); // M0: clicks are logged with or without a shared table
            if (!NetDiagnosticsSwitch.Enabled || !sharedTable) return;
            if (diagNextLog < 0f) diagNextLog = now + NetDiagnosticsSwitch.LogSeconds;
            if (now < diagNextLog) return;
            diagNextLog = now + NetDiagnosticsSwitch.LogSeconds;
            PhysicalLooseObject.TakeRemoteSnapStats(out int snaps, out float snapAverage, out float snapLargest, out int faceChanges);
            PhysicalLooseObject.TakeRemoteEaseStats(out int eases, out float easeAverage, out float easeLargest, out int posesLate); // R5
            diagLine.Clear();
            diagLine.Append("[NetDiag] table (").Append(hosting ? "host" : "guest").Append("): confirm ");
            if (diagConfirms > 0)
                diagLine.Append(diagConfirms).Append("× avg ").Append(Mathf.RoundToInt(diagConfirmSum / diagConfirms))
                    .Append(" ms max ").Append(Mathf.RoundToInt(diagConfirmMax)).Append(" ms");
            else diagLine.Append("none");
            diagLine.Append("; tables in ").Append(diagTablesIn).Append(" out ").Append(diagTablesOut)
                .Append(" pushes ").Append(diagTablePushes).Append(" (").Append(diagTableBytes / 1024).Append(" KB)")
                .Append("; piece fixes ").Append(diagPieceFixes)
                .Append("; replay refused ").Append(diagReplayRefused)
                .Append("; hash mismatches ").Append(diagHashMismatches)
                // R4: the exact check after a host command, requests the host answered with "not run", requests waiting.
                .Append("; revision mismatches ").Append(diagRevisionMismatches)
                .Append("; requests refused ").Append(diagRequestsRefused)
                .Append(" waiting ").Append(host.ReplicatedIfMade != null ? host.ReplicatedIfMade.PendingRequestCount : 0)
                .Append("; gap skips ").Append(diagGapSkips)
                // R5: pose messages that came in (20 a second per moving sender is the full rate), the longest wait
                // between two, and poses dropped for coming after a newer one. A rest of another computer's piece is
                // eased onto (how far the picture was off); a "snap" is one that was still placed at once.
                .Append("; poses ").Append(diagPoseMessages).Append(" (")
                .Append((diagPoseMessages / Mathf.Max(0.001f, NetDiagnosticsSwitch.LogSeconds)).ToString("0.0")).Append("/s, longest gap ")
                .Append(Mathf.RoundToInt(diagLongestPoseGap * 1000f)).Append(" ms, late ").Append(posesLate).Append(")")
                .Append("; remote eases ").Append(eases);
            if (eases > 0)
                diagLine.Append(" (avg ").Append(easeAverage.ToString("0.00")).Append(" units, max ")
                    .Append(easeLargest.ToString("0.00")).Append(" units)");
            diagLine.Append("; remote snaps ").Append(snaps);
            if (snaps > 0)
                diagLine.Append(" (avg ").Append(snapAverage.ToString("0.00")).Append(" units, max ")
                    .Append(snapLargest.ToString("0.00")).Append(" units)");
            diagLine.Append("; dice face changed ").Append(faceChanges)
                .Append("; waiting for host ").Append(Replicated.UnconfirmedCount);
            // M0: two stages of a confirm measured here; the network both ways is the rest of the guest's confirm time.
            diagLine.Append("; inbox wait ");
            if (diagInboxCount > 0)
                diagLine.Append("avg ").Append(Mathf.RoundToInt(diagInboxSum / diagInboxCount)).Append(" ms max ")
                    .Append(Mathf.RoundToInt(diagInboxMax)).Append(" ms");
            else diagLine.Append("none");
            if (hosting)
            {
                diagLine.Append("; host work ");
                if (diagHostCommands > 0)
                    diagLine.Append(diagHostCommands).Append("× avg ").Append((diagHostCommandSum / diagHostCommands).ToString("0.0"))
                        .Append(" ms max ").Append(diagHostCommandMax.ToString("0.0")).Append(" ms");
                else diagLine.Append("none");
            }

            diagLine.Append("; revision ").Append(host.matchState != null ? host.matchState.Revision : -1)
                .Append("; tick ").Append(NetDiagnosticsSwitch.Tick)
                .Append("; whole tables by cause: ").Append(census.TakeWindow()); // N1
            diagInboxCount = diagHostCommands = 0;
            diagInboxSum = diagInboxMax = 0f;
            diagHostCommandSum = diagHostCommandMax = 0d;
            Debug.Log(diagLine.ToString());
            if (++diagCensusLogs % 12 == 0 && census.MutationSiteCount > 0) // N1: the census totals once a minute
                Debug.Log("[NetDiag] census totals: " + census.DescribeMutations(CensusKindName));
            diagConfirms = 0;
            diagConfirmSum = diagConfirmMax = 0f;
            diagTablesIn = diagTablesOut = diagTablePushes = 0;
            diagTableBytes = 0;
            diagPieceFixes = diagReplayRefused = diagHashMismatches = diagGapSkips = diagPoseMessages = 0;
            diagRevisionMismatches = diagRequestsRefused = 0; // R4
            diagLongestPoseGap = 0f;
        }
    }
}
