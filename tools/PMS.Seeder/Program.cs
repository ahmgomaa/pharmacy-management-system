using Microsoft.EntityFrameworkCore;
using PMS.Domain.Modules.Identity;
using PMS.Domain.Modules.Organization;
using PMS.Infrastructure.Persistence;
using PMS.Infrastructure.Security;

const string AdminUsername = "admin";
const string AdminPassword = "Admin#2026";
const string AdminRoleName = "System Administrator";
const string BranchCode = "MAIN";

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
    ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(connectionString).Options;
await using var db = new PmsDbContext(options);

var catalog = new (string Code, string Module, string Description)[]
{
    ("users.manage", "Identity", "Create, update and disable users and roles"),
    ("settings.manage", "Identity", "Change system settings"),
    ("backup.create", "Operations", "Run a database backup"),
    ("backup.restore", "Operations", "Restore from a backup"),
    ("audit.view", "Operations", "Read the audit log"),
    ("medicines.view", "Catalog", "View medicines and prices"),
    ("medicines.create", "Catalog", "Create medicines"),
    ("medicines.edit", "Catalog", "Edit medicines"),
    ("inventory.view", "Inventory", "View stock balances"),
    ("inventory.adjust", "Inventory", "Adjust stock"),
    ("sales.view", "Sales", "View sales"),
    ("sales.create", "Sales", "Create a sale")
};

var adminPermissionCodes = new[]
{
    "users.manage", "settings.manage", "backup.create", "backup.restore", "audit.view", "medicines.view"
};

var existingCodes = await db.Permissions.Select(x => x.Code).ToListAsync();
var addedPermissions = 0;
foreach (var (code, module, description) in catalog)
{
    if (existingCodes.Contains(code))
    {
        continue;
    }

    db.Permissions.Add(new Permission { Code = code, Module = module, Description = description });
    addedPermissions++;
}

var role = await db.Roles.SingleOrDefaultAsync(x => x.Name == AdminRoleName);
if (role is null)
{
    role = new Role { Name = AdminRoleName, Description = "Configuration, users, permissions and backups" };
    db.Roles.Add(role);
}

var branch = await db.Branches.SingleOrDefaultAsync(x => x.Code == BranchCode);
if (branch is null)
{
    branch = new Branch { Code = BranchCode, NameEn = "Main Pharmacy", NameAr = "الصيدلية الرئيسية", Phone = null };
    db.Branches.Add(branch);
}

await db.SaveChangesAsync();

var permissionsByCode = await db.Permissions.ToDictionaryAsync(x => x.Code);
var assignedPermissions = await db.RolePermissions.Where(x => x.RoleId == role.Id).Select(x => x.PermissionId).ToListAsync();
foreach (var code in adminPermissionCodes)
{
    var permission = permissionsByCode[code];
    if (!assignedPermissions.Contains(permission.Id))
    {
        db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionId = permission.Id });
    }
}

var user = await db.Users.SingleOrDefaultAsync(x => x.Username == AdminUsername);
if (user is null)
{
    var hasher = new Argon2idPasswordHasher();
    user = new User
    {
        Username = AdminUsername,
        PasswordHash = hasher.Hash(AdminPassword),
        FullName = "System Administrator",
        IsActive = true,
        MustChangePassword = false
    };
    db.Users.Add(user);
}

await db.SaveChangesAsync();

if (!await db.UserRoles.AnyAsync(x => x.UserId == user.Id && x.RoleId == role.Id))
{
    db.UserRoles.Add(new UserRole { UserId = user.Id, RoleId = role.Id });
}

if (!await db.BranchUsers.AnyAsync(x => x.UserId == user.Id && x.BranchId == branch.Id))
{
    db.BranchUsers.Add(new BranchUser { UserId = user.Id, BranchId = branch.Id, IsDefault = true });
}

await db.SaveChangesAsync();

Console.WriteLine($"permissions added: {addedPermissions}");
Console.WriteLine($"role: {role.Name}");
Console.WriteLine($"branch: {branch.Code} ({branch.Id})");
Console.WriteLine($"user: {AdminUsername} ({user.Id})");
Console.WriteLine($"permissions granted to role: {adminPermissionCodes.Length}");
