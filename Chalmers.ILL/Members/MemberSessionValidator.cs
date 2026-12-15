using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Chalmers.ILL.Members
{
    /// <summary>
    /// Keeps a login in step with members.json (CookieAuthenticationEvents.OnValidatePrincipal,
    /// Program.cs). The roles are claims in the auth cookie, set at login; without this a removed
    /// account kept working, and changed roles only took effect at the next login, for as long
    /// as the cookie lived. Now a removed account is logged out at its next request, and changed
    /// roles apply from the next request.
    ///
    /// The accounts are cached for a short while, since this runs on every request and
    /// members.json is on a slow network disk in App Service. Changes the app makes itself
    /// (MemberFileStore.Save) are seen at once; hand edits of the file within CacheFor.
    /// </summary>
    public class MemberSessionValidator
    {
        public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

        private readonly Func<List<MemberAccount>> _loadAccounts;
        private readonly Func<long> _version;
        private readonly Func<DateTime> _now;
        private readonly object _cacheLock = new object();
        private List<MemberAccount> _accounts;
        private DateTime _loadedAt;
        private long _loadedVersion;

        public MemberSessionValidator(Func<List<MemberAccount>> loadAccounts, Func<long> version, Func<DateTime> now = null)
        {
            _loadAccounts = loadAccounts;
            _version = version;
            _now = now ?? (() => DateTime.UtcNow);
        }

        public Task ValidateAsync(CookieValidatePrincipalContext context)
        {
            var principal = context.Principal;
            var login = principal?.Identity?.Name;
            if (string.IsNullOrEmpty(login))
                return Task.CompletedTask;

            var result = Check(principal);
            // Rejected, not signed out: a sign-out would send a cookie-deleting header, and after a
            // password change that header, from a request still in flight with the old cookie, can
            // reach the browser after the renewed cookie and log the user out. A rejected cookie
            // counts as not logged in on every request anyway, until a login replaces it.
            if (result.Reject)
            {
                context.RejectPrincipal();
            }
            else if (result.Replacement != null)
            {
                context.ReplacePrincipal(result.Replacement);
                context.ShouldRenew = true;
            }
            return Task.CompletedTask;
        }

        /// <summary>Reject: the account is gone, or its password has changed since this cookie was
        /// made (the stamp differs - see MemberClaims). Replacement: the same login with the
        /// account's current roles.</summary>
        public (bool Reject, ClaimsPrincipal Replacement) Check(ClaimsPrincipal principal)
        {
            var login = principal.Identity.Name;
            var account = Accounts().FirstOrDefault(a => string.Equals(a.Login, login, StringComparison.OrdinalIgnoreCase));
            if (account == null)
                return (true, null);
            if (principal.FindFirst(MemberClaims.StampType)?.Value != MemberClaims.Stamp(account))
                return (true, null);

            var current = new HashSet<string>(account.Roles ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            var inCookie = new HashSet<string>(principal.FindAll(ClaimTypes.Role).Select(c => c.Value), StringComparer.OrdinalIgnoreCase);
            if (current.SetEquals(inCookie))
                return (false, null);

            var claims = principal.Claims.Where(c => c.Type != ClaimTypes.Role).ToList();
            claims.AddRange(current.Select(r => new Claim(ClaimTypes.Role, r)));
            var identity = new ClaimsIdentity(claims, principal.Identity.AuthenticationType);
            return (false, new ClaimsPrincipal(identity));
        }

        private List<MemberAccount> Accounts()
        {
            lock (_cacheLock)
            {
                var version = _version();
                if (_accounts == null || version != _loadedVersion || _now() - _loadedAt >= CacheFor)
                {
                    var loaded = _loadAccounts();
                    // An unreadable file loads as no accounts (MemberFileStore.Load logs it). That
                    // would log everyone out on a passing read error, so keep the last good copy -
                    // unless the app itself just saved the file (then empty really means empty).
                    if (loaded.Count > 0 || _accounts == null || version != _loadedVersion)
                        _accounts = loaded;
                    _loadedAt = _now();
                    _loadedVersion = version;
                }
                return _accounts;
            }
        }
    }
}
