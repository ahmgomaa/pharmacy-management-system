# 7. The three ways to run it

*Describes commit `2272844`.*

There are three shapes of the program in this repository, at very different levels of maturity. This
chapter says what each one is, what it needs, and whether it works today.

| Way | What you get | Needs | State at this commit |
| --- | --- | --- | --- |
| **Installer** (`scripts/windows/install-pharmacy.cmd`) | a Windows service running PostgreSQL, the program in `C:\PharmacyManagementSystem\app`, a desktop shortcut | Windows 10/11 x64, administrator rights, ~600 MB of downloads, ~3 GB of disk | the proven path; green on `main` at `9989c51` (26 Dec) |
| **Portable folder** (`scripts/windows/build-portable.ps1`) | one folder: `Pharmacy.Desktop.exe` plus `pgsql\` beside it; nothing installed, no administrator rights | Windows x64, a PostgreSQL distribution to copy (or internet to fetch one), the .NET SDK to build | green on `main` at `4e9fddc3` (24 Dec) |
| **Single exe** (`.github/workflows/one-exe-spike.yml`) | an experiment that publishes the desktop as one self-contained file | Windows x64, .NET SDK | **not a shipped path.** The spike proves the program publishes as one file; the database engine is still a folder beside it |
| **Developer run** (`dotnet run`) | the API and the desktop from source, against any PostgreSQL | .NET 10 SDK, PostgreSQL 16 | works; the only way to run the API, and no screen needs it now |

## 7.1 The installer

The pharmacy-facing guide is `docs/windows-install.md`, in Arabic. The script behind it is
`scripts/windows/install-pharmacy.ps1` (843 lines); `install-pharmacy.cmd` is the double-clickable
wrapper that raises itself to administrator.

```powershell
.\scripts\windows\install-pharmacy.cmd                      # install everything
.\scripts\windows\install-pharmacy.ps1 -Import stock.csv    # load the owner's item file
.\scripts\windows\install-pharmacy.ps1 -Backup              # write a backup
.\scripts\windows\install-pharmacy.ps1 -Restore pms.dump    # put one back
```

The eight steps the guide shows (`[1/8]` … `[8/8]`):

| Step | What it does |
| --- | --- |
| 1 | fetch the .NET SDK if the machine has none (~300 MB) |
| 2 | find the build of the program to install |
| 3 | fetch PostgreSQL 16.6 if the machine has none (~300 MB), create the cluster in `C:\PharmacyManagementSystem\pgdata`, register the Windows service **PharmacyPostgreSQL** so the database starts with Windows |
| 4 | create the database `pms` and the application role `pms_app` |
| 5 | apply the schema (93 tables), then every file in `database/migrations` in order, then the `pms_app` grants |
| 6 | seed: roles and permissions, branch `MAIN`, register `POS-1`, the drawer, routes, categories, settings |
| 7 | ask for the administrator password (twice, minimum 8 characters) and set it through `tools/Pharmacy.Admin` |
| 8 | publish the desktop into `C:\PharmacyManagementSystem\app`, write the terminal's settings, create the **Pharmacy** shortcut on the desktop and in Start |

It is idempotent: every step checks what is already there and skips it, so a run that dies half way is
safe to start again. Everything it prints goes to `C:\PharmacyManagementSystem\logs\install.log`,
which the guide tells the user to send if something fails.

Where things land:

| What | Where |
| --- | --- |
| the cluster | `C:\PharmacyManagementSystem\pgdata` |
| the program | `C:\PharmacyManagementSystem\app` |
| backups | `C:\PharmacyManagementSystem\backups` (last 30 kept) |
| the PostgreSQL superuser password | `C:\PharmacyManagementSystem\pg-superuser.txt` |
| this terminal's settings (database, label printer) | `C:\ProgramData\PharmacyManagementSystem\client-settings.json` |
| migrations, re-applied on every run | `C:\Pharmacy\database\migrations` |

Parameters worth knowing: `-InstallRoot` (default `C:\PharmacyManagementSystem`), `-PostgresPort`
(default 5432), `-AdminUser` (default `admin`), `-AdminPassword`, `-PostgresSource auto|download`,
`-DemoItems`, `-NoShortcuts`.

**What the installer does not install: the API** — and it no longer needs to. It publishes
`src/Pharmacy.Desktop` only, and every screen reads and writes the PostgreSQL cluster the installer sets
up beside it. Two workflows make that visible on purpose: `desktop-serverless-screenshots.yml` captures
every screen with `PMS_API_URL` pointed at a closed port and fails the run unless the capture recorded
its server-call count, and `windows-clean-install.yml` imports a file, opens the till and reads the row
counts back with `psql`.

Staff accounts: the seeder creates `pharmacist` and `cashier` as well as `admin`, because a stock count
with a difference needs a second person to approve it. Their passwords come from
`PMS_PHARMACIST_PASSWORD` / `PMS_CASHIER_PASSWORD` when those are set. When they are not, the seeder makes
one up per account and prints it once during the install, the way it prints a generated admin password, so
the install log holds the only copy: write both down before the window closes. There is no fixed password
to fall back on, and both accounts carry `must_change_password`, so the first sign-in sets a password of
their own. Only the disposable database the tests and the captures seed with `--ci` keeps the fixed pair.

## 7.2 The portable folder

`scripts/windows/build-portable.ps1` produces a folder that needs nothing installed and no
administrator rights:

```powershell
.\scripts\windows\build-portable.ps1 -Output .\portable
```

What it does:

1. `dotnet publish src\Pharmacy.Desktop -c Release -p:PortableBuild=true` — one self-contained
   single-file `Pharmacy.Desktop.exe` with the runtime inside.
2. Copies a PostgreSQL distribution's `bin`, `lib` and `share` into `pgsql\` beside the exe, leaving out
   pgAdmin, StackBuilder, docs, headers and symbols.
3. Writes a short `README.txt` telling the user to double-click the exe.

At run time, `EmbeddedEngine` (`src/Pharmacy.Desktop.Core/Data/EmbeddedEngine.cs`, 592 lines) does the
rest:

- `IsPortable` is true when `pgsql\bin\postgres.exe` sits beside the program;
- the schema, migrations, grants and seed are **embedded resources** in the assembly, unpacked into
  `%LOCALAPPDATA%\PharmacyManagementSystem\database`;
- the cluster is initialised once into `%LOCALAPPDATA%\PharmacyManagementSystem\data` with `initdb`;
- the engine starts as a **child process** on the first free port from 55432 up, records the port in
  `engine.json`, and stops with the program;
- a second launch finds the engine answering and reuses it; a launch after a crash removes a stale
  `postmaster.pid` only after `pg_ctl status` says nothing is running there.

Backup in this shape is the program's own Backup screen: `pg_dump` through the engine beside it, a manifest
with the SHA-256, and the last N copies kept. Point the backup folder at a USB flash drive rather than the
disk the data sits on, rotate a second drive and keep it at home, and the portable guide's section 7 has the steps.

`windows-portable.yml` is the proof, and it is the most demanding workflow in the repository: first run,
import, sale, engine gone on close, second launch reusing the engine, a kill in the middle of a sale, a
launch after the kill, then the Backup button taking a dump and its restore, which must lose the sale made
after it and still open the program.

## 7.3 The single exe

`one-exe-spike.yml` answers three questions and prints the answers as build annotations:

1. Does the desktop publish as **one self-contained file**, and how big is it?
2. How big is the PostgreSQL we would have to carry (whole distribution versus `bin`+`lib`+`share`)?
3. Can that PostgreSQL run as a plain child process — no service, no administrator rights, data directory
   in the user's own folder — and stop with nothing left behind?

It is a spike, not a delivery. The program you can hand someone today is the **portable folder**: one exe
plus a `pgsql` folder. The engine is not inside the exe; `EmbeddedEngine`'s comment mentions "the
packaged build", but nothing in the repository builds that.

## 7.4 The developer run

```bash
# database
createdb -U postgres pms
psql -U postgres -d pms -v ON_ERROR_STOP=1 -f database/02_Database_Schema_PostgreSQL.sql
psql -U postgres -d pms -v ON_ERROR_STOP=1 -f database/security/apply_pms_app_grants.sql
dotnet run --project tools/Pharmacy.Seeder -- --admin-password='Admin#2026'

