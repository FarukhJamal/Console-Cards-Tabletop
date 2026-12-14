namespace ConsoleCards.Application.Authority
{
    /// <summary>
    /// N1b (smoke test 2026-12-14: a guest logged "Disconnected from the host (Timeout)" and Fusion never called
    /// OnShutdown, so the guest stayed "in" a dead room with no notice and no reconnect): what a joined computer does
    /// after Fusion confirms that its connection to the host broke. Pure; the session passes its runner as an object.
    /// <list type="bullet">
    /// <item>The usual way stays first: Fusion's shutdown of that runner starts the existing reconnect.</item>
    /// <item>No shutdown within <see cref="GraceSeconds"/>: the existing reconnect starts anyway, once.</item>
    /// <item>A shutdown that comes after that, or from any other runner, starts nothing.</item>
    /// <item>Leaving on purpose (or any newer try) ends the watch: nothing starts.</item>
    /// </list>
    /// Only Fusion's disconnect starts a watch: a slow or high ping never does.
    /// </summary>
    public sealed class GuestShutdownWatch
    {
        /// <summary>How long Fusion's own shutdown is awaited after a confirmed disconnect.</summary>
        public const float GraceSeconds = 5f;

        private object lostRunner;
        private int lostAttempt;

        /// <summary>True while a lost runner waits for its shutdown.</summary>
        public bool Watching => lostRunner != null;

        /// <summary>Fusion confirmed that <paramref name="runner"/> lost the host (try number <paramref name="attempt"/>).</summary>
        public void Disconnected(object runner, int attempt)
        {
            if (runner == null) return;
            lostRunner = runner;
            lostAttempt = attempt;
        }

        /// <summary>Fusion shut <paramref name="runner"/> down. True when it is the watched one (the usual reconnect runs).</summary>
        public bool ShutdownArrived(object runner)
        {
            if (lostRunner == null || !ReferenceEquals(runner, lostRunner)) return false;
            lostRunner = null;
            return true;
        }

        /// <summary>
        /// The grace for <paramref name="runner"/> ended. True (once) when its shutdown never came, it is still the
        /// session's runner and no newer try began: the caller starts the existing reconnect itself.
        /// </summary>
        public bool GraceEnded(object runner, int attempt, object currentRunner)
        {
            if (lostRunner == null || !ReferenceEquals(runner, lostRunner)) return false;
            if (!ReferenceEquals(currentRunner, runner) || attempt != lostAttempt)
            {
                lostRunner = null;
                return false;
            }

            lostRunner = null;
            return true;
        }

        /// <summary>
        /// The session closes <paramref name="runner"/> (leaving, or a new try). True when it is the watched lost runner:
        /// its shutdown may never finish, so the caller lets it go without waiting for it. The watch ends either way.
        /// </summary>
        public bool Release(object runner)
        {
            bool lost = lostRunner != null && ReferenceEquals(runner, lostRunner);
            lostRunner = null;
            return lost;
        }

        /// <summary>Left on purpose, or the runner was closed by the session: nothing is watched any more.</summary>
        public void Clear() => lostRunner = null;
    }
}
