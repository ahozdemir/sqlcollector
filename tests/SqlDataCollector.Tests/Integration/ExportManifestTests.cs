using System.Text.Json;
using Microsoft.Data.SqlClient;
using SqlDataCollector.Export;
using SqlDataCollector.Models;

namespace SqlDataCollector.Tests.Integration;

/// <summary>
/// All-tables export: the progress of a table is saved right after its upload, the manifest is uploaded at the end. Whatever ends the
/// run in between, every file whose rows count as exported must be listed in a manifest.
/// </summary>
[Collection(IntegrationCollection.Name)]
[Trait("Category", "Integration")]
public sealed class ExportManifestTests(CollectorFixture fx)
{
    private const string Dwh = "DWH", Meta = "DataCollectorMeta";

    private async Task<ExportJobDef> SetupAsync(string schema, bool manifest = true)
    {
        foreach (var table in new[] { "A_First", "B_Second" })
            await fx.RunExtractAsync(await fx.SaveAsync(fx.NewExtractJob(table, j => { j.TargetSchema = schema; j.SourceTable = "Customers"; })));
        var export = new ExportJobDef
        {
            Name = $"{schema}_{Guid.NewGuid().ToString("N")[..6]}", ExportMode = ExportMode.AllTables,
            SourceServerId = fx.TargetServerId, SourceDatabase = Dwh, SourceSchema = schema, Bucket = CollectorFixture.Bucket,
            ObjectNameTemplate = "manifest-tests/{Name}/{Schema}.{Table}/{Table}_{Time}_{Part}.csv",
            CronExpression = "0 1 * * *", TimeZoneId = "UTC", UploadWhenEmpty = false, WriteManifest = manifest, CommandTimeoutSec = 120
        };
        await fx.Repo.SaveExportJobAsync(export, "tests");
        return export;
    }

    /// <summary>Runs the export while B_Second is locked and stops it once A_First counts as exported.</summary>
    private async Task RunInterruptedAsync(ExportJobDef export)
    {
        await using var blocker = fx.Db(Dwh);
        await blocker.OpenAsync();
        await using var tx = (SqlTransaction)await blocker.BeginTransactionAsync();
        await using (var cmd = new SqlCommand($"SELECT COUNT(*) FROM [{export.SourceSchema}].[B_Second] WITH (TABLOCKX, HOLDLOCK);", blocker, tx))
            await cmd.ExecuteScalarAsync();

        using var cts = new CancellationTokenSource();
        var run = fx.Get<ExportRunner>().RunAsync(export.ExportJobId, export.Name, "tests", cts.Token);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (await fx.ScalarAsync<int>(Meta, "SELECT COUNT(*) FROM etl.ExportTableState WHERE ExportJobId = @id AND TableName = 'A_First'", new { id = export.ExportJobId }) == 0)
        {
            Assert.False(run.IsCompleted, "The export ended although B_Second is locked.");
            Assert.True(DateTime.UtcNow < deadline, "A_First was not exported in time.");
            await Task.Delay(100);
        }
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<Exception>(() => run);
    }

    private Task<int> PendingAsync(ExportJobDef export) => fx.ScalarAsync<int>(Meta,
        "SELECT COUNT(*) FROM etl.ExportRun WHERE ExportJobId = @id AND PendingManifest IS NOT NULL", new { id = export.ExportJobId });

    /// <summary>Files listed as uploaded in all manifests of the job, with the manifest's "interrupted" mark.</summary>
    private async Task<List<(string File, bool Interrupted)>> ListedFilesAsync(ExportJobDef export)
    {
        var files = new List<(string, bool)>();
        foreach (var o in await fx.ListObjectsAsync($"manifest-tests/{export.Name}/_manifests/"))
        {
            using var doc = JsonDocument.Parse(await fx.DownloadTextAsync(o.Name));
            var content = doc.RootElement.GetProperty("content");
            var interrupted = content.TryGetProperty("interrupted", out var i) && i.GetBoolean();
            foreach (var t in content.GetProperty("tables").EnumerateArray().Where(t => t.TryGetProperty("files", out _)))
                files.AddRange(t.GetProperty("files").EnumerateArray().Select(f => (f.GetProperty("objectName").GetString()!, interrupted)));
        }
        return files;
    }

    private async Task<List<string>> UploadedFilesAsync(ExportJobDef export) =>
        (await fx.ListObjectsAsync($"manifest-tests/{export.Name}/{export.SourceSchema}.")).Select(o => o.Name).Order().ToList();

    [Fact]
    public async Task InterruptedRun_ManifestIsUploadedByTheNextRun_AndTheTableIsNotSentAgain()
    {
        var export = await SetupAsync("mfa");
        await RunInterruptedAsync(export);

        // the file is there and will not be sent again, but no manifest lists it yet: it waits in the metadata
        Assert.Single(await UploadedFilesAsync(export));
        Assert.Empty(await fx.ListObjectsAsync($"manifest-tests/{export.Name}/_manifests/"));
        Assert.Equal(1, await PendingAsync(export));

        // purging old run logs must not lose it
        await fx.ExecAsync(Meta, "UPDATE etl.ExportRun SET StartedAtUtc = DATEADD(day, -400, SYSUTCDATETIME()) WHERE ExportJobId = @id", new { id = export.ExportJobId });
        await fx.Repo.PurgeRunLogsAsync(365, 365, 365, 1000, CancellationToken.None);
        Assert.Equal(1, await PendingAsync(export));

        await Task.Delay(1100); // object names contain seconds
        await fx.RunExportAsync(export);

        var uploaded = await UploadedFilesAsync(export);
        Assert.Equal(2, uploaded.Count);                                                  // one file per table: A_First was not sent twice
        var listed = await ListedFilesAsync(export);
        Assert.Equal(uploaded, listed.Select(f => f.File).Order().ToList());              // every file is in exactly one manifest
        Assert.True(Assert.Single(listed, f => f.File.Contains("A_First")).Interrupted);
        Assert.False(Assert.Single(listed, f => f.File.Contains("B_Second")).Interrupted);
        Assert.Equal(0, await PendingAsync(export));
    }

    [Fact]
    public async Task CompleteRun_LeavesNothingPending_AndWithoutManifestNothingIsKept()
    {
        var export = await SetupAsync("mfb");
        await fx.RunExportAsync(export);
        Assert.Equal(await UploadedFilesAsync(export), (await ListedFilesAsync(export)).Select(f => f.File).Order().ToList());
        Assert.All(await ListedFilesAsync(export), f => Assert.False(f.Interrupted));
        Assert.Equal(0, await PendingAsync(export));

        var plain = await SetupAsync("mfc", manifest: false);
        await RunInterruptedAsync(plain);
        Assert.Equal(0, await PendingAsync(plain));
        Assert.Empty(await fx.ListObjectsAsync($"manifest-tests/{plain.Name}/_manifests/"));
    }
}
