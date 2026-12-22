<#
.SYNOPSIS
    Builds the portable copy of the pharmacy program: one folder, one exe to double-click, with the database
    engine inside the folder and nothing to install.

.DESCRIPTION
    Publishes the desktop program self-contained for win-x64, then puts the PostgreSQL the program carries
    beside it in pgsql\: bin, lib and share only - no pgAdmin, no StackBuilder, no documentation, no headers,
    no debug symbols. The program finds that folder next to itself and starts the engine from it.

    The exe sits at the top of the folder with pgsql\ beside it: unzip, then double-click the exe.

    The database, the log and the passwords this terminal makes for itself live under the user's own
    %LOCALAPPDATA%\PharmacyManagementSystem, so nothing here needs administrator rights and nothing touches
    C:\PharmacyManagementSystem.

.PARAMETER Output
    Where the portable folder is written. Default: portable\ in the repository root.

.PARAMETER PostgresSource
    A folder holding a PostgreSQL distribution to copy from (the one with bin\initdb.exe in it). When it is
    not given, the newest PostgreSQL installed on this machine is used.

.PARAMETER PostgresVersion
    The version to download when no source is available on this machine.
#>
[CmdletBinding()]
param(
    [string]$Output = (Join-Path $PSScriptRoot '..\..\portable'),
    [string]$PostgresSource,
    [string]$PostgresVersion = '16.6'
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$Output = [System.IO.Path]::GetFullPath($Output)
$app = $Output

# The build clears the folder it writes into, so it refuses to clear anything that holds more than itself.
if ($Output -eq $repo -or $Output -eq (Split-Path $repo -Parent) -or -not $Output.StartsWith($repo + [System.IO.Path]::DirectorySeparatorChar)) {
    throw "refusing to build into ${Output}: give a folder of its own, such as portable"
}

Write-Host "building the portable folder at $Output" -ForegroundColor Cyan

if (Test-Path $app) { Remove-Item $app -Recurse -Force }
New-Item -ItemType Directory -Force -Path $app | Out-Null

Write-Host 'publishing the program as one self-contained file'
$publish = & dotnet publish (Join-Path $repo 'src\Pharmacy.Desktop\Pharmacy.Desktop.csproj') `
    -c Release -p:PortableBuild=true -o $app --nologo
$publish | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw 'the publish failed' }

$exe = Join-Path $app 'Pharmacy.Desktop.exe'
if (-not (Test-Path $exe)) { throw "the publish left no Pharmacy.Desktop.exe in $app" }

# The engine the program carries: the server and the tools it calls, with the libraries and shared files they
# need. Everything else in a PostgreSQL distribution - pgAdmin, StackBuilder, the docs, the headers, the
# symbols - is left behind, which is most of its 964 MB.
if (-not $PostgresSource) {
    $PostgresSource = (Get-ChildItem 'C:\Program Files\PostgreSQL' -Directory -ErrorAction SilentlyContinue |
        Where-Object { Test-Path (Join-Path $_.FullName 'bin\initdb.exe') } |
        Sort-Object { [int]($_.Name -replace '\D', '') } -Descending |
        Select-Object -First 1).FullName
}

# The schema this program carries uses UNIQUE NULLS NOT DISTINCT, which PostgreSQL 15 introduced. An older
# engine copies fine and then refuses the schema on the pharmacist's first run, so the version is checked here,
# where the folder is made, rather than discovered there.
function Get-PostgresMajor([string]$root) {
    $exe = Join-Path $root 'bin\postgres.exe'
    if (-not (Test-Path $exe)) { return 0 }
    $text = & $exe --version 2>$null
    if ($text -match '(\d+)\.') { return [int]$Matches[1] }
    return 0
}

$major = if ($PostgresSource) { Get-PostgresMajor $PostgresSource } else { 0 }
if (-not $PostgresSource -or $major -lt 15) {
    if ($PostgresSource) {
        Write-Host "the PostgreSQL at $PostgresSource is version $major, and the schema needs 15 or newer: fetching $PostgresVersion"
    }
    else {
        Write-Host "no PostgreSQL on this machine; fetching $PostgresVersion"
    }

    $zip = Join-Path $env:TEMP "postgresql-$PostgresVersion-windows-x64-binaries.zip"
    # The same download the installer makes, with the same client: the site answers Invoke-WebRequest with
    # AccessDenied, and this is the one way that is known to work from a clean machine.
    $url = "https://get.enterprisedb.com/postgresql/postgresql-$PostgresVersion-windows-x64-binaries.zip"
    Write-Host "downloading $url (about 300 MB, one time)"
    try {
        $client = New-Object System.Net.WebClient
        try { $client.DownloadFile($url, $zip) } finally { $client.Dispose() }
    }
    catch {
        throw ("the PostgreSQL download failed: " + $_.Exception.Message +
            ". Install PostgreSQL 15 or newer and run this again with -PostgresSource 'C:\Program Files\PostgreSQL\16'.")
    }
    $staging = Join-Path $env:TEMP "pgsql-staging-$([guid]::NewGuid().ToString('N'))"
    Expand-Archive -Path $zip -DestinationPath $staging -Force
    $PostgresSource = (Get-ChildItem $staging -Directory | Select-Object -First 1).FullName
}

$major = Get-PostgresMajor $PostgresSource
if ($major -lt 15) {
    throw "the engine at $PostgresSource is version $major, and the schema this program carries needs 15 or newer"
}

Write-Host "the engine is PostgreSQL $major from $PostgresSource"

if (-not (Test-Path (Join-Path $PostgresSource 'bin\initdb.exe'))) {
    throw "$PostgresSource has no bin\initdb.exe in it"
}

Write-Host "copying the engine from $PostgresSource"
$pgsql = Join-Path $app 'pgsql'
New-Item -ItemType Directory -Force -Path $pgsql | Out-Null
foreach ($dir in @('bin', 'lib', 'share')) {
    if (Test-Path (Join-Path $PostgresSource $dir)) {
        Copy-Item (Join-Path $PostgresSource $dir) (Join-Path $pgsql $dir) -Recurse -Force
    }
}

Get-ChildItem $pgsql -Recurse -File -Filter *.pdb | Remove-Item -Force -ErrorAction SilentlyContinue
foreach ($name in @('pgAdmin 4', 'StackBuilder', 'doc', 'include', 'symbols')) {
    $extra = Join-Path $pgsql $name
    if (Test-Path $extra) { Remove-Item $extra -Recurse -Force }
}

# A short note beside the program, because a folder with one exe and a pgsql folder invites the question.
@'
Portable pharmacy program
=========================

Double-click Pharmacy.Desktop.exe. There is nothing to install and no administrator rights are needed.

The first run creates the database under your own user folder
(%LOCALAPPDATA%\PharmacyManagementSystem), asks you for the administrator password, and then opens the
program. Every run after that starts the database with the program and stops it when the program closes.

The pgsql folder holds the database engine the program uses. Keep it next to the exe.
'@ | Set-Content -Path (Join-Path $Output 'README.txt') -Encoding UTF8

$exeSize = [math]::Round((Get-Item $exe).Length / 1MB, 1)
$pgSize = [math]::Round(((Get-ChildItem $pgsql -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)
$totalSize = [math]::Round(((Get-ChildItem $Output -Recurse -File | Measure-Object Length -Sum).Sum) / 1MB, 1)

Write-Host ''
Write-Host "portable folder: $Output"
Write-Host "  program:  $exeSize MB (one file, self-contained)"
Write-Host "  engine:   $pgSize MB (pgsql\bin, pgsql\lib, pgsql\share)"
Write-Host "  total:    $totalSize MB"
