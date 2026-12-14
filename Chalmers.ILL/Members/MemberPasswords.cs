using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Chalmers.ILL.Members
{
    // The one password hasher for members.json: FileMembershipProvider, MemberAdminService and the
    // Chalmers.ILL.HashPassword tool all use this.
    //
    // New hashes are IdentityV3 (PBKDF2-HMAC-SHA512). Hashes in the older IdentityV2 format (what
    // System.Web.Helpers.Crypto produced, and what members.json was filled with before 2026-12-14)
    // still verify; FileMembershipProvider.ValidateUser rewrites them as V3 at the next login.
    public static class MemberPasswords
    {
        public static readonly PasswordHasher<MemberAccount> Hasher =
            new PasswordHasher<MemberAccount>(Options.Create(new PasswordHasherOptions
            {
                CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3
            }));
    }
}
