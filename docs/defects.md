# Defect list

Every defect any agent has reported against main, in one place. A defect is only marked fixed when a capture
from the harness shows it fixed; until then it is `fixed, unverified` even if the code is on main.

| # | Defect | Reported by | Status | Where |
| --- | --- | --- | --- | --- |
| 1 | Sale totals strip clipped at 1028 wide: "t", "Roundinç", "GP 0.00" | shell review | fixed, unverified: the strip scrolls inside itself instead of clipping | `SaleView.xaml` strip |
| 2 | Balance header truncated to "Balance (pc" | shell review | fixed, unverified: column widened to 104 | `SaleView.xaml` |
| 3 | Sale-edit capture rendered at 1028x721 | shell review | fixed, unverified: harness sizes merged, every screen captures at 1280x760 | `ScreenshotHarness.cs` |
| 4 | Primary button rendered as a blue oval that clipped its text | user, via main | fixed, unverified: no oval anywhere, buttons are 8px rectangles at 36px | `Classic.xaml` |
| 5 | ComboBox printed the raw record instead of the display text | orders, prescriptions agents | fixed, unverified: selection box honours `SelectionBoxItemTemplate`, real popup | `Classic.xaml` |
| 6 | Empty grid rows showed a 0 and a dropdown arrow | shell review | fixed, unverified: quantity blank and picker hidden on an empty row | `SaleView.xaml`, `SaleEntryRow.cs` |
| 7 | Material 3 applied screen by screen instead of as a system | user, via main | partly: roles, three button kinds, 8px buttons, 4px fields, 32px rows and the type-scale tokens are in the theme; screen titles and panel headers still use ad-hoc sizes | `Classic.xaml`, views |
| 8 | Goods receipts never linked the purchase order, so status never moved | orders agent | fixed, unverified: `purchase_order_id` and the order line are written, status recomputed, over-receipt refused | `GoodsReceiptsController.cs` |
| 9 | Two receive routes with different fields | main | fixed: `POST /purchase-orders/{id}/receive` retired, goods receipts is the only path | `PurchasingController.cs` |
| 10 | Quarantined batch could never be released | main | fixed, unverified: `POST /traceability/batches/{id}/release` | `TraceabilityController.cs` |
| 11 | Credit tender had no customer picker on the till | main | fixed, unverified: the customer box searches the terminal's customers, and the credit toggle is greyed out until one is picked | `SaleView`, `SaleViewModel` |
| 12 | Placeholder menu entries (shortages, suppliers, finance) open empty screens | counter review | open: either real screens or greyed out with a "not built yet" hint | `ShellViewModel.cs` |
| 13 | Duplicate buttons on the sale action row | counter review | open: needs the capture to name which pair | `SaleView.xaml` |
| 14 | Raw enum codes shown on screen (status and method columns) | counter review | open | grids |
| 15 | Label field rules on the barcode label | printing agent | open, on its branch | `AdminView` |
| 16 | Conflict markers left in the workflow file on feat/patient-card | build doctor | open, on that branch | `.github/workflows` |
| 17 | Documented reports that answered 404 | counter review | fixed for expiry, profit and stock-on-hand; the compliance routes were removed with the integration surface | `ReportsController.cs` |
| 18 | Seed data did not reconcile across screens | counter review | open | seeder |
| 19 | Receipt print still lists the old tenders | main | open | receipt |
| 20 | Balance reads in pieces but the line total stays in the sold unit | user decision | fixed, unverified: balance in pieces always, header says so | `SaleLineItem.cs` |
| 21 | Button labels glued the shortcut to the word ("Save S", "Cancel C") | main | fixed, unverified: labels now read "Save (S)", "Cancel (C)" | `Loc.cs` |
| 22 | The sale screen still printed a receipt | user, via main | withdrawn 31 Dec: printing was removed, then put back on purpose - Print prints the receipt of the sale just posted, and Reprint rebuilds a written invoice by its number from the terminal's own tables | `SaleView`, `SaleViewModel` |
| 23 | Conflict markers reached committed files on three branches | build doctor | guard added to CI as its first job; stays open until a marker-carrying branch fails it | `.github/workflows/ci.yml` |
| 24 | Arabic content rendered as if it were English (left-aligned grid cells and fields) | user, via main | fixed, unverified: flow direction is decided by the content in the theme's TextBlock and TextBox styles, so any Arabic cell or field reads right to left | `Classic.xaml`, `TextFlowDirectionConverter` |
| 26 | The day close's expected drawer left out expenses and cash refunds, so a drawer counted exactly right read as short by both, against a shift screen that counted them | guide review | fixed, unverified: the figure is the shift's arithmetic, movement for movement, and the capture checks the sheet against its own rows | `EfDayCloseRepository` |
| 27 | The sale strip's Round cell was a hardcoded 0.00, promising cash rounding the till does not do | guide review | fixed, unverified: the cell is gone; real rounding is a money decision, not a label | `SaleView.xaml` |
| 28 | No idle sign-out: security.session_idle_timeout_minutes was seeded and read by nothing, so a till left open stayed signed in | guide review | fixed, unverified: the shell reads the setting and ends the session at the timeout; the unit test holds the arithmetic | `ShellWindow`, `IdleSignOut` |
| 29 | The Pharmacist role was refused at goods receiving and at recording an expense, so the role that runs the day could not finish it | guide review | fixed, unverified: the role is granted purchases.receive and finance.manage_expenses in the seeder | `Seeder.cs` |

### D25 - Arabic text field in a dialog sits hard against the left edge (unverified)

Reported from the master data captures. Arabic grid cells align right, an Arabic text field inside a dialog does not.
Checked: the TextBox template hardcoded no alignment, but the style left `TextAlignment` and
`HorizontalContentAlignment` at the WPF defaults instead of taking them from `FlowDirection`, and the
`FlowDirection` setter binds to `Text`, so an empty field starts left-to-right until the first character.
Changed: both now follow the flow, and the content host stretches. Not closed: the harness renders even a bare
TextBox left-aligned, so a picture cannot prove this either way. Needs a capture from a real session.

### D26 - Raw enum codes on the prescriptions list and its register tab (unverified)

The patient card, the controlled report and the entry dialog show words; the list and the register tab still
show the stored codes. Same converter, applied there. No capture yet.

### D27 - Arabic direction in the prescription entry dialog's dose, frequency and duration columns (unverified)

"كل 8 ساعات" does not sit right-to-left in those cells. Expected to follow from the TextFlowDirectionConverter
once the branch carries the theme fix. Needs a capture to confirm, not an assumption.
