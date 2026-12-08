param(
    [string]$ProcessName = 'LvdaoTool',
    [string]$OutputPath = 'artifacts/workbench.png',
    [switch]$PrintWindow
)

Add-Type -AssemblyName System.Drawing
Add-Type @"
using System;
using System.Runtime.InteropServices;
public static class Win32Capture {
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left; public int Top; public int Right; public int Bottom; }
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);
}
"@

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$processes = Get-Process -Name $ProcessName -ErrorAction Stop
$handle = [IntPtr]::Zero
$bestArea = 0
foreach ($process in $processes) {
    $root = [System.Windows.Automation.AutomationElement]::RootElement
    $condition = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $windows = $root.FindAll([System.Windows.Automation.TreeScope]::Children, $condition)
    for ($i = 0; $i -lt $windows.Count; $i++) {
        $candidate = $windows.Item($i)
        $rect = $candidate.Current.BoundingRectangle
        $area = $rect.Width * $rect.Height
        if ($area -gt $bestArea -and $candidate.Current.NativeWindowHandle -ne 0) {
            $bestArea = $area
            $handle = [IntPtr]$candidate.Current.NativeWindowHandle
        }
    }
}
if ($handle -eq [IntPtr]::Zero) {
    throw "No visible window for process $ProcessName"
}
[Win32Capture]::ShowWindow($handle, 9) | Out-Null
[Win32Capture]::SetForegroundWindow($handle) | Out-Null
Start-Sleep -Milliseconds 600

$rect = New-Object Win32Capture+RECT
[Win32Capture]::GetWindowRect($handle, [ref]$rect) | Out-Null
$width = $rect.Right - $rect.Left
$height = $rect.Bottom - $rect.Top

$bitmap = New-Object System.Drawing.Bitmap($width, $height)
$graphics = [System.Drawing.Graphics]::FromImage($bitmap)
if ($PrintWindow) {
    $hdc = $graphics.GetHdc()
    try {
        [Win32Capture]::PrintWindow($handle, $hdc, 2) | Out-Null
    }
    finally {
        $graphics.ReleaseHdc($hdc)
    }
}
else {
    $graphics.CopyFromScreen($rect.Left, $rect.Top, 0, 0, $bitmap.Size)
}

$dir = Split-Path -Parent $OutputPath
if ($dir) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
$bitmap.Save((Resolve-Path -LiteralPath (Split-Path -Parent $OutputPath)).Path + '\' + (Split-Path -Leaf $OutputPath),
    [System.Drawing.Imaging.ImageFormat]::Png)
$graphics.Dispose()
$bitmap.Dispose()

Write-Output "$OutputPath ${width}x${height}"
