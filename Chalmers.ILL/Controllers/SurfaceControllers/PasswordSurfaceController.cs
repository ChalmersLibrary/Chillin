using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Chalmers.ILL.Members;

namespace Chalmers.ILL.Controllers.SurfaceControllers
{
    // Self-service on the caller's own account (requires their own current password to change
    // it) - not an order/member-admin mutation, so safe for Viewer.
    [AllowViewer]
    public class PasswordSurfaceController : Controller
    {
        private static readonly log4net.ILog _log = log4net.LogManager.GetLogger(typeof(PasswordSurfaceController));

        // The form posts here directly (not to the settings page itself), so redirects must name
        // the settings page explicitly instead of reusing Request.Path.
        const string SettingsPageUrl = "/bestaellningar/instaellningar/";

        readonly Func<string, string, bool> _validateUser;
        readonly Func<string, string, string, bool> _changePassword;
        readonly Func<HttpContext, string, Task> _renewSignIn;
        readonly LoginThrottle _throttle;

        // See the same attribute on LoginSurfaceController for why this is required: without it,
        // ASP.NET Core's DI-based controller activation is ambiguous between this constructor and
        // the test-only one below, and throws on the very first request - invisible to unit tests.
        [ActivatorUtilitiesConstructor]
        public PasswordSurfaceController(FileMembershipProvider membershipProvider, LoginThrottle throttle)
            : this(membershipProvider.ValidateUser, membershipProvider.ChangePassword,
                (ctx, login) => MemberClaims.SignInAsync(ctx, login,
                    ctx.User.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList(),
                    MemberClaims.Stamp(membershipProvider.GetUser(login))),
                throttle)
        {
        }

        // Allows tests to control the membership outcome without a configured Membership provider.
        public PasswordSurfaceController(Func<string, string, bool> validateUser, Func<string, string, string, bool> changePassword, Func<HttpContext, string, Task> renewSignIn = null, LoginThrottle throttle = null)
        {
            _throttle = throttle ?? new LoginThrottle();
            _validateUser = validateUser;
            _changePassword = changePassword;
            _renewSignIn = renewSignIn ?? ((ctx, login) => Task.CompletedTask);
        }

        [HttpGet]
        public ActionResult RenderChangePasswordAction()
        {
            return PartialView("Settings/ChangePassword", new Models.PartialPage.Settings.ChangePassword());
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<ActionResult> ChangePassword(Models.PartialPage.Settings.ChangePassword model)
        {
            if (!ModelState.IsValid)
                return Redirect(SettingsPageUrl + "?error=invalid-model");

            // Use the signed authentication identity, not the unsigned ChalmersILL_memberLoginName
            // cookie - that cookie is client-writable and must never decide whose password changes.
            var loginName = User.Identity?.Name ?? "";

            // The same limit as the login (LoginThrottle): the current password is a password check too.
            var address = HttpContext.Connection.RemoteIpAddress?.ToString();
            if (!_throttle.TryBegin(address, loginName))
                return Redirect(SettingsPageUrl + "?error=too-many-attempts");

            if (!_validateUser(loginName, model.CurrentPassword))
                return Redirect(SettingsPageUrl + "?error=invalid-member");
            _throttle.Succeeded(address, loginName);

            try
            {
                if (_changePassword(loginName, model.CurrentPassword, model.NewPassword))
                {
                    // The new password ends every session made with the old one
                    // (MemberSessionValidator) - except this one, which gets a cookie with the new stamp.
                    await _renewSignIn(HttpContext, loginName);
                    return Redirect(SettingsPageUrl + "?success=true");
                }

                _log.Warn($"ChangePassword returned false for user '{loginName}'.");
                return Redirect(SettingsPageUrl + "?error=invalid-member");
            }
            catch (Exception ex)
            {
                _log.Error($"ChangePassword threw for user '{loginName}'.", ex);
                return Redirect(SettingsPageUrl + "?error=invalid-member");
            }
        }
    }
}
