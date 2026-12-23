namespace SqlDataCollector.Models;

public enum SourceType : byte { Table = 1, Query = 2 }

public enum LoadMode : byte { Append = 1, Replace = 2, Incremental = 3, Merge = 4 }

public enum ExportMode : byte { Full = 1, Incremental = 2, Query = 3, AllTables = 4 }

public enum ExportFileFormat : byte { Csv = 1, Parquet = 2 }

public enum QuoteMode : byte { Minimal = 0, AllText = 1, All = 2 }

public enum SchemaPolicy : byte { Strict = 1, Evolve = 2 }

/// <summary>Physical layout of a target table the collector creates: B-tree indexes (Rowstore) or a clustered columnstore index.</summary>
public enum TargetStorage : byte { Rowstore = 1, Columnstore = 2 }

/// <summary>How a job is started: on its cron schedule, or after its upstream jobs (etl.JobDependency) have all succeeded.</summary>
public enum JobTriggerMode : byte { Schedule = 1, AfterJobs = 2 }

public sealed class SqlServerDef
{
    public int SqlServerId { get; set; }
    public string Name { get; set; } = "";
    public string ServerAddress { get; set; } = "";
    public bool IsSource { get; set; } = true;
    public bool IsTarget { get; set; }
    public string EncryptMode { get; set; } = "Mandatory";
    public bool TrustServerCertificate { get; set; }
    public bool ReadOnlyIntent { get; set; }
    public bool MultiSubnetFailover { get; set; }
    public int ConnectTimeoutSec { get; set; } = 30;
    public string? Description { get; set; }
    public bool IsActive { get; set; } = true;
    public string? ModifiedBy { get; set; }
    public DateTime ModifiedAtUtc { get; set; }
}

public sealed class ExtractJobDef
{
    public int ExtractJobId { get; set; }
    public string Name { get; set; } = "";
    public int SourceServerId { get; set; }
    public string SourceServerName { get; set; } = "";
    public string SourceDatabase { get; set; } = "";
    public SourceType SourceType { get; set; } = SourceType.Table;
    public string? SourceSchema { get; set; }  // nullable in DB: no default (Dapper skips setters for NULL)
    public string? SourceTable { get; set; }
    public string? ColumnList { get; set; }
    public string? FilterClause { get; set; }
    public string? SourceQuery { get; set; }
    public bool UseNoLock { get; set; }
    public bool ReadSnapshot { get; set; }   // read inside a SNAPSHOT transaction (consistent point in time)
    public LoadMode LoadMode { get; set; } = LoadMode.Append;
    public string? WatermarkColumn { get; set; }
    public SchemaPolicy SchemaPolicy { get; set; } = SchemaPolicy.Strict;
    public bool PartitionDaily { get; set; }
    public TargetStorage TargetStorage { get; set; } = TargetStorage.Rowstore;   // applies when the table is created
    public int TargetServerId { get; set; }
    public string TargetServerName { get; set; } = "";
    public string TargetDatabase { get; set; } = "";
    public string TargetSchema { get; set; } = "stage";
    public string TargetTable { get; set; } = "";
    public string CronExpression { get; set; } = "0 2 * * *";
    public string TimeZoneId { get; set; } = "Europe/Istanbul";
    public int? RetentionDays { get; set; }
    public int CommandTimeoutSec { get; set; } = 3600;
    public int BatchSize { get; set; } = 10000;
    public bool ReplaceRebuild { get; set; }   // Replace: rebuild the table and swap it in
    public string? KeyColumns { get; set; }    // Merge: key column names (comma separated); nullable in DB: no default
    public bool MergeDeleteMissing { get; set; }   // Merge: delete rows missing from a full read
    public bool UseChangeTracking { get; set; }    // Merge: read only the changes SQL Server Change Tracking recorded (keys = primary key)
    public int ReadParallelism { get; set; } = 1;  // table sources: number of parallel source readers (NOT NULL column)
    public string? SplitColumn { get; set; }       // parallel reads: column whose value range is split; nullable in DB: no default
    public int WriteParallelism { get; set; } = 1; // number of parallel bulk copies into the target (NOT NULL column; not for Merge)
    public int? FreshnessHours { get; set; }   // alert when no successful load for this many hours (nullable: no default)
    public JobTriggerMode TriggerMode { get; set; } = JobTriggerMode.Schedule;
    public string? NotifyEmails { get; set; }  // job owners' alert recipients (; separated); nullable in DB: no default
    public bool IsActive { get; set; } = true;
    public string? CreatedBy { get; set; }
    public string? ModifiedBy { get; set; }
    public DateTime ModifiedAtUtc { get; set; }
}

