using System.Security.Claims;
using Chalmers.ILL.Members;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chalmers.ILL.Tests.Members
{
    // The current member (order locks, log entries) comes from the login itself - the Name claim
    // in the auth cookie - so it lasts exactly as long as the login does.
    [TestClass]
    public class MemberInfoManagerTest
    {
        private readonly MemberInfoManager _manager = new MemberInfoManager();

        private static DefaultHttpContext LoggedInAs(string login)
        {
            var context = new DefaultHttpContext();
            context.User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, login) }, "Cookies"));
            return context;
        }

        [TestMethod]
        public void LoggedIn_GivesLoginNameAndANonZeroId()
        {
            var context = LoggedInAs("john.doe");

            Assert.AreNotEqual(0, _manager.GetCurrentMemberId(context.Request, context.Response));
            Assert.AreEqual("john.doe", _manager.GetCurrentMemberText(context.Request, context.Response));
            Assert.AreEqual("john.doe", _manager.GetCurrentMemberLoginName(context.Request, context.Response));
        }

        [TestMethod]
        public void DifferentLogins_GetDifferentIds()
        {
            var alice = LoggedInAs("alice");
            var bob = LoggedInAs("bob");

            Assert.AreNotEqual(_manager.GetCurrentMemberId(alice.Request, alice.Response), _manager.GetCurrentMemberId(bob.Request, bob.Response));
        }

        [TestMethod]
        public void SameLogin_GetsTheSameIdEveryTime_RegardlessOfCase()
        {
            var first = LoggedInAs("sameuser");
            var second = LoggedInAs("SameUser");

            Assert.AreEqual(_manager.GetCurrentMemberId(first.Request, first.Response), _manager.GetCurrentMemberId(second.Request, second.Response));
            Assert.AreEqual(MemberInfoManager.StableMemberId("sameuser"), _manager.GetCurrentMemberId(first.Request, first.Response));
        }

        [TestMethod]
        public void NotLoggedIn_GivesZeroAndEmptyNames()
        {
            var context = new DefaultHttpContext();

            Assert.AreEqual(0, _manager.GetCurrentMemberId(context.Request, context.Response));
            Assert.AreEqual("", _manager.GetCurrentMemberText(context.Request, context.Response));
            Assert.AreEqual("", _manager.GetCurrentMemberLoginName(context.Request, context.Response));
        }

        [TestMethod]
        public void Cookies_DoNotAffectWhoTheMemberIs()
        {
            var context = LoggedInAs("john.doe");
            context.Request.Headers["Cookie"] = "ChalmersILL_memberId=garbage; ChalmersILL_memberText=someone; ChalmersILL_memberLoginName=someone";

            Assert.AreEqual(MemberInfoManager.StableMemberId("john.doe"), _manager.GetCurrentMemberId(context.Request, context.Response));
            Assert.AreEqual("john.doe", _manager.GetCurrentMemberLoginName(context.Request, context.Response));
        }

        [TestMethod]
        public void ClearMemberCache_DeletesTheOldCookies()
        {
            var context = new DefaultHttpContext();

            _manager.ClearMemberCache(context.Response);

            var setCookie = context.Response.Headers["Set-Cookie"].ToString();
            StringAssert.Contains(setCookie, "ChalmersILL_memberId=;");
            StringAssert.Contains(setCookie, "expires=Thu, 01 Jan 1970");
        }
    }
}
