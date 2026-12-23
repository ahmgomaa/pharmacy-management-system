# Moving the desktop off the API

The desktop talks to PostgreSQL directly. The API stays in the tree until the last screen moves,
and `ApiClient` stays as the thin adapter for the screens that have not moved yet.

## The fallback probe is temporary

`SaleGateway` asks the database whether it answers before using it, and falls back to the HTTP
client when it does not. That is what keeps the till working while the conversion is half done.

It cannot ship. A pharmacy with a misconfigured connection string would get a program that half
works against a server that no longer exists, and the failure would read as a confusing screen
instead of "the database is not reachable".

So:

1. When sale and receiving are both converted, the probe and the fallback go. The screen then says
   plainly that it cannot reach the database, with the host and database it tried.
2. Until then, a fallback must be visible: `SaleGateway.UnavailableReason` carries the reason and
   the till puts it on the status line. Nothing falls back silently.

## Where things live

- `Pharmacy.Desktop.Core/Data/PharmacyDatabase.cs` - one context per unit of work from a connection string.
- `Pharmacy.Desktop.Core/Data/SessionContext.cs` - user, branch, shift; filled at sign-in and when a shift opens.
- `Pharmacy.Desktop.Core/Data/DatabaseConnection.cs` - the connection string: environment variable, then the terminal's settings file, then a local default.
- `Pharmacy.Application/Abstractions/` - the repository interfaces, so the API can keep using them while it exists.
- `Pharmacy.Infrastructure/Persistence/Ef*Repository.cs` - the implementations over `PmsDbContext`.

## Order

Sale and receiving first, then the screen queue on top of the in-process path rather than on the
HTTP client that is about to disappear.

## Captures must never wait for a person

A capture path that opens a modal dialog (`ShowDialog`) never returns in a headless run: the run
sits until the step ceiling and reads as a hung screen. The customers screen hit this and cost two
agents forty minutes.

- The harness gives every screen thirty seconds and fails it by name when it runs over, instead of
  the whole run dying at a round number.
- A screen whose view model opens a dialog for the cashier needs a public step the harness can call
  directly (`ApplyCustomer`, for example). The cashier keeps the dialog; the capture takes the short path.

## Differential tests while both paths exist

The sale write is being ported from `SalesController.Create`, roughly four hundred lines written by
someone else. The only reliable specification for what it does is what it currently does, so while
both paths exist a test runs the same sale twice against two identical databases - once through the
controller, once through the new repository - and compares the rows: stock per batch, payments, the
cash session totals, the credit receivable, the prescription dispensing and the invoice number.
Anything that differs is a defect in the port, and the test names the field.

This is scaffolding. When the API is deleted these tests go with it; they are not a permanent part
of the suite and nobody should wonder later why they exist.

## What changed when the customers screen moved

Two behaviours differ from the API controller, on purpose:

1. **A new customer can be created inactive.** The controller's INSERT always wrote `is_active = TRUE`
   and ignored the request's flag; the in-process path honours it, and an omitted flag still means
   active. A screen that saves an inactive customer now gets one.
2. **A customer receipt carries a request id.** The API and the in-process path both store it on the
   payment, unique per branch, and a retry with the same id returns the receipt already written instead
   of taking the money twice. A unique index over the receipt's shape was tried and dropped by migration
   010: the same customer paying the same amount twice in one shift is ordinary, and the index refused
   the second payment. The request id carries the retry; a caller that sends none has no duplicate guard
   beyond the number sequence.
