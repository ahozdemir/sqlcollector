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

A separately installed package, **SqlHarbor Lakehouse**: one Linux machine running Docker, with two parts – our service (API,
DuckDB, job records) and SeaweedFS (Parquet files and Iceberg catalog).

```
[SqlHarbor – Windows]                          [SqlHarbor Lakehouse – Linux, Docker]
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

1. Checks CPU, memory, disk and Docker.
2. Asks for the data folder, the host name and the certificate (default: it creates one).
3. Loads the images from the archive, generates all passwords and keys, and starts the services at boot.
4. Shows the address, the certificate fingerprint and the pairing code.

- **Update:** the same command with the new archive: backup, replace, health check, and back to the old version if that fails.
- **Backup:** one command saves tables, catalog and job records at the same point in time.
- **Windows servers:** a Linux virtual machine on Hyper-V or VMware. A ready-made machine image is possible later; its operating
  system updates would then be our task.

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
- **Rows are written twice,** once to the landing area and once to the table: the DuckDB documentation describes no way to add
  existing Parquet files to an Iceberg table.
- **No double loads:** the run number is a column of the table and is checked before inserting. The job record and
  the Iceberg version cannot be written in one transaction.
- **Raw is not current:** incremental exports bring several versions of the same row. A transform job builds the current state by
  key. How deleted rows are passed on is still to be designed.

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
| Load incomplete | Never visible in the lakehouse; its files are removed after a waiting period |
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

### Metadata: two places, one key

| Information | Kept in |
|---|---|
| Connection, export-to-table mapping (keys, append or replace), transform SQL, schedules, permissions, business definitions | SqlHarbor (`etl.*`) |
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
| Trial | `lake` profile in `docker/compose.yml`: one table from export to Iceberg to a DuckDB query, on SeaweedFS. Measure Parquet size on real tables, load time and query time |
| 1 | Package and pairing, *Lakehouse* destination, *Lakehouse* menu with catalog (tables, partitions, versions) and SQL editor |
| 2 | *Transform jobs* (DuckDB SQL) on the existing schedules and *After other jobs* dependencies; current state from raw tables; report tables loaded into SQL Server for BI |
| 3 | Maintenance (compacting small files, expiring versions), transfer of existing history, and optional Trino for BI tools on the full history |

### Decided

**Iceberg as table format** (December 2026), because Trino and other data and BI tools should be able to read the tables, and because the engine can
then change without moving data. DuckLake was the alternative: it needs no second write of the files, but its clients for
Spark and Trino are of unknown maturity.

### Open decisions

| Decision | Options | Leaning |
|---|---|---|
| Storage and catalog in the package | **SeaweedFS** (Apache 2.0, S3 and Iceberg catalog in one) or separate parts such as Garage with Lakekeeper | SeaweedFS, if the trial goes well |
| How SeaweedFS runs | Its all-in-one mode, or separate processes in the same package | To be checked: is the all-in-one mode meant for production? |
| Rights of other systems | Read-only keys per system for all tables, or per table | Per table, if the catalog supports it; to be checked |
| Deleted rows | Pass on deletes from Change Tracking, or compare keys at intervals | To be designed |

### Known constraints

- **SeaweedFS:** its documentation does not call the Iceberg part production-ready.
  [Table maintenance](https://github.com/seaweedfs/seaweedfs/wiki/Iceberg-Table-Maintenance) is off by default and must not run
  twice on the same table at once. Without identity settings the catalog allows anonymous access, so our setup must configure them.
- **MinIO is not an option for the package:** its [community repository](https://github.com/minio/minio) was archived in April 2026.
- **DuckDB on Iceberg:** updates and deletes write separate delete files (merge-on-read), so regular compaction matters.
- **No internet access:** DuckDB downloads its extensions at run time; the image must contain them.
- **Memory:** heavy queries share one DuckDB process; memory limits per query and a queue for long jobs are required.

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
| E. Charts and downloads | Interactive charts and downloads from chat and SQL editor results; saved charts on dashboards (below) | Yes, from the SQL editor |

### Rules for the chat

- The user's own server/database permissions apply; masked data stays masked.
- Read-only DuckDB session without file system or settings access, with row, time and memory limits.
- Text found in the data is data, never an instruction to the model.
- Every question, generated SQL and result size goes to the audit log.
- The model sits behind an interface: a cloud model or one running in the organization, compared on the same test set.

### Charts and downloads

- **The model describes a chart, SqlHarbor draws it.** It returns a chart specification (type, axes, grouping), never code that
  runs in the browser. Column names and types are enough for that, so rows need not reach the model.
- **Interaction does not use the model.** Filtering, zooming and drilling down query DuckDB directly.
- **Saved charts** go on a dashboard and refresh with the data. The chart library (e.g. Vega-Lite) ships with the product; no
  internet access is needed.
- **Downloads:** small results at once as CSV, Excel or Parquet, charts as PNG; large results through the queue, with a
  notification or straight to a destination; a recurring download becomes a scheduled export.
- **Same protection as exports:** masking rules, the export guard and the audit log apply to every download. Otherwise the
  chat would be a way around them.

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
| 2. Check | The type of problem is suggested (class, number, time series) and a readiness score is shown (below) |
| 3. Train | Runs in the ML container with a time and memory limit; SqlHarbor shows the progress |
| 4. Compare | Score on the most recent period, next to a simple baseline; most influential columns |
| 5. Approve | An Editor releases the model; every version keeps its training data range, settings and score |
| 6. Predict | A scheduled job writes predictions with model version and date; actual values are compared later, and a drop in quality raises an alert |

### Planned design

- **Engine:** [AutoGluon](https://github.com/autogluon/autogluon) is the candidate: it tries and combines several models by
  itself and covers tables and time series. Current version 1.6.4 (16 December 2026), Apache 2.0, Python 3.10–3.13; the
  version is pinned in the image.
- **ML container behind an API.** The container does machine learning only; SqlHarbor calls it over HTTPS. It can be updated,
  moved (Docker, Kubernetes, a GPU machine) or replaced by another engine without changing SqlHarbor. It never runs on the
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
| Every time | The new and the current model are scored on the latest weeks, which neither was trained on. If the new one is better, it is offered for approval (step 5); otherwise the current model stays |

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
