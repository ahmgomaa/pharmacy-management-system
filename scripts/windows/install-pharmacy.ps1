<#
.SYNOPSIS
    Installs, backs up and restores the pharmacy program on a Windows machine.

.DESCRIPTION
    One script, four jobs. With no arguments it installs: .NET, PostgreSQL, the database and its
    schema, the reference data, the administrator's password, the app itself and the shortcuts.
    Every step checks what is already there and skips it, so running it twice is safe and running it
    again after a failure carries on from where it stopped.

        install-pharmacy.ps1                       install everything (this is what the guide says)
        install-pharmacy.ps1 -Import stock.csv     load the owner's item file
        install-pharmacy.ps1 -Backup               write a backup of the database
        install-pharmacy.ps1 -Restore pms.dump     put a backup back

    It needs to run as administrator: it installs a Windows service and writes to ProgramData.
    install-pharmacy.cmd asks for elevation and then calls this script.

.NOTES
    The pharmacy's database is PostgreSQL, and the program talks to it directly: there is no server
    to start and no API to keep running. Everything this script creates lives under -InstallRoot.
#>
[CmdletBinding()]
param(
    # Where PostgreSQL, the app and the backups live.
    [string]$InstallRoot = 'C:\PharmacyManagementSystem',

    # The port PostgreSQL listens on. 5432 is the standard one; a second install uses another.
    [int]$PostgresPort = 5432,

    # The administrator's user name in the program.
    [string]$AdminUser = 'admin',

    # The administrator's password. Left empty, the script asks for it twice.
    [string]$AdminPassword,

    # The PostgreSQL superuser password. Left empty, a random one is made on the first install and
    # read from -InstallRoot\pg-superuser.txt on every run after that.
    [string]$PostgresPassword,

    # "auto" uses the PostgreSQL already on the machine (15 or newer) and downloads one only when
    # there is none. "download" always fetches our own copy under -InstallRoot, which is what a
    # fresh PC does.
    [ValidateSet('auto', 'download')]
    [string]$PostgresSource = 'auto',

    # PostgreSQL version to download when one is needed.
    [string]$PostgresVersion = '16.6-1',

    # The folder holding Pharmacy.sln. Left empty, the script looks next to itself and then at the
    # folder it was started from, and downloads the repository when neither has it.
    [string]$SourceRoot,

    # Load this .csv item file once the install is finished.
    [string]$Import,

    # Also load the twelve demonstration medicines, for a machine that is only being tried out.
    [switch]$DemoItems,

    # Skip the desktop and Start menu shortcuts (the runner uses this).
    [switch]$NoShortcuts,

    # Write a backup of the database and stop.
    [switch]$Backup,

    # Restore this backup file and stop.
    [string]$Restore,

    # Where backups go. Default: -InstallRoot\backups
    [string]$BackupDirectory
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression.FileSystem

# A native program that writes to stderr is not a failure: initdb and pg_ctl say everything they do
# that way. With $ErrorActionPreference at Stop, PowerShell 7.5 turns the first such line into a
# terminating error and kills the program halfway through, which is what a long initdb looked like on
# the runner. Every native call below goes through Invoke-Native, which switches that off for its run.
if (Test-Path Variable:PSNativeCommandUseErrorActionPreference) { $PSNativeCommandUseErrorActionPreference = $false }

$script:StepNumber = 0
$script:StepTotal = 8
$SuperuserFile = Join-Path $InstallRoot 'pg-superuser.txt'
$PortFile = Join-Path $InstallRoot 'pg-port.txt'
$ServiceName = 'PharmacyPostgreSQL'
$DatabaseName = 'pms'
$AppRole = 'pms_app'
$DataDirectory = Join-Path $InstallRoot 'pgdata'
$LogDirectory = Join-Path $InstallRoot 'logs'
$ProgramDataDirectory = Join-Path $env:ProgramData 'PharmacyManagementSystem'
$SettingsPath = Join-Path $ProgramDataDirectory 'client-settings.json'
$AppDirectory = Join-Path $InstallRoot 'app'
$script:PgBin = $null
$script:SuperuserPassword = $null
$script:AppPassword = $null
$script:Dotnet = $null
$script:SourcePath = $null
if (-not $BackupDirectory) { $BackupDirectory = Join-Path $InstallRoot 'backups' }

# ---------------------------------------------------------------- output

# Everything this script says also goes to a file. A step that dies half way through can lose what it
# printed to the console - the runner showed exactly that - and then there is nothing to diagnose with.
# The file is uploaded with the run.
$script:LogFile = Join-Path $LogDirectory 'install.log'

function Add-LogLine([string]$Text) {
    try {
        New-Item -ItemType Directory -Force -Path $LogDirectory | Out-Null
        [IO.File]::AppendAllText($script:LogFile, ("{0:HH:mm:ss} {1}`r`n" -f (Get-Date), $Text), [Text.Encoding]::UTF8)
    }
    catch {
        # A log that cannot be written must never be the reason the install stops.
    }
}

# A terminating error prints here before it ends the script, and lands in the file as well.
trap {
    $message = "ERROR: $($_.Exception.Message)`r`n$($_.ScriptStackTrace)"
    Write-Host $message -ForegroundColor Red
    Add-LogLine $message
    exit 1
}

function Write-Step([string]$Text) {
    $script:StepNumber++
    Write-Host ''
    Write-Host ("[{0}/{1}] {2}" -f $script:StepNumber, $script:StepTotal, $Text) -ForegroundColor Cyan
    Add-LogLine ("[{0}/{1}] {2}" -f $script:StepNumber, $script:StepTotal, $Text)
}

function Write-Done([string]$Text) { Write-Host "      ok  $Text" -ForegroundColor Green; Add-LogLine "ok   $Text" }
function Write-Note([string]$Text) { Write-Host "      ..  $Text" -ForegroundColor Gray; Add-LogLine "..   $Text" }
function Write-Skip([string]$Text) { Write-Host "      --  $Text (already done)" -ForegroundColor DarkGray; Add-LogLine "--   $Text (already done)" }
function Write-Warn([string]$Text) { Write-Host "      !!  $Text" -ForegroundColor Yellow; Add-LogLine "!!   $Text" }

function Stop-WithError([string]$Text) {
    Write-Host ''
    Write-Host "STOPPED: $Text" -ForegroundColor Red
    Add-LogLine "STOPPED: $Text"
    Write-Host 'Nothing further was changed. Fix the problem above and run the script again; it carries on from where it stopped.'
    exit 1
}

function Test-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function New-RandomPassword([int]$Length = 24) {
    # Letters and digits only: the password travels through psql -v and a connection string, and a
    # quote or a semicolon in it would need escaping in both.
    $alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'
    $bytes = New-Object byte[] $Length
    $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
    $generator.GetBytes($bytes)
    return -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })
}

