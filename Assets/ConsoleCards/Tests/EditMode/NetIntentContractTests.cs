using System;
using System.Collections.Generic;
using System.Reflection;
using ConsoleCards.Application.Authority;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// N3a / N2a (owner approval 2026-12-14, scoped test exception): the intent contract (identity, duplicates, host
    /// order, acceptance and rejection), the drawings change applied without doubling, and the drawings message on the
    /// wire. Pure except the last test, which reads the Presentation types by reflection.
    /// </summary>
    public sealed class NetIntentContractTests
    {
        private static readonly Guid Alice = new Guid("00000000-0000-0000-0000-0000000000a1");
        private static readonly Guid Bob = new Guid("00000000-0000-0000-0000-0000000000b2");

        // ---------- the host's gate ----------

        [Test]
        public void Gate_FreshIntent_IsAcceptedOnceInHostOrder()
        {
            IntentGate gate = new IntentGate();
            IntentHeader first = new IntentHeader(Guid.NewGuid(), 7, 1);
            IntentHeader second = new IntentHeader(Guid.NewGuid(), 3, 1);
            Assert.AreEqual(IntentAdmissionKind.Fresh, gate.Admit(Alice, first).Kind);
            Assert.AreEqual(1, gate.Accept(Alice, first));
            Assert.AreEqual(2, gate.NextHostSeq(), "the host's own change takes the next place");
            Assert.AreEqual(IntentAdmissionKind.Fresh, gate.Admit(Bob, second).Kind);
            Assert.AreEqual(3, gate.Accept(Bob, second));
            Assert.AreEqual(3, gate.HostSeq);
        }

        [Test]
        public void Gate_DuplicateGetsTheStoredAnswer_AndIsNotRunAgain()
        {
            IntentGate gate = new IntentGate();
            IntentHeader header = new IntentHeader(Guid.NewGuid(), 7, 1);
            gate.Accept(Alice, header);
            IntentAdmission again = gate.Admit(Alice, header);
            Assert.AreEqual(IntentAdmissionKind.Duplicate, again.Kind);
            Assert.AreEqual(IntentOutcome.Accepted, again.StoredOutcome);
            Assert.AreEqual(1, again.StoredHostSeq);

            IntentHeader otherRun = new IntentHeader(header.IntentId, 9, 1); // even under another numbering run
            Assert.AreEqual(IntentAdmissionKind.Duplicate, gate.Admit(Alice, otherRun).Kind, "the id is remembered across epochs");
            Assert.AreEqual(1, gate.HostSeq, "nothing took a new place");
        }

        [Test]
        public void Gate_RejectedIntent_IsRejectedAgainOnRetry()
        {
            IntentGate gate = new IntentGate();
            IntentHeader header = new IntentHeader(Guid.NewGuid(), 1, 1);
            gate.Reject(Alice, header);
            IntentAdmission retry = gate.Admit(Alice, header);
            Assert.AreEqual(IntentAdmissionKind.Duplicate, retry.Kind);
            Assert.AreEqual(IntentOutcome.Rejected, retry.StoredOutcome);
            Assert.AreEqual(0, gate.HostSeq, "a refusal takes no place in the order");
        }

        [Test]
        public void Gate_OldNumberWhoseIdIsForgotten_IsStale_ButANewEpochStartsAgain()
        {
            IntentGate gate = new IntentGate();
            for (int i = 1; i <= IntentGate.RememberedPerSender + 1; i++) gate.Accept(Alice, new IntentHeader(Guid.NewGuid(), 4, i));
            Assert.AreEqual(IntentAdmissionKind.Stale, gate.Admit(Alice, new IntentHeader(Guid.NewGuid(), 4, 1)).Kind);
            Assert.AreEqual(IntentAdmissionKind.Fresh, gate.Admit(Alice, new IntentHeader(Guid.NewGuid(), 5, 1)).Kind, "a rejoin numbers from 1");
            Assert.AreEqual(IntentAdmissionKind.Fresh, gate.Admit(Bob, new IntentHeader(Guid.NewGuid(), 4, 1)).Kind, "senders are apart");
        }

        [Test]
        public void Gate_IntentWithoutIdentity_IsInvalid()
        {
            IntentGate gate = new IntentGate();
            Assert.AreEqual(IntentAdmissionKind.Invalid, gate.Admit(Guid.Empty, new IntentHeader(Guid.NewGuid(), 1, 1)).Kind);
            Assert.AreEqual(IntentAdmissionKind.Invalid, gate.Admit(Alice, new IntentHeader(Guid.Empty, 1, 1)).Kind);
            Assert.AreEqual(IntentAdmissionKind.Invalid, gate.Admit(Alice, new IntentHeader(Guid.NewGuid(), 1, 0)).Kind);
        }

        [Test]
        public void Gate_MemoryIsBoundedPerSender()
        {
            IntentGate gate = new IntentGate();
            Guid first = Guid.NewGuid();
            gate.Accept(Alice, new IntentHeader(first, 1, 1));
            for (int i = 2; i <= IntentGate.RememberedPerSender + 1; i++) gate.Accept(Alice, new IntentHeader(Guid.NewGuid(), 1, i));
            Assert.AreNotEqual(IntentAdmissionKind.Duplicate, gate.Admit(Alice, new IntentHeader(first, 1, 1)).Kind, "the oldest is forgotten");
            Assert.AreEqual(IntentAdmissionKind.Stale, gate.Admit(Alice, new IntentHeader(first, 1, 1)).Kind, "but its number still stops it");
        }

        // ---------- a client's pending intents ----------

        [Test]
        public void Pending_NumbersCountUp_AndAResendIsTheOriginalIntent()
        {
            PendingIntents<string> pending = new PendingIntents<string>(11);
            IntentHeader a = pending.Add("a");
            IntentHeader b = pending.Add("b");
            Assert.AreEqual(1, a.ClientSeq);
            Assert.AreEqual(2, b.ClientSeq);
            Assert.AreEqual(11, a.Epoch);
            IntentHeader again = pending.Resend(0);
            Assert.AreEqual(a.IntentId, again.IntentId);
            Assert.AreEqual(a.Epoch, again.Epoch);
            Assert.AreEqual(a.ClientSeq, again.ClientSeq, "a retry keeps its number");
            Assert.AreEqual(3, pending.Add("c").ClientSeq, "new intents still count up");
            Assert.IsTrue(pending.Resolve(a.IntentId, out string change));
            Assert.AreEqual("a", change);
            Assert.IsFalse(pending.Resolve(a.IntentId, out _), "answered once");
            Assert.AreEqual(2, pending.Count, "b and c wait");
            Assert.AreEqual("b", pending.ChangeAt(0));
        }

        // ---------- drawings changes ----------

        private sealed class Item
        {
            public Item(string name) { Id = Guid.NewGuid(); Name = name; }
            public Guid Id { get; }
            public string Name { get; }
        }

        private static readonly Func<Item, Guid> IdOf = item => item.Id;

        [Test]
        public void Delta_DiffFindsAddedAndRemoved()
        {
            Item a = new Item("a"), b = new Item("b"), c = new Item("c");
            List<Item> added = new List<Item>();
            List<Guid> removed = new List<Guid>();
            KeyedSetDelta.Diff(new[] { a, b }, new[] { b, c }, IdOf, added, removed);
            CollectionAssert.AreEqual(new[] { c }, added);
            CollectionAssert.AreEqual(new[] { a.Id }, removed);
        }

        [Test]
        public void Delta_ApplyTwiceChangesNothingTheSecondTime()
        {
            Item a = new Item("a"), b = new Item("b"), c = new Item("c");
            List<Item> once = new List<Item>();
            Assert.IsTrue(KeyedSetDelta.Apply(new[] { a, b }, new[] { c }, new[] { a.Id }, IdOf, once));
            CollectionAssert.AreEqual(new[] { b, c }, once);
            List<Item> twice = new List<Item>();
            Assert.IsFalse(KeyedSetDelta.Apply(once, new[] { c }, new[] { a.Id }, IdOf, twice), "a duplicate or re-applied change");
            CollectionAssert.AreEqual(once, twice);
        }

        [Test]
        public void Delta_ReplacingAnItemAnotherChangeAlreadyReplaced_IsAConflict()
        {
            Item counter = new Item("0"), aliceCounter = new Item("1"), bobCounter = new Item("1");
            List<Item> host = new List<Item>();
            Assert.IsFalse(KeyedSetDelta.ReplacesMissing(new[] { counter }, 1, new[] { counter.Id }, IdOf), "Alice's count: fine");
            KeyedSetDelta.Apply(new[] { counter }, new[] { aliceCounter }, new[] { counter.Id }, IdOf, host);
            Assert.IsTrue(KeyedSetDelta.ReplacesMissing(host, 1, new[] { counter.Id }, IdOf), "Bob counted the old counter: refused, not doubled");
            Assert.IsFalse(KeyedSetDelta.ReplacesMissing(host, 0, new[] { counter.Id }, IdOf), "erasing alone never conflicts");
            Assert.IsFalse(KeyedSetDelta.ReplacesMissing(host, 1, null, IdOf), "drawing alone never conflicts");
            Assert.AreEqual(1, host.Count);
            Assert.AreNotSame(bobCounter, host[0]);
        }

        [Test]
        public void Delta_ConcurrentEraseOfAnErasedDrawing_IsHarmless()
        {
            Item a = new Item("a"), b = new Item("b");
            List<Item> host = new List<Item>();
            KeyedSetDelta.Apply(new[] { a, b }, null, new[] { a.Id }, IdOf, host); // Alice erased a
            List<Item> after = new List<Item>();
            Assert.IsFalse(KeyedSetDelta.Apply(host, null, new[] { a.Id }, IdOf, after), "Bob erased the same line: nothing more goes");
            CollectionAssert.AreEqual(new[] { b }, after);
        }

        /// <summary>
        /// The whole round, with the pure pieces only: a guest draws, a whole table arrives before the answer, the guest
        /// sends the drawing again (its original header), and both copies reach the host: it runs once.
        /// </summary>
        [Test]
        public void Round_ResentAfterSnapshot_IsAppliedOnce()
        {
            IntentGate gate = new IntentGate();
            PendingIntents<Item[]> pending = new PendingIntents<Item[]>(1);
            List<Item> hostSet = new List<Item>();
            Item line = new Item("line");

            IntentHeader sent = pending.Add(new[] { line });     // first copy
            IntentHeader resent = pending.Resend(0);              // sent again after the table

            foreach (IntentHeader copy in new[] { sent, resent })
            {
                IntentAdmission admission = gate.Admit(Alice, copy);
                if (admission.Kind != IntentAdmissionKind.Fresh) continue;
                List<Item> next = new List<Item>();
                KeyedSetDelta.Apply(hostSet, pending.ChangeAt(0), null, IdOf, next);
                hostSet = next;
                gate.Accept(Alice, copy);
            }

            Assert.AreEqual(1, hostSet.Count);
            Assert.AreEqual(1, gate.HostSeq);
            Assert.IsTrue(pending.Resolve(sent.IntentId, out _));
            Assert.AreEqual(0, pending.Count);
        }

        /// <summary>
        /// A retry whose id the host no longer remembers (more than 256 later intents) keeps its original number, so it
        /// is stale and never runs again; it cannot bring back a drawing erased since.
        /// </summary>
        [Test]
        public void Round_RetryAfterEviction_NeverRunsAgain()
        {
            IntentGate gate = new IntentGate();
            PendingIntents<Item[]> pending = new PendingIntents<Item[]>(1);
            Item line = new Item("line");
            IntentHeader first = pending.Add(new[] { line });
            gate.Accept(Alice, first);                            // run; its answer is lost
            for (int i = 0; i < IntentGate.RememberedPerSender; i++) gate.Accept(Alice, pending.Add(new Item[0]));
            Assert.AreEqual(IntentAdmissionKind.Stale, gate.Admit(Alice, pending.Resend(0)).Kind);
        }

        // ---------- the drawings message on the wire (Presentation types, by reflection) ----------

        [Test]
        public void MarksMessage_RoundTripsThroughTableWire()
        {
            Assembly presentation = typeof(ConsoleCards.Presentation.UI.NetworkPingIndicator).Assembly;
            Type messageType = presentation.GetType("ConsoleCards.Presentation.Composition.TableMarksMessage", true);
            Type markType = presentation.GetType("ConsoleCards.Presentation.Composition.TableMark", true);
            Type kindType = presentation.GetType("ConsoleCards.Presentation.Composition.TableMarkKind", true);
            Type styleType = presentation.GetType("ConsoleCards.Presentation.Composition.TableMarkStyle", true);
            object mark = Activator.CreateInstance(markType, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, null,
                new object[]
                {
                    Enum.ToObject(kindType, 1), new UnityEngine.Color(0.1f, 0.2f, 0.3f, 0.45f), 0.05f,
                    new[] { new UnityEngine.Vector3(1f, 0.01f, 2f), new UnityEngine.Vector3(1.5f, 0.01f, 2.5f) },
                    "a note", 90f, Enum.ToObject(styleType, 4),
                }, null);
            Guid markId = (Guid)markType.GetProperty("Id").GetValue(mark);
            Assert.AreNotEqual(Guid.Empty, markId);

            object message = Activator.CreateInstance(messageType, true);
            Array added = Array.CreateInstance(markType, 1);
            added.SetValue(mark, 0);
            Guid intent = Guid.NewGuid();
            Guid erased = Guid.NewGuid();
            messageType.GetField("IntentId").SetValue(message, intent);
            messageType.GetField("ClientSeq").SetValue(message, 42L);
            messageType.GetField("Description").SetValue(message, "drew a line");
            messageType.GetField("Added").SetValue(message, added);
            messageType.GetField("Removed").SetValue(message, new[] { erased });

            byte[] bytes = TableWire.Write(message, true);
            object read = TableWire.Read(bytes, 0, bytes.Length, true);
            Assert.IsInstanceOf(messageType, read);
            Assert.AreEqual(intent, messageType.GetField("IntentId").GetValue(read));
            Assert.AreEqual(42L, messageType.GetField("ClientSeq").GetValue(read));
            Assert.AreEqual("drew a line", messageType.GetField("Description").GetValue(read));
            CollectionAssert.AreEqual(new[] { erased }, (Guid[])messageType.GetField("Removed").GetValue(read));
            Array readAdded = (Array)messageType.GetField("Added").GetValue(read);
            Assert.AreEqual(1, readAdded.Length);
            object readMark = readAdded.GetValue(0);
            Assert.AreEqual(markId, markType.GetProperty("Id").GetValue(readMark), "the drawing keeps its id");
            Assert.AreEqual("a note", markType.GetProperty("Text").GetValue(readMark));
            Assert.AreEqual(2, ((UnityEngine.Vector3[])markType.GetProperty("Points").GetValue(readMark)).Length);
        }
    }
}
