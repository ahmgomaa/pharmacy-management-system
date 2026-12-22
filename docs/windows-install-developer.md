# The Windows install: what is behind it

This is the page for whoever works on the installer, not the page a pharmacy follows. The pharmacy's copy is
[windows-install.md](windows-install.md), and it deliberately ends at "where everything lands" - a person
installing a till should never read a paragraph about a CI artifact and think there is something for them to do.

## The files

| File | What it does |
| --- | --- |
| `scripts/windows/install-pharmacy.cmd` | Raises itself to administrator and calls the script |
| `scripts/windows/install-pharmacy.ps1` | The install: `-Import`, `-Backup`, `-Restore`, `-InstallRoot`, `-PostgresPort`, `-PostgresSource download` |
| `scripts/windows/import-stock.cmd` | Imports an item file with no screen, for a file too large for the screen |
| `scripts/windows/backup-pharmacy.cmd` | Writes a `pg_dump` into `backups\` and keeps the last 30 |
| `scripts/windows/restore-pharmacy.cmd` | Restores one dump in a single transaction, then re-applies the app role's grants |
| `scripts/windows/launch-pharmacy.cmd` | Opens the program; passes `--screenshots <dir>` through, which is how CI captures |
| `tools/Pharmacy.Admin` | Sets the first admin password, and resets it later |
| `tools/Pharmacy.Importer` | The command-line item import, on the same classifier and writer as the screen |

## What the proof is

`.github/workflows/windows-clean-install.yml` runs on a `windows-2022` runner that starts with nothing:

- Job 1 uses the PostgreSQL already on the runner; job 2 passes `-PostgresSource download` so the download
  path a pharmacy PC takes is exercised too.
- The install runs, then runs a second time to prove it is idempotent.
- The program is then opened with `--screenshots`, and the capture is the proof, not a side effect:
  `01-login-en.png` is the sign-in screen, and the harness signs in with the password the installer set, on the
  database the install created; `03-import-en.png` is Inventory -> Import items from a file, opened from the
  menu item and writing the rows; `04-sale-en.png` is the till after that, with the imported stock on it.
- `PMS_API_URL` points at a closed port on purpose. Any screen that still needs a server renders empty and the
  run goes red, which is what caught sign-in and the import screen both being HTTP-only.
- The job then reads the database with `psql` for the counts (medicines, batches, pieces, sales, sign-ins) and
  keeps the till picture at `docs/install-proof/`.
- Job 2 backs up, deletes a barcode, restores, and checks the app role can read the restored tables and still
  cannot delete from `audit_logs`.

The artifact is `windows-clean-install` (screenshots, sidecars, install log). A failed screen writes a sidecar
next to its frame and the step fails by name, so a blank frame cannot pass as a green job.

A new screen is not proved until it is in that list. `ScreenshotHarness` walks a fixed list of screens, so one
nobody added there is never photographed and no run goes red about it; add its capture step in the same commit
as the screen.

## Where the program's own paths are

- Sign-in: `Pharmacy.Desktop.Core/Data/LocalSignIn.cs` runs the API's `LoginHandler` over the terminal's own
  database, with the same Argon2id hasher and the same lockout, disabled-account and login-event rules. The
  HTTP path stays in `LoginViewModel` for a pharmacy that runs a server, and is skipped entirely when no API
  address was configured (`AppHost.ServerConfigured`).
- Import: `Pharmacy.Desktop.Core/Data/ItemImportGateway.cs`. The local gateway reads the file, classifies it
  with `Pharmacy.Application/Import/ItemImportPreview.cs` (the same call the API endpoint makes) and writes
  through `EfItemImportWriter`, which owns the transaction and the offset. The screen is
  `Pharmacy.Desktop/Views/ProductImportView.xaml`, registered as `catalog.import` and reachable at
  Inventory -> Import items from a file (`menu.importItems` in `Loc.cs`). The window
  (`ProductImportWindow`) hosts the same control for dialog callers.

## Migrations

`database/migrations/*.sql` are applied by the installer after the schema, in filename order, every run, and a
file that errors fails the step. They are idempotent by construction. Migration `001_widen_item_text_columns.sql`
is the one that matters for a real catalogue: without it, 105 of the owner's rows are rejected on length.
