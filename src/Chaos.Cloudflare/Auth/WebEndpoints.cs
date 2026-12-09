using SharpFlare;

namespace Chaos.Cloudflare.Auth;

/// <summary><c>/v1/web/session</c> and <c>/v1/web/signout</c>.</summary>
internal static class WebEndpoints
{
    public static CfRouter Map(CfRouter router) => Web.WebReadEndpoints.Map(router)
        .Get("/v1/web/session", async ctx =>
        {
            var (caller, refusal) = await WebSessions.RequireAsync(ctx, TimeProvider.System, write: false);
            return caller is null ? refusal! : WebSessions.Session(ctx, caller);
        })
        .Post("/v1/web/signout", async ctx =>
        {
            var (caller, refusal) = await WebSessions.RequireAsync(ctx, TimeProvider.System, write: true);
            return caller is null ? refusal! : await WebSessions.SignOutAsync(ctx, caller, TimeProvider.System);
        })
        .Get("/v1/web/events", async ctx =>
        {
            var (caller, refusal) = await WebSessions.RequireAsync(ctx, TimeProvider.System, write: false);
            if (caller is null)
            {
                return refusal!;
            }

            // The browser names the session it rendered; another one means the cookie changed in another tab.
            if (!Guid.TryParse(ctx.Request.Query.GetValueOrDefault("device"), out var device) || device != caller.DeviceId)
            {
                return ProblemResults.Problem(409, "Your web session changed. Refresh and try again.");
            }

            // The event stream itself is not built yet (CF9, decision D-CF4).
            return CfResponse.Text("", 404);
        })
        // The rest of /v1/web (the reads and writes, CF7 and later) is behind the same session check, which is all there is so far.
        .Any("/v1/web/*", async ctx =>
        {
            var (caller, refusal) = await WebSessions.RequireAsync(ctx, TimeProvider.System, write: ctx.Request.Method is not ("GET" or "HEAD"));
            return caller is null ? refusal! : CfResponse.Text("", 404);
        });
}