function Read-PlainPassword([string]$Prompt) {
    $secure = Read-Host -Prompt $Prompt -AsSecureString
    $pointer = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($pointer) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($pointer) }
}

function Get-File([string]$Url, [string]$Destination) {
    Write-Note "downloading $Url"
    $client = New-Object System.Net.WebClient
    try { $client.DownloadFile($Url, $Destination) } finally { $client.Dispose() }
}

function Expand-Zip([string]$Zip, [string]$Destination) {
    if (Test-Path $Destination) { Remove-Item $Destination -Recurse -Force }
    [IO.Compression.ZipFile]::ExtractToDirectory($Zip, $Destination)
}

# Runs a program and returns its exit code and output, without letting its stderr end the script.
function Invoke-Native {
    param([string]$Exe, [string[]]$Arguments, [switch]$Quiet)

    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $lines = & $Exe @Arguments 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }

    if (-not $Quiet) { foreach ($line in $lines) { Write-Note $line } }
    return [pscustomobject]@{ Output = @($lines); Code = $code }
}

# ---------------------------------------------------------------- .NET

function Resolve-Dotnet {
    $candidate = Join-Path $InstallRoot 'dotnet\dotnet.exe'
    if (Test-Path $candidate) { return $candidate }

    $onPath = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($onPath) {
        $sdks = & $onPath.Source --list-sdks 2>$null
        if ($sdks -match '^10\.') { return $onPath.Source }
    }

    return $null
}

function Ensure-Dotnet {
    Write-Step 'The .NET SDK the program is built with'

    $dotnet = Resolve-Dotnet
    if ($dotnet) { Write-Skip "found $dotnet"; return $dotnet }

    $version = '10.0.405'
    $url = "https://builds.dotnet.microsoft.com/dotnet/Sdk/$version/dotnet-sdk-$version-win-x64.zip"
    $zip = Join-Path $env:TEMP "dotnet-sdk-$version-win-x64.zip"
    $target = Join-Path $InstallRoot 'dotnet'

    Write-Note 'no .NET 10 SDK on this machine; fetching it (about 300 MB, one time)'
    Get-File $url $zip
    Write-Note 'unpacking'
    Expand-Zip $zip $target
    Remove-Item $zip -Force

    $dotnet = Join-Path $target 'dotnet.exe'
    if (-not (Test-Path $dotnet)) { Stop-WithError "the .NET download did not unpack as expected: $dotnet is missing." }

    # On PATH for every later window too, so a person who opens PowerShell can type dotnet.
    $machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
    if ($machinePath -notlike "*$target*") {
        [Environment]::SetEnvironmentVariable('Path', "$machinePath;$target", 'Machine')
    }

    Write-Done "installed .NET SDK $version at $target"
    return $dotnet
}

# ---------------------------------------------------------------- source

function Ensure-Source {
    Write-Step 'The program itself'

    $candidates = @()
    if ($SourceRoot) { $candidates += $SourceRoot }
    if ($PSScriptRoot) { $candidates += (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) }
    $candidates += (Get-Location).Path

    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path (Join-Path $candidate 'Pharmacy.sln'))) {
            Write-Done "using the copy at $candidate"
            return (Resolve-Path $candidate).Path
        }
    }

    $download = Join-Path $InstallRoot 'source'
    if (Test-Path (Join-Path $download 'Pharmacy.sln')) {
        Write-Skip "using the copy downloaded earlier at $download"
        return $download
    }

    $url = 'https://codeload.github.com/ahmgomaa/pharmacy-management-system/zip/refs/heads/main'
    $zip = Join-Path $env:TEMP 'pharmacy-source.zip'
    Write-Note 'no source folder next to the script; fetching the repository'
    Get-File $url $zip
    $extract = Join-Path $env:TEMP 'pharmacy-source'
    Expand-Zip $zip $extract
    Remove-Item $zip -Force

    $inner = Get-ChildItem $extract -Directory | Select-Object -First 1
    if (Test-Path $download) { Remove-Item $download -Recurse -Force }
    Move-Item $inner.FullName $download
    Remove-Item $extract -Recurse -Force

    if (-not (Test-Path (Join-Path $download 'Pharmacy.sln'))) { Stop-WithError 'the repository download did not contain Pharmacy.sln.' }
    Write-Done "downloaded the program to $download"
    return $download
}

# ---------------------------------------------------------------- PostgreSQL

