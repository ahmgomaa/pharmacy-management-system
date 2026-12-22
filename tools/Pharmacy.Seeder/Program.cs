using Pharmacy.Seeding;

namespace Pharmacy.Seeder;

/// <summary>The console entry point, kept for the installer and for a scripted setup.</summary>
public static class Program
{
    public static Task<int> Main(string[] args) => Pharmacy.Seeding.Seeder.RunAsync(args);
}
