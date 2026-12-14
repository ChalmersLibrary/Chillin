using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Chalmers.ILL.Members;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chalmers.ILL.Tests.Members
{
    [TestClass]
    public class MemberSessionValidatorTest
    {
        private List<MemberAccount> _accounts;
        private long _version;
        private DateTime _now = new DateTime(2026, 12, 13, 10, 0, 0, DateTimeKind.Utc);
        private int _loads;
        private MemberSessionValidator _validator;

        [TestInitialize]
        public void Setup()
        {
            _accounts = new List<MemberAccount> { new MemberAccount { Login = "anna", Roles = new List<string> { "Administrator" } } };
            _validator = new MemberSessionValidator(() => { _loads++; return _accounts.ToList(); }, () => _version, () => _now);
        }

        // A cookie as LoginSurfaceController makes it, stamped with the account's password as it is now.
        private ClaimsPrincipal Login(string login, params string[] roles) =>
            MemberClaims.Principal(login, roles, MemberClaims.PasswordStamp(_accounts.FirstOrDefault(x => string.Equals(x.Login, login, StringComparison.OrdinalIgnoreCase))?.PasswordHash));

        [TestMethod]
        public void ChangedPassword_EndsTheSessionsMadeWithTheOldOne()
        {
            _accounts[0].PasswordHash = "gammal-hash";
            var cookie = Login("anna", "Administrator");
            Assert.IsFalse(_validator.Check(cookie).Reject);

            _accounts[0].PasswordHash = "ny-hash";
            _version++;

            Assert.IsTrue(_validator.Check(cookie).Reject);
            Assert.IsFalse(_validator.Check(Login("anna", "Administrator")).Reject, "a login with the new password is fine");
        }

        [TestMethod]
        public void ACookieWithoutAPasswordStamp_IsLoggedOut()
        {
            _accounts[0].PasswordHash = "hash";
            var old = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, "anna"), new Claim(ClaimTypes.Role, "Administrator") }, "Cookies"));

            Assert.IsTrue(_validator.Check(old).Reject);
        }

        [TestMethod]
        public void ChangedRoles_KeepThePasswordStamp()
        {
            _accounts[0].PasswordHash = "hash";
            _accounts[0].Roles = new List<string> { "Viewer" };
            _version++;

            var replacement = _validator.Check(Login("anna", "Administrator")).Replacement;

            Assert.IsFalse(_validator.Check(replacement).Reject);
        }

        [TestMethod]
        public void UnchangedAccount_KeepsTheLogin()
        {
            var (reject, replacement) = _validator.Check(Login("anna", "Administrator"));

            Assert.IsFalse(reject);
            Assert.IsNull(replacement);
        }

        [TestMethod]
        public void LoginNameInOtherCase_IsTheSameAccount()
        {
            Assert.IsFalse(_validator.Check(Login("Anna", "administrator")).Reject);
        }

        [TestMethod]
        public void RemovedAccount_IsLoggedOut()
        {
            Assert.IsTrue(_validator.Check(MemberClaims.Principal("bertil", new[] { "Administrator" }, "")).Reject);
        }

        [TestMethod]
        public void ChangedRoles_ApplyToTheLogin()
        {
            _accounts[0].Roles = new List<string> { "Viewer" };
            _version++;

            var (reject, replacement) = _validator.Check(Login("anna", "Administrator"));

            Assert.IsFalse(reject);
            Assert.AreEqual("anna", replacement.Identity.Name);
            Assert.IsTrue(replacement.Identity.IsAuthenticated);
            CollectionAssert.AreEquivalent(new[] { "Viewer" }, replacement.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray());
        }

        [TestMethod]
        public void Accounts_AreReadAgainAfterASaveOrWhenTheCacheTimeHasPassed()
        {
            _validator.Check(Login("anna", "Administrator"));
            _validator.Check(Login("anna", "Administrator"));
            Assert.AreEqual(1, _loads, "read again within the cache time");

            _version++;
            _validator.Check(Login("anna", "Administrator"));
            Assert.AreEqual(2, _loads, "a save was not noticed");

            _now += MemberSessionValidator.CacheFor;
            _validator.Check(Login("anna", "Administrator"));
            Assert.AreEqual(3, _loads, "a hand edit would never be noticed");
        }

        [TestMethod]
        public void UnreadableFile_KeepsTheLastAccounts()
        {
            _validator.Check(Login("anna", "Administrator"));
            _accounts = new List<MemberAccount>();
            _now += MemberSessionValidator.CacheFor;

            Assert.IsFalse(_validator.Check(Login("anna", "Administrator")).Reject);
        }
    }
}
