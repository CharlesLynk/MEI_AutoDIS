# AutoDIS

Workspace rules: `..\CNL_Arsenal\AGENTS.md` (Claude Code loads them through `..\CLAUDE.md`; in other tools read that file).
The same source is in `CNL_Arsenal\Revu\AutoDIS`; keep the two in step.

AutoDIS ("Mbroh Drawing Index Creator") is a WinUI 3 desktop app on .NET 10 (x64 only, MSIX). It reads a set of
engineering drawing sheets (one combined PDF or a folder of single-sheet PDFs), finds each sheet's number,
discipline and title, and writes a drawing index PDF (or CSV) with links and bookmarks. Dated state and next
steps are in `HANDOFF.md`. Where this file and the code disagree, the code is right.

## Commands

```
dotnet build MbrohDrawingIndexCreator.csproj -c Release -p:Platform=x64
cd tests\AutoDIS.Tests; dotnet test
.\scripts\Build-And-Install.ps1 -Diagnostics    # or -NoDiagnostics, -SkipInstall, -SelfSign, -OcrSelfTest
dotnet msbuild .\MbrohDrawingIndexCreator.csproj -t:FetchOcrModels   # warm the OCR model cache, no compile
```

- Run the scripts in place (`& .\scripts\Name.ps1 -Arg value`). Close the app before a reinstall; the script
  uninstalls first, then builds, signs, checks the package for the OCR files and installs.
- `-OcrSelfTest` runs `--ocr-selftest` inside the installed package. Use it after changing packages, native
  libraries or OCR models. It is off by default at the user's wish.
- Self-tests need no window: `--index-selftest`, `--render-selftest`, `--ocr-selftest` (see
  `tools\uitest\README.md`). `Program.cs` also has `--render-helper` (the helper process).
- `tools\bench\setbench` reads a set with the app's own `SheetReader` and `FieldRelocation` and scores it
  against hand-read sheets (`tools\bench\README.md`). Use it to confirm a change keeps results, not to race
  settings. Its input is client drawings under `%TEMP%\bachdata` and `%TEMP%\gt`; never commit them.
- `tools\uitest` is an unpackaged copy of the app plus scripts that drive its windows for whole runs with nobody
  at the machine. `AUTODIS_NO_OPEN=1` keeps the finished PDF from opening.
- `tools\` and `tests\` are excluded from the app project; the bench tools build as separate projects.
- The first build downloads the OCR models and checks their SHA-256 (`OcrModels.targets`). To change a model,
  update its URL and hash there.
- Build output goes to `%LOCALAPPDATA%\My_Scripts_Apps\AutoDIS\build\<checkout-key>\`; the OCR cache is
  `%LOCALAPPDATA%\My_Scripts_Apps\AutoDIS\ocr` (base overridable by `MY_SCRIPTS_APPS_HOME`). `dotnet clean`
  leaves the cache alone. To prune it, close builds and delete SHA-256 subfolders; the next build restores them.
- This repository has no CI workflow. The copy in `CNL_Arsenal` has `.github\workflows\autodis.yml`, run only by
  manual `workflow_dispatch`. If a run fails, read the first error in the "Build app" log.
- Logs: `export_log.txt` and `settings.txt` in
  `%LOCALAPPDATA%\Packages\d2bbdbd4-3016-443a-9f1f-e2344ac6a034_xry88mdh4qywy\LocalState\`. Diagnostics go to
  `%TEMP%\AutoDIS\diagnostics\` while the marker file `%TEMP%\AutoDIS\diagnostics.on` exists.

## Rules

- The signing key and its password stay out of the repository and out of chat. Notes on the certificate are in
  `reference\AGENTS-history-to-2026-11-30.md`, section 8. Do not read key files.
- No new NuGet packages without the user's approval; a bad package set breaks the install (see Traps).
- Changes must not be tuned to one set (the Bachman set is the only one tested). Logic and word lists follow
  general drawing practice. A repair may change read text only on strong, local evidence; otherwise keep the
  text and flag it.
- Run tests and the bench to answer a specific question or confirm a change. Do not race models, thread counts
  or resolutions against each other; the user measures performance.
- Delete `tests\AutoDIS.Tests\TestResults` after a test run.
- Diagnostics stay toggleable and tagged `// DIAG`. OCR engines load at the start of a run, not lazily.
- Pop-ups are real windows (`ShowPopupWindowAsync`), no wider than the screen, with no horizontal scroll bar.
- PowerShell 5.1 `Get-Content` and `Set-Content` damage UTF-8 files without a byte order mark. Read and write
  source with `[IO.File]::ReadAllText` / `WriteAllText` and `New-Object System.Text.UTF8Encoding($false)`.
  Never name a PowerShell function `R` (it is an alias for `Invoke-History`).
- Product goals the user set: performance for the end user first; index entries are editable text in the PDF and
  the orange "check this" highlight is removable; a simple window sets the index layout; loading must not be
  slowed by heavy drawing content (only the lettering near the template fields matters); when an entry is not in
  its template box, search outward from the box, for level and upright title blocks.

## How a set is read