function Resolve-PostgresBin {
    $own = Join-Path $InstallRoot 'pgsql\bin'
    if (Test-Path (Join-Path $own 'initdb.exe')) { return $own }

    $installed = 'C:\Program Files\PostgreSQL'
    if (Test-Path $installed) {
        $newest = Get-ChildItem $installed -Directory |
            Where-Object { Test-Path (Join-Path $_.FullName 'bin\initdb.exe') } |
            Sort-Object { [int]($_.Name -replace '\D', '') } -Descending |
            Select-Object -First 1
        # The schema and the grants need PostgreSQL 15 or newer; anything older is ignored and our
        # own copy is downloaded instead.
        if ($newest -and [int]($newest.Name -replace '\D', '') -ge 15) { return (Join-Path $newest.FullName 'bin') }
    }

    return $null
}

function Ensure-PostgresBinaries {
    $bin = Resolve-PostgresBin
    if ($bin -and $PostgresSource -eq 'auto') {
        # "already installed" has to mean the binaries are there and can run, not that a folder exists.
        if (-not (Test-Path (Join-Path $bin 'initdb.exe')) -or -not (Test-Path (Join-Path $bin 'postgres.exe'))) {
            Stop-WithError "the PostgreSQL at $bin has no initdb.exe or no postgres.exe in it. Delete that folder and run this file again."
        }

        Write-Skip "PostgreSQL found at $bin (initdb.exe and postgres.exe are there)"
        return $bin
    }

    $own = Join-Path $InstallRoot 'pgsql\bin'
    if (Test-Path (Join-Path $own 'initdb.exe')) { Write-Skip "using $own"; return $own }

    $url = "https://get.enterprisedb.com/postgresql/postgresql-$PostgresVersion-windows-x64-binaries.zip"
    $zip = Join-Path $env:TEMP "postgresql-$PostgresVersion-binaries.zip"
    Write-Note "fetching PostgreSQL $PostgresVersion (about 300 MB, one time)"
    Get-File $url $zip
    Write-Note 'unpacking'
    $staging = Join-Path $InstallRoot 'pgsql-staging'
    Expand-Zip $zip $staging
    Remove-Item $zip -Force

    # The archive holds one folder, "pgsql", with bin\ inside it.
    $inner = Get-ChildItem $staging -Directory | Select-Object -First 1
    if (Test-Path (Join-Path $InstallRoot 'pgsql')) { Remove-Item (Join-Path $InstallRoot 'pgsql') -Recurse -Force }
    Move-Item $inner.FullName (Join-Path $InstallRoot 'pgsql')
    Remove-Item $staging -Recurse -Force

    if (-not (Test-Path (Join-Path $own 'initdb.exe'))) { Stop-WithError 'the PostgreSQL download did not contain initdb.exe.' }
    Write-Done "PostgreSQL $PostgresVersion unpacked at $own"
    return $own
}

function Get-SuperuserPassword {
    if ($PostgresPassword) { return $PostgresPassword }
    if (Test-Path $SuperuserFile) { return (Get-Content $SuperuserFile -Raw).Trim() }
    return (New-RandomPassword 28)
}

function Save-SuperuserPassword([string]$Password) {
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $SuperuserFile) | Out-Null
    Set-Content -Path $SuperuserFile -Value $Password -NoNewline -Encoding ascii
    # Only administrators and the system may read it: it is the key to every other account.
    Invoke-Native -Exe 'icacls.exe' -Quiet -Arguments @(
        $SuperuserFile, '/inheritance:r', '/grant:r', 'Administrators:F', 'SYSTEM:F') | Out-Null
}

function Invoke-Psql {
    param(
        [string]$Database = 'postgres',
        [string]$Sql,
        [string]$File,
        [string[]]$Variables = @(),
        [switch]$AllowFailure
    )

    $psql = Join-Path $script:PgBin 'psql.exe'
    $arguments = @('-h', '127.0.0.1', '-p', "$PostgresPort", '-U', 'postgres', '-d', $Database, '-v', 'ON_ERROR_STOP=1', '-tA', '-q')
    foreach ($variable in $Variables) { $arguments += @('-v', $variable) }
    if ($File) { $arguments += @('-f', $File) }
    if ($Sql) { $arguments += @('-c', $Sql) }

    $env:PGPASSWORD = $script:SuperuserPassword
    $run = Invoke-Native -Exe $psql -Arguments $arguments -Quiet
    $output = $run.Output
    $code = $run.Code
    if ($code -ne 0 -and -not $AllowFailure) {
        Write-Host ($output | Out-String)
        Stop-WithError "psql failed (exit $code) on: $(if ($File) { $File } else { $Sql })"
    }
    return @{ Output = $output; Code = $code }
}

# psql -tA prints the answer on its own line, sometimes with a blank line after it. Asking for a
# number and getting an array of lines is what stopped the install at the table count.
function Get-PsqlValue {
    param([string]$Database = 'postgres', [string]$Sql)
    $lines = @((Invoke-Psql -Database $Database -Sql $Sql).Output | Where-Object { "$_".Trim().Length -gt 0 })
    if ($lines.Count -eq 0) { return '' }
    return "$($lines[-1])".Trim()
}

