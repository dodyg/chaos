using System.Globalization;
using Chaos.Cloudflare.Data;
using Chaos.Server.Auth;
using SharpFlare;

namespace Chaos.Cloudflare.Auth;

/// <summary>The email-code sign-in pages (<c>/signin</c>, <c>/signin/email</c>, <c>/signin/verify</c>) and the development outbox, over the Core services.</summary>
internal static class SignInEndpoints
{
    public const string SignInCookie = "chaos.signin";
    private const string AuthorizePath = "/connect/authorize";
    private const string AppPath = "/app";
    private static readonly IReadOnlyList<(string Key, string Display)> NoProviders = [];

    public static CfRouter Map(CfRouter router) => router
        .Get("/signin", ShowEmailPage)
        .Post("/signin/email", PostEmail)
        .Post("/signin/verify", PostVerify)
        .Get("/__dev/outbox", DevOutbox);

    private static string Key(CfRouteContext ctx) => ctx.Env.GetSecret("CHAOS_COOKIE_KEY");

    private static bool Secure(CfRouteContext ctx) => ctx.Request.Url.StartsWith("https:", StringComparison.OrdinalIgnoreCase);

    private static string? Cookie(CfRouteContext ctx, string name) => Cookies.Parse(ctx.Request.Headers["cookie"]).GetValueOrDefault(name);

    /// <summary>The form field for this browser, and the cookie to set when it had no token yet.</summary>
    private static (CsrfField Field, string? SetCookie) Csrf(CfRouteContext ctx)
    {
        var token = Cookie(ctx, Auth.Csrf.CookieName);
        var fresh = string.IsNullOrEmpty(token);
        token = fresh ? Auth.Csrf.NewToken() : token!;
        return (new CsrfField(Auth.Csrf.FieldName, Auth.Csrf.FieldFor(token, Key(ctx))), fresh ? Cookies.Write(Auth.Csrf.CookieName, token, Secure(ctx)) : null);
    }

    private static CfResponse With(CfResponse response, string? setCookie) => setCookie is null ? response : response.WithHeader("set-cookie", setCookie);

    private static CfResponse BadRequest() => CfResponse.Text("", 400);

    private static EmailCodeService Codes(CfRouteContext ctx)
    {
        var db = ctx.Env.GetD1("DB");
        var dev = ctx.Env.TryGetVar("CHAOS_DEV_OUTBOX") == "1";
        return new EmailCodeService(new D1EmailCodeStore(db), new DevOutboxEmailSender(db, dev, TimeProvider.System), TimeProvider.System, new SignInOptions(), new NullLog());
    }

    private static Task<CfResponse> ShowEmailPage(CfRouteContext ctx)
    {
        var (field, set) = Csrf(ctx);
        return Task.FromResult(With(SignInPages.EmailPage(field, NoProviders, SafeReturn(ctx.Request.Query.GetValueOrDefault("ReturnUrl"))), set));
    }

    /// <summary>The form's fields when its antiforgery check passes, otherwise null.</summary>
    private static async Task<Dictionary<string, string>?> CheckedForm(CfRouteContext ctx)
    {
        var form = Form.Parse(await ctx.Request.TextAsync());
        return Auth.Csrf.Valid(Cookie(ctx, Auth.Csrf.CookieName), form.GetValueOrDefault(Auth.Csrf.FieldName), Key(ctx)) ? form : null;
    }

    private static async Task<CfResponse> PostEmail(CfRouteContext ctx)
    {
        if (await CheckedForm(ctx) is not { } form)
        {
            return BadRequest();
        }

        var (field, set) = Csrf(ctx);
        var ret = SafeReturn(form.GetValueOrDefault("returnUrl"));
        if (!await RateLimits.TryAcquireAsync(ctx.Env, "signin:" + RateLimits.Address(ctx.Request), RateLimits.SignInIp))
        {
            return With(SignInPages.EmailPage(field, NoProviders, ret, "Too many sign-in attempts from this network. Try again in an hour.", 429), set);
        }

        if (!TryParseEmail(form.GetValueOrDefault("email"), out var address))
        {
            return With(SignInPages.EmailPage(field, NoProviders, ret, "Enter a valid email address.", 400), set);
        }

        // The same page follows whether or not the address already has an account.
        return With(await Codes(ctx).IssueAsync(address, default) switch
        {
            CodeIssue.Sent => SignInPages.CodePage(field, address, ret),
            CodeIssue.RateLimited => SignInPages.EmailPage(field, NoProviders, ret, "Too many codes were sent to that address. Wait a while and try again.", 429),
            _ => SignInPages.EmailPage(field, NoProviders, ret, "We could not send the code. Try again in a moment.", 503),
        }, set);
    }

