# Pharmacy Management System — the manual

This is the complete description of the pharmacy program in `ahmgomaa/pharmacy-management-system`:
what it is, how it is built, what every table and every screen does, how the money moves, what the
API answers, how to run it, and what is honestly not finished.

It is written so a reader who knows basic C# and has never seen .NET desktop code can follow it, and
so another agent can pick the repository up without asking a question first.

## Which version this describes

Everything here was read from the code at commit **`2272844`** (branch `main`, merged 24 December 2026 at
23:28 Cairo time, commit message `Merge work: the administration lists name their refusal test`), except
where a chapter says otherwise.

Chapters 1, 4, 5, 7, 8 and this page were re-read at that commit. Chapter 6 carries a note saying it is
held until the API's fate is decided, and chapters 2 and 3 still carry the commit they were written at
(`486a7a8`): the layers and tables they describe are the ones that commit had, and neither has been
re-read line by line since.

The repository is under active change. If you are reading this later, check the commit before trusting a
line:

```bash
git log -1 --format='%H %ad %s'
```

Where the code and the older pages in `docs/` disagree, this manual follows the code and says so
(see [08-status-and-gaps.md](08-status-and-gaps.md), "Where the repository contradicts itself").

## The short version

- It is a **Windows pharmacy point-of-sale and management program** for one Egyptian pharmacy: a
  till, a stock ledger, purchasing, prescriptions and a controlled-drug register, shifts and cash,
  expenses and supplier payments, and a small set of reports. Arabic and English, offline, on the
  pharmacy's own PC.
- It is **.NET 10**: a WPF desktop program, an ASP.NET Core HTTP API, EF Core over PostgreSQL 16,
  and one 93-table database.
- The desktop **reads and writes its own database**: every screen goes through a repository class to the
  PostgreSQL on the same machine, so the copy the installer leaves behind is a whole program, not half of
  one. The API remains as a fallback and for two writes, and whether it stays is undecided.
- **Every screen works on an installed machine**: the till, returns, receiving, shifts, cash, counts,
  expiry and import, and the management side too — customers, prescriptions, reports, supplier payments,
  delivery, basic data, backup, the audit log and the day close. The exceptions are two writes: the
  setting value on Settings, and **Dispense refill** on the patient card.

## Read in this order

| File | What it answers |
| --- | --- |
| [01-what-it-is.md](01-what-it-is.md) | What the program does, who uses it, what the layers are for, how a click reaches the database. |
| [02-the-framework.md](02-the-framework.md) | .NET, WPF, XAML, MVVM, EF Core, dependency injection — explained from zero, using this repository's own code. |
| [03-database.md](03-database.md) | Every table, its purpose, its keys and its relationships; migrations, grants, the reconciliation query, the seeds. |
| [04-screens.md](04-screens.md) | Every screen: what it does, what the pharmacist clicks, what it writes, and whether it is finished. |
| [05-money.md](05-money.md) | Sale, return, delivery, supplier payment, expense, customer receipt, goods receipt — and the journal entry each one posts, or does not. |
| [06-api.md](06-api.md) | Every endpoint, its permission and its errors — held as written until the API's fate is decided. |
| [07-running-it.md](07-running-it.md) | The installer, the portable folder, the single-exe experiment — what each needs and which works today. |
| [08-status-and-gaps.md](08-status-and-gaps.md) | What is done, what is not, the known defects, and how to check any claim in this manual yourself. |

## Vocabulary used throughout

| Word | Meaning here |
| --- | --- |
| **in-process** | The desktop program talks to PostgreSQL itself, through a repository class, with no HTTP in between. |
| **server path** | The screen calls the ASP.NET Core API, which talks to the same PostgreSQL. |
| **repository** | A class that runs the SQL for one thing (`EfSaleWriteRepository`, `EfShiftRepository`). |
| **gateway** | A desktop-side adapter that decides whether to use the database in-process or the API (`SaleGateway`). |
| **screen** | One registered view plus its view model, opened from the menu. |
| **permission** | A string such as `sales.refund`, granted through roles; the API enforces it with an attribute, the in-process path with a query. |
| **movement** | A row in `stock_movements` or `cash_movements`: the append-only record of stock or money that moved. |
| **journal entry** | A balanced double-entry row in `journal_entries` with its `journal_lines`. |
| **EGP** | Egyptian pounds. Every money column is `NUMERIC(18,2)` in EGP. |

## Conventions

- Amounts are EGP and tax-inclusive on the shelf price; dates are `TIMESTAMPTZ` (UTC) or `DATE`;
  identifiers are UUIDs; receipt numbers look like `INV-2026-000123`.
- "Works" in this manual means: the code path exists, writes the tables it says it writes, and
  something in CI or a test exercises it. Where that is not true, the file says so.
