<#
.SYNOPSIS
    Creates a folder of made-up data for the README screenshots, so no real folder names or paths
    appear in public images.

.DESCRIPTION
    Files are created with their full size on disk (not sparse), about 850 MB in total, so the
    sizes in Clearloft look real. Project folders include the files the cleanup rules look for
    (package.json, *.csproj, Cargo.toml), so the Cleanup tab has suggestions to show.
    Remove the folder afterwards with -Remove.

.EXAMPLE
    .\tools\screenshots\New-DemoTree.ps1
    .\tools\screenshots\New-DemoTree.ps1 -Remove
#>
[CmdletBinding()]
param(
    [string] $Path = 'C:\Clearloft Demo',
    [switch] $Remove
)

$ErrorActionPreference = 'Stop'

if ($Remove) {
    if (Test-Path $Path) {
        Remove-Item $Path -Recurse -Force
        Write-Host "Removed $Path"
    }
    return
}

if (Test-Path $Path) {
    throw "$Path already exists. Remove it first with -Remove."
}

$random = [System.Random]::new(2026) # same tree every time
$MB = 1MB

function New-DemoFile([string] $relative, [long] $bytes) {
    $full = Join-Path $Path $relative
    [System.IO.Directory]::CreateDirectory([System.IO.Path]::GetDirectoryName($full)) | Out-Null
    $stream = [System.IO.File]::Create($full)
    try { $stream.SetLength($bytes) } finally { $stream.Dispose() }
}

# Many files, like a photo album or a build folder. $names is a format: {0} the index, {1} the extension.
function New-DemoFiles([string] $folder, [int] $count, [long] $totalBytes, [string[]] $extensions, [string] $names = 'file{0:D3}{1}') {
    for ($i = 0; $i -lt $count; $i++) {
        $extension = $extensions[$i % $extensions.Count]
        $size = [long]($totalBytes / $count * (0.5 + $random.NextDouble()))
        New-DemoFile (Join-Path $folder ($names -f ($i + 1), $extension)) $size
    }
}

# --- Projects: what the cleanup rules find -----------------------------------------------
New-DemoFile 'Projects\web-store\package.json' 2KB
New-DemoFile 'Projects\web-store\package-lock.json' 400KB
New-DemoFiles 'Projects\web-store\src\components' 40 (3 * $MB) @('.tsx', '.ts', '.css') 'Component{0:D2}{1}'
foreach ($package in @(
        @('next', 38), @('typescript', 22), @('@babel\core', 9), @('webpack', 8), @('react-dom', 6),
        @('lodash', 4), @('eslint', 5), @('@types\node', 3), @('esbuild', 9), @('sharp', 12))) {
    New-DemoFiles "Projects\web-store\node_modules\$($package[0])" 25 ($package[1] * $MB) @('.js', '.json', '.d.ts', '.map')
}
New-DemoFiles 'Projects\web-store\dist' 12 (6 * $MB) @('.js', '.css', '.html') 'bundle-{0:D2}{1}'

New-DemoFile 'Projects\inventory-api\Inventory.Api.csproj' 3KB
New-DemoFiles 'Projects\inventory-api\src' 30 (1 * $MB) @('.cs') 'Service{0:D2}{1}'
New-DemoFiles 'Projects\inventory-api\bin\Debug\net11.0' 45 (34 * $MB) @('.dll', '.pdb', '.json') 'Inventory.Module{0:D2}{1}'
New-DemoFiles 'Projects\inventory-api\obj\Debug\net11.0' 30 (16 * $MB) @('.cache', '.dll', '.json') 'Inventory.Api.{0:D2}{1}'

New-DemoFile 'Projects\game-engine\Cargo.toml' 2KB
New-DemoFiles 'Projects\game-engine\src' 20 (1 * $MB) @('.rs') 'module_{0:D2}{1}'
New-DemoFiles 'Projects\game-engine\target\debug\deps' 60 (58 * $MB) @('.rlib', '.rmeta', '.d') 'libcrate_{0:D2}{1}'

New-DemoFile 'Projects\data-tools\pyproject.toml' 2KB
New-DemoFiles 'Projects\data-tools\notebooks' 8 (4 * $MB) @('.ipynb') 'Analysis {0:D2}{1}'
New-DemoFiles 'Projects\data-tools\data_tools\__pycache__' 12 (2 * $MB) @('.pyc') 'module_{0:D2}.cpython-313{1}'

# --- Personal files -------------------------------------------------------------------------
New-DemoFiles 'Photos\2024\Summer trip' 40 (46 * $MB) @('.jpg') 'IMG_{0:D4}{1}'
New-DemoFiles 'Photos\2024\Family' 25 (28 * $MB) @('.jpg', '.heic') 'IMG_{0:D4}{1}'
New-DemoFiles 'Photos\2025\Wedding' 60 (62 * $MB) @('.jpg', '.cr3') 'DSC_{0:D4}{1}'
New-DemoFiles 'Photos\2025\Birthday' 18 (19 * $MB) @('.jpg') 'IMG_{0:D4}{1}'

New-DemoFile 'Videos\Holiday 2025.mp4' (84 * $MB)
New-DemoFile 'Videos\Drone footage.mov' (57 * $MB)
New-DemoFiles 'Videos\Screen recordings' 6 (24 * $MB) @('.mp4') 'Screen recording {0:D3}{1}'

New-DemoFiles 'Music\Albums' 40 (31 * $MB) @('.flac', '.mp3') 'Track {0:D2}{1}'
New-DemoFiles 'Music\Podcasts' 10 (12 * $MB) @('.mp3') 'Episode {0:D3}{1}'

New-DemoFiles 'Games\Indie collection' 20 (66 * $MB) @('.pak', '.exe', '.dll') 'game-content-{0:D2}{1}'
New-DemoFiles 'Games\Saves' 15 (3 * $MB) @('.sav') 'slot{0:D2}{1}'

New-DemoFiles 'Documents\Invoices' 30 (4 * $MB) @('.pdf') 'Invoice 2025-{0:D3}{1}'
New-DemoFiles 'Documents\Manuals' 12 (9 * $MB) @('.pdf') 'Manual {0:D2}{1}'
New-DemoFile 'Documents\Thesis.docx' (6 * $MB)

New-DemoFile 'Downloads\tool-setup-2.4.exe' (38 * $MB)
New-DemoFile 'Downloads\sample-data.zip' (26 * $MB)
New-DemoFile 'Backups\phone-backup-2025.zip' (92 * $MB)

$total = (Get-ChildItem $Path -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Created {0} ({1:N0} MB)" -f $Path, ($total / 1MB))
