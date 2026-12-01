# Driving the real window without a person

The program is an MSIX package and does not start from its build folder, and a locked or remote session cannot be screenshotted. These
scripts get round both: they run an unpackaged test build and operate its windows through UI Automation and plain window messages, so a
whole "Generate PDF" run (file pickers, review window, layout window, final message) can be checked unattended. They read text and
values from the windows; they do not take pictures.

## 1. Build the test copy

```powershell
cd <repo>\Revu\AutoDIS
dotnet build MbrohDrawingIndexCreator.csproj -c Release -p:Platform=x64 -p:WindowsPackageType=None "-p:OutDir=$env:TEMP\autodis_unpkg_fd\"
```

- Use this framework-dependent form. With `-p:WindowsAppSDKSelfContained=true` the build also starts, but Windows App SDK then brings its
  own older `onnxruntime.dll` under `runtimes\win-x64\native`, the line reader fails to load ("does not support API version ...") and the
  run silently falls back to Tesseract.
- The copy keeps its `settings.txt` and `export_log.txt` in its own folder, so the installed program's settings are not touched.
- Rebuild the normal configuration afterwards (`dotnet build MbrohDrawingIndexCreator.csproj -c Release -p:Platform=x64`) if the normal
  output folder is needed; the test copy lives in its own folder and does not disturb it.

## 2. Start it and run

Script files cannot be run directly on this machine (Cylance), so they are loaded as text:

```powershell
$env:AUTODIS_NO_OPEN = '1'      # the finished PDF is not opened in the PDF program
$p = Start-Process "$env:TEMP\autodis_unpkg_fd\MbrohDrawingIndexCreator.exe" -PassThru; Start-Sleep 8; $p.Refresh()
$t = '<repo>\Revu\AutoDIS\tools\uitest'
& ([scriptblock]::Create([IO.File]::ReadAllText("$t\run.ps1"))) -Root $t -AppPid $p.Id -MainHandle $p.MainWindowHandle `
    -Template C:\path\template.pdf -Set C:\path\set.pdf -Out C:\path\result.pdf
```

`run.ps1` prints when the review and layout windows appeared and what the final message said; the details are in `export_log.txt` beside
the test copy. `-SkipOptions` leaves the check boxes as they are (they are toggled, not set); `-Resume` only watches a run already started.
Stop the program afterwards with `Stop-Process -Id <pid>`.

`ui.ps1` is the toolbox behind it (`-Action windows | click | toggle | texts | buttons`), `dlg.cs` types into the file pickers (they
belong to another process, `PickerHost`, and only answer to window messages).

## 3. Index sheets without any window

`MbrohDrawingIndexCreator.exe --index-selftest <template.pdf> <output.pdf> <report.txt> [rows=N] [Index.Key=value ...]` writes the index
sheets for sample entries and a picture of the first sheet (`.bmp` beside the output), and reports page and markup counts. With
`blank=2448,1584 fields=x1,y1,x2,y2;x1,y1,x2,y2;x1,y1,x2,y2 savetemplate=<path>` it first makes a simple template (border, title block
strip, the three fields: number; discipline; title), which is handy when no real template is at hand. It needs either the test copy
above or a normal build made with `-p:WindowsAppSdkDeploymentManagerInitialize=false`.