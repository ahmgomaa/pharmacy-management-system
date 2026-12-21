using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Pharmacy.Domain.Modules.Catalog;
using Pharmacy.Domain.Modules.Finance;
using Pharmacy.Domain.Modules.Identity;
using Pharmacy.Domain.Modules.Operations;
using Pharmacy.Domain.Modules.Organization;

namespace Pharmacy.Infrastructure.Persistence;

public sealed class PmsDbContext(DbContextOptions<PmsDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<BranchUser> BranchUsers => Set<BranchUser>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Register> Registers => Set<Register>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<LoginEvent> LoginEvents => Set<LoginEvent>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SystemSetting> SystemSettings => Set<SystemSetting>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<CashContainer> CashContainers => Set<CashContainer>();
    public DbSet<MedicineRoute> MedicineRoutes => Set<MedicineRoute>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var ipConverter = new ValueConverter<string?, IPAddress?>(
            v => string.IsNullOrWhiteSpace(v) ? null : ParseIpOrNull(v),
            v => v == null ? null : v.ToString());

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.Username).HasColumnName("username").HasMaxLength(80).IsRequired();
            entity.Property(x => x.PasswordHash).HasColumnName("password_hash").IsRequired();
            entity.Property(x => x.FullName).HasColumnName("full_name").HasMaxLength(150).IsRequired();
            entity.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(30);
            entity.Property(x => x.LicenseNumber).HasColumnName("license_number").HasMaxLength(60);
            entity.Property(x => x.IsActive).HasColumnName("is_active");
            entity.Property(x => x.MustChangePassword).HasColumnName("must_change_password");
            entity.Property(x => x.FailedLoginCount).HasColumnName("failed_login_count");
            entity.Property(x => x.LockedUntil).HasColumnName("locked_until");
            entity.Property(x => x.LastLoginAt).HasColumnName("last_login_at");
            entity.Property(x => x.DeletedAt).HasColumnName("deleted_at");
            entity.Property(x => x.RowVersion).HasColumnName("row_version").IsConcurrencyToken();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            entity.HasIndex(x => x.Username).IsUnique();
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.ToTable("roles");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.Name).HasColumnName("name").HasMaxLength(80).IsRequired();
            entity.Property(x => x.Description).HasColumnName("description");
            entity.Property(x => x.IsReadOnly).HasColumnName("is_read_only");
            entity.Property(x => x.CreatedAt).HasColumnName("created_at");
            entity.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<Permission>(entity =>
        {
            entity.ToTable("permissions");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.Code).HasColumnName("code").HasMaxLength(100).IsRequired();
            entity.Property(x => x.Module).HasColumnName("module").HasMaxLength(50).IsRequired();
            entity.Property(x => x.Description).HasColumnName("description");
            entity.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<UserRole>(entity =>
        {
            entity.ToTable("user_roles");
            entity.HasKey(x => new { x.UserId, x.RoleId });
            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.RoleId).HasColumnName("role_id");
            entity.Property(x => x.AssignedBy).HasColumnName("assigned_by");
            entity.Property(x => x.AssignedAt).HasColumnName("assigned_at");
        });

        modelBuilder.Entity<RolePermission>(entity =>
        {
            entity.ToTable("role_permissions");
            entity.HasKey(x => new { x.RoleId, x.PermissionId });
            entity.Property(x => x.RoleId).HasColumnName("role_id");
            entity.Property(x => x.PermissionId).HasColumnName("permission_id");
        });

        modelBuilder.Entity<BranchUser>(entity =>
        {
            entity.ToTable("branch_users");
            entity.HasKey(x => new { x.BranchId, x.UserId });
            entity.Property(x => x.BranchId).HasColumnName("branch_id");
            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.IsDefault).HasColumnName("is_default");
            entity.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<Branch>(entity =>
        {
            entity.ToTable("branches");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.Code).HasColumnName("code").HasMaxLength(30).IsRequired();
            entity.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(150).IsRequired();
            entity.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(150);
            entity.Property(x => x.Address).HasColumnName("address");
            entity.Property(x => x.Phone).HasColumnName("phone").HasMaxLength(30);
            entity.Property(x => x.Timezone).HasColumnName("timezone").HasMaxLength(60);
            entity.Property(x => x.IsActive).HasColumnName("is_active");
            entity.Property(x => x.RowVersion).HasColumnName("row_version").IsConcurrencyToken();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            entity.HasIndex(x => x.Code).IsUnique();
        });

        modelBuilder.Entity<Register>(entity =>
        {
            entity.ToTable("registers");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.BranchId).HasColumnName("branch_id");
            entity.Property(x => x.RegisterCode).HasColumnName("register_code").HasMaxLength(30).IsRequired();
            entity.Property(x => x.RegisterName).HasColumnName("register_name").HasMaxLength(100).IsRequired();
            entity.Property(x => x.IsActive).HasColumnName("is_active");
            entity.Property(x => x.RowVersion).HasColumnName("row_version").IsConcurrencyToken();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            entity.HasIndex(x => new { x.BranchId, x.RegisterCode }).IsUnique();
        });

        modelBuilder.Entity<UserSession>(entity =>
        {
            entity.ToTable("user_sessions");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.TokenHash).HasColumnName("token_hash").IsRequired();
            entity.Property(x => x.TokenType).HasColumnName("token_type").HasMaxLength(30).IsRequired();
            entity.Property(x => x.DeviceName).HasColumnName("device_name").HasMaxLength(120);
            entity.Property(x => x.Workstation).HasColumnName("workstation").HasMaxLength(120);
            entity.Property(x => x.IpAddress).HasColumnName("ip_address").HasColumnType("inet").HasConversion(ipConverter);
            entity.Property(x => x.StartedAt).HasColumnName("started_at");
            entity.Property(x => x.LastSeenAt).HasColumnName("last_seen_at");
            entity.Property(x => x.ExpiresAt).HasColumnName("expires_at");
            entity.Property(x => x.RevokedAt).HasColumnName("revoked_at");
            entity.Property(x => x.RevokedReason).HasColumnName("revoked_reason").HasMaxLength(200);
            entity.HasIndex(x => x.TokenHash).IsUnique();
        });

        modelBuilder.Entity<LoginEvent>(entity =>
        {
            entity.ToTable("login_events");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.UsernameAttempted).HasColumnName("username_attempted").HasMaxLength(80).IsRequired();
            entity.Property(x => x.Workstation).HasColumnName("workstation").HasMaxLength(120);
            entity.Property(x => x.Result).HasColumnName("result").HasMaxLength(20).IsRequired();
            entity.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(200);
            entity.Property(x => x.OccurredAt).HasColumnName("occurred_at");
        });

        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("audit_logs");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.BranchId).HasColumnName("branch_id");
            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.Action).HasColumnName("action").HasMaxLength(100).IsRequired();
            entity.Property(x => x.EntityName).HasColumnName("entity_name").HasMaxLength(80).IsRequired();
            entity.Property(x => x.EntityId).HasColumnName("entity_id");
            entity.Property(x => x.OldValuesJson).HasColumnName("old_values").HasColumnType("jsonb");
            entity.Property(x => x.NewValuesJson).HasColumnName("new_values").HasColumnType("jsonb");
            entity.Property(x => x.Result).HasColumnName("result").HasMaxLength(20).IsRequired();
            entity.Property(x => x.SessionId).HasColumnName("session_id");
            entity.Property(x => x.ApproverId).HasColumnName("approver_id");
            entity.Property(x => x.ApprovalRequestId).HasColumnName("approval_request_id");
            entity.Property(x => x.Workstation).HasColumnName("workstation").HasMaxLength(120);
            entity.Property(x => x.IpAddress).HasColumnName("ip_address").HasColumnType("inet").HasConversion(ipConverter);
            entity.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<SystemSetting>(entity =>
        {
            entity.ToTable("system_settings");
            entity.HasKey(x => x.SettingKey);
            entity.Property(x => x.SettingKey).HasColumnName("setting_key").HasMaxLength(100);
            entity.Property(x => x.BranchId).HasColumnName("branch_id");
            entity.Property(x => x.SettingValueJson).HasColumnName("setting_value").HasColumnType("jsonb").IsRequired();
            entity.Property(x => x.Description).HasColumnName("description");
            entity.Property(x => x.RowVersion).HasColumnName("row_version").IsConcurrencyToken();
            entity.Property(x => x.UpdatedBy).HasColumnName("updated_by");
            entity.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<IdempotencyRecord>(entity =>
        {
            entity.ToTable("idempotency_records");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(120).IsRequired();
            entity.Property(x => x.UserId).HasColumnName("user_id");
            entity.Property(x => x.Operation).HasColumnName("operation").HasMaxLength(100).IsRequired();
            entity.Property(x => x.RequestHash).HasColumnName("request_hash").HasMaxLength(128).IsRequired();
            entity.Property(x => x.HttpStatus).HasColumnName("http_status");
            entity.Property(x => x.ResponsePayloadJson).HasColumnName("response_payload").HasColumnType("jsonb");
            entity.Property(x => x.Status).HasColumnName("status").HasMaxLength(20).IsRequired();
            entity.Property(x => x.CreatedAt).HasColumnName("created_at");
            entity.Property(x => x.CompletedAt).HasColumnName("completed_at");
            entity.HasIndex(x => x.IdempotencyKey).IsUnique();
        });

        modelBuilder.Entity<CashContainer>(entity =>
        {
            entity.ToTable("cash_containers");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.BranchId).HasColumnName("branch_id");
            entity.Property(x => x.RegisterId).HasColumnName("register_id");
            entity.Property(x => x.ContainerType).HasColumnName("container_type").HasMaxLength(25).IsRequired();
            entity.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(100).IsRequired();
            entity.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(100).IsRequired();
            entity.Property(x => x.IsActive).HasColumnName("is_active");
        });

        modelBuilder.Entity<MedicineRoute>(entity =>
        {
            entity.ToTable("medicine_routes");
            entity.HasKey(x => x.Code);
            entity.Property(x => x.Code).HasColumnName("code").HasMaxLength(40);
            entity.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(80).IsRequired();
            entity.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(80);
        });

        modelBuilder.Entity<ExpenseCategory>(entity =>
        {
            entity.ToTable("expense_categories");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).HasColumnName("id");
            entity.Property(x => x.NameEn).HasColumnName("name_en").HasMaxLength(100).IsRequired();
            entity.Property(x => x.NameAr).HasColumnName("name_ar").HasMaxLength(100).IsRequired();
            entity.Property(x => x.AccountId).HasColumnName("account_id");
            entity.Property(x => x.IsActive).HasColumnName("is_active");
        });
    }

    private static IPAddress? ParseIpOrNull(string value) =>
        IPAddress.TryParse(value, out var ip) ? ip : null;
}