    private static async Task<CfResponse> PostVerify(CfRouteContext ctx)
    {
        if (await CheckedForm(ctx) is not { } form)
        {
            return BadRequest();
        }

        var (field, set) = Csrf(ctx);
        var ret = SafeReturn(form.GetValueOrDefault("returnUrl"));
        if (!await RateLimits.TryAcquireAsync(ctx.Env, "signin:" + RateLimits.Address(ctx.Request), RateLimits.SignInIp))
        {
            return With(SignInPages.EmailPage(field, NoProviders, ret, "Too many sign-in attempts from this network. Try again in an hour.", 429), set);
        }

        if (!TryParseEmail(form.GetValueOrDefault("email"), out var address))
        {
            return With(SignInPages.EmailPage(field, NoProviders, ret, "Enter a valid email address.", 400), set);
        }

        var digits = (form.GetValueOrDefault("code") ?? string.Empty).Trim();
        if (digits.Length != 6 || !digits.All(char.IsAsciiDigit))
        {
            return With(SignInPages.CodePage(field, address, ret, error: "The code is 6 digits.", status: 400), set);
        }

        switch (await Codes(ctx).VerifyAsync(address, digits, default))
        {
            case CodeCheck.Wrong:
                return With(SignInPages.CodePage(field, address, ret, error: "That code is not right. Check it and try again.", status: 400), set);
            case CodeCheck.NoLiveCode:
                return With(SignInPages.EmailPage(field, NoProviders, ret, "That code has expired or can no longer be used. Ask for a new one.", 400), set);
        }

        var account = await new AccountService(new D1AccountStore(ctx.Env.GetD1("DB")), TimeProvider.System).SignInWithEmailAsync(address, default);
        if (account is null)
        {
            return SignInPages.MessagePage("Account unavailable", "This account was deleted.", 403);
        }

        if (ret == AppPath)
        {
            // The PWA: a web session (and its device) instead of the plain sign-in cookie, then straight to the app.
            var cookies = await WebSessions.SignInAsync(ctx.Env.GetD1("DB"), account.Id, Key(ctx), Secure(ctx), TimeProvider.System);
            return WebSessions.WithCookies(CfResponse.Text("", 302).WithHeader("location", ret), cookies);
        }

        var cookie = Cookies.Write(SignInCookie, SignedCookie.Sign(account.Id.ToString("D") + "|" + DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture), Key(ctx)), Secure(ctx));
        var response = ret is null
            ? SignInPages.MessagePage("You are signed in", "You can close this tab and return to Chaos.")
            : CfResponse.Text("", 302).WithHeader("location", ret);
        return response.WithHeader("set-cookie", cookie);
    }

    private static async Task<CfResponse> DevOutbox(CfRouteContext ctx)
    {
        // Only where the variable is set (local development); anywhere else the path does not exist.
        if (ctx.Env.TryGetVar("CHAOS_DEV_OUTBOX") != "1")
        {
            return CfResponse.Text("", 404);
        }

        var to = ctx.Request.Query.GetValueOrDefault("to") ?? "";
        var rows = (await D1Queries.FindDevOutboxStatement(ctx.Env.GetD1("DB"), to).AllAsync()).DeserializeResults(D1JsonContext.Default.DevOutboxRowD1);
        return CfResponse.Json(rows.Select(r => new OutboxWire(r.ToAddress, r.Subject, r.Body)).ToArray(), WorkerJsonContext.Default.OutboxWireArray);
    }

    /// <summary>Allow only the app, an invitation or the desktop authorize endpoint.</summary>
    internal static string? SafeReturn(string? returnUrl) =>
        returnUrl == AppPath ||
        (returnUrl is not null && returnUrl.StartsWith("/invite/", StringComparison.Ordinal) && returnUrl.Length < 4096 && Uri.TryCreate(returnUrl, UriKind.Relative, out _)) ||
        (returnUrl is not null && returnUrl.StartsWith(AuthorizePath + "?", StringComparison.Ordinal) && returnUrl.Length < 4096)
            ? returnUrl
            : null;

    private static bool TryParseEmail(string? value, out string address)
    {
        address = string.Empty;
        var trimmed = value?.Trim();
        var at = trimmed?.IndexOf('@') ?? -1;
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 254 || at < 1 || at != trimmed.LastIndexOf('@') || at == trimmed.Length - 1
            || trimmed.Any(c => char.IsWhiteSpace(c) || c is '<' or '>' or '"' or ',' or ';' or '(' or ')') || !trimmed[(at + 1)..].Contains('.') || trimmed.EndsWith('.'))
        {
            return false;
        }

        address = AccountService.NormalizeEmail(trimmed);
        return true;
    }
}
