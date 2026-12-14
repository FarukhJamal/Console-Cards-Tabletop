using System;
using System.Globalization;
using System.IO;

namespace ConsoleCards.Application.Authority
{
    /// <summary>
    /// NET-DIAG (doc 37 §9, owner "Yes, plan the tests", 2026-12-07): test-only network diagnostics. Off unless a
    /// development build (or the Editor) finds the file <see cref="FileName"/> beside the game (the build folder; the
    /// project folder in the Editor). Read once at start. An empty file turns on the 5-second [NetDiag] log lines; these
    /// lines in it also make Fusion simulate a worse network for this computer (Fusion's own NetworkConditions):
    /// <c>delay=150</c> (ms), <c>jitter=50</c> (ms, added at random), <c>loss=5</c> (percent). A release build never
    /// reads the file. The lines never name a room code, chat or a card.
    /// </summary>
    public static class NetDiagnosticsSwitch
    {
        public const string FileName = "netdiag.txt";
        public const float LogSeconds = 5f;

        /// <summary>True when the [NetDiag] lines are written on this computer.</summary>
        public static bool Enabled { get; private set; }

        public static float DelayMs { get; private set; }
        public static float JitterMs { get; private set; }
        public static float LossPercent { get; private set; }

        /// <summary>M0: a correction of a piece another computer controls at least this far (world units) gets its own line.</summary>
        public const float LargeCorrectionUnits = 1f;

        /// <summary>M0: the room runner's current simulation tick (set by the probe every frame; 0 with no room).</summary>
        public static int Tick { get; set; }

        /// <summary>True when a worse network is simulated on this computer.</summary>
        public static bool SimulatesNetwork => Enabled && (DelayMs > 0f || JitterMs > 0f || LossPercent > 0f);

        /// <summary>Reads the file (once per start); false when there is none. Only call it in a development build.</summary>
        public static bool Load(string folder)
        {
            Enabled = false;
            DelayMs = JitterMs = LossPercent = 0f;
            if (string.IsNullOrEmpty(folder)) return false;
            string path = Path.Combine(folder, FileName);
            if (!File.Exists(path)) return false;
            Enabled = true;
            foreach (string raw in File.ReadAllLines(path))
            {
                string line = raw.Trim();
                int equals = line.IndexOf('=');
                if (line.Length == 0 || line[0] == '#' || equals <= 0) continue;
                string key = line.Substring(0, equals).Trim().ToLowerInvariant();
                if (!float.TryParse(line.Substring(equals + 1).Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value)) continue;
                value = Math.Max(0f, value);
                if (key == "delay") DelayMs = Math.Min(value, 2000f);
                else if (key == "jitter") JitterMs = Math.Min(value, 1000f);
                else if (key == "loss") LossPercent = Math.Min(value, 50f);
            }

            return true;
        }

        public static string Describe() =>
            SimulatesNetwork
                ? $"simulated network: delay {DelayMs:0} ms, jitter up to {JitterMs:0} ms, loss {LossPercent:0.#}%"
                : "no simulated network";
    }
}
