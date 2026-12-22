namespace Pharmacy.IntegrationTests;

/// <summary>
/// A shift is one shared register resource, so the tests that open, move cash in and close one
/// must not run beside each other or beside another test that closes the register's shift.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ShiftCollection
{
    public const string Name = "shift-register";
}
