# Roadmap

Plans for coming versions. Nothing on this page exists in the product yet, and no dates are promised.

## Next: lakehouse module

**Goal.** Keep the full history outside SQL Server, query it, and build report-ready tables from it, without loading the server
that collects and exports. SqlHarbor collects and masks the data once; files, the lakehouse and machine learning are different
ways to deliver it.

The lakehouse is optional. Compression is not the reason for it: in a small test on synthetic data, columnstore and Parquet files
were about the same size. The reasons are history that does not use SQL Server licences and disks, queries that do not load the
DWH, and tables other engines can read. A history of a few TB may be served well enough by columnstore tables alone.

### Planned design

A separately installed package, **SqlHarbor Lakehouse**: one Linux machine running containers (Docker or Podman), with two parts – our service (API,
DuckDB, job records) and SeaweedFS (Parquet files and Iceberg catalog).

```
[SqlHarbor – Windows]                          [SqlHarbor Lakehouse – Linux, containers]
 collect → target SQL Server
 mask → Parquet (Zstd) ── S3 upload ────────►   storage: SeaweedFS, landing area + Iceberg tables
 "load complete" call ─── HTTPS ────────────►   lakehouse service (.NET + DuckDB): checks rows, adds them to the table
 start job, ask status ── HTTPS ────────────►   transform and maintenance jobs
 SQL editor, catalog ──── HTTPS ────────────►   interactive queries with a row limit and a timeout
                                                SQLite file: loads, files and jobs

[Other systems: Trino, Spark, ...] ──────────►   Iceberg catalog and files, read only
```

- **All calls go from SqlHarbor to the lakehouse.** It never connects to SQL Server, so no Kerberos sign-in from Linux is needed.
  Long jobs return a number at once and SqlHarbor asks for the status, as planned for the ML container.
- **SqlHarbor does not open the tables itself.** DuckDB runs in the process that opens the tables; opened from SqlHarbor, queries
  would load its server. Files go over S3, everything else over the API.
- **Other systems read the tables directly** through the Iceberg catalog, each with its own read-only key. SqlHarbor's
  permissions do not apply on that path, so access is granted per system. Masking rules apply before the data arrives.
- **Users sign in to SqlHarbor only.** It checks permissions before every call and passes the user name for the audit log.
- **If the lakehouse is down,** collection continues; only the exports to it fail and are repeated.
- **Storage is replaceable.** The service uses standard S3 and the Iceberg REST catalog interface, so an organization's own S3
  storage and another catalog (e.g. Lakekeeper) can take the place of SeaweedFS.

### Installing it

One archive for the whole package, one command (`sudo ./install.sh`), no internet access needed:

1. Checks CPU, memory, disk and whether Docker or Podman is present.
2. Asks for the data folder, the host name and the certificate (default: it creates one).
3. Loads the images from the archive, generates all passwords and keys, and starts the services at boot.
4. Shows the address, the certificate fingerprint and the pairing code.

- **Update:** the same command with the new archive: backup, replace, health check, and back to the old version if that fails.
- **Backup:** one command saves tables, catalog and job records at the same point in time.
- **No difference for SqlHarbor:** it only knows the addresses of the API and the storage. How the machine is set up can change later.
- **Windows servers:** a Linux virtual machine on Hyper-V or VMware. A ready-made machine image is possible later; its operating
  system updates would then be our task.

| Way to run it | Fits | Planned |
|---|---|---|
| Docker | Ubuntu, Debian | First version |
| Podman, same images | Red Hat, Rocky, Alma, Oracle Linux; no central service, can run without root | First version |
| Directly on Linux (systemd services, rpm/deb package) | Organizations that do not allow containers | Only when needed: every distribution must be tested and we would write the way back to the old version ourselves |

- **Podman differs in the setup only:** services start through systemd, the data folder needs the right SELinux label, and without root
  low ports such as 443 need an extra setting. `install.sh` takes care of all three.
- **The ML module always runs as a container:** AutoGluon depends on many Python packages in fixed versions.
- **Kubernetes** is not part of the package; the images could run there, but nothing is planned for it.

### Connecting it to SqlHarbor

1. The setup shows a pairing code that is valid for a short time.
2. An Admin enters address and code under *Settings → Lakehouse* and compares the fingerprint.
3. The code is exchanged for a permanent service key, stored encrypted like the other secrets.
4. A destination named *Lakehouse* is created and the Lakehouse menu appears. Version and health are checked from then on.

### From file to table

1. SqlHarbor uploads masked Parquet files to the landing area.
2. It reports the load as complete, with run number, files, row counts and checksums.
3. The lakehouse checks the files, and DuckDB inserts the rows into the Iceberg table, partitioned by date.
4. The landing files are deleted.

- **Versions:** every load creates a new table version (Iceberg snapshot). Queries never see half a load, and earlier versions can
  be read until they expire.
- **Rows are written twice** on this path, once to the landing area and once to the table: the DuckDB documentation describes no way
  to add existing Parquet files to an Iceberg table. For large loads there is a second path (next section).
- **No double loads:** the run number is a column of the table and is checked before inserting. The job record and
  the Iceberg version cannot be written in one transaction.
- **Raw is not current:** incremental exports bring several versions of the same row. A transform job builds the current state by
  key. It reduces the source to the newest row per key first (`QUALIFY row_number() … = 1`): in DuckDB 2.0.1 a `MERGE` whose
  source has several rows for one key gives a result that is not predictable. How deleted rows are passed on is still to be
  designed.
- **Load time always goes along:** exports leave out the technical columns by default; the lakehouse destination always sends
  `_LoadId` and `_LoadedAt`. The prediction module needs them to know when a row arrived.

