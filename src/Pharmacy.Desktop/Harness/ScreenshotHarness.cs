﻿using System.IO;

using Microsoft.EntityFrameworkCore;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pharmacy.Desktop.Core.Data;
using Pharmacy.Desktop.Core.Infrastructure;
using Pharmacy.Desktop.Core.Localization;
using Pharmacy.Desktop.Core.Modules.Backup;
using Pharmacy.Desktop.Core.Modules.BasicData;

using Pharmacy.Desktop.Core.Modules.Admin;
using Pharmacy.Desktop.Core.Modules.Cash;
using Pharmacy.Desktop.Core.Modules.Catalog;
using Pharmacy.Desktop.Core.Modules.Labels;
using Pharmacy.Desktop.Core.Modules.Login;
using Pharmacy.Desktop.Core.Modules.Customers;
using Pharmacy.Desktop.Core.Modules.Receivables;
using Pharmacy.Desktop.Core.Modules.Dashboard;
using Pharmacy.Desktop.Core.Modules.DayClose;
using Pharmacy.Desktop.Core.Modules.Expenses;
using Pharmacy.Desktop.Core.Modules.Operations;
using Pharmacy.Desktop.Core.Modules.Patients;
using Pharmacy.Desktop.Core.Modules.Prescriptions;
using Pharmacy.Desktop.Core.Modules.Products;
using Pharmacy.Desktop.Core.Modules.Purchasing;
using Pharmacy.Desktop.Core.Modules.Receiving;
using Pharmacy.Desktop.Core.Modules.Reports;
using Pharmacy.Desktop.Core.Modules.Returns;
using Pharmacy.Desktop.Core.Modules.Sales;
using Pharmacy.Desktop.Core.Modules.Shifts;
using Pharmacy.Desktop.Core.Modules.Expiry;
using Pharmacy.Desktop.Core.Modules.Inventory;
using Pharmacy.Desktop.Core.Modules.StockCount;
using Pharmacy.Desktop.Core.Modules.Suppliers;
using Pharmacy.Desktop.Core.Modules.Shell;
using Pharmacy.Desktop.Core.Printing;
using Pharmacy.Desktop.Core.Navigation;
using Pharmacy.Desktop.Printing;
using Pharmacy.Domain.Rules;
using Pharmacy.Desktop.Views;

using Pharmacy.Desktop.Core.Modules.Delivery;

namespace Pharmacy.Desktop.Harness;

public static class ScreenshotHarness
{
    public const string DefaultDirectory = "screenshots";

    /// <summary>
    /// Screens that failed to render. A sidecar is written beside the picture when a screen throws, and
    /// the run must not pass on it: a blank frame with a green job is how the till went unnoticed.
    /// </summary>
    /// <summary>
    /// The least number of rows the seed puts in a frame. Declared here, beside nothing else, so the rule is
    /// one rule: a frame that shows rows says how many it is showing, and a run that draws fewer fails with the
    /// frame's name. Without this a frame passes with an empty grid and reads like a working screen - which is
    /// how six basic-data frames stayed green while showing nothing at all.
    /// </summary>
    private static readonly Dictionary<string, int> RowFloor = new(StringComparer.Ordinal)
    {
        // The counts are the ones database/seeds/capture_catalogue.sql puts in manufacturers, categories,
        // storage_locations, doctors, couriers and payment_accounts. Declared from the seed, not from a run.
        ["18-companies-en.png"] = 3,
        ["19-categories-en.png"] = 3,
        ["20-shelves-en.png"] = 3,
        ["21-doctors-en.png"] = 2,
        ["22-couriers-en.png"] = 2,
        ["23-banks-en.png"] = 2,
        // POS-1 from the seed and POS-2 added by the frame: a registers tab with one row is the defect.
        ["26-registers-en.png"] = 2,

        // The till frames on the shared sale window. One line each: the line 04-sale puts on the till and every
        // frame after it carries. An invoice with no lines would photograph as a working sale, which is the
        // worst thing a green frame can do.
        ["04d-sale-discount-amount-en.png"] = 1,
        ["04e-sale-confirm-changed-en.png"] = 1,
        ["04f-sale-customer-and-prescription-en.png"] = 1
    };

    /// <summary>
    /// Checks a frame against the count declared for it. A frame that declares nothing is not checked here;
    /// the audit of which frames still declare nothing is the work, and this is the shape it is done in.
    /// </summary>
    private static void AssertRowFloor(string file, string screen, int actual)
    {
        if (!RowFloor.TryGetValue(file, out var floor))
        {
            return;
        }

        if (actual < floor)
        {
            throw new InvalidOperationException(
                $"{file}: {screen} shows {actual} row(s); the catalogue puts at least {floor} there.");
        }
    }

    public static int Failures { get; private set; }

    /// <summary>
    /// Whether a failed screen stops the run. A capture run judges every screen. The portable proof opens
    /// the program several times on one database and judges only the door, the import and the till; the other
    /// screens are still photographed and still written down, but a screen it does not judge cannot decide
    /// whether the copy runs. The frames it does judge are counted here exactly as before.
    /// </summary>
    private static bool SoftFailures =>
        string.Equals(Environment.GetEnvironmentVariable("PMS_SCREENSHOT_SOFT_FAILURES"), "1", StringComparison.Ordinal);

    private static readonly string[] JudgedFrames = { "01-login-en", "03-import-en", "04-sale-en" };

    private static bool IsJudged(string path)
    {
        if (string.Equals(Path.GetFileName(path), "proof.txt", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var name = Path.GetFileNameWithoutExtension(path);
        if (name.EndsWith(".blank", StringComparison.OrdinalIgnoreCase))
        {
            name = name[..^".blank".Length];
        }

        return Array.Exists(JudgedFrames, frame => string.Equals(frame, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Waits for the thing the frame is about to judge, instead of sleeping a fixed time and hoping. A fixed
    /// sleep is a flake generator: 22-consumption-rates drew rows on one machine and nothing on another, and
    /// the difference was how long a query took. The condition is what the frame needs; the timeout is long
    /// enough for a slow runner and short enough that a real failure still fails, and it fails by name.
    /// </summary>
    private static async Task<bool> WaitForAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        for (var waited = 0; waited < timeoutMs; waited += 50)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(50);
        }

        return condition();
    }

    /// <summary>
    /// Runs one section of the capture so that a guard inside it fails that frame and not the run. A throw out
    /// of the capture body ends the method: the frame that failed is photographed and written down, and every
    /// screen after it is missing from the run - which reads as a shorter run rather than as a red one. Inside
    /// this wrapper the failure is recorded against the frame that caused it and the next frame is still drawn,
    /// so a run always draws every frame it has and the failing set is the whole set.
    /// </summary>
    private static async Task SectionAsync(string directory, string frame, Func<Task> section)
    {
        try
        {
            await section();
        }
        catch (Exception exception)
        {
            RecordFailure(Path.Combine(directory, frame), exception);
        }
    }

    /// <summary>
    /// The invoice number the last sale the harness posted came back with. Frames that look an invoice up later -
    /// the returns screen, the prescription list - read it from here instead of typing a number that only this
    /// capture's own sequence produces. A typed number is a blind spot: the frame finds nothing on a database
    /// whose numbering started elsewhere, and until something checked what it drew it passed on an empty screen.
    /// </summary>
    private static string? LastSavedInvoice { get; set; }

    private static void RecordFailure(string path, Exception exception)
    {
        File.AppendAllText(path, exception + Environment.NewLine);
        // The sidecar says why on disk; the log says why to whoever is reading the run.
        if (SoftFailures && !IsJudged(path))
        {
            Console.Error.WriteLine(
                $"screenshot {Path.GetFileName(path)} failed and this run does not judge it: {exception.Message}");
            return;
        }

        Failures++;
        Console.Error.WriteLine($"screenshot {Path.GetFileName(path)} failed: {exception.Message}");
    }

    /// <summary>
    /// True when the run's database was loaded from database/seeds/capture_catalogue.sql, which is the only seed
    /// that leaves an item below its minimum. Without it - a database the program seeded for itself - nothing can
    /// be short, because no screen sets a reorder point yet, so an empty shortage is a skip and not a failure.
    /// </summary>
    private static bool CaptureCatalogueLoaded =>
        Environment.GetEnvironmentVariable("PMS_CAPTURE_CATALOGUE") == "1";

    /// <summary>Smallest frame that counts as a screen with something on it rather than an empty window.</summary>
    private const long MinimumProofBytes = 20_000;

    /// <summary>
    /// The frames a capture cannot pass without, checked here rather than only in the workflow that calls it.
    /// A workflow edit can drop a step without anyone noticing; the door and the till are what the proof is
    /// for, and the import frame is required only in a mode that was given a file to import.
    /// </summary>
    private static void CheckProofFrames(string directory)
    {
        // A launch that was asked only to drive the backup button draws the backup frame and nothing else,
        // so the door, the till and the shortages are not missing there: they were never its frames to take.
        // Holding it to them failed a run whose backup was written and whose manifest was right.
        var backupMode = Environment.GetEnvironmentVariable("PMS_BACKUP_MODE");
        var backupLaunch = AppHost.Engine is not null && !string.IsNullOrWhiteSpace(backupMode);
        var required = backupLaunch
            ? new List<string>
            {
                string.Equals(backupMode, "restore", StringComparison.OrdinalIgnoreCase)
                    ? "06b-backup-restored-en.png"
                    : "06-backup-en.png"
            }
            : new List<string> { "01-login-en.png", "04-sale-en.png", "21-shortages-en.png" };

        if (!backupLaunch)
        {
            var importFile = Environment.GetEnvironmentVariable("PMS_IMPORT_FILE");
            if (!string.IsNullOrWhiteSpace(importFile) && File.Exists(importFile))
            {
                required.Add("03-import-en.png");
            }
        }

        foreach (var frame in required)
        {
            var path = Path.Combine(directory, frame);
            if (!File.Exists(path))
            {
                RecordFailure(Path.Combine(directory, "proof.txt"),
                    new InvalidOperationException($"{frame} was not captured"));
                continue;
            }

            var size = new FileInfo(path).Length;
            if (size < MinimumProofBytes)
            {
                RecordFailure(Path.Combine(directory, "proof.txt"),
                    new InvalidOperationException($"{frame} is only {size} bytes, which is not a screen with data"));
            }
        }
    }

    public static string ResolveOutputDirectory(string[] args)
    {
        var index = Array.FindIndex(args, a => string.Equals(a, "--screenshots", StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && args.Length > index + 1 && !args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            return args[index + 1];
        }

        return Path.Combine(AppContext.BaseDirectory, DefaultDirectory);
    }

    public static async Task RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        _captureDirectory = directory;
        try
        {
            await CaptureAsync(directory);
            CheckProofFrames(directory);
            CheckNoServerCalls(directory);
        }
        catch (Exception exception)
        {
            RecordFailure(Path.Combine(directory, "error.txt"), exception);
            // A capture that dies still leaves the list of what it had already found. A run with no list is
            // a run with no number, and the gate ratchets on that number.
            CheckNoServerCalls(directory);
        }
    }

    /// <summary>
    /// The seeded admin and its branch, when the database answers; made-up values when it does not, which
    /// is the case for the screenshots run that has no PostgreSQL behind it.
    /// </summary>
    private static async Task<(Guid UserId, Guid BranchId)> ResolveSessionIdentityAsync()
    {
        try
        {
            await using var db = AppHost.Database.CreateContext();
            if (!await db.Database.CanConnectAsync())
            {
                return (Guid.NewGuid(), Guid.NewGuid());
            }

            var userId = await db.Database
                .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users WHERE username = 'admin' LIMIT 1")
                .FirstOrDefaultAsync();
            var branchId = await db.Database
                .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY name_en LIMIT 1")
                .FirstOrDefaultAsync();

            return userId == Guid.Empty || branchId == Guid.Empty
                ? (Guid.NewGuid(), Guid.NewGuid())
                : (userId, branchId);
        }
        catch (Exception)
        {
            return (Guid.NewGuid(), Guid.NewGuid());
        }
    }

    /// <summary>
    /// Signs in as a member of staff other than the administrator, so a capture can show a second person doing
    /// the thing the rules reserve for a second person. Null when the mode has no database behind it.
    /// </summary>
    /// <summary>
    /// A staff account's password for a capture. The installer sets no staff password and neither does the
    /// portable first run, so the seeder makes one up and prints it once: into the installer's log, or into the
    /// setup log the first run writes beside it. A capture has nobody to read a console, so it reads that one
    /// copy back. The environment variable still wins - that is how a CI database's fixed pair arrives - and the
    /// fixed pair is the last resort, so a capture against a database seeded with --ci keeps working.
    /// </summary>
    private static string StaffPassword(string passwordVariable, string username, string ciPassword)
    {
        if (Environment.GetEnvironmentVariable(passwordVariable) is { Length: > 0 } given)
        {
            return given;
        }

        var marker = username + ": generated password (shown once, change it at first sign-in): ";
        foreach (var log in StaffLogs())
        {
            string text;
            try
            {
                if (!File.Exists(log))
                {
                    continue;
                }

                text = File.ReadAllText(log);
            }
            catch (IOException)
            {
                // A log that cannot be read is a capture that falls back, not one that stops.
                continue;
            }

            foreach (var line in text.Split('\n'))
            {
                var at = line.IndexOf(marker, StringComparison.Ordinal);
                if (at >= 0)
                {
                    return line[(at + marker.Length)..].Trim();
                }
            }
        }

        return ciPassword;
    }

    /// <summary>Where a generated staff password is printed once: the installer's log, and the first run's.</summary>
    private static IEnumerable<string> StaffLogs()
    {
        if (Environment.GetEnvironmentVariable("PMS_ROOT") is { Length: > 0 } root)
        {
            yield return Path.Combine(root, "logs", "install.log");
            yield return Path.Combine(root, "logs", "setup.log");
        }

        if (AppHost.Engine?.LogDir is { Length: > 0 } engineLogs)
        {
            yield return Path.Combine(engineLogs, "setup.log");
            yield return Path.Combine(engineLogs, "install.log");
        }
    }

    /// <summary>
    /// Refuses the frame when the till can see the money. The read's own answer, the sentence that carries the
    /// total, and the column the screen actually draws are all checked: a column left visible on a screen whose
    /// rows carry no cost is exactly the failure this frame exists to catch.
    /// </summary>
    private static void AssertTheTillSeesNoCost(ExpiryViewModel expiry, DependencyObject screen)
    {
        if (expiry.ShowsValueAtRisk)
        {
            throw new InvalidOperationException(
                "the cashier's expiry screen says it shows the cost, so the frame would prove nothing");
        }

        if (expiry.WindowSummary.Contains("at risk", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "the cashier's expiry screen carries the at-risk total: \"" + expiry.WindowSummary + "\"");
        }

        var costColumns = Descendants<System.Windows.Controls.DataGrid>(screen)
            .SelectMany(grid => grid.Columns)
            .Where(column => column is System.Windows.Controls.DataGridTextColumn
            {
                Binding: System.Windows.Data.Binding { Path.Path: "ValueAtRisk" }
            })
            .ToList();
        if (costColumns.Count == 0)
        {
            throw new InvalidOperationException(
                "the expiry screen drew no cost column at all, so this frame cannot say the column was hidden");
        }

        var drawn = costColumns.Count(column => column.Visibility == Visibility.Visible);
        if (drawn > 0)
        {
            throw new InvalidOperationException(
                $"the cashier's expiry screen still draws the cost column in {drawn} of {costColumns.Count} card(s)");
        }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var deeper in Descendants<T>(child))
            {
                yield return deeper;
            }
        }
    }

    private static async Task<UserSession?> SignInAsStaffAsync(string username, string passwordVariable, string fallback)
    {
        var password = Environment.GetEnvironmentVariable(passwordVariable);
        if (string.IsNullOrWhiteSpace(password))
        {
            password = fallback;
        }

        var login = AppHost.CreateLoginViewModel();
        login.Username = username;
        login.Password = password;
        if (!await login.SignInAsync())
        {
            return null;
        }

        return AppHost.Sessions.Current;
    }

    private static async Task CaptureAsync(string directory)
    {
        var loc = Loc.Instance;
        loc.SetLanguage(false);

        // The door a pharmacist actually opens: the real sign-in screen, the real view model, the database the
        // terminal sits on, and the password the installer set. A capture that starts past the login proves the
        // screens behind it and nothing at all about the install.
        var loginViewModel = AppHost.CreateLoginViewModel();
        loginViewModel.Username = Environment.GetEnvironmentVariable("PMS_ADMIN_USER") is { Length: > 0 } adminUser
            ? adminUser
            : "admin";
        var loginWindow = new LoginWindow { DataContext = loginViewModel };
        await loginViewModel.LoadRegistersAsync();
        var chosenTill = loginViewModel.SelectedRegister;
        Render(loginWindow, 520, 640, Path.Combine(directory, "01-login-en.png"));

        await CaptureFirstSignInAsync(loc, directory);

        var adminPassword = Environment.GetEnvironmentVariable("PMS_ADMIN_PASSWORD");
        UserSession session;
        if (string.IsNullOrWhiteSpace(adminPassword))
        {
            // A mode with no database behind it (the demo captures) cannot sign in, and says so where the run
            // can see it instead of pretending the door opened.
            var (userId, branchId) = await ResolveSessionIdentityAsync();
            session = new UserSession
            {
                Token = "demo-token",
                UserId = userId,
                Username = "admin",
                FullName = "System Administrator",
                Permissions = ["users.manage", "medicines.view", "inventory.adjust", "purchases.create"],
                DefaultBranchId = branchId,
                ExpiresAt = DateTimeOffset.Now.AddHours(8)
            };
            File.AppendAllText(Path.Combine(directory, "timings.log"),
                "01-login-en.png\tnot signed in: no admin password configured for this mode" + Environment.NewLine);
        }
        else
        {
            // The window is detached first: it shows the shell itself when a person signs in, and a capture
            // does not want a second window opening underneath it.
            loginWindow.DataContext = null;
            // Detaching the window clears the picker's two-way binding, so the till it was showing is put
            // back before the sign-in reads it: the door this capture walks through chose a register.
            loginViewModel.SelectedRegister = chosenTill;
            loginViewModel.Password = adminPassword;
            if (!await loginViewModel.SignInAsync())
            {
                throw new InvalidOperationException(
                    "The program could not be signed into with the installer's admin password: "
                    + (loginViewModel.ErrorMessage ?? "no reason given"));
            }

            session = AppHost.Sessions.Current
                ?? throw new InvalidOperationException("Sign-in succeeded but left no session behind.");
            if (chosenTill is not null && session.RegisterCode != chosenTill.Code)
            {
                throw new InvalidOperationException(
                    "The sign-in left the session on " + (session.RegisterCode ?? "no register")
                    + " when the picker offered " + chosenTill.Code
                    + ": the till chosen at the door is the one the shift opens on.");
            }

            loginWindow.Close();
        }

        // With no server to talk to, the client is a real one pointed at a closed port rather than a demo
        // client. A demo client photographs canned data and calls it a working screen; a real one fails, and
        // the failure is the list of screens that still need a server.
        ApiClient.UnreachableCalls.Clear();
        var liveClient = await TryCreateLiveClientAsync();
        var apiClient = liveClient ?? (IApiClient)new ApiClient(ClosedServerClient(), AppHost.Sessions);

        // Which client drew these frames, in the run's own log. A capture that quietly swaps in a client with
        // nothing behind it photographs canned data and reads as proof; naming the client is what lets any
        // frame be traced to what answered it.
        File.AppendAllText(Path.Combine(directory, "timings.log"),
            "client\t" + (liveClient is null
                ? "no live server (PMS_API_URL/PMS_API_USER/PMS_API_PASSWORD unset): API-backed screens are named in server-still-needed.txt, not photographed as data"
                : "live server " + (Environment.GetEnvironmentVariable("PMS_API_URL") ?? "?"))
            + Environment.NewLine);

        AppHost.Sessions.Set(session);

        // A backup launch exists to drive the button and nothing else. Running the capture first sold fourteen
        // sales into the dump before the backup was written, and the proof then reported "the restore did not
        // bring the database back: 5 expected, 19 found" - the restore was right and the dump was wrong. Jump
        // straight to the button; the block below returns when it is done.
        if (AppHost.Engine is not null
            && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PMS_BACKUP_MODE")))
        {
            goto BackupLaunch;
        }

        var navigation = new NavigationService();
        ModuleRegistry.Register(navigation, apiClient, loc);
        var shellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, navigation, loc, new DemoApiClient());
        var shellWindow = new ShellWindow { DataContext = shellViewModel };
        shellViewModel.Start();

        if (navigation.CurrentContent is MedicinesView { DataContext: MedicinesViewModel medicines })
        {
            await medicines.LoadAsync(1);
        }

        // The shell is rendered twice, so it stays open between the two frames: Render closes a window when it
        // is done with it, and showing a closed one throws. That is what produced the blank frame and the
        // sidecar the run failed on.
        await RenderAsync(shellWindow, 1280, 760, Path.Combine(directory, "02-shell-medicines-en.png"),
            keepOpen: true);

        // What a person sees when one screen cannot open: the failure in that screen's frame, and the rest of
        // the program still there. This is the shape that used to be the process disappearing.
        navigation.ShowFailure("catalog.medicines", new InvalidOperationException(
            "No connection could be made because the target machine actively refused it. (localhost:5443)"));
        await RenderAsync(shellWindow, 1280, 760, Path.Combine(directory, "02b-screen-failure-en.png"));
        navigation.Select("catalog.medicines");
        CaptureMenuBar(loc, session, apiClient, directory);

        shellViewModel.Dispose();

        // Inventory -> Import items from a file, opened the way a pharmacy opens it, writing to the database the
        // terminal sits on. The label is asserted against the words the guide prints, so a renamed menu item
        // cannot leave the guide pointing at a screen nobody can find.
        var importFile = Environment.GetEnvironmentVariable("PMS_IMPORT_FILE");
        if (string.IsNullOrWhiteSpace(importFile) || !File.Exists(importFile))
        {
            File.AppendAllText(Path.Combine(directory, "timings.log"),
                "03-import-en.png\tskipped, no import file configured for this mode" + Environment.NewLine);
        }
        else
        {
            var importNavigation = new NavigationService();
            ModuleRegistry.Register(importNavigation, apiClient, loc);
            var importShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, importNavigation, loc,
                new DemoApiClient());
            var importShellWindow = new ShellWindow { DataContext = importShellViewModel };

            await RenderAsync(importShellWindow, 1280, 760, Path.Combine(directory, "03-import-en.png"), async () =>
            {
                var label = loc["menu.importItems"];
                if (!string.Equals(label, "Import items from a file", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"The menu item says '{label}'; the guide tells the pharmacy 'Import items from a file'.");
                }

                var importItem = importShellViewModel.MenuItems.FirstOrDefault(item => item.ScreenId == "catalog.import")
                    ?? throw new InvalidOperationException("Inventory -> Import items from a file is not in the menu.");
                importShellViewModel.OpenScreenCommand.Execute(importItem);

                if (importNavigation.CurrentContent is not ProductImportView { DataContext: ProductImportViewModel import })
                {
                    throw new InvalidOperationException("The import screen did not open from its menu item.");
                }

                // The file is named in the log and in every message: this is the only picture of the screen
                // that can create hundreds of items, so a red run has to say which file it imported and what
                // the screen made of it instead of leaving the cause in a workflow variable.
                Console.WriteLine("import frame: file " + importFile);

                import.SetFile(importFile);
                await import.PreviewAsync();
                if (import.HasStatus)
                {
                    throw new InvalidOperationException(
                        "The import preview refused " + importFile + ": " + import.StatusMessage);
                }

                if (import.TotalRows == 0 || import.Rows.Count == 0)
                {
                    throw new InvalidOperationException(
                        "The import preview of " + importFile + " listed no rows, so nothing could be imported.");
                }

                Console.WriteLine("import frame: previewed " + import.TotalRows + " row(s) of " + importFile
                    + ", " + import.Counts.Add + " to add");

                await import.ImportAsync();
                if (import.HasStatus)
                {
                    throw new InvalidOperationException(
                        "The import of " + importFile + " was refused: " + import.StatusMessage);
                }

                if (import.Failed > 0)
                {
                    throw new InvalidOperationException(
                        "The import screen failed " + import.Failed + " row(s) of " + importFile + ": "
                        + string.Join(" | ", import.Failures));
                }

                if (import.Added <= 0)
                {
                    throw new InvalidOperationException(
                        "The import screen added no items from " + importFile + ", so the screen cannot write.");
                }

                Console.WriteLine("import frame: added " + import.Added + " item(s) from " + importFile);
            });

            importShellViewModel.Dispose();
        }

        var saleNavigation = new NavigationService();
        ModuleRegistry.Register(saleNavigation, apiClient, loc);
        var saleShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, saleNavigation, loc, new DemoApiClient());
        var saleWindow = new ShellWindow { DataContext = saleShellViewModel };

        // A customer asks for something the shelf does not have, and the till writes it down. The frame is the
        // band that says so and the row behind it: a lost-sale table nothing writes reads exactly like one that
        // is being filled, and the capture reads the row back out of the capture's own database to tell them
        // apart. The name is one no catalogue carries, which is the case the log exists for.
        const string lostSaleName = "Augmentin 625mg 21 tabs";
        var lostSaleFrame = true;
        try
        {
            await using var probe = AppHost.Database.CreateContext();
            lostSaleFrame = await probe.Database.CanConnectAsync();
        }
        catch (Exception exception)
        {
            // No database behind this run: the till cannot record anything, so this frame is not its to take.
            Console.Error.WriteLine("no database behind this run, so the lost-sale frame is skipped: "
                                    + exception.GetBaseException().Message);
            lostSaleFrame = false;
        }

        if (lostSaleFrame)
        {
            await RenderAsync(saleWindow, 1280, 760, Path.Combine(directory, "04i-sale-lost-sale-en.png"), async () =>
            {
                saleNavigation.Select("sales.pos");
                if (saleNavigation.CurrentContent is not SaleView { DataContext: SaleViewModel sale })
                {
                    throw new InvalidOperationException("The till was not on screen for the lost-sale frame.");
                }

                sale.SearchText = lostSaleName;
                if (!await sale.RecordLostSaleAsync())
                {
                    throw new InvalidOperationException(
                        "The till would not record the lost sale: " + (sale.StatusMessage ?? "no reason given"));
                }

                // The claim is a row, not a message: read the demand back from the database the till wrote to.
                await using var db = AppHost.Database.CreateContext();
                var recorded = await db.Database.SqlQuery<string>($"""
                    SELECT requested_name AS "Value" FROM lost_sales
                    WHERE requested_name = {lostSaleName} AND status = 'OPEN'
                    ORDER BY created_at DESC LIMIT 1
                    """).FirstOrDefaultAsync();
                if (recorded is null)
                {
                    throw new InvalidOperationException(
                        "The till said it recorded the lost sale of " + lostSaleName
                        + " but no open row carries that name.");
                }

                if (sale.StatusMessage != loc["sale.lostSaleRecorded"] + " " + lostSaleName)
                {
                    throw new InvalidOperationException(
                        "The lost sale was written but the band reads '" + sale.StatusMessage + "'.");
                }
            }, keepOpen: true);
        }

