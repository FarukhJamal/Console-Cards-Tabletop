using ConsoleCards.Application.Authority;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// N1b: what a joined computer does after Fusion confirms it lost the host. Pure C#: the runners are plain objects,
    /// "attempt" is the session's try number. The session starts the existing reconnect when ShutdownArrived or
    /// GraceEnded says true, and never otherwise.
    /// </summary>
    public sealed class GuestShutdownWatchTests
    {
        [Test]
        public void NormalShutdown_StartsTheUsualReconnect_AndTheGraceThenStartsNothing()
        {
            GuestShutdownWatch watch = new GuestShutdownWatch();
            object lost = new object();
            watch.Disconnected(lost, 4);

            Assert.IsTrue(watch.ShutdownArrived(lost), "Fusion's shutdown of the lost runner runs the usual reconnect");
            Assert.IsFalse(watch.Watching);
            Assert.IsFalse(watch.GraceEnded(lost, 4, null), "the grace must not start a second reconnect");
        }

        [Test]
        public void MissingShutdown_TheGraceStartsTheReconnectOnce()
        {
            GuestShutdownWatch watch = new GuestShutdownWatch();
            object lost = new object();
            watch.Disconnected(lost, 4);

            Assert.IsTrue(watch.GraceEnded(lost, 4, lost), "no shutdown came: the session reconnects itself");
            Assert.IsFalse(watch.GraceEnded(lost, 4, lost), "only once");
        }

        [Test]
        public void DelayedShutdown_AfterTheGraceReconnected_StartsNothing()
        {
            GuestShutdownWatch watch = new GuestShutdownWatch();
            object lost = new object();
            watch.Disconnected(lost, 4);
            Assert.IsTrue(watch.GraceEnded(lost, 4, lost));

            object next = new object(); // the reconnect's new runner
            Assert.IsFalse(watch.ShutdownArrived(lost), "the old runner's late shutdown is not a second reconnect");
            Assert.IsFalse(watch.ShutdownArrived(next), "a runner that was never lost is not watched");
        }

        [Test]
        public void IntentionalLeave_DuringTheGrace_StartsNothing()
        {
            GuestShutdownWatch watch = new GuestShutdownWatch();
            object lost = new object();
            watch.Disconnected(lost, 4);

            // LeaveRoom / Disconnect: the session closes the lost runner (attempt moves on) and lets it go unawaited.
            Assert.IsTrue(watch.Release(lost), "the closed runner is the lost one: it is not awaited");
            Assert.IsFalse(watch.GraceEnded(lost, 5, null), "the grace starts no reconnect after leaving");
            Assert.IsFalse(watch.ShutdownArrived(lost));
        }

        [Test]
        public void ClosingAHealthyRunner_IsAwaitedAsBefore()
        {
            GuestShutdownWatch watch = new GuestShutdownWatch();
            Assert.IsFalse(watch.Release(new object()), "no loss: the usual awaited close");

            object lost = new object();
            watch.Disconnected(lost, 2);
            Assert.IsFalse(watch.Release(new object()), "another runner is closed the usual way");
            Assert.IsFalse(watch.Watching, "closing ends the watch either way");
        }

        [Test]
        public void RepeatedDisconnects_WatchOnlyTheLatestRunner()
        {
            GuestShutdownWatch watch = new GuestShutdownWatch();
            object first = new object();
            watch.Disconnected(first, 1);
            Assert.IsTrue(watch.GraceEnded(first, 1, first));

            object second = new object(); // the reconnect's runner, lost again
            watch.Disconnected(second, 2);
            Assert.IsFalse(watch.ShutdownArrived(first), "the first runner's late shutdown starts nothing");
            Assert.IsFalse(watch.GraceEnded(first, 2, second));
            Assert.IsTrue(watch.GraceEnded(second, 2, second), "one reconnect for the second loss");
        }

        [Test]
        public void NewerTry_OrAnotherRunner_MakesTheGraceStale()
        {
            GuestShutdownWatch watch = new GuestShutdownWatch();
            object lost = new object();
            watch.Disconnected(lost, 4);
            Assert.IsFalse(watch.GraceEnded(lost, 5, lost), "a newer try began (attempt moved on)");

            watch.Disconnected(lost, 6);
            Assert.IsFalse(watch.GraceEnded(lost, 6, new object()), "the session already holds another runner");
            Assert.IsFalse(watch.Watching);
        }
    }
}