### Large loads: straight into the table

An Iceberg table is a set of Parquet files plus metadata that lists them. Finished files can therefore become part of a table by
adding metadata only, without writing the rows again.

| | Through the landing area (default) | Straight into the table |
|---|---|---|
| Steps | Upload, then DuckDB inserts the rows | Upload into the data folder of the table, check, then add metadata |
| Rows written | Twice | Once |
| Meant for | Daily loads: rows can be checked, sorted and adjusted on the way | Transfer of existing history and very large tables |
| Extra tool | None | A small Python part with PyIceberg ([`add_files`](https://py.iceberg.apache.org/api/)); no .NET library is on Iceberg's own list |

- **Half a load stays invisible here too:** files count only once the metadata is added. Files that were uploaded but never added must be
  cleaned up by our service.
- **SqlHarbor must write files that fit the table:** the same columns (run number included) and types, and one day per file, because the partition is read from the
  statistics of the file. If the columns of the table have changed, the load goes through the landing area.
- **Checks come first:** row count, types and checksum are verified before the metadata is added. Iceberg's
  [Spark documentation](https://iceberg.apache.org/docs/latest/spark-procedures/) warns that the same function there does not check the schema.
- **The files then belong to the table:** maintenance may replace or delete them.
- **S3 stays the way in.** The storage is the lakehouse's own disk; a network share would send the same data over the same network, without
  repeating failed parts. SeaweedFS keeps files in its own format, so files copied to its disk by hand are not seen. Its
  [table buckets](https://github.com/seaweedfs/seaweedfs/wiki/S3-Table-Bucket) accept Parquet files below the `data/` folder of a table, followed by the
  catalog update.
- **Decided by the trial:** both paths are measured. If the second write turns out to be short, the extra tool is left out.

### Sending data: small files, sent as they are written

Today an export writes the whole table to the Worker's disk, checks it and then uploads it. That stays the default. It does not
suit very large tables: a 1 TB table needs its full Parquet size on that disk, and a failure starts the table again.

**Planned:** the export writes files of 256–512 MB, uploads each one as soon as it is complete and deletes the local copy once the
upload is confirmed. Disk use is then a few GB per running job, whatever the size of the table.

| Destination | Behaviour |
|---|---|
| Lakehouse | Always; the rows become visible only when all files have arrived and the load is confirmed |
| GCS, S3, Azure | Optional per export job, off by default; files appear one by one, so readers must wait for the run manifest |

- **Where the data flows:** SQL Server → Worker → destination. Hangfire only starts the job. A Worker on the target SQL Server
  host (`sdc_export`) sends only compressed files over the network.
- **Parallel slices:** large tables are read in slices by day or load number, each on its own connection. A finished slice is
  recorded, so a restarted run continues with the next one.
- **Data protection guard:** it decides on the first rows, before the first file is sent.
- **Local archive:** not kept in this mode, because it would need the disk space the mode avoids.

| Problem | Behaviour |
|---|---|
| Short network interruption | The storage client repeats the part (exists for S3 today) |
| A file cannot be sent | It is still on the local disk and is sent again with growing pauses; SQL Server is not read again |
| Worker stops | Finished slices are skipped in the next run |
| Destination down for long | Reading stops when the local buffer is full; the run fails and is repeated later |
| Load incomplete | Never visible in the lakehouse, on both paths; its files are removed after a waiting period |
| Damaged file | Size (exists today), checksum and row count are compared |

### How other tools read the data

| Tool | Path |
|---|---|
| Trino, Spark and other data engines | Directly: Iceberg catalog and files, read only |
| BI tools (Power BI, Tableau, Excel), everyday reports | From SQL Server: the lakehouse builds a small report table, SqlHarbor loads it into the target database |
| BI tools, detailed questions on the full history | Through a SQL engine such as Trino, added when it is needed |

- **BI tools need a SQL engine in between.** No Power BI connector for a self-hosted Iceberg catalog was found.
- **Report tables in SQL Server** keep existing connections, permissions and reports working. They come back as Parquet and are
  loaded by SqlHarbor, the same way as the predictions of the ML module.
- **Trino with Power BI must be tried first:** open source Trino has no ODBC driver of its own, and reports about live queries
  (DirectQuery) through the available connectors contradict each other.

### Which table lives where

| Kind of table | Target SQL Server | Lakehouse |
|---|---|---|
| Large transaction tables | Temporary: last 7–30 days | Full history |
| Small master tables | Permanent, current state | Copy with change history |
| Tables that applications read directly | Permanent | Optional |

Chosen per table; the catalog shows where the full history is.

### Who decides, and where the SQL is written

Most tables need no decision and no SQL. SqlHarbor builds the first two layers by itself; people only write SQL for the tables that
reports or models really use.

| Layer | Content | Created by | SQL |
|---|---|---|---|
| Raw | Every load, as it arrived | Automatic, for each table with a *Lakehouse* export | None |
| Current | Newest row per key | Automatic; the key comes from the extract job if it has one, otherwise an Editor enters it | Generated |
| Summary and report | Daily totals, joined tables, metrics | An Editor who knows the subject, when a report or a model needs it | Template or own SQL |
| Feature | One row per customer (or product, order) and date | The Editor who owns the ML project | Template, can be edited |

**Where:** a new page *Lakehouse → Transforms* in SqlHarbor. A transform is a name, one `SELECT`, the target table and the way it
is refreshed. SqlHarbor stores it with its versions in `etl.*`; DuckDB runs it on the lakehouse machine.

1. **Start** from a template (current state, daily summary, features) or an empty SQL editor. The chat may fill in a template; it does not
   write SQL for transforms.
2. **Preview** on a few days of data: rows, columns, run time and, for a changed transform, the difference to the current result.
3. **Refresh:** everything, only new days, or by key. The order of the transforms is read from the tables their SQL uses, and they run
   after the loads they depend on.
4. **Release:** drafts write to a separate schema that only their author's team sees. A table that others use is released by its owner.
5. **Checks after every run:** the key is unique, required columns are filled, the row count is plausible. If a check fails, the
   previous version of the table stays in use.

- **Every shared table has an owner,** a person or a group, shown in the catalog with a description. Without an owner it cannot be released.
- **The existing roles apply:** Viewers read, Editors write transforms for the databases they have rights to, Admins set
  limits and see everything. A transform can only read tables its author may read, and its result is not open to more people than its sources
  unless an Admin allows it.
- **SqlHarbor suggests, people decide:** tables that are often queried slowly get a suggestion for a daily summary; summaries nobody has
  read for months get a suggestion to stop them.
- **One definition per metric:** "revenue" is defined once (business definitions, step A below) and used by transforms, reports and the chat.
- **Version control:** transforms are part of the job export and import, so they can be kept in Git and moved from test to production.

### Templates by data shape, not by industry

SqlHarbor cannot know whether a database belongs to a web shop, an accounting department or a factory, and it does not need to. Tables of
very different industries have the same few shapes, so templates belong to a shape.

| Shape | Web shop | Accounting | Sensors (IoT) | Template |
|---|---|---|---|---|
| Event: rows are added | Order, click | Journal line | Alarm | Count and sum per day, days since the last event |
| State: rows change | Customer, product | Chart of accounts | Device | Current state, history of changes |
| Balance: a picture per day | Stock | Account balance | Tank level | Value at the end of the day, change |
| Measurement: frequent, at intervals | Site traffic | Exchange rate | Temperature, vibration | Average, smallest and largest value per hour, gaps |
| Process: moves through steps | Order, shipped, delivered | Invoice, payment | Fault, repair | Time between steps, open items |

- **Suggested from what is already known:** keys, date columns, relationships between tables, whether rows are added or changed, and the time between
  rows. The user confirms: "This looks like an event table. Correct?"
- **How a number may be summed up** is marked once per column, because a wrong sum gives a wrong result without an error:

| Kind of number | Example | Rule |
|---|---|---|
| Amount | Sales, quantity | Sum |
| Level | Stock, balance | Last value; never summed over days |
| Reading | Temperature, exchange rate, price | Average, smallest, largest |
| Counter | Electricity meter | Difference between two readings; a reset to zero is handled separately |
| Signed amount | Debit and credit | Sum with the sign taken from its column |

- **Units and currencies:** a sum over different currencies or units is refused until a conversion or a grouping is chosen.
- **SqlHarbor suggests, someone who knows the data confirms,** and only for tables that are used. A column that is not confirmed is left out of generated
  summaries and features. A language model can improve the suggestion from column names; it needs no rows for that.
- **Industry knowledge stays with the customer:** margin, tax or machine efficiency are added as own SQL or as business definitions.
- **Ready-made packages** (sales, finance, sensors) are possible later. First, real customer data must show whether the five shapes are enough.
- **Limit for sensors:** devices that send thousands of values per second should not go through SQL Server. This path is for data that is
  already there and may be 5–15 minutes old.

### Metadata: two places, one key

| Information | Kept in |
|---|---|
| Connection, export-to-table mapping (keys, append or replace), transform SQL, shape of a table and kind of its numbers, schedules, permissions, business definitions | SqlHarbor (`etl.*`) |
| Tables, columns, versions and their files | Iceberg catalog |
| Loads, files received, state of transform and maintenance jobs | SQLite file of the lakehouse service; a summary goes to SqlHarbor |

The export run number links them: run → load → table version → files. Lineage uses the same chain. A nightly check compares the
row counts of both sides and raises an alert on a difference.

### Required first

- **Retention that waits for the export.** Retention on the target SQL Server deletes by age only and does not check whether rows
  were exported. Before the target becomes a temporary stop, it must keep rows until their load is confirmed, with an alert when
  they pile up. This also protects today's file exports.
- **Masking per destination.** A rule applies to all exports today. Files that leave the organization, the lakehouse (hashed keys
  that still join) and machine learning (age group instead of birth date) need different rules. A destination without its own rule
  gets the strictest one.

### Growing to 50 TB

Sizes are Parquet on the lakehouse. The limits are estimates, to be checked in the trial.

| Size | Setup |
|---|---|
| Up to ~5 TB | Everything on one machine (default). Start with 8–16 cores, 64 GB RAM, NVMe in RAID |
| ~5–50 TB | Storage on at least 3 servers with 2 copies (~130 TB of disk for 50 TB), DuckDB on its own machine with 128–512 GB RAM, 10–25 Gbit network |
| More, or many users at once | Same storage and tables; Trino or Spark is added next to DuckDB |

- **The amount read decides, not the total size.** Date partitions and few columns keep queries small; reports read summary
  tables. Full scans of 50 TB take hours.
- **One DuckDB query runs on one machine.** DuckDB's own [100 TB-scale test](https://duckdb.org/2025/10/09/benchmark-results-14-lts.html)
  finished on a single server with 192 cores and 1.5 TB RAM, with a median of 1.2 hours per query, on DuckDB's native format.
- **Existing history does not pass through the target SQL Server.** A new job type reads the source month by month, writes Parquet
  directly and can be resumed. At the speed measured on a developer machine, 280 TB of raw data (~50 TB Parquet) takes about
  39 days with 4 parallel jobs. History that builds up over time needs no such transfer.
- **The lakehouse becomes the only place of old data.** A backup in another location is required; a second copy does not protect
  against deletion. Expired files are deleted only after a waiting period longer than the backup retention, otherwise a restored
  catalog points to missing files.

### Phases

| Phase | Content |
|---|---|
| Trial | `lake` profile in `docker/compose.yml`: one table from export to Iceberg to a DuckDB query, on SeaweedFS. Measure Parquet size on real tables, load time and query time. Compare inserting with DuckDB and adding files by metadata. Start the same images once with Podman |
| 1 | Package and pairing, *Lakehouse* destination, *Lakehouse* menu with catalog (tables, partitions, versions) and SQL editor |
| 2 | *Transforms* page and jobs (DuckDB SQL) with preview, owner, checks and templates by data shape, on the existing schedules and *After other jobs* dependencies; current state from raw tables; report tables loaded into SQL Server for BI |
| 3 | Maintenance (compacting small files with DuckDB, expiring versions), transfer of existing history, and optional Trino for BI tools on the full history |

### What DuckDB 2.0 brings

Planned version: **2.0.1** (20 November 2026), first patch of the 2.0 LTS line. Community support for 2.0 runs until October 2027,
so one engine upgrade per year is part of the module.

| New in 2.0 | How we use it |
|---|---|
| Asynchronous reading of Parquet from S3 storage | Works without a setting. In DuckDB's [own test](https://duckdb.org/2026/07/31/asynchronous-io.html) one query on a 22 GB file on Amazon S3 went from 8.2 to 2.8 s with 64 vCPUs and 25 Gbit/s; on a local SSD the gain was smaller (1.3 to 0.9 s). Measure on SeaweedFS |
| `iceberg_rewrite_data_files` | [Compaction](https://duckdb.org/docs/2.0/core_extensions/iceberg/iceberg_functions.html) as our own job: joins small files and applies pending deletes. SeaweedFS compaction then stays off, so that it does not run twice |
| `max_execution_time`, `operator_memory_limit` | Time limit per query and memory limit per connection for the SQL editor and the chat. The memory limit covers sorts and hash tables, not everything |
| `extension_directories` | Extensions ship in the image; automatic download is switched off |
| [Agent mode](https://duckdb.org/2026/10/09/agent-mode.html) of the command line | Diagnosis on the lakehouse machine, and a model for what our chat tools return (see *Rules for the chat*) |
| VARIANT columns | JSON columns from the sources keep their structure; useful once such tables are collected. Check first that Trino and Spark can read them |

- **At least 2.0.1, not 2.0.0:** it fixes a way around the file access lock (`enable_external_access=false`), window functions that
  hang at the memory limit, large `GROUP BY` with `arg_max` or `quantile_cont` running out of memory, and
  [wrong results](https://duckdb.org/2026/11/20/announcing-duckdb-201.html).
- **.NET package:** [DuckDB.NET](https://www.nuget.org/packages/DuckDB.NET.Data.Full) 2.0.1 (13 December 2026, MIT) contains DuckDB 2.0.1
  and supports .NET 10. DuckDB lists it as a secondary client, without community support; it came 23 days after the engine, which
  also applies to security fixes. To be checked in the trial: cancelling a running query, and the native libraries for Linux.
- **Still missing in the documentation:** expiring old versions, removing orphan files, adding existing Parquet files to a table, and
  reading only the changes between two versions. The first two are planned with SeaweedFS's
  maintenance; whether it can run them without its own compaction is to be checked.
- **SeaweedFS** is a [documented catalog](https://duckdb.org/docs/2.0/core_extensions/iceberg/catalogs.html) for reading, creating tables
  and inserting. Updates, `MERGE` and compaction are not mentioned there and must be tried.
- **Locking down user queries:** allowed folders, external access off, configuration locked, in this order. DuckDB
  [does not call this a sandbox](https://duckdb.org/docs/2.0/operations_manual/securing_duckdb/overview.html); container limits come on top.
- **Not used for now:** the Quack server protocol (our API checks permissions and writes the audit log), triggers (transform jobs do this),
  and the GPU extension Sirius (no measured gains found; it silently uses the CPU when no driver is found).

### Decided

**Iceberg as table format** (December 2026), because Trino and other data and BI tools should be able to read the tables, and because the engine can
then change without moving data. DuckLake was the alternative: it needs no second write of the files, but its clients for
Spark and Trino are of unknown maturity.

### Open decisions

| Decision | Options | Leaning |
|---|---|---|
| Storage and catalog in the package | **SeaweedFS** (Apache 2.0, S3 and Iceberg catalog in one) or separate parts such as Garage with Lakekeeper | SeaweedFS, if the trial goes well |
| How SeaweedFS runs | Its all-in-one mode, or separate processes in the same package | To be checked: is the all-in-one mode meant for production? |
| Large loads | Insert again with DuckDB, or add the files by metadata with PyIceberg | Metadata for history and very large tables, if the trial shows a clear gain |
| Main platform for tests | Ubuntu with Docker, or the Red Hat family with Podman | The one the first installation uses; the other is tested before each release |
| Rights of other systems | Read-only keys per system for all tables, or per table | Per table, if the catalog supports it; to be checked |
| Data shapes | Are five shapes and five kinds of numbers enough? | To be tested on tables of a real customer before the templates are built |
| Release of shared tables | The owner alone, or a second person as well | Second person as a setting, off by default |
| Deleted rows | Pass on deletes from Change Tracking, or compare keys at intervals | To be designed |

### Known constraints

- **SeaweedFS:** its documentation does not call the Iceberg part production-ready.
  [Table maintenance](https://github.com/seaweedfs/seaweedfs/wiki/Iceberg-Table-Maintenance) is off by default and must not run
  twice on the same table at once. Without identity settings the catalog allows anonymous access, so our setup must configure them.
- **MinIO is not an option for the package:** its [community repository](https://github.com/minio/minio) was archived in April 2026.
- **DuckDB on Iceberg:** updates and deletes write separate delete files (merge-on-read), so regular compaction matters.
- **No internet access:** DuckDB downloads its extensions at run time; the image must contain them, in the version built for
  exactly this DuckDB version.
- **Memory:** heavy queries share one DuckDB process; the limits above and a queue for long jobs are required.

These facts were read from product documentation in December 2026; none of this was tried yet.

## After that: ask your data (AI) and data lineage

**Goal.** A user asks a question in plain language and gets a number, the SQL behind it, where the data came from and how
fresh it is. Depends on phase 2 of the lakehouse module: the AI queries report-ready tables, not raw ones.

**What decides accuracy** is a layer of business definitions, more than the model. In a
[100-question benchmark](https://arxiv.org/abs/2604.25149) schema alone gave 46–51 % correct answers and a short definition
document about 68 %, with no significant difference between models. Lineage does not make answers right; it lets people check them.

### Steps, in this order

| Step | Content | Useful without AI |
|---|---|---|
| A. Business definitions | Metrics, table relationships, glossary, approved example queries; edited in the UI, versioned, moved with job import/export | Yes |
| B. Lineage | Table level from the existing metadata (sources, targets, column lists, dependencies, masking rules, exported files); column level by parsing SQL queries and transforms; emitted as [OpenLineage](https://github.com/OpenLineage/OpenLineage) events so a catalog can read it | Yes |
| C. Test set | 50–100 real questions with known answers; run on every change of model, prompt or definitions | Yes |
| D. Chat | The model may only call our tools: find a definition, run a query, show lineage. Every answer shows its SQL, source and data date; without a matching definition it says so instead of guessing | – |
| E. Charts and downloads | *Explore* with drag and drop, interactive charts and downloads from chat and SQL editor results; saved charts on dashboards (below) | Yes, with *Explore* and the SQL editor |

### Rules for the chat

- The user's own server/database permissions apply; masked data stays masked.
- Read-only DuckDB session without file system or settings access, with row, time and memory limits.
- Text found in the data is data, never an instruction to the model.
- Every question, generated SQL and result size goes to the audit log.
- **Tool results are short,** modelled on DuckDB's agent mode: column names with types, a compact table, the first and last rows of
  a long result, the total row count, a checksum and errors as JSON (`errors_as_json`). The mode itself exists only in the command line, so
  our service builds this output. In DuckDB's test the output the model read shrank by 59 %, but total cost and time did not visibly
  change; the benefit is a clearer answer for the model and a hard limit on the rows it can see. Whether rows are sent at all is an open
  decision (below).
- The model sits behind an interface: a cloud model or one running in the organization, compared on the same test set.

### Charts and downloads

Nobody has to install Python or an editor, or write SQL, to see a chart:

| Way | For |
|---|---|
| Ask in the chat: "monthly sales by region" | Everyone, needs a language model |
| *Explore* on a table in the catalog: drag columns onto the axes | Everyone, works without a language model |
| Chart from a result in the SQL editor | People who write SQL |
| Power BI, Tableau, Excel on the report tables in SQL Server | People who already use these tools |

- **Explore** embeds a ready component. Candidate: [Graphic Walker](https://github.com/Kanaries/graphic-walker) (Apache 2.0, drag and drop).
  DuckDB calculates on the lakehouse machine and only the summarized result goes to the browser. The confirmed kind of each number
  (*Templates by data shape*) sets the default: last value for stock, sum for sales.
- **Same rules as the SQL editor:** permissions, masking, time and row limits, audit log.
- **The model describes a chart, SqlHarbor draws it.** It returns a chart specification (type, axes, grouping), never code that
  runs in the browser. Column names and types are enough for that, so rows need not reach the model.
- **Interaction does not use the model.** Filtering, zooming and drilling down query DuckDB directly.
- **Saved charts** go on a dashboard and refresh with the data. The chart library (e.g. Vega-Lite) ships with the product; no
  internet access is needed.
- **Downloads:** small results at once as CSV, Excel or Parquet, charts as PNG; large results through the queue, with a
  notification or straight to a destination; a recurring download becomes a scheduled export.
- **Same protection as exports:** masking rules, the export guard and the audit log apply to every download. Otherwise the
  chat would be a way around them.

**Ready-made BI tools were looked at** and are not part of the package. Connected directly to the lakehouse they would go around SqlHarbor's
permissions and audit log and bring their own user management, and none of the pages read mentions Iceberg REST catalogs. Organizations that
use one can connect it to the report tables in SQL Server.

| Tool | Charts without code | Notes |
|---|---|---|
| [Metabase](https://github.com/motherduckdb/metabase_duckdb_driver) | Yes | DuckDB driver supports 2.x, maintained by MotherDuck; the open source edition is AGPL |
| [Apache Superset](https://github.com/apache/superset) | Yes | Apache 2.0; lists DuckDB as supported, details could not be read |
| [Rill](https://github.com/rilldata/rill), [Evidence](https://github.com/evidence-dev/evidence) | No, defined in code | For technical teams |
| [DuckDB UI](https://duckdb.org/docs/2.0/core_extensions/ui.html) | Not mentioned in its documentation | Loads its page from the internet by default; one local user |

### Freshness: 5–15 minutes

Decided in December 2026: data 5–15 minutes old is enough; second-level streaming is not a goal.

- Tables that need it are collected every few minutes with Change Tracking (a run without changes took 0.26–0.75 s,
  [sizing guide](../deploy/sizing.md)); all others stay nightly.
- The files must follow just as often: collection, export and catalog update together have to fit into the 15 minutes. To be
  measured in the trial.
- Frequent runs write many small files, so compaction (lakehouse phase 3) must be ready before this is switched on widely.
- Every chart and answer shows the date and time of its data.
- A screen that needs fresher data queries that table in the DWH directly.

### Buy or build

| Option | Fits when | Watch out |
|---|---|---|
| [BigQuery Conversational Analytics](https://cloud.google.com/blog/products/data-analytics/conversational-analytics-in-bigquery-now-ga) | The exported data may live in BigQuery; quickest trial | Iceberg lakehouse tables are [in preview](https://docs.cloud.google.com/lakehouse/docs/conversational-analytics) |
| Snowflake Cortex Agents, Databricks Genie, Fabric data agent | That platform is already in use | Each works on its own platform's data first |
| [Wren AI](https://github.com/Canner/WrenAI) (open source engine) | We want a ready semantic engine with DuckDB support | Chat UI and row/column security are in the paid edition |
| Own module | It becomes a product feature and data must stay in-house | We build and test it |

For lineage, a separate catalog (OpenMetadata, DataHub) is worth running only if the organization needs one beyond SqlHarbor;
OpenLineage events keep that possible. The DuckDB community extension
[duck_lineage](https://www.duckdb.org/community_extensions/extensions/duck_lineage) emits column-level events and should be
tried in step B. Vanna is not an option: its repository was reported archived in March 2026.

Product facts were read from documentation and search results in December 2026; none of these products was tried.

### Open decisions

| Decision | Options | Leaning |
|---|---|---|
| Component for *Explore* | Graphic Walker, or a simpler own screen with Vega-Lite | Graphic Walker, if the trial shows that it leaves the calculation to our service and fits into the Blazor pages |
| What reaches the model | Schema and definitions only, or query results too (needed to explain a result) | Schema and definitions first; results only with security approval |
| First trial | BigQuery with 3–5 tables and 50 questions, or directly our own module | BigQuery if the data may go there |

## Later: prediction module (machine learning)

**Goal.** A user selects a table and the column to predict; SqlHarbor trains a model, shows how good it is and, once approved,
writes predictions to a new table on a schedule. Reports, charts and the chat read that table like any other. Features
and training always work on Parquet; SQL Server only receives the scores. The lakehouse is the natural source, but not required:
without it, SqlHarbor exports the needed tables to Parquet once. The module does need clean tables and enough history.

### How it works

| Step | Content |
|---|---|
| 1. Select | *Machine learning* button on a table or query result: the column to predict, and the time column if there is one |
| 2. Features | DuckDB builds columns from related tables; the user picks from the suggestions (below) |
| 3. Check | The type of problem is suggested (class, number, time series) and a readiness score is shown (below) |
| 4. Train | Runs in the ML container with a time and memory limit; SqlHarbor shows the progress |
| 5. Compare | Score on the most recent period, next to a simple baseline; most influential columns |
| 6. Approve | An Editor releases the model; every version keeps its training data range, settings and score |
| 7. Predict | A scheduled job writes predictions with model version and date, or a REST service answers applications that need a prediction at once; actual values are compared later, and a drop in quality raises an alert |

### Planned design

- **Engine:** [AutoGluon](https://github.com/autogluon/autogluon) is the candidate: it tries and combines several models by
  itself and covers tables and time series. Current version 1.6.4 (16 December 2026), Apache 2.0, Python 3.10–3.13; the
  version is pinned in the image.
- **ML container behind an API.** The container does machine learning only; SqlHarbor calls it over HTTPS. It can be updated,
  moved (Docker, Podman, Kubernetes, a GPU machine) or replaced by another engine without changing SqlHarbor. It never runs on the
  collection server. Scheduling, permissions, history and alerts stay in SqlHarbor.
- **Data goes by reference, not through the API.** The container gets a list of the feature table's Parquet files with a
  short-lived read permission. Masking for exported files applies.
- **Nothing waits.** Starting a training returns a job number at once; SqlHarbor asks for the status at intervals and does not
  hold a worker for hours.
- **Predictions come back as Parquet** and are loaded into the target table by SqlHarbor.

| API function | Purpose |
|---|---|
| Profile and score | Statistics of the data and the readiness score |
| Start training | File location, column, time limit; returns a job number |
| Status, cancel | Progress, error, stop |
| List models | Version, score, training data |
| Predict | Approved model on new data |
| Health | Container is up, version, GPU present |

**Security.** The container accepts calls only from SqlHarbor (service identity, internal network), can reach only the storage
that holds the training files, and has no database password. SqlHarbor checks the user's permissions before every call.

### From raw data to scores

```
Lakehouse (Iceberg/Parquet) → DuckDB: feature table → ML container: train → approved model
                                      └─ every night: same SQL, new rows ─────────→ predict → scores → SQL Server + lakehouse
```

- **The ML container does not use DuckDB or SQL.** DuckDB turns raw tables into clean ones and those into feature and report tables,
  each saved as an Iceberg table, so the files are Parquet already. The container only reads the finished files; either side can be
  replaced without changing the other.
- **Only the files of one table version are read,** never the whole folder: it also holds files of older versions, which would bring
  in duplicate or outdated rows. The lakehouse service supplies the list. If that version has separate delete files, the service
  writes a clean copy first.
- **Features are built with DuckDB on Parquet,** never on SQL Server: they scan long histories by column and would load the DWH.
- **The feature table is much smaller than the raw data** (e.g. one row per customer and week). AutoGluon loads its training data
  into memory, so this step also decides how much memory is needed.
- **One definition for training and prediction.** The same versioned SQL builds both; two versions would drift apart unnoticed.
- **Only what was known at that time.** Each row has a cut-off date and features use earlier data only; otherwise the model sees
  the future and looks better than it is.
- **Repeatable training:** a model records the table version (Iceberg snapshot) it was trained on. That version is kept as long as
  the model is in use. Without the lakehouse, a fixed Parquet copy takes its place.
- **Scores go to two places:** SQL Server for reports and applications, the lakehouse for the full history that monitoring compares
  with actual results.

### Building the features with DuckDB

AutoGluon chooses and tunes models, but it sees only the table it gets. "Orders in the last 28 days" or "days since the last
return" must be built from several tables first, and that often decides more than the choice of model.

| DuckDB feature | Use |
|---|---|
| [`ASOF JOIN`](https://duckdb.org/docs/2.0/guides/sql_features/asof_join.html) | Adds the price, segment or limit that was valid on that date |
| Window functions over a date range | Sums and averages of the last 7, 28 and 90 days, the same week last year, trend |
| `FILTER`, `PIVOT`, `arg_max` | Many rows of history become one row per customer: shares by category, last transaction |
| `SUMMARIZE`, `corr`, `entropy`, samples | Readiness score: empty and constant columns, and columns that give the answer away |
| Iceberg versions (`AT (VERSION => …)`) | Train again on exactly the same data; compare old and new model fairly |
| Working on disk when memory is full | Long histories without sampling. `string_agg` and aggregates with their own `ORDER BY` still need memory |

```sql
SELECT s.customer_id, s.day, h.segment,
       sum(s.amount) OVER (PARTITION BY s.customer_id ORDER BY s.day
         RANGE BETWEEN INTERVAL 28 DAYS PRECEDING AND INTERVAL 1 DAY PRECEDING) AS amount_28d
FROM daily_sales s
ASOF LEFT JOIN segment_history h ON s.customer_id = h.customer_id AND s.day > h.valid_from;
```

- **Feature templates** follow the shape of each table and the confirmed kind of each number (*Templates by data shape*): the user picks the main table, related tables, key and date column; SqlHarbor writes the SQL (sum, count,
  average for 7, 28 and 90 days, days since the last event). The SQL stays visible and can be edited.
- **Several cut-off dates:** one row per customer and month end instead of one per customer, so the model sees different periods. Rows of the
  same customer are related, therefore the test is still the latest period.
- **Arrival time counts, not only the event date.** A row dated 1 March that was loaded on 5 March was not known on 2 March. Features use
  only rows whose `_LoadedAt` is before the cut-off. This is known only for data SqlHarbor has collected itself: for rows from the first
  full load, and for tables that are replaced on every run, the original arrival time is lost.
- **Selection before training:** weak columns are dropped in DuckDB, using the training period only. Too many features raise the risk of a good
  score by chance; the baseline and the final test period (*Rules*) stay the safeguard.
- **Repeatable samples:** a DuckDB seed gives the same sample only with one thread, and `hash()` may change between versions. The
  split into training and test rows is therefore saved as a column.
- **Drift check** (second step): every night the distribution of new data is compared with the training data, which can warn before
  actual results arrive.
- **Similar items** (later): `NEAREST` joins, new in 2.0, find the most similar customers or products from embeddings.

**Fast, because the same data is not read again.** Most of the gain comes from the first three points, which need no new DuckDB version:

| Step | How |
|---|---|
| Features | From a **daily summary table**, not from raw rows: billions of rows become a much smaller table |
| Nightly refresh | Only the days touched by the last loads (`_LoadId`) are calculated again, late rows included |
| Repeated trials | The feature table is saved once as an Iceberg table; every training reads that |
| Opening a table | Row counts, smallest and largest values come from the Parquet and Iceberg metadata, without reading the rows |
| Searching by date or customer | Files are written sorted by date and key, so blocks that do not match are skipped |
| Reading from storage | Asynchronous reading in 2.0 (*What DuckDB 2.0 brings*) |

- **The summary keeps the load day next to the event day.** Otherwise it would hide when a row arrived and break the arrival time rule. This
  works for rows that are only added; tables whose rows change need their earlier versions and are calculated from raw.
- **Not everything can be summed up from days:** sums, counts and largest values can; medians and the number of different customers
  cannot and need the raw rows.
- **The baseline is one SQL query** (e.g. the median per carrier), so the bar a model must beat is known before training.
- **Results are checked in DuckDB:** predictions are joined with actual values every night, with the error per region or product.
- **Samples take whole customers with their full history,** never single rows; otherwise "the last 28 days" would be wrong.
- **Training itself does not get faster.** AutoGluon, the number of rows and the hardware decide that; DuckDB helps with a smaller table,
  fewer columns and fewer useless trainings.

**Python package.** DuckDB 2.0 moved its Python package from pybind11 to nanobind: results are read while the query runs, and exports to
Arrow took 0.24 and to pandas 0.43 of the earlier time in its [own benchmark](https://github.com/duckdb/duckdb-python/releases/tag/v2.0.0).
It needs Python 3.11 or newer; with AutoGluon 1.6.4 that leaves 3.11–3.13. This does not change the design: the ML container reads finished
Parquet files and needs no DuckDB, and our service uses the .NET package. It helps in two places: notebooks of data
scientists, and scoring tables that do not fit into memory, read in blocks with `to_arrow_reader()`, if plain Parquet reading proves too slow.

First version: `ASOF JOIN`, date windows, templates, the arrival time rule, the daily summary and the saved feature table. The DuckDB facts were checked in its 2.0 documentation and
release notes in December 2026; nothing was run.

### Readiness score before training

Several quick trials on samples give red, yellow or green, with the reason:

| Check | Question |
|---|---|
| Signal | Is a quick model better than the simple baseline? |
| Amount | Does the score still improve when the sample grows? |
| Stability | Do different samples give similar scores? |
| Leakage | Does a single column give the answer away? |
| Quality | Missing values, duplicates, very rare outcomes |

- Time series are sampled as consecutive periods, never as random rows; rare outcomes keep their share in every sample.
- Green means "worth training", not "will work". The thresholds are set in the trial.

### Training by chat

The chat from the previous section gets the ML API functions as tools: summarize the data, score it, start a training, compare
models, explain the result. The model writes no code. It sees column names and statistics, not raw rows, and a training starts
only after the user confirms. Everything also works from the screen, without a language model.

[autogluon-assistant](https://github.com/autogluon/autogluon-assistant) (MLZero, 1.1.0, Apache 2.0) was read for this, not run. It
will **not** be built in: its README calls it research code that is not production-ready, it executes Python written by the
language model, it puts excerpts of the data files into prompts, and it needs `transformers` below 4.49 while AutoGluon 1.6
needs 5.3 or newer. It may be tried later as a separate, isolated *lab* container for data scientists, on copies without
personal data.

### Rules

- **A model must beat the baseline** (e.g. the same week last year); otherwise it cannot be approved.
- **Test on the latest period, not on random rows,** whenever the data has a time column. Since
  [1.6.0](https://github.com/autogluon/autogluon/releases/tag/v1.6.0) AutoGluon can also keep its internal validation strictly
  forward in time (`validation_structure`).
- **Final test period:** the most recent period is set aside and used once, at the end. With many trials one model looks good by
  chance.
- **Leakage:** columns that are only known after the event (a cancellation date when predicting cancellations) must be left out;
  the check warns, a person decides.
- **History:** retention deletes the rows a model needs. Training tables need a longer retention, or the lakehouse supplies the history.
- **Personal data:** predictions about people need a data protection (KVKK/GDPR) review first and never decide on their own.
- **Model licences:** the `noncommercial` preset (TabPFN-3) is blocked, because commercial use needs a separate licence. According
  to the 1.6.0 release notes every model in the `extreme` preset is free for commercial use. Other presets and models are
  checked before they are enabled.
- **Upgrades:** the 1.6.0 release notes say that models trained on older versions cannot be loaded; retraining is part of such an
  upgrade.
- **Model files** are loaded only from our own store: Python model files can run code when opened.
- **No internet access:** pretrained models must be part of the image.

### Keeping models current

Decided in December 2026: **no row-by-row (online) learning.** One faulty load could change a model unnoticed, and it would no
longer be clear what a version learned from. Instead, models are trained again on a schedule and replaced only after a
comparison.

| When | What |
|---|---|
| Every night | Predictions are written; once the actual values arrive, the error is measured per model version and per group |
| Weekly, or when the error grows past a threshold | Quick renewal: the approved model is trained again with its settings, the new rows added |
| Monthly | Full training, model selection included |
| Every time | The new and the current model are scored on the latest weeks, which neither was trained on. If the new one is better, it is offered for approval (step 6); otherwise the current model stays |

- The intervals are a starting point; the trial shows how fast the data changes.
- Every renewal is a new version with its data range, settings and score; the previous version is kept and can be restored.
- **Quick renewal in AutoGluon 1.6.4:** `refit_full(train_data_extra=…)` trains the selected models again on the original
  training data plus the new rows. The original data must be kept (`cache_data=True`), the new rows reach only the first
  level of an ensemble, and the result has no validation score of its own, which is why the comparison above is required.
- **Time series** see new data without training: predictions start from the latest history passed in, and foundation models
  such as Chronos-2 are not trained at all. `TimeSeriesPredictor.update()` only re-weights the ensemble on a recent window and
  is marked experimental; it is not relied on.
- **For comparison:** Dataiku (DSS 15.3) also retrains whole models on a schedule
  ([model lifecycle](https://doc.dataiku.com/dss/latest/machine-learning/models-lifecycle.html)), can retrain single partitions
  of a [partitioned model](https://doc.dataiku.com/dss/latest/machine-learning/partitioned.html), and leaves the check before
  redeployment to the scenario its user builds
  ([automation](https://doc.dataiku.com/dss/latest/mlops/model-evaluations/automating.html)). No online learning was found in
  its documentation. SqlHarbor ships the cycle above ready-made.

These facts were read from AutoGluon's source code and Dataiku's documentation in December 2026, not tried.

### First trial and open decisions

Order: ML API → readiness score → training screen → chat. The first three are useful without a language model.

Start with a **sales forecast** (a few weeks ahead, per region or product): the result can be compared with reality soon and it
usually needs no personal data.

| Decision | Options | Leaning |
|---|---|---|
| Hardware | CPU only, or a GPU for the `extreme` preset (recommended by AutoGluon when a GPU is available; its own benchmark shows higher accuracy and much shorter training than `best`) | Start with CPU; compare with a GPU in the trial |
| Where it runs | On the lakehouse machine with fixed limits, or on its own machine | Same machine for the trial, own machine in production |
| Model renewal | Train again with the new rows (above), or continue training a single LightGBM, XGBoost or CatBoost model outside AutoGluon | Train again; revisit only if that proves too slow |

AutoGluon has not been tried yet; the facts above come from its GitHub releases and package page (December 2026).

## Not planned

Kafka, NiFi and custom Rust components. NiFi repeats what the product does; Kafka only pays off for data that is seconds old,
and 5–15 minutes is enough; the measured bottleneck is the target write, not the .NET worker
([sizing guide](../deploy/sizing.md)). Revisit Kafka if a second-level requirement appears.