public sealed class ExtractState
{
    public string? WatermarkType { get; set; }
    public string? WatermarkValue { get; set; }
}

public sealed class ExportJobDef
{
    public int ExportJobId { get; set; }
    public string Name { get; set; } = "";
    public ExportMode ExportMode { get; set; } = ExportMode.Incremental;
    public int SourceServerId { get; set; }
    public string SourceServerName { get; set; } = "";
    public string SourceDatabase { get; set; } = "";
    public string? SourceSchema { get; set; }  // nullable in DB: no default (Dapper skips setters for NULL)
    public string? SourceTable { get; set; }
    public string? SourceQuery { get; set; }
    public string? ColumnList { get; set; }
    public bool IncludeTechnicalColumns { get; set; }
    public string CronExpression { get; set; } = "0 3 * * *";
    public string TimeZoneId { get; set; } = "Europe/Istanbul";
    public string Bucket { get; set; } = "";
    public string ObjectNameTemplate { get; set; } = "exports/{Name}/dt={Date}/{Name}_{DateCompact}_{Time}_{Part}.csv";
    public string Delimiter { get; set; } = ",";
    public QuoteMode QuoteMode { get; set; }
    public string NullValue { get; set; } = "";
    public string LineEnding { get; set; } = "LF";
    public bool Utf8Bom { get; set; }
    public bool Gzip { get; set; }  // gzip the files uploaded to GCS (default: plain CSV); the local archive is always gzip
    public int? DestinationId { get; set; }   // etl.Destination; NULL = legacy GCS bucket in Bucket (nullable: no default)
    public string? DestinationName { get; set; }
    public string? DestinationProvider { get; set; }
    public ExportFileFormat FileFormat { get; set; } = ExportFileFormat.Csv;
    public string ParquetCompression { get; set; } = "Snappy";   // Snappy, Zstd, Gzip, None
    public int? MaxRowsPerFile { get; set; }
    public bool UploadWhenEmpty { get; set; } = true;
    public bool WriteManifest { get; set; } = true;
    public JobTriggerMode TriggerMode { get; set; } = JobTriggerMode.Schedule;
    public int CommandTimeoutSec { get; set; } = 3600;
    public string? NotifyEmails { get; set; }  // job owners' alert recipients (; separated); nullable in DB: no default
    public bool IsActive { get; set; } = true;
    public string? CreatedBy { get; set; }
    public string? ModifiedBy { get; set; }
    public DateTime ModifiedAtUtc { get; set; }
}

public sealed class RoleAssignmentDef
{
    public int RoleAssignmentId { get; set; }
    public string PrincipalName { get; set; } = "";
    public string PrincipalType { get; set; } = "G";
    public string Role { get; set; } = AppRoles.Viewer;
    public string? ModifiedBy { get; set; }
    public DateTime ModifiedAtUtc { get; set; }
}

public sealed class ServerPermissionDef
{
    public int ServerPermissionId { get; set; }
    public string PrincipalName { get; set; } = "";
    public int SqlServerId { get; set; }
    public string ServerName { get; set; } = "";
    public string? DatabaseName { get; set; }
    public bool CanSource { get; set; } = true;
    public bool CanTarget { get; set; }
    public string? ModifiedBy { get; set; }
    public DateTime ModifiedAtUtc { get; set; }
}

public sealed class RunRow
{
    public long RunId { get; set; }
    public string Kind { get; set; } = "";
    public int JobId { get; set; }
    public string JobName { get; set; } = "";
    public string Status { get; set; } = "";
    public string? TriggeredBy { get; set; }
    public DateTime StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public long? Rows { get; set; }
    public string? Detail { get; set; }
    public string? ErrorMessage { get; set; }
    public string? QualityStatus { get; set; }
}

/// <summary>One run of a job for charts (timeline, trends): times, rows and outcome only.</summary>
public sealed class RunPoint
{
    public string Kind { get; set; } = "";
    public int JobId { get; set; }
    public string Status { get; set; } = "";
    public DateTime StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public long? Rows { get; set; }
    public string? QualityStatus { get; set; }   // nullable in DB: no default
    public double? DurationSec => FinishedAtUtc is { } f ? (f - StartedAtUtc).TotalSeconds : null;
}

