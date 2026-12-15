using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

namespace Chalmers.ILL.Members
{
    // What the auth cookie says about a member: the login name, the roles, and the account's
    // SecurityStamp. MemberSessionValidator compares the stamp with members.json on every request,
    // so a changed password ends every session made with the old one.
    public static class MemberClaims
    {
        public const string StampType = "chillin:security-stamp";

        public static string Stamp(MemberAccount account) => account?.SecurityStamp ?? "";

        public static string NewStamp() => Guid.NewGuid().ToString("N");

        public static ClaimsPrincipal Principal(string login, IEnumerable<string> roles, string passwordStamp)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, login), new Claim(StampType, passwordStamp ?? "") };
            claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        }

        public static Task SignInAsync(HttpContext httpContext, string login, IEnumerable<string> roles, string passwordStamp) =>
            httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(login, roles, passwordStamp));
    }
}
