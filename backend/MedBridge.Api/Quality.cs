using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace MedBridge;

public static class Quality
{
    public static async Task<IResult> PatientChecks(Store db, ClaimsPrincipal user)
    {
        var org = user.FindFirstValue("org")!;
        var rows = await db.Identities.AsNoTracking().Where(identity => identity.Org == org)
            .OrderBy(identity => identity.Id).Select(identity => new { identity.Id, identity.External,
                identity.Given, identity.Family, identity.Birth }).ToListAsync();
        var issues = rows.SelectMany(row => new[]
        {
            (row.Id, row.External, Field: "Given name", Missing: string.IsNullOrWhiteSpace(row.Given)),
            (row.Id, row.External, Field: "Family name", Missing: string.IsNullOrWhiteSpace(row.Family)),
            (row.Id, row.External, Field: "Birth date", Missing: string.IsNullOrWhiteSpace(row.Birth))
        }).Where(check => check.Missing).ToArray();
        var evaluated = 3 * rows.Count;
        return Results.Ok(new { records = rows.Count, evaluated, missing = issues.Length,
            completeness = evaluated > 0 ? 1d - (double)issues.Length / evaluated : (double?)null,
            issues = issues.Take(100).Select(issue => new { issue.Id, issue.External, issue.Field }) });
    }
}
