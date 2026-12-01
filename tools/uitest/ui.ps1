param([int]$AppPid, [string]$Action, [string]$Arg1 = '', [string]$Arg2 = '')
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$AE = [System.Windows.Automation.AutomationElement]; $TS = [System.Windows.Automation.TreeScope]; $CT = [System.Windows.Automation.ControlType]
if (-not ('UiWins' -as [type])) {
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices; using System.Text;
public static class UiWins {
  delegate bool EnumProc(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  public static List<string> Of(uint pid) { var r = new List<string>(); EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if ((pid == 0 || p == pid) && IsWindowVisible(h)) { var s = new StringBuilder(200); GetWindowText(h, s, 200); var c = new StringBuilder(200); GetClassName(h, c, 200); r.Add(h.ToInt64() + "|" + s + "|" + c); } return true; }, IntPtr.Zero); return r; }
}
'@
}
function Windows([uint32]$from = $AppPid) { [UiWins]::Of($from) | ForEach-Object { $p = $_.Split('|'); [pscustomobject]@{ Handle = [IntPtr][int64]$p[0]; Title = $p[1]; Class = $p[2] } } }
function Win([string]$title) { Windows | Where-Object { $_.Title -eq $title } | Select-Object -First 1 }
function ByName($root, [string]$name, $type = $null) {
  $c = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
  if ($type) { $c = New-Object System.Windows.Automation.AndCondition($c, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $type))) }
  $root.FindFirst($TS::Descendants, $c)
}
function Invoke($e) { $ip = $null; if ($e -and $e.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$ip)) { $ip.Invoke(); $true } else { $false } }
function Texts($root) { $root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Text))) | ForEach-Object { $_.Current.Name } | Where-Object { $_ } }
switch ($Action) {
  'windows' { Windows | ForEach-Object { "$($_.Handle)|$($_.Title)|$($_.Class)" } }
  'click' {
    # Arg1 = window title, Arg2 = button name ("#n" picks the n-th button with that name: "Browse...#2")
    $w = Win $Arg1; if (-not $w) { "no window '$Arg1'"; break }
    $root = $AE::FromHandle($w.Handle)
    $name = $Arg2; $index = 1
    if ($Arg2 -match '^(.*)#(\d+)$') { $name = $Matches[1]; $index = [int]$Matches[2] }
    $c = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
    $found = $root.FindAll($TS::Descendants, $c) | Where-Object { $_.Current.ControlType -eq $CT::Button -or $_.Current.ControlType -eq $CT::MenuItem }
    $e = @($found)[$index - 1]
    "click '$Arg2' in '$Arg1': $(Invoke $e)"
  }
  'toggle' {
    $w = Win $Arg1; $root = $AE::FromHandle($w.Handle); $e = ByName $root $Arg2
    $tp = $null; if ($e -and $e.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$tp)) { $tp.Toggle(); "toggled '$Arg2' -> $($tp.Current.ToggleState)" } else { "no toggle '$Arg2'" }
  }
  'filedialog' {
    # Arg1 = path to type, Arg2 = button (Open or Save)
    $d = Windows 0 | Where-Object { $_.Class -eq '#32770' -and $_.Title -match '^(Open|Save As)$' } | Select-Object -First 1
    if (-not $d) { "no file dialog"; break }
    $root = $AE::FromHandle($d.Handle)
    $edit = $root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Edit))) | Where-Object { $_.Current.Name -match 'File name' } | Select-Object -First 1
    $vp = $null; if ($edit -and $edit.TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$vp)) { $vp.SetValue($Arg1) } else { "no file name box"; break }
    Start-Sleep -Milliseconds 300
    $b = $root.FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Button))) | Where-Object { $_.Current.Name -eq $Arg2 -and $_.Current.AutomationId -eq '1' } | Select-Object -First 1
    if (-not $b) { $b = ByName $root $Arg2 $CT::Button }
    "dialog '$($d.Title)': typed path, pressed $Arg2 : $(Invoke $b)"
  }
  'texts' {
    $w = Win $Arg1; if (-not $w) { "no window '$Arg1'"; break }
    Texts ($AE::FromHandle($w.Handle)) | ForEach-Object { if ($_.Length -gt 400) { $_.Substring(0, 400) + '...' } else { $_ } }
  }
  'buttons' {
    $w = Win $Arg1; if (-not $w) { "no window '$Arg1'"; break }
    ($AE::FromHandle($w.Handle)).FindAll($TS::Descendants, (New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, $CT::Button))) | ForEach-Object { $_.Current.Name } | Where-Object { $_ } | Select-Object -Unique
  }
}
