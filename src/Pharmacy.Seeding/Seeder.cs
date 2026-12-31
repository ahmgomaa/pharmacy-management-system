using Microsoft.EntityFrameworkCore;
using Pharmacy.Domain.Modules.Catalog;
using Pharmacy.Domain.Modules.Finance;
using Pharmacy.Domain.Modules.Identity;
using Pharmacy.Domain.Modules.Operations;
using Pharmacy.Domain.Modules.Organization;
using Pharmacy.Infrastructure.Persistence;
using Pharmacy.Infrastructure.Security;

namespace Pharmacy.Seeding;

/// <summary>
/// The reference data the program needs before anyone can sign in: roles and their permissions, the branch,
/// the register and its drawer, routes, categories, settings, and the first administrator.
/// </summary>
/// <remarks>
/// This used to be a console program the installer ran. The portable build carries no second executable, so
/// the body lives here and both callers use it: the installer through Program, the program itself on its
/// first run. It is idempotent - it asks the database what it already has - because a first run that dies
/// half way must be safe to start again.
/// </remarks>
public static class Seeder
{

    /// <summary>
    /// Every permission the installer seeds, in one place. The catalogue is what the installer writes and what
    /// the tests check against, so adding a permission is one edit rather than an edit and a broken count.
    /// </summary>
    public static readonly (string Code, string Module, string Description)[] Catalog =
    [
        // Sales & POS
        ("sales.view", "Sales", "View sales and invoice history"),
        ("sales.create", "Sales", "Create and commit POS sales"),
        ("sales.discount", "Sales", "Apply or request discounts above threshold"),
        ("sales.refund", "Sales", "Process or request sales returns and refunds"),
        ("sales.cancel", "Sales", "Reverse or cancel committed sales"),
        ("sales.edit", "Sales", "Correct a posted sale by its invoice number"),
        ("sales.override_credit_limit", "Sales", "Override customer credit limit with reason"),
        ("sales.refund_override_tender", "Sales", "Refund using a different tender than original sale"),
        // Catalog & Pricing
        ("medicines.view", "Catalog", "View medicines, prices, and equivalents"),
        ("medicines.create", "Catalog", "Create medicines"),
        ("medicines.edit", "Catalog", "Edit medicines, units, barcodes, and equivalents"),
        ("medicines.change_price", "Catalog", "Change selling price with mandatory reason"),
        // Inventory & Shortages
        ("inventory.view", "Inventory", "View stock balances, expiry, and shortages"),
        ("inventory.view_cost", "Inventory", "View purchase costs and margins"),
        ("inventory.adjust", "Inventory", "Submit stock counts, shelf locations, and adjustments"),
        ("inventory.approve_adjustment", "Inventory", "Approve stock counts and adjustments (SoD enforced)"),
        // Purchasing
        ("purchases.view", "Purchasing", "View suppliers, purchase orders, and receipts"),
        ("purchases.create", "Purchasing", "Create suppliers, purchase orders, and returns"),
        ("purchases.receive", "Purchasing", "Receive goods and post supplier invoices"),
        ("purchases.approve", "Purchasing", "Approve purchase orders and purchase/expiry returns"),
        ("purchases.edit", "Purchasing", "Edit a posted purchase invoice"),
        // Customers
        ("customers.view", "Customers", "View customer profiles"),
        ("customers.manage", "Customers", "Create and update customers, credit limits, and PDPL consent"),
        // Prescriptions & Clinical
        ("prescriptions.view", "Clinical", "View prescriptions and 180-day medication history"),
        ("prescriptions.manage", "Clinical", "Create and attach prescriptions"),
        ("prescriptions.validate", "Clinical", "Validate prescriptions for dispensing"),
        ("clinical.override_interaction", "Clinical", "Override blocked drug interactions with audit reason"),
        ("clinical.view_controlled", "Clinical", "View MED-014 controlled-substance register"),
        // Basic data
        ("basicdata.view", "Basic data", "View companies, categories, shelves, doctors, couriers and payment accounts"),
        ("basicdata.manage", "Basic data", "Create, update and deactivate companies, categories, shelves, doctors, couriers and payment accounts"),
        // Finance & Approvals
        ("finance.view", "Finance", "View cash containers, statements, and journal entries"),
        ("finance.manage_payments", "Finance", "Record payments, allocations, and cash transfers"),
        ("finance.manage_expenses", "Finance", "Record pharmacy expenses"),
        ("finance.view_profit", "Finance", "View gross and operating profit reports"),
        ("approvals.view", "Approvals", "View approval inbox"),
        // Identity & Operations
        ("users.manage", "Identity", "Create, update, disable users, and assign roles"),
        ("settings.manage", "Identity", "Change system settings and run imports"),
        ("backup.create", "Operations", "Run a database backup"),
        ("backup.restore", "Operations", "Restore from a backup"),
        ("audit.view", "Operations", "Read the append-only audit log"),
        // R2 Owner Read-Only View
        ("owner.view_summary", "Owner", "Read-only branch summary over HTTPS (R2)")
    ];

