using System;
using Microsoft.AspNetCore.Http;

namespace Chalmers.ILL.Configuration
{
    // The app's own address is BaseUrl - the same value the QR codes and attachment links are
    // built from. A page request that arrives under any other host name is sent there instead
    // (ChalmersILL.cshtml, ChalmersILLLoginPage.cshtml). Replaces the TestServer/LiveServer pair
    // inherited from master, which needed different keys on test and live and also opened
    // SystemSurfaceController to anyone reaching the test host (2026-12-04).
    public static class CanonicalHost
    {
        // Returns where to redirect, or null when the request may stay. localhost always stays
        // (local runs, e2e). An unset or placeholder BaseUrl redirects nowhere rather than to a
        // broken address. An https BaseUrl also sends plain http on the right host over to https,
        // as the old LiveServer check did - Request.IsHttps is right behind App Service's
        // front-end because Program.cs folds in X-Forwarded-Proto.
        public static string RedirectTarget(HttpRequest request, string baseUrl)
        {
            if (string.Equals(request.Host.Host, "localhost", StringComparison.OrdinalIgnoreCase))
                return null;

            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var canonical)
                || (canonical.Scheme != Uri.UriSchemeHttp && canonical.Scheme != Uri.UriSchemeHttps))
                return null;

            var sameHost = string.Equals(request.Host.Host, canonical.Host, StringComparison.OrdinalIgnoreCase);
            var schemeOk = canonical.Scheme != Uri.UriSchemeHttps || request.IsHttps;
            if (sameHost && schemeOk)
                return null;

            return canonical.GetLeftPart(UriPartial.Authority) + "/";
        }
    }
}
