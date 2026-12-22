# Backup and restore

Everything here happens on the pharmacy's own machine. A backup is a `pg_dump` of the local database
written into a folder the pharmacy picks; nothing is uploaded, and no other host is contacted.

## What a backup is

- A custom-format PostgreSQL dump, `pms-backup-<yyyy-MM-dd>_<HH-mm-ss>.dump`, named with the date and
  the time it was taken (colons are illegal in a Windows path, so the time uses dashes).
- A manifest beside it, `<same name>.manifest.json`, recording the application marker, the database, the
  server, the size, the SHA-256 of the dump and who took it.
- A row in `backup_logs` with type `FULL` and status `SUCCEEDED` or `FAILED`, so a failed attempt leaves a
  trace too.

The last N dumps stay in the folder; N is set on the screen (default 10, allowed 1 to 500). Pruning
deletes the oldest dump and its manifest, and never the dump that was just written.

## What a restore accepts

Only a dump this application wrote. Before anything is touched the server checks:

1. the file name is a backup name of this application,
2. its manifest exists, names this application and the same size,
3. the SHA-256 of the file still matches the manifest,
4. `pg_restore --list` names this application's own schema (`TABLE public system_settings`).

Anything else is refused with the reason. The restore then runs as one transaction
(`--clean --if-exists --no-owner --no-privileges --single-transaction --exit-on-error`), so a restore that
fails rolls back and leaves the database exactly as it was. The screen shows the database, the server, the
dump's timestamp and the row counts of the tables that will be replaced before it asks for confirmation.

`--no-privileges` means the dump's own grants are not replayed. If the deployment runs the API as the
restricted `pms_app` role, apply `database/security/apply_pms_app_grants.sql` after a restore.

## Requirements

`pg_dump` and `pg_restore` must be on the machine, from the same PostgreSQL major version or newer than
the server. The API looks for them in this order:

1. `Backup:PgDumpPath` and `Backup:PgRestorePath` in the API configuration (`Backup__PgDumpPath` in the
   environment),
2. `PATH`,
3. `C:\Program Files\PostgreSQL\<version>\bin` and `C:\Program Files (x86)\PostgreSQL\<version>\bin`.

If neither tool is found the screen says so plainly and the backup and restore buttons stay disabled.
The password comes from the API's own connection string (`ConnectionStrings:Pms`) and is passed to the
tools through `PGPASSWORD`, never on the command line.

Optional configuration:

| Key | Meaning |
| --- | --- |
| `Backup:Folder` | Default backup folder when the settings row is empty. |
| `Backup:KeepCount` | Default number of copies to keep (10). |
| `Backup:PgDumpPath` | Full path to `pg_dump`. |
| `Backup:PgRestorePath` | Full path to `pg_restore`. |

The folder and the number of copies are saved in `system_settings` under the key `system.backup`, so they
travel with the database and survive a restore of an older dump.

## Taking the first backup

1. Start the API and the desktop as usual.
2. Sign in with an account that has `settings.manage`.
3. Open **System → Backup**.
4. Press **Choose…** and pick a folder (an external drive is fine), then **Save settings**.
5. Press **Back up now (F9)**. The status line names the file that was written; the last backup time and
   size appear on the totals strip, and the file is listed with its size and `ok` when its manifest and
   checksum verify.
6. If the last backup is more than a day old, the screen says so in plain words on every visit.

Keys: **F5** refresh, **F9** back up now, **F8** restore the selected dump.

## API

| Route | Permission | What it does |
| --- | --- | --- |
| `GET /api/v1/system/backup` | `settings.manage` | Folder, keep count, database, last backup, staleness, the list of dumps, whether the tools are present. |
| `PUT /api/v1/system/backup/settings` | `settings.manage` | Save the folder and the keep count. |
| `POST /api/v1/system/backup/run` | `settings.manage` | Take a backup now. |
| `GET /api/v1/system/backup/restore-preview?fileName=…` | `settings.manage` | What a restore of that dump would replace. |
| `POST /api/v1/system/backup/restore` | `settings.manage` | Restore that dump; needs `acknowledgeOverwrite: true`. |

## Testing the dump and restore path

Against a real database, from the repository root:

```bash
# a dump the way the API takes it
pg_dump --host localhost --port 5432 --username postgres --dbname pms \
        --format custom --compress 9 --no-owner --file /tmp/pms-test.dump
pg_restore --list /tmp/pms-test.dump | grep 'TABLE public system_settings'

# and the restore the way the API runs it, into a scratch database
createdb -h localhost -U postgres pms_restore_check
pg_restore --host localhost --port 5432 --username postgres --dbname pms_restore_check \
           --clean --if-exists --no-owner --no-privileges --single-transaction --exit-on-error /tmp/pms-test.dump
psql -h localhost -U postgres -d pms_restore_check -tAc \
     "select count(*) from information_schema.tables where table_schema='public' and table_type='BASE TABLE'"
```

The table count must match the source database (89 for the current schema). The screen's own path is the
same two commands with the manifest checks in front of them.
