# Screen status

The fifteen screens of section 11 of the design document, plus the expiry screen built on top of them, and where each one stands. A screen is only marked built when it is wired into the shell and has a screenshot from the Windows run.

| # | Screen | Status | What it does |
| --- | --- | --- | --- |
| 1 | Login and lock | Built | Sign in against the API, keeps the token for the session, shows the server address and reports an unreachable server. The quick-PIN unlock is not built yet. |
| 2 | Sale | Built | Header with invoice number, date, time, drawer, notes, receiver, supplier and user; a POS entry grid with fixed empty rows, the code column first, and bar code, item name, unit, expiry, quantity, sale price, balance and total per line; a totals strip with count, subtotal, discount percent, discount, extra tax and net. Invoice type is a Material 3 segmented group and the tender is cash, InstaPay, wallet or credit, with credit disabled until a customer is picked. Pay is the primary action (F9) and Save posts the invoice without payment. F2 search, F3 customer, F4 discount, F6 alternatives, F8 hold, Delete clears a line, Enter on the code column looks the item up and drops to the next row. Picks the earliest-expiring sellable batch, prices on the server, takes the tender with tendered and change, and prints the receipt. |
| 3 | Product search | Built, inside the Sale screen | The F2 search panel of the Sale screen searches name, code and generic and adds a line with its batch. Gridview puts the cursor back in it. It is not a separate window. |
| 4 | Return | Built | Look a receipt up by its number, see its lines, choose the quantity per line, mark each line restockable or not, give a reason and post the return. The refund total follows the lines, and the posted refund is shown when the server accepts it. Reached from the Returns menu. |
| 5 | Shift | Built | Open a shift with the counted float, record pay-in, pay-out and expense movements against it, and close it with the counted cash. After closing the screen shows the expected cash the server computed, the counted amount and the variance. Reached from the Shift menu; the Sale screen still opens a shift automatically when none is open. |
| 6 | Goods receiving | Built | Search a product, add it as a receipt line with its batch number, expiry, quantity and unit cost, then post the receipt. The server creates the batch, the stock balance and the stock movement in one transaction and returns the receipt number. Reached from the Goods receiving menu. |
| 7 | Orders and suppliers | Built, with supplier payments | Raise purchase orders and see them with their supplier, date, status, ordered value and received value; open one to its lines with received and remaining quantities; receive it through the goods-receipt contract with the batch, bonus and shelf fields; and list supplier returns with their credit. The Purchases menu also lists every supplier with what was bought, what was paid and what is still owed, and records a payment from the drawer, a safe, InstaPay or the wallet with its reference. |
| 8 | Products and batches | Built for reading, editing not yet | The grid lists every item with on-hand, units sold in 30 and 90 days, consumption per day and the last sale date, sortable by consumption (F3). Selecting an item shows its batches with expiry, on-hand and cost. Creating and editing products is still API-only. |
| 9 | Stock count | Built | Builds the count sheet from the item search (F2, a single match adds straight away): one row per batch with code, item, batch, expiry, the system quantity, an editable counted quantity, the difference (red when short, green when over) and an optional reason for the line, which shows "No reason given" in italic when a line moved without one. Counted defaults to the system quantity, so an untouched line is a zero difference. Totals strip: lines, system total, counted total, net difference, variances. Start count (F9) records the count on the server and locks the sheet to the server snapshot; posting it with any difference parks it as Pending approval for the chosen approver, who applies it with Approve (F9), while a count with no difference posts straight through; Recount variances keeps only the differing lines and starts a new count linked to the original, which the server closes as superseded when the recount is approved; F5 refreshes and New count clears. Refuses an empty sheet, a negative counted quantity, posting without an approver when there is a difference, approving your own count and a second post. History opens a panel over the sheet: a date range, a status filter and a search over the scope or the count number, with each past count showing its lines, variances, net difference, who counted it and who approved it; opening one loads it onto the same sheet read-only. Reached from the Inventory menu. |
| 10 | Dashboard | Built | Three panels on one screen: the batches that run out inside 90 days with the days each has left, the items at or under their minimum stock judged on available units with the shortfall, and the last seven days of sales. The totals strip carries the counts and today's receipts and money; F5 refreshes. Reached from the Reports menu. |
| 11 | Prescriptions and register | Built | Two tabs on one screen. The prescriptions tab records a prescription against a customer and its items in a dialog, lists the prescriptions with their validity and status, shows the selected prescription's items with prescribed, dispensed and remaining quantities, and dispenses a receipt against it (F9) with the receipt number in the action row. The controlled register tab lists the append-only MED-014 entries: sequence, date and time, medicine, class, quantity, batch, patient, prescriber and licence, pharmacist, prescription and invoice. |
| 12 | Customers and delivery | List and edit dialog built | The customer list searches by name, code or mobile, and the edit dialog is a tabbed card (general, discounts, contracts, extra data) saving through the customers API with a row-version guard. Delivery status and the remaining tabs are not built. |
| 13 | Reports | Built | Three tabs over `GET /reports/{name}`: the sales summary by day, stock on hand with the minimum stock, and the profit report (revenue, cost of the batches sold, refunds, profit). One date range drives the two dated reports; each tab carries its own totals strip; F5 runs them again. Reached from the Reports menu. |
| 14 | Integration queue | Dropped | The application is fully local: nothing is sent to an authority and no message queue exists. |
| 15 | Admin | Not built | Users, counters, printers and backup. User, role and setting APIs exist from the previous phase. |
| 16 | Patient card | Built | Opened from a prescription or by name, mobile or code (F2): the patient's details, the prescriptions with their dates and doctors, the medicines dispensed with quantities, the controlled register entries against them, and the note the pharmacy keeps, which is the only field the card writes. Read-only otherwise, and it carries two actions: New prescription, which opens the entry dialog with the patient fixed, and Dispense refill, which takes the receipt that sold the refill and lets the existing dispense path count it and write the controlled register row. F5 refreshes. |
| 17 | Controlled register report | Built | `GET /controlled-register` over a date range: every entry with its sequence, date and time, medicine, class, quantity, batch, patient, prescriber, pharmacist, prescription and invoice, with the entry count and the total quantity. F5 runs it again. Reached from the Reports menu. |
| 18 | Expiry management | Built | Three horizon cards, next 30, 31 to 60 and 61 to 90 days, each listing its batches sorted by days left with item, batch, expiry, days left, on hand, cost value and status, and each carrying its own total value at risk; the header carries the 90 day total. A row can be quarantined or released (inventory.adjust), written into a draft supplier return (purchases.create) that moves no stock until it is posted, or counted as that one batch, which puts the batch on the stock count sheet. Buttons a user's permissions do not cover are hidden, and the API refusal stays underneath. Batches already expired but still in stock sit in the 30 day card with negative days left. Reached from the Inventory menu. |

