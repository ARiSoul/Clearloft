<#
.SYNOPSIS
    Builds the Clearloft installer with Velopack: Setup.exe, a portable zip, and update packages.

.DESCRIPTION
    Publishes the app (self-contained), then packs it with vpk. The output goes to
    artifacts\releases. The GitHub release workflow runs this same script.

.EXAMPLE
    .\build-installer.ps1 -Version 0.1.0
    .\build-installer.ps1 -Version 0.2.0 -Runtime win-arm64 -SkipTests
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')]
    [string] $Version,

    [ValidateSet('win-x64', 'win-arm64')]
    [string] $Runtime = 'win-x64',

    [switch] $SkipTests,

    # Markdown notes for this version. By default, its section of CHANGELOG.md when there is one.
    [string] $ReleaseNotes
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\Clearloft.App\Clearloft.App.csproj'
$agentProject = Join-Path $root 'src\Clearloft.Agent\Clearloft.Agent.csproj'
$publishDir = Join-Path $root "artifacts\publish\$Runtime"
$releasesDir = Join-Path $root 'artifacts\releases'
$platform = if ($Runtime -eq 'win-arm64') { 'ARM64' } else { 'x64' }

function Invoke-Step([string] $Title, [scriptblock] $Action) {
    Write-Host "==> $Title" -ForegroundColor Cyan
    & $Action
    if ($LASTEXITCODE -ne 0) {
        throw "$Title failed (exit code $LASTEXITCODE)."
    }
}

Push-Location $root
try {
    Invoke-Step 'Restore tools' { dotnet tool restore }

    if (-not $SkipTests) {
        Invoke-Step 'Run tests' { dotnet test --solution Clearloft.slnx --configuration Release }
    }

    if (-not $ReleaseNotes) {
        $candidate = Join-Path $root "artifacts/release-notes-$Version.md"
        try {
            & (Join-Path $root 'tools/release/Get-ReleaseNotes.ps1') -Version $Version -Output $candidate
            $ReleaseNotes = $candidate
        }
        catch {
            Write-Host "No release notes: $($_.Exception.Message)" -ForegroundColor Yellow
        }
    }

    if (Test-Path $publishDir) {
        Remove-Item $publishDir -Recurse -Force
    }

    Invoke-Step "Publish $Version ($Runtime)" {
        dotnet publish $project `
            --configuration Release `
            --runtime $Runtime `
            --self-contained `
            --output $publishDir `
            -p:Platform=$platform `
            -p:Version=$Version
    }

    # The tray agent goes in the same folder, so that the package carries Clearloft.Agent.exe.
    Invoke-Step "Publish the agent ($Runtime)" {
        dotnet publish $agentProject `
            --configuration Release `
            --runtime $Runtime `
            -p:PublishAot=true `
            -p:Version=$Version `
            --output $publishDir
    }

    $notesArguments = if ($ReleaseNotes) { @('--releaseNotes', $ReleaseNotes) } else { @() }

    Invoke-Step 'Pack with Velopack' {
        dotnet vpk pack @notesArguments `
            --packId Clearloft `
            --packVersion $Version `
            --packDir $publishDir `
            --mainExe Clearloft.exe `
            --packTitle Clearloft `
            --packAuthors ARiSoul `
            --icon (Join-Path $root 'src\Clearloft.App\Assets\Clearloft.ico') `
            --runtime $Runtime `
            --outputDir $releasesDir
    }

    Write-Host ''
    Write-Host "Installer ready in $releasesDir" -ForegroundColor Green
    Get-ChildItem $releasesDir -File | Sort-Object Name | Format-Table Name, @{ n = 'Size (MB)'; e = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
}
finally {
    Pop-Location
}
