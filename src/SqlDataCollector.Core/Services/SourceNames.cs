using SqlDataCollector.Extract;
using SqlDataCollector.Models;

namespace SqlDataCollector.Services;

/// <summary>
/// Default names of new extract jobs. The database name is enough as long as one server has it; when another server collects a database
/// of the same name (one ERP per branch), the server name is added, so their tables do not meet in one target table and export folder.
/// Pure, unit tested; the user can type other names.
/// </summary>
public static class SourceNames
{
    /// <summary>ERP → erp; ankara_erp when another server's ERP already uses "erp" in this target database.</summary>
    /// <param name="jobs">The existing jobs; only those of the same target count, or all while no target is chosen.</param>
    public static string Schema(int serverId, string serverName, string database, int targetServerId, string? targetDatabase, IEnumerable<ExtractJobDef> jobs)
    {
        var plain = TargetTableManager.SuggestSchema(database);
        var there = jobs.Where(j => targetServerId == 0 || (j.TargetServerId == targetServerId
            && (string.IsNullOrEmpty(targetDatabase) || Same(j.TargetDatabase, targetDatabase)))).ToList();
        var mine = there.Where(j => j.SourceServerId == serverId && Same(j.SourceDatabase, database)).ToList();
        var others = there.Where(j => j.SourceServerId != serverId).ToList();
        bool Uses(List<ExtractJobDef> list, string schema) => list.Any(j => Same(j.TargetSchema, schema));

        var withServer = WithServer(serverId, serverName, plain);
        if (Uses(others, withServer)) withServer = $"{withServer}_{serverId}";   // "Ankara 1" and "Ankara-1"
        if (Uses(mine, withServer)) return withServer;                           // stays with what this source has
        if (Uses(mine, plain)) return plain;
        return others.Any(j => Same(j.TargetSchema, plain) && Same(TargetTableManager.SuggestSchema(j.SourceDatabase), plain)) ? withServer : plain;
    }

    private static string WithServer(int serverId, string serverName, string plain)
    {
        var server = TargetTableManager.SuggestSchema(serverName);
        if (server != plain && server.Split('_').Contains(plain)) return server;   // ANKARA-ERP + ERP → ankara_erp
        var name = TargetTableManager.SuggestSchema($"{serverName}_{plain}");
        return name == plain ? $"server{serverId}_{plain}" : name;                 // a server name without letters and digits
    }

    /// <summary>ERP_dbo_Orders; with the server name in front when another job has that name (job names are unique).</summary>
    public static string Job(string serverName, string database, string schema, string table, IEnumerable<ExtractJobDef> jobs)
    {
        var name = $"{database}_{schema}_{table}";
        return jobs.Any(j => Same(j.Name, name)) ? $"{serverName}_{name}" : name;
    }

    /// <summary>Jobs that fill this target table from another server or database: the rows of all of them end up in it.</summary>
    public static List<ExtractJobDef> SharingTable(ExtractJobDef job, string targetTable, IEnumerable<ExtractJobDef> jobs) => jobs
        .Where(j => (job.ExtractJobId == 0 || j.ExtractJobId != job.ExtractJobId)
            && j.TargetServerId == job.TargetServerId && Same(j.TargetDatabase, job.TargetDatabase) && Same(j.TargetSchema, job.TargetSchema) && Same(j.TargetTable, targetTable)
            && (j.SourceServerId != job.SourceServerId || !Same(j.SourceDatabase, job.SourceDatabase))).ToList();

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
