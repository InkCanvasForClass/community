using System;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class DeveloperPlatformAuthService
    {
        internal const int BrowserCallbackPort = 53684;
        internal const string BrowserCallbackUrl = "http://127.0.0.1:53684/platform-callback";

        internal async Task<DeveloperPlatformSession> SignInWithBrowserAsync(
            string baseUrl,
            CancellationToken cancellationToken = default)
        {
            string normalizedBase = (baseUrl ?? "https://dev-api.dy.ci/api").TrimEnd('/');
            var completion = new TaskCompletionSource<DeveloperPlatformSession>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            using var server = new LoopbackHttpServer(
                BrowserCallbackPort,
                request => HandleRequest(request, completion),
                timeout.Token);

            string next = Uri.EscapeDataString(BrowserCallbackUrl);
            string loginUrl = normalizedBase + "/accounts/oidc/login/?next=" + next;
            Process.Start(new ProcessStartInfo(loginUrl) { UseShellExecute = true });

            try
            {
                return await completion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new DeveloperPlatformException("Developer platform browser login timed out.");
            }
        }

        private static LoopbackHttpResponse HandleRequest(
            LoopbackHttpRequest request,
            TaskCompletionSource<DeveloperPlatformSession> completion)
        {
            int queryIndex = (request.Target ?? string.Empty).IndexOf('?');
            string path = queryIndex >= 0
                ? request.Target.Substring(0, queryIndex)
                : request.Target ?? string.Empty;

            if (string.Equals(request.Method, "GET", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(path, "/platform-callback", StringComparison.OrdinalIgnoreCase))
            {
                return LoopbackHttpResponse.Html(BuildCallbackPage());
            }

            if (string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(path, "/platform-token", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    DeveloperPlatformSession session =
                        JsonSerializer.Deserialize<DeveloperPlatformSession>(request.Body);
                    if (session == null ||
                        (string.IsNullOrWhiteSpace(session.AccessToken) &&
                         string.IsNullOrWhiteSpace(session.RefreshToken)))
                    {
                        throw new InvalidOperationException("Token payload is empty.");
                    }
                    completion.TrySetResult(session);
                    return LoopbackHttpResponse.Text("ok", stopServer: true);
                }
                catch (Exception ex)
                {
                    completion.TrySetException(
                        new DeveloperPlatformException(
                            "Developer platform browser callback was invalid: " + ex.Message));
                    return LoopbackHttpResponse.Text("invalid token payload", 400, stopServer: true);
                }
            }

            return LoopbackHttpResponse.Text("Not found", 404);
        }

        private static string BuildCallbackPage()
        {
            string successTitle = WebUtility.HtmlEncode(Loc.Get("PlatformBrowser_SuccessTitle"));
            string successBody = WebUtility.HtmlEncode(Loc.Get("PlatformBrowser_SuccessBody"));
            string failedTitle = WebUtility.HtmlEncode(Loc.Get("PlatformBrowser_FailedTitle"));
            string failedBody = WebUtility.HtmlEncode(Loc.Get("PlatformBrowser_FailedBody"));
            return "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                   "<title>" + successTitle + "</title></head>" +
                   "<body style=\"font-family:Segoe UI,sans-serif;background:#f2f3f0;color:#202522;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0\">" +
                   "<div id=\"card\" style=\"background:#fff;border:1px solid #dde1db;border-radius:8px;padding:28px 32px;max-width:460px\">" +
                   "<h1 style=\"font-size:20px;margin:0 0 10px\">" + successTitle + "</h1>" +
                   "<p style=\"margin:0;color:#69716b;line-height:1.6\">" + successBody + "</p></div>" +
                   "<script>(function(){const hash=new URLSearchParams(location.hash.replace(/^#/,''));const query=new URLSearchParams(location.search);" +
                   "const access=hash.get('access_token')||query.get('access_token');const refresh=hash.get('refresh_token')||query.get('refresh_token');" +
                   "const card=document.getElementById('card');" +
                   "if(!access&&!refresh){card.innerHTML='<h1>" + failedTitle.Replace("'", "\\'") + "</h1><p>" + failedBody.Replace("'", "\\'") + "</p>';return;}" +
                   "fetch('/platform-token',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({access_token:access||'',refresh_token:refresh||''})})" +
                   ".then(r=>{if(!r.ok)throw new Error('HTTP '+r.status);history.replaceState(null,'',location.pathname);})" +
                   ".catch(()=>{card.innerHTML='<h1>" + failedTitle.Replace("'", "\\'") + "</h1><p>" + failedBody.Replace("'", "\\'") + "</p>';});})();</script>" +
                   "</body></html>";
        }
    }
}
