# Moving the desktop off the API

The desktop talks to PostgreSQL directly. The API stays in the tree until the last screen moves,
and `ApiClient` stays as the thin adapter for the screens that have not moved yet.

## The fallback was never photographed

Worth writing down so nobody reads the frame count as proof: no capture has ever exercised the gateway fallback.
Both capture workflows give the desktop a database (`ConnectionStrings__Pms`), and the with-server capture points
`PMS_API_URL` at `http://127.0.0.1:1/` - a closed port. Every frame therefore took the in-process path, and the
"ask the server when the database does not answer" branches were dead in all of them. A hundred and thirteen green
frames said nothing about whether that path worked.

That is why the fallbacks are being removed one gateway at a time, each with a sentence the screen shows instead -
what it tried, which database, and what to do - and a test that holds the sentence rather than the absence of a
call. The till, receiving, the sales return, the stock count, the prescriptions, the patient card, the reports,
the expiry screen, the shift and cash screens, the administration screen and the item import are done: each
screen's reads and writes live behind one store, repository or gateway, so no screen has a second path and the
tests drive the same seam the program does. The admin screen's setting writes stay as they are, by the owner's
earlier decision, and are listed in the checklist.

The item import was the last server path in the desktop: the screen already imported in process through
`LocalItemImportGateway` (the same classifier and writer the API endpoint and the command-line importer use), and
the HTTP gateway beside it is gone. A test holds the failure that matters - the same file imported twice adds
nothing the second time.

The sales return was the screen where the dead fallback hurt most: the lookup that finds the sale behind a receipt
was a server call, so on an installed machine the pharmacist typed the number in front of the customer and got
nothing. It reads the terminal's own `sales`, `sale_items` and `sale_payments` now, through the same repository that
takes the return.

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

## The expense defects the API and the in-process path both carried

The expenses screen moved in process and carried five defects from the controller it replaced. All
five are fixed in both paths, because the controller stays until it is deleted and a defect left in
one is a defect waiting to be found again:

1. **A correction posts the books.** The API controller's `PUT` moved the drawer and wrote no journal
   entry, so from the first correction on the books and the drawer disagreed. The journal is
   append-only like the cash ledger: a correction reverses the old entry and posts the corrected one,
   in the same transaction as the drawer movement. A correction that changes nothing posts nothing.
2. **A retried expense is booked once.** The expense id was minted per press, so a lost response and
   a second press wrote a second expense, movement and entry. The client mints one request id per
   dialog and sends it with every press; migration 011 stores it on the expense and makes it unique
   per branch, and a retry answers with the expense already written. Two presses racing on the same
   id are refused by the index and answered with the first.
3. **Cash with no open shift is refused.** Both paths fell back to the branch's first drawer and
   booked cash against a drawer with no session, which the close cannot count. Both now answer
   `NO_OPEN_SHIFT` with 409, the code the customer receipt already uses.
4. **The row version is in the UPDATE.** Both paths compared the version in memory and then wrote
   without it, so a save landing between the read and the write won silently. The version is now in
   the `WHERE`, and a statement that hits no row is a `STALE_ROW` refusal.
5. **A correction keeps its date.** The date was mandatory on a correction and written straight
   through, so an omitted date wrote a default over a good expense. The date is optional on a
   correction: omitted, the date the expense already has stays.

`FakeExpenses` in the unit tests carries a journal, the correction arithmetic, `NO_OPEN_SHIFT` and a
stored-row version guard, so a screen test can catch these again. It does not enforce the permission,
the audit line, the category's account lookup or the per-branch number, and its doc comment says so.

## What changed when the orders screen's write moved

Raising a purchase order is now written in process, in `EfPurchaseOrderWriteRepository`, and the orders
screen no longer falls back to a server for it. The rules came across from `PurchasingController.CreateOrder`
unchanged: a signed-in user and a branch, the `purchases.create` permission asked of the roles table at the
moment of the write, at least one line, a supplier that exists or the first active one, a positive quantity
and a cost that is not negative on every line, and a product whose base unit exists. The order and its lines
go in in one transaction, and an audit line records who raised it.

