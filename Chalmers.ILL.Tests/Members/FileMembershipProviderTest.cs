using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Chalmers.ILL.Members;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Chalmers.ILL.Tests.Members
{
    [TestClass]
    public class FileMembershipProviderTest
    {
        // Accounts here are made with the older IdentityV2 format, as members.json was filled
        // before 2026-12-14, so every test also covers that those hashes keep working.
        private static readonly PasswordHasher<MemberAccount> _hasher =
            new PasswordHasher<MemberAccount>(Options.Create(new PasswordHasherOptions
            {
                CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV2
            }));

        [TestMethod]
        public void ValidateUser_CorrectPassword_ReturnsTrue()
        {
            var provider = MakeProvider(new SaveCapture(), Account("alice", "correct-horse"));

            Assert.IsTrue(provider.ValidateUser("alice", "correct-horse"));
        }

        [TestMethod]
        public void ValidateUser_WrongPassword_ReturnsFalse()
        {
            var provider = MakeProvider(new SaveCapture(), Account("alice", "correct-horse"));

            Assert.IsFalse(provider.ValidateUser("alice", "wrong-password"));
        }

        [TestMethod]
        public void ValidateUser_UnknownUser_ReturnsFalse()
        {
            var provider = MakeProvider(new SaveCapture(), Account("alice", "correct-horse"));

            Assert.IsFalse(provider.ValidateUser("bob", "correct-horse"));
        }

        [TestMethod]
        public void ValidateUser_LoginIsCaseInsensitive()
        {
            var provider = MakeProvider(new SaveCapture(), Account("alice", "correct-horse"));

            Assert.IsTrue(provider.ValidateUser("ALICE", "correct-horse"));
        }

        [TestMethod]
        public void GetUser_KnownUser_ReturnsAccount()
        {
            var provider = MakeProvider(new SaveCapture(), Account("alice", "correct-horse"));

            var user = provider.GetUser("alice");

            Assert.IsNotNull(user);
            Assert.AreEqual("alice", user.Login);
        }

        [TestMethod]
        public void GetUser_UnknownUser_ReturnsNull()
        {
            var provider = MakeProvider(new SaveCapture(), Account("alice", "correct-horse"));

            Assert.IsNull(provider.GetUser("bob"));
        }

        [TestMethod]
        public void ChangePassword_CorrectOldPassword_SavesNewHashAndReturnsTrue()
        {
            var capture = new SaveCapture();
            var provider = MakeProvider(capture, Account("alice", "correct-horse"));

            var result = provider.ChangePassword("alice", "correct-horse", "new-password");

            Assert.IsTrue(result);
            Assert.IsNotNull(capture.Saved);
            Assert.AreEqual(PasswordVerificationResult.Success, MemberPasswords.Hasher.VerifyHashedPassword(capture.Saved[0], capture.Saved[0].PasswordHash, "new-password"));
            Assert.IsFalse(string.IsNullOrEmpty(capture.Saved[0].SecurityStamp), "a new password gets a new stamp, which ends the other sessions");
        }

        [TestMethod]
        public void ChangePassword_WrongOldPassword_ReturnsFalseAndDoesNotSave()
        {
            var capture = new SaveCapture();
            var provider = MakeProvider(capture, Account("alice", "correct-horse"));

            var result = provider.ChangePassword("alice", "wrong-password", "new-password");

            Assert.IsFalse(result);
            Assert.IsNull(capture.Saved);
        }

        [TestMethod]
        public void ValidateUser_OlderHashFormat_IsRewrittenInTheNewOne()
        {
            var capture = new SaveCapture();
            var provider = MakeProvider(capture, Account("alice", "correct-horse"));

            Assert.IsTrue(provider.ValidateUser("alice", "correct-horse"));

            Assert.IsNotNull(capture.Saved, "the account should have been saved with a new hash");
            var saved = capture.Saved[0];
            Assert.AreEqual(0x01, Convert.FromBase64String(saved.PasswordHash)[0], "IdentityV3 format marker");
            Assert.AreEqual(PasswordVerificationResult.Success, MemberPasswords.Hasher.VerifyHashedPassword(saved, saved.PasswordHash, "correct-horse"));
            Assert.IsNull(saved.SecurityStamp, "the same password in a new format keeps the sessions");
        }

        [TestMethod]
        public void ValidateUser_NewHashFormat_WritesNothing()
        {
            var capture = new SaveCapture();
            var account = new MemberAccount { Login = "alice", Roles = new List<string>() };
            account.PasswordHash = MemberPasswords.Hasher.HashPassword(account, "correct-horse");
            var provider = MakeProvider(capture, account);

            Assert.IsTrue(provider.ValidateUser("alice", "correct-horse"));
            Assert.IsNull(capture.Saved);
        }

        [TestMethod]
        public void ValidateUser_WrongPassword_WritesNothing()
        {
            var capture = new SaveCapture();
            var provider = MakeProvider(capture, Account("alice", "correct-horse"));

            Assert.IsFalse(provider.ValidateUser("alice", "wrong"));
            Assert.IsNull(capture.Saved);
        }

        [TestMethod]
        public void ValidateUser_SavingTheNewHashFails_StillLetsTheUserIn()
        {
            var provider = new FileMembershipProvider(
                () => new List<MemberAccount> { Account("alice", "correct-horse") },
                mutate => throw new System.IO.IOException("disk full"));

            Assert.IsTrue(provider.ValidateUser("alice", "correct-horse"));
        }

        private static MemberAccount Account(string login, string password)
        {
            var account = new MemberAccount { Login = login, Roles = new List<string>() };
            account.PasswordHash = _hasher.HashPassword(account, password);
            return account;
        }

        private static FileMembershipProvider MakeProvider(SaveCapture capture, params MemberAccount[] accounts)
        {
            return new FileMembershipProvider(
                () => new List<MemberAccount>(accounts),
                mutate =>
                {
                    var list = new List<MemberAccount>(accounts);
                    mutate(list);
                    capture.Saved = list;
                });
        }

        private class SaveCapture
        {
            public List<MemberAccount> Saved;
        }
    }
}