# What Windows and the engine said about the last attempt, in words the pharmacist can act on. A message
# that only names a folder leaves them with nothing to do and us with nothing to read.
function Get-StartFailureText {
    $said = New-Object System.Collections.Generic.List[string]
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($service) {
        $said.Add("the service $ServiceName is $($service.Status)")
        $query = (& sc.exe queryex $ServiceName 2>&1 | Out-String)
        foreach ($code in @('WIN32_EXIT_CODE', 'SERVICE_EXIT_CODE')) {
            if ($query -match ($code + '\s*:\s*(\d+)')) {
                $said.Add(("{0} {1}" -f $code.ToLower(), $Matches[1]))
            }
        }
    }

    $log = Join-Path $LogDirectory 'postgres.log'
    if (Test-Path $log) {
        $tail = @(Get-Content $log -Tail 12 -ErrorAction SilentlyContinue)
        if ($tail.Count -gt 0) { $said.Add('the engine log says: ' + ($tail -join ' | ')) }
    }

    $detail = ($said -join '; ')
    if (-not $detail) { $detail = "nothing was written to $LogDirectory" }
    return $detail
}

function Wait-Postgres {
    $ready = Join-Path $script:PgBin 'pg_isready.exe'
    for ($attempt = 1; $attempt -le 30; $attempt++) {
        & $ready -h 127.0.0.1 -p $PostgresPort -q 2>$null
        if ($LASTEXITCODE -eq 0) { return $true }
        Start-Sleep -Seconds 2
    }
    return $false
}

# Whether something is already listening on a port. A second PostgreSQL on the same port cannot
# bind it, and the failure it writes ("could not create any TCP/IP sockets") does not say why.
function Test-PortListening([int]$Port) {
    if (Get-Command Get-NetTCPConnection -ErrorAction SilentlyContinue) {
        return [bool](Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
            Select-Object -First 1)
    }

    $listener = $null
    try {
        $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, $Port)
        $listener.Start()
        return $false
    }
    catch {
        return $true
    }
    finally {
        if ($listener) { $listener.Stop() }
    }
}

# The program listening on a port, when that can be named. Null when it cannot.
function Get-PortOwnerName([int]$Port) {
    $connection = Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue |
        Select-Object -First 1
    if (-not $connection) { return $null }
    $process = Get-Process -Id $connection.OwningProcess -ErrorAction SilentlyContinue
    return $process.ProcessName
}

function Find-FreePort([int]$Start) {
    for ($port = $Start; $port -lt $Start + 100; $port++) {
        if (-not (Test-PortListening $port)) { return $port }
    }
    return $Start
}

