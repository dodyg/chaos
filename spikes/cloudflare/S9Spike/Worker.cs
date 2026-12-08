using System.Text;
using System.Text.Json;
using SharpFlare;

namespace S9Spike;

[Worker]
public sealed class Worker : WorkerEntrypoint
{
    private static readonly CfRouter Router = new CfRouter()
        .Get("/s9/fetch-get", async ctx =>
        {
            var r = await CfFetch.FetchAsync("https://httpbin.org/anything?x=1", new CfFetchInit { Headers = new CfHeaders { ["x-chaos"] = "spike" } });
            return CfResponse.OkText(r.Status + " " + await r.TextAsync());
        })
        .Get("/s9/fetch-post", async ctx =>
        {
            var init = new CfFetchInit { Method = "POST", TextBody = "{\"hello\":\"world\"}" };
            init.Headers = new CfHeaders { ["content-type"] = "application/json", ["authorization"] = "Bearer test-token" };
            var r = await CfFetch.FetchAsync("https://httpbin.org/anything", init);
            return CfResponse.OkText(r.Status + " " + await r.TextAsync());
        })
        // S9.3: build (do not send) the provider request
        .Get("/s9/email-dry", ctx =>
        {
            var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms))
            {
                w.WriteStartObject();
                w.WriteString("from", "Chaos <no-reply@example.invalid>");
                w.WriteStartArray("to"); w.WriteStringValue("test@example.invalid"); w.WriteEndArray();
                w.WriteString("subject", "Your sign-in code");
                w.WriteString("text", "Your code is 123456");
                w.WriteEndObject();
            }
            var body = Encoding.UTF8.GetString(ms.ToArray());
            return CfResponse.OkText("DRY RUN, not sent. bindings=[" + string.Join(",", ctx.Env.GetBindingNames()) + "] body=" + body);
        });

    public override Task<CfResponse> FetchAsync(CfRequest request, CfEnv env, CfExecutionContext ctx)
        => Router.RunAsync(request, env, ctx);
}