public sealed class JobStatusRow
{
    public string JobKind { get; set; } = "";
    public int JobId { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; }
    public string CronExpression { get; set; } = "";
    public string? LastStatus { get; set; }
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? FinishedAtUtc { get; set; }
    public int? DurationSec { get; set; }
    public long? Rows { get; set; }
    public string? ErrorMessage { get; set; }
}

public sealed class AuditRow
{
    public long AuditLogId { get; set; }
    public DateTime AtUtc { get; set; }
    public string UserName { get; set; } = "";
    public string Action { get; set; } = "";
    public string Entity { get; set; } = "";
    public string? EntityId { get; set; }
    public string? Details { get; set; }
}

public sealed record RunningLoad(long LoadRunId, int ExtractJobId, int TargetServerId, string TargetDatabase, string TargetSchema, string TargetTable);

public sealed record RunningExport(long ExportRunId, int ExportJobId);

/// <summary>Run manifest that still has to be uploaded (all-tables export that was interrupted or could not upload it).</summary>
public sealed record PendingManifest(long ExportRunId, string Name, string Json);

public sealed record CollectedTable(string SchemaName, string TableName)
{
    public string Key => $"{SchemaName}.{TableName}";
}

public sealed record ExportTableState(string SchemaName, string TableName, long LastExportedLoadId, DateTime UpdatedAtUtc);

public static class AppRoles
{
    public const string Admin = "Admin";
    public const string Editor = "Editor";
    public const string Viewer = "Viewer";
    public static readonly string[] All = [Admin, Editor, Viewer];
}

/// <summary>"JobKind/JobId runs after UpstreamKind/UpstreamId has succeeded" (all upstreams of a job must succeed).</summary>
public sealed class JobDependencyRow
{
    public string JobKind { get; set; } = "";
    public int JobId { get; set; }
    public string UpstreamKind { get; set; } = "";
    public int UpstreamId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public string? UpstreamName { get; set; }
}

/// <summary>A job reference: Kind is "Extract" or "Export".</summary>
public readonly record struct JobRef(string Kind, int Id)
{
    public const string Extract = "Extract";
    public const string Export = "Export";
    public override string ToString() => $"{Kind} #{Id}";
}

/// <summary>A dependency row with the upstream's latest success and the dependent's last dependency trigger (UTC, database clock).</summary>
public sealed class DependencyStateRow
{
    public string JobKind { get; set; } = "";
    public int JobId { get; set; }
    public string UpstreamKind { get; set; } = "";
    public int UpstreamId { get; set; }
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? UpstreamLastSuccessUtc { get; set; }
    public DateTime? LastTriggeredAtUtc { get; set; }

    public JobRef Job => new(JobKind, JobId);
    public JobRef Upstream => new(UpstreamKind, UpstreamId);
}

public static class ExtractJobRules
{
    /// <summary>Reads only rows above the stored watermark: Incremental always, Merge when a watermark column is set (and no Change Tracking).</summary>
    public static bool UsesWatermark(this ExtractJobDef j) =>
        j.LoadMode == LoadMode.Incremental
        || (j.LoadMode == LoadMode.Merge && !j.UseChangeTracking && !string.IsNullOrWhiteSpace(j.WatermarkColumn));

    /// <summary>Merge of a table that reads only the changes recorded by SQL Server Change Tracking since the stored version.</summary>
    public static bool UsesChangeTracking(this ExtractJobDef j) =>
        j.LoadMode == LoadMode.Merge && j.UseChangeTracking && j.SourceType == SourceType.Table;

    /// <summary>The job keeps a position between runs in etl.ExtractState (a watermark or a change tracking version).</summary>
    public static bool UsesStoredState(this ExtractJobDef j) => j.UsesWatermark() || j.UsesChangeTracking();

    /// <summary>A table source read by several readers at once (each a slice of the split column's value range).</summary>
    public static bool UsesParallelRead(this ExtractJobDef j) => j.SourceType == SourceType.Table && j.ReadParallelism > 1;

    /// <summary>Upper limit of parallel source readers per job.</summary>
    public const int MaxReadParallelism = 16;

