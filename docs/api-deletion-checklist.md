# What has to be true before the API is deleted

The API is where a rule could live without anything else enforcing it. Moving a screen in process
takes the attribute away and leaves the rule behind, and nothing on screen says so: a cashier could
approve a stock count for exactly that reason, with the approver picker still listing names.

So deletion is gated on this list. Every permission attribute in `src/Pharmacy.Api` is a row. A row
is complete when the in-process path that now enforces it is named and a test proves a user without
the permission is refused. A row with no home blocks the deletion until it has one.

112 attributes across 25 permissions, read from the code. The rows below were last read at main 40881ca; the
two facts to re-read before trusting them are the attribute counts and the in-process checks named in the
"How to keep it current" section, because a row that says none may have been converted since.

| Permission | Attributes | Controllers | Enforced in process today | Test |
| --- | --- | --- | --- | --- |
| `purchases.create` | 15 | PurchasingController (8), ReorderController, SupplierCatalogueController (3), SupplierPaymentsController (2), SupplierReturnReadController | EfPurchaseOrderWriteRepository (raising an order), EfSupplierReturnWriteRepository (writing, editing, posting and deleting a return), EfSupplierPaymentsRepository (paying a supplier); ExpiryViewModel.CanReturn (expiry only) | PurchaseOrderWriteRepositoryTests and SupplierReturnWriteRepositoryTests grant it and prove the write; SupplierReturnWithoutServerTests: a user without it is refused |
| `basicdata.view` | 14 | CategoriesController (2), CompaniesController (3), CouriersController (2), DoctorsController (3), PaymentAccountsController (2), StorageLocationsController (2) | **none** | **none** |
| `basicdata.manage` | 12 | CategoriesController (2), CompaniesController (2), CouriersController (2), DoctorsController (2), PaymentAccountsController (2), StorageLocationsController (2) | **none** | **none** |
| `medicines.view` | 8 | ActiveIngredientsController, BarcodesController, ConsumptionController, ProductCardController, ProductsController (3), RecallAndAlternativesController | CatalogueGateway asks the roles table before it reads the catalogue and answers with a refusal the screen shows | CatalogueViewPermissionTests: refused without it, reading normally with it |
| `sales.view` | 7 | DeliveryOrdersController, ReportsController, SalesController (2), SalesReturnsController (2), ShiftsController | ReportsGateway (the sales summary asks the roles table) | **none** |
| `inventory.adjust` | 6 | RecallAndAlternativesController, StockAdjustmentsController, StockCountsController (2), TraceabilityController (2) | EfStockCountWriteRepository.PostAsync asks the roles table (InProcessPermissions); ExpiryViewModel.CanAdjust (expiry only); the count's start still has no check | StockCountWriteRepositoryTests: a cashier cannot post a count |
| `inventory.view` | 6 | BatchesController, PurchasingController, StockCountsController (2), SupplierCatalogueController (2) | ReportsGateway (stock on hand and the expiry alerts ask the roles table) | **none** |
| `sales.create` | 6 | DeliveryOrdersController (3), SalesController, ShiftsController (2) | EfDeliveryOrdersWriteRepository (dispatch and deliver ask the roles table), EfSaleWriteRepository | DeliveryOrdersWriteRepositoryTests: a user without it cannot move an order |
| `customers.view` | 4 | CustomerCreditController (2), CustomersController (2) | CatalogueGateway asks the roles table for the receivables list and the customer statement; the till's customer lookup is deliberately not behind it | CustomersViewPermissionTests: refused without it, and the till still finds a customer |
| `finance.view` | 4 | CashMovementsController (2), ExpensesController (2) | ShiftGateway asks the roles table for the drawer's history; the shift a cashier stands in is deliberately not behind it | CashMovementsViewPermissionTests: refused without it, and the till still reads its own shift |
| `prescriptions.view` | 4 | PatientsController (2), PrescriptionsController (2) | **none** | **none** |
| `finance.manage_payments` | 3 | CashMovementsController, CustomerCreditController, SupplierPaymentsController | EfShiftRepository.AddMovementAsync (drawer in/out/expense), EfSupplierPaymentsRepository (paying a supplier) and EfCustomerWriteRepository (a customer's receipt) all ask the roles table (InProcessPermissions); nothing under this permission is API-only any more | ShiftRepositoryTests: a cashier cannot take cash out of the drawer; SupplierPaymentWithoutServerTests and CustomerWithoutServerTests: the same for a payment and a receipt |
| `medicines.create` | 3 | ProductImportController (2), ProductsController | **none** | **none** |
| `medicines.edit` | 3 | ActiveIngredientsController, LabelsController, ProductsController | **none** | **none** |
| `customers.manage` | 2 | CustomersController (2) | **none** | **none** |
| `finance.manage_expenses` | 2 | ExpensesController (2) | **none** | **none** |
| `prescriptions.manage` | 2 | PatientsController, PrescriptionsController | **none** | **none** |
| `prescriptions.validate` | 2 | PrescriptionsController (2) | **none** | **none** |
| `settings.manage` | 2 | BackupController, SettingsController | **none** | **none** |
| `users.manage` | 2 | RolesController, UsersController | **none** | **none** |
| `owner.view_summary` | 1 | OwnerController | **none, and no screen asks for it**: the desktop has no owner-summary read, so the permission gates an endpoint the program never calls | **none** |
| `audit.view` | 1 | AuditLogsController | **none** | **none** |
| `clinical.view_controlled` | 1 | PrescriptionsController | **none** | **none** |
| `inventory.approve_adjustment` | 1 | StockCountsController | EfStockCountWriteRepository.ApproveAsync asks the roles table (InProcessPermissions), on top of StockCountRules.MayApprove's four-eyes rule in the screen | StockCountApprovalPermissionTests, StockCountWriteRepositoryTests: a cashier cannot approve |
| `purchases.receive` | 1 | GoodsReceiptsController | EfReceivingWriteRepository.PostAsync asks the roles table (InProcessPermissions) | ReceivingWriteRepositoryTests: a pharmacist cannot book a delivery |
| `sales.refund` | 1 | SalesReturnsController | EfSalesReturnWriteRepository.CreateAsync asks the roles table (InProcessPermissions) | SalesReturnWriteRepositoryTests: a cashier cannot take a return |

## How to keep it current

Re-read the attributes from the API rather than from this file:

```
grep -rn 'RequirePermission("' --include=*.cs src/Pharmacy.Api | wc -l
```

and the in-process checks from the screens:

```
grep -rn "permissions.Contains\|_permissions" --include=*.cs src/Pharmacy.Desktop.Core
```

A permission that appears in the first list and not the second is a rule the program does not have.
