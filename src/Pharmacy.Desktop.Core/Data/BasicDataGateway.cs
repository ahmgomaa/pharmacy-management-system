using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.BasicData;
using Pharmacy.Infrastructure.Persistence;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The six basic data screens - companies, categories, shelves, doctors, couriers and payment accounts - read
/// and write the terminal's own database.
///
/// The finished program has no server, so the routes these screens used are gone with it: the queries and the
/// rules the controllers held (a name that must not repeat under the same parent, a row version that must still
/// match, a shelf code unique in its branch) live here now. The permission the controller asked for through an
/// attribute is asked of the roles table at the moment of the write, because a screen that hides a button has
/// not refused anybody.
/// </summary>
public sealed class InProcessBasicDataGateway(Func<PmsDbContext>? contextFactory, SessionContext? session = null)
    : IBasicDataGateway
{
    /// <summary>The screens ask for two hundred rows; the server clamped to the same figure.</summary>
    private const int PageSize = 200;

    /// <summary>Why the last call could not be answered, when it could not.</summary>
    public string? UnavailableReason { get; private set; }

    // ---------------------------------------------------------------- companies

    public async Task<ApiResult<IReadOnlyList<CompanyDto>>> GetCompaniesAsync(string? query,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<IReadOnlyList<CompanyDto>>();
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataView, cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<CompanyDto>>.Fail(denial, 403);
            }

            var term = Clean(query);
            var rows = await db.Database.SqlQuery<CompanyRow>($"""
                SELECT m.id AS "Id", m.name AS "Name", m.name_ar AS "NameAr", m.country AS "Country",
                       m.is_active AS "IsActive", m.row_version AS "RowVersion",
                       (SELECT count(*)::int FROM medicines md
                        WHERE md.manufacturer_id = m.id AND md.is_active) AS "ProductCount"
                FROM manufacturers m
                WHERE ({term}::text IS NULL OR m.name ILIKE '%' || {term} || '%'
                       OR m.name_ar ILIKE '%' || {term} || '%')
                ORDER BY m.name
                LIMIT {PageSize}
                """).ToListAsync(cancellationToken);

            return ApiResult<IReadOnlyList<CompanyDto>>.Ok(rows
                .Select(row => new CompanyDto(row.Id, row.Name, row.NameAr, row.Country, row.IsActive, row.RowVersion,
                    row.ProductCount))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            return Failure<IReadOnlyList<CompanyDto>>(exception);
        }
    }

    public async Task<ApiResult<IReadOnlyList<CompanyProductDto>>> GetCompanyProductsAsync(Guid companyId,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<IReadOnlyList<CompanyProductDto>>();
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataView, cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<CompanyProductDto>>.Fail(denial, 403);
            }

            if (await LoadCompanyAsync(db, companyId, cancellationToken) is null)
            {
                return ApiResult<IReadOnlyList<CompanyProductDto>>.Fail(NotFound("No company exists with this identifier."), 404);
            }

            var rows = await db.Database.SqlQuery<CompanyProductRow>($"""
                SELECT md.id AS "Id", md.sku AS "Sku", md.name_en AS "NameEn", md.name_ar AS "NameAr",
                       md.is_active AS "IsActive", md.selling_price AS "SellingPrice"
                FROM medicines md
                WHERE md.manufacturer_id = {companyId}
                ORDER BY md.name_en
                """).ToListAsync(cancellationToken);

            return ApiResult<IReadOnlyList<CompanyProductDto>>.Ok(rows
                .Select(row => new CompanyProductDto(row.Id, row.Sku, row.NameEn, row.NameAr, row.IsActive,
                    row.SellingPrice))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            return Failure<IReadOnlyList<CompanyProductDto>>(exception);
        }
    }

    public async Task<ApiResult<CompanyDto>> SaveCompanyAsync(CompanyWrite write, CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<CompanyDto>();
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataManage, cancellationToken) is { } denial)
            {
                return ApiResult<CompanyDto>.Fail(denial, 403);
            }

            if (string.IsNullOrWhiteSpace(write.Name))
            {
                return ApiResult<CompanyDto>.Fail(Invalid("A company needs a name."), 400);
            }

            var existing = write.Id is { } id ? await LoadCompanyAsync(db, id, cancellationToken) : null;
            if (write.Id is not null && existing is null)
            {
                return ApiResult<CompanyDto>.Fail(NotFound("No company exists with this identifier."), 404);
            }

            var name = write.Name.Trim();
            var taken = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM manufacturers
                WHERE lower(name) = lower({name}) AND ({write.Id}::uuid IS NULL OR id <> {write.Id}::uuid)
                """).SingleAsync(cancellationToken);
            if (taken > 0)
            {
                return ApiResult<CompanyDto>.Fail(Duplicate("A company with that name already exists."), 409);
            }

            if (existing is not null)
            {
                if (write.RowVersion is not null && write.RowVersion != existing.RowVersion)
                {
                    return ApiResult<CompanyDto>.Fail(
                        Conflict("The company changed since it was loaded."), 409);
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE manufacturers
                    SET name = {name},
                        name_ar = {Clean(write.NameAr)},
                        country = {Clean(write.Country)},
                        is_active = {write.IsActive},
                        row_version = row_version + 1,
                        updated_at = NOW()
                    WHERE id = {existing.Id}
                    """, cancellationToken);

                return ApiResult<CompanyDto>.Ok(ToDto((await LoadCompanyAsync(db, existing.Id, cancellationToken))!), 200);
            }

            var newId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO manufacturers (id, name, name_ar, country, is_active)
                VALUES ({newId}, {name}, {Clean(write.NameAr)}, {Clean(write.Country)}, TRUE)
                """, cancellationToken);

            return ApiResult<CompanyDto>.Ok(ToDto((await LoadCompanyAsync(db, newId, cancellationToken))!), 201);
        }
        catch (Exception exception)
        {
            return Failure<CompanyDto>(exception);
        }
    }

    // ---------------------------------------------------------------- categories

    public async Task<ApiResult<IReadOnlyList<CategoryDto>>> GetCategoriesAsync(string? query,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<IReadOnlyList<CategoryDto>>();
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataView, cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<CategoryDto>>.Fail(denial, 403);
            }

            var term = Clean(query);
            var rows = await db.Database.SqlQuery<CategoryRow>($"""
                SELECT c.id AS "Id", c.name_en AS "NameEn", c.name_ar AS "NameAr", c.parent_id AS "ParentId",
                       p.name_en AS "ParentName", c.is_active AS "IsActive", c.row_version AS "RowVersion",
                       (SELECT count(*)::int FROM medicines md
                        WHERE md.category_id = c.id AND md.is_active) AS "ProductCount"
                FROM categories c
                LEFT JOIN categories p ON p.id = c.parent_id
                WHERE ({term}::text IS NULL OR c.name_en ILIKE '%' || {term} || '%'
                       OR c.name_ar ILIKE '%' || {term} || '%')
                ORDER BY c.name_en
                LIMIT {PageSize}
                """).ToListAsync(cancellationToken);

            return ApiResult<IReadOnlyList<CategoryDto>>.Ok(rows.Select(ToDto).ToList(), 200);
        }
        catch (Exception exception)
        {
            return Failure<IReadOnlyList<CategoryDto>>(exception);
        }
    }

    public async Task<ApiResult<CategoryDto>> SaveCategoryAsync(CategoryWrite write,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<CategoryDto>();
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataManage, cancellationToken) is { } denial)
            {
                return ApiResult<CategoryDto>.Fail(denial, 403);
            }

            if (string.IsNullOrWhiteSpace(write.NameEn))
            {
                return ApiResult<CategoryDto>.Fail(Invalid("A category needs a name."), 400);
            }

            var existing = write.Id is { } id ? await LoadCategoryAsync(db, id, cancellationToken) : null;
            if (write.Id is not null && existing is null)
            {
                return ApiResult<CategoryDto>.Fail(NotFound("No category exists with this identifier."), 404);
            }

            if (write.ParentId is { } parentId)
            {
                if (write.Id is { } ownId && parentId == ownId)
                {
                    return ApiResult<CategoryDto>.Fail(Invalid("A category cannot be its own parent."), 400);
                }

                if (await LoadCategoryAsync(db, parentId, cancellationToken) is null)
                {
                    return ApiResult<CategoryDto>.Fail(Invalid("The parent category does not exist."), 400);
                }
            }

            var name = write.NameEn.Trim();
            var taken = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM categories
                WHERE lower(name_en) = lower({name})
                  AND parent_id IS NOT DISTINCT FROM {write.ParentId}::uuid
                  AND ({write.Id}::uuid IS NULL OR id <> {write.Id}::uuid)
                """).SingleAsync(cancellationToken);
            if (taken > 0)
            {
                return ApiResult<CategoryDto>.Fail(
                    Duplicate("A category with that name already exists under the same parent."), 409);
            }

            if (existing is not null)
            {
                if (write.RowVersion is not null && write.RowVersion != existing.RowVersion)
                {
                    return ApiResult<CategoryDto>.Fail(Conflict("The category changed since it was loaded."), 409);
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE categories
                    SET name_en = {name},
                        name_ar = {Clean(write.NameAr)},
                        parent_id = {write.ParentId}::uuid,
                        is_active = {write.IsActive},
                        row_version = row_version + 1,
                        updated_at = NOW()
                    WHERE id = {existing.Id}
                    """, cancellationToken);

                return ApiResult<CategoryDto>.Ok(ToDto((await LoadCategoryAsync(db, existing.Id, cancellationToken))!), 200);
            }

            var newId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO categories (id, name_en, name_ar, parent_id, is_active)
                VALUES ({newId}, {name}, {Clean(write.NameAr)}, {write.ParentId}::uuid, TRUE)
                """, cancellationToken);

            return ApiResult<CategoryDto>.Ok(ToDto((await LoadCategoryAsync(db, newId, cancellationToken))!), 201);
        }
        catch (Exception exception)
        {
            return Failure<CategoryDto>(exception);
        }
    }

    // ---------------------------------------------------------------- storage locations

    public async Task<ApiResult<IReadOnlyList<StorageLocationDto>>> GetStorageLocationsAsync(string? query,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<IReadOnlyList<StorageLocationDto>>();
        }

        if (session?.BranchId is not { } branchId)
        {
            return ApiResult<IReadOnlyList<StorageLocationDto>>.Fail(BranchRequired(), 401);
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataView, cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<StorageLocationDto>>.Fail(denial, 403);
            }

            var term = Clean(query);
            var rows = await db.Database.SqlQuery<StorageLocationRow>($"""
                SELECT l.id AS "Id", l.location_code AS "LocationCode", l.zone AS "Zone", l.cabinet AS "Cabinet",
                       l.shelf AS "Shelf", l.bin AS "Bin", l.description AS "Description", l.is_active AS "IsActive",
                       l.row_version AS "RowVersion",
                       (SELECT count(*)::int FROM medicines md
                        WHERE md.default_location_id = l.id AND md.is_active) AS "ProductCount"
                FROM storage_locations l
                WHERE l.branch_id = {branchId}
                  AND ({term}::text IS NULL OR l.location_code ILIKE '%' || {term} || '%'
                       OR l.zone ILIKE '%' || {term} || '%'
                       OR l.cabinet ILIKE '%' || {term} || '%'
                       OR l.shelf ILIKE '%' || {term} || '%'
                       OR l.description ILIKE '%' || {term} || '%')
                ORDER BY l.location_code
                LIMIT {PageSize}
                """).ToListAsync(cancellationToken);

            return ApiResult<IReadOnlyList<StorageLocationDto>>.Ok(rows.Select(ToDto).ToList(), 200);
        }
        catch (Exception exception)
        {
            return Failure<IReadOnlyList<StorageLocationDto>>(exception);
        }
    }

    public async Task<ApiResult<StorageLocationDto>> SaveStorageLocationAsync(StorageLocationWrite write,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<StorageLocationDto>();
        }

        if (session?.BranchId is not { } branchId)
        {
            return ApiResult<StorageLocationDto>.Fail(BranchRequired(), 401);
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataManage, cancellationToken) is { } denial)
            {
                return ApiResult<StorageLocationDto>.Fail(denial, 403);
            }

            if (string.IsNullOrWhiteSpace(write.LocationCode))
            {
                return ApiResult<StorageLocationDto>.Fail(Invalid("A shelf needs a code."), 400);
            }

            var existing = write.Id is { } id ? await LoadLocationAsync(db, id, branchId, cancellationToken) : null;
            if (write.Id is not null && existing is null)
            {
                return ApiResult<StorageLocationDto>.Fail(NotFound("No shelf exists with this identifier."), 404);
            }

            var code = write.LocationCode.Trim();
            var taken = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM storage_locations
                WHERE branch_id = {branchId} AND lower(location_code) = lower({code})
                  AND ({write.Id}::uuid IS NULL OR id <> {write.Id}::uuid)
                """).SingleAsync(cancellationToken);
            if (taken > 0)
            {
                return ApiResult<StorageLocationDto>.Fail(Duplicate("That shelf code is already used."), 409);
            }

            if (existing is not null)
            {
                if (write.RowVersion is not null && write.RowVersion != existing.RowVersion)
                {
                    return ApiResult<StorageLocationDto>.Fail(Conflict("The shelf changed since it was loaded."), 409);
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE storage_locations
                    SET location_code = {code},
                        zone = {Clean(write.Zone)},
                        cabinet = {Clean(write.Cabinet)},
                        shelf = {Clean(write.Shelf)},
                        bin = {Clean(write.Bin)},
                        description = {Clean(write.Description)},
                        is_active = {write.IsActive},
                        row_version = row_version + 1
                    WHERE id = {existing.Id}
                    """, cancellationToken);

                return ApiResult<StorageLocationDto>.Ok(
                    ToDto((await LoadLocationAsync(db, existing.Id, branchId, cancellationToken))!), 200);
            }

            var newId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO storage_locations (id, branch_id, location_code, zone, cabinet, shelf, bin, description, is_active)
                VALUES ({newId}, {branchId}, {code}, {Clean(write.Zone)}, {Clean(write.Cabinet)}, {Clean(write.Shelf)},
                        {Clean(write.Bin)}, {Clean(write.Description)}, TRUE)
                """, cancellationToken);

            return ApiResult<StorageLocationDto>.Ok(
                ToDto((await LoadLocationAsync(db, newId, branchId, cancellationToken))!), 201);
        }
        catch (Exception exception)
        {
            return Failure<StorageLocationDto>(exception);
        }
    }

    // ---------------------------------------------------------------- doctors

    public async Task<ApiResult<IReadOnlyList<DoctorDto>>> GetDoctorsAsync(string? query,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<IReadOnlyList<DoctorDto>>();
        }

        if (session?.BranchId is not { } branchId)
        {
            return ApiResult<IReadOnlyList<DoctorDto>>.Fail(BranchRequired(), 401);
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataView, cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<DoctorDto>>.Fail(denial, 403);
            }

            var term = Clean(query);
            var rows = await db.Database.SqlQuery<DoctorRow>($"""
                SELECT d.id AS "Id", d.full_name AS "FullName", d.clinic AS "Clinic", d.phone AS "Phone",
                       d.license AS "License", d.is_active AS "IsActive", d.row_version AS "RowVersion",
                       (SELECT count(*)::int FROM prescriptions p
                        WHERE p.doctor_id = d.id
                           OR (p.doctor_id IS NULL AND p.prescriber_name = d.full_name)) AS "PrescriptionCount"
                FROM doctors d
                WHERE d.branch_id = {branchId}
                  AND ({term}::text IS NULL OR d.full_name ILIKE '%' || {term} || '%'
                       OR d.clinic ILIKE '%' || {term} || '%'
                       OR d.phone ILIKE '%' || {term} || '%')
                ORDER BY d.full_name
                LIMIT {PageSize}
                """).ToListAsync(cancellationToken);

            return ApiResult<IReadOnlyList<DoctorDto>>.Ok(rows.Select(ToDto).ToList(), 200);
        }
        catch (Exception exception)
        {
            return Failure<IReadOnlyList<DoctorDto>>(exception);
        }
    }

    public async Task<ApiResult<IReadOnlyList<DoctorPrescriptionDto>>> GetDoctorPrescriptionsAsync(Guid doctorId,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<IReadOnlyList<DoctorPrescriptionDto>>();
        }

        if (session?.BranchId is not { } branchId)
        {
            return ApiResult<IReadOnlyList<DoctorPrescriptionDto>>.Fail(BranchRequired(), 401);
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataView, cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<DoctorPrescriptionDto>>.Fail(denial, 403);
            }

            var doctor = await LoadDoctorAsync(db, doctorId, branchId, cancellationToken);
            if (doctor is null)
            {
                return ApiResult<IReadOnlyList<DoctorPrescriptionDto>>.Fail(
                    NotFound("No doctor exists with this identifier."), 404);
            }

            var rows = await db.Database.SqlQuery<DoctorPrescriptionRow>($"""
                SELECT p.id AS "Id", p.prescription_number AS "PrescriptionNumber", p.patient_name AS "PatientName",
                       p.issue_date AS "IssueDate", p.status AS "Status"
                FROM prescriptions p
                WHERE p.branch_id = {branchId}
                  AND (p.doctor_id = {doctorId} OR (p.doctor_id IS NULL AND p.prescriber_name = {doctor.FullName}))
                ORDER BY p.issue_date DESC
                """).ToListAsync(cancellationToken);

            return ApiResult<IReadOnlyList<DoctorPrescriptionDto>>.Ok(rows
                .Select(row => new DoctorPrescriptionDto(row.Id, row.PrescriptionNumber, row.PatientName,
                    row.IssueDate, row.Status))
                .ToList(), 200);
        }
        catch (Exception exception)
        {
            return Failure<IReadOnlyList<DoctorPrescriptionDto>>(exception);
        }
    }

    public async Task<ApiResult<DoctorDto>> SaveDoctorAsync(DoctorWrite write, CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<DoctorDto>();
        }

        if (session?.BranchId is not { } branchId)
        {
            return ApiResult<DoctorDto>.Fail(BranchRequired(), 401);
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataManage, cancellationToken) is { } denial)
            {
                return ApiResult<DoctorDto>.Fail(denial, 403);
            }

            if (string.IsNullOrWhiteSpace(write.FullName))
            {
                return ApiResult<DoctorDto>.Fail(Invalid("A doctor needs a name."), 400);
            }

            var existing = write.Id is { } id ? await LoadDoctorAsync(db, id, branchId, cancellationToken) : null;
            if (write.Id is not null && existing is null)
            {
                return ApiResult<DoctorDto>.Fail(NotFound("No doctor exists with this identifier."), 404);
            }

            if (existing is not null)
            {
                if (write.RowVersion is not null && write.RowVersion != existing.RowVersion)
                {
                    return ApiResult<DoctorDto>.Fail(Conflict("The doctor changed since it was loaded."), 409);
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE doctors
                    SET full_name = {write.FullName.Trim()},
                        clinic = {Clean(write.Clinic)},
                        phone = {Clean(write.Phone)},
                        license = {Clean(write.License)},
                        is_active = {write.IsActive},
                        row_version = row_version + 1,
                        updated_at = NOW()
                    WHERE id = {existing.Id}
                    """, cancellationToken);

                return ApiResult<DoctorDto>.Ok(ToDto((await LoadDoctorAsync(db, existing.Id, branchId, cancellationToken))!), 200);
            }

            var newId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO doctors (id, branch_id, full_name, clinic, phone, license, is_active)
                VALUES ({newId}, {branchId}, {write.FullName.Trim()}, {Clean(write.Clinic)}, {Clean(write.Phone)},
                        {Clean(write.License)}, TRUE)
                """, cancellationToken);

            return ApiResult<DoctorDto>.Ok(ToDto((await LoadDoctorAsync(db, newId, branchId, cancellationToken))!), 201);
        }
        catch (Exception exception)
        {
            return Failure<DoctorDto>(exception);
        }
    }

    // ---------------------------------------------------------------- couriers

    public async Task<ApiResult<IReadOnlyList<CourierDto>>> GetCouriersAsync(string? query,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<IReadOnlyList<CourierDto>>();
        }

        if (session?.BranchId is not { } branchId)
        {
            return ApiResult<IReadOnlyList<CourierDto>>.Fail(BranchRequired(), 401);
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataView, cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<CourierDto>>.Fail(denial, 403);
            }

            var term = Clean(query);
            var rows = await db.Database.SqlQuery<CourierRow>($"""
                SELECT c.id AS "Id", c.full_name AS "FullName", c.phone AS "Phone", c.is_active AS "IsActive",
                       c.row_version AS "RowVersion",
                       (SELECT count(*)::int FROM delivery_orders d WHERE d.courier_id = c.id) AS "DeliveryCount"
                FROM couriers c
                WHERE c.branch_id = {branchId}
                  AND ({term}::text IS NULL OR c.full_name ILIKE '%' || {term} || '%'
                       OR c.phone ILIKE '%' || {term} || '%')
                ORDER BY c.full_name
                """).ToListAsync(cancellationToken);

            return ApiResult<IReadOnlyList<CourierDto>>.Ok(rows.Select(ToDto).ToList(), 200);
        }
        catch (Exception exception)
        {
            return Failure<IReadOnlyList<CourierDto>>(exception);
        }
    }

    public async Task<ApiResult<CourierDto>> SaveCourierAsync(CourierWrite write, CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<CourierDto>();
        }

        if (session?.BranchId is not { } branchId)
        {
            return ApiResult<CourierDto>.Fail(BranchRequired(), 401);
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataManage, cancellationToken) is { } denial)
            {
                return ApiResult<CourierDto>.Fail(denial, 403);
            }

            if (string.IsNullOrWhiteSpace(write.FullName))
            {
                return ApiResult<CourierDto>.Fail(Invalid("A courier needs a name."), 400);
            }

            if (string.IsNullOrWhiteSpace(write.Phone))
            {
                return ApiResult<CourierDto>.Fail(Invalid("A courier needs a phone number."), 400);
            }

            var existing = write.Id is { } id ? await LoadCourierAsync(db, id, branchId, cancellationToken) : null;
            if (write.Id is not null && existing is null)
            {
                return ApiResult<CourierDto>.Fail(NotFound("No courier exists with this identifier."), 404);
            }

            if (existing is not null)
            {
                if (write.RowVersion is not null && write.RowVersion != existing.RowVersion)
                {
                    return ApiResult<CourierDto>.Fail(Conflict("The courier changed since it was loaded."), 409);
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE couriers
                    SET full_name = {write.FullName.Trim()},
                        phone = {write.Phone.Trim()},
                        is_active = {write.IsActive},
                        row_version = row_version + 1
                    WHERE id = {existing.Id}
                    """, cancellationToken);

                return ApiResult<CourierDto>.Ok(ToDto((await LoadCourierAsync(db, existing.Id, branchId, cancellationToken))!), 200);
            }

            var newId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO couriers (id, branch_id, full_name, phone, is_active)
                VALUES ({newId}, {branchId}, {write.FullName.Trim()}, {write.Phone.Trim()}, TRUE)
                """, cancellationToken);

            return ApiResult<CourierDto>.Ok(ToDto((await LoadCourierAsync(db, newId, branchId, cancellationToken))!), 201);
        }
        catch (Exception exception)
        {
            return Failure<CourierDto>(exception);
        }
    }

    // ---------------------------------------------------------------- payment accounts

    public async Task<ApiResult<IReadOnlyList<PaymentAccountDto>>> GetPaymentAccountsAsync(string? query,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<IReadOnlyList<PaymentAccountDto>>();
        }

        if (session?.BranchId is not { } branchId)
        {
            return ApiResult<IReadOnlyList<PaymentAccountDto>>.Fail(BranchRequired(), 401);
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataView, cancellationToken) is { } denial)
            {
                return ApiResult<IReadOnlyList<PaymentAccountDto>>.Fail(denial, 403);
            }

            var term = Clean(query);
            var rows = await db.Database.SqlQuery<PaymentAccountRow>($"""
                SELECT a.id AS "Id", a.name AS "Name", a.kind AS "Kind", a.account_number AS "AccountNumber",
                       a.holder_name AS "HolderName", a.is_active AS "IsActive", a.row_version AS "RowVersion"
                FROM payment_accounts a
                WHERE a.branch_id = {branchId}
                  AND ({term}::text IS NULL OR a.name ILIKE '%' || {term} || '%'
                       OR a.account_number ILIKE '%' || {term} || '%'
                       OR a.holder_name ILIKE '%' || {term} || '%')
                ORDER BY a.kind, a.name
                """).ToListAsync(cancellationToken);

            return ApiResult<IReadOnlyList<PaymentAccountDto>>.Ok(rows.Select(ToDto).ToList(), 200);
        }
        catch (Exception exception)
        {
            return Failure<IReadOnlyList<PaymentAccountDto>>(exception);
        }
    }

    public async Task<ApiResult<PaymentAccountDto>> SavePaymentAccountAsync(PaymentAccountWrite write,
        CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return NoDatabase<PaymentAccountDto>();
        }

        if (session?.BranchId is not { } branchId)
        {
            return ApiResult<PaymentAccountDto>.Fail(BranchRequired(), 401);
        }

        try
        {
            await using var db = contextFactory();
            if (await DenyAsync(db, InProcessPermissions.BasicDataManage, cancellationToken) is { } denial)
            {
                return ApiResult<PaymentAccountDto>.Fail(denial, 403);
            }

            if (string.IsNullOrWhiteSpace(write.Name))
            {
                return ApiResult<PaymentAccountDto>.Fail(Invalid("A bank or wallet needs a name."), 400);
            }

            var kind = NormalizeKind(write.Kind);
            if (kind is null)
            {
                return ApiResult<PaymentAccountDto>.Fail(Invalid("The kind must be BANK or WALLET."), 400);
            }

            var existing = write.Id is { } id ? await LoadAccountAsync(db, id, branchId, cancellationToken) : null;
            if (write.Id is not null && existing is null)
            {
                return ApiResult<PaymentAccountDto>.Fail(
                    NotFound("No payment account exists with this identifier."), 404);
            }

            var name = write.Name.Trim();
            var taken = await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM payment_accounts
                WHERE branch_id = {branchId} AND lower(name) = lower({name})
                  AND ({write.Id}::uuid IS NULL OR id <> {write.Id}::uuid)
                """).SingleAsync(cancellationToken);
            if (taken > 0)
            {
                return ApiResult<PaymentAccountDto>.Fail(
                    Duplicate("A bank or wallet with that name already exists."), 409);
            }

            if (existing is not null)
            {
                if (write.RowVersion is not null && write.RowVersion != existing.RowVersion)
                {
                    return ApiResult<PaymentAccountDto>.Fail(
                        Conflict("The bank or wallet changed since it was loaded."), 409);
                }

                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE payment_accounts
                    SET name = {name},
                        kind = {kind},
                        account_number = {Clean(write.AccountNumber)},
                        holder_name = {Clean(write.HolderName)},
                        is_active = {write.IsActive},
                        row_version = row_version + 1,
                        updated_at = NOW()
                    WHERE id = {existing.Id}
                    """, cancellationToken);

                return ApiResult<PaymentAccountDto>.Ok(
                    ToDto((await LoadAccountAsync(db, existing.Id, branchId, cancellationToken))!), 200);
            }

            var newId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO payment_accounts (id, branch_id, name, kind, account_number, holder_name, is_active)
                VALUES ({newId}, {branchId}, {name}, {kind}, {Clean(write.AccountNumber)}, {Clean(write.HolderName)}, TRUE)
                """, cancellationToken);

            return ApiResult<PaymentAccountDto>.Ok(
                ToDto((await LoadAccountAsync(db, newId, branchId, cancellationToken))!), 201);
        }
        catch (Exception exception)
        {
            return Failure<PaymentAccountDto>(exception);
        }
    }

    // ---------------------------------------------------------------- the loaders

    private static async Task<CompanyRow?> LoadCompanyAsync(PmsDbContext db, Guid id, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CompanyRow>($"""
            SELECT m.id AS "Id", m.name AS "Name", m.name_ar AS "NameAr", m.country AS "Country",
                   m.is_active AS "IsActive", m.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM medicines md
                    WHERE md.manufacturer_id = m.id AND md.is_active) AS "ProductCount"
            FROM manufacturers m
            WHERE m.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

    private static async Task<CategoryRow?> LoadCategoryAsync(PmsDbContext db, Guid id, CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CategoryRow>($"""
            SELECT c.id AS "Id", c.name_en AS "NameEn", c.name_ar AS "NameAr", c.parent_id AS "ParentId",
                   p.name_en AS "ParentName", c.is_active AS "IsActive", c.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM medicines md
                    WHERE md.category_id = c.id AND md.is_active) AS "ProductCount"
            FROM categories c
            LEFT JOIN categories p ON p.id = c.parent_id
            WHERE c.id = {id}
            """).FirstOrDefaultAsync(cancellationToken);

    private static async Task<StorageLocationRow?> LoadLocationAsync(PmsDbContext db, Guid id, Guid branchId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<StorageLocationRow>($"""
            SELECT l.id AS "Id", l.location_code AS "LocationCode", l.zone AS "Zone", l.cabinet AS "Cabinet",
                   l.shelf AS "Shelf", l.bin AS "Bin", l.description AS "Description", l.is_active AS "IsActive",
                   l.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM medicines md
                    WHERE md.default_location_id = l.id AND md.is_active) AS "ProductCount"
            FROM storage_locations l
            WHERE l.id = {id} AND l.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

    private static async Task<DoctorRow?> LoadDoctorAsync(PmsDbContext db, Guid id, Guid branchId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<DoctorRow>($"""
            SELECT d.id AS "Id", d.full_name AS "FullName", d.clinic AS "Clinic", d.phone AS "Phone",
                   d.license AS "License", d.is_active AS "IsActive", d.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM prescriptions p
                    WHERE p.doctor_id = d.id
                       OR (p.doctor_id IS NULL AND p.prescriber_name = d.full_name)) AS "PrescriptionCount"
            FROM doctors d
            WHERE d.id = {id} AND d.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

    private static async Task<CourierRow?> LoadCourierAsync(PmsDbContext db, Guid id, Guid branchId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<CourierRow>($"""
            SELECT c.id AS "Id", c.full_name AS "FullName", c.phone AS "Phone", c.is_active AS "IsActive",
                   c.row_version AS "RowVersion",
                   (SELECT count(*)::int FROM delivery_orders d WHERE d.courier_id = c.id) AS "DeliveryCount"
            FROM couriers c
            WHERE c.id = {id} AND c.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

    private static async Task<PaymentAccountRow?> LoadAccountAsync(PmsDbContext db, Guid id, Guid branchId,
        CancellationToken cancellationToken) =>
        await db.Database.SqlQuery<PaymentAccountRow>($"""
            SELECT a.id AS "Id", a.name AS "Name", a.kind AS "Kind", a.account_number AS "AccountNumber",
                   a.holder_name AS "HolderName", a.is_active AS "IsActive", a.row_version AS "RowVersion"
            FROM payment_accounts a
            WHERE a.id = {id} AND a.branch_id = {branchId}
            """).FirstOrDefaultAsync(cancellationToken);

    // ---------------------------------------------------------------- the guards

    /// <summary>
    /// The permission the controller used to carry as an attribute, asked of the roles table now. Nobody
    /// signed in holds nothing, and a signed-in account holds only what its roles say.
    /// </summary>
    private async Task<ApiErrorBody?> DenyAsync(PmsDbContext db, string permission, CancellationToken cancellationToken)
    {
        if (session?.UserId is not { } userId)
        {
            return new ApiErrorBody("NOT_ALLOWED", "Nobody is signed in, so this screen has nothing to show.", null);
        }

        return await InProcessPermissions.HasAsync(db, userId, permission, cancellationToken)
            ? null
            : new ApiErrorBody("NOT_ALLOWED", "This account does not hold the basic data permission.", null);
    }

    private ApiResult<T> NoDatabase<T>() => ApiResult<T>.Fail(
        new ApiErrorBody("NO_DATABASE", "This terminal has no database configured.", null), 500);

    private ApiResult<T> Failure<T>(Exception exception)
    {
        UnavailableReason = exception.GetBaseException().Message;
        return ApiResult<T>.Fail(new ApiErrorBody("DATABASE_ERROR", UnavailableReason, null), 503);
    }

    private static ApiErrorBody Invalid(string message) => new("INVALID_REQUEST", message, null);

    private static ApiErrorBody NotFound(string message) => new("NOT_FOUND", message, null);

    private static ApiErrorBody Duplicate(string message) => new("DUPLICATE_NAME", message, null);

    private static ApiErrorBody Conflict(string message) => new("ROW_VERSION_CONFLICT", message, null);

    private static ApiErrorBody BranchRequired() => new("NOT_ALLOWED", "A branch is required.", null);

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? NormalizeKind(string? kind)
    {
        if (string.IsNullOrWhiteSpace(kind))
        {
            return null;
        }

        var upper = kind.Trim().ToUpperInvariant();
        return upper is "BANK" or "WALLET" ? upper : null;
    }

    // ---------------------------------------------------------------- mapping

    private static CompanyDto ToDto(CompanyRow row) =>
        new(row.Id, row.Name, row.NameAr, row.Country, row.IsActive, row.RowVersion, row.ProductCount);

    private static CategoryDto ToDto(CategoryRow row) =>
        new(row.Id, row.NameEn, row.NameAr, row.ParentId, row.ParentName, row.IsActive, row.RowVersion, row.ProductCount);

    private static StorageLocationDto ToDto(StorageLocationRow row) =>
        new(row.Id, row.LocationCode, row.Zone, row.Cabinet, row.Shelf, row.Bin, row.Description, row.IsActive,
            row.RowVersion, row.ProductCount);

    private static DoctorDto ToDto(DoctorRow row) =>
        new(row.Id, row.FullName, row.Clinic, row.Phone, row.License, row.IsActive, row.RowVersion,
            row.PrescriptionCount);

    private static CourierDto ToDto(CourierRow row) =>
        new(row.Id, row.FullName, row.Phone, row.IsActive, row.RowVersion, row.DeliveryCount);

    private static PaymentAccountDto ToDto(PaymentAccountRow row) =>
        new(row.Id, row.Name, row.Kind, row.AccountNumber, row.HolderName, row.IsActive, row.RowVersion);

    // ---------------------------------------------------------------- the rows

    private sealed record CompanyRow(Guid Id, string Name, string? NameAr, string? Country, bool IsActive,
        int RowVersion, int ProductCount);

    private sealed record CompanyProductRow(Guid Id, string Sku, string NameEn, string NameAr, bool IsActive,
        decimal SellingPrice);

    private sealed record CategoryRow(Guid Id, string NameEn, string? NameAr, Guid? ParentId, string? ParentName,
        bool IsActive, int RowVersion, int ProductCount);

    private sealed record StorageLocationRow(Guid Id, string LocationCode, string? Zone, string? Cabinet,
        string? Shelf, string? Bin, string? Description, bool IsActive, int RowVersion, int ProductCount);

    private sealed record DoctorRow(Guid Id, string FullName, string? Clinic, string? Phone, string? License,
        bool IsActive, int RowVersion, int PrescriptionCount);

    private sealed record DoctorPrescriptionRow(Guid Id, string PrescriptionNumber, string PatientName,
        DateOnly IssueDate, string Status);

    private sealed record CourierRow(Guid Id, string FullName, string Phone, bool IsActive, int RowVersion,
        int DeliveryCount);

    private sealed record PaymentAccountRow(Guid Id, string Name, string Kind, string? AccountNumber,
        string? HolderName, bool IsActive, int RowVersion);
}
