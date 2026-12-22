# Running both suites on one Linux box, with no runner

The desktop is WPF and the integration tests need PostgreSQL, so the usual answer is "wait for CI". This
page is the way round that: a bundled PostgreSQL, the schema applied as the CI applies it, and the two
suites run from a terminal. It needs no root and no Windows.

It is a local harness, not a copy of CI. Two extensions are missing from the bundled server, so two
`CREATE EXTENSION` lines and the trigram index are left out (step 4). Everything else is identical, and
the table count still matches what CI asserts.

## 1. The .NET SDK

The box may not have one. Put it under `/tmp`, not under the workspace: the workspace is a network volume
and extracting there runs past the per-command limit, while `/tmp` takes a few seconds.

```bash
cd /tmp
curl -sSL https://builds.dotnet.microsoft.com/dotnet/Sdk/10.0.405/dotnet-sdk-10.0.405-linux-x64.tar.gz -o dotnet-sdk.tar.gz
tar xzf dotnet-sdk.tar.gz --transform 's,^,dotnet/,' -C /tmp   # or: mkdir -p /tmp/dotnet && tar xzf dotnet-sdk.tar.gz -C /tmp/dotnet --strip-components=0
export DOTNET_ROOT=/tmp/dotnet
export PATH="$DOTNET_ROOT:$PATH"
dotnet --version        # 10.0.x
```

`dotnet-install.sh --install-dir /tmp/dotnet` does the same job if you prefer the script; the point is that
the install directory is on local disk. Take the current SDK version from the `dotnet-version` in
`.github/workflows/ci.yml` rather than the number above if they differ.

## 2. PostgreSQL 16, as a Python package

`pgserver` ships a PostgreSQL 16 server and its client tools. It installs as your user and runs on a
Unix socket, so no port is opened and nothing needs root:

```bash
pip install --quiet pgserver
python3 - <<'PY'
import pathlib, pgserver
srv = pgserver.get_server(pathlib.Path('/tmp/pgdata2'), cleanup_mode=None)
srv.psql("CREATE DATABASE pms;")
print(srv.psql("select version()"))
PY
```

The socket directory is `/tmp/pgdata2`, which is what `Host=` takes below. `cleanup_mode=None` keeps the
data directory when the process exits, so the next run reuses the database.

## 3. The database the tests expect

```bash
cd <repository root>
export PGHOST=/tmp/pgdata2
psql -U postgres -d pms -v ON_ERROR_STOP=1 -q -f database/02_Database_Schema_PostgreSQL.sql
psql -U postgres -d pms -v ON_ERROR_STOP=1 -q -f database/security/apply_pms_app_grants.sql
```

Step 4 replaces the first of those two lines. The second is unchanged.

**Connect to `pms` first.** `psql -d pms` above does that for the shell. If you apply the schema from Python
with `srv.psql(...)`, that call lands in the `postgres` database unless you say otherwise, and the schema then
exists somewhere the tests never look. Either keep using the `psql` command above, or open the right
database in the same call:

```bash
"$(python3 -c "import pgserver, pathlib; print(pathlib.Path(pgserver.__file__).parent / 'pginstall' / 'bin')")/psql" \
  -h /tmp/pgdata2 -U postgres -d pms -v ON_ERROR_STOP=1 -q -f /tmp/schema_local.sql
```

The symptom of getting this wrong is a suite failing on constraints rather than on code: stock count tests
failing because `parent_count_id` is missing, supplier returns failing because `DRAFT` is not allowed. That
is a stale or wrong database, not a defect. Check which database you actually loaded before reading the
failure as a bug:

```bash
psql -h /tmp/pgdata2 -U postgres -d pms -c "\d stock_counts" | head -20
```


## 4. What the bundled server cannot do, and the workaround

`pgserver`'s build has no `pgcrypto` and no `pg_trgm` control files, so these fail:

- `CREATE EXTENSION IF NOT EXISTS pgcrypto;` (schema line 18)
- `CREATE EXTENSION IF NOT EXISTS pg_trgm;` (schema line 19)
- the `CREATE INDEX ... USING gin (... gin_trgm_ops)` statements

`gen_random_uuid()` is built into PostgreSQL 13 and later, so nothing else needs `pgcrypto`. The trigram
indexes only make text search faster; no test depends on them. Strip exactly those three things and apply
the rest:

```bash
python3 - <<'PY'
import re
schema = open('database/02_Database_Schema_PostgreSQL.sql').read()
schema = re.sub(r'^CREATE EXTENSION.*$', '', schema, flags=re.M)
schema = re.sub(r'CREATE INDEX[^;]*gin_trgm_ops[^;]*;', '', schema, flags=re.S | re.I)
open('/tmp/schema_local.sql', 'w').write(schema)
PY
psql -U postgres -d pms -v ON_ERROR_STOP=1 -q -f /tmp/schema_local.sql
psql -U postgres -d pms -tAc "select count(*) from information_schema.tables \
  where table_schema = 'public' and table_type = 'BASE TABLE'"   # 89, as CI asserts
```

## 5. Seed it, then run both suites

```bash
export ConnectionStrings__Pms="Host=/tmp/pgdata2;Database=pms;Username=postgres"
export Jwt__Key="ci-only-signing-key-0123456789abcdef0123456789"

dotnet build Pharmacy.sln -c Release
dotnet run --project tools/Pharmacy.Seeder -c Release --no-build

dotnet test tests/Pharmacy.UnitTests/Pharmacy.UnitTests.csproj -c Release --no-build
dotnet test tests/Pharmacy.IntegrationTests/Pharmacy.IntegrationTests.csproj -c Release --no-build
```

The socket path is the whole trick: the tests read `ConnectionStrings__Pms`, and Npgsql takes a directory
as `Host=`. Nothing listens on 5432, so this harness never collides with a real database.

## 6. The bundled client tools, and why the system ones will not do

`pgserver` ships its own `pg_dump`, `pg_restore` and `psql` next to the server. The system tools on this box
are PostgreSQL 14, and a 14 `pg_dump` refuses a 16 server outright. Use the bundled ones:

```bash
PG_BIN=$(python3 -c "import pgserver, pathlib; print(pathlib.Path(pgserver.__file__).parent / 'pginstall' / 'bin')")
"$PG_BIN/pg_dump" -h /tmp/pgdata2 -U postgres -d pms -Fc -f /tmp/pms.dump
"$PG_BIN/pg_restore" -h /tmp/pgdata2 -U postgres -d pms_restored /tmp/pms.dump
"$PG_BIN/psql" -h /tmp/pgdata2 -U postgres -d pms -c "select 1"
```

Anything else in that directory works the same way, which is handy when a branch needs a backup or a
restore checked.

## 7. When the tests have run once

The integration tests leave their rows behind. Re-running them against the same database is fine; to start
clean, drop and recreate it and repeat steps 3 to 5:

```bash
psql -U postgres -d postgres -c "DROP DATABASE pms;"
```

## A stale database is the usual false alarm

If a test that has nothing to do with your change fails, and it is about a constraint or a status value,
suspect the database before the code. Example: the two `PurchasingTests` supplier-return failures agents
keep re-reporting need `purchase_returns_status_check` to allow `DRAFT`, which the schema on main has
(line 1153). A database built before that constraint changed fails them while the code is fine.

Rebuild from the current schema rather than reusing an older database, and when a single constraint
changed, replace just that one:

```bash
psql -h /tmp/pgdata2 -U postgres -d pms -c "ALTER TABLE purchase_returns DROP CONSTRAINT purchase_returns_status_check;"
psql -h /tmp/pgdata2 -U postgres -d pms -c "ALTER TABLE purchase_returns ADD CONSTRAINT purchase_returns_status_check CHECK (status IN ('DRAFT','POSTED','CANCELLED'));"
```

Read the constraint from the schema file rather than from this page, which will age. A full rebuild is
steps 3 to 5 after `DROP DATABASE pms;`.

## About the counts

The suite counts move with the branch: main and each feature branch carry a different number of tests, so
treat "212" or "271" or "88" as what one branch reported on one day, never as a target. What should hold is
that nothing fails and that the number does not drop unexpectedly against the branch's own previous run.

## What this does not cover

- The WPF screens. They need Windows, so a picture of a screen still only comes from the desktop
  workflow on a Windows runner.
- The exact extension set CI has. If a change depends on `pg_trgm` or `pgcrypto` behaviour, CI is the
  authority, not this page.