function Ensure-Cluster {
    Write-Step "PostgreSQL on port $PostgresPort"

    $script:PgBin = Ensure-PostgresBinaries
    $script:SuperuserPassword = Get-SuperuserPassword

    # The port has to belong to this install. A machine that already runs another PostgreSQL - a
    # developer's copy, another pharmacy program, a server the owner installed himself - holds 5432,
    # and a second server on it cannot bind. The install used to stop here with a log line that only
    # said "could not create any TCP/IP sockets".
    if (Test-PortListening $PostgresPort) {
        $running = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
        if (-not ($running -and $running.Status -eq 'Running')) {
            $freePort = Find-FreePort ($PostgresPort + 1)
            $ownerName = Get-PortOwnerName $PostgresPort
            Write-Warn ("port {0} is already used by {1}; the pharmacy database will listen on {2}" -f
                $PostgresPort, ($(if ($ownerName) { $ownerName } else { 'another program' })), $freePort)
            $PostgresPort = $freePort
            $script:PostgresPort = $freePort
        }
    }

    # Remembered so a later -Backup, -Restore or re-run talks to the same port without being told.
    Set-Content -Path $PortFile -Value $PostgresPort -Encoding ascii

    # The service carries its port and its program path in its command line. If this install moved,
    # or the program it points at is gone, it has to be registered again - otherwise every start
    # keeps binding the busy port (or fails on a path that no longer exists).
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($service) {
        $servicePath = (Get-CimInstance Win32_Service -Filter "Name='$ServiceName'").PathName
        $servicePort = $null
        if ($servicePath -match '-p\s+(\d+)') { $servicePort = [int]$Matches[1] }
        $serviceExe = $null
        if ($servicePath -match '^\s*"?([^"]+?\.exe)') { $serviceExe = $Matches[1] }

        $portMoved = $servicePort -and $servicePort -ne $PostgresPort
        $exeGone = $serviceExe -and -not (Test-Path $serviceExe)
        if ($portMoved -or $exeGone) {
            Write-Note ("re-registering {0}: {1}" -f $ServiceName,
                $(if ($portMoved) { "port $servicePort -> $PostgresPort" } else { "its program $serviceExe is gone" }))
            if ($service.Status -eq 'Running') {
                Stop-Service -Name $ServiceName -Force -ErrorAction SilentlyContinue
            }

            Invoke-Native -Exe 'sc.exe' -Quiet -Arguments @('delete', $ServiceName) | Out-Null
            for ($attempt = 0; $attempt -lt 20; $attempt++) {
                if (-not (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)) { break }
                Start-Sleep -Milliseconds 500
            }
        }
    }

    if (-not (Test-Path (Join-Path $DataDirectory 'PG_VERSION'))) {
        Write-Note "creating the database cluster at $DataDirectory (this takes a minute)"

        # initdb makes the directory itself, so the directory belongs to whoever runs the install. Creating it
        # here first is what broke a real install: an elevated shell makes the folder with an owner and a
        # security descriptor that initdb cannot change, and every later run then stops on the same folder
        # with "could not change permissions of directory". A folder with no PG_VERSION holds no data, so it
        # is removed rather than repaired.
        if (Test-Path $DataDirectory) {
            Write-Note "removing the folder left by an earlier attempt (it holds no database)"
            try {
                Remove-Item $DataDirectory -Recurse -Force -ErrorAction Stop
            }
            catch {
                Stop-WithError ("the folder $DataDirectory exists but could not be removed: " +
                    $_.Exception.Message + ". Delete that folder yourself and run this file again.")
            }
        }

        $passwordFile = Join-Path $env:TEMP 'pg-initdb-password.txt'
        Set-Content -Path $passwordFile -Value $script:SuperuserPassword -NoNewline -Encoding ascii
        try {
            $initdb = Join-Path $script:PgBin 'initdb.exe'
            $run = Invoke-Native -Exe $initdb -Arguments @(
                '-D', $DataDirectory, '-U', 'postgres', "--pwfile=$passwordFile",
                '-A', 'scram-sha-256', '-E', 'UTF8', '--locale=C')
            if ($run.Code -ne 0) {
                $text = ($run.Output | Out-String)
                if ($text -match 'permission|Permission') {
                    Stop-WithError ("initdb could not take ownership of $DataDirectory. Run this file again: " +
                        "it removes a folder that holds no database and lets initdb create its own. If it says " +
                        "the folder cannot be removed, delete $DataDirectory yourself and start again.")
                }

                Stop-WithError "initdb failed (exit $($run.Code))."
            }

            if (-not (Test-Path (Join-Path $DataDirectory 'PG_VERSION'))) {
                Stop-WithError "initdb reported success but $DataDirectory has no database in it."
            }
        }
        finally { Remove-Item $passwordFile -Force -ErrorAction SilentlyContinue }

        Save-SuperuserPassword $script:SuperuserPassword
        Write-Done "cluster created; the superuser password is in $SuperuserFile"
    }
    else {
        Write-Skip 'the cluster is already there'
        if (Test-Path $SuperuserFile) { Write-Note "superuser password read from $SuperuserFile" }
    }

    New-Item -ItemType Directory -Force -Path $LogDirectory | Out-Null

    # PostgreSQL runs as a Windows service, so the database is up after a restart without anybody
    # opening a window. The account it runs as must be able to read the data directory, which is the
    # usual reason a hand-made service refuses to start.
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if (-not $service) {
        Write-Note "registering the Windows service $ServiceName"
        $pgctl = Join-Path $script:PgBin 'pg_ctl.exe'
        $register = Invoke-Native -Exe $pgctl -Arguments @(
            'register', '-N', $ServiceName, '-D', $DataDirectory, '-S', 'auto', '-o', "-p $PostgresPort")
        if ($register.Code -eq 0) {
            Invoke-Native -Exe 'icacls.exe' -Quiet -Arguments @($DataDirectory, '/grant', 'NETWORK SERVICE:(OI)(CI)F', '/T') | Out-Null
            Invoke-Native -Exe 'icacls.exe' -Quiet -Arguments @($LogDirectory, '/grant', 'NETWORK SERVICE:(OI)(CI)F', '/T') | Out-Null
            Write-Done "service $ServiceName registered"
        }
        else {
            Write-Warn 'the service could not be registered; PostgreSQL will run for this session only'
        }
    }

    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    $started = $false
    if ($service) {
        if ($service.Status -ne 'Running') {
            Write-Note "starting $ServiceName"
            try { Start-Service -Name $ServiceName -ErrorAction Stop; $started = $true }
            catch { Write-Warn "the service did not report itself started: $($_.Exception.Message)" }
        }
        else { $started = $true }
    }

    # A service that is on its way up and a service that failed look the same at the moment Start-Service
    # throws. The engine is given the full minute to answer before anything else is decided, because
    # concluding too early is what started a second server against a data directory the first one held.
    if (-not $started) {
        Write-Note "waiting up to a minute for the engine on port $PostgresPort to answer"
        if (Wait-Postgres) {
            Write-Done 'the engine answered; the service is up'
            $started = $true
        }
    }

    if (-not $started) {
        # Before a second server is started: is one already there? A live port or a lock file left by the
        # service's own attempt means the fallback would fight it, and the fight is what hides the cause.
        if (Test-PortListening $PostgresPort) {
            Stop-WithError (("port {0} is already listening but the database there does not answer. " -f $PostgresPort) +
                (Get-StartFailureText))
        }

        $pidFile = Join-Path $DataDirectory 'postmaster.pid'
        if (Test-Path $pidFile) {
            Write-Warn ("removing the lock file {0} left by the attempt that did not finish" -f $pidFile)
            Remove-Item $pidFile -Force -ErrorAction SilentlyContinue
        }

        $pgctl = Join-Path $script:PgBin 'pg_ctl.exe'
        Write-Note 'starting PostgreSQL directly'
        $started = Invoke-Native -Exe $pgctl -Arguments @(
            'start', '-D', $DataDirectory, '-l', (Join-Path $LogDirectory 'postgres.log'),
            '-o', "-p $PostgresPort", '-w')
        if ($started.Code -ne 0) { Stop-WithError ("PostgreSQL would not start. " + (Get-StartFailureText)) }
    }

    if (-not (Wait-Postgres)) {
        Stop-WithError (("PostgreSQL did not answer on 127.0.0.1:{0}. " -f $PostgresPort) + (Get-StartFailureText))
    }

    $version = Get-PsqlValue -Sql 'select version()'
    Write-Done $version
}

# ---------------------------------------------------------------- database

function Ensure-Database {
    Write-Step "The database '$DatabaseName' and the program's own role"

    $exists = Get-PsqlValue -Sql "select 1 from pg_database where datname = '$DatabaseName'"
    if ($exists -eq '1') {
        Write-Skip "database $DatabaseName exists"
    }
    else {
        Invoke-Psql -Sql "CREATE DATABASE $DatabaseName ENCODING 'UTF8'" | Out-Null
        Write-Done "database $DatabaseName created"
    }

    # The password the program connects with. It is made once and kept in the terminal's settings
    # file; a re-run reuses it instead of changing it under the running app.
    if (Test-Path $SettingsPath) {
        try {
            $existing = Get-Content $SettingsPath -Raw | ConvertFrom-Json
            if ($existing.databaseConnectionString -match 'Password=([^;]+)') { $script:AppPassword = $Matches[1] }
        }
        catch { Write-Note 'the existing settings file could not be read; a new password will be made' }
    }

    if (-not $script:AppPassword) { $script:AppPassword = New-RandomPassword 24 }
    Write-Done "database $DatabaseName ready; the program's role and its grants come after the tables"
}

