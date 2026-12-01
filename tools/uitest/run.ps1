param([int]$AppPid, [long]$MainHandle, [string]$Template, [string]$Set, [string]$Out, [switch]$SkipOptions, [switch]$Resume, [string]$Root = $PSScriptRoot)
# Drives one "Generate PDF" run of the unpackaged test build: picks the files, starts the run, answers the review and layout windows.
Add-Type -TypeDefinition ([IO.File]::ReadAllText("$Root\dlg.cs"))
$ui = [scriptblock]::Create([IO.File]::ReadAllText("$Root\ui.ps1"))
$main = [IntPtr]$MainHandle
$title = 'Mbroh Drawing Index Creator'
function Pick($button, $path) {
  [void](& $ui -AppPid $AppPid -Action click -Arg1 $title -Arg2 $button)
  for ($i = 0; $i -lt 30 -and [Dlg]::OwnedBy($main).Count -eq 0; $i++) { Start-Sleep -Milliseconds 500 }
  $d = [Dlg]::OwnedBy($main) | Select-Object -First 1; if (-not $d) { "no dialog for $button"; return }
  Start-Sleep -Milliseconds 800; [void][Dlg]::Accept($d, $path)
  for ($i = 0; $i -lt 30 -and [Dlg]::OwnedBy($main).Count -gt 0; $i++) { Start-Sleep -Milliseconds 500 }
}
function HasWindow($name) { ((& $ui -AppPid $AppPid -Action windows) -join ';') -match [regex]::Escape($name) }
if ($Template) { Pick 'Browse...#1' $Template }
if ($Set) { Pick 'Browse...#2' $Set }
if (-not $SkipOptions) {
  [void](& $ui -AppPid $AppPid -Action toggle -Arg1 $title -Arg2 'Include all sheets in output')
  [void](& $ui -AppPid $AppPid -Action toggle -Arg1 $title -Arg2 'Make drawing numbers clickable links to sheets')
}
if (-not $Resume) { Remove-Item $Out -ErrorAction SilentlyContinue; Pick 'Generate PDF' $Out }
$sw = [Diagnostics.Stopwatch]::StartNew()
$done = $false
$written = 0
for ($i = 0; $i -lt 600 -and -not $done; $i++) {
  Start-Sleep -Milliseconds 500
  if (HasWindow 'Review discipline headings') { "review window at $([int]$sw.Elapsed.TotalSeconds) s"; [void](& $ui -AppPid $AppPid -Action click -Arg1 'Review discipline headings' -Arg2 'Create the index'); Start-Sleep -Seconds 1; continue }
  if (HasWindow 'Index sheet layout') {
    "layout window at $([int]$sw.Elapsed.TotalSeconds) s"; Start-Sleep -Seconds 4
    (& $ui -AppPid $AppPid -Action texts -Arg1 'Index sheet layout') | Where-Object { $_ -match 'entries on|could not' } | ForEach-Object { '  ' + $_.Substring(0, [Math]::Min(200, $_.Length)) }
    [void](& $ui -AppPid $AppPid -Action click -Arg1 'Index sheet layout' -Arg2 'Use this layout'); Start-Sleep -Seconds 1; continue
  }
  if (((& $ui -AppPid $AppPid -Action buttons -Arg1 $title) -join ';') -match '(^|;)OK(;|$)') {
    "finished at $([int]$sw.Elapsed.TotalSeconds) s"
    (& $ui -AppPid $AppPid -Action texts -Arg1 $title) | Where-Object { $_ -match 'OCR|confidence|Failed|could not|error' } | Select-Object -First 4 | ForEach-Object { '  ' + $_.Substring(0, [Math]::Min(220, $_.Length)) }
    [void](& $ui -AppPid $AppPid -Action click -Arg1 $title -Arg2 'OK')
    $done = $true
  }
  # No message at the end (nothing to report): the run is over once the result has been there for a few seconds.
  if ((Get-Item $Out -ErrorAction SilentlyContinue).Length -gt 0) { $written++; if ($written -ge 8) { "finished at about $([int]$sw.Elapsed.TotalSeconds) s (no message)"; $done = $true } } else { $written = 0 }
}
"output: $((Get-Item $Out -ErrorAction SilentlyContinue).Length) bytes; app alive: $(-not (Get-Process -Id $AppPid).HasExited)"