The user supplies a template: a one-page PDF of the border and title block with form fields `SheetID`,
`SheetDisc`, `SheetTitle` (optionally `SheetNumber`) drawn over where those entries stand on the sheets. Sheets
may be stored turned, title blocks may run level or upright, and entries may be missing or out of place.
Index sheets are written on copies of the template page. Coordinates are points of the page as displayed, from
its bottom-left corner.

- `SheetReader.Read` takes each field from the first step that gives a plausible entry: text layer in the box;
  OCR of the box (PDFium draws only that region, so heavy content elsewhere costs nothing); text layer around
  the box; OCR around the box. The last step waits until the set has been looked at as a whole.
- Captions, dates and scales are not entries (`TitleBlockTerms.cs`).
- Direction of lettering comes from the box shape, `TemplateFields.Upright`, `OrientationMemory` and
  relocation. The rotation stored on the template's form field is not used.
- `FieldRelocation.Run` runs after every sheet has had the first three steps. If a field is suspect on at
  least 15% of the sheets (and four or more), it finds where the field really stands, moves the boxes and
  rereads. The log tells the user "Consider moving the box in the template".
- Entries found by searching are marked. They never teach the set's vocabulary or number shapes; a searched
  title is always flagged; a searched number is flagged unless numbering or the set's shapes bear it out.
- OCR is the PP-OCR line model on ONNX Runtime; Tesseract is the fallback if it cannot load.

## Index sheet invariants

- Every cell is a `/FreeText` markup with `/F 4` (printable, not locked, not read-only), with `/DA`, `/DS`,
  `/RC` as Bluebeam writes them, and an appearance stream. Subject "Drawing Index", author "AutoDIS".
- An entry to check (orange) or not found (yellow) gets a `/Highlight` markup right after its text box, subject
  "Index Check", with the reason as its comment. Deleting it must leave the text box unchanged. Flagged entries
  are not set bold.
- The title-block stamps on index sheets (their own number and title) use the older `AddFreeTextAnnotation`
  and are locked.
- Layout settings are the `Index.*` lines of `settings.txt` (`IndexLayoutSettings`). `IndexLayout.Build` is
  pure; `IndexSheetWriter.cs` turns cells into PDF markups.
- The generated numbers of the cover and index sheets (`00-G-00`, `00-G-01`, or `G-01` with the check box)
  are specific to the firm, on purpose.

## General conventions

- `IdPattern` splits a sheet number into series and running number (the last run of up to six digits). A number
  with a letter suffix (`A-101A`) is kept as read and takes no part in sequences.
- `OcrTextCleanup.CleanSheetId` leaves the series as read. `IndexAnalyzer.ChooseReadings` picks an alternative
  reading of doubtful characters (5 for S, I for 1, O for 0) only when the set bears it out. Look-alike
  characters count as one shape (`LookAlike`); the set's shapes decide. With no text layer and no pattern to go
  by, the reading stays as read.
- Whether numbers use hyphens comes from the text layer, or else from what most readings show. The discipline
  of a series is learned from the set (`TailLetter`); there is no table of discipline letters.
- `dictionary\drawing-terms.txt` is the tracked term list. `tests\AutoDIS.Tests\GeneralConventionsTests.cs`
  pins these conventions. Older tests use Bachman readings as examples; they pin behaviour, they are not rules.

## Where things are

- Reading, without UI, shared by the app, tests and `setbench`: `PdfiumNative.cs` and `PdfiumPages.cs` (PDFium),
  `PageText.cs`, `TextLayer.cs`, `TextFieldFinder.cs`, `OcrSheetReader.cs`, `SheetReader.cs`,
  `FieldRelocation.cs`, `Ocr*.cs`, `ResourcePlan.cs`, and the helper processes `RenderProtocol.cs`,
  `RenderPool.cs`, `RenderHelper.cs` (one per worker, falling back to an in-process reader).
- Index sheets: `IndexLayout.cs`, `IndexSheetWriter.cs`, `MainWindow.IndexSheets.cs` (the layout window and
  `--index-selftest`).
- `MainWindow.xaml(.cs)` was recovered from a binary (about 4,200 lines, parameters named `P_0`...). Its logic
  is split into `MainWindow.SheetReading.cs`, `.Review.cs`, `.Popups.cs`. PdfPig is used there for the
  template only; PdfSharp writes the output.

## Traps

- Two ONNX Runtimes: Windows App SDK 2.x adds its own older `onnxruntime.dll` to the package under
  `runtimes\win-x64\native`. If it loads instead of ours, OCR fails with "does not support API version" and the
  run falls back to Tesseract, at twice the time and with many more flagged rows. The project drops those
  copies (`DropWindowsMlOnnxRuntime`) and `OnnxRuntimeLibrary.PreferOwn` names our library. Keep both when
  updating packages.
- The virus scanner may hold a just-written file ("user-mapped section open"). Don't write a file and
  overwrite it at once; the export retries and the layout picture saves under a new name.
- PDFium is not thread-safe. Everything goes through the `PdfiumPages` lock; parallelism comes from the
  helper processes. PDFium's letter angle is clockwise.
- The file pickers run in another process (`PickerHost`). UI Automation cannot operate them; window messages
  can (`tools\uitest\dlg.cs`).
- `MainWindow`'s static fields are used without a window (self-tests): nothing there may create a WinUI object
  when the class loads.
- An off template costs a second reading of the set (about twice the time). An upright title block with an off
  template is the slowest case.
