using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Pharmacy.Desktop.Core.Data;

/// <summary>
/// The database engine the portable build carries inside it. PostgreSQL's binaries sit beside the program in
/// <c>pgsql\</c> (and inside the single file, in the packaged build); the cluster is initialised once into the
/// user's own folder, started as a child process of this program on a free port, and stopped again when the
/// program closes. No Windows service, no administrator rights, no internet, nothing installed on the machine.
/// </summary>
/// <remarks>
/// Every step here is written to be run again. A second launch finds the engine answering and reuses it; a
/// launch after a crash removes the postmaster.pid only once PostgreSQL itself says nothing is running against
/// that folder; a launch in the middle of a first run carries on, because each provisioning step asks the
/// database what it already has rather than assuming it is empty.
/// </remarks>
public sealed class EmbeddedEngine
{
    private const string DatabaseName = "pms";
    private const string AppRole = "pms_app";
    private const string AdministratorRoleName = "Administrator";
    private const int FirstPort = 55432;

    /// <summary>A second block to try when the first is taken, before asking Windows for any free port.</summary>
    private const int SecondPort = 55532;

    /// <summary>No tool this program starts may hold the setup open forever.</summary>
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromMinutes(5);

    /// <summary>How long to wait for a tool's output after the tool itself has gone.</summary>
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(5);
    private const int PortAttempts = 40;

    /// <summary>How many times the whole search is tried before giving up, and the pause between tries.</summary>
    private const int PortSearchAttempts = 4;

    private static readonly TimeSpan PortRetryDelay = TimeSpan.FromMilliseconds(250);

    private readonly List<string> _transcript = new();

