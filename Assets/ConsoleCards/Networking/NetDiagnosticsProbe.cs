using System;
using ConsoleCards.Application.Authority;
using Fusion;
using UnityEngine;

namespace ConsoleCards.Networking
{
    /// <summary>
    /// NET-DIAG (doc 37 §7 and §9): test-only. Added to a room's runner only when <see cref="NetDiagnosticsSwitch"/> is on
    /// (a development build with netdiag.txt). Once a second it samples Fusion's round-trip time; every 5 s it writes one
    /// [NetDiag] link line: the tick rate, Direct or Relayed, and the RTT (min / average / max over the 5 s).
    /// The RTT is <see cref="NetworkRunner.GetPlayerRtt"/>: Fusion's transport round trip, which includes the processing
    /// time on the other computer (so it reads a little higher than a ping). The host sees each guest's; a guest sees only
    /// its own (to the host). Connections are named by Fusion's connection number only. Nothing is allocated per frame.
    /// </summary>
    internal sealed class NetDiagnosticsProbe : MonoBehaviour
    {
        private const int MaxLinks = 16;
        private const float SampleSeconds = 1f;

        private NetworkRunner runner;
        private float nextSample;
        private float nextLog;
        private readonly int[] linkIds = new int[MaxLinks];
        private readonly int[] samples = new int[MaxLinks];
        private readonly double[] sum = new double[MaxLinks];
        private readonly double[] min = new double[MaxLinks];
        private readonly double[] max = new double[MaxLinks];
        private readonly bool[] relayed = new bool[MaxLinks];
        private int links;
        private readonly System.Text.StringBuilder line = new System.Text.StringBuilder(256);

        internal void Watch(NetworkRunner watched)
        {
            runner = watched;
            nextSample = Time.unscaledTime + SampleSeconds;
            nextLog = Time.unscaledTime + NetDiagnosticsSwitch.LogSeconds;
        }

        /// <summary>The room's config with Fusion's network simulation set from netdiag.txt (off when it asks for none).</summary>
        internal static NetworkProjectConfig ApplyConditions(NetworkProjectConfig config)
        {
            if (config == null) return null;
            try
            {
                config.NetworkConditions = Conditions(config.NetworkConditions);
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[NetDiag] The simulated network could not be set: " + exception.Message);
            }

            return config;
        }

        private static NetworkSimulationConfiguration Conditions(NetworkSimulationConfiguration conditions)
        {
            conditions.Enabled = NetDiagnosticsSwitch.SimulatesNetwork;
            if (conditions.Enabled)
            {
                float delay = NetDiagnosticsSwitch.DelayMs / 1000f;
                conditions.DelayMin = delay;
                conditions.DelayMax = delay;
                conditions.DelayPeriod = 0f;
                conditions.DelayThreshold = 0f;
                conditions.AdditionalJitter = NetDiagnosticsSwitch.JitterMs / 1000f;
                float loss = NetDiagnosticsSwitch.LossPercent / 100f;
                conditions.LossChanceMin = loss;
                conditions.LossChanceMax = loss;
                conditions.LossChancePeriod = 0f;
                conditions.LossChanceThreshold = 0f;
                conditions.AdditionalLoss = 0f;
                Debug.Log($"[NetDiag] This computer's room connection uses a {NetDiagnosticsSwitch.Describe()}.");
            }

            return conditions;
        }

        // M0 (lifecycle, doc 37 §11 E): the runner's state as last logged, so a change gets one line.
        private int lastLifecycle = -1;

        private void Update()
        {
            if (runner == null) return;
            NetDiagnosticsSwitch.Tick = runner.IsRunning ? (int)runner.Tick : 0;
            // R1 (doc 78, the host's 1.5 s app round trips): a frame long enough to delay messages gets one line.
            float frame = Time.unscaledDeltaTime;
            if (frame >= 0.1f && runner.IsRunning)
                Debug.Log($"[NetDiag] slow frame ({(runner.IsServer ? "host" : "guest")}): {frame * 1000f:0} ms, tick {NetDiagnosticsSwitch.Tick}.");
            NoteLifecycle();
            if (!runner.IsRunning || !(runner.IsServer || runner.IsConnectedToServer)) return;
            float now = Time.unscaledTime;
            if (now >= nextSample)
            {
                nextSample = now + SampleSeconds;
                Sample();
            }

            if (now >= nextLog)
            {
                nextLog = now + NetDiagnosticsSwitch.LogSeconds;
                Log();
            }
        }