    public static async Task<int> RunAsync(string[] args)
    {
    const string AdminUsername = "admin";
    const string CiAdminPassword = "Admin#2026";
    const string AdminRoleName = "System Administrator";
    const string BranchCode = "MAIN";
    const string DefaultRegisterCode = "POS-1";

    // The admin password. A fixed one is only acceptable where the database is thrown away at the end of the
    // run, so it comes from an argument or the environment, and only an explicit CI flag allows the fixed
    // value. Otherwise the seeder generates one and prints it once: a known admin password in a program a
    // pharmacy might actually install stops being a demo the first time somebody uses it for real.
    var ciMode = args.Any(argument => argument is "--ci" or "-ci")
        || string.Equals(Environment.GetEnvironmentVariable("PMS_CI"), "1", StringComparison.Ordinal);

    var adminPassword = args
            .FirstOrDefault(argument => argument.StartsWith("--admin-password=", StringComparison.Ordinal))?
            .Split('=', 2)[1]
        ?? Environment.GetEnvironmentVariable("PMS_ADMIN_PASSWORD");

    var adminPasswordWasGenerated = false;
    if (string.IsNullOrWhiteSpace(adminPassword))
    {
        if (ciMode)
        {
            adminPassword = CiAdminPassword;
        }
        else
        {
            adminPassword = GeneratePassword();
            adminPasswordWasGenerated = true;
        }
    }

    var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
        ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

    var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(connectionString).Options;
    await using var db = new PmsDbContext(options);

    var catalog = Catalog;


    var roleGrants = new Dictionary<string, string[]>
    {
        [AdminRoleName] =
        [
            "users.manage", "settings.manage", "backup.create", "backup.restore", "audit.view",
            "medicines.view", "medicines.create", "medicines.edit", "medicines.change_price"
        ],
        ["Pharmacist"] =
        [
            "sales.view", "sales.create", "sales.discount", "sales.refund", "sales.cancel", "sales.edit",
            "medicines.view", "medicines.create", "medicines.edit", "medicines.change_price",
            "basicdata.view",
            "inventory.view", "inventory.approve_adjustment",
            // The pharmacist is the one who runs the day the guide describes: they take in what the supplier
            // delivers and record what leaves the drawer. Without these two the role could open both screens
            // and have the save refused, which is a role that cannot do the job the program gives it.
            "purchases.receive", "finance.manage_expenses",
            "customers.view", "customers.manage",
            "prescriptions.view", "prescriptions.manage", "prescriptions.validate",
            "clinical.override_interaction", "clinical.view_controlled", "approvals.view"
        ],
        // The counter submits counts and never approves one; the pharmacist approves and never counts. The two
        // roles are the two halves of the four-eyes rule, so an installed program with these two accounts can
        // finish a count that found a difference - and neither account can finish it alone.
        ["Cashier"] =
        [
            "sales.view", "sales.create", "medicines.view", "inventory.view", "inventory.adjust",
            "customers.view"
        ],
        ["Inventory Manager"] =
        [
            "medicines.view", "medicines.create", "medicines.edit",
            "inventory.view", "inventory.view_cost", "inventory.adjust",
            "purchases.view", "purchases.create", "purchases.receive", "approvals.view"
        ],
        ["Pharmacy Manager"] =
        [
            "sales.view", "sales.create", "sales.discount", "sales.refund", "sales.cancel", "sales.edit",
            "sales.override_credit_limit", "sales.refund_override_tender",
            "medicines.view", "medicines.create", "medicines.edit", "medicines.change_price",
            "inventory.view", "inventory.view_cost", "inventory.adjust", "inventory.approve_adjustment",
            "purchases.view", "purchases.create", "purchases.receive", "purchases.approve", "purchases.edit",
            "customers.view", "customers.manage",
            "prescriptions.view", "clinical.override_interaction", "clinical.view_controlled",
            "finance.view", "finance.manage_payments", "finance.manage_expenses", "finance.view_profit",
            "approvals.view", "audit.view"
        ],
        ["Purchasing Officer"] =
        [
            "medicines.view", "inventory.view", "inventory.view_cost",
            "purchases.view", "purchases.create", "purchases.receive"
        ],
        ["Accountant"] =
        [
            "sales.view", "medicines.view", "inventory.view", "inventory.view_cost",
            "finance.view", "finance.manage_payments", "finance.manage_expenses", "finance.view_profit"
        ],
        ["Auditor"] =
        [
            "sales.view", "medicines.view", "inventory.view", "inventory.view_cost",
            "prescriptions.view", "clinical.view_controlled",
            "finance.view", "finance.view_profit", "audit.view"
        ],
        ["Owner (read-only)"] =
        [
            "owner.view_summary"
        ]
    };

    // 1. Permissions catalog
    var existingCodes = await db.Permissions.Select(x => x.Code).ToHashSetAsync();
    var addedPermissions = 0;
    foreach (var (code, module, description) in catalog)
    {
        if (existingCodes.Contains(code)) continue;
        db.Permissions.Add(new Permission { Code = code, Module = module, Description = description });
        addedPermissions++;
    }

    // 2. Roles (ensure Admin role exists even if DDL seeds were skipped)
    var existingRoles = await db.Roles.ToDictionaryAsync(x => x.Name);
    foreach (var roleName in roleGrants.Keys)
    {
        if (existingRoles.ContainsKey(roleName)) continue;
        var roleEntity = new Role
        {
            Name = roleName,
            Description = $"{roleName} role",
            IsReadOnly = roleName is "Auditor" or "Owner (read-only)"
        };
        db.Roles.Add(roleEntity);
        existingRoles[roleName] = roleEntity;
    }

    // 3. Main branch
    var branch = await db.Branches.SingleOrDefaultAsync(x => x.Code == BranchCode);
    if (branch is null)
    {
        branch = new Branch
        {
            Code = BranchCode,
            NameEn = "Main Pharmacy",
            NameAr = "الصيدلية الرئيسية",
            Timezone = "Africa/Cairo"
        };
        db.Branches.Add(branch);
    }

    await db.SaveChangesAsync();

    // 4. Role -> Permission mappings
    var permissionsByCode = await db.Permissions.ToDictionaryAsync(x => x.Code);
    var existingRolePermissions = await db.RolePermissions
        .Select(x => new { x.RoleId, x.PermissionId })
        .ToListAsync();
    var rolePermSet = existingRolePermissions.Select(x => (x.RoleId, x.PermissionId)).ToHashSet();

    var addedRoleGrants = 0;
    foreach (var (roleName, codes) in roleGrants)
    {
        var role = existingRoles[roleName];
        var effectiveCodes = roleName == AdminRoleName ? permissionsByCode.Keys.ToArray() : codes;
        foreach (var code in effectiveCodes)
        {
            var permission = permissionsByCode[code];
            if (rolePermSet.Contains((role.Id, permission.Id))) continue;
            db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionId = permission.Id });
            rolePermSet.Add((role.Id, permission.Id));
            addedRoleGrants++;
        }
    }

    // 5a. Default supplier so goods receipts can be posted in a fresh install
    var supplierCount = await db.Database
        .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM suppliers")
        .SingleAsync();
    if (supplierCount == 0)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO suppliers (supplier_code, name, phone, is_active)
            VALUES ('SUP-001', 'Default Supplier', NULL, TRUE)
            """);
        Console.WriteLine("supplier: SUP-001 Default Supplier");
    }

    // 5. Default register + 3 Egyptian pharmacy cash containers
    var register = await db.Registers.SingleOrDefaultAsync(x => x.BranchId == branch.Id && x.RegisterCode == DefaultRegisterCode);
    if (register is null)
    {
        register = new Register
        {
            BranchId = branch.Id,
            RegisterCode = DefaultRegisterCode,
            RegisterName = "Counter 1"
        };
        db.Registers.Add(register);
        await db.SaveChangesAsync();
    }

    var existingContainers = await db.CashContainers
        .Where(x => x.BranchId == branch.Id)
        .ToListAsync();

    var containersToEnsure = new (string Type, Guid? RegisterId, string NameEn, string NameAr)[]
    {
        (CashContainerTypes.Drawer, register.Id, "Main Till Drawer", "درج الكاشير الرئيسي"),
        (CashContainerTypes.PharmacySafe, null, "Pharmacy Safe", "خزينة الصيدلية"),
        (CashContainerTypes.OwnerSafe, null, "Owner Safe", "خزينة المنزل")
    };

    var addedContainers = 0;
    foreach (var (type, regId, nameEn, nameAr) in containersToEnsure)
    {
        if (existingContainers.Any(c => c.ContainerType == type && c.RegisterId == regId)) continue;
        db.CashContainers.Add(new CashContainer
        {
            BranchId = branch.Id,
            RegisterId = regId,
            ContainerType = type,
            NameEn = nameEn,
            NameAr = nameAr
        });
        addedContainers++;
    }

    // 6. Medicine routes lookup (16 normalized Egyptian catalog routes)
    var routes = new (string Code, string NameEn, string NameAr)[]
    {
        ("ORAL", "Oral", "فموي"),
        ("INJECTION", "Injection", "حقن"),
        ("INJECTION_IV", "Intravenous", "وريدي"),
        ("INJECTION_IM", "Intramuscular", "عضلي"),
        ("INJECTION_SC", "Subcutaneous", "تحت الجلد"),
        ("TOPICAL", "Topical", "موضعي"),
        ("OPHTHALMIC", "Ophthalmic", "للعين"),
        ("OTIC", "Otic", "للأذن"),
        ("NASAL", "Nasal", "للأنف"),
        ("INHALATION", "Inhalation", "استنشاق"),
        ("RECTAL", "Rectal", "شرجي"),
        ("VAGINAL", "Vaginal", "مهبلي"),
        ("SUBLINGUAL", "Sublingual", "تحت اللسان"),
        ("TRANSDERMAL", "Transdermal", "عبر الجلد"),
        ("DENTAL", "Dental", "للأسنان"),
        ("OTHER", "Other", "أخرى")
    };

    var existingRoutes = await db.MedicineRoutes.Select(x => x.Code).ToHashSetAsync();
    var addedRoutes = 0;
    foreach (var (code, nameEn, nameAr) in routes)
    {
        if (existingRoutes.Contains(code)) continue;
        db.MedicineRoutes.Add(new MedicineRoute { Code = code, NameEn = nameEn, NameAr = nameAr });
        addedRoutes++;
    }

    // 7. Default expense categories
    var expenseCategories = new (string NameEn, string NameAr)[]
    {
        ("Rent", "إيجار"),
        ("Utilities", "كهرباء ومياه وإنترنت"),
        ("Salaries", "رواتب وأجور"),
        ("Supplies", "مستلزمات تشغيل"),
        ("Delivery", "مصاريف توصيل"),
        ("Maintenance", "صيانة"),
        ("Miscellaneous", "مصروفات متنوعة")
    };

    var existingExpCats = await db.ExpenseCategories.Select(x => x.NameEn).ToHashSetAsync();
    var addedExpCats = 0;
    foreach (var (nameEn, nameAr) in expenseCategories)
    {
        if (existingExpCats.Contains(nameEn)) continue;
        db.ExpenseCategories.Add(new ExpenseCategory { NameEn = nameEn, NameAr = nameAr });
        addedExpCats++;
    }

    // 8. Default system settings
    var defaultSettings = new (string Key, string ValueJson, string Description)[]
    {
        ("locale.default", "\"ar-EG\"", "Default UI language (ar-EG or en-US)"),
        ("currency.code", "\"EGP\"", "Branch currency code"),
        ("pos.cash_rounding_increment", "0.00", "Optional cash rounding increment (e.g. 0.05 or 0.25; 0.00 disabled)"),
        ("pos.max_cashier_discount_pct", "0.00", "Maximum discount % a cashier can apply without approval"),
        ("clinical.interaction_block_severity", "\"CONTRAINDICATED\"", "Minimum interaction severity requiring override permission"),
        ("catalog.ref_price_variance_pct", "5.0", "Reference price variance warning threshold percentage"),
        ("security.session_idle_timeout_minutes", "15", "Default terminal lock/idle timeout in minutes"),
        ("returns.standard_window_days", "14", "Default return eligibility window in days"),
        ("inventory.dead_stock_idle_days", "90", "Idle days threshold for dead-stock (rawakid) report")
    };

    var existingSettingKeys = await db.SystemSettings.Select(x => x.SettingKey).ToHashSetAsync();
    var addedSettings = 0;
    foreach (var (key, valueJson, description) in defaultSettings)
    {
        if (existingSettingKeys.Contains(key)) continue;
        db.SystemSettings.Add(new SystemSetting
        {
            SettingKey = key,
            SettingValueJson = valueJson,
            Description = description
        });
        addedSettings++;
    }

    // 9. Admin user
    var adminRole = existingRoles[AdminRoleName];
    var user = await db.Users.SingleOrDefaultAsync(x => x.Username == AdminUsername);
    if (user is null)
    {
        var hasher = new Argon2idPasswordHasher();
        user = new User
        {
            Username = AdminUsername,
            PasswordHash = hasher.Hash(adminPassword),
            FullName = "System Administrator",
            IsActive = true,
            // A password this program made up has to be replaced at first sign-in. A password a person typed,
            // here or in the installer, is already theirs and is not forced.
            MustChangePassword = adminPasswordWasGenerated
        };
        db.Users.Add(user);
        await db.SaveChangesAsync();

        if (adminPasswordWasGenerated)
        {
            Console.WriteLine($"admin: generated password (shown once, change it at first sign-in): {adminPassword}");
        }
        else if (ciMode && adminPassword == CiAdminPassword)
        {
            Console.WriteLine("admin: CI database, fixed password Admin#2026. This database is disposable; do not install from it.");
        }
    }

    if (!await db.UserRoles.AnyAsync(x => x.UserId == user.Id && x.RoleId == adminRole.Id))
    {
        db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = adminRole.Id });
    }

    if (!await db.BranchUsers.AnyAsync(x => x.UserId == user.Id && x.BranchId == branch.Id))
    {
        db.BranchUsers.Add(new BranchUser { UserId = user.Id, BranchId = branch.Id, IsDefault = true });
    }

    await db.SaveChangesAsync();

    // 10. The staff a pharmacy actually has. A stock count with a difference waits for a second person by the
    // schema's own rule, so an install with one account can count and never approve - the four-eyes rule becomes
    // a screen that cannot finish its job. The installer sets these passwords; when it does not, each account
    // gets one made up here and printed once, the same way a generated admin password is. A fixed pair that signs
    // in is a guessable pair, and a program a pharmacy installs for real is not a demonstration. The fixed pair
    // survives only in the disposable CI database, which is thrown away with the run. Every one of them is
    // marked to be changed at first sign-in.
    var staff = new (string Username, string PasswordEnv, string CiPassword, string Role, string FullName)[]
    {
        ("pharmacist", "PMS_PHARMACIST_PASSWORD", "Pharmacist#2026", "Pharmacist", "Pharmacist"),
        ("cashier", "PMS_CASHIER_PASSWORD", "Cashier#2026", "Cashier", "Cashier")
    };

    foreach (var person in staff)
    {
        var staffUser = await db.Users.SingleOrDefaultAsync(x => x.Username == person.Username);
        if (staffUser is null)
        {
            var password = Environment.GetEnvironmentVariable(person.PasswordEnv);
            var passwordWasGenerated = false;
            if (string.IsNullOrWhiteSpace(password))
            {
                if (ciMode)
                {
                    password = person.CiPassword;
                }
                else
                {
                    password = GeneratePassword();
                    passwordWasGenerated = true;
                }
            }

            staffUser = new User
            {
                Username = person.Username,
                PasswordHash = new Argon2idPasswordHasher().Hash(password),
                FullName = person.FullName,
                IsActive = true,
                MustChangePassword = true
            };
            db.Users.Add(staffUser);
            await db.SaveChangesAsync();

            if (passwordWasGenerated)
            {
                Console.WriteLine($"{person.Username}: generated password (shown once, change it at first sign-in): {password}");
            }
            else if (ciMode && password == person.CiPassword)
            {
                Console.WriteLine($"{person.Username}: CI database, fixed password {password}. This database is disposable; do not install from it.");
            }
        }

        if (existingRoles.TryGetValue(person.Role, out var staffRole)
            && !await db.UserRoles.AnyAsync(x => x.UserId == staffUser.Id && x.RoleId == staffRole.Id))
        {
            db.UserRoles.Add(new UserRole { UserId = staffUser.Id, RoleId = staffRole.Id });
        }

        if (!await db.BranchUsers.AnyAsync(x => x.UserId == staffUser.Id && x.BranchId == branch.Id))
        {
            db.BranchUsers.Add(new BranchUser { UserId = staffUser.Id, BranchId = branch.Id, IsDefault = true });
        }
    }

    await db.SaveChangesAsync();

    Console.WriteLine($"permissions added: {addedPermissions}");
    Console.WriteLine($"role grants added: {addedRoleGrants}");
    Console.WriteLine($"branch: {branch.Code} ({branch.Id})");
    Console.WriteLine($"register: {register.RegisterCode} ({register.Id})");
    Console.WriteLine($"cash containers added: {addedContainers}");
    Console.WriteLine($"medicine routes added: {addedRoutes}");
    Console.WriteLine($"expense categories added: {addedExpCats}");
    Console.WriteLine($"system settings added: {addedSettings}");
    Console.WriteLine($"user: {AdminUsername} ({user.Id})");

    return 0;

    /// <summary>
    /// A password nobody has to remember and nobody else can guess: four groups of four from an alphabet without
    /// the characters people mistype, with a symbol and a digit guaranteed so the program's own rules accept it.
    /// </summary>
    static string GeneratePassword()
    {
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
        const string digits = "23456789";
        const string symbols = "!@#$%^&*";
        var random = System.Security.Cryptography.RandomNumberGenerator.GetItems<char>(letters + digits + symbols, 16);
        var text = new string(random);
        return $"{text[..4]}-{text[4..8]}-{text[8..12]}-{text[12..16]}{digits[Random.Shared.Next(digits.Length)]}{symbols[Random.Shared.Next(symbols.Length)]}";
    }

    }
}
