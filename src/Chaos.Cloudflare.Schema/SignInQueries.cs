using Microsoft.EntityFrameworkCore;
using Chaos.Cloudflare.Data;
using Chaos.Server.Data;

namespace Chaos.Cloudflare.Schema;

/// <summary>The queries of <c>IEmailCodeStore</c> and <c>IAccountStore</c> (email sign-in).</summary>
internal static class SignInQueries
{
    public static IEnumerable<QueryDef> Define(D1SchemaContext db)
    {
        string email = "";
        string to = "";
        string provider = "";
        string subject = "";
        Guid id = Guid.Empty;
        Guid account = Guid.Empty;

        yield return new QueryDef { Name = "FindAccountByEmail", Query = db.Accounts.Where(a => a.PrimaryEmail == email), Parameters = [("email", "string")], Entity = nameof(Account) };
        yield return new QueryDef { Name = "FindLiveAccount", Query = db.Accounts.Where(a => a.Id == id && a.DeletedAt == null), Parameters = [("id", "Guid")], Entity = nameof(Account) };
        yield return new QueryDef { Name = "FindDevice", Query = db.Devices.Where(d => d.Id == id), Parameters = [("id", "Guid")], Entity = nameof(Device) };
        yield return new QueryDef { Name = "FindLoginsOfAccount", Query = db.AccountLogins.Where(l => l.AccountId == account), Parameters = [("account", "Guid")], Entity = nameof(AccountLogin) };
        yield return new QueryDef { Name = "FindAccountLogin", Query = db.AccountLogins.Where(l => l.Provider == provider && l.Subject == subject), Parameters = [("provider", "string"), ("subject", "string")], Entity = nameof(AccountLogin) };

        yield return new QueryDef { Name = "FindDevOutbox", Query = db.DevOutbox.Where(m => m.ToAddress == to).OrderBy(m => m.Id), Parameters = [("to", "string")], Entity = nameof(DevOutboxRow) };

        yield return new QueryDef
        {
            Name = "CountEmailCodesSince",
            RawSql = "SELECT COUNT(*) AS \"Value\" FROM \"EmailCodes\" WHERE \"Email\" = ?1 AND \"CreatedAt\" > ?2",
            Parameters = [("email", "string"), ("since", "long")],
        };
        yield return new QueryDef
        {
            Name = "FindLiveEmailCode",
            RawSql = "SELECT * FROM \"EmailCodes\" WHERE \"Email\" = ?1 AND \"ConsumedAt\" IS NULL AND \"ExpiresAt\" > ?2 AND \"Attempts\" < 5 ORDER BY \"CreatedAt\" DESC LIMIT 1",
            Parameters = [("email", "string"), ("now", "long")],
            Entity = nameof(EmailCode),
        };
        yield return new QueryDef
        {
            Name = "DeleteEmailCodeById",
            RawSql = "DELETE FROM \"EmailCodes\" WHERE \"Id\" = ?1",
            Parameters = [("id", "Guid")],
        };
        // Guarded updates: the rows changed say whether this request got there first.
        yield return new QueryDef
        {
            Name = "CountEmailCodeAttempt",
            RawSql = "UPDATE \"EmailCodes\" SET \"Attempts\" = \"Attempts\" + 1 WHERE \"Id\" = ?1 AND \"ConsumedAt\" IS NULL AND \"Attempts\" < 5",
            Parameters = [("id", "Guid")],
        };
        yield return new QueryDef
        {
            Name = "ConsumeEmailCode",
            RawSql = "UPDATE \"EmailCodes\" SET \"ConsumedAt\" = ?1 WHERE \"Id\" = ?2 AND \"ConsumedAt\" IS NULL",
            Parameters = [("now", "long"), ("id", "Guid")],
        };
    }
}