function Ensure-Schema {
    Write-Step 'The tables'

    $count = Get-PsqlValue -Database $DatabaseName -Sql "select count(*) from information_schema.tables where table_schema = 'public' and table_type = 'BASE TABLE'"
    $schema = Join-Path $script:SourcePath 'database\02_Database_Schema_PostgreSQL.sql'
    if ([int]$count -gt 0) {
        Write-Skip "$count tables are already in the database"
    }
    else {
        Write-Note 'creating the tables, indexes and constraints'
        Invoke-Psql -Database $DatabaseName -File $schema | Out-Null

        # The schema file is the only place a table is declared, so the file itself is the expected count.
        $expected = (Select-String -Path $schema -Pattern '^\s*CREATE TABLE ' -AllMatches).Count
        $actual = Get-PsqlValue -Database $DatabaseName -Sql "select count(*) from information_schema.tables where table_schema = 'public' and table_type = 'BASE TABLE'"
        if ([int]$actual -ne $expected) { Stop-WithError "the schema made $actual tables but the file declares $expected." }
        Write-Done "$actual tables created"
    }

    # Every migration in database/migrations, in filename order, on every install: each one is written
    # to be safe to run twice, and an install that skips one has a database the program was not built
    # for. The first widens the ingredient and category columns, which the owner's own file needs.
    $migrations = Join-Path $script:SourcePath 'database\migrations'
    if (Test-Path $migrations) {
        $files = @(Get-ChildItem $migrations -Filter *.sql | Sort-Object Name)
        foreach ($migration in $files) {
            Write-Note "applying $($migration.Name)"
            Invoke-Psql -Database $DatabaseName -File $migration.FullName | Out-Null
        }
        if ($files.Count -gt 0) { Write-Done "$($files.Count) migration(s) applied" }
    }
    else {
        Write-Note 'this copy of the program has no migrations folder'
    }

    # The role and its grants come after the tables: the grants script revokes write rights on tables
    # by name, so on a database with no tables it stops at the first one it cannot find. It also sets
    # the password the program connects with, which is why it runs on every install, not just the first.
    $grants = Join-Path $script:SourcePath 'database\security\apply_pms_app_grants.sql'
    Invoke-Psql -Database $DatabaseName -File $grants -Variables @("pms_app_password='$($script:AppPassword)'") | Out-Null
    Write-Done "role $AppRole ready, with the program's grants applied to the tables"
}

function Ensure-Tools {
    Write-Note 'building the seeder and the two setup tools'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    foreach ($tool in @(
            'tools\Pharmacy.Seeder\Pharmacy.Seeder.csproj',
            'tools\Pharmacy.Admin\Pharmacy.Admin.csproj',
            'tools\Pharmacy.Importer\Pharmacy.Importer.csproj')) {
        $output = (Invoke-Native -Exe $script:Dotnet -Quiet -Arguments @(
            'build', (Join-Path $script:SourcePath $tool), '-c', 'Release', '--nologo')).Output
        if ($LASTEXITCODE -ne 0) {
            Write-Host ($output | Out-String)
            Stop-WithError "building $tool failed."
        }
    }
    Write-Done 'the tools are built'
}

function Ensure-Seed {
    Write-Step 'The reference data the program needs to start'

    $env:ConnectionStrings__Pms = "Host=127.0.0.1;Port=$PostgresPort;Database=$DatabaseName;Username=postgres;Password=$($script:SuperuserPassword)"

    $seeder = Join-Path $script:SourcePath 'tools\Pharmacy.Seeder\Pharmacy.Seeder.csproj'
    $run = Invoke-Native -Exe $script:Dotnet -Quiet -Arguments @(
        'run', '--project', $seeder, '-c', 'Release', '--no-build')
    $output = $run.Output
    if ($run.Code -ne 0) {
        Write-Host ($output | Out-String)
        Stop-WithError 'the seeder failed. Its output is above.'
    }
    # A staff password the installer does not set is made up by the seeder and printed once, and this line
    # is the only place it is ever written down: a filter that dropped it would leave the pharmacist and the
    # cashier with a password nobody knows.
    $output | Where-Object { $_ -match 'added|branch|register|user|generated password' } | ForEach-Object { Write-Note $_ }
    Write-Done 'roles, permissions, branch MAIN, register POS-1, the till drawer, routes, categories and settings are in place'

    if ($DemoItems) {
        $demo = Join-Path $script:SourcePath 'database\seeds\demo_catalogue.sql'
        Invoke-Psql -Database $DatabaseName -File $demo | Out-Null
        Write-Done 'the twelve demonstration medicines are in the catalogue'
    }
}

