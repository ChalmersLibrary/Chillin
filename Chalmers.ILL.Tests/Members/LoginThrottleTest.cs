using System;
using System.Linq;
using System.Threading.Tasks;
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
                Assert.IsTrue(throttle.TryBegin("10.0.0.1", "alice"));

            Assert.IsFalse(throttle.TryBegin("10.0.0.1", "ALICE "), "case and spaces don't make another name");
            Assert.IsTrue(throttle.TryBegin("10.0.0.2", "alice"), "the real alice, elsewhere, still gets in");
            Assert.IsTrue(throttle.TryBegin("10.0.0.1", "bob"));
        }

        [TestMethod]
        public void ManyNamesFromOneAddress_AreStoppedAtTheAddressLimit()
        {
            var throttle = NewThrottle();
            var allowed = 0;
            for (var i = 0; i < 500; i++)
                if (throttle.TryBegin("10.0.0.1", "user" + i))
                    allowed++;

            Assert.AreEqual(LoginThrottle.MaxPerAddress, allowed);
            Assert.IsFalse(throttle.TryBegin("10.0.0.1", "newcomer"));
            Assert.IsTrue(throttle.TryBegin("10.0.0.2", "newcomer"), "other addresses are not affected");
        }

        // Someone behind the campus NAT using up the address limit must not keep out the colleagues
        // who log in from there.
        [TestMethod]
        public void ANameThatHasLoggedInFromTheAddress_GetsInEvenAtTheAddressLimit()
        {
            var throttle = NewThrottle();
            Assert.IsTrue(throttle.TryBegin("10.0.0.1", "librarian"));
            throttle.Succeeded("10.0.0.1", "librarian");
            _now += TimeSpan.FromDays(3);

            for (var i = 0; i < 500; i++)
                throttle.TryBegin("10.0.0.1", "user" + i);

            Assert.IsTrue(throttle.TryBegin("10.0.0.1", "librarian"));
        }

        [TestMethod]
        public void SuccessfulLogins_DoNotUseUpTheAddressLimit()
        {
            var throttle = NewThrottle();
            for (var i = 0; i < LoginThrottle.MaxPerAddress * 2; i++)
            {
                Assert.IsTrue(throttle.TryBegin("10.0.0.1", "colleague" + i), "login " + i);
                throttle.Succeeded("10.0.0.1", "colleague" + i);
            }

            Assert.IsTrue(throttle.TryBegin("10.0.0.1", "newcomer"));
        }

        [TestMethod]
        public void TheCountRunsOutAfterTheWindow()
        {
            var throttle = NewThrottle();
            for (var i = 0; i < LoginThrottle.MaxPerLoginAndAddress; i++)
                throttle.TryBegin("10.0.0.1", "alice");
            Assert.IsFalse(throttle.TryBegin("10.0.0.1", "alice"));

            _now += LoginThrottle.Window;

            Assert.IsTrue(throttle.TryBegin("10.0.0.1", "alice"));
        }

        [TestMethod]
        public void ASuccessfulLogin_ClearsItsOwnCount()
        {
            var throttle = NewThrottle();
            for (var i = 0; i < LoginThrottle.MaxPerLoginAndAddress; i++)
                throttle.TryBegin("10.0.0.1", "alice");

            throttle.Succeeded("10.0.0.1", "alice");

            Assert.IsTrue(throttle.TryBegin("10.0.0.1", "alice"));
        }

        [TestMethod]
        public void AttemptsInParallel_StillStopAtTheLimit()
        {
            var throttle = new LoginThrottle();

            var allowed = Enumerable.Range(0, 200).AsParallel().Count(_ => throttle.TryBegin("10.0.0.1", "alice"));

            Assert.AreEqual(LoginThrottle.MaxPerLoginAndAddress, allowed);
        }

        [TestMethod]
        public void ManyDifferentNames_DoNotGrowItPastTheCap()
        {
            var throttle = NewThrottle();
            for (var i = 0; i < LoginThrottle.MaxKeys * 2; i++)
            {
                throttle.TryBegin("10.0." + (i / 50) + ".1", "name" + i);
                _now = _now.AddMilliseconds(1);
            }

            Assert.IsTrue(throttle.KeyCount <= LoginThrottle.MaxKeys, $"kept {throttle.KeyCount} keys");
        }
    }
}
