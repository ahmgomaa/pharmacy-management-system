using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Modules.Admin;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The administration screen's one path: this terminal's own database, through <see cref="IAdminStore"/>, plus the
/// connection test that asks the database beside the program what it is. A failure is said out loud rather than
/// asked of a server that is not there.
/// </summary>
public sealed class AdminGateway(Func<IAdminStore>? storeFactory, SessionContext session,
    Func<Pharmacy.Infrastructure.Persistence.PmsDbContext>? contextFactory = null)
{
    public string? UnavailableReason { get; private set; }

    /// <summary>What the screen says when this terminal cannot reach its own database.</summary>
    public string UnreachableSentence =>
        "This terminal cannot reach its own database"
        + (string.IsNullOrWhiteSpace(UnavailableReason) ? "." : " (" + UnavailableReason + ").")
        + " Check that the database is running on this machine, then try again. Nothing was sent to a server.";

    private ApiResult<T> Unreachable<T>() =>
        ApiResult<T>.Fail(new ApiErrorBody("NO_DATABASE", UnreachableSentence, null), 503);

    public Task<ApiResult<AdminUserPage>> GetUsersAsync(string? query, int page, int pageSize,
        CancellationToken cancellationToken) =>
        Call(store => store.GetUsersAsync(query, page, pageSize, cancellationToken));

    public Task<ApiResult<RoleCatalogDto>> GetRolesAsync(CancellationToken cancellationToken) =>
        Call(store => store.GetRolesAsync(cancellationToken));

    public Task<ApiResult<IReadOnlyList<SystemSettingDto>>> GetSettingsAsync(CancellationToken cancellationToken) =>
        Call(store => store.GetSettingsAsync(cancellationToken));

    /// <summary>The registers of this branch, each with the drawer its shift opens against.</summary>
    public Task<ApiResult<IReadOnlyList<RegisterDto>>> GetRegistersAsync(CancellationToken cancellationToken) =>
        Call(store => store.GetRegistersAsync(cancellationToken));

    public Task<ApiResult<RegisterDto>> CreateRegisterAsync(string registerCode, string registerName,
        CancellationToken cancellationToken) =>
        Call(store => store.CreateRegisterAsync(registerCode, registerName, cancellationToken));

    public Task<ApiResult<RegisterDto>> UpdateRegisterAsync(Guid id, string registerName, bool isActive,
        int rowVersion, CancellationToken cancellationToken) =>
        Call(store => store.UpdateRegisterAsync(id, registerName, isActive, rowVersion, cancellationToken));

    /// <summary>
    /// One call through the store. A store that is not configured is a terminal with no database, and a throw is
    /// the database not answering: both end in the same sentence, never in a server.
    /// </summary>
    private async Task<ApiResult<T>> Call<T>(Func<IAdminStore, Task<ApiResult<T>>> call)
    {
        if (storeFactory is null)
        {
            UnavailableReason ??= "no database connection is configured on this terminal";
            return Unreachable<T>();
        }

        try
        {
            var result = await call(storeFactory());
            UnavailableReason = result.IsSuccess ? null : result.Error?.Message;
            return result;
        }
        catch (Exception exception)
        {
            UnavailableReason = "the database did not answer: " + exception.GetBaseException().Message;
            return Unreachable<T>();
        }
    }

    public async Task<LocalDatabaseProbe> ProbeDatabaseAsync(CancellationToken cancellationToken)
    {
        if (contextFactory is null)
        {
            return new LocalDatabaseProbe
            {
                Answered = false,
                Error = "No database connection on this terminal."
            };
        }

        try
        {
            await using var database = contextFactory();
            // One string rather than three columns: the answer is read the same way every other one-value
            // query in the program is, and a probe that cannot be read fails here instead of at the screen.
            var line = await database.Database.SqlQuery<string>($"""
                SELECT current_database() || '|' || coalesce(host(inet_server_addr()), 'local socket')
                       || '|' || coalesce(inet_server_port(), 0)::text AS "Value"
                """).SingleAsync(cancellationToken);

            var parts = (line ?? string.Empty).Split('|');
            return new LocalDatabaseProbe
            {
                Answered = parts.Length == 3,
                Database = parts.Length > 0 ? parts[0] : string.Empty,
                Host = parts.Length > 1 ? parts[1] : string.Empty,
                Port = parts.Length > 2 && int.TryParse(parts[2], out var port) ? port : 0
            };
        }
        catch (Exception exception)
        {
            return new LocalDatabaseProbe
            {
                Answered = false,
                Error = exception.GetBaseException().Message
            };
        }
    }

    /// <summary>What the terminal's database said about itself: its name, and where it is listening.</summary>
    public sealed class LocalDatabaseProbe
    {
        public bool Answered { get; set; }

        /// <summary>Why the database could not be asked, when it could not. Empty when it answered.</summary>
        public string? Error { get; set; }

        public string Database { get; set; } = string.Empty;
        public string Host { get; set; } = string.Empty;
        public int Port { get; set; }

        public string Where => Port > 0
            ? Host + ":" + Port.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : Host;
    }
}