function Ensure-Admin {
    Write-Step "The administrator's password"

    if (-not $AdminPassword) {
        Write-Host "      Choose the password the owner will sign in with as '$AdminUser'. At least 8 characters." -ForegroundColor Yellow
        $first = Read-PlainPassword '      Password'
        $second = Read-PlainPassword '      The same password again'
        if ($first -ne $second) { Stop-WithError 'the two passwords do not match.' }
        $AdminPassword = $first
    }

    if ($AdminPassword.Length -lt 8) { Stop-WithError 'the password is shorter than 8 characters.' }

    $env:PMS_ADMIN_PASSWORD = $AdminPassword
    $admin = Join-Path $script:SourcePath 'tools\Pharmacy.Admin\Pharmacy.Admin.csproj'
    $run = Invoke-Native -Exe $script:Dotnet -Quiet -Arguments @(
        'run', '--project', $admin, '-c', 'Release', '--no-build', '--', '--username', $AdminUser)
    $output = $run.Output
    $code = $run.Code
    $env:PMS_ADMIN_PASSWORD = $null
    if ($code -ne 0) {
        Write-Host ($output | Out-String)
        Stop-WithError 'the administrator could not be created. Its output is above.'
    }
    $output | ForEach-Object { Write-Note $_ }
    Write-Done "the owner signs in as '$AdminUser' with the password just chosen"
}

