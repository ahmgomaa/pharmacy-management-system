# Phase 1 — walking skeleton

Phase 1 sets up the shell of the system: solution layout, database, authentication, health checks and CI. No business features yet.

## What is here

| Project | Purpose |
| --- | --- |
| `src/Pharmacy.Domain` | Entities and value objects (`User`, `Role`, `Permission`, `Branch`, `Money`) |
| `src/Pharmacy.Contracts` | Request and response DTOs plus the standard error envelope |
| `src/Pharmacy.Application` | Use cases; currently `LoginHandler` with lockout rules |
| `src/Pharmacy.Infrastructure` | EF Core `PmsDbContext`, Argon2id password hashing, JWT issuing |
| `src/Pharmacy.Api` | ASP.NET Core host with the health and auth controllers |
| `src/Pharmacy.Desktop` | WPF shell (`net10.0-windows`) |
| `tools/Pharmacy.Seeder` | Idempotent seeder for permissions, the main branch and the admin user |
| `database/` | The schema from the design document and a table-count check |
| `tests/` | Unit tests for hashing, tokens and login rules; integration tests for the API |

## Prerequisites

- .NET SDK 10.0
- PostgreSQL 16

## Database

```bash
createdb -U postgres pms
psql -U postgres -d pms -v ON_ERROR_STOP=1 -f database/02_Database_Schema_PostgreSQL.sql
psql -U postgres -d pms -f database/verify/table_count.sql
```

The last command must print `90`.

## Seed

```bash
dotnet run --project tools/Pharmacy.Seeder
```

This creates the permission catalog, the `MAIN` branch, the `System Administrator` role and one user: `admin` / `Admin#2026`. The seeder is safe to run again; it only adds what is missing.

## Run the API

```bash
dotnet run --project src/Pharmacy.Api --urls http://localhost:5443
```

| Endpoint | What it returns |
| --- | --- |
| `GET /api/v1/health` | Status, database connectivity and the public table count |
| `GET /health/live` | Process liveness |
| `GET /health/ready` | Database readiness (same check as `/api/v1/health`) |
| `POST /api/v1/auth/login` | JWT, expiry, user, permissions and default branch |

```bash
curl -s http://localhost:5443/api/v1/health

curl -s -X POST http://localhost:5443/api/v1/auth/login \
  -H 'Content-Type: application/json' \
  -d '{"username":"admin","password":"Admin#2026"}'
```

## Configuration

| Setting | Environment variable | Notes |
| --- | --- | --- |
| `ConnectionStrings:Pms` | `ConnectionStrings__Pms` | Defaults to a local `pms` database on `postgres` / `postgres` |
| `Jwt:Key` | `Jwt__Key` | Required outside Development and Testing |
| `Jwt:ExpiryMinutes` | `Jwt__ExpiryMinutes` | Defaults to 480 |

## Tests

```bash
dotnet test Pharmacy.sln
```

The integration tests need a seeded database; point them at one with `ConnectionStrings__Pms`.

## CI

`.github/workflows/ci.yml` starts PostgreSQL 16, applies the schema, checks the table count, builds, seeds and runs every test on each push and pull request.

The table count is not a number written down anywhere: the CI step and `HealthEndpointTests` both count the `CREATE TABLE`
statements in `database/02_Database_Schema_PostgreSQL.sql` and hold the live database to that number, so adding a table
means changing the schema file and nothing else.
