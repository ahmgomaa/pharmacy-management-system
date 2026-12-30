# UI specification

This is the design authority for the desktop client. Every colour, font, metric and control style lives in one file, `src/Pharmacy.Desktop/Themes/Classic.xaml`; screens carry layout only. If something on a screen disagrees with this page, the page wins.

The look is Material 3 (Material You) on a dense counter layout: Material colour roles, shape and type, but the row heights, paddings and positions of a till application.

## 1. Foundations

### Colour roles

Light scheme, generated from one blue seed. Each role is a brush in the theme file.

| Role | Hex | Used for |
| --- | --- | --- |
| primary | `#2563EB` | Primary action, focus ring, active menu item, selected tab |
| on-primary | `#FFFFFF` | Text on primary |
| primary-container | `#DCE6FF` | Selected grid row tint, menu highlight |
| on-primary-container | `#001A43` | Text on primary-container |
| surface | `#F4F6F8` | Window background |
| surface-container-low | `#F1F4F9` | Tonal buttons, icon rail |
| surface-container | `#EAEEF5` | Grid header row |
| surface-container-high | `#E3E8F0` | Raised containers, group frames |
| on-surface | `#1A1C1E` | Body text |
| on-surface-variant | `#5A6070` | Captions, labels, header captions |
| outline | `#8A90A0` | Strong separators |
| outline-variant | `#E3E7ED` | Panel and grid borders |
| field-border | `#D5DAE1` | Input borders |
| error | `#BA1A1A` | Error text and flags |
| online | `#1B8A3A` | Connection dot |

Selection is `#E8F0FE` with `on-surface` text; hover is `#F7F9FC`. Grid lines are `#EEF1F5`.

### Type

Google Sans, bundled with the application (`Assets/Fonts/GoogleSans.ttf`, SIL Open Font License 1.1, licence text beside it). Fallbacks are Segoe UI then Noto Sans. Weights used: 400, 500, 700.

| Token | Size | Weight | Used for |
| --- | --- | --- | --- |
| label-small | 11 | 400 | Grid cells, captions, labels, status strip |
| body-small | 12 | 400 | Body text, buttons, fields |
| body-medium | 13 | 400 | Totals values |
| title-small | 14 | 500 | Panel headings, invoice title |
| headline-small | 20 | 500 | Screen titles |

The Net figure in a totals strip is 13 semibold and darker than its neighbours.

### Spacing and shape

Spacing scale: 2, 4, 6, 8, 12, 16. Panel padding 6. Field padding 6,3. Button padding 12,3.

| Element | Radius |
| --- | --- |
| Panels, cards, menus | 12 |
| Inputs, combos | 8 |
| Buttons, chips | pill |
| Badges, menu item highlight | 4 |

### Elevation

Material tonal elevation: a higher surface role rather than a shadow. The only shadows are one soft drop shadow under menus and dialogs.

### Icons

The icon rails use text glyphs today (📄 new, 💾 save, 🖨 print, 🔍 add item, ✖ remove, 📌 hold, ↩ restore, ⏻ exit). Replacing them with Material Symbols is a planned change; the rail geometry will not change when it happens.

## 2. Components and their states

Every component is styled in the theme file. A screen never sets colours or fonts itself.

**Filled button** (primary action): primary background, on-primary text. Hover 8% white state layer, pressed 16%, focus 2px primary ring, disabled 40% opacity. Example: Save.

**Tonal button** (default action): surface-container-low background, 1px outline-variant border, on-surface text. Same state layers, black at 6% and 12%. Example: Clear all, Gridview.

**Text button** (cancel, dismiss): transparent background, primary text, primary state layer. Example: Cancel in a dialog.

**Icon button**: 32x32, transparent, 4px radius, tonal state layer, tooltip required.

**Text field**: white, 1px field-border, 8px radius, label-small label above or leading. Focus: 2px primary border. Disabled: surface-container-low fill, on-surface-variant text. Error: 1px error border and an error message in label-small under the field. Read-only fields look like fields but take no focus.

