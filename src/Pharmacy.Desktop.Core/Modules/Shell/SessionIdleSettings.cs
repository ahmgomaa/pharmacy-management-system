using Microsoft.EntityFrameworkCore;
using Pharmacy.Desktop.Core.Data;

namespace Pharmacy.Desktop.Core.Modules.Shell;

/// <summary>
/// Reads security.session_idle_timeout_minutes from the terminal's own settings, where the seeder writes it.
/// The terminal talks to PostgreSQL directly, so this is the same table the settings screen writes; a copy that
/// cannot answer keeps the default rather than standing open.
/// </summary>
public static class SessionIdleSettings
{
    public const string SettingKey = "security.session_idle_timeout_minutes";

    public static TimeSpan Read(PharmacyDatabase? database)
    {
        if (database is null)
        {
            return IdleSignOut.DefaultTimeout;
        }

        try
        {
            using var db = database.CreateContext();

            // The value is JSONB and the seeder writes a bare number, so its text is the minutes.
            var minutes = db.Database
                .SqlQuery<string?>($"""
                    SELECT setting_value::text AS "Value"
                    FROM system_settings
                    WHERE setting_key = {SettingKey} AND branch_id IS NULL
                    """)
                .FirstOrDefault();

            return IdleSignOut.TimeoutFrom(minutes);
        }
        catch (Exception)
        {
            // A terminal whose database is not answering yet is a sign-in problem, not an idle one: it gets the
            // seeded timeout, and the shell says what is wrong elsewhere.
            return IdleSignOut.DefaultTimeout;
        }
    }
}
