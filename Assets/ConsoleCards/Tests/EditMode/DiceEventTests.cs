using System;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Games.TrapFloor;
using NUnit.Framework;

namespace ConsoleCards.Tests
{
    /// <summary>
    /// P7 (s158) DICE-EVENT: an accepted roll is a gameplay event even when the die ends showing the face it showed before,
    /// where it rested before; a settle that was not a roll is never read. Unit. (R6: the tests of the host's own dice
    /// results went with that code; the face a die comes to rest on is the result.)
    /// </summary>
    public sealed class DiceEventTests
    {
        [Test]
        public void RollGate_CountsTheRollItself_NotAChangeOfPose()
        {
            // Same face, same resting place: the roll was counted, so it is read.
            Assert.AreEqual(TrapFloorDieRollStep.Read, TrapFloorDiceRollGate.Next(true, PhysicalObjectMode.Sleeping));
            // No roll counted (physics settled it again, or a rebuilt table): never read, whatever the pose.
            Assert.AreEqual(TrapFloorDieRollStep.Wait, TrapFloorDiceRollGate.Next(false, PhysicalObjectMode.Sleeping));
            // Rolled but still moving: wait for it to rest.
            Assert.AreEqual(TrapFloorDieRollStep.Wait, TrapFloorDiceRollGate.Next(true, PhysicalObjectMode.Dynamic));
            Assert.AreEqual(TrapFloorDieRollStep.Wait, TrapFloorDiceRollGate.Next(true, PhysicalObjectMode.Held));
            // Rolled and cocked: ask again.
            Assert.AreEqual(TrapFloorDieRollStep.Cocked, TrapFloorDiceRollGate.Next(true, PhysicalObjectMode.SleepingUnresolved));
        }
    }
}