    /// <summary>Rows go to the target over several connections at once (not for a Merge: its staging table belongs to one session).</summary>
    public static bool UsesParallelWrite(this ExtractJobDef j) => j.LoadMode != LoadMode.Merge && j.WriteParallelism > 1;

    /// <summary>Upper limit of parallel target writers per job.</summary>
    public const int MaxWriteParallelism = 8;

    /// <summary>The table holds only the current state (Replace, Merge): retention by age does not apply.</summary>
    public static bool KeepsCurrentStateOnly(this LoadMode mode) => mode is LoadMode.Replace or LoadMode.Merge;

    /// <summary>Key column names of a Merge job, in order.</summary>
    public static IReadOnlyList<string> KeyColumnList(this ExtractJobDef j) =>
        (j.KeyColumns ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(k => k.Trim('[', ']')).Where(k => k.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>Rows a merge inserted, updated (changed values only) and deleted.</summary>
public sealed record MergeCounts(long Inserted, long Updated, long Deleted);

public static class QualityCheckTypes
{
    public const string MinRows = "MinRows", RowChange = "RowChange", SourceCount = "SourceCount",
        NullRate = "NullRate", Duplicates = "Duplicates", CustomSql = "CustomSql";
    public static readonly string[] All = [MinRows, RowChange, SourceCount, NullRate, Duplicates, CustomSql];
}

/// <summary>etl.QualityCheck: a data quality check of an extract job, run after every successful load.</summary>
public sealed class QualityCheckDef
{
    public int QualityCheckId { get; set; }
    public int ExtractJobId { get; set; }
    public string CheckType { get; set; } = QualityCheckTypes.MinRows;
    public string? ColumnName { get; set; }   // nullable in DB: no default
    public decimal? Threshold { get; set; }
    public string? Operator { get; set; }
    public string? SqlText { get; set; }
    public string Scope { get; set; } = "Load";
    public string Severity { get; set; } = "Error";
    public bool IsActive { get; set; } = true;
    public string? ModifiedBy { get; set; }
    public DateTime ModifiedAtUtc { get; set; }
}

/// <summary>etl.QualityResult: outcome of one check for one load.</summary>
public sealed class QualityResultRow
{
    public long QualityResultId { get; set; }
    public int QualityCheckId { get; set; }
    public int ExtractJobId { get; set; }
    public long LoadRunId { get; set; }
    public DateTime CheckedAtUtc { get; set; }
    public string Status { get; set; } = "";
    public decimal? Measured { get; set; }
    public string? Expected { get; set; }
    public string? Message { get; set; }
    // joined for display
    public string? JobName { get; set; }
    public string? CheckType { get; set; }
    public string? ColumnName { get; set; }
    public string? Severity { get; set; }
}

public static class StorageProviders
{
    public const string Gcs = "Gcs", S3 = "S3", AzureBlob = "AzureBlob";
    public static readonly string[] All = [Gcs, S3, AzureBlob];
    public static string Describe(string p) => p switch { Gcs => "Google Cloud Storage", S3 => "Amazon S3 / S3-compatible", AzureBlob => "Azure Blob Storage", _ => p };
}

public static class StorageAuthMethods
{
    public const string Default = "Default", Key = "Key", ConnectionString = "ConnectionString", Sas = "Sas";
}

/// <summary>etl.Destination: an object storage target of exports. The secret is encrypted and only loaded where it is used.</summary>
public sealed class DestinationDef
{
    public int DestinationId { get; set; }
    public string Name { get; set; } = "";
    public string Provider { get; set; } = StorageProviders.Gcs;
    public string Bucket { get; set; } = "";
    public string? Region { get; set; }
    public string? Endpoint { get; set; }
    public string AuthMethod { get; set; } = StorageAuthMethods.Default;
    public string? AccessKeyId { get; set; }
    /// <summary>Encrypted secret (only filled by GetDestinationAsync(includeSecret: true)).</summary>
    public string? Secret { get; set; }
    public bool HasSecret { get; set; }
    public bool ForcePathStyle { get; set; }
    public bool IsActive { get; set; } = true;
    public string? ModifiedBy { get; set; }
    public DateTime ModifiedAtUtc { get; set; }

    /// <summary>Short text for lists: "S3 · my-bucket".</summary>
    public string Summary => $"{(Provider == StorageProviders.AzureBlob ? "Azure" : Provider)} · {Bucket}";
}