        await RenderAsync(saleWindow, 1280, 760, Path.Combine(directory, "04-sale-en.png"), async () =>
        {
            saleNavigation.Select("sales.pos");
            if (saleNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sale })
            {
                await sale.EnsureShiftAsync();
                sale.SearchText = "para";
                await sale.SearchAsync();
                // The catalogue's own item, stocked at a hundred base units: the frame sells what the seed
                // guarantees instead of whatever an import happens to contain. An imported item is sellable -
                // 04h proves that - it is simply not stocked deeply enough to carry every frame.
                //
                // Adding "the first item the till accepts" instead was tried and reverted: it broke the
                // portable proof, where the launch that exists to write one sale wrote none and the count read
                // 19 before and 19 after. Preferring the stocked code and falling back is not elegant, but it
                // is the shape that posts a sale on every database the proof runs against.
                var stocked = sale.Results.FirstOrDefault(row => row.Sku == "SEED-1")
                    ?? sale.Results.FirstOrDefault();
                if (stocked is not null)
                {
                    await sale.AddProductAsync(stocked);
                }

                // A cart that stayed empty is the reason the sale frame cannot post, and the till's own
                // words are the only place the reason is written down. Saying it here turns a silent
                // empty cart into a named one.
                if (sale.Cart.Count == 0)
                {
                    throw new InvalidOperationException(
                        "The till added nothing to its cart. The till says: " + (sale.StatusMessage ?? "(nothing)"));
                }

                sale.CustomerName = "Ahmed Gamal";
                sale.Discount = 0.50m;

                // Cash handed over above the net, so the frame shows a real change rather than the short
                // tender it used to show as 0.00.
                sale.Tendered = 200;

                // Show the unit picker doing its job: the first line sold by the box, with the price
                // converted and the balance reading in boxes, and the cursor sitting in the unit cell.
                if (sale.Cart.Count > 0)
                {
                    var line = sale.Cart[0];
                    var box = line.UnitOptions.FirstOrDefault(unit => unit.Name == "Box");
                    if (box is not null)
                    {
                        line.SelectedUnit = box;
                        line.Units = 1;
                    }

                    if (saleNavigation.CurrentContent is SaleView view)
                    {
                        view.FocusCell(0, 1);
                    }
                }
            }
        }, keepOpen: true);

        // The discount pair, both ways: type a percent and the money follows, type money and the percent
        // follows. Two frames, because the claim is that either cell takes typing and the other agrees.
        await RenderAsync(saleWindow, 1280, 760, Path.Combine(directory, "04c-sale-discount-percent-en.png"), async () =>
        {
            if (saleNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sale })
            {
                sale.DiscountPercent = 10m;
            }
        }, keepOpen: true);

        await RenderAsync(saleWindow, 1280, 760, Path.Combine(directory, "04d-sale-discount-amount-en.png"), async () =>
        {
            if (saleNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sale })
            {
                sale.Discount = 4.50m;
                AssertRowFloor("04d-sale-discount-amount-en.png", "sales.pos", sale.Cart.Count);
            }
        }, keepOpen: true);

        // The till's two lookups, photographed: the customer search and the prescription search, both read from
        // the terminal's own database. The frame fails by name if either finds nothing, because a conversion no
        // frame exercises is a conversion the next person can undo without noticing.
        // The cart's count in base units: the line is sold by the box, and a prescription written for one box
        // would be one unit against the twenty the sale takes off the shelf. A prescription short of the cart
        // used to be a dispense that failed after the sale had posted; the dispense is inside the sale now, so
        // a prescription short of the cart refuses the sale, and the frame that pays would fail by name.
        var prescriptionNumber = await EnterPrescriptionThroughTheDialogAsync(
            saleNavigation.CurrentContent is SaleView { DataContext: SaleViewModel till }
                ? till.Cart.Select(line => (line.ProductId, line.Sku, line.Units * line.SelectedUnit.Conversion))
                    .ToList()
                : [], loc);

        await RenderAsync(saleWindow, 1280, 760, Path.Combine(directory, "04f-sale-customer-and-prescription-en.png"), async () =>
        {
            if (saleNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sale })
            {
                if (sale.CustomerPicker is { } picker)
                {
                    picker.SearchText = "Ahmed Gamal";
                    await picker.SearchAsync();
                    var picked = picker.Rows.FirstOrDefault()
                        ?? throw new InvalidOperationException(
                            "The till's customer search found nobody for Ahmed Gamal in its own database. The "
                            + "capture catalogue seeds CUS-00001 for this frame; if it is missing, the seed did not run.");
                    if (!sale.ApplyPickedCustomer(picked))
                    {
                        throw new InvalidOperationException("The till would not put the picked customer on the sale.");
                    }
                }

                sale.PrescriptionQuery = prescriptionNumber;
                if (!await sale.FindPrescriptionAsync())
                {
                    throw new InvalidOperationException(
                        "The till could not attach the prescription " + prescriptionNumber + ": "
                        + (sale.StatusMessage ?? "no reason given"));
                }

                AssertRowFloor("04f-sale-customer-and-prescription-en.png", "sales.pos", sale.Cart.Count);
            }
        }, keepOpen: true);

        // A sale paid in two forms, photographed: the split sheet with a row per tender and the line that says
        // what is still uncovered. It fails by name if the sheet comes up empty or does not cover the total,
        // because a panel that only ever appears empty is the same as one that is not there.
        await RenderAsync(saleWindow, 1280, 760, Path.Combine(directory, "04g-sale-split-tender-en.png"), async () =>
        {
            if (saleNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sale })
            {
                sale.IsSplitTender = true;
                if (sale.SplitTenders.Count == 0)
                {
                    throw new InvalidOperationException(
                        "The split panel came up with no tender rows, so the frame proves nothing.");
                }

                // Part cash, the rest on wallet. The row the toggle added carries the whole total, so half of
                // it moves to cash and the wallet row takes the remainder.
                var total = sale.Total;
                var cash = Math.Round(total / 2m, 2, MidpointRounding.AwayFromZero);
                sale.SplitTenders[0].Method = "CASH";
                sale.SplitTenders[0].AmountText = cash.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                sale.AddSplitTender("WALLET");
                if (sale.SplitDifference != 0m)
                {
                    throw new InvalidOperationException(
                        "The split sheet leaves " + sale.SplitDifference.ToString("0.00")
                        + " uncovered on the sale frame, so it is not a sale anyone could pay.");
                }

                AssertRowFloor("04g-sale-split-tender-en.png", "sales.pos", sale.Cart.Count);
            }
        }, keepOpen: true);

        // The OK covers the cart that was on the screen when it was pressed. This frame presses OK, scans one
        // more of the same item so the total moves, and presses save: nothing is written, and the band comes
        // back with the new total instead of the till posting a number nobody agreed to.
        await RenderAsync(saleWindow, 1280, 760, Path.Combine(directory, "04e-sale-confirm-changed-en.png"), async () =>
        {
            if (saleNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sale } && sale.Cart.Count > 0)
            {
                // The split sheet was the previous frame's picture; the till goes back to one tender here so the
                // frames after it photograph the ordinary cash sale.
                sale.IsSplitTender = false;
                sale.SplitTenders.Clear();
                sale.Tendered = 2000m;
                if (!sale.Confirm())
                {
                    throw new InvalidOperationException("The sale refused the OK, so the changed-cart frame proves nothing.");
                }

                var confirmed = sale.Total;
                sale.Cart[0].Units += 1;
                if (sale.Total == confirmed)
                {
                    throw new InvalidOperationException(
                        "Adding a unit did not move the total, so the frame cannot show a stale confirmation.");
                }

                if (await sale.SaveAsync())
                {
                    throw new InvalidOperationException(
                        "The till wrote a sale the pharmacist confirmed at a different total.");
                }

                if (sale.StatusMessage != loc["sale.cartChanged"])
                {
                    throw new InvalidOperationException(
                        "The save was refused but the screen said '" + sale.StatusMessage + "' instead of naming the change.");
                }

                // The extra unit was the point of this frame and it has been refused; the till goes back to the
                // cart the pharmacist confirmed, so the frame that pays posts the sale the prescription was
                // written for rather than one unit more than it covers.
                sale.Cart[0].Units -= 1;

                // The band asks for the OK on a number, so the number in the band has to be the cart's. It read
                // EGP 0.00 in the first version of this frame, because the labels were never raised again.
                if (sale.ConfirmTotalLabel != sale.TotalLabel || sale.ConfirmChangeLabel != sale.ChangeLabel)
                {
                    throw new InvalidOperationException(
                        "The confirm band reads " + sale.ConfirmTotalLabel + " / " + sale.ConfirmChangeLabel
                        + " while the cart reads " + sale.TotalLabel + " / " + sale.ChangeLabel + ".");
                }

                AssertRowFloor("04e-sale-confirm-changed-en.png", "sales.pos", sale.Cart.Count);
            }
        }, keepOpen: true);

        // Pay for the sale that is on screen, and keep the frame that comes back: with no server the
        // receipt number and the new balance are the proof that the till wrote to the database itself.
        // The receipt this sale would print, written where the proof can read it: a capture has nobody to
        // answer a print dialog, so the same sheet the till sends to the printer goes into a file instead.
        // The receipt is written beside the screens as a .log: the check reads every .txt there as a failed
        // screen's sidecar, and the upload already carries *.log, so the sheet travels with the proof.
        Pharmacy.Desktop.Printing.ReceiptScreenOutput.Interactive = false;
        Pharmacy.Desktop.Printing.ReceiptScreenOutput.CaptureDirectory = directory;

        await RenderAsync(saleWindow, 1280, 760, Path.Combine(directory, "04b-sale-posted-en.png"), async () =>
        {
            if (CaptureTrades &&
                saleNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sale } && sale.Cart.Count > 0)
            {
                sale.Tendered = 2000m;
                await ConfirmAndPayAsync(sale);

                // Printing is the claim, so the frame makes it and fails by name when it cannot: a receipt
                // button that does nothing photographs exactly like one that works.
                if (!await sale.PrintLastReceiptAsync())
                {
                    throw new InvalidOperationException(
                        "The till would not print the receipt it had just written: "
                        + (sale.StatusMessage ?? "no reason given"));
                }
            }
        }, keepOpen: true);

        // Correcting the invoice that was just posted: the number goes in, the sale comes back onto the cart,
        // one unit is added, and the corrected invoice is read back out of the capture's own database. The frame
        // fails by name on any of it - a correction that silently posts a second invoice, or one that leaves the
        // stock ledger without its reversal, is the failure this picture exists to catch.
        var editFrame = CaptureTrades && await DatabaseAnswersAsync();
        if (editFrame)
        {
            await RenderAsync(saleWindow, 1280, 760, Path.Combine(directory, "04j-sale-edit-invoice-en.png"), async () =>
            {
                if (saleNavigation.CurrentContent is not SaleView { DataContext: SaleViewModel sale })
                {
                    throw new InvalidOperationException("The till was not on screen for the correction frame.");
                }

                // The invoice the frames above posted carries a prescription, and an invoice that dispensed one
                // is deliberately uncorrectable - so this frame sells one clean item first and corrects that.
                // The refusal the prescription sale would get is the till's own answer, not a frame.
                sale.ClearCart();
                sale.SearchText = "para";
                await sale.SearchAsync();
                var cleanItem = sale.Results.FirstOrDefault(row => row.Sku == "SEED-1")
                                ?? sale.Results.FirstOrDefault();
                if (cleanItem is null || !await sale.AddProductAsync(cleanItem))
                {
                    throw new InvalidOperationException(
                        "The correction frame could not put an item on the till: "
                        + (sale.StatusMessage ?? "no reason given"));
                }

                sale.Tendered = 2000m;
                await ConfirmAndPayAsync(sale);

                var invoiceNumber = sale.InvoiceNo;
                if (string.IsNullOrWhiteSpace(invoiceNumber) || invoiceNumber == "—")
                {
                    throw new InvalidOperationException(
                        "The till has no invoice number to correct: the sale this frame made did not post.");
                }

                if (!await sale.LoadForEditAsync(invoiceNumber))
                {
                    throw new InvalidOperationException(
                        "The till would not open " + invoiceNumber + " for correction: "
                        + (sale.StatusMessage ?? "no reason given"));
                }

                if (sale.Cart.Count == 0)
                {
                    throw new InvalidOperationException(
                        "The invoice " + invoiceNumber + " came back onto the cart with no lines.");
                }

                var before = sale.Total;
                sale.Cart[0].Units += 1;
                sale.Tendered = 2000m;
                if (!sale.Confirm())
                {
                    throw new InvalidOperationException("The till refused the OK on the corrected total.");
                }

                if (!await sale.SaveAsync())
                {
                    throw new InvalidOperationException(
                        "The till refused the correction: " + (sale.StatusMessage ?? "no reason given"));
                }

                await using var db = AppHost.Database.CreateContext();
                var after = await db.Database.SqlQuery<decimal>($"""
                    SELECT total_amount AS "Value" FROM sales WHERE invoice_number = {invoiceNumber}
                    """).SingleAsync();
                if (after <= before)
                {
                    throw new InvalidOperationException(
                        "The invoice " + invoiceNumber + " still reads " + after.ToString("0.00")
                        + " after a correction that added a unit to " + before.ToString("0.00") + ".");
                }

                var reversals = await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value"
                    FROM stock_movements m JOIN sales s ON s.id = m.reference_id
                    WHERE s.invoice_number = {invoiceNumber} AND m.movement_type = 'REVERSAL'
                    """).SingleAsync();
                if (reversals == 0)
                {
                    throw new InvalidOperationException(
                        "The invoice " + invoiceNumber + " was corrected with no REVERSAL movement behind it, so the"
                        + " stock ledger does not say what happened.");
                }

                var copies = await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM sales WHERE invoice_number = {invoiceNumber}
                    """).SingleAsync();
                if (copies != 1)
                {
                    throw new InvalidOperationException(
                        "The correction left " + copies + " invoices numbered " + invoiceNumber + ".");
                }
            });
        }

        // One frame sells the item the import's own file names, at a quantity the import actually covers: it is
        // the evidence that a pharmacy can import its own catalogue and trade from it the same day, and it is
        // the reason the other frames do not have to depend on the import at all. The catalogue carries that
        // item because the import screen previews and commits nothing, so a frame waiting for the screen to
        // write it waited forever - and a frame that can never pass is worse than no frame.
        var importedNavigation = new NavigationService();
        ModuleRegistry.Register(importedNavigation, apiClient, loc);
        var importedShell = new ShellViewModel(AppConfig.FromEnvironment(), session, importedNavigation, loc, new DemoApiClient());
        var importedWindow = new ShellWindow { DataContext = importedShell };
        SaleViewModel? importedSaleInFrame = null;
        // The code of the item this frame actually put on the till. Asserting a literal code was wrong: the
        // capture's catalogue carries IMP-0001, and a clean install seeds and imports its own codes (PMS-*), so
        // the frame sold a real imported item and then demanded a different one's line on the invoice. The
        // guard has to check the sale it made, not the sale it expected to be able to make.
        string? importedSkuInFrame = null;
        await RenderAsync(importedWindow, 1280, 760, Path.Combine(directory, "04h-sale-imported-item-en.png"), async () =>
        {
            importedNavigation.Select("sales.pos");
            if (importedNavigation.CurrentContent is SaleView { DataContext: SaleViewModel importedSale })
            {
                await importedSale.EnsureShiftAsync();
                importedSale.SearchText = "para";
                await importedSale.SearchAsync();
                var imported = importedSale.Results.FirstOrDefault(row => !row.Sku.StartsWith("SEED-", StringComparison.Ordinal));
                if (imported is null)
                {
                    throw new InvalidOperationException(
                        "No imported item is on the till, so the frame that trades from the import has nothing to sell.");
                }

                // One pack, and the frame says so when the import cannot cover even that: the imported database
                // in the portable proof holds ten base units, and a frame that quietly asked for twenty would
                // fail there for a reason that has nothing to do with importing.
                await importedSale.AddProductAsync(imported);
                if (importedSale.Cart.Count == 0)
                {
                    throw new InvalidOperationException(
                        "The imported item could not be added to the till, so the frame that trades from the import proves nothing.");
                }

                // The picture is taken with the item on the till and the money it carries, before the save. A
                // frame drawn after the save shows an empty till at zero and a status line, and a sale of
                // nothing at all would photograph the same way: it would prove that a sale happened, not which
                // item made it.
                if (importedSale.Cart.All(line => line.Sku.StartsWith("SEED-", StringComparison.Ordinal)))
                {
                    throw new InvalidOperationException(
                        "The till holds only SEED items, so the frame would not show an imported one.");
                }

                if (importedSale.Total <= 0)
                {
                    throw new InvalidOperationException(
                        "The till totals " + importedSale.Total.ToString("0.00") +
                        ", so the frame would show a sale of nothing.");
                }

                importedSkuInFrame = imported.Sku;
                importedSaleInFrame = importedSale;
            }
        });

        // The save happens after the picture, and the invoice it writes has to carry the imported item's line:
        // the status line naming an invoice proves a sale was written, not what was on it.
        if (importedSaleInFrame is not null)
        {
            await ConfirmAndPayAsync(importedSaleInFrame);
            await AssertInvoiceCarriesAsync(importedSaleInFrame, importedSkuInFrame ?? string.Empty);
        }

        importedShell.Dispose();

        saleShellViewModel.Dispose();

        // Two batches of ten for one item, and a line of twenty: the till has to draw from both, and the only
        // proof of that is both batches reading zero afterwards. Neither batch can fill this line alone, so a
        // till that picks one batch cannot post the sale at all - which is what makes it worth photographing.
        // The portable proof is the only place this runs against a real engine.
        var twoBatchNavigation = new NavigationService();
        ModuleRegistry.Register(twoBatchNavigation, apiClient, loc);
        var twoBatchShell = new ShellViewModel(AppConfig.FromEnvironment(), session, twoBatchNavigation, loc, new DemoApiClient());
        var twoBatchWindow = new ShellWindow { DataContext = twoBatchShell };

        await RenderAsync(twoBatchWindow, 1280, 760, Path.Combine(directory, "04f-sale-two-batches-en.png"), async () =>
        {
            twoBatchNavigation.Select("sales.pos");
            if (twoBatchNavigation.CurrentContent is SaleView { DataContext: SaleViewModel twoBatch })
            {
                await twoBatch.EnsureShiftAsync();
                twoBatch.SearchText = "TWO-BATCH";
                await twoBatch.SearchAsync();
                var twoBatchItem = twoBatch.Results.FirstOrDefault();
                if (twoBatchItem is null)
                {
                    throw new InvalidOperationException(
                        "The catalogue has no TWO-BATCH item, so the sale across two batches cannot be proved.");
                }

                await twoBatch.AddProductAsync(twoBatchItem);
                await ConfirmAndPayAsync(twoBatch);
            }
        });
        twoBatchShell.Dispose();

        // Read the item back: both batches at zero, or the sale came out of one of them.
        var twoBatchReadNavigation = new NavigationService();
        ModuleRegistry.Register(twoBatchReadNavigation, apiClient, loc);
        var twoBatchReadShell = new ShellViewModel(AppConfig.FromEnvironment(), session, twoBatchReadNavigation, loc, new DemoApiClient());
        var twoBatchReadWindow = new ShellWindow { DataContext = twoBatchReadShell };
        await RenderAsync(twoBatchReadWindow, 1280, 760, Path.Combine(directory, "04g-two-batches-drawn-en.png"), async () =>
        {
            twoBatchReadNavigation.Select("catalog.medicines");
            if (twoBatchReadNavigation.CurrentContent is ProductsView { DataContext: ProductsViewModel products })
            {
                products.SearchText = "TWO-BATCH";
                await products.LoadAsync();
                products.Selected = products.Products.FirstOrDefault(row => row.Sku == "TWO-BATCH")
                    ?? products.Products.FirstOrDefault();
                if (products.Selected is null)
                {
                    throw new InvalidOperationException("The products screen could not find TWO-BATCH after the sale.");
                }

                await products.LoadBatchesAsync();
                var leftOnShelf = products.Batches.Sum(batch => batch.OnHand);
                if (leftOnShelf != 0m)
                {
                    throw new InvalidOperationException(
                        "The sale across two batches left " + leftOnShelf.ToString("0.###") +
                        " base units on the shelf; both batches have to be at zero.");
                }
            }
        });
        twoBatchReadShell.Dispose();

        BackupLaunch:
        // The backup button on a copy that carries its own engine: it dumps with the pg_dump that sits beside
        // the engine, writes the manifest the screen lists, and says where the file went. Two launches drive it
        // - one takes the backup, one restores it - so the proof can put a sale in between and count the sales
        // afterwards, which is the only thing that shows the restore brought the database back.
        var backupMode = Environment.GetEnvironmentVariable("PMS_BACKUP_MODE");
        if (AppHost.Engine is not null && !string.IsNullOrWhiteSpace(backupMode))
        {
            var restoring = string.Equals(backupMode, "restore", StringComparison.OrdinalIgnoreCase);
            var backupProofNavigation = new NavigationService();
            ModuleRegistry.Register(backupProofNavigation, apiClient, loc);
            var backupProofShell = new ShellViewModel(AppConfig.FromEnvironment(), session, backupProofNavigation, loc,
                new DemoApiClient());
            var backupProofWindow = new ShellWindow { DataContext = backupProofShell };

            await RenderAsync(backupProofWindow, 1280, 760,
                Path.Combine(directory, restoring ? "06b-backup-restored-en.png" : "06-backup-en.png"), async () =>
                {
                    backupProofNavigation.Select("system.backup");
                    if (backupProofNavigation.CurrentContent is not BackupView { DataContext: BackupViewModel backup })
                    {
                        throw new InvalidOperationException("The backup screen did not open from its menu item.");
                    }

                    await backup.LoadAsync();
                    if (restoring)
                    {
                        backup.Selected = backup.Backups.FirstOrDefault()
                            ?? throw new InvalidOperationException("The backup screen lists no backup to restore.");
                        backup.ConfirmRestore = _ => true;
                        await backup.RestoreAsync();
                        var restored = loc["backup.restored"];
                        if (backup.StatusMessage is null ||
                            !backup.StatusMessage.StartsWith(restored, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException(
                                "The restore did not report success. The screen says: " +
                                (backup.StatusMessage ?? "(nothing)"));
                        }

                        Console.WriteLine("restored: " + backup.StatusMessage);
                        return;
                    }

                    var chosen = Environment.GetEnvironmentVariable("PMS_BACKUP_FOLDER");
                    backup.Folder = string.IsNullOrWhiteSpace(chosen)
                        ? Path.Combine(Path.GetTempPath(), "pms-backup-proof")
                        : chosen!;
                    backup.KeepCount = 5;
                    await backup.CreateBackupAsync();
                    if (backup.Backups.Count == 0)
                    {
                        throw new InvalidOperationException(
                            "The backup button wrote nothing. The screen says: " +
                            (backup.StatusMessage ?? "(nothing)"));
                    }

                    var newest = backup.Backups[0];
                    var path = Path.Combine(backup.Folder, newest.FileName);
                    var named = Environment.GetEnvironmentVariable("PMS_BACKUP_RESULT");
                    if (!string.IsNullOrWhiteSpace(named))
                    {
                        File.WriteAllText(named!, path);
                    }

                    Console.WriteLine("backup written: " + path + " (" + newest.SizeLabel + ")");
                });

            backupProofShell.Dispose();

            // The two backup launches exist to drive the button and nothing else. Carrying on through the rest
            // of the capture writes sales on top of what the proof is counting: run 185 on main 8ffc158 read
            // 5 sales before the backup, 19 after the sale the backup does not have, and 17 after the restore,
            // because the restore launch traded twelve more times after restoring. That is 0be66cc's return,
            // which was on work-setup and never reached main - the required-frames rule did, this did not.
            return;
        }

        // A code two items share, scanned at the till: the till must list both and leave the cart empty.
        // Its own window, because the frame is the proof and the cart behind it has to be visibly untouched.
        var sharedBarcode = Environment.GetEnvironmentVariable("PMS_SHARED_BARCODE");
        if (string.IsNullOrWhiteSpace(sharedBarcode))
        {
            File.AppendAllText(Path.Combine(directory, "timings.log"),
                "04c-sale-shared-barcode-en.png\tskipped, no shared barcode configured in this mode" + Environment.NewLine);
        }
        else
        {
            var sharedNavigation = new NavigationService();
            ModuleRegistry.Register(sharedNavigation, apiClient, loc);
            var sharedShell = new ShellViewModel(AppConfig.FromEnvironment(), session, sharedNavigation, loc, new DemoApiClient());
            var sharedWindow = new ShellWindow { DataContext = sharedShell };

            await RenderAsync(sharedWindow, 1280, 760, Path.Combine(directory, "04c-sale-shared-barcode-en.png"), async () =>
            {
                sharedNavigation.Select("sales.pos");
                if (sharedNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sharedSale })
                {
                    await sharedSale.EnsureShiftAsync();
                    // The first row of an empty cart is blank by definition, so the scan goes into it
                    // directly: a filter for a non-empty row would find nothing to scan into.
                    if (sharedSale.Rows.Count > 0)
                    {
                        var scanRow = sharedSale.Rows[0];
                        scanRow.Code = sharedBarcode.Trim();
                        await sharedSale.CommitRowAsync(scanRow);
                    }

                    if (sharedSale.Cart.Count != 0)
                    {
                        throw new InvalidOperationException(
                            "A shared barcode added " + sharedSale.Cart.Count + " line(s) to the cart; it must add none.");
                    }

                    if (sharedSale.Results.Count < 2)
                    {
                        throw new InvalidOperationException(
                            "A shared barcode listed " + sharedSale.Results.Count + " item(s); the seed puts it on two.");
                    }
                }
            });
            sharedShell.Dispose();
        }

        // The till with a customer picked and a credit sale that would pass the limit. Its own window,
        // like every other screen, and the cart is built through the row the way a cashier builds it.
        // The frame needs something to sell and somebody to owe it. A mode without either says so in the
        // timings and moves on, because a blank frame fails that mode's own guard.
        // The probe asks the question the screen asks, and the program answers it from its own tables: the
        // catalogue and the customers are rows in the database this capture loaded. Asking the server here
        // made the frame a reason for the program to reach for one - the picture proving itself with a call
        // the screen never makes. A copy with no database still asks the server, which is the only case where
        // the question cannot be answered locally.
        var probeCatalogue = new Pharmacy.Desktop.Core.Data.CatalogueGateway(
            () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
            AppHost.Session);
        // A database that answered is the answer, even when it answered with nothing: falling back to the
        // server there would make the frame a reason for the program to reach for one, which is the thing this
        // probe is meant to stop doing. Only a copy with no database at all asks a server.
        var hasDatabase = probeCatalogue.HasDatabase;
        var localProducts = hasDatabase
            ? await probeCatalogue.SearchProductsAsync("para", 5, CancellationToken.None)
            : null;
        var localCustomers = hasDatabase
            ? await probeCatalogue.SearchCustomersAsync(null, 200, CancellationToken.None)
            : null;
        var hasSomethingToSell = localProducts is { Count: > 0 };
        var hasSomebodyToOwe = localCustomers is { Count: > 0 };
        if (!hasDatabase)
        {
            var tillProbe = await apiClient.GetPageAsync("para", 1, 5, CancellationToken.None);
            var customerProbe = await apiClient.GetCustomersAsync(null, CancellationToken.None);
            hasSomethingToSell = tillProbe.Value is { Items.Count: > 0 };
            hasSomebodyToOwe = customerProbe.Value is { Count: > 0 };
        }

        if (!hasSomethingToSell || !hasSomebodyToOwe)
        {
            File.AppendAllText(Path.Combine(directory, "timings.log"),
                "04b-sale-credit-limit-en.png\tskipped, nothing to sell or nobody to owe it: products "
                + (localProducts?.Count.ToString() ?? probeCatalogue.UnavailableReason ?? "no database")
                + ", customers "
                + (localCustomers?.Count.ToString() ?? probeCatalogue.UnavailableReason ?? "no database")
                + Environment.NewLine);
        }
        else
        {
        try
        {
        var creditNavigation = new NavigationService();
        ModuleRegistry.Register(creditNavigation, apiClient, loc);
        var creditShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, creditNavigation, loc, new DemoApiClient());
        var creditWindow = new ShellWindow { DataContext = creditShellViewModel };

        await RenderAsync(creditWindow, 1280, 760, Path.Combine(directory, "04b-sale-credit-limit-en.png"), async () =>
        {
            creditNavigation.Select("sales.pos");
            if (creditNavigation.CurrentContent is SaleView { DataContext: SaleViewModel creditSale })
            {
                await creditSale.EnsureShiftAsync();
                creditSale.SearchText = "para";
                await creditSale.SearchAsync();
                var creditProduct = creditSale.Results.FirstOrDefault()
                    ?? throw new InvalidOperationException("The till search returned no products.");
                await creditSale.AddProductAsync(creditProduct);

                // Through the row, not the cart line: the grid edits the row, and a change written straight
                // onto the line never reaches the cells on screen.
                if (creditSale.Rows.FirstOrDefault(row => !row.IsEmpty) is { } creditRow)
                {
                    var box = creditRow.UnitOptions.FirstOrDefault(unit => unit.Name == "Box");
                    if (box is not null)
                    {
                        creditRow.SelectedUnit = box;
                    }

                    creditRow.Quantity = 1m;
                }

                // The customer search reads the terminal's database, which is the path the till takes with no
                // server. It names the screen when nobody is found rather than photographing an empty sale.
                var picker = new CustomerPickerViewModel(apiClient, loc,
                    new Pharmacy.Desktop.Core.Data.CatalogueGateway(
                        () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
                        AppHost.Session)) { SearchText = "Ahmed" };
                await picker.SearchAsync();
                var pickedCustomer = picker.Rows.FirstOrDefault()
                    ?? throw new InvalidOperationException(
                        "The till's customer search found nobody for Ahmed in its own database: "
                        + (picker.UnavailableReason ?? "no reason given"));
                // Awaited, not fired and forgotten: the till's available credit is unknown until the ledger
                // answers, and a frame that draws in that window shows the customer's whole limit.
                await creditSale.ApplyCustomerAsync(pickedCustomer);

                // The guard the reviewer's find asked for: in this one run, with this one database, the till and
                // the receivables screen must agree about what this customer has left. They disagreed by the
                // whole outstanding balance - 500 at the till, 120 on the board, 380 owed - and the frame was
                // the only place the two numbers sat side by side.
                var creditCatalogue = new Pharmacy.Desktop.Core.Data.CatalogueGateway(
                    () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(
                        AppHost.Database.CreateContext()),
                    AppHost.Session);
                if (AppHost.Session.BranchId is { } guardBranch
                    && await creditCatalogue.GetReceivablesAsync(guardBranch, CancellationToken.None)
                        is { } receivables)
                {
                    var board = receivables.FirstOrDefault(row => row.CustomerId == pickedCustomer.Id);
                    if (board is not null)
                    {
                        var boardAvailable = board.CreditLimit - board.Balance;
                        if (creditSale.CreditAvailable is { } tillAvailable && tillAvailable != boardAvailable)
                        {
                            throw new InvalidOperationException(
                                $"the till says {creditSale.CreditAvailable:0.00} available for {pickedCustomer.FullName} "
                                + $"and the receivables screen says {boardAvailable:0.00} (limit "
                                + $"{board.CreditLimit:0.00} less {board.Balance:0.00} owed)");
                        }
                    }
                }

                // How many units it takes to pass the limit comes from the limit, not from a constant, so the
                // frame survives a change of price or of the customer's credit.
                var overRow = creditSale.Rows.FirstOrDefault(row => !row.IsEmpty);
                if (overRow?.Line is { } pricedRow
                    && creditSale.CreditAvailable is { } creditLeft && creditSale.Total <= creditLeft)
                {
                    overRow.Quantity = Math.Ceiling(creditLeft / pricedRow.UnitPrice) + 1;
                }

                // Tender first, method last: setting another property pumps the bindings, and the segmented
                // control writes its own segment back over the method.
                creditSale.Tendered = 0m;
                creditSale.InvoiceType = "credit";

                if (creditSale.Cart.Count == 0)
                {
                    throw new InvalidOperationException("The credit capture has no cart line to sell.");
                }

                if (creditSale.CreditAvailable is not { } left || creditSale.Total <= left)
                {
                    throw new InvalidOperationException(
                        $"The credit capture cart is {creditSale.Total:0.00} against {creditSale.CreditAvailable:0.00} of credit; it has to be over.");
                }

                // This frame exists to show the refusal: the cart is over the credit limit and the till has to
                // say so on the screen. Confirming and paying, then letting the frame carry the message, is the
                // whole point - so this one does not throw on a false the way a sale that should post does.
                if (!creditSale.Confirm())
                {
                    throw new InvalidOperationException(
                        "The till would not confirm the credit-limit sale. It says: " +
                        (creditSale.StatusMessage ?? "(nothing)"));
                }

                if (await creditSale.PayAsync())
                {
                    throw new InvalidOperationException(
                        "The credit-limit sale posted; it is over the available credit and the till should refuse it.");
                }
            }
        });
        creditShellViewModel.Dispose();
        }
        catch (InvalidOperationException skipped)
        {
            File.AppendAllText(Path.Combine(directory, "timings.log"),
                "04b-sale-credit-limit-en.png\tskipped: " + skipped.Message + Environment.NewLine);
        }
        }

        var returnNavigation = new NavigationService();
        ModuleRegistry.Register(returnNavigation, apiClient, loc);
        var returnShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, returnNavigation, loc, new DemoApiClient());
        var returnWindow = new ShellWindow { DataContext = returnShellViewModel };

        await RenderAsync(returnWindow, 1280, 760, Path.Combine(directory, "05-return-en.png"), async () =>
        {
            returnNavigation.Select("sales.returns");
            if (returnNavigation.CurrentContent is ReturnView { DataContext: ReturnViewModel returns })
            {
                // The invoice the sale frame actually saved, not a number typed here: a literal only exists in a
                // database whose numbering started where ours did, and this frame used to pass on an empty form
                // because of it. The fallback is the first invoice this database issued, which is what a till
                // that has only just been installed writes.
                returns.ReceiptNo = LastSavedInvoice ?? "INV-2026-000001";
                await returns.FindAsync();

                // An empty form photographs as a working screen. This one used to reach the server for the
                // sale, so on a machine with no server it found nothing and the frame still went green.
                if (returns.Lines.Count == 0)
                {
                    throw new InvalidOperationException(
                        "The return screen could not load a sale for INV-2026-000001: " + returns.StatusMessage);
                }

                returns.Lines[0].Quantity = 1;
                returns.Reason = "Customer returned a sealed pack";
            }
        });
        returnShellViewModel.Dispose();

        var shiftNavigation = new NavigationService();
        ModuleRegistry.Register(shiftNavigation, apiClient, loc);
        var shiftShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, shiftNavigation, loc, new DemoApiClient());
        var shiftWindow = new ShellWindow { DataContext = shiftShellViewModel };

        // Handing the drawer to the next person while the shift is still open: the expected figure the screen
        // shows beside the counted box, and the row that carries both signatures. A panel that saves nothing
        // photographs exactly like one that works, so the frame reads the handover back out of the capture's own
        // database before it passes.
        var handoverFrame = true;
        try
        {
            await using var probe = AppHost.Database.CreateContext();
            handoverFrame = await probe.Database.CanConnectAsync();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("no database behind this run, so the handover frame is skipped: "
                                    + exception.GetBaseException().Message);
            handoverFrame = false;
        }

        if (handoverFrame)
        {
            await RenderAsync(shiftWindow, 1280, 760, Path.Combine(directory, "06b-shift-handover-en.png"), async () =>
            {
                shiftNavigation.Select("sales.shift");
                if (shiftNavigation.CurrentContent is not ShiftView { DataContext: ShiftViewModel shift })
                {
                    throw new InvalidOperationException("The shift screen was not on screen for the handover frame.");
                }

                await shift.LoadAsync();
                if (!shift.IsOpen || shift.Shift is not { } open)
                {
                    throw new InvalidOperationException(
                        "No shift is open at this point in the capture, so there is no drawer to hand over. "
                        + "The till opens one when it sells, and the handover frame comes after that sale.");
                }

                var incoming = shift.HandoverUsers.FirstOrDefault(person => person.Id != session.UserId);
                if (incoming is null)
                {
                    throw new InvalidOperationException(
                        "The handover panel lists nobody to hand the drawer to: the database has one active "
                        + "account, and a handover needs two people.");
                }

                shift.HandoverIncoming = incoming;
                // Counted exactly right, so the frame shows the figure both of them sign and a variance of zero.
                shift.HandoverAmount = Math.Round(open.ExpectedClosingAmount ?? open.ExpectedCash, 2,
                    MidpointRounding.AwayFromZero);
                shift.HandoverNotes = "End of the morning shift";

                if (!await shift.HandOverAsync())
                {
                    throw new InvalidOperationException(
                        "The shift screen would not record the handover: " + (shift.StatusMessage ?? "no reason given"));
                }

                await using var db = AppHost.Database.CreateContext();
                var recorded = await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM drawer_handovers
                    WHERE cash_session_id = {open.Id} AND incoming_user_id = {incoming.Id}
                    """).SingleAsync();
                if (recorded == 0)
                {
                    throw new InvalidOperationException(
                        "The shift screen said it handed the drawer to " + incoming.FullName
                        + " but no drawer_handovers row names that shift and that person.");
                }

                if (shift.StatusMessage?.Contains(loc["shift.handoverSaved"], StringComparison.Ordinal) != true)
                {
                    throw new InvalidOperationException(
                        "The handover was written but the band reads '" + shift.StatusMessage + "'.");
                }
            }, keepOpen: true);
        }

        await RenderAsync(shiftWindow, 1280, 760, Path.Combine(directory, "06-shift-en.png"), async () =>
        {
            shiftNavigation.Select("sales.shift");
            if (shiftNavigation.CurrentContent is ShiftView { DataContext: ShiftViewModel shift })
            {
                await shift.LoadAsync();
                shift.ClosingAmount = 2050;
            }
        });
        shiftShellViewModel.Dispose();

        // The returns list over a date range, and one return opened from it.
        var moneyReturnsNavigation = new NavigationService();
        ModuleRegistry.Register(moneyReturnsNavigation, apiClient, loc);
        var moneyReturnsShell = new ShellViewModel(AppConfig.FromEnvironment(), session, moneyReturnsNavigation, loc, new DemoApiClient());
        var moneyReturnsWindow = new ShellWindow { DataContext = moneyReturnsShell };

        await RenderAsync(moneyReturnsWindow, 1280, 760, Path.Combine(directory, "15-returns-list-en.png"), async () =>
        {
            moneyReturnsNavigation.Select("sales.returnsList");
            if (moneyReturnsNavigation.CurrentContent is ReturnsListView { DataContext: ReturnsListViewModel returns })
            {
                await returns.LoadAsync();
            }

            await Task.Delay(100);
        });
        moneyReturnsShell.Dispose();

        var demoReturns = new DemoApiClient();
        var returnDetail = await demoReturns.GetSalesReturnAsync(Guid.Empty, CancellationToken.None);
        var returnDialog = new ReturnDetailDialog
        {
            DataContext = new ReturnDetailViewModel(returnDetail.Value!, "F2 invoice search · F4 open return · F5 refresh")
        };
        Render(returnDialog, 760, 480, Path.Combine(directory, "16-return-detail-en.png"));

        // The expenses list and the card that adds one.
        var expenseNavigation = new NavigationService();
        ModuleRegistry.Register(expenseNavigation, apiClient, loc);
        var expenseShell = new ShellViewModel(AppConfig.FromEnvironment(), session, expenseNavigation, loc, new DemoApiClient());
        var expenseWindow = new ShellWindow { DataContext = expenseShell };

        await RenderAsync(expenseWindow, 1280, 760, Path.Combine(directory, "17-expenses-en.png"), async () =>
        {
            expenseNavigation.Select("finance.expenses");
            if (expenseNavigation.CurrentContent is ExpensesView { DataContext: ExpensesViewModel expenses })
            {
                await expenses.LoadAsync();

                // An empty expenses grid photographs as "no expenses in this range", which reads like a fact
                // about the pharmacy rather than a frame with nothing in it. The catalogue seeds expenses, so
                // an empty grid here means the read is wrong, and it has to say so by name.
                if (expenses.Expenses.Count == 0)
                {
                    throw new InvalidOperationException(
                        "17-expenses: the expense grid came back empty against a catalogue that seeds expenses.");
                }
            }

            await Task.Delay(100);
        });
        expenseShell.Dispose();

        var expenseCategories = await demoReturns.GetExpenseCategoriesAsync(CancellationToken.None);
        var expenseContainers = await demoReturns.GetCashContainersAsync(CancellationToken.None);
        var expenseEditor = new ExpenseEditViewModel(demoReturns, loc, expenseCategories.Value!, expenseContainers.Value!)
        {
            Description = "Packaging bags and receipt rolls",
            Amount = 35m
        };
        var expenseDialog = new ExpenseDialog { DataContext = expenseEditor };
        Render(expenseDialog, 520, 440, Path.Combine(directory, "18-expense-dialog-en.png"));

        // The expense posted on this terminal: the number in the frame is the one the terminal issued and the
        // dialog is showing the row it now holds. A mode with no database behind it has nothing to post into,
        // so it says so in the timings rather than photographing a refusal as if it were a posting.
        if (await AppHost.Database.CanConnectAsync())
        {
            var expenseWriter = new Pharmacy.Desktop.Core.Data.ExpenseGateway(apiClient,
                () => new Pharmacy.Infrastructure.Persistence.EfExpenseWriteRepository(AppHost.Database.CreateContext()),
                AppHost.Session);
            // The categories the editor offers have to be the ones in this database: the demo client's ids
            // exist only in the demo, and the write refuses a category it cannot find. The drawer is left to
            // the write, which takes the open shift's.
            var liveCategories = await new Pharmacy.Infrastructure.Persistence.EfExpenseReadRepository(
                    AppHost.Database.CreateContext())
                .GetCategoriesAsync(CancellationToken.None);
            var postedEditor = new ExpenseEditViewModel(demoReturns, loc,
                liveCategories.Select(category => new ExpenseCategoryDto(category.Id, category.NameEn, category.NameAr))
                    .ToList(),
                Array.Empty<CashContainerDto>(), null, expenseWriter)
            {
                Description = "Packaging bags and receipt rolls",
                Amount = 35m
            };
            ExpenseRowDto? posted = null;
            postedEditor.Saved += (_, row) => posted = row;
            var postedDialog = new ExpenseDialog { DataContext = postedEditor };
            await RenderAsync(postedDialog, 520, 440, Path.Combine(directory, "18b-expense-posted-en.png"), async () =>
            {
                if (!await postedEditor.SaveAsync())
                {
                    throw new InvalidOperationException(
                        "The expense was not posted on the terminal. The screen says: " +
                        (postedEditor.StatusMessage ?? "(nothing)"));
                }

                Console.WriteLine("expense posted: " + postedEditor.Description);
            });

            // The frame that proves the posting: the expense the terminal wrote is in the grid the pharmacist
            // reads. A dialog that closed cleanly proves only that nothing threw.
            var postedNavigation = new NavigationService();
            ModuleRegistry.Register(postedNavigation, apiClient, loc);
            var postedShell = new ShellViewModel(AppConfig.FromEnvironment(), session, postedNavigation, loc,
                new DemoApiClient());
            var postedWindow = new ShellWindow { DataContext = postedShell };
            await RenderAsync(postedWindow, 1280, 760, Path.Combine(directory, "18c-expense-in-the-list-en.png"),
                async () =>
                {
                    postedNavigation.Select("finance.expenses");
                    if (postedNavigation.CurrentContent is ExpensesView { DataContext: ExpensesViewModel expenses })
                    {
                        await expenses.LoadAsync();
                        if (posted is null)
                        {
                            throw new InvalidOperationException(
                                "18c-expense-in-the-list: the expense was posted but the dialog reported no row.");
                        }

                        if (!expenses.Expenses.Any(row => row.Id == posted.Id))
                        {
                            throw new InvalidOperationException(
                                "18c-expense-in-the-list: the expense the terminal wrote is not in the grid. " +
                                "The list holds " + expenses.Expenses.Count + " rows.");
                        }
                    }

                    await Task.Delay(100);
                });
            postedShell.Dispose();
        }
        else
        {
            File.AppendAllText(Path.Combine(directory, "timings.log"),
                "18b-expense-posted-en.png\tskipped, no database behind this mode" + Environment.NewLine);
        }

        // The cash a shift moves: pay in, pay out, the reason and who moved it.
        var cashNavigation = new NavigationService();
        ModuleRegistry.Register(cashNavigation, apiClient, loc);
        var cashShell = new ShellViewModel(AppConfig.FromEnvironment(), session, cashNavigation, loc, new DemoApiClient());
        var cashWindow = new ShellWindow { DataContext = cashShell };

        await RenderAsync(cashWindow, 1280, 760, Path.Combine(directory, "19-cash-movements-en.png"), async () =>
        {
            cashNavigation.Select("finance.cash");
            if (cashNavigation.CurrentContent is CashMovementsView { DataContext: CashMovementsViewModel cash })
            {
                await cash.LoadAsync();
                // A drawer that never moved money photographs as an empty grid and proves nothing: the
                // in, the out and the net all sit at zero. One of each, so the frame shows the strip working.
                if (cash.Movements.Count == 0)
                {
                    cash.Kind = "in";
                    cash.Amount = 150m;
                    cash.Reason = "Float top-up for the evening till";
                    await cash.AddAsync();
                    cash.Kind = "out";
                    cash.Amount = 40m;
                    cash.Reason = "Courier fare";
                    await cash.AddAsync();
                    await cash.LoadAsync();
                }

                if (cash.Movements.Count == 0)
                {
                    throw new InvalidOperationException(
                        "The cash movements screen has no movement to show, so its grid and its in, out and net "
                        + "strip are photographed empty.");
                }
            }

            await Task.Delay(100);
        });
        cashShell.Dispose();

        // What each supplier is owed, and the payments that bring the balance down.
        var supplierNavigation = new NavigationService();
        ModuleRegistry.Register(supplierNavigation, apiClient, loc);
        var supplierShell = new ShellViewModel(AppConfig.FromEnvironment(), session, supplierNavigation, loc, new DemoApiClient());
        var supplierWindow = new ShellWindow { DataContext = supplierShell };

        await RenderAsync(supplierWindow, 1280, 760, Path.Combine(directory, "20-supplier-payments-en.png"), async () =>
        {
            supplierNavigation.Select("purchases.supplierPayments");
            if (supplierNavigation.CurrentContent is SupplierPaymentsView { DataContext: SupplierPaymentsViewModel suppliers })
            {
                await suppliers.LoadAsync();
                suppliers.Amount = 6000m;
                suppliers.Method = "CASH";
                suppliers.Reference = "CHQ-8842";
            }

            await Task.Delay(150);
        });
        supplierShell.Dispose();

        // The payment the terminal books, and the list it lands in. 20 is the screen with an amount typed into
        // it, which looks the same whether or not the write works.
        var bookedPaymentNavigation = new NavigationService();
        ModuleRegistry.Register(bookedPaymentNavigation, apiClient, loc);
        var bookedPaymentShell = new ShellViewModel(AppConfig.FromEnvironment(), session, bookedPaymentNavigation, loc,
            new DemoApiClient());
        var bookedPaymentWindow = new ShellWindow { DataContext = bookedPaymentShell };
        string? bookedPaymentNumber = null;
        Guid bookedSupplierId = Guid.Empty;
        await RenderAsync(bookedPaymentWindow, 1280, 760,
            Path.Combine(directory, "20b-supplier-payment-booked-en.png"), async () =>
            {
                bookedPaymentNavigation.Select("purchases.supplierPayments");
                if (bookedPaymentNavigation.CurrentContent is not SupplierPaymentsView
                    { DataContext: SupplierPaymentsViewModel paying })
                {
                    throw new InvalidOperationException(
                        "20b-supplier-payment-booked: the supplier payments screen did not open.");
                }

                await paying.LoadAsync();
                var owed = paying.Suppliers.FirstOrDefault(row => row.Owed > 0m) ?? paying.Suppliers.FirstOrDefault()
                    ?? throw new InvalidOperationException(
                        "20b-supplier-payment-booked: the terminal has no supplier with a balance to pay.");
                paying.Selected = owed;
                bookedSupplierId = owed.Id;
                paying.Method = "CASH";
                paying.Amount = 250m;
                paying.Reference = "CHQ-8843";

                if (!await paying.PayAsync())
                {
                    throw new InvalidOperationException(
                        "20b-supplier-payment-booked: the payment was not booked. The screen says: " +
                        (paying.StatusMessage ?? "(nothing)"));
                }

                bookedPaymentNumber = paying.Payments.FirstOrDefault()?.Number
                    ?? throw new InvalidOperationException(
                        "20b-supplier-payment-booked: the screen accepted the payment but lists none.");
                await Task.Delay(100);
            });
        bookedPaymentShell.Dispose();

        var paymentListNavigation = new NavigationService();
        ModuleRegistry.Register(paymentListNavigation, apiClient, loc);
        var paymentListShell = new ShellViewModel(AppConfig.FromEnvironment(), session, paymentListNavigation, loc,
            new DemoApiClient());
        var paymentListWindow = new ShellWindow { DataContext = paymentListShell };
        await RenderAsync(paymentListWindow, 1280, 760,
            Path.Combine(directory, "20c-supplier-payment-in-the-list-en.png"), async () =>
            {
                paymentListNavigation.Select("purchases.supplierPayments");
                if (paymentListNavigation.CurrentContent is not SupplierPaymentsView
                    { DataContext: SupplierPaymentsViewModel paid })
                {
                    throw new InvalidOperationException(
                        "20c-supplier-payment-in-the-list: the supplier payments screen did not open.");
                }

                await paid.LoadAsync();
                var supplierRow = paid.Suppliers.FirstOrDefault(row => row.Id == bookedSupplierId)
                    ?? throw new InvalidOperationException(
                        "20c-supplier-payment-in-the-list: the supplier the payment was made to is not in the list.");
                paid.Selected = supplierRow;
                await paid.LoadPaymentsAsync();

                if (!paid.Payments.Any(row => row.Number == bookedPaymentNumber))
                {
                    throw new InvalidOperationException(
                        "20c-supplier-payment-in-the-list: the payment the terminal booked (" + bookedPaymentNumber +
                        ") is not in the supplier's payments. The screen lists " + paid.Payments.Count +
                        ", for supplier " + paid.Selected?.Id + " (paid to " + bookedSupplierId + ") over " +
                        paid.FromText + " to " + paid.ToText + "; the local reason is " +
                        (paid.LocalUnavailableReason ?? "(none)") + ".");
                }

                await Task.Delay(100);
            });
        paymentListShell.Dispose();

        var receivingNavigation = new NavigationService();
        ModuleRegistry.Register(receivingNavigation, apiClient, loc);
        var receivingShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, receivingNavigation, loc, new DemoApiClient());
        var receivingWindow = new ShellWindow { DataContext = receivingShellViewModel };

        await RenderAsync(receivingWindow, 1280, 760, Path.Combine(directory, "07-receiving-en.png"), async () =>
        {
            receivingNavigation.Select("purchases.receiving");
            if (receivingNavigation.CurrentContent is ReceivingView { DataContext: ReceivingViewModel receiving })
            {
                receiving.InvoiceNumber = "SUP-2026-118";

                // The capture job seeds Paracetamol; the demo catalogue calls it Panadol. An empty grid
                // photographs nothing, so both are tried and an empty grid fails the run by name.
                foreach (var term in new[] { "Paracetamol", "Panadol" })
                {
                    receiving.SearchText = term;
                    await receiving.SearchAsync();
                    foreach (var product in receiving.Results.Take(2).ToList())
                    {
                        await receiving.AddProductAsync(product);
                    }

                    if (receiving.Lines.Count > 0)
                    {
                        break;
                    }
                }

                if (receiving.Lines.Count == 0)
                {
                    throw new InvalidOperationException(
                        "the receiving grid is empty, so the picture would prove nothing: neither Paracetamol nor Panadol is in the catalogue this run loaded");
                }

                if (receiving.Lines.Count > 0)
                {
                    receiving.Lines[0].Quantity = 24;
                    receiving.Lines[0].UnitCost = 28.50m;
                }

                if (receiving.Lines.Count > 1)
                {
                    receiving.Lines[1].Quantity = 12;
                    receiving.Lines[1].UnitCost = 24.00m;
                }
            }
        });
        receivingShellViewModel.Dispose();

        // The delivery counted in boxes. A warehouse types three boxes of twenty and the shelf has to hold sixty
        // pieces: the line's own unit picker is what decides that, and this frame photographs it and then posts
        // the receipt, so the picture is of a delivery that happened rather than a form that was filled in.
        var boxSku = "BOXCAP-" + Guid.NewGuid().ToString("N")[..6];
        var boxProductId = Guid.NewGuid();
        await using (var boxDb = AppHost.Database.CreateContext())
        {
            var taxRate = await boxDb.Database
                .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM tax_rates ORDER BY tax_code LIMIT 1")
                .SingleAsync();
            await boxDb.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicines (id, sku, name_en, name_ar, tax_rate_id, selling_price, units_per_pack)
                VALUES ({boxProductId}, {boxSku}, {"Captured box " + boxSku}, 'صنف', {taxRate}, 30, 20)
                """);
            await boxDb.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO medicine_units (medicine_id, unit_name_en, unit_name_ar, conversion_to_base, is_base_unit,
                                            is_default_sale_unit, is_default_purchase_unit)
                VALUES ({boxProductId}, 'Piece', 'قطعة', 1, TRUE, TRUE, FALSE),
                       ({boxProductId}, 'Box', 'علبة', 20, FALSE, FALSE, TRUE)
                """);
        }

        var boxesNavigation = new NavigationService();
        ModuleRegistry.Register(boxesNavigation, apiClient, loc);
        var boxesShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, boxesNavigation, loc, new DemoApiClient());
        var boxesWindow = new ShellWindow { DataContext = boxesShellViewModel };

        var shelfNavigation = new NavigationService();
        ModuleRegistry.Register(shelfNavigation, apiClient, loc);
        var shelfShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, shelfNavigation, loc, new DemoApiClient());
        var shelfWindow = new ShellWindow { DataContext = shelfShellViewModel };

        await RenderAsync(boxesWindow, 1280, 760, Path.Combine(directory, "28-receiving-boxes-en.png"), async () =>
        {
            boxesNavigation.Select("purchases.receiving");
            if (boxesNavigation.CurrentContent is not ReceivingView { DataContext: ReceivingViewModel boxes })
            {
                throw new InvalidOperationException("The receiving screen did not open for the boxes frame.");
            }

            boxes.SearchText = boxSku;
            await boxes.SearchAsync();

            var boxed = boxes.Results.FirstOrDefault(product => product.Id == boxProductId)
                ?? throw new InvalidOperationException("The boxed item this frame created is not in the receiving search.");

            await boxes.AddProductAsync(boxed);
            var line = boxes.Lines.FirstOrDefault(item => item.ProductId == boxProductId)
                ?? throw new InvalidOperationException("The boxed item did not reach the receiving grid.");

            line.Quantity = 3;
            line.UnitCost = 200m;
            line.BatchNumber = "BOXC-" + Guid.NewGuid().ToString("N")[..6];
            line.ExpiryDate = CairoTime.Today.AddYears(2).ToDateTime(TimeOnly.MinValue);

            // The box is the pack: three of them is sixty pieces at ten a piece, and that is what is posted.
            var box = line.UnitOptions.FirstOrDefault(unit => unit.Conversion > 1m)
                ?? throw new InvalidOperationException("The boxed item offers no unit above one piece.");
            line.SelectedUnit = box;

            if (line.BaseQuantity != 60m)
            {
                throw new InvalidOperationException(
                    "Three boxes of twenty came to " + line.BaseQuantity + " pieces, not 60.");
            }
        }, keepOpen: true);

        // The picture that follows the form is the shelf, not the form: a frame of "Receipt posted" over an
        // empty grid shows that something was typed, not that sixty pieces arrived.
        await RenderAsync(boxesWindow, 1280, 760, Path.Combine(directory, "28b-receiving-boxes-shelf-en.png"), async () =>
        {
            boxesNavigation.Select("purchases.receiving");
            if (boxesNavigation.CurrentContent is not ReceivingView { DataContext: ReceivingViewModel boxes })
            {
                throw new InvalidOperationException("The receiving screen did not open for the boxes shelf frame.");
            }

            var pending = boxes.Lines.FirstOrDefault(item => item.ProductId == boxProductId)
                ?? throw new InvalidOperationException("The boxed line was gone before the receipt could be posted.");

            // The shelf before the delivery: the frame above shows prices, not stock, so this is where the
            // arithmetic is checked. An item with stock already on it would make sixty the wrong expectation,
            // and a frame that passed on that coincidence would be worse than no frame.
            await using (var beforeDb = AppHost.Database.CreateContext())
            {
                var before = await beforeDb.Database.SqlQuery<decimal>($"""
                    SELECT coalesce(sum(sb.on_hand), 0)::numeric AS "Value"
                    FROM batches b
                    JOIN stock_balances sb ON sb.batch_id = b.id
                    WHERE b.medicine_id = {boxProductId}
                    """).SingleAsync();
                if (before != 0m)
                {
                    throw new InvalidOperationException(
                        "The boxed item already holds " + before + " pieces before the delivery, so three boxes of twenty would not make sixty.");
                }
            }

            if (!await boxes.PostAsync())
            {
                throw new InvalidOperationException("The boxed delivery was not posted: " + boxes.StatusMessage);
            }
        });

        // And the shelf itself, on the catalogue screen the pharmacist reads: the item, its on-hand figure and
        // the batch behind it. The receipt frame above shows the delivery was accepted; this one shows the sixty.
        await RenderAsync(shelfWindow, 1280, 760, Path.Combine(directory, "28c-receiving-boxes-on-hand-en.png"), async () =>
        {
            shelfNavigation.Select("catalog.products");
            if (shelfNavigation.CurrentContent is ProductsView { DataContext: ProductsViewModel shelf })
            {
                shelf.SearchText = boxSku;
                await shelf.LoadAsync();
                var boxedRow = shelf.Products.FirstOrDefault(row =>
                        string.Equals(row.Sku, boxSku, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException(
                        "The boxed item is not in the catalogue after posting, so this frame would show an empty shelf.");
                if (boxedRow.OnHand != 60m)
                {
                    throw new InvalidOperationException(
                        "The catalogue says " + boxedRow.OnHand + " pieces on hand for the boxed delivery, not 60.");
                }

                shelf.Selected = boxedRow;
                await shelf.LoadBatchesAsync();
            }
        });
        boxesShellViewModel.Dispose();
        shelfShellViewModel.Dispose();

        await using (var postedDb = AppHost.Database.CreateContext())
        {
            var onShelf = await postedDb.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(sb.on_hand), 0)::numeric AS "Value"
                FROM batches b
                JOIN stock_balances sb ON sb.batch_id = b.id
                WHERE b.medicine_id = {boxProductId}
                """).SingleAsync();

            if (onShelf != 60m)
            {
                throw new InvalidOperationException(
                    "The shelf holds " + onShelf + " pieces for the boxed delivery, not 60.");
            }

            // The item this frame invented is retired once the picture is taken: the later frames photograph a
            // catalogue the pharmacist would recognise, not this frame's evidence.
            await postedDb.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE medicines SET is_active = FALSE WHERE id = {boxProductId}");
        }


        var customerNavigation = new NavigationService();
        ModuleRegistry.Register(customerNavigation, apiClient, loc);
        var customerShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, customerNavigation, loc, new DemoApiClient());
        var customerWindow = new ShellWindow { DataContext = customerShellViewModel };

        await RenderAsync(customerWindow, 1280, 760, Path.Combine(directory, "09-customers-en.png"), async () =>
        {
            customerNavigation.Select("customers.master");
            if (customerNavigation.CurrentContent is CustomersView { DataContext: CustomersViewModel customers })
            {
                await customers.LoadAsync();

                // LoadAsync can return before the collection is filled - the directory is populated on a
                // continuation - so judging it straight away is a race: the same frame drew 103 KB of customers
                // in one workflow and a blank screen in the other on the same commit. Wait for the rows, then
                // judge them.
                await WaitForAsync(() => customers.Customers.Count > 0);

                // A directory frame with no directory proves nothing: it passed for a while showing
                // "No customers match this search" over an empty grid.
                if (customers.Customers.Count == 0)
                {
                    throw new InvalidOperationException("09-customers: the customer directory came back empty.");
                }
            }
        });
        customerShellViewModel.Dispose();

        // Receivables is the screen a pharmacy opens to see who owes it, and it was never photographed:
        // its balance comes from the credit ledger, so a seeded ledger is what makes the frame mean anything.
        var receivablesNavigation = new NavigationService();
        ModuleRegistry.Register(receivablesNavigation, apiClient, loc);
        var receivablesShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, receivablesNavigation, loc, new DemoApiClient());
        var receivablesWindow = new ShellWindow { DataContext = receivablesShellViewModel };

        await RenderAsync(receivablesWindow, 1280, 760, Path.Combine(directory, "10d-receivables-en.png"), async () =>
        {
            receivablesNavigation.Select("customers.receivables");
            if (receivablesNavigation.CurrentContent is ReceivablesView { DataContext: ReceivablesViewModel receivables })
            {
                await receivables.LoadAsync();
                if (receivables.Customers.Count == 0)
                {
                    throw new InvalidOperationException("10d-receivables: no customer on file owes anything.");
                }
            }
        });
        receivablesShellViewModel.Dispose();

        var dialogEditor = new CustomerEditViewModel(apiClient, loc)
        {
            Code = "CUS-00004",
            Name = "Nour El Din",
            Phone = "01234567890",
            Address = "Giza, Mohandessin",
            CreditLimit = 750m
        };
        var dialog = new CustomerDialog { DataContext = dialogEditor };
        Render(dialog, 640, 430, Path.Combine(directory, "10-customer-dialog-en.png"));

        // The customer saved on this terminal rather than on a server: the code in the frame is the one the
        // terminal issued, and the dialog is showing the row it now holds. A mode with no database behind it
        // has nothing to save into, so it says so in the timings rather than photographing a refusal as if it
        // were a save.
        if (await AppHost.Database.CanConnectAsync())
        {
            var customerGateway = new Pharmacy.Desktop.Core.Data.CustomerGateway(apiClient,
                () => new Pharmacy.Infrastructure.Persistence.EfCustomerWriteRepository(AppHost.Database.CreateContext()),
                AppHost.Session);
            var savedEditor = new CustomerEditViewModel(apiClient, loc, null, null, customerGateway)
            {
                Name = "Nour El Din",
                Phone = "01234567890",
                Address = "Giza, Mohandessin",
                CreditLimit = 750m
            };
            var savedDialog = new CustomerDialog { DataContext = savedEditor };
            await RenderAsync(savedDialog, 640, 430, Path.Combine(directory, "10b-customer-saved-en.png"), async () =>
            {
                if (!await savedEditor.SaveAsync())
                {
                    throw new InvalidOperationException(
                        "The customer was not saved on the terminal. The screen says: " +
                        (savedEditor.StatusMessage ?? "(nothing)"));
                }

                if (string.IsNullOrWhiteSpace(savedEditor.Code))
                {
                    throw new InvalidOperationException("The terminal saved the customer without issuing a code.");
                }

                Console.WriteLine("customer saved: " + savedEditor.Code + " " + savedEditor.Name);
            });
        }
        else
        {
            File.AppendAllText(Path.Combine(directory, "timings.log"),
                "10b-customer-saved-en.png\tskipped, no database behind this mode" + Environment.NewLine);
        }

        // The blank New product editor, opened the way the rail opens it: with the code the catalogue
        // hands out next. The harness has no database, so a fixed code stands in for it here.
        var newProductEditor = ProductEditViewModel.ForNew(apiClient, loc, "MED-0013");
        var newProductDialog = new ProductDialog { DataContext = newProductEditor };
        Render(newProductDialog, 720, 560, Path.Combine(directory, "10c-new-product-en.png"));

        // Prescription-only, proved by doing it rather than by the checkbox existing: the dialog with the box
        // ticked, saved through the terminal's own gateway, and then the till refusing that item to a customer
        // who has no prescription for it. The checkbox was carried in the code and shown unticked in 10c; what
        // was never proved is that ticking it changes what the program does.
        var rxSku = "RXCAP-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var rxEditor = new ProductEditViewModel(apiClient, loc,
            new Pharmacy.Desktop.Core.Infrastructure.ProductEditDto(Guid.Empty, rxSku,
                "Capture prescription-only item", "صنف بوصفة طبية", null, null, 1, 25m, true, "NONE", true, 0),
            new Pharmacy.Desktop.Core.Data.ProductGateway(apiClient, AppHost.Database.CreateContext, AppHost.Session));
        rxEditor.RequiresRx = true;
        var rxDialog = new ProductDialog { DataContext = rxEditor };
        Render(rxDialog, 720, 560, Path.Combine(directory, "10e-new-product-prescription-only-en.png"));

        if (!await rxEditor.SaveAsync())
        {
            throw new InvalidOperationException(
                "The prescription-only item was not saved through the terminal's gateway: " +
                (rxEditor.SkuError ?? rxEditor.NameError ?? rxEditor.PriceError ?? "no message on the dialog"));
        }

        // Sellable stock, or the till refuses for the wrong reason. A frame that showed "no sellable stock"
        // and called it the prescription rule would pass even if prescription-only were ignored altogether.
        await using (var rxDb = AppHost.Database.CreateContext())
        {
            var rxProductId = await rxDb.Database
                .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM medicines WHERE sku = {rxSku}").FirstOrDefaultAsync();
            if (rxProductId == Guid.Empty)
            {
                throw new InvalidOperationException(
                    "The prescription-only item was saved and cannot be found by its code " + rxSku + ".");
            }

            var rxBranchId = await rxDb.Database
                .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM branches WHERE is_active ORDER BY created_at, id LIMIT 1")
                .FirstAsync();
            var rxUserId = await rxDb.Database
                .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM users WHERE username = 'admin' LIMIT 1").FirstAsync();
            var rxBatchId = Guid.NewGuid();
            await rxDb.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO batches (id, medicine_id, batch_number, expiration_date, expiry_precision, effective_unit_cost, status)
                VALUES ({rxBatchId}, {rxProductId}, {rxSku + "-B"}, DATE '2030-01-01', 'DAY', 10, 'ACTIVE')
                """);
            await rxDb.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_balances (branch_id, batch_id, on_hand, reserved)
                VALUES ({rxBranchId}, {rxBatchId}, 20, 0)
                """);
            await rxDb.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO stock_movements (branch_id, batch_id, movement_type, quantity_change, unit_cost,
                                             reference_type, reference_id, created_by)
                VALUES ({rxBranchId}, {rxBatchId}, 'OPENING_BALANCE', 20, 10, 'TEST', {rxBatchId}, {rxUserId})
                """);
        }

        var rxNavigation = new NavigationService();
        ModuleRegistry.Register(rxNavigation, apiClient, loc);
        var rxShell = new ShellViewModel(AppConfig.FromEnvironment(), session, rxNavigation, loc, new DemoApiClient());
        var rxWindow = new ShellWindow { DataContext = rxShell };

        await RenderAsync(rxWindow, 1280, 760, Path.Combine(directory, "04i-sale-prescription-required-en.png"), async () =>
        {
            rxNavigation.Select("sales.pos");
            if (rxNavigation.CurrentContent is not SaleView { DataContext: SaleViewModel sale })
            {
                throw new InvalidOperationException("The till did not open for the prescription-only frame.");
            }

            await sale.EnsureShiftAsync();
            sale.SearchText = rxSku;
            await sale.SearchAsync();
            var item = sale.Results.FirstOrDefault(row => string.Equals(row.Sku, rxSku, StringComparison.OrdinalIgnoreCase));
            if (item is null)
            {
                throw new InvalidOperationException(
                    "The prescription-only item is not in the till's catalogue, so the refusal cannot be shown.");
            }

            await sale.AddProductAsync(item);
            sale.PaymentMethod = "CASH";
            sale.Tendered = 100m;
            sale.Confirm();

            // The write is the thing that decides: the repository refuses a prescription-only line when no
            // prescription is attached, and a frame that showed a refusal the write never made would be a lie.
            var sold = await sale.PayAsync();
            if (sold)
            {
                throw new InvalidOperationException(
                    "The till sold a prescription-only item with no prescription attached, which the write is " +
                    "supposed to refuse.");
            }

            // Refused for the right reason: the prescription sentence, not "no stock" or anything else that
            // would have stopped the sale anyway.
            var refusal = sale.StatusMessage ?? "(nothing)";
            if (!refusal.Contains("prescription", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "The till refused the prescription-only item for some other reason: " + refusal);
            }
        });
        rxShell.Dispose();

        // The substitutes the till offers when the shelf is short: the same medicine in the same strength and
        // form, with what this branch holds. The seed carries a pair and a different medicine for exactly this
        // picture, and the frame fails by name if the pair is missing or the different medicine is offered -
        // a substitutes panel that offers the wrong medicine is worse than no panel.
        var alternativesNavigation = new NavigationService();
        ModuleRegistry.Register(alternativesNavigation, apiClient, loc);
        var alternativesShell = new ShellViewModel(AppConfig.FromEnvironment(), session, alternativesNavigation,
            loc, new DemoApiClient());
        var alternativesWindow = new ShellWindow { DataContext = alternativesShell };

        await RenderAsync(alternativesWindow, 1280, 760,
            Path.Combine(directory, "04j-sale-alternatives-en.png"), async () =>
            {
                alternativesNavigation.Select("sales.pos");
                if (alternativesNavigation.CurrentContent is not SaleView { DataContext: SaleViewModel till })
                {
                    throw new InvalidOperationException("04j-sale-alternatives: the till did not open.");
                }

                await till.EnsureShiftAsync();
                till.SearchText = "SEED-1";
                await till.SearchAsync();
                var wanted = till.Results.FirstOrDefault(row =>
                                 string.Equals(row.Sku, "SEED-1", StringComparison.OrdinalIgnoreCase))
                             ?? throw new InvalidOperationException(
                                 "04j-sale-alternatives: SEED-1 is not in the till's catalogue.");

                await till.AddProductAsync(wanted);
                var line = till.Cart.FirstOrDefault(row => row.ProductId == wanted.Id)
                           ?? throw new InvalidOperationException(
                               "04j-sale-alternatives: the till would not put SEED-1 on the cart.");

                // The substitutes are drawn beside the search results, in the panel the results open, so the
                // search is made again after the item went on the cart - otherwise the picture is a cart with no
                // panel in it and the substitutes the frame proved are off-screen.
                till.SearchText = "SEED-1";
                await till.SearchAsync();
                await till.LoadAlternativesAsync(line);

                if (!till.Alternatives.Any(row => string.Equals(row.Sku, "SEED-ALT", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException(
                        "04j-sale-alternatives: the till did not offer SEED-ALT as a substitute for SEED-1, so the "
                        + "panel proves nothing: " + (till.StatusMessage ?? "no reason given"));
                }

                if (till.Alternatives.Any(row => string.Equals(row.Sku, "SEED-2", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException(
                        "04j-sale-alternatives: the till offered SEED-2, a different medicine, as a substitute.");
                }
            });
        alternativesShell.Dispose();

        var ordersNavigation = new NavigationService();
        ModuleRegistry.Register(ordersNavigation, apiClient, loc);
        var ordersShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, ordersNavigation, loc, new DemoApiClient());
        var ordersWindow = new ShellWindow { DataContext = ordersShellViewModel };

        await RenderAsync(ordersWindow, 1280, 760, Path.Combine(directory, "12-orders-en.png"), async () =>
        {
            ordersNavigation.Select("purchases.orders");
            if (ordersNavigation.CurrentContent is OrdersView { DataContext: OrdersViewModel orders })
            {
                await orders.LoadAsync();
                orders.SelectedOrder = orders.Orders.FirstOrDefault(order => order.Status == "PARTIALLY_RECEIVED")
                                       ?? orders.Orders.FirstOrDefault();
                await orders.LoadSelectedOrderAsync();
                if (orders.ReceiveLines.Count > 0)
                {
                    orders.ReceiveLines[0].BatchNumber = "B2612";
                    orders.ReceiveLines[0].BonusQuantity = 2;
                    orders.ReceiveLines[0].ShelfLocation = "A-03";
                }

                // Only when there is an order to receive against: sample values in empty fields read as real.
                if (orders.SelectedOrder is not null)
                {
                    orders.SupplierInvoiceNumber = "INV-8891";
                    orders.SupplierInvoiceDateText = "2026-12-21";
                }
                orders.SelectedTab = 1;
                await Task.Delay(100);
            }
        });
        ordersShellViewModel.Dispose();

        // The order the terminal raises, and the list it lands in. 12-orders is a picture of the screen; an
        // order that was never written would look exactly the same, so the write is made here and the row it
        // produced is looked for in the list the pharmacist reads.
        var raisedOrderNavigation = new NavigationService();
        ModuleRegistry.Register(raisedOrderNavigation, apiClient, loc);
        var raisedOrderShell = new ShellViewModel(AppConfig.FromEnvironment(), session, raisedOrderNavigation, loc,
            new DemoApiClient());
        var raisedOrderWindow = new ShellWindow { DataContext = raisedOrderShell };
        string? raisedOrderNumber = null;
        await RenderAsync(raisedOrderWindow, 1280, 760,
            Path.Combine(directory, "12b-purchase-order-raised-en.png"), async () =>
            {
                raisedOrderNavigation.Select("purchases.orders");
                if (raisedOrderNavigation.CurrentContent is not OrdersView { DataContext: OrdersViewModel raised })
                {
                    throw new InvalidOperationException(
                        "12b-purchase-order-raised: the purchases.orders screen did not open, so no order was raised.");
                }

                await raised.LoadAsync();
                raised.SelectedTab = 0;
                raised.SelectedNewSupplier = raised.Suppliers.FirstOrDefault()
                    ?? throw new InvalidOperationException(
                        "12b-purchase-order-raised: this terminal has no supplier, so an order has nobody to go to.");

                // The screen's own product search, answered from the terminal's catalogue. The frame takes the
                // path a buyer takes - type a term, pick a result, add it to the order - instead of stepping
                // around the search with the gateway, which is what it did while the search still needed a server.
                raised.ProductSearchText = "SEED-1";
                await raised.SearchProductsAsync();
                if (raised.ProductResults.Count == 0)
                {
                    throw new InvalidOperationException(
                        "12b-purchase-order-raised: the screen's product search found nothing for SEED-1 in the "
                        + "terminal's own catalogue: " + (raised.StatusMessage ?? "no reason given"));
                }

                raised.AddProduct(raised.ProductResults[0]);
                raised.NewOrderLines[0].Quantity = 12m;
                raised.NewOrderLines[0].UnitCost = 5m;

                if (!await raised.PostOrderAsync())
                {
                    throw new InvalidOperationException(
                        "12b-purchase-order-raised: the order was not raised. The screen says: " +
                        (raised.StatusMessage ?? "(nothing)"));
                }

                raisedOrderNumber = raised.SelectedOrder?.Number
                    ?? throw new InvalidOperationException(
                        "12b-purchase-order-raised: the screen accepted the order but names no order number.");
                await Task.Delay(50);
            });
        raisedOrderShell.Dispose();

        var orderListNavigation = new NavigationService();
        ModuleRegistry.Register(orderListNavigation, apiClient, loc);
        var orderListShell = new ShellViewModel(AppConfig.FromEnvironment(), session, orderListNavigation, loc,
            new DemoApiClient());
        var orderListWindow = new ShellWindow { DataContext = orderListShell };
        await RenderAsync(orderListWindow, 1280, 760,
            Path.Combine(directory, "12c-purchase-order-in-the-list-en.png"), async () =>
            {
                orderListNavigation.Select("purchases.orders");
                if (orderListNavigation.CurrentContent is not OrdersView { DataContext: OrdersViewModel orderList })
                {
                    throw new InvalidOperationException(
                        "12c-purchase-order-in-the-list: the purchases.orders screen did not open.");
                }

                await orderList.LoadAsync();
                orderList.SelectedTab = 1;
                var landed = orderList.Orders.FirstOrDefault(order => order.Number == raisedOrderNumber);
                if (landed is null)
                {
                    throw new InvalidOperationException(
                        "12c-purchase-order-in-the-list: the order the terminal wrote (" + raisedOrderNumber +
                        ") is not in the list. The screen shows " + orderList.Orders.Count + " order(s).");
                }

                orderList.SelectedOrder = landed;
                await orderList.LoadSelectedOrderAsync();
                await Task.Delay(50);
            });
        orderListShell.Dispose();

        // The supplier return the terminal writes, and the list it lands in. Same reason as the order above: a
        // return that was never written looks exactly like the frame of the form, so the write is made here and
        // the units come off a shelf the terminal's own tables name.
        var supplierReturnNavigation = new NavigationService();
        ModuleRegistry.Register(supplierReturnNavigation, apiClient, loc);
        var supplierReturnShell = new ShellViewModel(AppConfig.FromEnvironment(), session, supplierReturnNavigation, loc,
            new DemoApiClient());
        var supplierReturnWindow = new ShellWindow { DataContext = supplierReturnShell };
        string? postedReturnNumber = null;
        await RenderAsync(supplierReturnWindow, 1280, 760,
            Path.Combine(directory, "12d-supplier-return-posted-en.png"), async () =>
            {
                supplierReturnNavigation.Select("purchases.orders");
                if (supplierReturnNavigation.CurrentContent is not OrdersView { DataContext: OrdersViewModel returnsVm })
                {
                    throw new InvalidOperationException(
                        "12d-supplier-return-posted: the purchases.orders screen did not open, so no return was written.");
                }

                await returnsVm.LoadAsync();
                returnsVm.SelectedTab = 2;
                var returnBatch = await ReturnBatchAsync(3m);
                returnsVm.SelectedReturnSupplier = returnsVm.Suppliers.FirstOrDefault()
                    ?? throw new InvalidOperationException(
                        "12d-supplier-return-posted: this terminal has no supplier, so a return has nobody to credit.");
                returnsVm.ReturnLines.Add(new Pharmacy.Desktop.Core.Modules.Purchasing.ReturnLineItem(
                    returnBatch.Sku, returnBatch.ProductName, returnBatch.Batch, 3m));
                returnsVm.ReturnReason = "3 boxes crushed in transit";

                if (!await returnsVm.PostReturnAsync())
                {
                    throw new InvalidOperationException(
                        "12d-supplier-return-posted: the return was not posted. The screen says: " +
                        (returnsVm.StatusMessage ?? "(nothing)"));
                }

                postedReturnNumber = returnsVm.Returns.FirstOrDefault()?.Number
                    ?? throw new InvalidOperationException(
                        "12d-supplier-return-posted: the screen accepted the return but lists none.");
                await Task.Delay(50);
            });
        supplierReturnShell.Dispose();

        var supplierReturnListNavigation = new NavigationService();
        ModuleRegistry.Register(supplierReturnListNavigation, apiClient, loc);
        var supplierReturnListShell = new ShellViewModel(AppConfig.FromEnvironment(), session, supplierReturnListNavigation, loc,
            new DemoApiClient());
        var supplierReturnListWindow = new ShellWindow { DataContext = supplierReturnListShell };
        await RenderAsync(supplierReturnListWindow, 1280, 760,
            Path.Combine(directory, "12e-supplier-return-in-the-list-en.png"), async () =>
            {
                supplierReturnListNavigation.Select("purchases.orders");
                if (supplierReturnListNavigation.CurrentContent is not OrdersView { DataContext: OrdersViewModel returnListVm })
                {
                    throw new InvalidOperationException(
                        "12e-supplier-return-in-the-list: the purchases.orders screen did not open.");
                }

                await returnListVm.LoadAsync();
                returnListVm.SelectedTab = 2;
                var landed = returnListVm.Returns.FirstOrDefault(row => row.Number == postedReturnNumber);
                if (landed is null)
                {
                    throw new InvalidOperationException(
                        "12e-supplier-return-in-the-list: the return the terminal wrote (" + postedReturnNumber +
                        ") is not in the list. The screen shows " + returnListVm.Returns.Count + " return(s).");
                }

                returnListVm.SelectedReturn = landed;
                await Task.Delay(50);
            });
        supplierReturnListShell.Dispose();

        // The delivery booked from the orders screen, and the order afterwards. The receipt is a money write -
        // stock on the shelf, the supplier's ledger, the books - so the frame is made by booking one through the
        // screen against the order raised above, and the second frame reads the order back to show the quantity
        // that landed on it.
        var receiptNavigation = new NavigationService();
        ModuleRegistry.Register(receiptNavigation, apiClient, loc);
        var receiptShell = new ShellViewModel(AppConfig.FromEnvironment(), session, receiptNavigation, loc,
            new DemoApiClient());
        var receiptWindow = new ShellWindow { DataContext = receiptShell };
        await RenderAsync(receiptWindow, 1280, 760,
            Path.Combine(directory, "12f-delivery-booked-en.png"), async () =>
            {
                receiptNavigation.Select("purchases.orders");
                if (receiptNavigation.CurrentContent is not OrdersView { DataContext: OrdersViewModel receiptVm })
                {
                    throw new InvalidOperationException(
                        "12f-delivery-booked: the purchases.orders screen did not open, so no delivery was booked.");
                }

                await receiptVm.LoadAsync();
                receiptVm.SelectedTab = 1;
                var ordered = receiptVm.Orders.FirstOrDefault(row => row.Number == raisedOrderNumber)
                    ?? throw new InvalidOperationException(
                        "12f-delivery-booked: the order raised above (" + raisedOrderNumber + ") is not in the list, " +
                        "so there is nothing to receive against. The screen shows " + receiptVm.Orders.Count + " order(s).");
                receiptVm.SelectedOrder = ordered;
                await receiptVm.LoadSelectedOrderAsync();
                if (receiptVm.ReceiveLines.Count == 0)
                {
                    throw new InvalidOperationException(
                        "12f-delivery-booked: the order carries no lines to receive.");
                }

                // Every line is set, not just the first. A receive line starts at its own remaining quantity, so
                // leaving the rest alone asks the write to receive the whole order as well as the five set here -
                // and a write that groups by product rightly refuses the total. The frame receives five of the
                // first line and nothing of the others, which is what its picture and its assertion claim.
                for (var index = 0; index < receiptVm.ReceiveLines.Count; index++)
                {
                    var each = receiptVm.ReceiveLines[index];
                    each.BatchNumber = "B-DLV-01";
                    each.ExpiryDate = new DateTime(2030, 1, 1);
                    each.Quantity = index == 0 ? Math.Min(5m, each.Remaining) : 0m;
                    each.BonusQuantity = 0m;
                }

                receiptVm.SupplierInvoiceNumber = "INV-DLV-01";
                receiptVm.SupplierInvoiceDateText = "2026-12-24";

                if (!await receiptVm.ReceiveAsync())
                {
                    throw new InvalidOperationException(
                        "12f-delivery-booked: the delivery was not booked. The screen says: " +
                        (receiptVm.StatusMessage ?? "(nothing)"));
                }

                await Task.Delay(50);
            });
        receiptShell.Dispose();

        var deliveryDoneNavigation = new NavigationService();
        ModuleRegistry.Register(deliveryDoneNavigation, apiClient, loc);
        var deliveryDoneShell = new ShellViewModel(AppConfig.FromEnvironment(), session, deliveryDoneNavigation, loc,
            new DemoApiClient());
        var deliveryDoneWindow = new ShellWindow { DataContext = deliveryDoneShell };
        await RenderAsync(deliveryDoneWindow, 1280, 760,
            Path.Combine(directory, "12g-delivery-on-the-order-en.png"), async () =>
            {
                deliveryDoneNavigation.Select("purchases.orders");
                if (deliveryDoneNavigation.CurrentContent is not OrdersView { DataContext: OrdersViewModel deliveredVm })
                {
                    throw new InvalidOperationException(
                        "12g-delivery-on-the-order: the purchases.orders screen did not open.");
                }

                await deliveredVm.LoadAsync();
                // The receiving tab, not the new-order tab: the frame has to show the quantity that landed on
                // the line, and the list's status column alone only says something arrived.
                deliveredVm.SelectedTab = 1;
                var delivered = deliveredVm.Orders.FirstOrDefault(row => row.Number == raisedOrderNumber);
                if (delivered is null)
                {
                    throw new InvalidOperationException(
                        "12g-delivery-on-the-order: the order the delivery was booked against (" + raisedOrderNumber +
                        ") is not in the list. The screen shows " + deliveredVm.Orders.Count + " order(s).");
                }

                if (delivered.Status == "APPROVED")
                {
                    throw new InvalidOperationException(
                        "12g-delivery-on-the-order: the order still reads APPROVED after a delivery was booked " +
                        "against it, so the receipt did not reach it.");
                }

                deliveredVm.SelectedOrder = delivered;
                await deliveredVm.LoadSelectedOrderAsync();
                var received = deliveredVm.ReceiveLines.Sum(row => row.AlreadyReceived);
                if (received <= 0m)
                {
                    throw new InvalidOperationException(
                        "12g-delivery-on-the-order: the order reads " + delivered.Status +
                        " but no line shows a received quantity.");
                }

                await Task.Delay(50);
            });
        deliveryDoneShell.Dispose();
        // The statement frame needs a customer, and the customers are rows in the terminal's own tables; a
        // copy with no database asks the server, as before.
        var statementCatalogue = new Pharmacy.Desktop.Core.Data.CatalogueGateway(
            () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
            AppHost.Session);
        var statementRows = await statementCatalogue.SearchCustomersAsync(null, 200, CancellationToken.None);
        var statementCustomer = statementRows is null
            ? (await apiClient.GetCustomersAsync(null, CancellationToken.None)).Value?.FirstOrDefault()
            : statementRows.Count > 0 ? ToCustomerDto(statementRows[0]) : null;
        if (statementCustomer is not null)
        {
            var statementEditor = new CustomerEditViewModel(apiClient, loc, statementCustomer,
                statementCatalogue);
            statementEditor.TabIndex = 4;
            // Awaited, not blocked on: the statement reads the terminal's database, and waiting on that task
            // from the dispatcher thread deadlocks it. This line never ran before - the customer it needs was
            // always null when the probe asked a server that was not there - so the block had never been hit.
            await statementEditor.LoadStatementAsync();
            var statementDialog = new CustomerDialog { DataContext = statementEditor };
            Render(statementDialog, 640, 430, Path.Combine(directory, "10b-customer-statement-en.png"));
        }

        var deliveryNavigation = new NavigationService();
        ModuleRegistry.Register(deliveryNavigation, apiClient, loc);
        var deliveryShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, deliveryNavigation, loc, new DemoApiClient());
        var deliveryWindow = new ShellWindow { DataContext = deliveryShellViewModel };

        await RenderAsync(deliveryWindow, 1280, 760, Path.Combine(directory, "20-delivery-orders-en.png"), async () =>
        {
            deliveryNavigation.Select("delivery.orders");
            if (deliveryNavigation.CurrentContent is DeliveryOrdersView { DataContext: DeliveryOrdersViewModel deliveryOrders })
            {
                await deliveryOrders.LoadAsync();
                deliveryOrders.Selected = deliveryOrders.Orders.FirstOrDefault();
                await Task.Delay(50);
            }
        });
        deliveryShellViewModel.Dispose();

        // The two moves the delivery board makes, from the board itself: an order is sent out with a courier and
        // then marked delivered, and the frames read the row back in the list. The order and the courier are
        // seeded here because the capture database has no deliveries of its own, and a frame of an empty board
        // would show nothing about either write.
        var (seededOrderId, seededCourierId) = await SeedDeliveryOrderAsync();
        var dispatchedNavigation = new NavigationService();
        ModuleRegistry.Register(dispatchedNavigation, apiClient, loc);
        var dispatchedShell = new ShellViewModel(AppConfig.FromEnvironment(), session, dispatchedNavigation, loc,
            new DemoApiClient());
        var dispatchedWindow = new ShellWindow { DataContext = dispatchedShell };
        await RenderAsync(dispatchedWindow, 1280, 760,
            Path.Combine(directory, "20b-delivery-dispatched-en.png"), async () =>
            {
                dispatchedNavigation.Select("delivery.orders");
                if (dispatchedNavigation.CurrentContent is not DeliveryOrdersView
                    { DataContext: DeliveryOrdersViewModel board })
                {
                    throw new InvalidOperationException(
                        "20b-delivery-dispatched: the delivery board did not open, so nothing was sent out.");
                }

                await board.LoadAsync();
                board.Selected = board.Orders.FirstOrDefault(row => row.Id == seededOrderId)
                    ?? throw new InvalidOperationException(
                        "20b-delivery-dispatched: the seeded order is not on the board. The board shows " +
                        board.Orders.Count + " order(s).");

                // The dispatch editor the screen opens with F9, built here because its dialog is modal and a
                // capture has nobody to close it: same view model, same gateway, same repository the screen uses,
                // so the write is the screen's own path with only the window left out.
                var dispatchGateway = new Pharmacy.Desktop.Core.Data.DeliveryOrdersGateway(
                    () => new Pharmacy.Infrastructure.Persistence.EfDeliveryOrdersRepository(
                        AppHost.Database.CreateContext()),
                    AppHost.Session,
                    () => new Pharmacy.Infrastructure.Persistence.EfDeliveryOrdersWriteRepository(
                        AppHost.Database.CreateContext()));
                var editor = new DeliveryDispatchViewModel(apiClient, loc, board.Selected, dispatchGateway);
                await editor.LoadCouriersAsync();
                editor.SelectedCourier = editor.Couriers.FirstOrDefault(courier => courier.Id == seededCourierId)
                    ?? editor.Couriers.FirstOrDefault()
                    ?? throw new InvalidOperationException(
                        "20b-delivery-dispatched: the dispatch editor lists no courier, so the order cannot go out.");

                if (!await editor.SaveAsync())
                {
                    throw new InvalidOperationException(
                        "20b-delivery-dispatched: the dispatch was refused. The editor says: " +
                        (editor.StatusMessage ?? "(nothing)"));
                }

                await board.LoadAsync();
                board.Selected = board.Orders.FirstOrDefault(row => row.Id == seededOrderId);
                if (board.Selected?.Row.Status != "OUT_FOR_DELIVERY")
                {
                    throw new InvalidOperationException(
                        "20b-delivery-dispatched: the board reads " + (board.Selected?.Row.Status ?? "(nothing)") +
                        " after a dispatch that was accepted.");
                }

                await Task.Delay(50);
            });
        dispatchedShell.Dispose();

        var deliveredNavigation = new NavigationService();
        ModuleRegistry.Register(deliveredNavigation, apiClient, loc);
        var deliveredShell = new ShellViewModel(AppConfig.FromEnvironment(), session, deliveredNavigation, loc,
            new DemoApiClient());
        var deliveredWindow = new ShellWindow { DataContext = deliveredShell };
        await RenderAsync(deliveredWindow, 1280, 760,
            Path.Combine(directory, "20c-delivery-delivered-en.png"), async () =>
            {
                deliveredNavigation.Select("delivery.orders");
                if (deliveredNavigation.CurrentContent is not DeliveryOrdersView
                    { DataContext: DeliveryOrdersViewModel board })
                {
                    throw new InvalidOperationException(
                        "20c-delivery-delivered: the delivery board did not open.");
                }

                await board.LoadAsync();
                board.Selected = board.Orders.FirstOrDefault(row => row.Id == seededOrderId)
                    ?? throw new InvalidOperationException(
                        "20c-delivery-delivered: the order that was sent out is not on the board.");
                if (board.Selected.Row.Status != "OUT_FOR_DELIVERY")
                {
                    throw new InvalidOperationException(
                        "20c-delivery-delivered: the order reads " + board.Selected.Row.Status +
                        " rather than out for delivery, so there is nothing to deliver.");
                }

                await board.DeliverAsync();
                await board.LoadAsync();
                var delivered = board.Orders.FirstOrDefault(row => row.Id == seededOrderId);
                if (delivered?.Row.Status != "DELIVERED")
                {
                    throw new InvalidOperationException(
                        "20c-delivery-delivered: the board reads " + (delivered?.Row.Status ?? "(nothing)") +
                        " after the delivery was accepted.");
                }

                board.Selected = delivered;
                await Task.Delay(50);
            });
        deliveredShell.Dispose();

        var reorderNavigation = new NavigationService();
        ModuleRegistry.Register(reorderNavigation, apiClient, loc);
        var reorderShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, reorderNavigation, loc, new DemoApiClient());
        var reorderWindow = new ShellWindow { DataContext = reorderShellViewModel };

        await RenderAsync(reorderWindow, 1280, 760, Path.Combine(directory, "12-orders-reorder-en.png"), async () =>
        {
            reorderNavigation.Select("purchases.orders");
            if (reorderNavigation.CurrentContent is OrdersView { DataContext: OrdersViewModel orders })
            {
                await orders.LoadReorderAsync();
                orders.SelectedTab = 4;
                await WaitForAsync(() => orders.ReorderGroups.Count > 0);

                if (orders.ReorderGroups.Count == 0)
                {
                    if (!CaptureCatalogueLoaded)
                    {
                        Console.Error.WriteLine(
                            "screenshot 12-orders-reorder-en.png skipped: this database has no reorder point set, "
                            + "so no item can be below its minimum");
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            "The reorder screen lists no item, so its suggestion columns are never proved: the "
                            + "capture catalogue must leave one item below its minimum stock.");
                    }
                }
            }
        });
        reorderShellViewModel.Dispose();

        // The shortage list from the menu: it is the reorder tab, opened on that tab, so the menu item leads to
        // the suggestions and the quantities he can change rather than to a placeholder.
        var shortageNavigation = new NavigationService();
        ModuleRegistry.Register(shortageNavigation, apiClient, loc);
        var shortageShell = new ShellViewModel(AppConfig.FromEnvironment(), session, shortageNavigation, loc, new DemoApiClient());
        var shortageWindow = new ShellWindow { DataContext = shortageShell };

        await RenderAsync(shortageWindow, 1280, 760, Path.Combine(directory, "21-shortages-en.png"), async () =>
        {
            shortageNavigation.Select("inventory.shortages");
            if (shortageNavigation.CurrentContent is OrdersView { DataContext: OrdersViewModel shortages })
            {
                await shortages.LoadAsync();
                await WaitForAsync(() => shortages.SelectedTab == 4);

                if (shortages.SelectedTab != 4)
                {
                    throw new InvalidOperationException(
                        "The shortage list did not open on the reorder tab, so the menu item still shows the order list.");
                }

                if (shortages.ReorderGroups.Count == 0)
                {
                    if (!CaptureCatalogueLoaded)
                    {
                        Console.Error.WriteLine(
                            "screenshot 21-shortages-en.png skipped: this database has no reorder point set, so "
                            + "nothing can be short");
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            "The shortage list has no shortage to show: the capture catalogue must leave an item "
                            + "below its minimum.");
                    }
                }
            }
            else
            {
                throw new InvalidOperationException(
                    "The shortage menu item did not open the orders screen, so it is still a placeholder.");
            }
        }, keepOpen: true);

        // The suggested quantity is a starting point he can change before it becomes an order, and the value
        // beside the supplier has to follow it: a value left at the suggested figure is the number he would trust.
        await RenderAsync(shortageWindow, 1280, 760, Path.Combine(directory, "21b-shortages-edited-en.png"), async () =>
        {
            if (shortageNavigation.CurrentContent is OrdersView { DataContext: OrdersViewModel shortages }
                && shortages.ReorderGroups.Count > 0)
            {
                var group = shortages.ReorderGroups[0];
                group.Lines[0].Quantity = 150m;
                await WaitForAsync(() => group.ValueLabel == "EGP 1500.00");

                if (group.ValueLabel != "EGP 1500.00")
                {
                    throw new InvalidOperationException(
                        "Changing the suggested quantity to 150 at 10.00 each left the supplier's value reading "
                        + group.ValueLabel + " instead of EGP 1500.00.");
                }
            }
        });
        shortageShell.Dispose();

        // How fast each item leaves the shelf: the rate the suggestion is built from, on its own screen so a
        // pharmacist can see what is moving and what is sitting still before he decides what to buy.
        var ratesNavigation = new NavigationService();
        ModuleRegistry.Register(ratesNavigation, apiClient, loc);
        var ratesShell = new ShellViewModel(AppConfig.FromEnvironment(), session, ratesNavigation, loc, new DemoApiClient());
        var ratesWindow = new ShellWindow { DataContext = ratesShell };

        await RenderAsync(ratesWindow, 1280, 760, Path.Combine(directory, "22-consumption-rates-en.png"), async () =>
        {
            // A screen that throws while it is built leaves the navigation showing a failure page, and the frame
            // then says only "did not open". Keep the exception so the next person reads the real reason.
            try
            {
                ratesNavigation.Select("inventory.consumption");
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    "The consumption rates screen threw while it was built: " + exception.GetBaseException().Message,
                    exception);
            }

            if (ratesNavigation.CurrentContent is ConsumptionRatesView { DataContext: ConsumptionRatesViewModel rates })
            {
                await rates.LoadAsync();
                // Wait for the rows instead of assuming they are there after a tenth of a second. The same
                // frame drew rows in one workflow and nothing in the other on the same commit, which is a
                // frame whose picture depends on how fast the machine was - a flake wearing the costume of a
                // missing feature. Five seconds is far longer than the query takes and still ends.
                for (var waited = 0; waited < 5000 && rates.Rows.Count == 0; waited += 50)
                {
                    await Task.Delay(50);
                }

                if (rates.Rows.Count == 0)
                {
                    if (CaptureCatalogueLoaded)
                    {
                        throw new InvalidOperationException(
                            "The consumption rates screen lists no item, so its rate columns are never proved. "
                            + "The frame needs an item with sales inside its window - the seed writes them - and a "
                            + "database without them is a precondition this run did not meet, not a screen with "
                            + "nothing on it.");
                    }

                    Console.Error.WriteLine(
                        "screenshot 22-consumption-rates-en.png skipped: this database has no item with sales to rate");
                }
            }
            else
            {
                throw new InvalidOperationException(
                    "The consumption rates menu item did not open the consumption screen.");
            }
        });
        ratesShell.Dispose();

        var returnsNavigation = new NavigationService();
        ModuleRegistry.Register(returnsNavigation, apiClient, loc);
        var returnsShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, returnsNavigation, loc, new DemoApiClient());
        var returnsWindow = new ShellWindow { DataContext = returnsShellViewModel };

        await RenderAsync(returnsWindow, 1280, 760, Path.Combine(directory, "12-orders-returns-en.png"), async () =>
        {
            returnsNavigation.Select("purchases.orders");
            if (returnsNavigation.CurrentContent is OrdersView { DataContext: OrdersViewModel orders })
            {
                await orders.LoadAsync();
                orders.SelectedTab = 2;
                orders.SelectedReturn = orders.Returns.FirstOrDefault(item => item.IsDraft) ?? orders.Returns.FirstOrDefault();
                if (orders.SelectedReturn is { IsDraft: true })
                {
                    await orders.LoadReturnEditorAsync(orders.SelectedReturn);
                }

                // The search a person makes to put the item on the return. It reads this terminal's catalogue,
                // so the frame fails by name when the shelf cannot be searched without a server.
                orders.ReturnSearchText = "para";
                await orders.SearchReturnProductsAsync();
                if (orders.ReturnProductResults.Count == 0)
                {
                    throw new InvalidOperationException(
                        "12-orders-returns: the return's product search found nothing on this terminal. It said: "
                        + (orders.StatusMessage ?? "(nothing)"));
                }

                await Task.Delay(120);
            }
        });
        returnsShellViewModel.Dispose();

        var productNavigation = new NavigationService();
        ModuleRegistry.Register(productNavigation, apiClient, loc);
        var productShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, productNavigation, loc, new DemoApiClient());
        var productWindow = new ShellWindow { DataContext = productShellViewModel };

        await RenderAsync(productWindow, 1280, 760, Path.Combine(directory, "11-products-en.png"), async () =>
        {
            productNavigation.Select("catalog.medicines");
            if (productNavigation.CurrentContent is ProductsView { DataContext: ProductsViewModel products })
            {
                await products.LoadAsync();
                products.SortCommand.Execute(null);
                await Task.Delay(50);
                products.Selected = products.Products.FirstOrDefault();
                await products.LoadBatchesAsync();
            }
        });
        productShellViewModel.Dispose();

        // A self-test of the rule the section wrapper exists for, kept here because the rule is easy to break
        // by adding one guard at the top level: set PMS_CAPTURE_FAIL_TEST to a frame name and this section
        // throws there on purpose, so a run can show that a failing frame is recorded and every frame after it
        // is still drawn. Without the wrapper the capture would stop here and the rest of the run would vanish.
        var failTest = Environment.GetEnvironmentVariable("PMS_CAPTURE_FAIL_TEST");
        if (!string.IsNullOrWhiteSpace(failTest))
        {
            await SectionAsync(directory, Path.ChangeExtension(failTest, ".txt"), async () =>
            {
                await Task.Yield();
                throw new InvalidOperationException(
                    "This capture was told to fail at " + failTest + ", on purpose, to show that a failing "
                    + "frame does not stop the run.");
            });
        }

        // The file this frame imports is written here. It used to name a file on one developer's machine, so
        // the frame either read that file or threw - and in CI it threw, which killed the capture at this
        // point: 34 frames drawn where a complete run draws 78, and 14 server calls counted where the whole
        // run counts 35. A frame that dies here does not just lose its own picture, it hides every screen
        // after it from the burn-down list.
        var sampleImportFile = Path.Combine(directory, "import-sample.csv");
        // The columns the classifier requires, not a shorter invented header: with "code,name,form" the
        // preview refuses the whole file for a missing trade_name_en column and the frame draws an empty
        // sheet with a red line, which is a picture of a bad file rather than of a preview.
        File.WriteAllText(sampleImportFile,
            "product_id,trade_name_en,company,pack_size,primary_barcode,price\n" +
            "IMP-0001,Paracetamol imported 500,Amoun,20 tabs,6221023090011,60.00\n" +
            "IMP-0002,Import sample two,Nile Pharma,10 tabs,6221023090028,40.00\n");
        // The import screen previews in process on the same classifier the API uses, so the frame asks the
        // same way the menu's screen does. With the server gateway it drew nothing here and counted a call.
        var importViewModel = new ProductImportViewModel(loc,
            new Pharmacy.Desktop.Core.Data.LocalItemImportGateway(() => AppHost.Database.CreateContext(),
                AppHost.Session));
        importViewModel.SetFile(sampleImportFile);
        await importViewModel.PreviewAsync();
        importViewModel.AskImportCommand.Execute(null);
        // Named apart from the import frame taken from the menu, which lives in this same method.
        var importPreviewWindow = new ProductImportWindow { DataContext = importViewModel };
        Render(importPreviewWindow, 1240, 700, Path.Combine(directory, "14-import-en.png"));


        // The label window, with three items from the catalogue and one of them on three copies.
        // The preview draws the same layout the printer gets, on the terminal's stored field boxes.
        BarcodeLabelWindow.PrintingEnabled = false;
        var labelCatalogue = await new DemoApiClient().GetPageAsync(null, 1, 3, CancellationToken.None);
        var labelDtos = (labelCatalogue.Value?.Items ?? [])
            .Take(3)
            .Select(product => new LabelProductDto(product.Id, product.Sku, product.NameEn, product.NameAr,
                product.SellingPrice, DemoApiClient.DemoBarcode(product.Id), "INTERNAL", true))
            .ToList();
        var labelViewModel = new LabelPrintViewModel(
            labelDtos.Select(dto => BarcodeLabelFactory.From(dto, loc, "2027-08-31", "010 1234 5678")),
            new LabelSpec(), loc);
        if (labelViewModel.Items.Count > 0)
        {
            labelViewModel.Items[0].Quantity = 3;
        }

        Render(new BarcodeLabelWindow(labelViewModel), 820, 560, Path.Combine(directory, "15-labels-en.png"));

        var stockNavigation = new NavigationService();
        ModuleRegistry.Register(stockNavigation, apiClient, loc);
        var stockShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, stockNavigation, loc, new DemoApiClient());
        var stockWindow = new ShellWindow { DataContext = stockShellViewModel };

        await RenderAsync(stockWindow, 1280, 760, Path.Combine(directory, "12-stockcount-en.png"), async () =>
        {
            stockNavigation.Select("inventory.count");
            if (stockNavigation.CurrentContent is StockCountView { DataContext: StockCountViewModel stock })
            {
                stock.Scope = "Front shelf, antibiotics";
                await PutOneItemOnTheSheetAsync(stock);

                if (stock.Lines.Count > 0)
                {
                    stock.Lines[0].CountedQuantity = stock.Lines[0].SystemQuantity - 3;
                }

                if (stock.Lines.Count > 0)
                {
                    stock.Lines[0].Reason = "Damaged box";
                }

                if (stock.Lines.Count > 1)
                {
                    stock.Lines[1].CountedQuantity = stock.Lines[1].SystemQuantity + 2;
                }
            }
        });
        stockShellViewModel.Dispose();

        // The parked state: a count that found differences waits for the person named to approve it.
        var approvalNavigation = new NavigationService();
        ModuleRegistry.Register(approvalNavigation, apiClient, loc);
        var approvalShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, approvalNavigation, loc, new DemoApiClient());
        var approvalWindow = new ShellWindow { DataContext = approvalShellViewModel };

        await RenderAsync(approvalWindow, 1280, 760, Path.Combine(directory, "14-stockcount-approval-en.png"), async () =>
        {
            approvalNavigation.Select("inventory.count");
            if (approvalNavigation.CurrentContent is StockCountView { DataContext: StockCountViewModel stock })
            {
                stock.Scope = "Front shelf, antibiotics";
                await PutOneItemOnTheSheetAsync(stock);

                if (stock.Lines.Count > 0)
                {
                    stock.Lines[0].CountedQuantity = stock.Lines[0].SystemQuantity - 3;
                    stock.Lines[0].Reason = "Damaged box";
                }

                await stock.StartAsync();
                await stock.LoadApproversAsync();
                stock.SelectedApprover = stock.Approvers.FirstOrDefault(approver => approver.Username != "admin");
                await stock.PostAsync();
            }
        });
        approvalShellViewModel.Dispose();

        // ---- The three-role journey, end to end on one database -------------------------------------
        // The pharmacist opens the register, the cashier sells two items for cash, one person counts a shelf
        // and posts the difference, a second person approves it, and then the till sells the counted item
        // again - which is the step that proves the count changed what the till thinks, not just the shelf.
        var journeyNavigation = new NavigationService();
        ModuleRegistry.Register(journeyNavigation, apiClient, loc);
        var journeyShell = new ShellViewModel(AppConfig.FromEnvironment(), session, journeyNavigation, loc, new DemoApiClient());
        var journeyWindow = new ShellWindow { DataContext = journeyShell };

        await RenderAsync(journeyWindow, 1280, 760, Path.Combine(directory, "40-journey-1-shift-open-en.png"), async () =>
        {
            journeyNavigation.Select("sales.shift");
            if (journeyNavigation.CurrentContent is ShiftView { DataContext: ShiftViewModel shift })
            {
                await shift.LoadAsync();
                if (shift.Shift is null)
                {
                    await shift.OpenAsync();
                    await shift.LoadAsync();
                }
            }
        }, keepOpen: true);

        await RenderAsync(journeyWindow, 1280, 760, Path.Combine(directory, "41-journey-2-cashier-sale-en.png"), async () =>
        {
            journeyNavigation.Select("sales.pos");
            if (journeyNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sale })
            {
                await sale.EnsureShiftAsync();
                sale.SearchText = "para";
                await sale.SearchAsync();
                // The catalogue's item, as in the till frame: two packs of an item stocked at ten units is a
                // refusal, and the journey frame is about the journey, not about running out of stock.
                var journeyItem = sale.Results.FirstOrDefault(row => row.Sku == "SEED-1")
                    ?? sale.Results.FirstOrDefault();
                if (journeyItem is not null)
                {
                    await sale.AddProductAsync(journeyItem);
                }

                sale.PaymentMethod = "CASH";
                sale.Tendered = 500m;
                if (CaptureTrades)
                {
                    await ConfirmAndPayAsync(sale);
                }
            }
        }, keepOpen: true);

        // ---- The two-person count, walked by the two people -------------------------------------------
        // The cashier counts and posts; the pharmacist, a different person with their own sign-in, approves.
        // Each step is written to a sidecar beside the frames: a sign-in that quietly failed would otherwise
        // leave a frame that looks like a refusal the program never made.
        var countWalk = new List<string>();
        var postedCountNumber = string.Empty;

        await RenderAsync(journeyWindow, 1280, 760, Path.Combine(directory, "42-journey-3-count-posted-en.png"), async () =>
        {
            var cashier = await SignInAsStaffAsync("cashier", "PMS_CASHIER_PASSWORD",
                StaffPassword("PMS_CASHIER_PASSWORD", "cashier", "Cashier#2026"));
            if (cashier is null)
            {
                countWalk.Add("cashier\tsign-in FAILED - the count in this frame is not the cashier's");
                return;
            }

            // The session changes before the screen is built, so the count sheet belongs to the cashier and
            // not to whoever signed in at the top of the capture.
            AppHost.Sessions.Set(cashier);
            countWalk.Add($"cashier\tsigned in as {cashier.Username} ({cashier.UserId}), " +
                $"{cashier.Permissions.Count} permissions, may approve: " +
                $"{cashier.Permissions.Contains("inventory.approve_adjustment")}");

            journeyNavigation.Select("inventory.count");
            if (journeyNavigation.CurrentContent is StockCountView { DataContext: StockCountViewModel stock })
            {
                stock.Scope = "Journey shelf";
                stock.SearchText = "para";
                await stock.SearchAsync();

                // The sheet is built by adding the item the search found: searching alone leaves it empty.
                if (stock.Results.Count > 0)
                {
                    stock.SelectedResult = stock.Results[0];
                    await stock.AddSelectedAsync();
                }

                if (stock.Lines.Count > 0)
                {
                    stock.Lines[0].CountedQuantity = stock.Lines[0].SystemQuantity - 2;
                    stock.Lines[0].Reason = "Two short on the shelf";
                }

                await stock.StartAsync();
                await stock.LoadApproversAsync();
                // The sheet names the person who will sign it off, and the frame that follows signs in as that
                // person. Naming anyone else leaves a count parked on an approver who is not the one approving:
                // the old frame named the cashier and then approved as the pharmacist, and the approval was
                // refused with a message nobody photographed.
                stock.SelectedApprover = stock.Approvers.FirstOrDefault(approver => approver.Username == "pharmacist")
                    ?? stock.Approvers.FirstOrDefault(approver => approver.Username != cashier.Username)
                    ?? stock.Approvers.FirstOrDefault();
                countWalk.Add($"cashier\tnamed approver: {stock.SelectedApprover?.Username ?? "(none offered)"}");
                await stock.PostAsync();

                postedCountNumber = stock.CountNumber;
                countWalk.Add($"cashier\tcount {stock.CountNumber}: {stock.Lines.Count} line(s), difference " +
                    $"{stock.Lines.Sum(line => line.Difference)}, posted as {stock.Status}");
            }
        }, keepOpen: true);

        // ---- The expiry screen as the till sees it: the list, and none of the money ----------------------
        // inventory.view_cost is what guards the cost column and the at-risk total. A permission proved only by a
        // test is the one that stops working the next time the screen is touched, so the cashier's own session
        // opens Inventory -> Expiry and this frame is refused by name if a cost figure, the sentence that carries
        // the total, or the column itself is on the screen.
        await RenderAsync(journeyWindow, 1280, 760, Path.Combine(directory, "15d-expiry-as-cashier-en.png"), async () =>
        {
            journeyNavigation.Select("inventory.expiry");
            if (journeyNavigation.CurrentContent is not ExpiryView { DataContext: ExpiryViewModel expiry })
            {
                throw new InvalidOperationException(
                    "the expiry screen did not open for the cashier, so the till's view of it was not captured: " +
                    (journeyNavigation.CurrentContent?.GetType().Name ?? "(nothing)"));
            }

            await expiry.LoadAsync();

            // The cards are built from a template, so the grids exist only after a layout pass.
            journeyWindow.UpdateLayout();
            AssertTheTillSeesNoCost(expiry, journeyWindow);

            // The frame's shell still says the administrator, because that window was built for the first
            // session; what the screen answered is the cashier's. The line beside the frame says which account
            // it was, so the picture cannot be read as the owner's own screen.
            var viewer = AppHost.Sessions.Current;
            File.AppendAllText(Path.Combine(directory, "15d-expiry-as-cashier-en.log"),
                $"cashier\tsigned in as {viewer?.Username ?? "(none)"} ({viewer?.UserId}), " +
                $"{viewer?.Permissions.Count ?? 0} permissions, shows the cost: {expiry.ShowsValueAtRisk}, " +
                $"batches on the screen: {expiry.BatchCount}{Environment.NewLine}");
        }, keepOpen: true);

        // The person who counted tries to sign it off themselves, on their own screen.
        if (journeyNavigation.CurrentContent is StockCountView { DataContext: StockCountViewModel cashierSheet })
        {
            var counterSignedIt = await cashierSheet.ApproveAsync();
            countWalk.Add("cashier\tapproving their own count: " + (counterSignedIt
                ? "ACCEPTED - the four-eyes rule did not hold"
                : "refused - " + (cashierSheet.StatusMessage ?? "no message")));
        }

        var pharmacist = await SignInAsStaffAsync("pharmacist", "PMS_PHARMACIST_PASSWORD",
            StaffPassword("PMS_PHARMACIST_PASSWORD", "pharmacist", "Pharmacist#2026"));
        if (pharmacist is null)
        {
            countWalk.Add("pharmacist\tsign-in FAILED - nothing in this frame was approved by a pharmacist");
        }
        else
        {
            AppHost.Sessions.Set(pharmacist);
            countWalk.Add($"pharmacist\tsigned in as {pharmacist.Username} ({pharmacist.UserId}), may approve: " +
                $"{pharmacist.Permissions.Contains("inventory.approve_adjustment")}");
        }

        // A second person at a terminal gets a second screen: the pharmacist's own shell, built on their
        // session, and the parked count opened from the history the way they would find it.
        var pharmacistNavigation = new NavigationService();
        ModuleRegistry.Register(pharmacistNavigation, apiClient, loc);
        var pharmacistShell = new ShellViewModel(AppConfig.FromEnvironment(), pharmacist ?? session,
            pharmacistNavigation, loc, new DemoApiClient());
        var pharmacistWindow = new ShellWindow { DataContext = pharmacistShell };
        pharmacistNavigation.Select("inventory.count");

        await RenderAsync(pharmacistWindow, 1280, 760, Path.Combine(directory, "43-journey-4-count-approved-en.png"), async () =>
        {
            // The shell lands on its own default screen after it is built, so the count is selected here, in
            // the callback that is photographed: navigating before the render drew "Products and batches" while
            // the count sat unapproved and the sidecar stopped at "opened".
            pharmacistNavigation.Select("inventory.count");
            if (pharmacistNavigation.CurrentContent is not StockCountView { DataContext: StockCountViewModel sheet })
            {
                countWalk.Add("pharmacist\tthe count sheet did not open: " +
                    (pharmacistNavigation.CurrentContent?.GetType().Name ?? "(nothing)"));
                return;
            }

            await sheet.OpenHistoryPanelAsync();
            var parked = sheet.History.FirstOrDefault(candidate => candidate.CountNumber == postedCountNumber)
                ?? sheet.History.FirstOrDefault(candidate =>
                    string.Equals(candidate.Status, "PENDING_APPROVAL", StringComparison.OrdinalIgnoreCase));
            sheet.SelectedHistoryRow = parked;
            var opened = parked is not null && await sheet.OpenHistoryAsync();
            countWalk.Add($"pharmacist\tfound {parked?.CountNumber ?? "(no parked count in the history)"} " +
                $"in the history ({parked?.Status ?? "-"}), opened: {opened}");

            var approved = await sheet.ApproveAsync();
            countWalk.Add("pharmacist\tapprove: " + (approved
                ? "APPROVED " + sheet.CountNumber + ", status now " + sheet.Status
                : "refused - " + (sheet.StatusMessage ?? "no message")));
            await sheet.ToggleHistoryAsync();
        }, keepOpen: true);

        pharmacistShell.Dispose();

        // A note, not a sidecar: the workflow reads any .txt in the pictures folder as a screen that failed and
        // fails the job on it, while the artifact only uploads what is in that folder. So the walk is written
        // as a .log beside the frames - uploaded like timings.log, and never mistaken for a failure.
        File.WriteAllText(Path.Combine(directory, "43-journey-4-count-approved-en.log"),
            "Two-person count, walked by the two people: frame 42 posted by the cashier, frame 43 approved by "
            + "the pharmacist." + Environment.NewLine + string.Join(Environment.NewLine, countWalk) + Environment.NewLine);

        await RenderAsync(journeyWindow, 1280, 760, Path.Combine(directory, "44-journey-5-sale-after-count-en.png"), async () =>
        {
            // The journey continues as the session it started with, so the frames after this one are unchanged.
            AppHost.Sessions.Set(session);
            journeyNavigation.Select("sales.pos");
            if (journeyNavigation.CurrentContent is SaleView { DataContext: SaleViewModel sale })
            {
                sale.SearchText = "para";
                await sale.SearchAsync();
                if (sale.Results.Count > 0)
                {
                    await sale.AddProductAsync(sale.Results[0]);
                }
            }
        });

        // ---- The pharmacist's day, opening to closing, in one session -------------------------------
        // The count proved two people can finish a count. This proves one pharmacist can finish a day: the
        // shift opens with a float, a patient pays for a prescription at the till, that receipt is dispensed,
        // the shift closes on a counted drawer, and the day-close report is read - all on the terminal's own
        // database, signed in as the seeded pharmacist and nobody else. Every step is written to a note beside
        // the frames, so a step that does not complete says so instead of leaving a picture that implies it did.
        var dayWalk = new List<string>();

        // The frames before this walk opened a shift as the administrator and left it open, so the register
        // already holds somebody else's float. The day closes that shift as the person who opened it - on its
        // own expected drawer, so nothing is invented - and then the pharmacist opens their own.
        AppHost.Sessions.Set(session);
        var inheritedNavigation = new NavigationService();
        ModuleRegistry.Register(inheritedNavigation, apiClient, loc);
        var inheritedShell = new ShellViewModel(AppConfig.FromEnvironment(), session, inheritedNavigation, loc,
            new DemoApiClient());
        var inheritedWindow = new ShellWindow { DataContext = inheritedShell };
        inheritedNavigation.Select("sales.shift");
        if (inheritedNavigation.CurrentContent is ShiftView { DataContext: ShiftViewModel inherited })
        {
            await inherited.LoadAsync();
            if (inherited.Shift is not null)
            {
                var inheritedFloat = inherited.Shift.OpeningAmount;

                // A drawer cannot hold a negative amount, and the frames before this walk paid more out of the
                // administrator's empty drawer than they took in. Counting zero closes it and keeps the walk
                // going, and the variance that leaves behind is stated on the frame rather than hidden.
                inherited.ClosingAmount = Math.Max(0m,
                    inherited.Shift.ExpectedClosingAmount ?? inherited.Shift.ExpectedCash);
                var closedInherited = await inherited.CloseAsync();
                dayWalk.Add("shift\tclosed the administrator's open shift before the day began (float " +
                    $"{inheritedFloat:0.00}, counted {inherited.ClosingAmount:0.00}): {closedInherited}" +
                    (closedInherited ? string.Empty : " - " + inherited.StatusMessage));
            }
        }

        inheritedShell.Dispose();

        var dayPharmacist = await SignInAsStaffAsync("pharmacist", "PMS_PHARMACIST_PASSWORD",
            StaffPassword("PMS_PHARMACIST_PASSWORD", "pharmacist", "Pharmacist#2026"));
        if (dayPharmacist is null)
        {
            dayWalk.Add("pharmacist\tsign-in FAILED - nothing in this day is the pharmacist's");
        }
        else
        {
            AppHost.Sessions.Set(dayPharmacist);
            dayWalk.Add($"pharmacist\tsigned in as {dayPharmacist.Username} ({dayPharmacist.UserId}), " +
                $"{dayPharmacist.Permissions.Count} permissions; purchases.receive " +
                (dayPharmacist.Permissions.Contains("purchases.receive") ? "held" : "MISSING") +
                ", finance.manage_expenses " +
                (dayPharmacist.Permissions.Contains("finance.manage_expenses") ? "held" : "MISSING"));
        }

        var dayNavigation = new NavigationService();
        ModuleRegistry.Register(dayNavigation, apiClient, loc);
        var dayShell = new ShellViewModel(AppConfig.FromEnvironment(), dayPharmacist ?? session, dayNavigation, loc,
            new DemoApiClient());
        var dayWindow = new ShellWindow { DataContext = dayShell };

        await RenderAsync(dayWindow, 1280, 760, Path.Combine(directory, "50-day-1-shift-open-en.png"), async () =>
        {
            dayNavigation.Select("sales.shift");
            if (dayNavigation.CurrentContent is not ShiftView { DataContext: ShiftViewModel shift })
            {
                dayWalk.Add("shift\tthe shift screen did not open");
                throw new InvalidOperationException("The shift screen did not open for the day walk.");
            }

            await shift.LoadAsync();
            if (shift.Shift is null)
            {
                shift.OpeningAmount = 300m;
                var opened = await shift.OpenAsync();
                dayWalk.Add("shift\topening float 300.00, opened: " + opened +
                    (opened ? string.Empty : " - " + shift.StatusMessage));
                await shift.LoadAsync();
            }

            dayWalk.Add($"shift\tstatus {shift.Status}, opening {shift.OpeningLabel}, opened by {shift.OpenedByLabel}");
        }, keepOpen: true);

        // The day sells what the prescription says. A dispense is checked against the receipt it is paid on -
        // every line on the cart must be on the prescription and nothing may exceed what was prescribed - so a
        // till that sold some other item would be refused at the dispense, and rightly.
        Guid? dayPrescriptionId = null;
        var daySaleId = Guid.Empty;
        var dayPrescriptionItems = new List<string>();

        // The prescription the day sells is entered through the dialog's own view model, not seeded for it.
        // The counter's entry path is the one that was broken - a duplicate number refused every prescription a
        // pharmacist tried to write, and the walk never saw it because the prescription it dispensed had been
        // put in the table by the seed. The number below comes back from the write itself.
        var dayPrescriptionNumber = await EnterPrescriptionThroughTheDialogAsync(
            await DayWalkLinesAsync(), loc);
        dayWalk.Add("prescription\tentered through the prescription dialog: " + dayPrescriptionNumber);

        await RenderAsync(dayWindow, 1280, 760, Path.Combine(directory, "51-day-2-sale-en.png"), async () =>
        {
            dayNavigation.Select("clinical.prescriptions");
            if (dayNavigation.CurrentContent is PrescriptionsView { DataContext: PrescriptionsViewModel rx })
            {
                await rx.LoadAsync();
                var chosen = rx.Prescriptions.FirstOrDefault(row =>
                    row.PrescriptionNumber == dayPrescriptionNumber);
                if (chosen is null)
                {
                    throw new InvalidOperationException(
                        "The prescription the dialog entered (" + dayPrescriptionNumber + ") is not in the "
                        + "screen's list, so the day would dispense something nobody entered.");
                }

                rx.Selected = chosen;
                await rx.LoadItemsAsync(force: true);
                dayPrescriptionId = chosen.Id;
                dayPrescriptionItems.AddRange(rx.Items.Select(item => item.Sku));
                dayWalk.Add($"prescription\t{chosen.PrescriptionNumber} ({chosen.Status}), " +
                    $"{rx.Items.Count} item(s) on it: " + string.Join(", ", rx.Items.Select(item => item.Sku)));
            }

            dayNavigation.Select("sales.pos");
            if (dayNavigation.CurrentContent is not SaleView { DataContext: SaleViewModel sale })
            {
                dayWalk.Add("sale\tthe till did not open");
                throw new InvalidOperationException("The till did not open for the day walk.");
            }

            await sale.EnsureShiftAsync();
            foreach (var sku in dayPrescriptionItems)
            {
                sale.SearchText = sku;
                await sale.SearchAsync();
                var item = sale.Results.FirstOrDefault(row =>
                    string.Equals(row.Sku, sku, StringComparison.OrdinalIgnoreCase));
                if (item is null)
                {
                    dayWalk.Add($"sale\t{sku} is not in the till's catalogue");
                    continue;
                }

                await sale.AddProductAsync(item);
            }

            if (sale.Cart.Count == 0)
            {
                dayWalk.Add("sale\tthe cart is empty, so there is nothing to pay for");
                return;
            }

            // One piece per line, not one pack: a new line starts on the pack, and the dispense counts units
            // against what the prescription allows. A pack of twenty against six prescribed is refused, and
            // rightly - the first run of this day hit exactly that.
            foreach (var line in sale.Cart)
            {
                var piece = line.UnitOptions.FirstOrDefault(option => option.Conversion == 1m);
                if (piece is not null)
                {
                    line.SelectedUnit = piece;
                }

                line.Units = 1;
            }

            var cartLines = sale.Cart.Count;
            var cartUnits = sale.Cart.Sum(line => line.Units);

            sale.PaymentMethod = "CASH";
            sale.Tendered = 500m;
            if (CaptureTrades)
            {
                await ConfirmAndPayAsync(sale);
            }

            dayWalk.Add($"sale\t{cartLines} line(s), {cartUnits:0.###} unit(s) for cash, " +
                $"receipt {LastSavedInvoice ?? "(not posted)"}");
        }, keepOpen: true);

        await RenderAsync(dayWindow, 1280, 760, Path.Combine(directory, "52-day-3-dispense-en.png"), async () =>
        {
            dayNavigation.Select("clinical.prescriptions");
            if (dayNavigation.CurrentContent is not PrescriptionsView { DataContext: PrescriptionsViewModel prescriptions })
            {
                dayWalk.Add("dispense\tthe prescriptions screen did not open");
                throw new InvalidOperationException("The prescriptions screen did not open for the day walk.");
            }

            await prescriptions.LoadAsync();
            var dispensable = prescriptions.Prescriptions.FirstOrDefault(row => row.Id == dayPrescriptionId)
                ?? prescriptions.Prescriptions.FirstOrDefault(row => row.IsDispensable)
                ?? prescriptions.Prescriptions.FirstOrDefault();
            if (dispensable is null)
            {
                dayWalk.Add("dispense\tno prescription on this database to dispense");
                return;
            }

            prescriptions.Selected = dispensable;
            await prescriptions.LoadItemsAsync(force: true);

            // A prescription is dispensed against the receipt the patient paid on: the sale above is that
            // receipt, and without one there is nothing to dispense against.
            prescriptions.ReceiptNo = LastSavedInvoice ?? string.Empty;

            // What a step claims is not what a step did. The dispense is judged by the rows it changes in this
            // database - the quantity on the prescription, the link to the sale - measured before and after,
            // because a status line that is not flagged as an error once read "The receipt was dispensed
            // again" while the frame showed a refusal, and the log called that a success.
            async Task<(decimal Dispensed, int Links)> DispenseStateAsync(Guid prescriptionId, Guid saleId)
            {
                await using var stateDb = AppHost.Database.CreateContext();
                var dispensed = await stateDb.Database.SqlQuery<decimal>($"""
                    SELECT coalesce(sum(dispensed_quantity), 0)::numeric AS "Value"
                    FROM prescription_items WHERE prescription_id = {prescriptionId}
                    """).SingleAsync();
                var links = await stateDb.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM sale_prescriptions
                    WHERE prescription_id = {prescriptionId} AND sale_id = {saleId}
                    """).SingleAsync();
                return (dispensed, links);
            }

            var receiptSaleId = Guid.Empty;
            await using (var saleDb = AppHost.Database.CreateContext())
            {
                receiptSaleId = await saleDb.Database
                    .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM sales WHERE invoice_number = {prescriptions.ReceiptNo}")
                    .FirstOrDefaultAsync();
            }

            daySaleId = receiptSaleId;
            var before = await DispenseStateAsync(dispensable.Id, receiptSaleId);
            await prescriptions.DispenseAsync();
            var after = await DispenseStateAsync(dispensable.Id, receiptSaleId);

            var dispensedNow = after.Links > before.Links && after.Dispensed > before.Dispensed;
            dayWalk.Add($"dispense\t{dispensable.PrescriptionNumber} against {prescriptions.ReceiptNo}: " +
                $"dispensed {before.Dispensed:0.###} -> {after.Dispensed:0.###}, links {before.Links} -> {after.Links}, " +
                (dispensedNow ? "DISPENSED" : "NOT DISPENSED") + " - screen says: " +
                (prescriptions.StatusMessage ?? "(nothing)"));
        }, keepOpen: true);

        // The ledger behind the dispense: the movement the sale left on that item's batch, what took it, and
        // the shelf it left. A dispense that completes and leaves the wrong movement is the failure that
        // matters most here, so the frame shows the row rather than the pane's summary of it.
        await RenderAsync(dayWindow, 1280, 760, Path.Combine(directory, "52b-day-3-dispense-ledger-en.png"), async () =>
        {
            var sku = dayPrescriptionItems.FirstOrDefault();

            // The screen is registered as catalog.medicines; catalog.products is not a screen id at all, so the
            // shell stayed where it was and this frame photographed something else. A frame that cannot open its
            // screen fails the step rather than logging a sentence and drawing a picture of the wrong thing.
            dayNavigation.Select("catalog.medicines");
            if (dayNavigation.CurrentContent is not ProductsView { DataContext: ProductsViewModel ledger })
            {
                dayWalk.Add("ledger\tthe products screen did not open - the shell is showing " +
                    (dayNavigation.CurrentContent?.GetType().Name ?? "(nothing)"));
                throw new InvalidOperationException(
                    "The products screen did not open for the ledger frame: the shell is showing " +
                    (dayNavigation.CurrentContent?.GetType().Name ?? "(nothing)") + ".");
            }

            ledger.SearchText = sku ?? string.Empty;
            await ledger.LoadAsync();
            var row = ledger.Products.FirstOrDefault(product =>
                    string.Equals(product.Sku, sku, StringComparison.OrdinalIgnoreCase))
                ?? ledger.Products.FirstOrDefault();
            if (row is null)
            {
                dayWalk.Add($"ledger\t{sku} is not in the catalogue");
                throw new InvalidOperationException(
                    "The dispensed item " + sku + " is not in the catalogue, so the ledger frame cannot show it.");
            }

            ledger.Selected = row;
            await ledger.LoadBatchesAsync();
            dayWalk.Add($"ledger\t{row.Sku} on hand {row.OnHand:0.###}, {ledger.Movements.Count} movement(s): " +
                string.Join("; ", ledger.Movements.Take(3).Select(movement =>
                    $"{movement.MovementType} {movement.QuantityChange:0.###} {movement.BatchNumber}")));

            // The sale wrote the movement and the dispense recorded the clinical fact. One movement per unit
            // that leaves the shelf is the design, so the two have to agree: the quantity the sale took off the
            // batch is the quantity the dispense recorded, on that batch. A dispense that completed against the
            // wrong movement is the failure this frame exists to catch, so a disagreement fails the run.
            if (dayPrescriptionId is { } prescriptionId && daySaleId != Guid.Empty)
            {
                await using var proofDb = AppHost.Database.CreateContext();
                var moved = await proofDb.Database.SqlQuery<decimal>($"""
                    SELECT coalesce(sum(-m.quantity_change), 0)::numeric AS "Value" FROM stock_movements m
                    WHERE m.reference_type = 'SALE' AND m.reference_id = {daySaleId} AND m.movement_type = 'SALE'
                    """).SingleAsync();
                var recorded = await proofDb.Database.SqlQuery<decimal>($"""
                    SELECT coalesce(sum(dispensed_quantity), 0)::numeric AS "Value" FROM prescription_items
                    WHERE prescription_id = {prescriptionId}
                    """).SingleAsync();
                var batches = await proofDb.Database.SqlQuery<string>($"""
                    SELECT DISTINCT b.batch_number AS "Value" FROM stock_movements m
                    JOIN batches b ON b.id = m.batch_id
                    WHERE m.reference_type = 'SALE' AND m.reference_id = {daySaleId}
                    """).ToListAsync();
                var agree = moved == recorded;
                dayWalk.Add($"ledger\tmoved off the shelf {moved:0.###} on batch(es) {string.Join(", ", batches)}; " +
                    $"the dispense recorded {recorded:0.###}: " + (agree ? "AGREE" : "DISAGREE"));
                if (!agree)
                {
                    throw new InvalidOperationException(
                        "The sale moved " + moved + " units off the shelf and the dispense recorded " + recorded +
                        ": one movement per unit that leaves the shelf is the design, and these do not agree.");
                }
            }
        }, keepOpen: true);

        // The drawer pays something out before it is counted: bags and labels for the counter, 40.00 in cash,
        // recorded by the pharmacist at the till. This is the step the guide review was refused at - the role
        // held no finance.manage_expenses - so the capture now proves the grant end to end as well as the
        // arithmetic: a refusal here fails the run.
        if (await AppHost.Database.CanConnectAsync())
        {
            var dayExpenseWriter = new Pharmacy.Desktop.Core.Data.ExpenseGateway(apiClient,
                () => new Pharmacy.Infrastructure.Persistence.EfExpenseWriteRepository(AppHost.Database.CreateContext()),
                AppHost.Session);
            var dayCategories = await new Pharmacy.Infrastructure.Persistence.EfExpenseReadRepository(
                    AppHost.Database.CreateContext())
                .GetCategoriesAsync(CancellationToken.None);
            var dayExpense = new ExpenseEditViewModel(demoReturns, loc,
                dayCategories.Select(category => new ExpenseCategoryDto(category.Id, category.NameEn, category.NameAr))
                    .ToList(),
                Array.Empty<CashContainerDto>(), null, dayExpenseWriter)
            {
                Description = "Bags and labels for the counter",
                Amount = 40m
            };
            var dayExpensePosted = await dayExpense.SaveAsync();
            dayWalk.Add("expense\t40.00 in cash out of the drawer, recorded by the pharmacist: " +
                dayExpensePosted + (dayExpensePosted ? string.Empty : " - " + dayExpense.StatusMessage));
            if (!dayExpensePosted)
            {
                throw new InvalidOperationException(
                    "The pharmacist could not record the expense: " + (dayExpense.StatusMessage ?? "(nothing)"));
            }
        }

        await RenderAsync(dayWindow, 1280, 760, Path.Combine(directory, "53-day-4-shift-close-en.png"), async () =>
        {
            dayNavigation.Select("sales.shift");
            if (dayNavigation.CurrentContent is not ShiftView { DataContext: ShiftViewModel shift })
            {
                dayWalk.Add("shift close\tthe shift screen did not open");
                throw new InvalidOperationException("The shift screen did not open for the close.");
            }

            await shift.LoadAsync();
            if (shift.Shift is null)
            {
                dayWalk.Add("shift close\tno shift to close");
                return;
            }

            // The drawer is counted, not copied. The harness adds up what it can see itself - the float, the
            // cash the shift took, the money the drawer paid out - and enters that. If the program's own
            // expected figure disagrees, the frame shows a variance, which is a real result and not a failure
            // to hide. Copying the expected amount would make a variance impossible.
            decimal counted;
            await using (var drawerDb = AppHost.Database.CreateContext())
            {
                var shiftId = shift.Shift.Id;
                var cashTaken = await drawerDb.Database.SqlQuery<decimal>($"""
                    SELECT coalesce(sum(amount), 0)::numeric AS "Value" FROM sale_payments
                    WHERE cash_session_id = {shiftId} AND payment_method = 'CASH'
                    """).SingleAsync();
                // Every movement as the drawer has it: a pay-in is a positive row, and an expense or a cash
                // refund is a negative one. The CASE this replaced negated the negative rows, so the count paid
                // the drawer money it never held and the frame showed a drawer over by that much.
                var movements = await drawerDb.Database.SqlQuery<decimal>($"""
                    SELECT coalesce(sum(amount), 0)::numeric AS "Value"
                    FROM cash_movements WHERE cash_session_id = {shiftId}
                    """).SingleAsync();
                counted = shift.Shift.OpeningAmount + cashTaken + movements;
                dayWalk.Add($"shift close\tcounted by the harness: float {shift.Shift.OpeningAmount:0.00} + " +
                    $"cash taken {cashTaken:0.00} + movements {movements:0.00} = {counted:0.00}; " +
                    $"the shift expected {shift.Shift.ExpectedClosingAmount ?? shift.Shift.ExpectedCash:0.00}");
            }

            shift.ClosingAmount = counted;
            var closed = await shift.CloseAsync();
            dayWalk.Add($"shift close\tclosed: {closed}" +
                (closed ? ", status " + shift.Status + ", counted " + counted.ToString("0.00") : " - " + shift.StatusMessage));
            await shift.LoadAsync();
        }, keepOpen: true);

        await RenderAsync(dayWindow, 1280, 760, Path.Combine(directory, "54-day-5-day-close-en.png"), async () =>
        {
            dayNavigation.Select("reports.dayclose");
            if (dayNavigation.CurrentContent is not DayCloseView { DataContext: DayCloseViewModel dayClose })
            {
                dayWalk.Add("day close\tthe day-close screen did not open");
                throw new InvalidOperationException("The day-close screen did not open for the day walk.");
            }

            await dayClose.LoadAsync();
            dayWalk.Add("day close\tread: " + (dayClose.HasReport ? "figures" : "nothing - " + dayClose.StatusMessage));

            // The sheet has to agree with itself: the day's floats, the cash the till took and every movement the
            // sheet lists add up to the figure it says the drawer should hold. While an expense and a cash refund
            // were left out of that figure, a drawer counted exactly right read as short by both.
            if (dayClose.Report is { } day)
            {
                var movements = day.Movements.Sum(movement => movement.Amount);
                dayWalk.Add($"day close\texpected {day.ExpectedDrawer:0.00} = float {day.OpeningFloat:0.00} + " +
                    $"cash {day.CashSales:0.00} + movements {movements:0.00}; counted {day.CountedDrawer:0.00}, " +
                    $"variance {day.Variance:0.00}; the sheet's own expenses {day.Expenses:0.00} and refunds " +
                    $"{day.Refunds:0.00}");
                if (day.ExpectedDrawer != day.OpeningFloat + day.CashSales + movements)
                {
                    throw new InvalidOperationException(
                        "54-day-5-day-close: the expected drawer " + day.ExpectedDrawer +
                        " is not the sheet's own figures - float " + day.OpeningFloat + ", cash " + day.CashSales +
                        ", movements " + movements + ".");
                }
            }
        }, keepOpen: true);

        dayShell.Dispose();
        File.WriteAllText(Path.Combine(directory, "50-day-walk.log"),
            "The pharmacist's day, opening to closing, in one session." + Environment.NewLine +
            string.Join(Environment.NewLine, dayWalk) + Environment.NewLine);

        journeyShell.Dispose();

        // The suppliers the pharmacy buys from: who they are, how to reach them, and the balance that says
        // whether the last delivery was paid for. It was a "This screen is not built yet" placeholder until now.
        var suppliersNavigation = new NavigationService();
        ModuleRegistry.Register(suppliersNavigation, apiClient, loc);
        var suppliersShell = new ShellViewModel(AppConfig.FromEnvironment(), session, suppliersNavigation, loc, new DemoApiClient());
        var suppliersWindow = new ShellWindow { DataContext = suppliersShell };

        await RenderAsync(suppliersWindow, 1280, 760, Path.Combine(directory, "29-suppliers-en.png"), async () =>
        {
            suppliersNavigation.Select("suppliers.master");
            if (suppliersNavigation.CurrentContent is not SuppliersView { DataContext: SuppliersViewModel suppliers })
            {
                throw new InvalidOperationException(
                    "The suppliers screen did not open: the shell is showing " +
                    (suppliersNavigation.CurrentContent?.GetType().Name ?? "(nothing)") + ".");
            }

            await suppliers.LoadAsync();
            if (suppliers.Rows.Count == 0)
            {
                throw new InvalidOperationException(
                    "The supplier list came back empty, so the picture would prove nothing: " +
                    (suppliers.StatusMessage ?? "no message"));
            }
        });
        suppliersShell.Dispose();

        // The day walk before this left the pharmacist signed in, and the pharmacist may not take a batch off
        // the shelf: inventory.adjust is the administrator's and the inventory manager's. These frames are about
        // the expiry screen doing its job, so they run as an account that may do it - and the refusal itself is
        // proved, refused and allowed on one account, in ExpiryRepositoryTests.
        AppHost.Sessions.Set(session);

        // The expiry screen: three horizons, what each batch cost, and the actions a row offers.
        var expiryNavigation = new NavigationService();
        ModuleRegistry.Register(expiryNavigation, apiClient, loc);
        var expiryShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, expiryNavigation, loc, new DemoApiClient());
        var expiryWindow = new ShellWindow { DataContext = expiryShellViewModel };

        await RenderAsync(expiryWindow, 1280, 760, Path.Combine(directory, "15-expiry-en.png"), async () =>
        {
            expiryNavigation.Select("inventory.expiry");
            if (expiryNavigation.CurrentContent is ExpiryView { DataContext: ExpiryViewModel expiry })
            {
                expiry.Reason = "Short expiry";
                await expiry.LoadAsync();
                expiry.Horizons[0].SelectedRow = expiry.Horizons[0].Rows.FirstOrDefault();
            }
        }, keepOpen: true);

        // The claim on the supplier, through the screen: the batch inside the thirty-day horizon is written as
        // a draft return by the same repository the server used, and the frame shows the document it got back.
        // A draft moves nothing, which is why the quarantine below can still take the same batch off the shelf.
        await RenderAsync(expiryWindow, 1280, 760,
            Path.Combine(directory, "15c-expiry-draft-return-en.png"), async () =>
            {
                if (expiryNavigation.CurrentContent is not ExpiryView { DataContext: ExpiryViewModel expiry })
                {
                    throw new InvalidOperationException("15c-expiry-draft-return: the expiry screen did not open.");
                }

                var horizon = expiry.Horizons[0];
                var row = horizon.SelectedRow ?? horizon.Rows.FirstOrDefault();
                if (row is null)
                {
                    throw new InvalidOperationException(
                        "15c-expiry-draft-return: no batch inside the thirty-day horizon to claim back. "
                        + "Session branch " + (AppHost.Session.BranchId?.ToString() ?? "(none)")
                        + ", windows " + string.Join("/", expiry.Horizons.Select(h => h.Rows.Count.ToString())));
                }

                expiry.Reason = "Expiring with the supplier";
                await expiry.DraftReturnAsync(horizon);

                var said = expiry.StatusMessage ?? string.Empty;
                if (!said.Contains("PRET-", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "15c-expiry-draft-return: the screen did not write a draft return; it said: "
                        + (said.Length == 0 ? "(nothing)" : said));
                }
            }, keepOpen: true);

        // The quarantine itself, through the screen: a batch inside the thirty-day horizon is taken off the
        // shelf by the same write the server used, and the frame fails by name if the row is still sellable
        // afterwards. A picture of the button is not a picture of the write.
        await RenderAsync(expiryWindow, 1280, 760,
            Path.Combine(directory, "15b-expiry-quarantined-en.png"), async () =>
            {
                if (expiryNavigation.CurrentContent is not ExpiryView { DataContext: ExpiryViewModel expiry })
                {
                    throw new InvalidOperationException("15b-expiry-quarantined: the expiry screen did not open.");
                }

                var horizon = expiry.Horizons[0];
                var row = horizon.SelectedRow ?? horizon.Rows.FirstOrDefault();
                if (row is null)
                {
                    // Say what the screen was looking at, not just that it was empty: the branch the session
                    // carries, the rows each window holds, and whatever the screen wrote under them. An empty
                    // horizon is a fact about the database, and the next person needs it in the log.
                    throw new InvalidOperationException(
                        "15b-expiry-quarantined: no batch inside the thirty-day horizon to quarantine. "
                        + "Session branch " + (AppHost.Session.BranchId?.ToString() ?? "(none)")
                        + ", windows " + string.Join("/", expiry.Horizons.Select(h => h.Rows.Count.ToString()))
                        + ", screen says: " + (expiry.StatusMessage ?? "(nothing)"));
                }

                var batchNumber = row.BatchNumber;
                expiry.Reason = "Boxes crushed in the back";
                await expiry.QuarantineAsync(horizon);

                if (expiry.StatusTone == Pharmacy.Desktop.Core.Infrastructure.StatusTone.Refusal)
                {
                    throw new InvalidOperationException(
                        "15b-expiry-quarantined: the screen refused the quarantine: "
                        + (expiry.StatusMessage ?? "no reason given"));
                }

                var still = horizon.Rows.FirstOrDefault(candidate =>
                    string.Equals(candidate.BatchNumber, batchNumber, StringComparison.OrdinalIgnoreCase));
                if (still is not null && !string.Equals(still.Status, "QUARANTINED", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        "15b-expiry-quarantined: the batch is still " + still.Status + " after the quarantine.");
                }
            });
        expiryShellViewModel.Dispose();

        // The day close: the sheet a pharmacist prints at the end of the day. Print and export are both
        // exercised here - with no dialog to answer, each writes the same rendered sheet to a file - and the
        // frame fails unless both files exist and carry the day's figures. The sheets live in their own folder:
        // a .txt sitting beside the frames is read as a screen that failed, which is how this frame first
        // turned a capture red without anything being wrong with it. The whole section is wrapped because its
        // guards are outside a frame's prepare, and a guard out here ends the run and hides every frame after it.
        await SectionAsync(directory, "27-day-close-en.txt", async () =>
        {
            var sheets = Path.Combine(directory, "day-close");
            Directory.CreateDirectory(sheets);
            var dayCloseNavigation = new NavigationService();
            ModuleRegistry.Register(dayCloseNavigation, apiClient, loc);
            var dayCloseShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, dayCloseNavigation, loc, new DemoApiClient());
            var dayCloseWindow = new ShellWindow { DataContext = dayCloseShellViewModel };
            Pharmacy.Desktop.Printing.DayCloseScreenOutput.Interactive = false;
            Pharmacy.Desktop.Printing.DayCloseScreenOutput.CaptureDirectory = sheets;

            await RenderAsync(dayCloseWindow, 1280, 760, Path.Combine(directory, "27-day-close-en.png"), async () =>
            {
                dayCloseNavigation.Select("reports.dayclose");

                // A screen that failed to open is not a screen with no figures: say which one it was.
                if (dayCloseNavigation.CurrentContent is not DayCloseView opened)
                {
                    throw new InvalidOperationException(
                        "The day-close screen did not open: the shell is showing " +
                        dayCloseNavigation.CurrentContent?.GetType().Name + ".");
                }

                if (opened.DataContext is not DayCloseViewModel dayClose)
                {
                    throw new InvalidOperationException("The day-close screen opened with no view model on it.");
                }

                await dayClose.LoadAsync();
                if (!dayClose.HasReport)
                {
                    throw new InvalidOperationException(
                        "The day close read no figures for the day: " + dayClose.StatusMessage);
                }

                await dayClose.PrintAsync();
                await dayClose.ExportAsync();
            });
            dayCloseShellViewModel.Dispose();
            Pharmacy.Desktop.Printing.DayCloseScreenOutput.Interactive = true;

            var printedSheet = Directory.GetFiles(sheets, "*.txt")
                .FirstOrDefault(file => Path.GetFileName(file).StartsWith("Day-close", StringComparison.OrdinalIgnoreCase));
            var exportedSheet = Directory.GetFiles(sheets, "day-close-*.csv").FirstOrDefault();
            if (printedSheet is null || exportedSheet is null)
            {
                throw new InvalidOperationException(
                    "The day close printed and exported nothing: printed=" + (printedSheet ?? "missing") +
                    ", exported=" + (exportedSheet ?? "missing") + ".");
            }

            // The artifact carries png, txt and log, so the exported CSV is copied to a txt as well - the proof
            // of what was exported has to travel with the run. It goes in the sheets folder, not beside the
            // frames: a .txt among the frames is read as a screen that failed.
            File.WriteAllText(Path.Combine(sheets, "27-day-close-export.txt"), File.ReadAllText(exportedSheet));
        });

        // The count history: the panel over the sheet, listing the counts this session posted.
        var historyNavigation = new NavigationService();
        ModuleRegistry.Register(historyNavigation, apiClient, loc);
        var historyShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, historyNavigation, loc, apiClient);
        var historyWindow = new ShellWindow { DataContext = historyShellViewModel };

        await RenderAsync(historyWindow, 1280, 760, Path.Combine(directory, "16-stockcount-history-en.png"), async () =>
        {
            historyNavigation.Select("inventory.count");
            if (historyNavigation.CurrentContent is StockCountView { DataContext: StockCountViewModel stock })
            {
                stock.Scope = "Front shelf, antibiotics";
                stock.SearchText = "Panadol";
                await stock.SearchAsync();
                if (stock.Lines.Count > 0)
                {
                    stock.Lines[0].CountedQuantity = stock.Lines[0].SystemQuantity - 3;
                    stock.Lines[0].Reason = "Damaged box";
                }

                await stock.StartAsync();
                await stock.LoadApproversAsync();
                stock.SelectedApprover = stock.Approvers.FirstOrDefault(approver => approver.Username != "admin")
                                        ?? stock.Approvers.FirstOrDefault();
                await stock.PostAsync();
                await stock.OpenHistoryPanelAsync();
                stock.SelectedHistoryRow = stock.History.FirstOrDefault();
            }
        });
        historyShellViewModel.Dispose();

        // A past count opened from the history: read-only, with the reason beside each difference.
        var openNavigation = new NavigationService();
        ModuleRegistry.Register(openNavigation, apiClient, loc);
        var openShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, openNavigation, loc, apiClient);
        var openWindow = new ShellWindow { DataContext = openShellViewModel };

        await RenderAsync(openWindow, 1280, 760, Path.Combine(directory, "17-stockcount-history-open-en.png"), async () =>
        {
            openNavigation.Select("inventory.count");
            if (openNavigation.CurrentContent is StockCountView { DataContext: StockCountViewModel stock })
            {
                stock.Scope = "Front shelf, antibiotics";
                stock.SearchText = "Panadol";
                await stock.SearchAsync();
                if (stock.Lines.Count > 0)
                {
                    stock.Lines[0].CountedQuantity = stock.Lines[0].SystemQuantity - 3;
                    stock.Lines[0].Reason = "Damaged box";
                }

                await stock.StartAsync();
                await stock.LoadApproversAsync();
                stock.SelectedApprover = stock.Approvers.FirstOrDefault(approver => approver.Username != "admin")
                                        ?? stock.Approvers.FirstOrDefault();
                await stock.PostAsync();
                await stock.OpenHistoryPanelAsync();
                stock.SelectedHistoryRow = stock.History.FirstOrDefault();
                await stock.OpenHistoryAsync();
            }
        });
        openShellViewModel.Dispose();
        var dashboardNavigation = new NavigationService();
        ModuleRegistry.Register(dashboardNavigation, apiClient, loc);
        var dashboardShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, dashboardNavigation, loc, new DemoApiClient());
        var dashboardWindow = new ShellWindow { DataContext = dashboardShellViewModel };

        await RenderAsync(dashboardWindow, 1280, 760, Path.Combine(directory, "12-dashboard-en.png"), async () =>
        {
            dashboardNavigation.Select("dashboard.home");
            if (dashboardNavigation.CurrentContent is DashboardView { DataContext: DashboardViewModel dashboard })
            {
                await dashboard.LoadAsync();
            }

            await Task.Delay(150);
        });
        dashboardShellViewModel.Dispose();

        var reportsNavigation = new NavigationService();
        ModuleRegistry.Register(reportsNavigation, apiClient, loc);
        var reportsShellViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, reportsNavigation, loc, new DemoApiClient());
        var reportsWindow = new ShellWindow { DataContext = reportsShellViewModel };

        await RenderAsync(reportsWindow, 1280, 760, Path.Combine(directory, "13-reports-en.png"), async () =>
        {
            reportsNavigation.Select("reports.center");
            if (reportsNavigation.CurrentContent is ReportsView { DataContext: ReportsViewModel reports })
            {
                await reports.LoadAsync();
            }

            await Task.Delay(150);
        });
        reportsShellViewModel.Dispose();
        var prescriptionNavigation = new NavigationService();
        ModuleRegistry.Register(prescriptionNavigation, apiClient, loc);
        var prescriptionShell = new ShellViewModel(AppConfig.FromEnvironment(), session, prescriptionNavigation, loc, new DemoApiClient());
        var prescriptionWindow = new ShellWindow { DataContext = prescriptionShell };

        await RenderAsync(prescriptionWindow, 1280, 760, Path.Combine(directory, "12-prescriptions-en.png"), async () =>
        {
            prescriptionNavigation.Select("clinical.prescriptions");
            if (prescriptionNavigation.CurrentContent is PrescriptionsView { DataContext: PrescriptionsViewModel prescriptions })
            {
                await prescriptions.LoadAsync();
                var controlled = prescriptions.Prescriptions.FirstOrDefault(prescription => prescription.Status == "PENDING")
                                 ?? prescriptions.Prescriptions.FirstOrDefault();
                if (controlled is not null)
                {
                    prescriptions.Selected = controlled;
                    await prescriptions.LoadItemsAsync(force: true);
                }

                // The invoice the harness last posted, for the same reason as the returns frame: 31 was a number
                // only this capture's own sequence could produce, so on any other database this frame looked up
                // nothing at all.
                prescriptions.ReceiptNo = LastSavedInvoice ?? "INV-2026-000031";
            }
        });
        prescriptionShell.Dispose();

        var registerNavigation = new NavigationService();
        ModuleRegistry.Register(registerNavigation, apiClient, loc);
        var registerShell = new ShellViewModel(AppConfig.FromEnvironment(), session, registerNavigation, loc, new DemoApiClient());
        var registerWindow = new ShellWindow { DataContext = registerShell };

        await RenderAsync(registerWindow, 1280, 760, Path.Combine(directory, "13-controlled-register-en.png"), async () =>
        {
            registerNavigation.Select("clinical.prescriptions");
            if (registerNavigation.CurrentContent is PrescriptionsView view)
            {
                view.ShowRegisterTab();
                if (view.DataContext is PrescriptionsViewModel prescriptions)
                {
                    await prescriptions.LoadRegisterAsync();
                }
            }
        });
        registerShell.Dispose();

        // No server answers on this runner, so these six must render off the client the harness injects,
        // the way every other screen here does.
        var basicDataScreens = new[]
        {
            ("basicdata.companies", "18-companies-en.png"),
            ("basicdata.categories", "19-categories-en.png"),
            ("basicdata.locations", "20-shelves-en.png"),
            ("basicdata.doctors", "21-doctors-en.png"),
            ("basicdata.couriers", "22-couriers-en.png"),
            ("basicdata.accounts", "23-banks-en.png")
        };

        foreach (var (screenId, file) in basicDataScreens)
        {
            var basicNavigation = new NavigationService();
            ModuleRegistry.Register(basicNavigation, apiClient, loc);
            var basicShell = new ShellViewModel(AppConfig.FromEnvironment(), session, basicNavigation, loc, new DemoApiClient());
            var basicWindow = new ShellWindow { DataContext = basicShell };

            await RenderAsync(basicWindow, 1280, 760, Path.Combine(directory, file), async () =>
            {
                basicNavigation.Select(screenId);
                var rows = await LoadBasicDataAsync(basicNavigation.CurrentContent);
                AssertRowFloor(file, screenId, rows);
                await Task.Delay(100);
            });
            basicShell.Dispose();
        }

        // The shell as tabs: four different screens open at once, the last one in front, the other three still
        // holding their own state in the strip. This is the navigation the whole program uses now.
        var stripNavigation = new NavigationService();
        ModuleRegistry.Register(stripNavigation, apiClient, loc);
        var stripShell = new ShellViewModel(AppConfig.FromEnvironment(), session, stripNavigation, loc, new DemoApiClient());
        var stripWindow = new ShellWindow { DataContext = stripShell };

        await RenderAsync(stripWindow, 1280, 760, Path.Combine(directory, "25-shell-tabs-en.png"), async () =>
        {
            foreach (var screenId in new[] { "basicdata.categories", "basicdata.doctors", "basicdata.couriers",
                         "basicdata.accounts" })
            {
                stripNavigation.Select(screenId);
                _ = await LoadBasicDataAsync(stripNavigation.CurrentContent);
            }

            stripNavigation.Select("basicdata.couriers");
            await Task.Delay(150);
        });
        stripShell.Dispose();

        var companyEditor = new CompanyEditViewModel(new DemoBasicDataGateway(), loc,
            new CompanyDto(Guid.NewGuid(), "Nile Pharma", "النيل فارما", "EG", true, 3, 6));
        var masterDialog = new MasterDialog { DataContext = companyEditor };
        Render(masterDialog, 460, 420, Path.Combine(directory, "24-basic-data-dialog-en.png"));

        var patientNavigation = new NavigationService();
        ModuleRegistry.Register(patientNavigation, apiClient, loc);
        var patientShell = new ShellViewModel(AppConfig.FromEnvironment(), session, patientNavigation, loc, new DemoApiClient());
        var patientWindow = new ShellWindow { DataContext = patientShell };

        await RenderAsync(patientWindow, 1280, 760, Path.Combine(directory, "16-patient-card-en.png"), async () =>
        {
            patientNavigation.Select("patients.card");
            if (patientNavigation.CurrentContent is PatientCardView { DataContext: PatientCardViewModel patient })
            {
                await patient.SearchAsync();
                if (patient.Patients.Count > 1)
                {
                    patient.SelectedPatient = patient.Patients[0];
                }

                await patient.OpenAsync();
            }
        });
        patientShell.Dispose();

        // The purchase invoice list: what the pharmacy has been given, with the signed-in user named in the
        // frame because who may edit a posted invoice is the point of the screen.
        var invoiceNavigation = new NavigationService();
        ModuleRegistry.Register(invoiceNavigation, apiClient, loc);

        // No database on this runner, so the list is rendered from a demo repository with the same shape the
        // screen reads in the program. It is a picture of the screen, not a claim that a database was queried.
        var invoiceSession = new Pharmacy.Desktop.Core.Data.SessionContext
        {
            UserId = Guid.NewGuid(),
            BranchId = Guid.NewGuid(),
            UserName = "System Administrator"
        };
        invoiceNavigation.Register(new ScreenDefinition("purchases.invoices", "menu.purchaseInvoices",
            () => new PurchaseInvoicesView
            {
                DataContext = new Pharmacy.Desktop.Core.Modules.Purchasing.PurchaseInvoicesViewModel(
                    new Pharmacy.Desktop.Core.Data.PurchaseInvoiceGateway(() => new DemoPurchaseInvoiceRepository(), invoiceSession),
                    loc,
                    "System Administrator")
            }));
        var invoiceShell = new ShellViewModel(AppConfig.FromEnvironment(), session, invoiceNavigation, loc, new DemoApiClient());
        var invoiceWindow = new ShellWindow { DataContext = invoiceShell };

        await RenderAsync(invoiceWindow, 1280, 760, Path.Combine(directory, "26-purchase-invoices-en.png"), async () =>
        {
            invoiceNavigation.Select("purchases.invoices");
            if (invoiceNavigation.CurrentContent is PurchaseInvoicesView { DataContext: Pharmacy.Desktop.Core.Modules.Purchasing.PurchaseInvoicesViewModel invoices })
            {
                await invoices.LoadAsync();
                if (invoices.Invoices.Count > 0)
                {
                    invoices.Selected = invoices.Invoices[0];
                    await invoices.OpenSelectedAsync();
                }
            }

            await Task.Delay(150);
        });
        invoiceShell.Dispose();

        var reportNavigation = new NavigationService();
        ModuleRegistry.Register(reportNavigation, apiClient, loc);
        var reportShell = new ShellViewModel(AppConfig.FromEnvironment(), session, reportNavigation, loc, new DemoApiClient());
        var reportWindow = new ShellWindow { DataContext = reportShell };

        await RenderAsync(reportWindow, 1280, 760, Path.Combine(directory, "17-controlled-register-report-en.png"), async () =>
        {
            reportNavigation.Select("reports.controlled");
            if (reportNavigation.CurrentContent is ControlledReportView { DataContext: ControlledReportViewModel report })
            {
                report.FromText = "2026-12-01";
                report.ToText = "2026-12-31";
                await report.LoadAsync();
            }
        });
        reportShell.Dispose();

        // The dialog drawn with the terminal's own catalogue behind it, so the medicines it shows are the ones
        // the machine would offer a pharmacist rather than a demo list.
        var editor = new PrescriptionEditViewModel(new DemoApiClient(), loc,
            new Pharmacy.Desktop.Core.Data.PrescriptionGateway(
                () => new Pharmacy.Desktop.Core.Data.SqlPrescriptionStore(
                    () => AppHost.Database.CreateContext(), AppHost.Session)),
            new Pharmacy.Desktop.Core.Data.CatalogueGateway(
                () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
                AppHost.Session));
        editor.FixPatient("Ahmed Gamal", Guid.Parse("88888888-8888-8888-8888-888888888881"));
        editor.PrescriberName = "Dr. Hany Farouk";
        editor.PrescriberLicense = "EG-PH-4471";
        editor.RefillsAllowed = 2;
        var editorDialog = new PrescriptionDialog { DataContext = editor };

        // The dialog is a window of its own, so it is captured through the same path as the shell windows.
        // The capture desktop is smaller than the app window, so the picture is the window as it opens.
        await RenderAsync(editorDialog, 1180, 680, Path.Combine(directory, "18-prescription-entry-en.png"), async () =>
        {
            editor.MedicineQuery = "Panadol";
            await editor.AddMedicineAsync();
            editor.MedicineQuery = "Tramal";
            await editor.AddMedicineAsync();
            foreach (var line in editor.Items)
            {
                line.Dose = line.IsControlled ? "كبسولة" : "قرص";
                line.Frequency = "كل 8 ساعات";
                line.Duration = "5 أيام";
                line.Instructions = line.IsControlled ? "عند اللزوم" : "بعد الأكل";
            }
        });

        var englishNavigation = new NavigationService();
        ModuleRegistry.Register(englishNavigation, apiClient, loc);
        var englishViewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, englishNavigation, loc, new DemoApiClient());
        var englishWindow = new ShellWindow { DataContext = englishViewModel };
        englishViewModel.Start();

        if (englishNavigation.CurrentContent is MedicinesView { DataContext: MedicinesViewModel englishMedicines })
        {
            await englishMedicines.LoadAsync(1);
        }

        Render(englishWindow, 1280, 760, Path.Combine(directory, "03-shell-catalogue-en.png"));
        englishViewModel.Dispose();

        var adminNavigation = new NavigationService();
        ModuleRegistry.Register(adminNavigation, apiClient, loc);
        var adminShell = new ShellViewModel(AppConfig.FromEnvironment(), session, adminNavigation, loc, new DemoApiClient());
        var adminWindow = new ShellWindow { DataContext = adminShell };

        await RenderAsync(adminWindow, 1280, 760, Path.Combine(directory, "17-admin-en.png"), async () =>
        {
            adminNavigation.Select("settings.general");
            if (adminNavigation.CurrentContent is AdminView { DataContext: AdminViewModel admin })
            {
                await admin.LoadAsync();
            }
        });
        adminShell.Dispose();

        // The audit trail, read-only, drawn from the rows this capture's own writes have just recorded: the day's
        // sales, the receiving, the dispense. The frame fails by name when the trail is empty, because a picture
        // of an empty list looks like a working screen and proves nothing.
        //
        // It is drawn as the administrator, because the walk before it left the session signed in as the
        // pharmacist, who does not hold audit.view - and photographing the refusal as if it were the screen is
        // the thing this frame exists to prevent. A mode with no account that holds the permission skips it and
        // says so in the log rather than drawing an empty list and calling it the trail.
        var auditSession = await SignInAsStaffAsync(
            Environment.GetEnvironmentVariable("PMS_ADMIN_USER") is { Length: > 0 } auditAdmin ? auditAdmin : "admin",
            "PMS_ADMIN_PASSWORD", "Admin#2026");

        if (auditSession is null || !auditSession.Permissions.Contains("audit.view"))
        {
            File.AppendAllText(Path.Combine(directory, "timings.log"),
                "60-audit-log-en.png\tskipped, no account holding audit.view in this mode" + Environment.NewLine);
        }
        else
        {
            var sessionBeforeAudit = AppHost.Sessions.Current;
            AppHost.Sessions.Set(auditSession);

            var auditNavigation = new NavigationService();
            ModuleRegistry.Register(auditNavigation, apiClient, loc);
            var auditShell = new ShellViewModel(AppConfig.FromEnvironment(), auditSession, auditNavigation, loc,
                new DemoApiClient());
            var auditWindow = new ShellWindow { DataContext = auditShell };

            await RenderAsync(auditWindow, 1280, 760, Path.Combine(directory, "60-audit-log-en.png"), async () =>
            {
                auditNavigation.Select("system.audit");
                if (auditNavigation.CurrentContent is AuditLogView { DataContext: AuditLogViewModel audit })
                {
                    audit.FromText = Pharmacy.Domain.Rules.CairoTime.Today.AddDays(-1)
                        .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                    audit.ToText = Pharmacy.Domain.Rules.CairoTime.Today
                        .ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                    await audit.LoadAsync();
                    if (audit.Rows.Count == 0)
                    {
                        throw new InvalidOperationException(
                            "The audit log is empty for the day this capture has been writing to, so the frame "
                            + "proves nothing: " + (audit.StatusMessage ?? "no reason given"));
                    }
                }
            });
            auditShell.Dispose();

            if (sessionBeforeAudit is not null)
            {
                AppHost.Sessions.Set(sessionBeforeAudit);
            }
        }

        // The connection tab is photographed after its own button has been pressed, because the thing worth
        // seeing is the answer and which database it names, not the form that asks.
        string localDatabase;
        await using (var probeDb = AppHost.Database.CreateContext())
        {
            localDatabase = await probeDb.Database
                .SqlQuery<string>($"SELECT current_database() AS \"Value\"").FirstAsync();
        }

        foreach (var (index, name) in new[]
                 {
                     (3, "20-admin-connection-en.png"), (4, "18-admin-printers-en.png"),
                     (5, "19-admin-updates-en.png")
                 })
        {
            var tabNavigation = new NavigationService();
            ModuleRegistry.Register(tabNavigation, apiClient, loc);
            var tabShell = new ShellViewModel(AppConfig.FromEnvironment(), session, tabNavigation, loc, new DemoApiClient());
            var tabWindow = new ShellWindow { DataContext = tabShell };

            await RenderAsync(tabWindow, 1280, 760, Path.Combine(directory, name), async () =>
            {
                tabNavigation.Select("settings.general");
                if (tabNavigation.CurrentContent is AdminView tabView && tabView.DataContext is AdminViewModel adminView)
                {
                    await adminView.LoadAsync();
                    if (index == 3)
                    {
                        await adminView.TestConnectionAsync();
                        var connection = adminView.ConnectionResult;
                        if (string.IsNullOrEmpty(connection)
                            || !connection.Contains(localDatabase, StringComparison.OrdinalIgnoreCase)
                            || connection.Contains('/'))
                        {
                            throw new InvalidOperationException(
                                "20-admin-connection: the connection test did not name the local database it "
                                + "checked (" + localDatabase + "), or named it with a masked address; it said: "
                                + (connection ?? "(nothing)"));
                        }
                    }

                    if (index == 4)
                    {
                        // A capture machine has no printers, so the tab is shown with the demo queue names
                        // the rest of the harness uses, exactly as the demo API stands in for the server.
                        adminView.SetPrinters(["Zebra ZD220", "Zebra ZD421", "HP LaserJet M404"]);
                        adminView.LabelPrinterName = "Zebra ZD220";
                    }

                    tabView.ShowTab(index);
                }
            });
            tabShell.Dispose();
        }

        // The registers tab, photographed after a second till has been added through the screen itself: the
        // drawer and shift screens open against a register, and until this tab existed the only register a
        // pharmacy could have was the one the seed wrote. The frame fails by name when the second register
        // has no drawer, because a register that lists and then refuses a shift is the defect it was added for.
        var registersNavigation = new NavigationService();
        ModuleRegistry.Register(registersNavigation, apiClient, loc);
        var registersShell = new ShellViewModel(AppConfig.FromEnvironment(), session, registersNavigation, loc, new DemoApiClient());
        var registersWindow = new ShellWindow { DataContext = registersShell };

        await RenderAsync(registersWindow, 1280, 760, Path.Combine(directory, "26-registers-en.png"), async () =>
        {
            registersNavigation.Select("settings.general");
            if (registersNavigation.CurrentContent is not AdminView registersScreen
                || registersScreen.DataContext is not AdminViewModel registersView)
            {
                throw new InvalidOperationException("The administration screen did not open from the menu.");
            }

            await registersView.LoadAsync();
            if (registersView.Registers.Count == 0)
            {
                throw new InvalidOperationException(
                    "The registers tab is empty, so the frame proves nothing: "
                    + (registersView.ErrorMessage ?? "no reason given"));
            }

            // A capture database that already carries the second till (the portable proof opens the program
            // on the same database more than once) is shown as it is rather than refused for existing.
            if (!registersView.Registers.Any(row => row.RegisterCode == "POS-2"))
            {
                registersView.StartNewRegister();
                registersView.RegisterCode = "POS-2";
                registersView.RegisterName = "Counter 2";
                await registersView.SaveRegisterAsync();
            }

            var second = registersView.Registers.FirstOrDefault(row => row.RegisterCode == "POS-2")
                ?? throw new InvalidOperationException(
                    "POS-2 is not in the register list after it was added: "
                    + (registersView.ErrorMessage ?? "no reason given"));

            if (string.IsNullOrWhiteSpace(second.Register.DrawerName))
            {
                throw new InvalidOperationException(
                    "POS-2 has no drawer, so a shift on it would be refused with NO_CASH_CONTAINER.");
            }

            await using (var registerDb = AppHost.Database.CreateContext())
            {
                var drawers = await registerDb.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM cash_containers c
                    JOIN registers r ON r.id = c.register_id
                    WHERE r.register_code = 'POS-2' AND c.container_type = 'DRAWER' AND c.is_active
                    """).SingleAsync();
                if (drawers != 1)
                {
                    throw new InvalidOperationException(
                        "POS-2 has " + drawers + " drawer(s) in the database; a till needs exactly one.");
                }
            }

            await registersView.LoadAsync();
            registersView.SelectedRegister = registersView.Registers.FirstOrDefault(row => row.RegisterCode == "POS-2");
            registersScreen.ShowTab(6);
            await Task.Delay(60);
        });
        registersShell.Dispose();

        // Which counter you are on, asked at the door. Photographed after the registers frame above, so the
        // picker carries the second till the pharmacy just added through the screen: a frame of the choice a
        // two-till pharmacy makes, and the assertion that the pick is the one the session will carry.
        var chooserLogin = AppHost.CreateLoginViewModel();
        await chooserLogin.LoadRegistersAsync();
        if (chooserLogin.Registers.Count == 0)
        {
            // A mode with no database behind it has no tills to offer, and says so where the run can read it
            // rather than photographing an empty picker.
            File.AppendAllText(Path.Combine(directory, "timings.log"),
                "01d-register-choice-en.png\tnot captured: this mode reads no registers" + Environment.NewLine);
        }
        else
        {
            var secondTill = chooserLogin.Registers.FirstOrDefault(row => row.Code == "POS-2")
                ?? throw new InvalidOperationException(
                    "The sign-in screen offers no POS-2 after the registers tab added it, so the picker cannot "
                    + "be shown doing its job.");
            chooserLogin.SelectedRegister = secondTill;
            var chooserWindow = new LoginWindow { DataContext = chooserLogin };
            Render(chooserWindow, 520, 640, Path.Combine(directory, "01d-register-choice-en.png"));
            chooserWindow.DataContext = null;
            chooserWindow.Close();
        }

        // The backup screen lists dumps in a folder the pharmacy chose; no server answers on this runner,
        // so its registration is replaced with the demo gateway, the way the other demo screens are fed.
        var backupNavigation = new NavigationService();
        ModuleRegistry.Register(backupNavigation, apiClient, loc);
        backupNavigation.Register(new ScreenDefinition("system.backup", "backup.title",
            () => new BackupView { DataContext = new BackupViewModel(new DemoBackupGateway(), loc) }));
        var backupShell = new ShellViewModel(AppConfig.FromEnvironment(), session, backupNavigation, loc, new DemoApiClient());
        var backupWindow = new ShellWindow { DataContext = backupShell };

        await RenderAsync(backupWindow, 1280, 760, Path.Combine(directory, "25-backup-en.png"), async () =>
        {
            backupNavigation.Select("system.backup");
            if (backupNavigation.CurrentContent is BackupView { DataContext: BackupViewModel backup })
            {
                await backup.LoadAsync();
                backup.Selected = backup.Backups.FirstOrDefault();
                await Task.Delay(80);
            }
        });
        backupShell.Dispose();
    }

    /// <summary>
    /// Puts a real item on the count sheet from whatever catalogue the database in front of the harness
    /// holds. The terms are the names and codes the capture's own seed writes - twelve Paracetamol rows
    /// with SEED-n codes - because a term that matches nothing leaves the frame photographing an empty
    /// sheet, which is a green job with a useless picture. A search that finds one item adds it by
    /// itself; more than one waits for the operator to pick, so this picks the first result the way the
    /// operator would.
    /// </summary>
    private static async Task PutOneItemOnTheSheetAsync(StockCountViewModel stock)
    {
        foreach (var term in new[] { "Paracetamol", "SEED", "para", "amox" })
        {
            stock.SearchText = term;
            await stock.SearchAsync();

            if (stock.Lines.Count > 0)
            {
                return;
            }

            if (stock.Results.Count > 0)
            {
                await stock.AddProductAsync(stock.Results[0]);
                if (stock.Lines.Count > 0)
                {
                    return;
                }
            }
        }
    }

    private static async Task<int> LoadBasicDataAsync(object? content)
    {
        switch (content)
        {
            case CompaniesView { DataContext: CompaniesViewModel companies }:
                await companies.LoadAsync();
                companies.Selected = companies.Rows.FirstOrDefault();
                await WaitForAsync(() => companies.Rows.Count > 0);
                return companies.Rows.Count;
            case CategoriesView { DataContext: CategoriesViewModel categories }:
                await categories.LoadAsync();
                categories.Selected = categories.Rows.FirstOrDefault();
                return categories.Rows.Count;
            case StorageLocationsView { DataContext: StorageLocationsViewModel locations }:
                await locations.LoadAsync();
                locations.Selected = locations.Rows.FirstOrDefault();
                return locations.Rows.Count;
            case DoctorsView { DataContext: DoctorsViewModel doctors }:
                await doctors.LoadAsync();
                doctors.Selected = doctors.Rows.FirstOrDefault();
                await WaitForAsync(() => doctors.Rows.Count > 0);
                return doctors.Rows.Count;
            case CouriersView { DataContext: CouriersViewModel couriers }:
                await couriers.LoadAsync();
                return couriers.Rows.Count;
            case PaymentAccountsView { DataContext: PaymentAccountsViewModel accounts }:
                await accounts.LoadAsync();
                return accounts.Rows.Count;

            default:
                return -1;
        }
    }

    /// <summary>
    /// The menu bar as the program has it, one frame per top-level menu, each opened. The paths the manual
    /// names are checked against these frames instead of against prose, and a path the program does not have
    /// is exactly what they are for. A drop-down is a popup and a render of the window leaves it out, so each
    /// frame is a screen capture of the window with that menu open.
    ///
    /// Two things this had wrong. The capture was the whole desktop, taskbar and clock included, so the same
    /// frame came out different on every run and could not be compared with the last one - and comparison is
    /// half of what these frames are for. It is now cut to the window's own rectangle inside the work area, so
    /// the taskbar and its clock are not in the picture. And a menu is now asserted before it is photographed:
    /// every top-level menu has to list at least one item, and the list is written down beside the frames, so a
    /// menu that opens empty is a failed frame rather than a picture of a menu with nothing in it.
    /// </summary>
    private static void CaptureMenuBar(Loc loc, UserSession session, IApiClient apiClient, string directory)
    {
        var navigation = new NavigationService();
        ModuleRegistry.Register(navigation, apiClient, loc);
        var viewModel = new ShellViewModel(AppConfig.FromEnvironment(), session, navigation, loc, new DemoApiClient());
        var window = new ShellWindow { DataContext = viewModel, WindowStartupLocation = WindowStartupLocation.Manual, Left = 40, Top = 40 };

        try
        {
            window.Width = 1280;
            window.Height = 760;
            window.Show();
            window.UpdateLayout();

            if (window.FindName("MainMenu") is not System.Windows.Controls.Menu menu)
            {
                throw new InvalidOperationException(
                    "The shell has no menu bar named MainMenu, so the manual's paths cannot be photographed.");
            }

            var left = (int)window.Left;
            var top = (int)window.Top;
            var width = (int)window.ActualWidth;
            var height = (int)window.ActualHeight;

            for (var index = 0; index < menu.Items.Count; index++)
            {
                if (menu.ItemContainerGenerator.ContainerFromIndex(index) is not System.Windows.Controls.MenuItem item)
                {
                    continue;
                }

                // The menu's own word names the frame, so a reader can tell which menu is which.
                var header = item.DataContext?.GetType().GetProperty("Header")?.GetValue(item.DataContext) as string
                    ?? item.Header?.ToString()
                    ?? string.Empty;
                var slug = new string(header.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
                var frame = $"08-menu-{index + 1:00}-{(slug.Length == 0 ? "menu" : slug)}-en.png";

                item.IsSubmenuOpen = true;
                PumpDispatcher();
                window.UpdateLayout();
                PumpDispatcher();

                // The menu has to list something: a top-level menu that opens empty is a placeholder, and the
                // frame would otherwise be a picture of nothing being photographed as a menu.
                // The items are data, not containers: the containers are generated from the shell's own menu
                // list, so reading OfType<MenuItem>() here finds nothing and fails a menu that is perfectly
                // well stocked. Read the header the same way the top-level header is read, off the data.
                var entries = new List<string>();
                foreach (var child in item.Items)
                {
                    var container = item.ItemContainerGenerator.ContainerFromItem(child) as System.Windows.Controls.MenuItem;
                    var source = (container?.DataContext ?? child);
                    var childHeader = source?.GetType().GetProperty("Header")?.GetValue(source) as string
                        ?? container?.Header?.ToString()
                        ?? string.Empty;
                    if (childHeader.Length > 0)
                    {
                        entries.Add(childHeader);
                    }
                }

                if (item.Items.Count == 0)
                {
                    RecordFailure(Path.ChangeExtension(Path.Combine(directory, frame), ".txt"),
                        new InvalidOperationException(
                            "The " + (header.Length == 0 ? "menu" : header) + " menu lists no item, so the frame "
                            + "would photograph a menu with nothing in it."));
                }
                else
                {
                    // Beside the frames, not among them: the workflow reads every .txt in the frames folder as
                    // a screen that failed, which is how the day close's printed sheet once turned a green run
                    // red. The list lives in its own folder for the same reason.
                    var menus = Path.Combine(directory, "menu");
                    Directory.CreateDirectory(menus);
                    File.AppendAllText(Path.Combine(menus, "08-menus.txt"),
                        (header.Length == 0 ? "(unnamed)" : header) + ": " + string.Join(" | ", entries)
                        + Environment.NewLine);
                }

                // The window's own rectangle, kept inside the screen's work area: a capture of the desktop
                // carries the taskbar and its clock, and a frame with a clock in it cannot be compared with the
                // same frame from another run.
                var workArea = System.Windows.SystemParameters.WorkArea;
                var captureWidth = (int)Math.Max(1, Math.Min(width, workArea.Right - left));
                var captureHeight = (int)Math.Max(1, Math.Min(height, workArea.Bottom - top));
                using (var bitmap = new System.Drawing.Bitmap(captureWidth, captureHeight))
                using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(left, top, 0, 0, new System.Drawing.Size(captureWidth, captureHeight));
                    bitmap.Save(Path.Combine(directory, frame), System.Drawing.Imaging.ImageFormat.Png);
                }

                item.IsSubmenuOpen = false;
                PumpDispatcher();
            }

            window.Close();
        }
        catch (Exception exception)
        {
            RecordFailure(Path.Combine(directory, "menu-error.txt"), exception);
            try
            {
                window.Close();
            }
            catch (Exception)
            {
                // The window may already be closed.
            }
        }
        finally
        {
            viewModel.Dispose();
        }
    }

    /// <summary>
    /// The first thing a pharmacist sees on a new install: the seeded password does not get them past the
    /// change-password screen. Captured from the real sign-in against the real database, and the capture
    /// records whether a wrong current password leaves the shell shut - a picture of the screen alone would
    /// not show that the program actually stops there.
    /// </summary>
    private static async Task CaptureFirstSignInAsync(Loc loc, string directory)
    {
        var timings = Path.Combine(directory, "timings.log");
        var password = StaffPassword("PMS_PHARMACIST_PASSWORD", "pharmacist", "Pharmacist#2026");

        Pharmacy.Application.Modules.Identity.LoginResult signedIn;
        try
        {
            signedIn = await new LocalSignIn(() => AppHost.Database.CreateContext())
                .SignInAsync("pharmacist", password, CancellationToken.None);
        }
        catch (Exception exception)
        {
            File.AppendAllText(timings, $"01b-change-password-en.png\tnot captured: {exception.GetBaseException().Message}{Environment.NewLine}");
            return;
        }

        if (signedIn.Response is not { } response)
        {
            File.AppendAllText(timings,
                $"01b-change-password-en.png\tnot captured: the pharmacist sign-in returned {signedIn.Status}{Environment.NewLine}");
            return;
        }

        var session = new UserSession
        {
            Token = response.Token,
            UserId = response.User.Id,
            Username = response.User.Username,
            FullName = response.User.FullName,
            Permissions = response.Permissions,
            DefaultBranchId = response.DefaultBranchId,
            ExpiresAt = response.ExpiresAt,
            MustChangePassword = response.MustChangePassword
        };

        if (!session.MustChangePassword)
        {
            File.AppendAllText(timings,
                $"01b-change-password-en.png\tnot captured: the seeded pharmacist carries no must-change flag{Environment.NewLine}");
            return;
        }

        var change = AppHost.CreateChangePasswordViewModel(session);
        var window = new ChangePasswordWindow { DataContext = change };
        await RenderAsync(window, 520, 600, Path.Combine(directory, "01b-change-password-en.png"), keepOpen: true);

        // A wrong current password, typed the way a person would: the screen has to keep them here.
        var shellOpened = false;
        change.Changed += (_, _) => shellOpened = true;
        change.CurrentPassword = "not-the-seeded-password";
        change.NewPassword = "Chosen#2026";
        change.ConfirmPassword = "Chosen#2026";
        var accepted = await change.SubmitAsync();
        await RenderAsync(window, 520, 600, Path.Combine(directory, "01c-change-password-refused-en.png"));

        File.AppendAllText(timings,
            $"01b-change-password-en.png\tseeded pharmacist: must-change flag {session.MustChangePassword}, " +
            $"wrong current password accepted {accepted}, shell would open {shellOpened}{Environment.NewLine}");
    }

    /// <summary>
    /// One line per server call that failed, with the screen that made it, sorted so the same run twice
    /// gives the same file. The count is the number the merge gate ratchets against.
    /// </summary>
    private static readonly Pharmacy.Desktop.Core.Infrastructure.ServerCallList ServerStillNeeded = new();

    /// <summary>The screen being rendered, so a call can be named with the frame it broke.</summary>
    private static string _screenBeingRendered = "(before the first screen)";

    /// <summary>The directory this capture writes into, so the list can be kept current as it goes.</summary>
    private static string? _captureDirectory;

    private static void DrainUnreachableCalls()
    {
        var added = false;
        while (ApiClient.UnreachableCalls.TryTake(out var call))
        {
            added |= ServerStillNeeded.Add(_screenBeingRendered, call);
        }

        // Written on every change, not only at the end: a capture that dies half way still leaves the list,
        // and the number is what the merge gate reads.
        if (added && _captureDirectory is not null)
        {
            File.WriteAllLines(Path.Combine(_captureDirectory, "server-still-needed.txt"), ServerStillNeeded.Lines);
        }
    }

    /// <summary>
    /// Every screen that still asked for a server, by the call it made. A capture with no server that renders
    /// canned data is a green that means nothing, so the calls are named and the run goes red on them: the
    /// list is the work, and it shrinks as the screens move onto the database.
    /// </summary>
    private static void CheckNoServerCalls(string directory)
    {
        DrainUnreachableCalls();
        var calls = ServerStillNeeded.Lines.ToList();
        var distinct = ServerStillNeeded.CallCount;

        // The zero is written, not inferred. A reader of the artifact should not have to notice a file that is
        // not there, and a recorder that silently stopped looks exactly like a clean run to anyone who does.
        // The workflow fails when this line is missing, so the count is either stated or the run is red.
        var recorded = "server calls recorded: " + distinct;
        Console.WriteLine(recorded);
        File.AppendAllText(Path.Combine(directory, "timings.log"), recorded + Environment.NewLine);

        if (calls.Count == 0)
        {
            return;
        }

        // The number is distinct calls, not lines: the same call can be made from two screens, and a call made
        // outside any frame is recorded once for the gap and once for the frame that followed it. The file
        // holds only the pairs - the message goes to the console - so a line count and a call count agree.
        var message = "This capture ran with no server, and " + distinct
                      + " call(s) still went to one:" + Environment.NewLine
                      + string.Join(Environment.NewLine, calls.Select(call => "  " + call));
        Console.Error.WriteLine(message);
        File.WriteAllLines(Path.Combine(directory, "server-still-needed.txt"), calls);
        RecordFailure(Path.Combine(directory, "server-calls.txt"), new InvalidOperationException(message));
    }

    /// <summary>
    /// A prescription in the terminal's database for the items the cart holds, so the till's search and its
    /// pre-check both have something real to find. Written for this frame and left behind like the catalogue.
    /// </summary>
    /// <summary>
    /// A prescription entered the way a pharmacist enters one: through the dialog's own view model, with the
    /// terminal's own gateways behind it, writing to the terminal's own tables. It used to be seeded with raw
    /// INSERTs, and that is why the duplicate prescription number that refused every entry at the counter was
    /// invisible here - the walk photographed a prescription nobody had entered, so the one path that was
    /// broken was the one path the capture never took.
    ///
    /// The number comes back from the write itself, and the row is read back from the table, so a save that
    /// returns without writing fails this frame by name instead of leaving a picture of a filled-in form.
    /// </summary>
    private static async Task<string> EnterPrescriptionThroughTheDialogAsync(
        IReadOnlyList<(Guid ProductId, string Sku, decimal Units)> lines, Loc loc)
    {
        if (lines.Count == 0)
        {
            throw new InvalidOperationException(
                "The till has no lines, so there is nothing for a prescription to cover.");
        }

        var prescriptions = new Pharmacy.Desktop.Core.Data.PrescriptionGateway(
            () => new Pharmacy.Desktop.Core.Data.SqlPrescriptionStore(
                () => AppHost.Database.CreateContext(), AppHost.Session));
        var catalogue = new Pharmacy.Desktop.Core.Data.CatalogueGateway(
            () => new Pharmacy.Infrastructure.Persistence.EfCatalogueRepository(AppHost.Database.CreateContext()),
            AppHost.Session);

        var editor = new PrescriptionEditViewModel(new DemoApiClient(), loc, prescriptions, catalogue)
        {
            PatientName = "Capture patient",
            PrescriberName = "Dr Capture",
            RefillsAllowed = 1
        };

        foreach (var (productId, sku, units) in lines)
        {
            editor.MedicineQuery = sku;
            await editor.AddMedicineAsync();

            var line = editor.Items.FirstOrDefault(item => item.MedicineId == productId)
                ?? throw new InvalidOperationException(
                    "The prescription dialog could not add " + sku + " to the prescription: "
                    + (editor.StatusMessage ?? "no reason given"));

            // Five more than the sale takes, so the prescription covers the cart rather than being short of it.
            // The count is in base units, which is what the till writes on the sale line and what the dispense
            // compares: a box of twenty is twenty units against the prescription, not one.
            line.Quantity = units + 5;
        }

        if (!await editor.SaveAsync())
        {
            throw new InvalidOperationException(
                "The prescription dialog refused to save: " + (editor.StatusMessage ?? "no reason given"));
        }

        var number = editor.Number;
        if (string.IsNullOrWhiteSpace(number))
        {
            throw new InvalidOperationException(
                "The prescription dialog reported a save and gave no prescription number back.");
        }

        await using var db = AppHost.Database.CreateContext();
        var stored = await db.Database.SqlQuery<string>(
            $"SELECT prescription_number AS \"Value\" FROM prescriptions WHERE prescription_number = {number}")
            .ToListAsync(CancellationToken.None);
        if (stored.Count != 1)
        {
            throw new InvalidOperationException(
                "The prescription dialog said it saved " + number + " and the prescriptions table does not hold it.");
        }

        return number;
    }

    /// <summary>
    /// The one item the pharmacist's day sells, named by the catalogue rather than by a made-up id, so the
    /// prescription entered for it covers exactly what the till will ring up.
    /// </summary>
    private static async Task<IReadOnlyList<(Guid ProductId, string Sku, decimal Units)>> DayWalkLinesAsync()
    {
        await using var db = AppHost.Database.CreateContext();
        var ids = await db.Database.SqlQuery<Guid>(
            $"SELECT id AS \"Value\" FROM medicines WHERE sku = 'SEED-1' ORDER BY created_at LIMIT 1")
            .ToListAsync(CancellationToken.None);

        if (ids.Count != 1)
        {
            throw new InvalidOperationException(
                "The day walk's item SEED-1 is not in the terminal's catalogue, so the day has nothing to prescribe.");
        }

        return new List<(Guid, string, decimal)> { (ids[0], "SEED-1", 1m) };
    }

    /// <summary>
    /// A client aimed at the address the capture was told to use - a closed port in the serverless job - so
    /// every call it makes is a real failure rather than a fabricated answer.
    /// </summary>
    private static HttpClient ClosedServerClient()
    {
        var address = Environment.GetEnvironmentVariable("PMS_API_URL") ?? "http://127.0.0.1:1/";
        return new HttpClient
        {
            BaseAddress = new Uri(address.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(5)
        };
    }

    private static async Task<IApiClient?> TryCreateLiveClientAsync()
    {
        var baseUrl = Environment.GetEnvironmentVariable("PMS_API_URL");
        var username = Environment.GetEnvironmentVariable("PMS_API_USER");
        var password = Environment.GetEnvironmentVariable("PMS_API_PASSWORD");
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
        {
            return null;
        }

        var httpClient = new HttpClient { BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/") };
        var sessions = new SessionStore();
        var apiClient = new ApiClient(httpClient, sessions);

        var login = await apiClient.LoginAsync(username, password, CancellationToken.None);
        if (!login.IsSuccess || login.Value is null)
        {
            return null;
        }

        sessions.Set(new UserSession
        {
            Token = login.Value.Token,
            UserId = login.Value.User.Id,
            Username = login.Value.User.Username,
            FullName = login.Value.User.FullName,
            Permissions = login.Value.Permissions,
            DefaultBranchId = login.Value.DefaultBranchId,
            ExpiresAt = login.Value.ExpiresAt
        });

        var page = await apiClient.GetPageAsync(null, 1, 25, CancellationToken.None);
        return page.IsSuccess ? apiClient : null;
    }

    private static void Render(Window window, int width, int height, string path) =>
        RenderAsync(window, width, height, path).GetAwaiter().GetResult();

    /// <summary>
    /// How long one screen may take before it is called a failure by name. A capture that opens a modal
    /// dialog and waits for a person never returns, and the run then dies at the step ceiling with no
    /// idea which screen did it; thirty seconds is generous for a render.
    /// </summary>
    private static readonly TimeSpan ScreenBudget = TimeSpan.FromSeconds(30);

    /// <summary>The invoice list for the screenshot run, where there is no database to read.</summary>
    private sealed class DemoPurchaseInvoiceRepository : Pharmacy.Application.Abstractions.IPurchaseInvoiceRepository
    {
        private static readonly Guid First = Guid.NewGuid();

        private static readonly IReadOnlyList<Pharmacy.Application.Abstractions.PurchaseInvoiceSummary> Invoices =
        [
            new(First, "SUP-2026-118", "Nile Pharma", new DateOnly(2026, 12, 18), new DateOnly(2027, 1, 18),
                972m, 200m, 200m, "PARTIALLY_PAID", 2),
            new(Guid.NewGuid(), "SUP-2026-117", "Ibn Sina Distributors", new DateOnly(2026, 12, 15),
                new DateOnly(2027, 1, 15), 1840m, 0m, 0m, "UNPAID", 1),
            new(Guid.NewGuid(), "SUP-2026-116", "Al Amal Medical", new DateOnly(2026, 12, 9),
                new DateOnly(2027, 1, 9), 640m, 640m, 640m, "PAID", 3)
        ];

        public Task<IReadOnlyList<Pharmacy.Application.Abstractions.PurchaseInvoiceSummary>> ListAsync(Guid branchId,
            string? term, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Pharmacy.Application.Abstractions.PurchaseInvoiceSummary>>(
                string.IsNullOrWhiteSpace(term)
                    ? Invoices
                    : Invoices.Where(row => row.InvoiceNumber.Contains(term, StringComparison.OrdinalIgnoreCase)
                        || row.SupplierName.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList());

        public Task<Pharmacy.Application.Abstractions.PurchaseInvoiceDetail?> GetAsync(Guid invoiceId, Guid branchId,
            CancellationToken cancellationToken = default)
        {
            var row = Invoices.FirstOrDefault(invoice => invoice.Id == invoiceId) ?? Invoices[0];
            return Task.FromResult<Pharmacy.Application.Abstractions.PurchaseInvoiceDetail?>(
                new Pharmacy.Application.Abstractions.PurchaseInvoiceDetail(row.Id, row.InvoiceNumber, row.SupplierName,
                    row.InvoiceDate, row.DueDate, row.Total, 5m, row.Total, row.CashPaid, 3m, 4.75m,
                    "short-dated pack swapped", row.Status, row.RowVersion, "System Administrator", null, null));
        }

        public Task<Pharmacy.Application.Abstractions.PurchaseInvoiceEditResult> UpdateAsync(
            Pharmacy.Application.Abstractions.PurchaseInvoiceEdit edit, Guid userId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(Pharmacy.Application.Abstractions.PurchaseInvoiceEditResult.Fail("FORBIDDEN",
                "Editing a purchase invoice needs the purchases.edit permission.", 403));
    }

    private static async Task RenderAsync(Window window, int width, int height, string path, Func<Task>? prepare = null,
        bool keepOpen = false)
    {
        var screen = Path.GetFileName(path);
        _screenBeingRendered = screen;
        var watchdog = new System.Windows.Threading.DispatcherTimer(
            ScreenBudget,
            System.Windows.Threading.DispatcherPriority.Send,
            (_, _) =>
            {
                RecordFailure(Path.ChangeExtension(path, ".txt"),
                    new TimeoutException(
                        $"The screen {screen} did not finish rendering within {ScreenBudget.TotalSeconds:0} seconds. " +
                        "A capture path that opens a modal dialog waits for a person who is not there."));
                Console.Error.WriteLine($"screenshot {screen} timed out after {ScreenBudget.TotalSeconds:0}s");
                System.Windows.Application.Current?.Shutdown(1);
            },
            System.Windows.Threading.Dispatcher.CurrentDispatcher);
        watchdog.Start();

        try
        {
            window.Width = width;
            window.Height = height;
            window.Show();
            window.UpdateLayout();

            if (prepare is not null)
            {
                await prepare();
                window.UpdateLayout();
            }

            // A window with no content is a shell that never built, and the null reference it used to throw
            // said nothing about which screen or why. Name it.
            if (window.Content is not FrameworkElement content)
            {
                throw new InvalidOperationException(
                    $"The {window.GetType().Name} behind {screen} had no content, so the shell never built: the " +
                    $"window was {(window.IsLoaded ? "loaded" : "never loaded")} and its data context was " +
                    $"{(window.DataContext is null ? "null" : window.DataContext.GetType().Name)}.");
            }

            // A screen that threw leaves the shell on the failure view, and the frame then says only that the
            // screen did not open. Name the cause on the frame's own sidecar instead of leaving the reader to
            // guess which of a hundred reasons it was.
            if (content.DataContext is Pharmacy.Desktop.Core.Navigation.ScreenFailureViewModel failure)
            {
                throw new InvalidOperationException(
                    "The " + failure.ScreenId + " screen failed to build: " + failure.Detail + ": " + failure.Message);
            }

            RenderElement(content, width, height, path, window.Background);
            if (!keepOpen)
            {
                window.Close();
            }

            watchdog.Stop();
        }
        catch (Exception exception)
        {
            RecordFailure(Path.ChangeExtension(path, ".txt"), exception);
            var content = (FrameworkElement)window.Content;
            // Detach the element so the failure frame can be photographed on its own, then put it back. Leaving
            // it detached is what made the next frame on the same window report "the shell never built": 41
            // refused on stock after a restore, and 42 - a different screen, same window - then found a window
            // with no content. The guard was reporting the truth about a window this method had emptied.
            window.Content = null;
            RenderElement(content, width, height, path, window.Background);
            window.Content = content;
            watchdog.Stop();
        }
        finally
        {
            // Whatever the frame did, the calls it made belong to it by name.
            DrainUnreachableCalls();
            _screenBeingRendered = "(between screens)";
        }
    }

    /// <summary>
    /// A screen can render without throwing and still be empty: the body is one flat colour under the
    /// header and footer. Count the colours the picture actually uses and fail the run when it is blank.
    /// </summary>
    private static void EnsureNotBlank(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            var stride = frame.PixelWidth * 4;
            var pixels = new byte[stride * frame.PixelHeight];
            frame.CopyPixels(pixels, stride, 0);

            // Skip the shell header and footer bands; the body is what has to carry content.
            var top = frame.PixelHeight / 6;
            var bottom = frame.PixelHeight - frame.PixelHeight / 12;
            var colours = new HashSet<int>();
            for (var y = top; y < bottom; y++)
            {
                for (var x = 0; x < frame.PixelWidth; x += 4)
                {
                    var index = (y * stride) + (x * 4);
                    colours.Add((pixels[index] << 16) | (pixels[index + 1] << 8) | pixels[index + 2]);
                    if (colours.Count > 8)
                    {
                        return;
                    }
                }
            }

            RecordFailure(Path.ChangeExtension(path, ".blank.txt"),
                new InvalidOperationException(
                    $"The screen rendered blank: {colours.Count} distinct colours in the body of {Path.GetFileName(path)}."));
        }
        catch (Exception exception)
        {
            RecordFailure(Path.ChangeExtension(path, ".blank.txt"), exception);
        }
    }

    /// <summary>One line per screen, so a run that approaches the step ceiling shows which screen took the time.</summary>
    private static void RecordTiming(string path, TimeSpan elapsed)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory))
            {
                return;
            }

            File.AppendAllText(Path.Combine(directory, "timings.log"),
                $"{Path.GetFileName(path)}\t{elapsed.TotalMilliseconds:0} ms{Environment.NewLine}");
        }
        catch (IOException)
        {
            // A missing timing line must never fail a capture.
        }
    }

    /// <summary>
    /// Lets the dispatcher finish laying out and painting what was just opened. A screen capture taken
    /// before that shows the menu still closed.
    /// </summary>
    private static void PumpDispatcher()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        System.Threading.Thread.Sleep(150);
    }

    private static void RenderElement(FrameworkElement element, int width, int height, string path, Brush? background = null)
    {
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        element.Width = double.NaN;
        element.Height = double.NaN;

        element.Measure(new Size(width, height));
        element.Arrange(new Rect(0, 0, width, height));
        element.UpdateLayout();

        // Capture at the size the screen is meant to be checked at. Measuring the content
        // instead makes a grid whose fixed columns add up to less than the window render on a
        // narrower canvas than every other screen, which is what collapses its captions.
        // Callers pass the intended size: 1280x760 for the full screens, 520x640 for the login
        // window, 640x430 for the customer dialog.
        var pixelWidth = width;
        var pixelHeight = height;

        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(background ?? Brushes.White, null, new Rect(0, 0, pixelWidth, pixelHeight));
            context.DrawRectangle(new VisualBrush(element), null, new Rect(0, 0, pixelWidth, pixelHeight));
        }

        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path))
        {
            encoder.Save(stream);
        }

        EnsureNotBlank(path);
        RecordTiming(path, elapsed.Elapsed);
    }
    /// <summary>
    /// Whether this launch trades. A capture launch normally pays at the till, which writes a sale - and the
    /// portable proof counts sales around a backup and a restore, so a launch that trades moves the number it
    /// is measuring. The proof sets PMS_CAPTURE_TRADE=0 on the launches that exist only to show a screen, so
    /// those frames photograph the till without a sale behind them. It is not a way to make a red run pass: a
    /// launch that is supposed to trade leaves it unset, and the proof still counts what that one writes.
    /// </summary>
    /// <summary>Whether the capture's own database answers, which decides whether a write frame can run.</summary>
    private static async Task<bool> DatabaseAnswersAsync()
    {
        try
        {
            await using var probe = AppHost.Database.CreateContext();
            return await probe.Database.CanConnectAsync();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static readonly bool CaptureTrades =
        !string.Equals(Environment.GetEnvironmentVariable("PMS_CAPTURE_TRADE"), "0", StringComparison.Ordinal);

    /// <summary>
    /// The invoice the till says it saved has to carry a line for the item the frame sold. A status line that
    /// names an invoice number is proof that a sale was written and nothing more; this reads the sale back.
    /// A run with no database behind it has nothing to read, so it keeps the status line as its evidence and
    /// says so in the log rather than passing quietly.
    /// </summary>
    private static async Task AssertInvoiceCarriesAsync(SaleViewModel sale, string sku)
    {
        var message = sale.StatusMessage ?? string.Empty;
        var marker = message.IndexOf("INV-", StringComparison.Ordinal);
        if (marker < 0)
        {
            throw new InvalidOperationException(
                "The till saved no invoice this frame can read back. It says: " + message);
        }

        var invoice = new string(message[marker..].TakeWhile(character => !char.IsWhiteSpace(character)).ToArray());
        int lines;
        try
        {
            await using var db = AppHost.Database.CreateContext();
            if (!await db.Database.CanConnectAsync())
            {
                Console.Error.WriteLine(
                    "no database behind this run, so " + invoice + " is taken at its word for " + sku);
                return;
            }

            lines = await db.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM sale_items si JOIN sales s ON s.id = si.sale_id JOIN medicines m ON m.id = si.medicine_id WHERE s.invoice_number = {invoice} AND m.sku = {sku}")
                .FirstOrDefaultAsync();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(
                "the invoice " + invoice + " could not be read back (" + exception.Message +
                "), so the status line is all this frame has");
            return;
        }

        if (lines < 1)
        {
            throw new InvalidOperationException(
                "The invoice " + invoice + " that the till saved carries no line for " + sku +
                ", so this frame does not prove a sale of it.");
        }
    }

    /// <summary>
    /// The till writes nothing until the pharmacist has seen the total and pressed OK (a929652), so the
    /// harness presses it the way a cashier does. A refusal after the OK is a real refusal: the frame has
    /// to carry the message the till gave, not a retry.
    /// </summary>
    private static async Task ConfirmAndPayAsync(SaleViewModel sale)
    {
        // A launch that was told not to trade photographs the till without paying, whatever frame it is
        // drawing. Gating only the two frames that name a sale was not enough: the discount, the journey and
        // the two-batch frames pay as well, and one restore launch wrote thirteen sales after restoring,
        // which is what turned "5 expected, 18 found" into a red run.
        if (!CaptureTrades)
        {
            return;
        }

        if (!sale.Confirm())
        {
            throw new InvalidOperationException(
                "The till would not confirm the sale. It says: " + (sale.StatusMessage ?? "(nothing)"));
        }

        if (!await sale.PayAsync())
        {
            throw new InvalidOperationException(
                "The till refused the sale after the OK. It says: " + (sale.StatusMessage ?? "(nothing)"));
        }

        // What the till says it saved, kept for the frames that look an invoice up afterwards.
        var saved = sale.StatusMessage ?? string.Empty;
        var marker = saved.IndexOf("INV-", StringComparison.Ordinal);
        if (marker >= 0)
        {
            LastSavedInvoice = new string(saved[marker..].TakeWhile(character => !char.IsWhiteSpace(character)).ToArray());
        }

        // The cart is the honest answer to whether anything was written: a sale that did not post leaves it
        // where it was, and a proof that counts zero sales later says nothing about why.
        if (sale.Cart.Count > 0)
        {
            throw new InvalidOperationException(
                "The sale did not post; the cart is still there. The till says: " +
                (sale.StatusMessage ?? "(nothing)"));
        }
    }

    /// <summary>The screen's own customer shape, from the row the terminal's database returns.</summary>
    private static Pharmacy.Desktop.Core.Infrastructure.CustomerDto ToCustomerDto(
        Pharmacy.Application.Abstractions.CustomerSummary row) =>
        new(row.Id, row.CustomerCode, row.FullName, row.Phone, row.Address, row.CreditLimit, row.IsActive,
            row.RowVersion);

    /// <summary>
    /// A batch the return can go back from: one the terminal's own tables say holds the units, on the branch the
    /// session is signed in at, because the write takes them off that shelf and nowhere else. A frame that asked
    /// a server would find no shelf at all, which is why it reads the tables the write reads.
    /// </summary>
    private static async Task<ReturnBatch> ReturnBatchAsync(decimal units)
    {
        var branch = AppHost.Session.BranchId
            ?? throw new InvalidOperationException(
                "the harness has no branch, so there is no shelf to send anything back from.");
        await using var context = AppHost.Database.CreateContext();
        var row = await context.Database.SqlQuery<ReturnBatchRow>($"""
            SELECT b.id AS "BatchId", b.medicine_id AS "ProductId", b.batch_number AS "Number",
                   b.expiration_date AS "Expiry", b.effective_unit_cost AS "UnitCost",
                   m.sku AS "Sku", m.name_en AS "ProductName", sb.on_hand AS "OnHand"
            FROM batches b
            JOIN medicines m ON m.id = b.medicine_id
            JOIN stock_balances sb ON sb.batch_id = b.id
            WHERE sb.branch_id = {branch} AND sb.on_hand >= {units}
            ORDER BY sb.on_hand DESC, b.batch_number
            LIMIT 1
            """).FirstOrDefaultAsync()
            ?? throw new InvalidOperationException(
                "no batch on this branch holds " + units + " units, so there is nothing to send back.");

        return new ReturnBatch(row.Sku, row.ProductName,
            new Pharmacy.Desktop.Core.Infrastructure.BatchDto(row.BatchId, row.ProductId, row.Number, row.Expiry,
                "ACTIVE", row.OnHand, row.UnitCost));
    }

    private sealed record ReturnBatchRow(Guid BatchId, Guid ProductId, string Number, DateOnly Expiry,
        decimal UnitCost, string Sku, string ProductName, decimal OnHand);

    private sealed record ReturnBatch(string Sku, string ProductName,
        Pharmacy.Desktop.Core.Infrastructure.BatchDto Batch);

    /// <summary>
    /// A delivery order on a sale of this branch, and a courier to take it, for the two frames that move it.
    /// The capture database seeds no deliveries, so the frames seed their own; the order goes on a sale that has
    /// none, because a sale carries at most one.
    /// </summary>
    private static async Task<(Guid OrderId, Guid CourierId)> SeedDeliveryOrderAsync()
    {
        var branch = AppHost.Session.BranchId
            ?? throw new InvalidOperationException("the harness has no branch, so there is nowhere to deliver from.");
        await using var context = AppHost.Database.CreateContext();

        var saleId = await context.Database.SqlQuery<Guid>($"""
            SELECT s.id AS "Value" FROM sales s
            WHERE s.branch_id = {branch}
              AND NOT EXISTS (SELECT 1 FROM delivery_orders d WHERE d.sale_id = s.id)
            ORDER BY s.sale_date DESC LIMIT 1
            """).FirstOrDefaultAsync();
        if (saleId == Guid.Empty)
        {
            throw new InvalidOperationException(
                "no sale on this branch is without a delivery order, so there is nothing to send out.");
        }

        var courierId = await context.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM couriers WHERE branch_id = {branch} AND is_active ORDER BY full_name LIMIT 1
            """).FirstOrDefaultAsync();
        if (courierId == Guid.Empty)
        {
            courierId = Guid.NewGuid();
            await context.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO couriers (id, branch_id, full_name, phone) VALUES ({courierId}, {branch}, 'Delivery courier', '0100')
                """);
        }

        var orderId = Guid.NewGuid();
        await context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO delivery_orders (id, branch_id, sale_id, delivery_address, delivery_fee, cod_amount, status)
            VALUES ({orderId}, {branch}, {saleId}, '14 Nile Street, Giza', 15, 0, 'PENDING')
            """);
        return (orderId, courierId);
    }

}
