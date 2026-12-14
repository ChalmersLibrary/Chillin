using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;

namespace Chalmers.ILL.Members
{
    // What the auth cookie says about a member: the login name, the roles, and a stamp of the
    // password. MemberSessionValidator compares the stamp with members.json on every request, so a
    // changed password ends every session made with the old one.
    public static class MemberClaims
    {
        public const string PasswordStampType = "chillin:password-stamp";

        // A short fingerprint of the stored hash, not the hash itself - the cookie is encrypted, but
        // there is no reason for it to carry anything a password could be guessed from.
        public static string PasswordStamp(string passwordHash) =>
            string.IsNullOrEmpty(passwordHash) ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash))).Substring(0, 16);

        public static ClaimsPrincipal Principal(string login, IEnumerable<string> roles, string passwordStamp)
        {
            var claims = new List<Claim> { new Claim(ClaimTypes.Name, login), new Claim(PasswordStampType, passwordStamp ?? "") };
            claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
        }

        public static Task SignInAsync(HttpContext httpContext, string login, IEnumerable<string> roles, string passwordStamp) =>
            httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, Principal(login, roles, passwordStamp));
    }
}
