<#
.SYNOPSIS
    Builds the latest Clearloft (only what changed) and starts it.

.EXAMPLE
    .\run.ps1                 # build and start
    .\run.ps1 -NoBuild        # start the last build
    .\run.ps1 -Admin          # start as administrator
    .\run.ps1 -Scan C:\       # start and scan a folder
    .\run.ps1 -Configuration Debug
#>
[CmdletBinding()]
param(
    [switch] $NoBuild,
    [switch] $Admin,
    [string] $Scan,
    [ValidateSet('Debug', 'Release')]
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\Clearloft.App\Clearloft.App.csproj'
$binFolder = Join-Path $PSScriptRoot 'src\Clearloft.App\bin'

if (-not $NoBuild) {
    Write-Host "Building Clearloft ($Configuration)..." -ForegroundColor Cyan
    dotnet build $project --configuration $Configuration --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) {
        throw 'The build failed. See the errors above.'
    }
}

# The output folder depends on how the app was built (with or without a platform), so take the newest.
$exe = Get-ChildItem $binFolder -Recurse -Filter 'Clearloft.exe' -ErrorAction SilentlyContinue |
    Where-Object { $_.FullName -like "*\$Configuration\*" } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1

if (-not $exe) {
    throw "Clearloft.exe ($Configuration) was not found. Run the script without -NoBuild first."
}

$start = @{ FilePath = $exe.FullName }
if ($Scan) {
    # A trailing backslash before a closing quote escapes the quote, so "C:\" becomes "C:\.".
    $folder = (Resolve-Path $Scan).Path.TrimEnd('\')
    if ($folder.EndsWith(':')) { $folder += '\.' }
    $start.ArgumentList = @('--scan', "`"$folder`"")
}
if ($Admin) {
    $start.Verb = 'RunAs'
}

Start-Process @start
Write-Host "Clearloft started: $($exe.FullName)" -ForegroundColor Green