        // M0: running / cloud ready / connected to the host / session valid / session open, as bits; one line per change
        // (the host losing its Photon room while its direct links keep running shows here as "cloud no").
        private void NoteLifecycle()
        {
            bool running = runner.IsRunning;
            bool cloud = running && runner.IsCloudReady;
            bool connected = running && (runner.IsServer || runner.IsConnectedToServer);
            bool valid = running && runner.SessionInfo != null && runner.SessionInfo.IsValid;
            bool open = valid && runner.SessionInfo.IsOpen;
            int bits = (running ? 1 : 0) | (cloud ? 2 : 0) | (connected ? 4 : 0) | (valid ? 8 : 0) | (open ? 16 : 0);
            if (bits == lastLifecycle) return;
            lastLifecycle = bits;
            Debug.Log($"[NetDiag] lifecycle ({(running && runner.IsServer ? "host" : "guest")}): running {Yes(running)}, cloud ready {Yes(cloud)}, "
                + $"connected {Yes(connected)}, session valid {Yes(valid)}, open {Yes(open)}, players {(valid ? runner.SessionInfo.PlayerCount : 0)}, "
                + $"tick {NetDiagnosticsSwitch.Tick}, at {Time.unscaledTime:0.0} s");
        }

        private static string Yes(bool value) => value ? "yes" : "no";

        private void Sample()
        {
            if (runner.IsServer)
            {
                foreach (PlayerRef player in runner.ActivePlayers)
                {
                    if (player == runner.LocalPlayer) continue;
                    Add(player.RawEncoded, runner.GetPlayerRtt(player), runner.GetPlayerConnectionType(player) == ConnectionType.Relayed);
                }

                return;
            }

            Add(runner.LocalPlayer.RawEncoded, runner.GetPlayerRtt(runner.LocalPlayer), runner.CurrentConnectionType == ConnectionType.Relayed);
        }

        private void Add(int id, double rttSeconds, bool isRelayed)
        {
            if (rttSeconds <= 0d) return;
            int slot = -1;
            for (int i = 0; i < links; i++)
            {
                if (linkIds[i] == id) { slot = i; break; }
            }

            if (slot < 0)
            {
                if (links >= MaxLinks) return;
                slot = links++;
                linkIds[slot] = id;
                samples[slot] = 0;
            }

            double ms = rttSeconds * 1000d;
            if (samples[slot] == 0 || ms < min[slot]) min[slot] = ms;
            if (samples[slot] == 0 || ms > max[slot]) max[slot] = ms;
            if (samples[slot] == 0) sum[slot] = 0d;
            sum[slot] += ms;
            samples[slot]++;
            relayed[slot] = isRelayed;
        }

        private void Log()
        {
            line.Clear();
            // DeltaTime reads the RuntimeConfig, which a guest only has after the host's first state: at tick 0
            // (just back in the room) it threw InvalidOperationException, playtest 2026-12-22.
            double delta = NetDiagnosticsSwitch.Tick > 0 ? runner.DeltaTime : 0d;
            line.Append("[NetDiag] link: ").Append(runner.IsServer ? "host" : "guest")
                .Append(", tick ").Append(delta > 0d ? (int)Math.Round(1d / delta) : 0).Append(" Hz");
            if (links == 0) line.Append(", no RTT yet");
            for (int i = 0; i < links; i++)
            {
                if (samples[i] == 0) continue;
                line.Append(runner.IsServer ? "; guest connection " : "; to host (connection ").Append(linkIds[i])
                    .Append(runner.IsServer ? string.Empty : ")")
                    .Append(relayed[i] ? " Relayed" : " Direct")
                    .Append(" RTT ").Append(Math.Round(sum[i] / samples[i])).Append(" ms (min ")
                    .Append(Math.Round(min[i])).Append(", max ").Append(Math.Round(max[i])).Append(')');
                samples[i] = 0;
            }

            if (NetDiagnosticsSwitch.SimulatesNetwork) line.Append("; ").Append(NetDiagnosticsSwitch.Describe());
            Debug.Log(line.ToString());
        }
    }
}
