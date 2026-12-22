# pharmacy-management-system

Pharmacy management system: a .NET 10 C#/WPF desktop client with an ASP.NET Core API over PostgreSQL.

## Layout

- `src/Pharmacy.Api` - the HTTP API.
- `src/Pharmacy.Application`, `src/Pharmacy.Domain`, `src/Pharmacy.Infrastructure` - application services, domain rules and persistence.
- `src/Pharmacy.Desktop` - the WPF client (Windows).
- `src/Pharmacy.Desktop.Core` - view models, the API client and the POS key map, so they can be tested off Windows.
- `database` - the schema, the `pms_app` grants and the verification queries.
- `tools/Pharmacy.Seeder` - seeds roles, permissions, a branch, an admin user, a default supplier, register `POS-1` and three cash containers. It is idempotent, so it is safe to run again.
- `tests/Pharmacy.UnitTests`, `tests/Pharmacy.IntegrationTests` - unit tests (no database) and integration tests (real PostgreSQL).

## Run the API

```bash
psql -h localhost -U postgres -d pms -v ON_ERROR_STOP=1 -f database/02_Database_Schema_PostgreSQL.sql
psql -h localhost -U postgres -d pms -v ON_ERROR_STOP=1 -f database/security/apply_pms_app_grants.sql
dotnet run --project tools/Pharmacy.Seeder
dotnet run --project src/Pharmacy.Api
```

Configuration comes from the environment: `ConnectionStrings__Pms` and `Jwt__Key`. The seeded administrator signs in at `POST /auth/login`.

## Run the desktop

Windows only, because it is WPF:

```bash
dotnet run --project src/Pharmacy.Desktop
```

Set `PMS_API_URL` to point the client at a different server. Without it the client uses the configured default.

## Tests

```bash
dotnet test Pharmacy.sln
```

The integration tests need a PostgreSQL database reachable through `ConnectionStrings__Pms`; the unit tests do not. CI runs both against a PostgreSQL 16 service and also checks the schema table count and the reconciliation queries.

## Screenshots

`.github/workflows/desktop-screenshots.yml` renders the real WPF windows on a Windows runner and uploads them as the `desktop-screenshots` artifact.

## Docs

- `docs/manual/` - the complete manual: the layers, the framework explained, every table, every screen, the money flows and their journal entries, the API, the three ways to run it, and an honest status list. Start at `docs/manual/README.md`.
- `docs/api-reference.md` - every implemented endpoint with its permission, request, success shape and error codes, plus the deliberate deviations from the spec.
- `docs/screens.md` - the fifteen screens and where each one stands.
- `docs/phase-1.md`, `docs/phase-2-3.md` - the earlier phase notes.