# API
export ConnectionStrings__Pms='Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres'
export Jwt__Key='development-only-signing-key-0123456789abcdef'
dotnet run --project src/Pharmacy.Api --urls http://localhost:5443

# desktop (Windows only, because it is WPF)
set PMS_API_URL=http://localhost:5443
dotnet run --project src/Pharmacy.Desktop
```

`ConnectionStrings__Pms` on the desktop's side points it at a database; `PMS_API_URL` points it at the
API. With the database set, all 33 menu entries work. With only the API set, none would: no screen reads
its data over HTTP any more. Two writes still need the API even with the database set: the setting value
on Settings, and **Dispense refill** on the patient card.

`docs/local-test-harness.md` explains how to run both test suites on a Linux box with a bundled
PostgreSQL, which is how the tests can be run without a Windows runner.

## 7.5 Which one actually works today

CI evidence for the commit this manual describes, read from the GitHub Actions API on 26 December:

| Workflow | Run on `main` | Commit | Result |
| --- | --- | --- | --- |
| CI (build, 654 tests, reconciliation) | 24 Dec 21:28 UTC | `2272844` | **success** (#1030) |
| Desktop screenshots | 24 Dec 21:28 UTC | `2272844` | success (#928) |
| Desktop screenshots without a server | 24 Dec 21:28 UTC | `2272844` | success (#549) |
| Windows clean install | 26 Dec 08:01 UTC | `9989c51` | success (#253) |
| Portable program | 24 Dec 21:09 UTC | `4e9fddc3` | success (#381) |
| One exe spike | 22 Dec 14:54 UTC | `a3d5c56c` | success (#2) |

Every workflow above is green at the commit this manual describes or at the proof commit right after it
(the clean install runs on `main`'s newest commit, whose only change is two screenshots). It is still a
moving target: a reader who needs a known-good state should check the workflows for their own commit
rather than trust this table.

What that means for a person:

- **The installer** is the only path a pharmacy has actually used, and it is green. It gives the whole
  program: the till, receiving, shifts, counts, expiry, import, and the management screens, all against
  the PostgreSQL cluster it installs on the same machine.
- **The portable folder** is the shape for "no administrator rights, nothing installed", and its proof
  is green.
- **The single exe** does not exist as a usable product.

## 7.6 Backup and restore, in each shape

| Shape | How a backup is taken | How it is restored |
| --- | --- | --- |
| Installer | `backup-pharmacy.cmd` or `install-pharmacy.ps1 -Backup`: a `pg_dump` custom-format file in `backups\`, keeping the last 30 | `restore-pharmacy.cmd`: one transaction, `--clean --if-exists --single-transaction`, then the `pms_app` grants re-applied |
| Installer, without an engine beside it | the Backup screen over the API: the same dump, plus a manifest with the SHA-256, and a refusal of any file it did not write | the Backup screen's restore, which previews the row counts it will replace |
| Portable | the Backup screen's **Back up now**: `pg_dump` through the engine beside the program, a manifest with the SHA-256, the last N copies kept | the Backup screen's restore (**F8**) |
| Developer | `pg_dump` by hand | `pg_restore` by hand |

The guide's advice is the important part: the copy on the same disk as the database is not a backup.