**Combo box**: same outline as a text field, chevron on the trailing edge, menu of items on the surface with 12px radius and a shadow.

**Checkbox and radio**: 18px, 2px outline, primary fill when checked, 8px focus ring. A radio group is laid out in one row with 12px between items.

**Tab strip**: tabs on the surface, active tab primary text with a 2px primary underline, inactive on-surface-variant, 32px tall.

**Data grid**: header row surface-container with label-small on-surface-variant captions and a 1px bottom border, 24px tall. Rows 22px, no vertical grid lines, one 1px horizontal separator per row, white background, no striping. Hover #F7F9FC, selected #E8F0FE with on-surface text. Cells 4px horizontal padding; numbers right aligned in a left-to-right run; dates `yyyy-MM-dd`. Empty state: one centred line of on-surface-variant text inside the grid area.

**Totals strip cell**: label-small label on surface-container, value in a white cell with 1px outline-variant border, 4px radius, value right aligned.

**Status bar item**: label-small, on-surface-variant label then on-surface value, separated by a 1px outline-variant divider.

**Dialog**: surface, 12px radius, headline-small title, 24px padding, actions right aligned with the primary action last, one soft shadow, modal.

**Message and alert**: inline, never a popup. Errors are error-coloured label-small text in the action row, replaced by the next action. A destructive action asks for confirmation in a dialog naming the record and the consequence.

## 3. Screens

Each screen uses the same four regions: header block, main grid, totals strip, action row, plus the icon rail on the left where the reference has one. Built means it is wired into the shell and has a screenshot from the Windows run.