An order moves nothing: no stock, no drawer, no journal entry. That is why it is safe to convert before the
deliveries that follow it, and the integration test asserts the absence rather than taking it on trust - no
journal entry carries the order's id and no delivery is booked against its number.

Two behaviours differ from the controller, on purpose:

1. **A terminal with no database refuses the order.** The controller's path needed a server; the screen now
   says nothing was written instead of raising an order where this shop cannot read it.
2. **The order date is the terminal's working date.** The controller wrote the default the column carries;
   the in-process path writes `CairoTime.Today`, so an order raised after midnight at the counter lands on
   the day the pharmacy is working, not the day the server happens to think it is.

`FakePurchaseOrders` in the unit tests carries the same refusals and names what it does not enforce: the
audit line and the per-branch order number.

## The status line's colour is decided in one place, and now nothing skips it

`StatusTone` lives on the base view model and defaults to Refusal, which is the safe direction: a message
nobody classified keeps the red it always had. The cost of that default showed up in the orders frame -
"Purchase order saved: PO-20261223-C8BE32" was drawn in the refusal colour, because the screen set the
message and never set the tone.

The fix is not the three screens that were visibly wrong. Every screen that writes a status line now names
its tone at the point it writes it - Saved for a write that landed, Warned for one the pharmacist should
look at, Info for a count or a note - and every view paints the line from the tone instead of from a brush
of its own. Thirteen screens that only ever report refusals say so once, in the file, with the comment
`status-tone: refusals only`, so the statement is explicit rather than implied by silence.

Two tests walk the sources and fail the build rather than trusting a sweep:

- `Every_screen_that_writes_a_status_line_names_its_tone` fails naming any view model under
  `Pharmacy.Desktop.Core` that writes a `StatusMessage` and neither names a tone nor declares the
  refusals-only comment. A screen added tomorrow cannot inherit the silent red.
- `Every_view_that_shows_a_status_line_paints_it_by_its_tone` fails naming any XAML element bound to
  `StatusMessage` whose `Foreground` is not `StatusToneToBrush`, including a hardcoded hex colour, which is
  what four views had.

## What changed when the supplier payment moved

Paying a supplier is now booked in process, in `EfSupplierPaymentsRepository.CreateAsync`, and the screen no
longer asks a server for it. The rules came across from `SupplierPaymentsController.Create` unchanged: a
signed-in user and a branch, `finance.manage_payments` asked of the roles table at the moment of the write,
cash, InstaPay or wallet and nothing else, an amount above zero, a supplier that exists, and for cash a drawer
that belongs to the branch and an open shift - a cash payment with no open shift is refused with
`NO_OPEN_SHIFT`, because a drawer nobody counted cannot reconcile.

What it writes, in one transaction: the payment row, the drawer movement for cash (which belongs to the shift
so the close counts it), a credit on the supplier's ledger with the balance after it, the entry in the books
(accounts payable debited, the drawer or the bank credited) and an audit line. It answers with the payment and
what the supplier is owed afterwards, which is the same figure the balances list shows.

A terminal with no database of its own refuses with `NO_DATABASE` rather than posting the payment to a server:
money that leaves a drawer this shop cannot read cannot be counted at closing.

### The supplier's ledger had the payment on the wrong side

Copying the controller's payment showed the ledger row it writes is inconsistent with itself: a payment was
recorded as a **credit** of the amount with a `balance_after` that had **subtracted** it. The convention is set
by the receipts - a delivery credits the supplier and raises what is owed, a return debits it and lowers it -
so a payment belongs on the debit side, and `sum(credit - debit)`, which every later document reads to compute
the balance before it, was inflated by every payment ever taken.

Both paths now debit the payment, and the integration test asserts the row's own arithmetic: the debit is the
amount, the credit is zero, and `balance_after` equals the ledger's running balance after it.
