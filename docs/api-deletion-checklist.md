# What has to be true before the API is deleted

The API is where a rule could live without anything else enforcing it. Moving a screen in process
takes the attribute away and leaves the rule behind, and nothing on screen says so: a cashier could
approve a stock count for exactly that reason, with the approver picker still listing names.

So deletion is gated on this list. Every permission attribute in `src/Pharmacy.Api` is a row. A row
is complete when the in-process path that now enforces it is named and a test proves a user without
the permission is refused. A row with no home blocks the deletion until it has one.

113 attributes across 26 permissions, read from the code at main 9b700bb, with the in-process checks read from
`src/Pharmacy.Infrastructure` and `src/Pharmacy.Desktop.Core` at the same tree. A row is complete when it names
the in-process path that enforces the permission and a test that proves a user without it is refused; a blank in
the test column means nobody has shown that refusal yet, even where the check exists. Two permissions are
enforced in process without an attribute anywhere in the API - `purchases.edit` and `sales.discount` - and are
listed because they gate a write even though no row of the API asks for them.

| Permission | Attributes | Controllers | Enforced in process today | Test |
| --- | --- | --- | --- | --- |
| `purchases.create` | 15 | PurchasingController (8), ReorderController, SupplierCatalogueController (3), SupplierPaymentsController (2), SupplierReturnReadController | EfPurchaseOrderWriteRepository (raising an order), EfSupplierReturnWriteRepository (writing, editing, posting, deleting a return); ExpiryViewModel.CanReturn (expiry only) | SupplierReturnWithoutServerTests: a user without it is refused |
| `basicdata.view` | 14 | CategoriesController (2), CompaniesController (3), CouriersController (2), DoctorsController (3), PaymentAccountsController (2), StorageLocationsController (2) | BasicDataGateway.DenyAsync on every list it reads | BasicDataGatewayTests: a user without it gets 403 on each list |
| `basicdata.manage` | 12 | CategoriesController (2), CompaniesController (2), CouriersController (2), DoctorsController (2), PaymentAccountsController (2), StorageLocationsController (2) | BasicDataGateway.DenyAsync on every save it makes | BasicDataGatewayTests: the same for a save |
| `medicines.view` | 8 | ActiveIngredientsController, BarcodesController, ConsumptionController, ProductCardController, ProductsController (3), RecallAndAlternativesController | **none** | **none** |
| `sales.view` | 7 | DeliveryOrdersController, ReportsController, SalesController (2), SalesReturnsController (2), ShiftsController | **none** | **none** |
| `inventory.adjust` | 6 | RecallAndAlternativesController, StockAdjustmentsController, StockCountsController (2), TraceabilityController (2) | EfStockCountWriteRepository.PostAsync (a count's start); ExpiryViewModel.CanAdjust (expiry only) | StockCountWriteRepositoryTests: a cashier cannot post a count |
| `inventory.view` | 6 | BatchesController, PurchasingController, StockCountsController (2), SupplierCatalogueController (2) | **none** | **none** |
| `sales.create` | 6 | DeliveryOrdersController (3), SalesController, ShiftsController (2) | EfSaleWriteRepository.CreateAsync, EfDeliveryOrdersWriteRepository (dispatch and deliver) | DeliveryOrdersWriteRepositoryTests: a user without it cannot move an order |
| `customers.view` | 4 | CustomerCreditController (2), CustomersController (2) | **none** | **none** |
| `finance.view` | 4 | CashMovementsController (2), ExpensesController (2) | **none** | **none** |
| `prescriptions.view` | 4 | PatientsController (2), PrescriptionsController (2) | PatientsGateway (both reads ask the roles table) | ReportsGatewayTests: a user without it gets 403 |
| `finance.manage_payments` | 3 | CashMovementsController, CustomerCreditController, SupplierPaymentsController | EfShiftRepository.AddMovementAsync, EfSupplierPaymentsRepository, EfCustomerWriteRepository (a customer's receipt) | ShiftRepositoryTests: a cashier cannot take cash out of the drawer; SupplierPaymentWithoutServerTests and CustomerWithoutServerTests: the same for a payment and a receipt |
| `medicines.create` | 3 | ProductImportController (2), ProductsController | ProductGateway (a new product asks for this, an edit for medicines.edit) | **none** |
| `medicines.edit` | 3 | ActiveIngredientsController, LabelsController, ProductsController | EfCatalogueRepository (renaming a product) | **none** |
| `customers.manage` | 2 | CustomersController (2) | EfCustomerWriteRepository (saving a customer) | CustomerWithoutServerTests: a user without it is refused |
| `finance.manage_expenses` | 2 | ExpensesController (2) | EfExpenseWriteRepository | ExpenseWithoutServerTests: a user without it is refused |
| `prescriptions.manage` | 2 | PatientsController, PrescriptionsController | PrescriptionGateway.CreateAsync | **none** |
| `prescriptions.validate` | 2 | PrescriptionsController (2) | PrescriptionGateway.DispenseAsync | **none** |
| `settings.manage` | 2 | BackupController, SettingsController | AdminGateway (the settings write) | ReportsGatewayTests: a user without it gets 403 |
| `users.manage` | 2 | RolesController, UsersController | AdminGateway (the user and role reads and writes) | ReportsGatewayTests: a user without it gets 403 |
| `audit.view` | 1 | AuditLogsController | **none** | **none** |
| `clinical.view_controlled` | 1 | PrescriptionsController | PrescriptionGateway (the controlled register) | PrescriptionSearchTests: a user without it is refused |
| `inventory.approve_adjustment` | 1 | StockCountsController | EfStockCountWriteRepository.ApproveAsync, on top of StockCountRules.MayApprove's four-eyes rule in the screen | StockCountApprovalPermissionTests, StockCountWriteRepositoryTests: a cashier cannot approve |
| `purchases.receive` | 1 | GoodsReceiptsController | EfReceivingWriteRepository.PostAsync | ReceivingWriteRepositoryTests: a pharmacist cannot book a delivery |
| `sales.refund` | 1 | SalesReturnsController | EfSalesReturnWriteRepository.CreateAsync | SalesReturnWriteRepositoryTests: a cashier cannot take a return |
| `purchases.edit` | 0 (no attribute) | — | EfPurchaseInvoiceRepository (recording a supplier invoice) | **none** |
| `owner.view_summary` | 1 | OwnerController | **none** | **none** |
| `sales.discount` | 0 (no attribute) | — | EfSaleWriteRepository.CreateAsync | SaleWriteRepositoryTests: a cashier without it cannot discount |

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
