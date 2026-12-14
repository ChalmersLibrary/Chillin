using Chalmers.ILL.Models.Page;
using Microsoft.AspNetCore.Http;
using System;

namespace Chalmers.ILL.Members
{
    // Who the current member is, for order locks and log entries. Read from the signed login
    // (the auth cookie's Name claim) on every request: it lasts as long as the login does and
    // can't be edited in the browser. Used to be three plain cookies set at login.
    public class MemberInfoManager : IMemberInfoManager
    {
        // The plain cookies earlier versions set. Only deleted now (at logout), so they don't linger.
        private static readonly string[] LegacyCookieKeys = { "ChalmersILL_memberId", "ChalmersILL_memberText", "ChalmersILL_memberLoginName" };

        public int GetCurrentMemberId(HttpRequest request, HttpResponse response)
        {
            var login = LoginName(request);
            return String.IsNullOrEmpty(login) ? 0 : StableMemberId(login);
        }

        public string GetCurrentMemberText(HttpRequest request, HttpResponse response) => LoginName(request);

        public string GetCurrentMemberLoginName(HttpRequest request, HttpResponse response) => LoginName(request);

        public void PopulateModelWithMemberData(HttpRequest request, HttpResponse response, ChalmersILLModel model)
        {
            model.CurrentMemberId = GetCurrentMemberId(request, response);
            model.CurrentMemberText = GetCurrentMemberText(request, response);
            model.CurrentMemberLoginName = GetCurrentMemberLoginName(request, response);
        }

        public void ClearMemberCache(HttpResponse response)
        {
            foreach (var key in LegacyCookieKeys)
                response.Cookies.Delete(key);
        }

        private static string LoginName(HttpRequest request)
        {
            var identity = request?.HttpContext?.User?.Identity;
            return identity?.IsAuthenticated == true ? identity.Name ?? "" : "";
        }

        // MemberAccount (Members/MemberAccount.cs) has no persisted numeric id - it never got one
        // after the Umbraco member database (which had one) was replaced by members.json (fas 6).
        // Every lock comparison treats 0 as "not a real member" (see e.g.
        // ChalmersILLOrderListPage.cshtml's AsInt(...) != 0 check), so a shared 0 made a lock taken
        // by anyone look like no lock at all. Deriving a stable id from the login name avoids a
        // members.json migration. SHA-256 rather than string.GetHashCode(), which is randomized per
        // process since .NET Core. Case-insensitive to match FileMembershipProvider/MemberAdminService.
        public static int StableMemberId(string login)
        {
            var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(login.ToLowerInvariant()));
            var id = BitConverter.ToInt32(hash, 0) & 0x7FFFFFFF;
            return id == 0 ? 1 : id; // 0 is the "no member"/"unlocked" sentinel throughout the app
        }
    }
}
