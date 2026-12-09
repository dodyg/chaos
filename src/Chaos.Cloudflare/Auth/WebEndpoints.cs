using SharpFlare;

namespace Chaos.Cloudflare.Auth;

/// <summary><c>/v1/web/session</c> and <c>/v1/web/signout</c>.</summary>
internal static class WebEndpoints
{
    public static CfRouter Map(CfRouter router) => Realtime.EventEndpoints.MapWeb(Web.WebWriteEndpoints.Map(Web.WebReadEndpoints.Map(router)))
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
        // The rest of /v1/web (the reads and writes, CF7 and later) is behind the same session check, which is all there is so far.
        .Any("/v1/web/*", async ctx =>
        {
            var (caller, refusal) = await WebSessions.RequireAsync(ctx, TimeProvider.System, write: ctx.Request.Method is not ("GET" or "HEAD"));
            return caller is null ? refusal! : CfResponse.Text("", 404);
        });
}
