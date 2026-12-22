namespace Pharmacy.Desktop.Core.Infrastructure;

public sealed class DemoMedicinesGateway : IMedicinesGateway
{
    private static readonly MedicineDto[] Catalogue =
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "MED-0001", "كاتافلام 50 مجم 20 قرص", "Cataflam 50mg 20 tabs", "Diclofenac potassium", "Tablets", "ORAL", 20, 86.00m, false, "NONE", true, "Z1-C01"),
        new(Guid.Parse("11111111-1111-1111-1111-111111111112"), "MED-0002", "أوغمنتين 1 جم 14 قرص", "Augmentin 1g 14 tabs", "Amoxicillin + Clavulanic acid", "Tablets", "ORAL", 14, 60.00m, true, "NONE", true, "Z1-C02"),
        new(Guid.Parse("11111111-1111-1111-1111-111111111113"), "MED-0003", "بنادول إكسترا 24 قرص", "Panadol Extra 24 tabs", "Paracetamol + Caffeine", "Tablets", "ORAL", 24, 42.50m, false, "NONE", true, "Z1-C01"),
        new(Guid.Parse("11111111-1111-1111-1111-111111111114"), "MED-0004", "كونجستال 20 قرص", "Congestal 20 tabs", "Paracetamol + Pseudoephedrine", "Tablets", "ORAL", 20, 36.00m, false, "NONE", true),
        new(Guid.Parse("11111111-1111-1111-1111-111111111115"), "MED-0005", "فولتارين 50 مجم 20 قرص", "Voltaren 50mg 20 tabs", "Diclofenac sodium", "Tablets", "ORAL", 20, 74.00m, false, "NONE", true),
        new(Guid.Parse("11111111-1111-1111-1111-111111111116"), "MED-0006", "أموكسيل 500 مجم 12 كبسولة", "Amoxil 500mg 12 caps", "Amoxicillin", "Capsules", "ORAL", 12, 55.00m, true, "NONE", true),
        new(Guid.Parse("11111111-1111-1111-1111-111111111117"), "MED-0007", "زيرتك 10 مجم 10 قرص", "Zyrtec 10mg 10 tabs", "Cetirizine", "Tablets", "ORAL", 10, 39.00m, false, "NONE", true),
        new(Guid.Parse("11111111-1111-1111-1111-111111111118"), "MED-0008", "نيكسيوم 40 مجم 14 قرص", "Nexium 40mg 14 tabs", "Esomeprazole", "Tablets", "ORAL", 14, 165.00m, true, "NONE", true),
        new(Guid.Parse("11111111-1111-1111-1111-111111111119"), "MED-0009", "كلاريتين 10 مجم 20 قرص", "Claritine 10mg 20 tabs", "Loratadine", "Tablets", "ORAL", 20, 48.00m, false, "NONE", true),
        new(Guid.Parse("11111111-1111-1111-1111-111111111120"), "MED-0010", "ترامادول 50 مجم 20 كبسولة", "Tramal 50mg 20 caps", "Tramadol", "Capsules", "ORAL", 20, 60.00m, true, "SCHEDULE_2", true),
        new(Guid.Parse("11111111-1111-1111-1111-111111111121"), "MED-0011", "فنتولين بخاخ 100 ميكروجرام", "Ventolin inhaler 100mcg", "Salbutamol", "Inhaler", "INHALATION", 1, 58.00m, true, "NONE", true),
        new(Guid.Parse("11111111-1111-1111-1111-111111111122"), "MED-0012", "بيتادين محلول 15 مل", "Betadine solution 15ml", "Povidone iodine", "Solution", "TOPICAL", 1, 32.00m, false, "NONE", true)
    ];

    public Task<ApiResult<MedicinePage>> GetPageAsync(string? query, int page, int pageSize, CancellationToken cancellationToken)
    {
        var matches = string.IsNullOrWhiteSpace(query)
            ? Catalogue
            : Catalogue.Where(medicine =>
                    medicine.NameAr.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    medicine.NameEn.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    medicine.Sku.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    (medicine.GenericName?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToArray();

        var skip = (page - 1) * pageSize;
        var items = matches.Skip(skip).Take(pageSize).ToArray();

        return Task.FromResult(ApiResult<MedicinePage>.Ok(
            new MedicinePage(items, page, pageSize, matches.Length), 200));
    }
}
