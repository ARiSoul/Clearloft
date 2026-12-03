<#
.SYNOPSIS
    Captures the README screenshots: opens Clearloft in English on the demo folder, goes through
    the tabs with UI Automation, and saves one PNG per tab in docs\screenshots.

.DESCRIPTION
    Run New-DemoTree.ps1 first. The Clearloft window stays on top of other windows while the
    script runs (about 25 seconds). The saved language choice is not changed.

    The last image (memory.png) shows the apps that run on this computer, not the demo folder.
    Check it before you publish it. The startup list is not captured: it can show your user
    name. Close any open Clearloft window first: Clearloft opens one window only.

.EXAMPLE
    .\tools\screenshots\New-DemoTree.ps1
    .\tools\screenshots\Capture-Screenshots.ps1
    .\tools\screenshots\New-DemoTree.ps1 -Remove
#>
[CmdletBinding()]
param(
    [string] $DemoPath = 'C:\Clearloft Demo',
    [string] $Output = (Join-Path $PSScriptRoot '..\..\docs\screenshots'),
    [int] $Width = 1400,
    [int] $Height = 880,
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$repository = Resolve-Path (Join-Path $PSScriptRoot '..\..')

if (-not (Test-Path $DemoPath)) {
    throw "The demo folder $DemoPath does not exist. Run New-DemoTree.ps1 first."
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class ScreenshotNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out RECT rect, int size);

    // The visible window, without the invisible resize border and shadow.
    public static void Capture(IntPtr window, string path)
    {
        RECT r;
        DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out r, Marshal.SizeOf(typeof(RECT)));
        int width = r.Right - r.Left;
        int height = r.Bottom - r.Top;
        using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(r.Left, r.Top, 0, 0, new Size(width, height));
            bitmap.Save(path, ImageFormat.Png);
        }
    }
}
'@

[ScreenshotNative]::SetProcessDpiAwarenessContext([IntPtr](-4)) | Out-Null # per-monitor v2: real pixels

$UIA = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]

function Find-Named($root, [string] $name) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($UIA::NameProperty, $name)
    for ($try = 0; $try -lt 20; $try++) {
        $element = $root.FindFirst($Scope::Descendants, $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 250
    }
    throw "No element named '$name'."
}

function Select-Tab($root, [string] $name) {
    $tab = Find-Named $root $name
    $tab.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    Start-Sleep -Milliseconds 900
}

function Invoke-Named($root, [string] $name) {
    (Find-Named $root $name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 500
}

# Expands a folder row of the tree: its chevron is the first button in the same list item.
function Expand-Row($root, [string] $name) {
    $text = Find-Named $root $name
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $item = $text
    while ($item -and $item.Current.ControlType -ne [System.Windows.Automation.ControlType]::ListItem) {
        $item = $walker.GetParent($item)
    }

    $buttonCondition = New-Object System.Windows.Automation.PropertyCondition($UIA::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $item.FindFirst($Scope::Descendants, $buttonCondition).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Start-Sleep -Milliseconds 400
}

if (-not $NoBuild) {
    Write-Host 'Building Clearloft (Release)...'
    dotnet build (Join-Path $repository 'src\Clearloft.App\Clearloft.App.csproj') --configuration Release --nologo --verbosity quiet
    if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
}

$exe = Get-ChildItem (Join-Path $repository 'src\Clearloft.App\bin') -Recurse -Filter Clearloft.exe |
    Where-Object { $_.FullName -like '*\Release\*' } |
    Sort-Object LastWriteTime -Descending |
    Select-Object -First 1
if (-not $exe) { throw 'Clearloft.exe (Release) was not found.' }

New-Item -ItemType Directory -Force $Output | Out-Null
$process = Start-Process $exe.FullName -ArgumentList '--language', 'en', '--culture', 'en-US', '--scan', "`"$DemoPath`"" -PassThru

try {
    for ($try = 0; $try -lt 60 -and $process.MainWindowHandle -eq 0; $try++) {
        Start-Sleep -Milliseconds 250
        $process.Refresh()
    }
    $window = $process.MainWindowHandle
    if ($window -eq 0) { throw 'The Clearloft window did not open.' }

    # The same size in pixels at any display scale, on top while the script runs.
    $scale = [ScreenshotNative]::GetDpiForWindow($window) / 96.0
    [ScreenshotNative]::SetWindowPos($window, [IntPtr](-1), 40, 40, [int]($Width * $scale), [int]($Height * $scale), 0x40) | Out-Null
    Start-Sleep -Seconds 4 # the scan of the demo folder, and the layout

    $root = $UIA::FromHandle($window)

    Expand-Row $root 'Projects'
    Expand-Row $root 'web-store'
    [ScreenshotNative]::Capture($window, (Join-Path $Output 'folders.png'))

    Select-Tab $root 'Map'
    Start-Sleep -Milliseconds 600
    [ScreenshotNative]::Capture($window, (Join-Path $Output 'map.png'))

    Select-Tab $root 'Largest files'
    [ScreenshotNative]::Capture($window, (Join-Path $Output 'largest-files.png'))

    Select-Tab $root 'Cleanup'
    $expandable = New-Object System.Windows.Automation.PropertyCondition($UIA::IsExpandCollapsePatternAvailableProperty, $true)
    $groups = $root.FindAll($Scope::Descendants, $expandable)
    foreach ($index in 0..([Math]::Min(1, $groups.Count - 1))) {
        $groups[$index].GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
    }
    Start-Sleep -Milliseconds 600
    Invoke-Named $root 'Select safe items'
    [ScreenshotNative]::Capture($window, (Join-Path $Output 'cleanup.png'))

    # The Memory view shows the apps of this computer, not the demo folder: check the images before you publish them.
    # Trends and the startup list need the helper in the notification area to be running.
    Select-Tab $root 'Memory'
    Start-Sleep -Seconds 3 # the first samples
    [ScreenshotNative]::Capture($window, (Join-Path $Output 'memory.png'))

    Write-Host "Saved the screenshots in $(Resolve-Path $Output)"
}
finally {
    if (-not $process.HasExited) {
        $process.CloseMainWindow() | Out-Null
        if (-not $process.WaitForExit(5000)) { $process.Kill() }
    }
}
