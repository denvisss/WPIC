param([string]$Exe = '')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public class LiveShot {
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, uint x, uint y, uint d, UIntPtr e);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    public static void Click(int x, int y) {
        SetCursorPos(x, y);
        mouse_event(2, 0, 0, 0, UIntPtr.Zero);
        mouse_event(4, 0, 0, 0, UIntPtr.Zero);
    }
}
'@
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$exe = if ($Exe) { $Exe } else { Join-Path $root 'src\WPIC\bin\Debug\net8.0-windows\WindowsPostInstallClient.exe' }
$proc = Start-Process $exe -PassThru
Start-Sleep -Seconds 6
$win = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
    [System.Windows.Automation.TreeScope]::Children,
    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)))
if ($win -eq $null) { throw 'main window not found' }

function Shot($name) {
    $h = New-Object System.IntPtr $win.Current.NativeWindowHandle
    $r = New-Object LiveShot+RECT
    [LiveShot]::GetWindowRect($h, [ref]$r) | Out-Null
    $w = $r.R - $r.L; $ht = $r.B - $r.T
    $bmp = New-Object System.Drawing.Bitmap $w, $ht
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($r.L, $r.T, 0, 0, (New-Object System.Drawing.Size $w, $ht))
    $bmp.Save((Join-Path $PSScriptRoot $name))
    $g.Dispose(); $bmp.Dispose()
}

function ById($id) {
    $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)))
}

Shot 'live-main.png'

$tabs = ById 'MainTabs'
$items = $tabs.FindAll([System.Windows.Automation.TreeScope]::Children,
    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem)))
Write-Output ("MAIN TABS: " + $items.Count)
$sel = $items[3].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
$sel.Select()
Start-Sleep -Seconds 8
$status = ById 'TxtOfflineStatus'
Write-Output ("OFFLINE STATUS: " + $status.Current.Name)
$pack = ById 'TxtPackStatus'
Write-Output ("PACK STATUS: " + $pack.Current.Name)
Shot 'live-drivers.png'

$hwnd = New-Object System.IntPtr $win.Current.NativeWindowHandle
$rect = New-Object LiveShot+RECT
[LiveShot]::GetWindowRect($hwnd, [ref]$rect) | Out-Null
[LiveShot]::Click($rect.L + 30, $rect.T + 713)
Start-Sleep -Seconds 1
Shot 'live-log.png'
$btn = ById 'BtnOpenLog'
Write-Output ("LOG BUTTON: " + $btn.Current.Name)
$inv = $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)
$inv.Invoke()
Start-Sleep -Seconds 3
$explorerWins = [System.Windows.Automation.AutomationElement]::RootElement.FindAll(
    [System.Windows.Automation.TreeScope]::Children,
    (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)))
$opened = $false
foreach ($w in $explorerWins) {
    if ($w.Current.Name -like '*logs*') {
        $opened = $true
        $wp = $w.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
        $wp.Close()
    }
}
Write-Output ("LOG FOLDER OPENED: " + $opened)

$tweaksSel = $items[2].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
$tweaksSel.Select()
Start-Sleep -Seconds 3
Shot 'live-tweaks.png'

$wpMain = $win.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
$wpMain.Close()
Start-Sleep -Seconds 2
if (-not $proc.HasExited) { $proc.Kill() }
Write-Output 'LIVE CHECK DONE'