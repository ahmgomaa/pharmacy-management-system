# Running both suites on one Linux box, with no runner

The desktop is WPF and the integration tests need PostgreSQL, so the usual answer is "wait for CI". This
page is the way round that: a bundled PostgreSQL, the schema applied as the CI applies it, and the two
suites run from a terminal. It needs no root and no Windows.

It is a local harness, not a copy of CI. Two extensions are missing from the bundled server, so two
`CREATE EXTENSION` lines and the trigram index are left out (step 4). Everything else is identical, and
the table count still matches what CI asserts.

## 1. The .NET SDK

The box may not have one. Install it under a directory you can write:

```bash
curl -sSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
bash /tmp/dotnet-install.sh --channel 10.0 --install-dir "$HOME/.dotnet" --no-path
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$DOTNET_ROOT:$PATH"
dotnet --version        # 10.0.x
```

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

## 6. When the tests have run once

The integration tests leave their rows behind. Re-running them against the same database is fine; to start
clean, drop and recreate it and repeat steps 3 to 5:

```bash
psql -U postgres -d postgres -c "DROP DATABASE pms;"
```

## What this does not cover

- The WPF screens. They need Windows, so a picture of a screen still only comes from the desktop
  workflow on a Windows runner.
- The exact extension set CI has. If a change depends on `pg_trgm` or `pgcrypto` behaviour, CI is the
  authority, not this page.
