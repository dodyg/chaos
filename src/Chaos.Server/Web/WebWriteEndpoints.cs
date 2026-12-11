using System.Security.Claims;

namespace Chaos.Server.Web;

internal static class WebWriteEndpoints
{
    public static void MapWebWrites(this RouteGroupBuilder web)
    {
        web.MapPost("/tasks", async (ClaimsPrincipal user, WebCaptureRequest request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.CaptureAsync(WebCallers.From(user), request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();

        web.MapPost("/tasks/{id:guid}/edit", async (Guid id, ClaimsPrincipal user, WebEditTaskRequest request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.EditAsync(WebCallers.From(user), id, request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/today/move", async (ClaimsPrincipal user, WebMoveDayTaskRequest request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.MoveAsync(WebCallers.From(user), request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/today/carry", async (ClaimsPrincipal user, WebCarryDayRequest request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.CarryAsync(WebCallers.From(user), request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();

        web.MapPost("/tasks/{id:guid}/reply", async (Guid id, ClaimsPrincipal user, WebTextCapture request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.ReplyAsync(WebCallers.From(user), id, request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/tasks/{id:guid}/delegations/{delegation:guid}/respond", async (Guid id, Guid delegation, ClaimsPrincipal user,
            WebDelegationResponse request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.RespondAsync(WebCallers.From(user), id, delegation, request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pages", async (ClaimsPrincipal user, WebCreatePageRequest request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.CreatePageAsync(WebCallers.From(user), request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pages/{id:guid}/delete", async (Guid id, ClaimsPrincipal user, WebDeletePageRequest request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.DeletePageAsync(WebCallers.From(user), id, request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pages/{id:guid}/move", async (Guid id, ClaimsPrincipal user, WebMovePageRequest request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.MovePageAsync(WebCallers.From(user), id, request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pages/{id:guid}/edit", async (Guid id, ClaimsPrincipal user, WebEditPageRequest request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.EditPageAsync(WebCallers.From(user), id, request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pad/{id:guid}/edit", async (Guid id, ClaimsPrincipal user, WebTextCapture request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.EditPadAsync(WebCallers.From(user), id, request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pad/{id:guid}/delete", async (Guid id, ClaimsPrincipal user, WebDeletePadRequest request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.DeletePadAsync(WebCallers.From(user), id, request, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pad", async (ClaimsPrincipal user, WebTextCapture request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.CaptureTextAsync(WebCallers.From(user), request, daily: false, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
        web.MapPost("/pages/daily/append", async (ClaimsPrincipal user, WebTextCapture request, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.CaptureTextAsync(WebCallers.From(user), request, daily: true, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();

        MapAction(web, "complete", WebTaskAction.Complete);
        MapAction(web, "reopen", WebTaskAction.Reopen);
        MapAction(web, "plan-today", WebTaskAction.PlanToday);
        MapAction(web, "add-to-my-day", WebTaskAction.AddToMyDay);
        MapAction(web, "remove-from-my-day", WebTaskAction.RemoveFromMyDay);
    }

    private static void MapAction(RouteGroupBuilder web, string route, WebTaskAction action) =>
        web.MapPost($"/tasks/{{id:guid}}/{route}", async (Guid id, ClaimsPrincipal user, WebTaskWrites writes, CancellationToken ct) =>
            (await writes.ActAsync(WebCallers.From(user), id, action, ct)).ToResult()).AddEndpointFilter<WebAntiforgery>();
}
