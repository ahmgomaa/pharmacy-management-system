# What has to be true before the API is deleted

The API is where a rule could live without anything else enforcing it. Moving a screen in process
takes the attribute away and leaves the rule behind, and nothing on screen says so: a cashier could
approve a stock count for exactly that reason, with the approver picker still listing names.

So deletion is gated on this list. Every permission attribute in `src/Pharmacy.Api` is a row. A row
is complete when the in-process path that now enforces it is named and a test proves a user without
the permission is refused. A row with no home blocks the deletion until it has one.

113 attributes across 26 permissions, read from the code at main b079175. The two facts to re-read before
trusting these rows are the attribute counts and the in-process checks named in the "How to keep it current"
section, because a row that says none may have been converted since. A row is only as good as the test beside
it: where a permission is enforced and no refusal test exists yet, the row says so rather than leaving the
column blank.

| Permission | Attributes | Controllers | Enforced in process today | Test |
| --- | --- | --- | --- | --- |
| `purchases.create` | 15 | PurchasingController (8), ReorderController, SupplierCatalogueController (3), SupplierPaymentsController (2), SupplierReturnReadController | EfPurchaseOrderWriteRepository (raising an order), EfSupplierReturnWriteRepository (writing, editing, posting and deleting a return), EfSupplierPaymentsRepository (paying a supplier); ExpiryViewModel.CanReturn (expiry only) | PurchaseOrderWriteRepositoryTests and SupplierReturnWriteRepositoryTests grant it and prove the write; SupplierReturnWithoutServerTests: a user without it is refused |
| `basicdata.view` | 14 | CategoriesController (2), CompaniesController (3), CouriersController (2), DoctorsController (3), PaymentAccountsController (2), StorageLocationsController (2) | BasicDataGateway asks the roles table before every list it reads (`DenyAsync`) | BasicDataGatewayTests.Categories_are_read_and_written_in_process_and_an_account_without_the_permission_is_refused: refused with NOT_ALLOWED, read once the grant is written; BasicDataPermissionTests.The_basic_data_lists_need_basicdata_view_and_answer_once_the_grant_is_written: the same account refused and then let in, against the row counts read from the database |
| `basicdata.manage` | 12 | CategoriesController (2), CompaniesController (2), CouriersController (2), DoctorsController (2), PaymentAccountsController (2), StorageLocationsController (2) | BasicDataGateway asks the roles table before every write (`DenyAsync`) | BasicDataGatewayTests, same test: the write is refused without it |
| `medicines.view` | 8 | ActiveIngredientsController, BarcodesController, ConsumptionController, ProductCardController, ProductsController (3), RecallAndAlternativesController | CatalogueGateway asks the roles table before it reads the catalogue and answers with a refusal the screen shows | CatalogueViewPermissionTests: refused without it, reading normally with it |
| `sales.view` | 7 | DeliveryOrdersController, ReportsController, SalesController (2), SalesReturnsController (2), ShiftsController | ReportsGateway.GetSalesSummaryAsync asks the roles table and answers NOT_ALLOWED, which the dashboard shows as the refusal rather than an empty day | ReportsGatewayTests.An_account_without_sales_view_is_refused_the_takings_and_let_in_once_it_has_the_grant: refused with the permission's code, the shelf reads it is entitled to still answer, and allowed once the grant is written |
| `inventory.adjust` | 6 | RecallAndAlternativesController, StockAdjustmentsController, StockCountsController (2), TraceabilityController (2) | EfStockCountWriteRepository.PostAsync asks the roles table (InProcessPermissions); ExpiryViewModel.CanAdjust (expiry only); the count's start still has no check | StockCountWriteRepositoryTests: a cashier cannot post a count |
| `inventory.view` | 6 | BatchesController, PurchasingController, StockCountsController (2), SupplierCatalogueController (2) | ReportsGateway.GetStockOnHandAsync and GetExpiryAlertsAsync ask the roles table; ReceivingWriteRepositoryTests also grant it for the delivery write | ReportsGatewayTests.An_account_without_the_inventory_permission_is_refused_the_stock_and_the_expiry_read: both reads refused |
| `inventory.view_cost` | 0 | none: the permission was written and granted and never asked anywhere | `SqlReportsStore.GetExpiryAlertsAsync` and `ReportsController`'s expiry case ask the roles table for it and answer a null cost when it is not held, so the purchase cost on the expiry report is not in a payload for the till; `ExpiryGateway.GetAlertsAsync` asks it for the expiry screen's cost column, and `ExpiryViewModel.ShowsValueAtRisk` hides the column and its totals for an account without it | ReportsGatewayTests.The_expiry_report_holds_the_purchase_cost_back_from_the_till_and_gives_it_to_the_inventory_manager (report: no cost for the Cashier, 12.34 for the Inventory Manager); ExpiryCostVisibilityTests.The_till_reads_the_expiry_list_without_the_cost_and_the_inventory_manager_reads_both (screen: the list answers for both, cost null for the till and 18 for the manager); the same test reads the screen through ExpiryViewModel, which takes the answer from that read, so a cashier sees no column and no "at risk" sentence and the manager sees both |
| `sales.create` | 6 | DeliveryOrdersController (3), SalesController, ShiftsController (2) | EfDeliveryOrdersWriteRepository (dispatch and deliver ask the roles table), EfSaleWriteRepository | DeliveryOrdersWriteRepositoryTests: a user without it cannot move an order |
| `customers.view` | 4 | CustomerCreditController (2), CustomersController (2) | CatalogueGateway asks the roles table for the receivables list and the customer statement; the till's customer lookup is deliberately not behind it | CustomersViewPermissionTests: refused without it, and the till still finds a customer |
| `finance.view` | 4 | CashMovementsController (2), ExpensesController (2) | ShiftGateway asks the roles table for the drawer's history; the shift a cashier stands in is deliberately not behind it | CashMovementsViewPermissionTests: refused without it, and the till still reads its own shift |
| `prescriptions.view` | 4 | PatientsController (2), PrescriptionsController (2) | PatientsGateway asks the roles table for the patient list and for one patient's card | ReportsGatewayTests.The_patient_card_is_refused_without_prescriptions_view_and_let_in_once_it_has_the_grant: the list and the card both refused with NOT_ALLOWED, both answered once the grant is written |
| `finance.manage_payments` | 3 | CashMovementsController, CustomerCreditController, SupplierPaymentsController | EfShiftRepository.AddMovementAsync (drawer in/out/expense), EfSupplierPaymentsRepository (paying a supplier) and EfCustomerWriteRepository (a customer's receipt) all ask the roles table (InProcessPermissions); nothing under this permission is API-only any more | ShiftRepositoryTests: a cashier cannot take cash out of the drawer; SupplierPaymentWithoutServerTests and CustomerWithoutServerTests: the same for a payment and a receipt |
| `medicines.create` | 3 | ProductImportController (2), ProductsController | ProductGateway.SaveAsync asks the roles table for medicines.create when the write has no id (a new item); EfItemImportWriter.WriteBatchAsync asks it before the first batch, so a refused import writes none of the file rather than half of it, and LocalItemImportGateway asks it before the preview parses the file | ProductSavePermissionTests.A_new_item_needs_medicines_create_and_an_edit_needs_medicines_edit: a user holding only medicines.edit is refused the new item and nothing is written; ItemImportPermissionTests: a user without it lands zero medicines counted in the database, and the preview is refused before the parse |
| `medicines.edit` | 3 | ActiveIngredientsController, LabelsController, ProductsController | ProductGateway.SaveAsync asks the roles table for medicines.edit when the write carries an id (an edit); EfCatalogueRepository.SetMinimumStockAsync asks it too | ProductSavePermissionTests: a user holding only medicines.create is refused the edit; MinimumStockTests: an account without it cannot set an item's minimum stock |
| `customers.manage` | 2 | CustomersController (2) | EfCustomerWriteRepository asks the roles table before a customer is written | CustomerManagePermissionTests.Saving_a_customer_needs_customers_manage_and_lands_once_the_grant_is_written: refused with FORBIDDEN naming customers.manage and the customers table holding no such row, then the same account's save landing once the grant is written. The row used to name CustomerWithoutServerTests, which does not test this: that suite's fake says in its own header that it does not enforce the permission |
| `finance.manage_expenses` | 2 | ExpensesController (2) | EfExpenseWriteRepository asks the roles table before an expense is booked | ExpensePermissionTests.Booking_an_expense_needs_finance_manage_expenses_and_lands_once_the_grant_is_written: refused with FORBIDDEN naming finance.manage_expenses and the expenses table holding no such row, then the same account booking it once the grant is written. The row used to name ExpenseWithoutServerTests, whose fake says in its own header that it does not enforce the permission |
| `prescriptions.manage` | 2 | PatientsController, PrescriptionsController | PrescriptionGateway asks the roles table before it writes a prescription | PrescriptionPermissionTests.Entering_a_prescription_needs_prescriptions_manage: refused with the permission's code, written once granted |
| `prescriptions.validate` | 2 | PrescriptionsController (2) | PrescriptionGateway asks the roles table before it dispenses | PrescriptionPermissionTests.Dispensing_a_prescription_needs_prescriptions_validate: refused with the permission's code, dispensed once granted |
| `settings.manage` | 2 | BackupController, SettingsController | SqlAdminStore asks the roles table before the settings list is read; **the write stays on the server on purpose** - see below | **none for the write**, because the write did not move |
| `users.manage` | 2 | RolesController, UsersController | SqlAdminStore asks the roles table for the account list and the role catalogue | AdminUsersPermissionTests.The_account_list_and_the_role_catalogue_need_users_manage_and_answer_once_it_is_granted: refused with NOT_ALLOWED naming users.manage, then the grant written on that same account and both lists answering, with the account counted in the users table and found in the list |
| `owner.view_summary` | 1 | OverviewController | **none, on purpose**: the owner reads the summary from elsewhere over HTTPS and section 11 puts no owner screen among the fifteen, so the route stays on the server and nothing in the program calls it. The route is where the rule lives, not a gap to be moved | OverviewPermissionTests.The_owner_summary_is_refused_without_owner_view_summary_and_answered_once_the_grant_is_written: a cashier's token refused with FORBIDDEN naming owner.view_summary, then answered once the grant is written through a role |
| `audit.view` | 1 | AuditLogsController | AuditLogGateway asks the roles table before it reads the log | AuditLogPermissionTests.The_audit_log_is_refused_without_audit_view_and_read_once_the_grant_is_written |
| `clinical.view_controlled` | 1 | PrescriptionsController | PrescriptionGateway asks the roles table before it reads the controlled register | PrescriptionSearchTests.The_controlled_register_is_read_from_the_terminal_and_asks_for_its_permission: refused with NOT_ALLOWED naming the permission, read once the same account holds it |
| `inventory.approve_adjustment` | 1 | StockCountsController | EfStockCountWriteRepository.ApproveAsync asks the roles table (InProcessPermissions), on top of StockCountRules.MayApprove's four-eyes rule in the screen | StockCountApprovalPermissionTests, StockCountWriteRepositoryTests: a cashier cannot approve |
| `purchases.receive` | 1 | GoodsReceiptsController | EfReceivingWriteRepository.PostAsync asks the roles table (InProcessPermissions) | ReceivingWriteRepositoryTests: a pharmacist cannot book a delivery |
| `sales.refund` | 1 | SalesReturnsController | EfSalesReturnWriteRepository.CreateAsync asks the roles table (InProcessPermissions) | SalesReturnWriteRepositoryTests: a cashier cannot take a return |

## The item import asks medicines.create

`ProductImportController` carried `medicines.create` on the preview and on the batch, and neither attribute came
across with the code: `LocalItemImportGateway` and `EfItemImportWriter` wrote medicines, units and barcodes and
asked nothing. Both are back in process now, in the two places the screen reaches.

`EfItemImportWriter.WriteBatchAsync` asks the roles table before it loads the known rows and returns a refused
batch: nothing written, and the offset where it was, so a user without the permission imports none of the file
rather than the first hundred rows of it. `LocalItemImportGateway.PreviewAsync` asks the same question before it
reads the file, so a pharmacist who cannot import hears it in a second instead of after waiting on a 38,728-row
parse. The command-line importer passes no user and keeps its own behaviour.

`ItemImportPermissionTests` counts medicines in the database rather than reading the batch's own counters: zero
rows for a user without the permission, and the preview refused before the parse and answered for an account that
holds it.

## The admin setting writes stay on the server, on purpose

`AdminViewModel.SaveSettingAsync` still writes through `ApiClient.UpdateSettingAsync`. That is a decision,
not a leftover: a system setting is read by more than the screen that edits it, and the row version the
write checks against is the server's. Converting the write would put the version check and the meaning of
each setting in two places while both paths exist, to save a handful of rows a pharmacy changes at
installation and then leaves alone.

The list is read from the terminal's tables; the write is not. On a terminal with no server the save fails
with the client's own message and nothing is written, which is the honest outcome - the setting did not
change, and the screen says so rather than showing a value that only the window believes.

So `settings.manage` stays a gap in the table above. It closes when the write moves in process, or when the
settings endpoint goes and the write goes with it.

## Two permissions the API never carried

`purchases.edit` and `sales.discount` are enforced in process with no attribute in the API. That asymmetry is
deliberate, not an omission: the server never guarded either one, so there is no row above to inherit and no
attribute whose deletion could lose the rule.

| Permission | Enforced in process today | Test |
| --- | --- | --- |
| `purchases.edit` | EfPurchaseInvoiceRepository.UpdateAsync asks the roles table before an edit to a posted invoice | PurchaseInvoiceRepositoryTests: a cashier with purchases.view is refused the edit and the row is untouched; a manager holding it lands the same edit and stamps who made it |
| `sales.discount` | EfSaleWriteRepository asks the roles table for a discount above the configured cashier cap | SaleWriteRepositoryTests.A_cashier_without_sales_discount_cannot_give_one |

## How to keep it current

Re-read the attributes from the API rather than from this file:

```
grep -rn 'RequirePermission("' --include=*.cs src/Pharmacy.Api | wc -l
```

and the in-process checks from the screens:

```
grep -rn "permissions.Contains\|_permissions\|InProcessPermissions.HasAsync" --include=*.cs src/Pharmacy.Desktop.Core src/Pharmacy.Infrastructure
```

A permission that appears in the first list and not the second is a rule the program does not have.
