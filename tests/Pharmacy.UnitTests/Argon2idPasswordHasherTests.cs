using Pharmacy.Infrastructure.Security;

namespace Pharmacy.UnitTests;

public sealed class Argon2idPasswordHasherTests
{
    private readonly Argon2idPasswordHasher hasher = new();

    [Fact]
    public void Hash_returns_argon2id_string_without_the_password()
    {
        var hash = hasher.Hash("Admin#2026");

        Assert.StartsWith("argon2id$", hash);
        Assert.DoesNotContain("Admin#2026", hash);
        Assert.Equal(6, hash.Split('$').Length);
    }

    [Fact]
    public void Verify_accepts_the_original_password()
    {
        var hash = hasher.Hash("Admin#2026");

        Assert.True(hasher.Verify("Admin#2026", hash));
    }

    [Fact]
    public void Verify_rejects_a_different_password()
    {
        var hash = hasher.Hash("Admin#2026");

        Assert.False(hasher.Verify("admin#2026", hash));
    }

    [Fact]
    public void Two_hashes_of_the_same_password_use_different_salts()
    {
        var first = hasher.Hash("Admin#2026");
        var second = hasher.Hash("Admin#2026");

        Assert.NotEqual(first, second);
        Assert.True(hasher.Verify("Admin#2026", second));
    }

    [Fact]
    public void Verify_rejects_a_malformed_hash()
    {
        Assert.False(hasher.Verify("Admin#2026", "not-a-hash"));
    }
}