    public EmbeddedEngine(string appRoot)
    {
        AppRoot = appRoot;
        PgRoot = Path.Combine(appRoot, "pgsql");
        Home = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "PharmacyManagementSystem");
        DataDir = Path.Combine(Home, "data");
        LogDir = Path.Combine(Home, "logs");
        ScriptRoot = Path.Combine(Home, "database");
        SettingsPath = Path.Combine(Home, "engine.json");
        SuperuserPasswordPath = Path.Combine(Home, "pg-superuser.txt");
    }

    public string AppRoot { get; }

    /// <summary>Where the engine's own binaries live: beside the program, not on the machine.</summary>
    public string PgRoot { get; }

    /// <summary>The user's folder: cluster, log, and the passwords this terminal made for itself.</summary>
    public string Home { get; }

    public string DataDir { get; }

    public string LogDir { get; }

    /// <summary>The schema, migrations, grants and seed files, unpacked from the program itself.</summary>
    public string ScriptRoot { get; }

    public string SettingsPath { get; }

    public string SuperuserPasswordPath { get; }

    /// <summary>Whether this build carries an engine at all. An installed copy does not: it uses its own.</summary>
    public bool IsPortable => File.Exists(Path.Combine(PgRoot, "bin", "postgres.exe"));

    public IReadOnlyList<string> Transcript => _transcript;

    public EngineSettings Settings { get; private set; } = new();

    /// <summary>
    /// Makes the engine answer and returns the connection string the screens use. Safe on every start: it
    /// starts nothing that is already running and creates nothing that already exists.
    /// </summary>
    public async Task<string> StartAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (!IsPortable)
        {
            throw new InvalidOperationException($"This copy of the program has no database engine beside it: {PgRoot} is missing.");
        }

        Directory.CreateDirectory(Home);
        Directory.CreateDirectory(LogDir);
        Settings = LoadSettings();

        await UnpackScriptsAsync(cancellationToken);
        await InitialiseClusterAsync(progress, cancellationToken);
        await StartEngineAsync(progress, cancellationToken);

        return ConnectionString();
    }

    /// <summary>Creates the database, the tables, the migrations, the grants and the reference data, once.</summary>
    public async Task ProvisionAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        Settings = LoadSettings();

        if (string.IsNullOrWhiteSpace(Settings.SuperuserPassword))
        {
            throw new InvalidOperationException("The engine has no superuser password recorded, so it was not initialised by this program.");
        }

        if (!await DatabaseExistsAsync(cancellationToken))
        {
            progress?.Report("creating the database");
            await RunPsqlAsync(new[] { "-d", "postgres", "-c", $"CREATE DATABASE {DatabaseName} ENCODING 'UTF8'" }, cancellationToken);
        }

        var tables = await ScalarAsync("select count(*) from information_schema.tables where table_schema = 'public' and table_type = 'BASE TABLE'", cancellationToken);
        if (int.TryParse(tables, out var count) && count > 0)
        {
            progress?.Report($"the tables are already there ({count})");
        }
        else
        {
            progress?.Report("creating the tables");
            await RunPsqlFileAsync(Path.Combine(ScriptRoot, "02_Database_Schema_PostgreSQL.sql"), cancellationToken);
        }

        // Every migration, in filename order, on every run: each one is written to be safe twice, and a database
        // that skipped one is not the database this program was built for.
        var migrations = Path.Combine(ScriptRoot, "migrations");
        if (Directory.Exists(migrations))
        {
            foreach (var file in Directory.GetFiles(migrations, "*.sql").OrderBy(Path.GetFileName, StringComparer.Ordinal))
            {
                progress?.Report($"applying {Path.GetFileName(file)}");
                await RunPsqlFileAsync(file, cancellationToken);
            }
        }

        // The grants come after the tables: the script revokes write rights on tables by name, and it sets the
        // password the program connects with, which is why it runs every time rather than once.
        progress?.Report("applying the program's grants");
        // The grants script writes PASSWORD :pms_app_password, and psql substitutes a variable as raw text, so the
        // value carries its own quotes - the same way the installer passes it.
        await RunPsqlFileAsync(Path.Combine(ScriptRoot, "security", "apply_pms_app_grants.sql"), cancellationToken,
            ("pms_app_password", "'" + Settings.AppPassword + "'"));

        Settings.Provisioned = true;
        SaveSettings();
    }

    /// <summary>
    /// Records that the first administrator exists, so the next launch goes straight to sign-in instead of
    /// asking for a password that is already set.
    /// </summary>
    public void MarkAdministratorCreated()
    {
        Settings.AdministratorCreated = true;
        Settings.Provisioned = true;
        SaveSettings();
    }

    /// <summary>Stops the engine this program started. A program that closes must not leave one behind.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        if (!IsPortable || !Directory.Exists(DataDir))
        {
            return;
        }

        try
        {
            await RunToolAsync("pg_ctl.exe", new[] { "-D", DataDir, "stop", "-m", "fast" }, null, cancellationToken,
                throwOnError: false);
        }
        catch (Exception)
        {
            // A program that is closing has nothing useful to say about a stop it could not make.
        }
    }

    /// <summary>True when the engine answers on the recorded port, so a second launch can reuse it.</summary>
    public async Task<bool> IsAnsweringAsync(CancellationToken cancellationToken = default)
    {
        if (!IsPortable || Settings.Port == 0)
        {
            return false;
        }

        var result = await RunToolAsync("pg_isready.exe",
            new[] { "-h", "127.0.0.1", "-p", Settings.Port.ToString(), "-t", "3" }, null, cancellationToken,
            throwOnError: false);
        return result.ExitCode == 0;
    }

    /// <summary>The schema, migrations, grants and seed files travel inside the program, not in a folder beside it.</summary>
    private async Task UnpackScriptsAsync(CancellationToken cancellationToken)
    {
        // The assembly the scripts are embedded in, which is this one - not whichever assembly happens to be
        // executing, which is how a published build ended up saying it carried no database scripts.
        var assembly = typeof(EmbeddedEngine).Assembly;
        var names = assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("database/", StringComparison.Ordinal) && name.EndsWith(".sql", StringComparison.Ordinal))
            .ToList();

        if (names.Count == 0)
        {
            throw new InvalidOperationException("This build carries no database scripts inside it, so it cannot create its own database.");
        }

        foreach (var name in names)
        {
            var target = Path.Combine(Home, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            await using var resource = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"The database script {name} could not be read from the program.");
            await using var file = File.Create(target);
            await resource.CopyToAsync(file, cancellationToken);
        }

        _transcript.Add($"{names.Count} database script(s) unpacked into {ScriptRoot}");
    }

    private async Task InitialiseClusterAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (File.Exists(Path.Combine(DataDir, "PG_VERSION")))
        {
            return;
        }

        progress?.Report("preparing the database for the first time");
        Directory.CreateDirectory(DataDir);

        Settings.SuperuserPassword = RandomPassword(28);
        Settings.AppPassword = RandomPassword(24);

        var passwordFile = Path.Combine(Home, "initdb-password.txt");
        await File.WriteAllTextAsync(passwordFile, Settings.SuperuserPassword, new UTF8Encoding(false), cancellationToken);

        try
        {
            var initdb = await RunToolAsync("initdb.exe",
                new[]
                {
                    "-D", DataDir, "-U", "postgres", "-A", "scram-sha-256",
                    $"--pwfile={passwordFile}", "-E", "UTF8", "--locale=C"
                },
                null, cancellationToken, throwOnError: false);

            if (initdb.ExitCode != 0)
            {
                throw new InvalidOperationException(
                    "The database could not be prepared. If this program was started with 'Run as administrator', " +
                    "close it and start it normally: PostgreSQL refuses to run elevated." +
                    Environment.NewLine + initdb.Output);
            }
        }
        finally
        {
            if (File.Exists(passwordFile))
            {
                File.Delete(passwordFile);
            }
        }

        Settings.Port = 0;
        Settings.Provisioned = false;
        Settings.AdministratorCreated = false;
        SaveSettings();
        await File.WriteAllTextAsync(SuperuserPasswordPath, Settings.SuperuserPassword, new UTF8Encoding(false), cancellationToken);
    }

    private async Task StartEngineAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (Settings.Port != 0 && await IsAnsweringAsync(cancellationToken))
        {
            progress?.Report($"the database is already running on port {Settings.Port}");
            return;
        }

        await ClearStalePostmasterAsync(cancellationToken);

        if (Settings.Port == 0 || !IsPortFree(Settings.Port))
        {
            Settings.Port = FindFreePort();
            SaveSettings();
        }

        progress?.Report($"starting the database on port {Settings.Port}");

        var log = Path.Combine(LogDir, "postgres.log");
        var start = await RunToolAsync("pg_ctl.exe",
            new[]
            {
                "-D", DataDir, "-l", log,
                "-o", $"-p {Settings.Port} -c listen_addresses=localhost,127.0.0.1",
                "start"
            },
            null, cancellationToken, throwOnError: false);

        if (start.ExitCode != 0)
        {
            throw new InvalidOperationException("The database did not start." + Environment.NewLine + start.Output
                + Environment.NewLine + ReadTail(log));
        }

        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (await IsAnsweringAsync(cancellationToken))
            {
                return;
            }

            await Task.Delay(500, cancellationToken);
        }

        throw new InvalidOperationException("The database started but did not answer." + Environment.NewLine + ReadTail(log));
    }

    /// <summary>
    /// A crash leaves postmaster.pid behind and PostgreSQL then refuses to start against that folder. The file
    /// is removed only when pg_ctl says nothing is running there, so a live engine is never declared dead.
    /// </summary>
    private async Task ClearStalePostmasterAsync(CancellationToken cancellationToken)
    {
        var pidFile = Path.Combine(DataDir, "postmaster.pid");
        if (!File.Exists(pidFile))
        {
            return;
        }

        var status = await RunToolAsync("pg_ctl.exe", new[] { "-D", DataDir, "status" }, null, cancellationToken,
            throwOnError: false);
        if (status.ExitCode == 0)
        {
            return;
        }

        _transcript.Add("removed the postmaster.pid a crash left behind");
        File.Delete(pidFile);
    }

    /// <summary>
    /// Asked of the maintenance database, not of the one that may not exist yet: the question a first run asks
    /// cannot itself need the answer.
    /// </summary>
    private async Task<bool> DatabaseExistsAsync(CancellationToken cancellationToken)
    {
        var answer = await RunPsqlAsync(
            new[] { "-d", "postgres", "-tAc", $"select 1 from pg_database where datname = '{DatabaseName}'" },
            cancellationToken);
        return answer.Output.Trim() == "1";
    }

    private async Task<string> ScalarAsync(string sql, CancellationToken cancellationToken)
    {
        var result = await RunPsqlAsync(new[] { "-tAc", sql }, cancellationToken);
        return result.Output.Trim();
    }

    private Task<ProcessResult> RunPsqlFileAsync(string path, CancellationToken cancellationToken,
        params (string Name, string Value)[] variables)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"The database script is missing: {path}");
        }

        var arguments = new List<string> { "-v", "ON_ERROR_STOP=1" };
        foreach (var (name, value) in variables)
        {
            arguments.Add("-v");
            arguments.Add($"{name}={value}");
        }

        arguments.Add("-f");
        arguments.Add(path);
        return RunPsqlAsync(arguments, cancellationToken);
    }

    private async Task<ProcessResult> RunPsqlAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        // -w: a tool that decides it needs a password must fail and say so, not sit waiting for one that nobody
        // is there to type.
        var all = new List<string> { "-w", "-h", "127.0.0.1", "-p", Settings.Port.ToString(), "-U", "postgres" };
        all.AddRange(arguments);

        if (!all.Contains("-d"))
        {
            all.Add("-d");
            all.Add(DatabaseName);
        }

        return await RunToolAsync("psql.exe", all, Settings.SuperuserPassword, cancellationToken);
    }

    /// <summary>
    /// Runs one of the engine's own tools - pg_dump, pg_restore - from the copy's pgsql folder and returns what
    /// it said. Public so the backup screen uses the engine that is actually running instead of looking for a
    /// PostgreSQL on the machine.
    /// </summary>
    public Task<ProcessResult> RunToolAsync(string tool, IEnumerable<string> arguments,
        CancellationToken cancellationToken) =>
        // The engine's own superuser is the only account that may dump or restore its database, and the password
        // travels in the environment rather than on a command line anyone could read.
        RunToolAsync(tool, arguments, Settings.SuperuserPassword, cancellationToken, throwOnError: false);

    private async Task<ProcessResult> RunToolAsync(string tool, IEnumerable<string> arguments, string? postgresPassword,
        CancellationToken cancellationToken, bool throwOnError = true)
    {
        var executable = Path.Combine(PgRoot, "bin", tool);
        var startInfo = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (postgresPassword is not null)
        {
            startInfo.Environment["PGPASSWORD"] = postgresPassword;
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"The program could not start {executable}.");

        // Nothing this program runs has a question to ask, and stdin is closed so a tool that tries cannot wait
        // for an answer that will never come.
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // A tool that already closed its own stdin is not a problem.
        }

        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(ToolTimeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // It exited between the timeout and the kill.
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            var stopped = await CollectOutputAsync(output, error, cancellationToken);
            throw new InvalidOperationException(
                $"{tool} was still running after {ToolTimeout.TotalMinutes:0} minutes and was stopped."
                + Environment.NewLine + stopped + Environment.NewLine + ReadTail(Path.Combine(LogDir, "postgres.log")));
        }

        var text = await CollectOutputAsync(output, error, cancellationToken);
        var result = new ProcessResult(process.ExitCode, text);

        if (result.ExitCode != 0 && throwOnError)
        {
            throw new InvalidOperationException($"{tool} failed with exit code {result.ExitCode}.{Environment.NewLine}{text}");
        }

        return result;
    }

    /// <summary>
    /// What a tool printed, without waiting for the end of a pipe a child is still holding. pg_ctl starts the
    /// server and leaves it running with the handles it was given, so waiting for its output to end waits
    /// forever: that is the hang a first run showed, with the engine up and the setup window going nowhere.
    /// </summary>
    private static async Task<string> CollectOutputAsync(Task<string> output, Task<string> error,
        CancellationToken cancellationToken)
    {
        var both = Task.WhenAll(output, error);
        var finished = await Task.WhenAny(both, Task.Delay(OutputGrace, cancellationToken));
        if (finished != both)
        {
            return "the tool left a process running, so the end of its output was not waited for";
        }

        return ((await output) + (await error)).Trim();
    }

    private static bool IsPortFree(int port)
    {
        try
        {
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// A port the database can listen on. The preferred block is tried first, then a second block, then whatever
    /// Windows hands out - and the whole search is retried a few times, because a port held by a program that is
    /// closing frees up in a moment. A machine can be busy: another PostgreSQL, a VPN client, or a second copy of
    /// this program holding the block. Refusing to start because of that is a program a pharmacist cannot use,
    /// and an error they cannot act on.
    /// </summary>
    private static int FindFreePort()
    {
        for (var attempt = 0; attempt < PortSearchAttempts; attempt++)
        {
            foreach (var port in CandidatePorts())
            {
                if (IsPortFree(port))
                {
                    return port;
                }
            }

            if (attempt < PortSearchAttempts - 1)
            {
                Thread.Sleep(PortRetryDelay);
            }
        }

        var spare = AnyFreePortFromWindows();
        if (spare > 0)
        {
            return spare;
        }

        throw new InvalidOperationException(
            "The database could not find a free port to start on: " + FirstPort + " to " + (FirstPort + PortAttempts - 1)
            + " and " + SecondPort + " to " + (SecondPort + PortAttempts - 1) + " are all in use, and Windows would not "
            + "hand out a spare one. Close whatever is holding them - another PostgreSQL, a VPN client, or a second "
            + "copy of this program - or open " + SettingsPath + ", set \"Port\" to a free port, and start again.");
    }

    private static IEnumerable<int> CandidatePorts()
    {
        for (var port = FirstPort; port < FirstPort + PortAttempts; port++)
        {
            yield return port;
        }

        for (var port = SecondPort; port < SecondPort + PortAttempts; port++)
        {
            yield return port;
        }
    }

    /// <summary>Whatever free port Windows gives us, when every port this program prefers is taken.</summary>
    private static int AnyFreePortFromWindows()
    {
        try
        {
            using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return 0;
        }
    }

    private static string ReadTail(string path)
    {
        try
        {
            return File.Exists(path)
                ? string.Join(Environment.NewLine, File.ReadAllLines(path).TakeLast(15))
                : string.Empty;
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    private static string RandomPassword(int length)
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
        var bytes = System.Security.Cryptography.RandomNumberGenerator.GetBytes(length);
        var builder = new StringBuilder(length);
        foreach (var value in bytes)
        {
            builder.Append(alphabet[value % alphabet.Length]);
        }

        return builder.ToString();
    }

    private string SuperuserConnectionString() =>
        $"Host=127.0.0.1;Port={Settings.Port};Database={DatabaseName};Username=postgres;Password={Settings.SuperuserPassword}";

    /// <summary>What the screens use: the program's own role, never the superuser.</summary>
    public string ConnectionString() =>
        $"Host=127.0.0.1;Port={Settings.Port};Database={DatabaseName};Username={AppRole};Password={Settings.AppPassword}";

    private EngineSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                return JsonSerializer.Deserialize<EngineSettings>(File.ReadAllText(SettingsPath)) ?? new EngineSettings();
            }
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            // A settings file that cannot be read is treated as absent: the next run rebuilds what it needs.
        }

        return new EngineSettings();
    }

    private void SaveSettings()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>What one of the engine's own tools said, and whether it succeeded.</summary>
    public sealed record ProcessResult(int ExitCode, string Output);
}

/// <summary>What this terminal made for itself on its first run.</summary>
public sealed class EngineSettings
{
    public int Port { get; set; }

    public string SuperuserPassword { get; set; } = string.Empty;

    public string AppPassword { get; set; } = string.Empty;

    public bool Provisioned { get; set; }

    public bool AdministratorCreated { get; set; }
}
