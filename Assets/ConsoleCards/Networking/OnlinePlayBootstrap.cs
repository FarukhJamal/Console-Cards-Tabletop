using System.Threading.Tasks;
using ConsoleCards.Application.Authority;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace ConsoleCards.Networking
{
    /// <summary>
    /// Tells the game that online play is in the build (MP-0): sets <see cref="MultiplayerSessions"/>'s factory when
    /// play starts, so the rest of the game never names Photon. In the Editor it also adds a connection check to the
    /// Console Cards menu (temporary, until the Lobby screen exists in MP-2).
    /// </summary>
    internal static class OnlinePlayBootstrap
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            FusionMultiplayerSession.Closing = false;
            quitAgreed = false;
            MultiplayerSessions.Reset();
            MultiplayerSessions.SetFactory(() => new FusionMultiplayerSession());
            // MP-2: leaving the game (or Play mode in the Editor) closes the connection; nothing reconnects after it.
            UnityEngine.Application.quitting -= LeaveOnQuit;
            UnityEngine.Application.quitting += LeaveOnQuit;
            UnityEngine.Application.wantsToQuit -= AskToQuit;
            UnityEngine.Application.wantsToQuit += AskToQuit;
            // NET-DIAG (doc 37 §9): test-only network diagnostics, development builds and the Editor only.
            if (Debug.isDebugBuild && NetDiagnosticsSwitch.Load(System.IO.Path.GetDirectoryName(UnityEngine.Application.dataPath)))
            {
                OpenSessionLog(System.IO.Path.GetDirectoryName(UnityEngine.Application.dataPath));
                Debug.Log($"[NetDiag] On ({NetDiagnosticsSwitch.FileName} found): {NetDiagnosticsSwitch.Describe()}.");
            }
        }

        // R1 (doc 78, owner 2026-12-21: "the host's side was never available"): with netdiag.txt on, this computer's own
        // log is also written to Logs/session-<time>.log beside the game (the project folder in the Editor, which git
        // ignores; the build folder otherwise), so the host's side of a playtest can be read afterwards. The lines are
        // the game's ordinary log lines (no room code, chat or hidden card is ever logged). Off without netdiag.txt.
        private static System.IO.StreamWriter sessionLog;
        private static readonly object sessionLogGate = new object();

        private static void OpenSessionLog(string folder)
        {
            try
            {
                lock (sessionLogGate)
                {
                    if (sessionLog != null) return;
                    string logs = System.IO.Path.Combine(folder, "Logs");
                    System.IO.Directory.CreateDirectory(logs);
                    string path = System.IO.Path.Combine(logs, "session-" + System.DateTime.Now.ToString("yyyyMMdd-HHmmss")
                        + "-" + System.Diagnostics.Process.GetCurrentProcess().Id + ".log"); // two copies started together get two files
                    sessionLog = new System.IO.StreamWriter(path, false, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
                }

                UnityEngine.Application.logMessageReceivedThreaded -= WriteSessionLog;
                UnityEngine.Application.logMessageReceivedThreaded += WriteSessionLog;
                UnityEngine.Application.quitting -= CloseSessionLog;
                UnityEngine.Application.quitting += CloseSessionLog;
            }
            catch (System.Exception exception)
            {
                Debug.LogWarning("[NetDiag] The session log could not be opened: " + exception.Message);
            }
        }

        private static void WriteSessionLog(string message, string stackTrace, LogType type)
        {
            lock (sessionLogGate)
            {
                if (sessionLog == null) return;
                try
                {
                    sessionLog.Write(System.DateTime.Now.ToString("HH:mm:ss.fff"));
                    sessionLog.Write(type == LogType.Log ? " " : " [" + type + "] ");
                    sessionLog.WriteLine(message);
                    if (type == LogType.Exception || type == LogType.Error) sessionLog.WriteLine(stackTrace);
                }
                catch (System.Exception)
                {
                    // a full disk or a closed file: the game goes on without the file
                }
            }
        }

        private static void CloseSessionLog()
        {
            UnityEngine.Application.logMessageReceivedThreaded -= WriteSessionLog;
            lock (sessionLogGate)
            {
                sessionLog?.Dispose();
                sessionLog = null;
            }
        }

        // P7 (found live, 2026-11-08): when the window closes, Fusion's own NetworkRunner.OnApplicationQuit shuts the
        // runner down BEFORE Application.quitting reaches LeaveOnQuit, so the guest's goodbye was never sent and the
        // shutdown looked like a lost connection ("getting back into the room…") while the game was ending. Now the
        // first quit request in a room is held for a moment: say goodbye while the connection is still open, close
        // the connection on purpose, then quit. A killed process skips all of this (the host's transport timeout and
        // the departure grace cover that case).
        private static bool quitAgreed;
        private const int GoodbyeDelayMs = 600;

        private static bool AskToQuit()
        {
            if (quitAgreed) return true;
            IMultiplayerSession session = MultiplayerSessions.Current;
            if (session == null || (session.State != MultiplayerSessionState.InRoom
                && session.State != MultiplayerSessionState.Reconnecting))
            {
                quitAgreed = true;
                return true;
            }

            quitAgreed = true;
            MultiplayerSessions.RaiseLeaving();
            _ = QuitAfterGoodbye();
            return false;
        }

        private static async Task QuitAfterGoodbye()
        {
            try
            {
                await Task.Delay(GoodbyeDelayMs); // a few network ticks: the goodbye leaves before the runner closes
            }
            finally
            {
                FusionMultiplayerSession.Closing = true;
                MultiplayerSessions.Current?.Disconnect();
                UnityEngine.Application.Quit();
            }
        }

        private static void LeaveOnQuit()
        {
            MultiplayerSessions.RaiseLeaving(); // P7: a guest says goodbye first (sent while the connection is still open)
            FusionMultiplayerSession.Closing = true;
            MultiplayerSessions.Current?.Disconnect();
        }

#if UNITY_EDITOR
        // Stopping Play mode: this comes before the runner is destroyed (whose shutdown would otherwise look like a
        // lost connection and start getting back into the room, in edit mode).
        [InitializeOnLoadMethod]
        private static void WatchPlayMode()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeChanged;
            EditorApplication.playModeStateChanged += OnPlayModeChanged;
        }

        private static void OnPlayModeChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingPlayMode) LeaveOnQuit();
        }

        private const string CheckMenu = "Console Cards/Online/Check Connection (Play mode)";
        private const string LeaveMenu = "Console Cards/Online/Leave (Play mode)";

        [MenuItem(CheckMenu)]
        private static void CheckConnection()
        {
            IMultiplayerSession session = MultiplayerSessions.Current;
            if (session == null)
            {
                Debug.LogWarning("[Online] Online play is not set up in this build.");
                return;
            }

            if (session.State == MultiplayerSessionState.InLobby)
            {
                Debug.Log("[Online] " + session.Status);
                return;
            }

            session.ConnectToLobby();
        }

        [MenuItem(CheckMenu, true)]
        private static bool CanCheckConnection() => UnityEngine.Application.isPlaying;

        [MenuItem(LeaveMenu)]
        private static void Leave() => MultiplayerSessions.Current?.Disconnect();

        [MenuItem(LeaveMenu, true)]
        private static bool CanLeave() => UnityEngine.Application.isPlaying;
#endif
    }
}
