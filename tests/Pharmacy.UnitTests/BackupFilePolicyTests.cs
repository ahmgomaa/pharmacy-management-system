using Pharmacy.Domain.Rules;

namespace Pharmacy.UnitTests;

/// <summary>
/// The rules that decide what a backup file is called, which file counts as one of ours and which
/// copies fall outside the number the pharmacy keeps. No database and no PostgreSQL needed.
/// </summary>
public sealed class BackupFilePolicyTests
{
    /// <summary>
    /// Two offsets, neither of them the machine's own on most machines, so a name that quietly fell back
    /// to the runner's zone fails here rather than on the Windows job.
    /// </summary>
    [Theory]
    [InlineData(2)]
    [InlineData(-5)]
    public void A_backup_name_carries_the_date_and_the_time(int offsetHours)
    {
        var createdAt = new DateTimeOffset(2026, 12, 22, 7, 45, 12, TimeSpan.FromHours(offsetHours));

        var name = BackupFilePolicy.DumpFileName(createdAt);

        Assert.Equal("pms-backup-2026-12-22_07-45-12.dump", name);
        Assert.True(BackupFilePolicy.IsBackupFileName(name));
    }

    /// <summary>
    /// A name holds the wall time it was written with and no offset, so it reads back as this machine's
    /// own time. The caller hands in local time, which is what makes the round trip hold.
    /// </summary>
    [Fact]
    public void The_timestamp_reads_back_from_the_name()
    {
        var createdAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).ToLocalTime();
        var name = BackupFilePolicy.DumpFileName(createdAt);

        Assert.True(BackupFilePolicy.TryParseCreatedAt(name, out var parsed));
        Assert.Equal(createdAt.ToString("yyyy-MM-dd HH:mm:ss"), parsed.ToString("yyyy-MM-dd HH:mm:ss"));
    }

    [Theory]
    [InlineData("nightly.dump")]
    [InlineData("pms-backup-2026-12-22.dump")]
    [InlineData("pms-backup-2026-12-22_07-45-12.sql")]
    [InlineData("other-app-backup-2026-12-22_07-45-12.dump")]
    [InlineData("")]
    public void A_file_that_is_not_named_like_a_backup_is_refused(string fileName)
    {
        Assert.False(BackupFilePolicy.IsBackupFileName(fileName));
    }

    [Fact]
    public void A_name_cannot_carry_a_path()
    {
        Assert.False(BackupFilePolicy.IsBackupFileName(@"..\pms-backup-2026-12-22_07-45-12.dump"));
        Assert.False(BackupFilePolicy.IsBackupFileName("sub/pms-backup-2026-12-22_07-45-12.dump"));
        Assert.False(BackupFilePolicy.IsBackupFileName("C:pms-backup-2026-12-22_07-45-12.dump"));
    }

    [Fact]
    public void The_manifest_sits_beside_its_dump()
    {
        Assert.Equal("pms-backup-2026-12-22_07-45-12.manifest.json",
            BackupFilePolicy.ManifestFileName("pms-backup-2026-12-22_07-45-12.dump"));
    }

    [Fact]
    public void Only_the_newest_copies_inside_the_limit_stay()
    {
        var entries = new[]
        {
            new BackupFileEntry("pms-backup-2026-12-20_08-00-00.dump", new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero), 10),
            new BackupFileEntry("pms-backup-2026-12-21_08-00-00.dump", new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero), 10),
            new BackupFileEntry("pms-backup-2026-12-22_08-00-00.dump", new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero), 10)
        };

        var expired = BackupFilePolicy.SelectExpired(entries, 2);

        Assert.Single(expired);
        Assert.Equal("pms-backup-2026-12-20_08-00-00.dump", expired[0].FileName);
    }

    [Fact]
    public void The_backup_just_taken_is_never_the_one_deleted()
    {
        var fresh = new BackupFileEntry("pms-backup-2026-12-22_09-00-00.dump", new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero), 10);
        var entries = new[]
        {
            new BackupFileEntry("pms-backup-2026-12-21_08-00-00.dump", new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero), 10),
            new BackupFileEntry("pms-backup-2026-12-22_08-00-00.dump", new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero), 10),
            fresh
        };

        var expired = BackupFilePolicy.SelectExpired(entries, 1, fresh.FileName);

        Assert.DoesNotContain(expired, entry => entry.FileName == fresh.FileName);
        Assert.Equal(2, expired.Count);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(7, 7)]
    [InlineData(9999, 500)]
    public void The_number_kept_stays_inside_its_limits(int asked, int expected)
    {
        Assert.Equal(expected, BackupFilePolicy.ClampKeepCount(asked));
    }
}
