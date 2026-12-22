using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Desktop.Core.Modules.Customers;
using Pharmacy.Desktop.Core.Modules.Receivables;

using Pharmacy.Desktop.Core.Modules.Delivery;

namespace Pharmacy.Desktop.Core.Infrastructure;

public interface IApiClient : IMedicinesGateway, Pharmacy.Desktop.Core.Modules.BasicData.IBasicDataGateway
{
    Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password, CancellationToken cancellationToken);
    Task<bool> IsHealthyAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Every item a typed or scanned barcode belongs to. Two products can carry the same supplier barcode,
    /// so this answers with a list and never with a single item.
    /// </summary>
    Task<ApiResult<IReadOnlyList<MedicineDto>>> GetByBarcodeMatchesAsync(string code, CancellationToken cancellationToken);

    /// <summary>What to print on each item's label, with an internal barcode generated for an item that has none.</summary>
    Task<ApiResult<IReadOnlyList<LabelProductDto>>> GetLabelProductsAsync(IReadOnlyList<Guid> productIds,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<BatchDto>>> GetBatchesAsync(Guid productId, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<MedicineDto>>> GetAlternativesAsync(Guid productId, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<MedicineUnitDto>>> GetUnitsAsync(Guid productId, CancellationToken cancellationToken);

    Task<ApiResult<ShiftDto>> GetCurrentShiftAsync(CancellationToken cancellationToken);

    Task<ApiResult<ShiftDto>> OpenShiftAsync(decimal openingAmount, CancellationToken cancellationToken);

    Task<ApiResult<SaleResultDto>> CreateSaleAsync(Guid shiftId, IReadOnlyList<SaleLineInput> lines,
        IReadOnlyList<SalePaymentInput> payments, Guid? prescriptionId, Guid? customerId, CancellationToken cancellationToken,
        decimal? discountPercent = null, Guid? saleId = null);

    Task<ApiResult<IReadOnlyList<SaleSummaryDto>>> FindSalesAsync(string receiptNo, CancellationToken cancellationToken);

    Task<ApiResult<SaleDetailDto>> GetSaleAsync(Guid saleId, CancellationToken cancellationToken);

    Task<ApiResult<ReturnResultDto>> CreateSalesReturnAsync(Guid saleId, string? reason,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken);

    Task<ApiResult<ReturnResultDto>> CreateSalesReturnAsync(Guid saleId, string? reason, string refundMethod,
        IReadOnlyList<ReturnLineInput> lines, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<SalesReturnRowDto>>> GetSalesReturnsAsync(DateOnly from, DateOnly to,
        string? invoiceNumber, CancellationToken cancellationToken);

    Task<ApiResult<SalesReturnDetailDto>> GetSalesReturnAsync(Guid returnId, CancellationToken cancellationToken);

    Task<ApiResult<ShiftDetailDto>> GetCurrentShiftDetailAsync(CancellationToken cancellationToken);

    Task<ApiResult<ShiftDetailDto>> OpenShiftDetailAsync(decimal openingAmount, CancellationToken cancellationToken);

    Task<ApiResult<ShiftDetailDto>> CloseShiftAsync(Guid shiftId, decimal actualClosingAmount, CancellationToken cancellationToken);

    Task<ApiResult<CashMovementDto>> AddCashMovementAsync(string kind, decimal amount, string? reason, Guid? shiftId,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<CashMovementDto>>> GetCashMovementsAsync(Guid? shiftId, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ExpenseCategoryDto>>> GetExpenseCategoriesAsync(CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ExpenseRowDto>>> GetExpensesAsync(DateOnly from, DateOnly to, Guid? categoryId,
        CancellationToken cancellationToken);

    Task<ApiResult<ExpenseRowDto>> SaveExpenseAsync(Guid? expenseId, ExpenseWriteInput write,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<CashContainerDto>>> GetCashContainersAsync(CancellationToken cancellationToken);


    Task<ApiResult<IReadOnlyList<SupplierBalanceDto>>> GetSupplierBalancesAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<SupplierPaymentDto>>> GetSupplierPaymentsAsync(Guid? supplierId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<SupplierPaymentDto>> CreateSupplierPaymentAsync(SupplierPaymentInput input, CancellationToken cancellationToken);

    Task<ApiResult<GoodsReceiptResultDto>> CreateGoodsReceiptAsync(Guid? supplierId,
        IReadOnlyList<GoodsReceiptLineInput> lines, string? purchaseOrderNumber, string? supplierInvoiceNumber,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<SupplierDto>>> GetSuppliersAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<CustomerDto>>> GetCustomersAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ApproverDto>>> GetApproversAsync(CancellationToken cancellationToken);

    Task<ApiResult<CustomerDto>> GetCustomerAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<CustomerDto>> SaveCustomerAsync(CustomerWrite customer, CancellationToken cancellationToken);

    Task<ApiResult<ImportPreviewDto>> ImportPreviewAsync(string filePath, string barcodePolicy,
        CancellationToken cancellationToken);

    Task<ApiResult<ImportBatchResultDto>> ImportBatchAsync(string filePath, int from, int count, string barcodePolicy,
        CancellationToken cancellationToken);

    Task<ApiResult<ProductEditDto>> GetProductAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<ProductEditDto>> SaveProductAsync(ProductWrite product, CancellationToken cancellationToken);

    Task<ApiResult<CustomerStatementDto>> GetCustomerStatementAsync(Guid customerId, DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<ReceivablesPageDto>> GetReceivablesAsync(CancellationToken cancellationToken);

    Task<ApiResult<CustomerPaymentResultDto>> TakeCustomerPaymentAsync(Guid customerId, decimal amount, string method,
        CancellationToken cancellationToken);

    Task<ApiResult<DeliveryOrdersPageDto>> GetDeliveryOrdersAsync(string? status, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<CourierDto>>> GetCouriersAsync(CancellationToken cancellationToken);

    Task<ApiResult<DeliveryOrderDetailDto>> DispatchDeliveryOrderAsync(Guid id, Guid? courierId,
        CancellationToken cancellationToken);

    Task<ApiResult<DeliveryOrderDetailDto>> MarkDeliveryOrderDeliveredAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ConsumptionDto>>> GetConsumptionAsync(string? query, bool sortByConsumption,
        CancellationToken cancellationToken);

    Task<ApiResult<StockCountDetailDto>> CreateStockCountAsync(IReadOnlyList<StockCountLineInput> lines, string? scope,
        Guid? parentCountId, CancellationToken cancellationToken);

    Task<ApiResult<StockCountDetailDto>> PostStockCountAsync(Guid stockCountId, Guid? approverId, CancellationToken cancellationToken);

    Task<ApiResult<StockCountDetailDto>> ApproveStockCountAsync(Guid stockCountId, CancellationToken cancellationToken);

    Task<ApiResult<StockCountDetailDto>> GetStockCountAsync(Guid stockCountId, CancellationToken cancellationToken);

    /// <summary>
    /// Past counts, newest first, narrowed by a date range, a status or a word from the scope or the count
    /// number. The screen uses it for the history list rather than keeping its own record of counts.
    /// </summary>
    Task<ApiResult<StockCountPage>> SearchStockCountsAsync(DateOnly? from, DateOnly? to, string? status, string? scope,
        int page, int pageSize, CancellationToken cancellationToken);
    Task<ApiResult<IReadOnlyList<SalesSummaryRowDto>>> GetSalesSummaryAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<StockOnHandRowDto>>> GetStockOnHandAsync(CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ProfitRowDto>>> GetProfitAsync(DateOnly from, DateOnly to,
        CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ExpiryAlertDto>>> GetExpiryAlertsAsync(int days, CancellationToken cancellationToken);

    /// <summary>Takes a batch off the shelf: the batch, its serials and its branch stock stop being sellable.</summary>
    Task<ApiResult<string>> QuarantineBatchAsync(Guid batchId, string reason, CancellationToken cancellationToken);

    /// <summary>Puts a quarantined batch back on the shelf. The server refuses a batch that is not quarantined.</summary>
    Task<ApiResult<string>> ReleaseBatchAsync(Guid batchId, string reason, CancellationToken cancellationToken);

    /// <summary>
    /// Writes a supplier return for one batch as a draft. Nothing leaves stock until the draft is posted,
    /// which is a separate call from the supplier returns list.
    /// </summary>
    Task<ApiResult<SupplierReturnDraftDto>> CreateDraftSupplierReturnAsync(Guid batchId, decimal quantity, string reason,
        CancellationToken cancellationToken);

    /// <summary>Posts a draft supplier return: the stock leaves the shelf and the supplier credit is recorded.</summary>
    Task<ApiResult<SupplierReturnDraftDto>> PostSupplierReturnAsync(Guid returnId, CancellationToken cancellationToken);
    Task<ApiResult<IReadOnlyList<PrescriptionDto>>> GetPrescriptionsAsync(string? query, string? status,
        CancellationToken cancellationToken);

    Task<ApiResult<PrescriptionDetailDto>> GetPrescriptionAsync(Guid id, CancellationToken cancellationToken);

    Task<ApiResult<PrescriptionDto>> CreatePrescriptionAsync(PrescriptionWrite write, CancellationToken cancellationToken);

    Task<ApiResult<PrescriptionDetailDto>> DispensePrescriptionAsync(Guid prescriptionId, Guid saleId,
        CancellationToken cancellationToken);

    Task<ApiResult<PrescriptionCheckDto>> ValidatePrescriptionAsync(Guid prescriptionId,
        IReadOnlyList<PrescriptionCartLineInput> lines, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<ControlledRegisterEntryDto>>> GetControlledRegisterAsync(string? query,
        DateOnly? from, DateOnly? to, CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<PatientSummaryDto>>> SearchPatientsAsync(string? query, CancellationToken cancellationToken);

    Task<ApiResult<PatientCardDto>> GetPatientCardAsync(string key, CancellationToken cancellationToken);

    Task<ApiResult<bool>> SavePatientNoteAsync(string key, string? note, CancellationToken cancellationToken);

    Task<ApiResult<AdminUserPage>> GetUsersAsync(string? query, int page, int pageSize, CancellationToken cancellationToken);

    Task<ApiResult<RoleCatalogDto>> GetRolesAsync(CancellationToken cancellationToken);

    Task<ApiResult<IReadOnlyList<SystemSettingDto>>> GetSettingsAsync(CancellationToken cancellationToken);

    Task<ApiResult<SystemSettingDto>> UpdateSettingAsync(string key, string valueJson, int rowVersion,
        CancellationToken cancellationToken);
}
