using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Chalmers.ILL.Members
{
    // Minimal membership service backed by MemberFileStore instead of a database. Used to
    // inherit System.Web.Security.MembershipProvider (no equivalent on modern .NET, see fas 3);
    // only the members actually used elsewhere in the app (ValidateUser, GetUser, ChangePassword)
    // are implemented, so the NotSupportedException stubs the base class required are gone too.
    public class FileMembershipProvider
    {
        private static readonly PasswordHasher<MemberAccount> _hasher = MemberPasswords.Hasher;
        private static readonly log4net.ILog _log = log4net.LogManager.GetLogger(typeof(FileMembershipProvider));

        private readonly Func<List<MemberAccount>> _loadAccounts;
        private readonly Action<Action<List<MemberAccount>>> _updateAccounts;

        // updateAccounts: read, change and write the accounts as one step (MemberFileStore.Update).
        public FileMembershipProvider(Func<List<MemberAccount>> loadAccounts, Action<Action<List<MemberAccount>>> updateAccounts)
        {
            _loadAccounts = loadAccounts;
            _updateAccounts = updateAccounts;
        }

        // Checked against when there is no such account, so that a login name that doesn't exist
        // takes as long to refuse as a wrong password - the answer time doesn't tell which names exist.
        private static readonly string _dummyHash = _hasher.HashPassword(new MemberAccount(), Guid.NewGuid().ToString());

        public bool ValidateUser(string username, string password)
        {
            var account = FindAccount(username);
            if (account == null || string.IsNullOrEmpty(account.PasswordHash))
            {
                _hasher.VerifyHashedPassword(new MemberAccount(), _dummyHash, password ?? "");
                return false;
            }

            var result = _hasher.VerifyHashedPassword(account, account.PasswordHash, password);
            if (result == PasswordVerificationResult.SuccessRehashNeeded)
                Rehash(username, account.PasswordHash, password);
            return result != PasswordVerificationResult.Failed;
        }

        // An older hash format (see MemberPasswords) is replaced the first time the password is
        // known to be right. A failure here costs nothing but the upgrade, so the login still
        // goes through.
        private void Rehash(string username, string oldHash, string password)
        {
            try
            {
                _updateAccounts(accounts =>
                {
                    var account = accounts.FirstOrDefault(a => IsMatch(a, username));
                    if (account != null && account.PasswordHash == oldHash)
                        account.PasswordHash = _hasher.HashPassword(account, password);
                });
            }
            catch (Exception e)
            {
                _log.Warn("Kunde inte spara lösenordshashen i nytt format för " + username + ".", e);
            }
        }

        public MemberAccount GetUser(string username) => FindAccount(username);

        public bool ChangePassword(string username, string oldPassword, string newPassword)
        {
            // A wrong password writes nothing (checked again under the lock below).
            var current = FindAccount(username);
            if (current == null || string.IsNullOrEmpty(current.PasswordHash) || !Verify(current, oldPassword))
                return false;

            var changed = false;
            _updateAccounts(accounts =>
            {
                var account = accounts.FirstOrDefault(a => IsMatch(a, username));
                if (account == null || string.IsNullOrEmpty(account.PasswordHash) || !Verify(account, oldPassword))
                    return;

                account.PasswordHash = _hasher.HashPassword(account, newPassword);
                account.SecurityStamp = MemberClaims.NewStamp();
                changed = true;
            });
            return changed;
        }

        private static bool Verify(MemberAccount account, string password) =>
            _hasher.VerifyHashedPassword(account, account.PasswordHash, password) != PasswordVerificationResult.Failed;

        private MemberAccount FindAccount(string username) => _loadAccounts().FirstOrDefault(a => IsMatch(a, username));

        private static bool IsMatch(MemberAccount account, string username) =>
            string.Equals(account.Login, username, StringComparison.OrdinalIgnoreCase);
    }
}
