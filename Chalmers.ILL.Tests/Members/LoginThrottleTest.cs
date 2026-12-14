using System;
using Chalmers.ILL.Members;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chalmers.ILL.Tests.Members
{
    [TestClass]
    public class LoginThrottleTest
    {
        private DateTime _now = new DateTime(2026, 12, 14, 9, 0, 0, DateTimeKind.Utc);

        private LoginThrottle NewThrottle() => new LoginThrottle(() => _now);

        [TestMethod]
        public void ANameFromOneAddress_IsStoppedAfterTheLimit_ButNotFromAnotherAddress()
        {
            var throttle = NewThrottle();
            for (var i = 0; i < LoginThrottle.MaxPerLoginAndAddress; i++)
            {
                Assert.IsFalse(throttle.IsBlocked("10.0.0.1", "alice"));
                throttle.Failed("10.0.0.1", "alice");
            }

            Assert.IsTrue(throttle.IsBlocked("10.0.0.1", "ALICE "), "case and spaces don't make another name");
            Assert.IsFalse(throttle.IsBlocked("10.0.0.2", "alice"), "the real alice, elsewhere, still gets in");
            Assert.IsFalse(throttle.IsBlocked("10.0.0.1", "bob"));
        }

        [TestMethod]
        public void OneAddress_IsStoppedAfterItsLimit_WhateverTheName()
        {
            var throttle = NewThrottle();
            for (var i = 0; i < LoginThrottle.MaxPerAddress; i++)
                throttle.Failed("10.0.0.1", "user" + i);

            Assert.IsTrue(throttle.IsBlocked("10.0.0.1", "someone-new"));
            Assert.IsFalse(throttle.IsBlocked("10.0.0.2", "someone-new"));
        }

        [TestMethod]
        public void TheCountRunsOutAfterTheWindow()
        {
            var throttle = NewThrottle();
            for (var i = 0; i < LoginThrottle.MaxPerLoginAndAddress; i++)
                throttle.Failed("10.0.0.1", "alice");
            Assert.IsTrue(throttle.IsBlocked("10.0.0.1", "alice"));

            _now += LoginThrottle.Window;

            Assert.IsFalse(throttle.IsBlocked("10.0.0.1", "alice"));
        }

        [TestMethod]
        public void ASuccessfulLogin_ClearsItsOwnCount()
        {
            var throttle = NewThrottle();
            for (var i = 0; i < LoginThrottle.MaxPerLoginAndAddress - 1; i++)
                throttle.Failed("10.0.0.1", "alice");

            throttle.Succeeded("10.0.0.1", "alice");
            throttle.Failed("10.0.0.1", "alice");

            Assert.IsFalse(throttle.IsBlocked("10.0.0.1", "alice"));
        }

        [TestMethod]
        public void ManyDifferentNames_DoNotGrowItPastTheCap()
        {
            var throttle = NewThrottle();
            for (var i = 0; i < LoginThrottle.MaxKeys * 2; i++)
            {
                throttle.Failed("10.0." + (i / 50) + ".1", "name" + i);
                _now = _now.AddMilliseconds(1);
            }

            Assert.IsTrue(throttle.KeyCount <= LoginThrottle.MaxKeys, $"kept {throttle.KeyCount} keys");
        }
    }
}