<<<<<<< HEAD
=======
Every screen is captured at the size the harness asks for, 1280x760 for the full screens, 520x640 for the login window and
640x430 for the customer dialog, so a screen with many fixed columns is checked at the same width as the rest.

Screenshots come from the desktop workflow run on Windows. The run writes twenty: login, the shell in English and Arabic, the menu bar, the sale screen, the return, the shift, goods receiving, the customers list and its dialog, products and batches, the stock count, the dashboard, orders and suppliers, prescriptions and the controlled register, the reports, the patient card and the controlled register report.

>>>>>>> origin/feat/basic-data-screens
## Basic data

Six master screens behind the Basic data menu. Each one is the same shape: a search field, a grid, a
totals strip of the count, the active count and the figure that screen cares about, and an action row of
New (F3), Edit (F4), Deactivate (F6) and Refresh (F5), with the same five icons on the rail. F2 puts the
cursor in the search field. A record is never deleted: it is deactivated, stays in the list with its Active
column reading No, and the same button turns it back on.

| Screen | What it does |
| --- | --- |
| Companies | The manufacturers products come from: name, Arabic name, country, the number of active products, and a panel under the grid with the products that belong to the selected company. A name can only be used once. |
| Categories | The product categories, optionally under a parent. The name is unique under one parent, and a category cannot be its own parent. |
| Shelves and locations | The physical places stock sits in for the branch: code, zone, cabinet, shelf, bin and a description, with the number of products that default to it. The code is unique inside the branch. |
| Doctors | The prescribers: name, clinic, phone, and a panel under the grid with the prescriptions written by the selected doctor. Prescriptions carry a doctor link now; ones recorded before it existed are matched on the prescriber name. |
| Couriers | The delivery couriers of the branch: name, phone and how many deliveries are assigned to them. A courier needs a phone number. |
| Banks and wallets | Where expense money is paid from: name, kind (bank or wallet), account number and holder, with the bank and wallet counts in the totals strip. |

The dialog is one shared window for all six: labelled fields in the theme's field style, a field-level error
under the field that failed, the error line above the buttons, Save on F9 and Cancel on Esc. A name that is
already used, a duplicate shelf code and a stale row version come back from the server into that error line.

Screenshots come from the desktop workflow run on Windows. The run writes seventeen: login, the shell in English and Arabic, the menu bar, the sale screen, the return, the shift, goods receiving, the customers list and its dialog, products and batches, the stock count, the dashboard, orders and suppliers, prescriptions and the controlled register, and the reports.
<<<<<<< HEAD
Every screen is captured at the size the harness asks for, 1280x760 for the full screens, 520x640 for the login window and
640x430 for the customer dialog, so a screen with many fixed columns is checked at the same width as the rest.

Screenshots come from the desktop workflow run on Windows. The run writes twenty-one: login, the shell in English and Arabic, the menu bar, the sale screen, the return, the shift, goods receiving, the customers list and its dialog, products and batches, the stock count, the dashboard, orders and suppliers, supplier balances and payments, prescriptions and the controlled register, the reports, the patient card and the controlled register report.
=======

>>>>>>> origin/feat/basic-data-screens
## Shell

The top line is a classic drop-down menu bar: Sales, Purchases, Inventory, Shortages, Customers, Suppliers, Finance, Reports, Basic data, System and Help, each holding its screens, in Arabic right to left and in English left to right. The pharmacy name, branch, register, version, working date, clock, user, shift, connection state and the language toggle sit in a status band under the menu bar.
