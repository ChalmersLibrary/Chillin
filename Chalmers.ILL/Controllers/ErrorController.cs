using System;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Chalmers.ILL.Controllers
{
    /// <summary>
    /// The page UseExceptionHandler("/Error") (Program.cs) shows outside Development. Without it
    /// every unhandled error became an empty response, and nothing reached the log file.
    /// Anonymous, because the error may have happened before or during login.
    /// </summary>
    [AllowAnonymous]
    [IgnoreAntiforgeryToken] // re-executed for a failed request of any method
    [ApiExplorerSettings(IgnoreApi = true)]
    public class ErrorController : Controller
    {
        private static readonly log4net.ILog _log = log4net.LogManager.GetLogger(typeof(ErrorController));

        public const string Message = "Ett oväntat fel inträffade. Försök igen, och kontakta IT om felet kvarstår.";

        [Route("/Error")]
        public IActionResult Index()
        {
            var feature = HttpContext.Features.Get<IExceptionHandlerPathFeature>();
            if (feature?.Error != null)
            {
                _log.Error("Ohanterat fel vid " + Request.Method + " " + feature.Path + ".", feature.Error);
            }

            Response.StatusCode = 500;

            // jQuery's .fail() handlers show json.Message or the status text; a page is no use there.
            var isAjax = string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase)
                || (Request.Headers["Accept"].ToString().Contains("application/json") && !Request.Headers["Accept"].ToString().Contains("text/html"));
            if (isAjax)
            {
                return Json(new Models.ResultResponse { Success = false, Message = Message });
            }

            return Content(
                "<!DOCTYPE html><html lang=\"sv\"><head><meta charset=\"utf-8\"><title>Chillin - fel</title></head>" +
                "<body style=\"font-family:sans-serif;margin:3em\"><h1>Något gick fel</h1><p>" + Message + "</p>" +
                "<p><a href=\"/\">Till startsidan</a></p></body></html>",
                "text/html; charset=utf-8");
        }
    }
}
