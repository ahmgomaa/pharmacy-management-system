# Screen status

The fifteen screens of section 11 of the design document, and where each one stands. A screen is only marked built when it is wired into the shell and has a screenshot from the Windows run.

| # | Screen | Status | What it does |
| --- | --- | --- | --- |
| 1 | Login and lock | Built | Sign in against the API, keeps the token for the session, shows the server address and reports an unreachable server. The quick-PIN unlock is not built yet. |
| 2 | Sale | Built, laid out to the point-of-sale reference | Header with invoice number, date, time, drawer, notes, receiver, supplier and user; grid with line number, bar code, item name, unit, quantity, price, discount percent, discount value, total and expiry; totals strip with total, available quantity for the highlighted line, discount percent, discount and net; buttons Save, Clear all, Gridview, Suspended, Package, Kobon and Exit. The spec key map works on top of it: F2 search, F3 customer, F4 discount, F6 alternatives, F8 hold, F9 pay, Esc remove line, and every button does what its key does. Picks the earliest-expiring sellable batch, prices on the server, takes cash, card or insurance with tendered and change, and prints the receipt. |
| 3 | Product search | Built, inside the Sale screen | The F2 search panel of the Sale screen searches name, code and generic and adds a line with its batch. Gridview puts the cursor back in it. It is not a separate window. |
| 4 | Return | Built | Look a receipt up by its number, see its lines, choose the quantity per line, mark each line restockable or not, give a reason and post the return. The refund total follows the lines, and the posted refund is shown when the server accepts it. Reached from the Returns menu. |
| 5 | Shift | Built | Open a shift with the counted float, record pay-in, pay-out and expense movements against it, and close it with the counted cash. After closing the screen shows the expected cash the server computed, the counted amount and the variance. Reached from the Shift menu; the Sale screen still opens a shift automatically when none is open. |
| 6 | Goods receiving | Built | Search a product, add it as a receipt line with its batch number, expiry, quantity and unit cost, then post the receipt. The server creates the batch, the stock balance and the stock movement in one transaction and returns the receipt number. Reached from the Goods receiving menu. |
| 7 | Orders and suppliers | Not built | Purchase orders, supplier returns and balances. The APIs are done. |
| 8 | Products and batches | Built for reading, editing not yet | The grid lists every item with on-hand, units sold in 30 and 90 days, consumption per day and the last sale date, sortable by consumption (F3). Selecting an item shows its batches with expiry, on-hand and cost. Creating and editing products is still API-only. |
| 9 | Stock count | Not built | Count and post differences. The APIs are done. |
| 10 | Dashboard | Built | Four panels on one screen: the batches that run out inside 90 days with the days each has left, the items at or under their minimum stock with the shortfall, the last seven days of sales, and the integration messages the server rejected or dead-lettered. The totals strip carries the four counts and today's receipts and money; F5 refreshes. Reached from the Reports menu. |
| 11 | Prescriptions and register | Not built | Record, dispense and review prescriptions, controlled register. |
| 12 | Customers and delivery | List and edit dialog built | The customer list searches by name, code or mobile, and the edit dialog is a tabbed card (general, discounts, contracts, extra data) saving through the customers API with a row-version guard. Delivery status and the remaining tabs are not built. |
| 13 | Reports | Built | Three tabs over `GET /reports/{name}`: the sales summary by day, stock on hand with the minimum stock, and the profit report (revenue, cost of the batches sold, refunds, profit). One date range drives the two dated reports; each tab carries its own totals strip; F5 runs them again. Reached from the Reports menu. |
| 14 | Integration queue | Not built | Pending and rejected messages with retry. The APIs are done. |
| 15 | Admin | Not built | Users, counters, printers and backup. User, role and setting APIs exist from the previous phase. |

Screenshots come from the desktop workflow run on Windows: login, the shell with the catalogue in Arabic and English, the Sale screen, the Return, Shift, Goods receiving, Customers, Products, Dashboard and Reports screens, and the customer dialog.

## Shell

The top line is a classic drop-down menu bar: Sales, Purchases, Inventory, Shortages, Customers, Suppliers, Finance, Reports, Basic data, System and Help, each holding its screens, in Arabic right to left and in English left to right. The pharmacy name, branch, register, version, working date, clock, user, shift, connection state and the language toggle sit in a status band under the menu bar.
