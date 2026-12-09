using Chaos.Cloudflare.Data;
using Microsoft.EntityFrameworkCore;

namespace Chaos.Cloudflare.Schema;

/// <summary>The queries of <c>IOAuthStore</c> (the Worker's OAuth server, CLOUDFLARE.md CF6).</summary>
internal static class OAuthQueries
{
    public static IEnumerable<QueryDef> Define(D1SchemaContext db)
    {
        string clientId = "";
        Guid id = Guid.Empty;
        string codeHash = "";
        string tokenHash = "";

        yield return new QueryDef { Name = "FindOAuthClient", Query = db.OAuthClients.Where(c => c.ClientId == clientId), Parameters = [("clientId", "string")], Entity = nameof(OAuthClientRow) };
        yield return new QueryDef { Name = "FindOAuthGrant", Query = db.OAuthAuthorizations.Where(a => a.Id == id), Parameters = [("id", "Guid")], Entity = nameof(OAuthAuthorizationRow) };
        yield return new QueryDef { Name = "FindOAuthGrantByCodeHash", Query = db.OAuthAuthorizations.Where(a => a.CodeHash == codeHash), Parameters = [("codeHash", "string")], Entity = nameof(OAuthAuthorizationRow) };
        yield return new QueryDef { Name = "FindOAuthToken", Query = db.OAuthTokens.Where(t => t.TokenHash == tokenHash), Parameters = [("tokenHash", "string")], Entity = nameof(OAuthTokenRow) };

        // Guarded updates: the number of rows changed says who won a race.
        yield return new QueryDef
        {
            Name = "RedeemOAuthCode",
            RawSql = "UPDATE \"OAuthAuthorizations\" SET \"CodeHash\" = NULL WHERE \"Id\" = ?1 AND \"CodeHash\" = ?2",
            Parameters = [("id", "Guid"), ("codeHash", "string")],
        };
        yield return new QueryDef
        {
            Name = "RedeemOAuthRefresh",
            RawSql = "UPDATE \"OAuthTokens\" SET \"RedeemedAt\" = ?1 WHERE \"TokenHash\" = ?2 AND \"RedeemedAt\" IS NULL",
            Parameters = [("now", "long"), ("tokenHash", "string")],
        };
        yield return new QueryDef
        {
            Name = "RevokeOAuthGrant",
            RawSql = "UPDATE \"OAuthAuthorizations\" SET \"RevokedAt\" = ?1 WHERE \"Id\" = ?2 AND \"RevokedAt\" IS NULL",
            Parameters = [("now", "long"), ("id", "Guid")],
        };
    }
}