### 1. Login and lock: built
Purpose: sign in. Regions: a single card, no grid. Fields: username, password, register (the terminal's tills, the first chosen, hidden when the copy has none to read), server address (read-only). Buttons: Sign in. Refuses: nothing; a failed sign-in shows the server's message inline. Quick-PIN unlock is not built.

### 2. Sale (Point of sale): built
Purpose: sell, take payment, print. Header: Invoice No, Date, Time, Box, Notes, Receiver, Supplier (empty, no model), User, Customer, general search, and the invoice-type segmented group (Cash, InstaPay, Wallet, Credit; Credit is enabled once a customer is picked). Grid columns in order: Bar Code, Item Name, Unit, Expiry, Qty, Sale price, Balance, Total. Balance is real on-hand across the item's active batches, read-only, red at zero. Totals strip: Count, Gross, After discount, Disc %, Disc Value, Rounding, Net, Available. Action row: Pay (F9) as the primary control, Save as the secondary that posts the invoice without payment, Clear all, Gridview, Suspended (F8), Exit, plus tendered and change. The dead Package and Kobon buttons are removed. Rail: New, Save, Print, Add item, Remove item, Held invoices, Restore invoices, Exit. Refuses: paying an empty sale, selling a batch past expiry, selling more than the batch holds, a prescription-only item without a prescription, and a tender the till does not accept (only cash, InstaPay, wallet and credit).

### 3. Product search: built, inside Sale
Purpose: find an item and add it. F2 focuses the search, Enter searches, double-click adds the earliest-expiring sellable batch. Gridview returns the cursor here.

### 4. Return against a receipt: built
Purpose: return items. Header: receipt number and the sale summary. Grid: item, sold, return quantity, restock flag, refund. Totals: refund. Actions: Post (F9), Clear, All restock, None restock. Refuses: a quantity above what was sold, a receipt that does not exist, and a refund method the till does not take (cash, InstaPay, wallet and credit only; a card or Visa refund is refused).

**Sales returns list:** the same menu opens the returns over a date range. Header: from, to and the invoice number. Grid: return number, invoice, date, item count, reason, refund method, user, total. Totals: returns, items, total refunded. Actions: Open (F4, or Enter on the row), Refresh (F5), with F2 moving the cursor to the invoice filter. Opening a return shows its returned items, their quantities and refunds, the restock flag, the reason and who posted it, in a dialog that closes on Esc.

### 5. Shift: built
Purpose: open, move cash, close. Regions: header with the status, when it opened and who opened it, a tender panel, the cash movement grid, the open panel and the close panel. The tender panel lists what the till took in cash, InstaPay, wallet and credit; the movement grid lists every pay-in, pay-out and expense with its reason and the person who moved it. Totals strip: opening float, sales, expenses, paid in, paid out, expected cash, counted cash and variance. While the shift is open the expected cash is the live figure the server derives (float plus cash takings plus the movements); after closing it is the figure the close stored. Actions: Refresh (F5), Open, Record movement, Close (F9). Refuses: a negative amount, a movement without a reason or an amount, closing a closed shift.

**Expenses:** add, edit and list expenses by category and date. Grid: number, date, category, description, source, user, amount. Totals: expenses, the cash ones, the total. Actions: New (F3), Edit (F4), Refresh (F5). The card takes the category, description, amount, date, how it was paid (cash, InstaPay or wallet, never a card) and, for cash, the drawer or safe it left. A cash expense comes off the open shift's expected cash; an edit corrects the drawer by the difference.

**Cash movements:** the open shift's movements with their kind, reason, drawer and the person who moved them, a row to record a pay-in, pay-out or expense, and totals for paid in, paid out and the net. Actions: Refresh (F5), Record movement (F9).

### 6. Goods receiving / purchase invoice: built
Purpose: receive stock. Header: Serial, Invoice No, Store, Pharmacy, Supplier (disabled, defaults server-side), Supplier for the pharmacy (empty, no model), Invoice date, Notes, search. Settlement block: Discount value, Extra tax %, Total, Balances (disabled), Supplier balance (empty). Grid: Code, Item Name, Unit, Qty, Expiry, Bonus, Current balance, Sale price, Cost. Footer: items count, barcode quantity, total. Actions: Save (F9), New invoice, Close. Refuses: a line without a batch number or with a quantity of zero.

### 7. Orders and suppliers: built
Purpose: purchase orders, supplier returns, balances. Tabs: a new order with its lines, an existing order with its receiving, supplier returns, supplier balances, and reorder suggestions. The reorder tab groups the items under their minimum by the supplier who last supplied them; the left grid is the suppliers with their item count, units and value, the right grid the suggested lines with available, minimum, the daily rate, days of stock left, an editable suggested quantity, the pack size, the last cost and the reason. The primary action (F9) raises one purchase order for the selected supplier with the quantities as edited, then re-reads the suggestions so the group just ordered leaves the list. Header: the date window and the filters. Actions: post the order, receive it, post the return.

### 7b. Supplier balances and payments: built
Purpose: see what is owed and pay it. Header: search, the date range and Show. Main: the supplier grid (code, name, purchased, paid, owed) above the selected supplier's payments (number, date, method, source, reference, who recorded it, amount), and a card on the right that takes the amount, how it was paid (cash, InstaPay or wallet, never a card), the drawer or safe for cash, and a reference. Totals: suppliers, purchased, paid, total owed. Actions: Record payment (F9), Refresh (F5), F2 to the search. Refuses: no supplier chosen, an amount that is not positive, a method the till does not pay with, and a cash payment with no open shift.

### 8. Products and batches: partly built
The catalogue grid lists products with prices and flags. Creating and editing products, the batch list and the consumption column are API-only today.

### 8. Products and batches: built
Purpose: find an item, see what it sells, read its batches and fix its details. Header block with the title and a search field (F2). Catalogue columns: code, English name, Arabic name, on hand, sold 30d, per day 30d, sold 90d, per day 90d, last sale, all read from the consumption route so the windows are computed from sale lines net of returns. The batch panel under it lists the selected item's batches with batch number, expiry, on hand, cost and status, plus the newest price change, a reason field and Quarantine (F7). Totals strip: items, on hand, sold 30d, sold 90d. Action row: Edit (F4), Sort (F3), Refresh (F5). Double click or Enter opens the edit dialog, which reads the server's copy, writes it back with the row version it opened with, and reports a stale version or a price change without a reason inline. A quarantined or recalled batch shows in error colour and cannot be blocked twice; release is not available yet, and the tooltip says so.

### 9. Stock count: built
Purpose: count and post differences. Header: count number, status, scope, date, item search, and the number of the count this one recounts. Grid: code, item, batch, expiry, system qty, counted qty, difference, reason. Totals: lines, system total, counted total, net difference, variances. Actions: Start count (F9), Post count, Approve (F9), Recount variances, New count, Refresh (F5), Exit; rail with new, start, post, approve, recount, add item, remove item, exit. Refuses: an empty sheet, a negative counted quantity, posting a difference without naming an approver, approving your own count, a second post.

The reason column is optional and never blocks anything: a line with a difference and no reason shows "No reason given" in italic until someone types one, including on a count opened from the history, where the reason reads back beside the difference.

History opens a panel over the sheet rather than a second screen: From and To as yyyy-MM-dd, a status combo (any, counting, pending approval, posted, cancelled), a search box over the scope and the count number, the list, and Open. Each row shows the count number, when it was made, its status, scope, lines, variances, net difference, who counted it and who approved it. A date that will not parse is reported on the screen instead of being sent as a search with no results. Opening a row loads that count onto the same sheet read-only, where posting and editing are already refused, so a past count can never move stock.

A count that found any difference never applies itself: posting it parks it as Pending approval for the named approver, and Approve applies the differences. A count with no difference posts straight through. Recount variances keeps the differing lines only and starts a new count linked to the original; approving the recount closes the original as superseded, so the two can never both move stock.

### 10. Dashboard: built
Purpose: what needs attention before the counter opens. Regions: header with the working date and the last refresh, a 2x2 block of panels (batches expiring inside 90 days with days left, items at or under minimum stock with the shortfall, the last seven days of sales, rejected and dead-lettered integration messages), the totals strip (expiring, below minimum, today's receipts, today's money, failed messages) and the action row. F5 refreshes every panel; a panel that fails says so in the action row and leaves the others on screen.

### 11. Prescriptions and register: built
Purpose: record, dispense and review prescriptions, and read the controlled register. Two tabs: prescriptions (record against a customer with its items in a dialog, list with validity and status, the selected prescription's prescribed, dispensed and remaining quantities, dispense a receipt with F9) and the append-only controlled register (sequence, date and time, medicine, class, quantity, batch, patient, prescriber and licence, pharmacist, prescription and invoice).
### 12. Customers and delivery: built, list and edit dialog
The customer list searches by name, code or mobile and the edit dialog is a tabbed card (general, discounts, contracts, extra data) saving through the customers API with a row-version guard. Delivery status and the remaining tabs are not built.
### 13. Reports: built
Purpose: read the named reports. Regions: header with the date range (yyyy-MM-dd, `from` and `to`) and Run, a tab strip with one tab per report (sales summary, stock on hand, profit), a grid and its own totals strip inside each tab, and the action row. Stock on hand is a snapshot and ignores the range. The profit tab's net figure uses the Net cell style.
### 14. Integration queue: dropped
The application is fully local: nothing is queued or sent to an authority.
APIs exist.
### 15. Admin: not built
User, role and setting APIs exist from the previous phase.

### 16. Expiry management: built
Purpose: deal with stock before it expires. Regions: a header block with the title, the 90 day summary (batches and money at risk), the reason field and Refresh (F5); three horizon cards for the next 30, 31 to 60 and 61 to 90 days; a status line that reports what the last action did. Each card carries its own total value at risk and its own grid, sorted by days left ascending, with columns Item, Batch, Expiry date, Days left, On hand, Cost value and Status. Cost value is unit cost times on hand, and the card total is the sum of those rows; a batch sits in exactly one card, so the header total never counts a batch twice.

Actions, per card and on the selected row: Quarantine and Release (whichever fits the row's status), Supplier return (draft) and Count this batch. Quarantine and Release need inventory.adjust and Supplier return needs purchases.create; a user without a permission does not see the button, and the API refuses the call anyway. A supplier return is written as a draft and the status line says no stock has left yet, because posting it is what moves stock and that happens on the supplier returns screen. Count this batch opens the stock count screen with that single batch on the sheet, so counts keep one flow. Batches already past their expiry but still in stock appear in the 30 day card with a negative days left rather than being hidden.

## 4. Rules

**Density that must not change**: grid row 22, grid header 24, tab strip 32, panel padding 6, field padding 6,3, button padding 12,3, status strip 24. These were set against the reference and keep roughly forty rows visible on a 1024x768 counter screen.

**Numbers** are right aligned in a left-to-right run even in an Arabic layout, so decimal points line up. Money is `EGP 0.00`. Quantities show up to three decimals with trailing zeros dropped. Dates are `yyyy-MM-dd`; timestamps `yyyy-MM-dd HH:mm`.

**Errors** surface in the action row in error colour, in the user's language, and are replaced by the next action. A field-level error also marks its field. Nothing is reported by a modal popup.

**Destructive actions** (void a sale, remove a line, recall a batch) name the record and the consequence and need an explicit confirm; nothing destructive is one click away with no undo.

**Keyboard map** on the sale screen and every screen built on the same template: F2 search, F3 customer, F4 discount, F6 alternatives, F8 hold or suspend, F9 pay or save, Esc remove the selected line. F5 refreshes a screen that reads server state. A button and its key call the same code path, so they cannot drift.

## 5. Deliberately not Material

The grid is dense on purpose: 22px rows, thin separators, no vertical lines, no zebra striping, no card-per-row, no generous padding. It is a till: a cashier reads forty rows at a glance and works at keyboard speed. Do not "fix" it into a roomy Material list. The same applies to the totals strip, which is a single line of small cells rather than Material chips, and to the icon rail, which is a fixed narrow column rather than a navigation drawer.

## 6. Sale screen: entry grid and colour

### Invoice type: segmented button group

The tender group (Cash, InstaPay, Wallet, Credit) renders as one Material 3 segmented
button group: connected segments sharing a single outline, the selected segment filled with
the primary colour and white text, the others outlined on a transparent surface. Left and
right arrow keys move the selection. Discount stays invoice level only.

### Entry grid (POS behaviour)

The cart is a fixed-height entry grid of 14 rows, of which the trailing empty rows are always
present so the operator can type straight into the next line.

| Column | Width | Behaviour |
| --- | --- | --- |
| Bar Code | 96 | Editable. Type a barcode or a custom code and press Enter to look the item up and fill the row. Unknown codes report inline in the row ("Code not found"). |
| Item Name | * | Read only, filled by the lookup. |
| Unit | 60 | Read only. |
| Expiry | 84 | Read only, earliest expiry of the allocated batches. |
| Qty | 62 | Editable. Editing the quantity reallocates batches and recomputes Balance and Total. |
| Sale price | 76 | Read only, from the price list. |
| Balance | 68 | Read only, live on-hand after this line. |
| Total | 84 | Read only, qty x sale price. |

Keys: Enter on the code column commits the row and moves to the next empty row; Enter on the
quantity column commits and moves down; Delete clears the focused line; arrow keys move
between cells; F2 opens the search panel. The selected row uses primary-container with
on-primary-container text.

### Colour

One hue family, seeded from `#2563EB`. The tonal set is generated from that single seed, so
every surface tint and container shade derives from the same hue: primary header band with
the menu bar on it, primary-container and secondary-container surfaces, rail icons and
primary buttons in primary, secondary actions in secondary-container, semantic status chips
(green in stock, amber low, red out, blue information), and primary-container for the
selected grid row.
