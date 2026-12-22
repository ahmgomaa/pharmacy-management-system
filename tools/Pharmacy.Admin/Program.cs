using Microsoft.EntityFrameworkCore;
using Pharmacy.Domain.Modules.Identity;
using Pharmacy.Domain.Modules.Organization;
using Pharmacy.Infrastructure.Persistence;
using Pharmacy.Infrastructure.Security;

// Creates the first administrator, or gives an existing one a new password.
//
// The seeder creates the admin account so that a fresh database has someone to sign in as, and it
// uses the same password on every machine. This tool is what a real install runs afterwards: the
// owner types a password of their own, it is hashed here, and nothing else about the account changes.
// It is idempotent - run it again with the same name and the password is simply set again, which is
// also how a forgotten password is recovered.
//
//   set PMS_ADMIN_PASSWORD=...            (the install script does this from a prompt)
//   dotnet run --project tools/Pharmacy.Admin -- --username admin
//
// Optional: PMS_ADMIN_FULL_NAME, PMS_ADMIN_BRANCH (defaults: "System Administrator", "MAIN").
// Connection: ConnectionStrings__Pms, the same variable every other tool and the tests read.

const string AdminRoleName = "System Administrator";

string? ArgValue(string name)
{
    var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && args.Length > index + 1 && !args[index + 1].StartsWith("--", StringComparison.Ordinal)
        ? args[index + 1]
        : null;
}

var username = (ArgValue("--username")
    ?? Environment.GetEnvironmentVariable("PMS_ADMIN_USERNAME")
    ?? "admin").Trim();
var fullName = (ArgValue("--full-name")
    ?? Environment.GetEnvironmentVariable("PMS_ADMIN_FULL_NAME")
    ?? "System Administrator").Trim();
var branchCode = (ArgValue("--branch")
    ?? Environment.GetEnvironmentVariable("PMS_ADMIN_BRANCH")
    ?? "MAIN").Trim();
var password = Environment.GetEnvironmentVariable("PMS_ADMIN_PASSWORD");

if (string.IsNullOrWhiteSpace(username))
{
    Console.Error.WriteLine("admin: the user name is empty. Pass --username <name>.");
    return 2;
}

if (string.IsNullOrWhiteSpace(password))
{
    Console.Error.WriteLine("admin: no password given. Set PMS_ADMIN_PASSWORD before running this tool.");
    return 2;
}

if (password.Length < 8)
{
    Console.Error.WriteLine($"admin: that password is {password.Length} characters. Use at least 8.");
    return 3;
}

var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Pms")
    ?? "Host=localhost;Port=5432;Database=pms;Username=postgres;Password=postgres";

var options = new DbContextOptionsBuilder<PmsDbContext>().UseNpgsql(connectionString).Options;
await using var db = new PmsDbContext(options);

if (!await db.Database.CanConnectAsync())
{
    Console.Error.WriteLine($"admin: cannot reach the database at {connectionString}. Is PostgreSQL running?");
    return 4;
}

// The role and the branch are what the seeder normally leaves behind. Both are created here when they
// are missing, so this tool also works on a database whose seeding was interrupted.
var role = await db.Roles.SingleOrDefaultAsync(x => x.Name == AdminRoleName);
if (role is null)
{
    role = new Role { Name = AdminRoleName, Description = $"{AdminRoleName} role" };
    db.Roles.Add(role);
    Console.WriteLine($"role created: {AdminRoleName}");
}

var branch = await db.Branches.SingleOrDefaultAsync(x => x.Code == branchCode);
if (branch is null)
{
    branch = new Branch
    {
        Code = branchCode,
        NameEn = "Main Pharmacy",
        NameAr = "الصيدلية الرئيسية",
        Timezone = "Africa/Cairo"
    };
    db.Branches.Add(branch);
    Console.WriteLine($"branch created: {branchCode}");
}

await db.SaveChangesAsync();

var hasher = new Argon2idPasswordHasher();
var user = await db.Users.SingleOrDefaultAsync(x => x.Username == username);
var created = user is null;

if (user is null)
{
    user = new User
    {
        Username = username,
        PasswordHash = hasher.Hash(password),
        FullName = fullName,
        IsActive = true,
        MustChangePassword = false
    };
    db.Users.Add(user);
}
else
{
    // Setting the password also lifts a lock and clears the failed-attempt counter: someone who
    // could not get in is exactly who runs this.
    user.PasswordHash = hasher.Hash(password);
    user.IsActive = true;
    user.MustChangePassword = false;
    user.FailedLoginCount = 0;
    user.LockedUntil = null;
    user.UpdatedAt = DateTimeOffset.UtcNow;
    if (!string.IsNullOrWhiteSpace(fullName) && fullName != "System Administrator")
    {
        user.FullName = fullName;
    }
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

Console.WriteLine($"admin: {(created ? "created" : "password set for")} '{user.Username}' ({user.Id})");
Console.WriteLine($"admin: role {AdminRoleName}, branch {branch.Code} ({branch.Id})");
return 0;