function Ensure-App {
    Write-Step 'The desktop program, its settings and the shortcuts'

    if (Test-Path (Join-Path $AppDirectory 'Pharmacy.Desktop.exe')) {
        Write-Skip "the app is already at $AppDirectory"
    }
    else {
        $project = Join-Path $script:SourcePath 'src\Pharmacy.Desktop\Pharmacy.Desktop.csproj'
        Write-Note 'publishing the desktop program (the first time takes a few minutes)'
        $run = Invoke-Native -Exe $script:Dotnet -Arguments @(
            'publish', $project, '-c', 'Release', '-o', $AppDirectory, '--nologo')
        $output = $run.Output
        if ($run.Code -ne 0) {
            Write-Host ($output | Out-String)
            Stop-WithError 'publishing the desktop program failed.'
        }
        Write-Done "published to $AppDirectory"
    }

    New-Item -ItemType Directory -Force -Path $ProgramDataDirectory | Out-Null
    $settings = [ordered]@{
        apiBaseUrl               = ''
        databaseConnectionString = "Host=127.0.0.1;Port=$PostgresPort;Database=$DatabaseName;Username=$AppRole;Password=$($script:AppPassword);Timeout=15;Command Timeout=60"
        timeoutSeconds           = 30
        labelPrinterName         = ''
        labelWidthMm             = 50
        labelHeightMm            = 30
        telemetryEnabled         = $false
        updateFeedUrl            = ''
        telemetryEndpoint        = ''
    }
    $settings | ConvertTo-Json -Depth 5 | Set-Content -Path $SettingsPath -Encoding UTF8
    # A machine-wide variable, so the app finds the file whichever Windows user opens it.
    [Environment]::SetEnvironmentVariable('PMS_CLIENT_SETTINGS', $SettingsPath, 'Machine')
    Write-Done "the program's database settings are in $SettingsPath"

    if ($NoShortcuts) { return }

    $exe = Join-Path $AppDirectory 'Pharmacy.Desktop.exe'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($target in @(
            (Join-Path $env:PUBLIC 'Desktop\Pharmacy.lnk'),
            (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\Pharmacy.lnk'))) {
        $shortcut = $shell.CreateShortcut($target)
        $shortcut.TargetPath = $exe
        $shortcut.WorkingDirectory = $AppDirectory
        $shortcut.IconLocation = "$exe,0"
        $shortcut.Description = 'Pharmacy management system'
        $shortcut.Save()
    }
    Write-Done 'shortcuts on the desktop and in the Start menu'
}

# ---------------------------------------------------------------- import, backup, restore

function Invoke-Import([string]$File) {
    Write-Step "Loading $File"

    if (-not (Test-Path $File)) { Stop-WithError "there is no file at $File" }
    $env:ConnectionStrings__Pms = "Host=127.0.0.1;Port=$PostgresPort;Database=$DatabaseName;Username=postgres;Password=$($script:SuperuserPassword)"

    $importer = Join-Path $script:SourcePath 'tools\Pharmacy.Importer\Pharmacy.Importer.csproj'
    $run = Invoke-Native -Exe $script:Dotnet -Arguments @(
        'run', '--project', $importer, '-c', 'Release', '--no-build', '--', '--file', $File)
    $output = $run.Output
    $code = $run.Code
    $output | ForEach-Object { Write-Note $_ }
    if ($code -ne 0) { Stop-WithError 'the import reported rows it could not write (above). The rows it did write are in the catalogue.' }
    Write-Done 'the item file is in the catalogue'
}

function Get-PostgresReady {
    if (-not $script:PgBin) { $script:PgBin = Resolve-PostgresBin }
    if (-not $script:PgBin) { Stop-WithError 'PostgreSQL is not installed on this machine.' }
    if (-not (Test-Path $SuperuserFile)) { Stop-WithError "there is no superuser password at $SuperuserFile; this machine was not installed by this script." }
    $script:SuperuserPassword = (Get-Content $SuperuserFile -Raw).Trim()
    $service = Get-Service -Name $ServiceName -ErrorAction SilentlyContinue
    if ($service -and $service.Status -ne 'Running') { Start-Service -Name $ServiceName }
    if (-not (Wait-Postgres)) { Stop-WithError "PostgreSQL is not answering on 127.0.0.1:$PostgresPort." }
}

function Invoke-Backup {
    Write-Step 'Backing up the database'
    Get-PostgresReady

    New-Item -ItemType Directory -Force -Path $BackupDirectory | Out-Null
    $file = Join-Path $BackupDirectory ("pms-{0}.dump" -f (Get-Date -Format 'yyyyMMdd-HHmm'))

    $env:PGPASSWORD = $script:SuperuserPassword
    $dump = Join-Path $script:PgBin 'pg_dump.exe'
    Write-Note "writing $file"
    $run = Invoke-Native -Exe $dump -Arguments @(
        '-h', '127.0.0.1', '-p', "$PostgresPort", '-U', 'postgres', '-d', $DatabaseName, '-Fc', '-f', $file)
    if ($run.Code -ne 0 -or -not (Test-Path $file)) { Stop-WithError 'pg_dump failed; there is no backup.' }

    $size = (Get-Item $file).Length
    if ($size -lt 1024) { Stop-WithError "the backup is only $size bytes, which is not a database. Nothing was kept." }

    # Thirty copies is a month of daily backups and still small.
    Get-ChildItem $BackupDirectory -Filter 'pms-*.dump' | Sort-Object LastWriteTime -Descending |
        Select-Object -Skip 30 | Remove-Item -Force

    Write-Done ("backup written: {0} ({1:N1} MB)" -f $file, ($size / 1MB))
    Write-Warn 'copy it somewhere else as well: a backup on the same disk as the database is not a backup'
    return $file
}

function Invoke-Restore([string]$File) {
    Write-Step "Restoring $File"

    if (-not (Test-Path $File)) { Stop-WithError "there is no backup at $File" }
    Get-PostgresReady

    Write-Warn 'close the pharmacy program before restoring'
    Write-Note 'the restore replaces every table in one transaction: it either finishes or changes nothing'

    $env:PGPASSWORD = $script:SuperuserPassword
    $restore = Join-Path $script:PgBin 'pg_restore.exe'
    $run = Invoke-Native -Exe $restore -Arguments @(
        '-h', '127.0.0.1', '-p', "$PostgresPort", '-U', 'postgres', '-d', $DatabaseName,
        '--clean', '--if-exists', '--no-owner', '--single-transaction', $File)
    if ($run.Code -ne 0) { Stop-WithError 'pg_restore failed. The database was left as it was (the restore runs in one transaction).' }

    # The dump carries the rows, not the role's rights: put them back, or the program cannot read its
    # own tables. The password is the one the terminal already has.
    if (Test-Path $SettingsPath) {
        $existing = Get-Content $SettingsPath -Raw | ConvertFrom-Json
        if ($existing.databaseConnectionString -match 'Password=([^;]+)') {
            $script:AppPassword = $Matches[1]
            $grants = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'database\security\apply_pms_app_grants.sql'
            if (Test-Path $grants) {
                Invoke-Psql -Database $DatabaseName -File $grants -Variables @("pms_app_password='$($script:AppPassword)'") | Out-Null
                Write-Done "the program's grants are back on the restored tables"
            }
            else {
                Write-Warn "re-apply the grants by hand: $grants"
            }
        }
    }

    $medicines = Get-PsqlValue -Database $DatabaseName -Sql 'select count(*) from medicines'
    $sales = Get-PsqlValue -Database $DatabaseName -Sql 'select count(*) from sales'
    Write-Done "restored: $medicines medicine(s), $sales sale(s)"
}

# ---------------------------------------------------------------- main

if (-not (Test-Administrator)) {
    Write-Host 'This script must run as administrator: it installs a Windows service and writes to ProgramData.' -ForegroundColor Red
    Write-Host 'Right-click install-pharmacy.cmd and choose "Run as administrator".'
    exit 1
}

New-Item -ItemType Directory -Force -Path $InstallRoot | Out-Null

# The install remembers the port it ended up on, so a later -Backup, -Restore or re-run uses the
# same one. An explicitly passed -PostgresPort wins over the memory.
if (-not $PSBoundParameters.ContainsKey('PostgresPort') -and (Test-Path $PortFile)) {
    $savedPort = (Get-Content $PortFile -Raw).Trim()
    if ($savedPort -match '^\d+$') { $PostgresPort = [int]$savedPort }
}

$script:Dotnet = Resolve-Dotnet

if ($Backup) {
    $script:StepTotal = 1
    Invoke-Backup | Out-Null
    Write-Host ''
    Write-Host 'Backup finished.' -ForegroundColor Green
    exit 0
}

if ($Restore) {
    $script:StepTotal = 1
    Invoke-Restore $Restore
    Write-Host ''
    Write-Host 'Restore finished. Open the pharmacy program.' -ForegroundColor Green
    exit 0
}

Write-Host ''
Write-Host 'Pharmacy management system - install' -ForegroundColor Cyan
Write-Host "  powershell     : $($PSVersionTable.PSVersion)"
Write-Host "  install folder : $InstallRoot"
Write-Host "  database port  : $PostgresPort"
Write-Host "  administrator  : $AdminUser"
Write-Host "  log            : $script:LogFile"
Write-Host ''
Add-LogLine "install started: powershell $($PSVersionTable.PSVersion), folder $InstallRoot, port $PostgresPort"

$script:Dotnet = Ensure-Dotnet
$script:SourcePath = Ensure-Source
Ensure-Cluster
Ensure-Database
Ensure-Schema
Ensure-Tools
Ensure-Seed
Ensure-Admin
Ensure-App

if ($Import) {
    $script:StepTotal = $script:StepTotal + 1
    Invoke-Import $Import
}

Write-Host ''
Write-Host 'Done. The pharmacy program is installed.' -ForegroundColor Green
Write-Host "  Open it from the desktop shortcut, or run: $(Join-Path $AppDirectory 'Pharmacy.Desktop.exe')"
Write-Host "  Back up with: $(Join-Path $PSScriptRoot 'backup-pharmacy.cmd')"
Write-Host "  The database superuser password is in: $SuperuserFile"
Write-Host ''
Write-Warn 'before the first real day: run backup-pharmacy.cmd and copy the file to a USB stick'
