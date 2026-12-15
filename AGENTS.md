# AGENTS.md: AutoDIS

Instructions for any AI agent working in this repository, in GitHub Copilot, Claude Code or any other tool. This file is the only place
rules live. `CLAUDE.md` and `.github/copilot-instructions.md` are pointers: they hold only tool mechanics (which models a tool may launch,
how instruction files load) and never a rule of their own.

It is also the lasting description of the program: purpose, working rules, files, how a set is read, index sheets, conventions, build
and the things that bite. Where it disagrees with the handoff, the code is right; fix whichever file is wrong.

Dated state (what changed in each round, what was verified, what still needs the user) and the next steps are in `HANDOFF.md`. Read it
before starting work. The previous handoff (the Tesseract and PdfPig era, with its decision log and measurements) is kept in
`reference\AGENTS-history-to-2026-11-30.md`; where it disagrees with this file, this file is right.

## Precedence

1. **The floor.** The hard limits below apply to all work here. Nothing may lower them; a nearer file may only make them stricter.
2. **This file** (and the `AGENTS.md` of any subfolder, the nearer one winning) decides this project's matters: build and test commands,
   layout, conventions, toolchain, validation and project-specific exceptions.
3. **The workspace rules.** This repository stands on its own, beside the `CNL_Arsenal` workspace repository, but follows that workspace's agent
   workflow. Where that workspace is on the machine (by default `%USERPROFILE%\Documents\My_Scripts_Apps\CNL_Arsenal\`; if it is not there,
   search `%USERPROFILE%\Documents` for the folder holding both `AGENTS.md` and `taskmasterAgentBootstrap.md`, and tell the user), its `AGENTS.md`, `taskmasterAgentBootstrap.md` (the
   multi-agent workflow, roles, task contracts, Git and worktree policy, escalation; sections 1, 18 and 19 always apply) and
   `AgentSelectionGuide.md` (the only file with model guidance) apply wherever this file says nothing. Read the bootstrap sections the
   work needs before planning or delegating. Where those files are not available, the hard limits below are the whole floor.
4. **Tool pointer files** (`CLAUDE.md`, `.github/copilot-instructions.md`, at any level) never override anything. A pointer that holds a
   rule is a defect: move the rule to the matching `AGENTS.md`.

Within the floor, the user's instructions in the session take precedence over all of these files.

## Hard limits

- Ask at the start for what you need and the repository cannot tell you, including whether you may create branches, worktrees, commits,
  pull requests or merges. Do only what the user has allowed in the session. Do not commit unless asked.
- Unless the user explicitly allows it: no secrets used or revealed (the signing key and its password stay out of the repository and out
  of chat); no destructive filesystem or Git commands; no bypassing CI or branch protection, no force-push; no new NuGet packages or other
  dependencies; no disabling, deleting, skipping or weakening tests to get a pass; no unrelated cleanup; no proprietary code or drawing
  sets sent to unapproved services. Never fabricate validation or claim a command was run when it was not.
- Scripts and endpoint protection. This repository lies inside the folder where IT allows scripts to run
  (`%USERPROFILE%\Documents\My_Scripts_Apps`). If it is ever outside that folder, endpoint protection (Cylance) may block its `.ps1` files.
  - Run this project's scripts in place (`& .\scripts\Name.ps1 -Arg value`). If one is blocked, stop and tell the user.
  - A blocked script may be run from the known launchpad, the `_launchpad\` folder of the `CNL_Arsenal` workspace (kept out of that
    repository by its `.git/info/exclude`): copy the script and every file it reads relative to itself fresh before each run, check that
    the hashes match, never edit the copy, and run it only against scratch or synthetic data, never against production data or shares.
  - Otherwise, run a blocked script's code inline only with the user's express approval for that one execution, asked every time and
    never waived by anything the user says. Show the code, or name its file and lines, before asking. Batch large sections into one
    approved execution. Inline code costs tokens in proportion to its length, so it is a last resort.
  - Never use `-EncodedCommand`, `-ExecutionPolicy`, `Unblock-File`, `Invoke-Expression` or `[scriptblock]::Create` on file contents,
    downloaded code, or anything that disables or hides from endpoint protection.
- Storage: keep source, manifests, small fixtures, checksums and acquisition scripts in Git; keep large or reproducible artifacts (build
  output, packages, OCR models, drawing sets) out of it. Reusable caches go under `%LOCALAPPDATA%\My_Scripts_Apps\`, disposable scratch
  under `%TEMP%\My_Scripts_Apps\`. Never use `%APPDATA%` as a temporary directory.
- Record decisions in this repository's files (lasting rules here, dated state in `HANDOFF.md`), not only in chat. Report what was
  verified and what was not.

## Adding instructions

- Rules for a subfolder that differ from this file go in `<folder>\AGENTS.md`, written for any tool and any model, stating only what
  differs or is added. Beside it, add `<folder>\CLAUDE.md` containing only the line `@AGENTS.md`. No folder gets its own
  `copilot-instructions.md`. List each such file here; none exists today.
- Dated session state, handoff notes and progress logs go in `HANDOFF.md`, not in an `AGENTS.md`, which every session loads.

## 1. Purpose

AutoDIS ("Mbroh Drawing Index Creator") is a WinUI 3 desktop program on .NET 10 (x64 only), packaged as MSIX. It reads a set of
engineering drawing sheets (one combined PDF, or a folder of single-sheet PDFs), finds each sheet's number, discipline and title, and
writes a drawing index PDF (or CSV) with links and bookmarks.

- The user supplies a **template**: a one-page PDF of the sheet border and title block with three form fields, `SheetID`, `SheetDisc`
  and `SheetTitle` (optionally `SheetNumber`), drawn over the places where those entries stand on the sheets.
- A field is read from the PDF's text layer where there is one, and by OCR where there is not (lettering drawn as outlines, scans).
- Title blocks may run level or upright, sheets may be stored turned, and entries may be missing or out of place.
- The index sheets are written on copies of the template page.

What the user asked for (2026-12-01), and still the measure of the work:

1. Performance for the end user comes first.
2. Index entries must be editable text in the PDF, and the orange "check this" highlight must be removable.
3. A simple window to set the index layout (columns, widths, spacing and so on).
4. Loading sheets must not be slowed by heavy drawing content: only the lettering near the template fields matters.
5. A search that starts at the template boxes and looks outward when an entry is not there, for level and upright title blocks.
6. Nothing may be tuned to the Bachman set (the only set tested so far). Logic and word lists follow general drawing practice.
7. Tests confirm that things work. No racing of models, thread counts or resolutions against each other.


## 2. State and 10. Next steps

Moved to `HANDOFF.md`. Section numbers here are kept so that references to sections 3 to 9 stay valid.

## 3. Working rules

- Do not commit unless asked. Record every significant change: state, verification, open items and next steps in `HANDOFF.md`; lasting rules, files and behaviour in this file.
- Ask the user to close the program before every reinstall; use `scripts\Build-And-Install.ps1` (it uninstalls first).
- A repair may change read text only on strong, local evidence; otherwise keep the text and flag it. Nothing that helps one set by
  assuming its conventions.
- Run tests to answer a specific question or to confirm that something works; the user measures performance.
- Diagnostics stay toggleable and tagged `// DIAG`. OCR engines load at the start of a run, not lazily.
- Pop-ups are real windows (`ShowPopupWindowAsync`), never wider than the screen, without horizontal scroll bars.
- Windows paths; Windows PowerShell 5.1 (no `&&`; `R` is an alias for `Invoke-History`, so never name a function `R`). Run this
  project's `.ps1` files in place (`& .\scripts\Name.ps1 -Arg value`); never load a script as text into a script block. If endpoint
  protection blocks one, follow the hard limits above.
- PowerShell 5.1 `Get-Content` and `Set-Content` damage UTF-8 files without a byte order mark. Read and write source files with
  `[IO.File]::ReadAllText` and `WriteAllText` with `New-Object System.Text.UTF8Encoding($false)`. Sources have CRLF line ends.
- Delete `tests\AutoDIS.Tests\TestResults` after a test run.

## 4. Files

Reading (all without user interface, shared by the app, the tests and `setbench`):

| File | What it holds |
| --- | --- |
| `PdfiumNative.cs`, `PdfiumPages.cs` | PDFium calls. `PageCount`, `ReadText` (letters with position and direction, pictures on the page), `Render` (a region in grey), `RenderColor` (a whole page, for the layout picture), `CloseAll`. One lock, one page kept loaded, files read through a callback. |
| `PageText.cs` | `PageText`, `TextGlyph`, `PageImage`, `IPageReader`, `LocalPageReader` (in this process). |
| `RenderProtocol.cs`, `RenderPool.cs`, `RenderHelper.cs` | Helper processes (the program started with `--render-helper`): `PooledPageReader`, `RenderLease`. One per worker; falls back to `LocalPageReader`. |
| `TextLayer.cs`, `TextFieldFinder.cs` | Words and lines from the letters (`TextFrame` makes level and upright lettering one case); text in a box and around it. |
| `TitleBlockTerms.cs` | Captions ("SHEET NO.", "TITLE"), dates, scales, sheet counts: what is not an entry. |
| `OcrSheetReader.cs` | `FieldRect`, `TemplateFields`, `OrientationMemory`, `ReadFields` (which way to turn, at what resolution), `ReadCandidates`. |
| `SheetReader.cs` | One sheet, start to finish (section 5). |
| `FieldRelocation.cs` | The whole set: fields that are wrong on many sheets, where they really are, moving the boxes. |
| `OcrFieldRecognizer.cs`, `OcrLayout.cs`, `OcrImage.cs`, `OcrPaddleEngine.cs`, `OcrSupport.cs`, `OcrPreset.cs` | Finding the lines of lettering in a picture and reading them (PP-OCR line model on ONNX Runtime; Tesseract if it cannot load). |
| `OcrIndexAnalysis.cs`, `OcrSetProfile.cs`, `OcrTextCleanup.cs`, `OcrDictionary.cs`, `dictionary\drawing-terms.txt` | The pass over the whole index: what the set's numbers look like, numbering sequences, disciplines by series, words, flags. |
| `ResourcePlan.cs` | Resource level to workers (= helper processes), memory budget, priority. |

Index sheets:

| File | What it holds |
| --- | --- |
| `IndexLayout.cs` | `IndexLayoutSettings` (what the user can set; stored as `Index.*` lines in `settings.txt`), `IndexFrame` (where the table may go), `IndexLayout.Build` (every cell with its place; pure). |
| `IndexSheetWriter.cs` | Cells to PDF markups: unlocked text boxes, separate highlights. |
| `MainWindow.IndexSheets.cs` | The layout window with its picture, `PdfTextMeasurer`, `PlaceIndexCells`, `ConfirmIndexLayout` (the window inside a run), `--index-selftest`. |

The window: `MainWindow.xaml(.cs)` (about 4,200 lines recovered from a binary, parameters named `P_0`...; `GenerateDrawingIndexCore`,
`EstimateIndexMargins`, `ExportResultsToPdf`), `MainWindow.SheetReading.cs` (`ReadSheets`, `RelocateFields`, `SecondLook`,
`AssembleSheets`), `MainWindow.Review.cs` (review of the discipline headings), `MainWindow.Popups.cs`, `Program.cs` (switches
`--render-helper`, `--render-selftest`, `--ocr-selftest`, `--index-selftest`).

PdfPig is still used in `MainWindow.xaml.cs` for the template only (border and title block estimates). PdfSharp writes the output.

## 5. How a set is read

Everything is in points of the page as displayed, measured from its bottom-left corner.

Per sheet (`SheetReader.Read`), each field stops at the first step that gives a plausible entry:

1. Text layer inside the box.
2. OCR of the box. The picture is drawn by PDFium for that region only, so heavy drawing content elsewhere costs nothing. Scans are
   drawn at the preset's resolution but never above 1.5 times their own; vector pages get a quick look first and are then drawn as fine
   as their smallest lettering needs.
3. Text layer around the box (reach: twice the box's smaller side, between 36 and 108 pt). Captions, dates and scales are not entries.
4. OCR around the box. This step waits until the set has been looked at as a whole.

Which way the lettering runs: the shape of the box (lettering runs along the long side; a box that is neither goes by the other boxes,
`TemplateFields.Upright`), what the set has shown so far (`OrientationMemory`), and where relocation finds the lettering. The rotation
recorded on the template's form field is not used (a template page stored turned carries fields with no rotation; see `HANDOFF.md`,
2026-12-01 morning).

For the set (`FieldRelocation.Run`), after every sheet has had steps 1 to 3:

- A field is suspect on a sheet when its entry cannot be right for the set: a "sheet number" that repeats on three or more sheets or
  reads like a date; a "discipline" that is a firm's name or a sentence; a "title" shared by a quarter of the sheets.
- If a field is suspect on at least 15% of the sheets (and on four or more), ten of those sheets have all the lettering around the
  boxes read, and the place where the field really stands is worked out. The three boxes move together when the lettering agrees.
- The sheets are read again with the moved boxes. The log and the end-of-run message say what was found ("Consider moving the box in
  the template").
- Only then is step 4 run for sheets that still lack an entry.

Entries found by searching are marked and treated with care in the analysis: they never teach the set's vocabulary or number shapes;
a searched title is always flagged; a searched number is flagged unless numbering or the set's shapes bear it out.

Known limits: an off template costs a second reading of the set (about twice the time); upright title block with an off template is
the slowest case (empty boxes are tried in three directions); two titles came out wrong and unflagged in the `--turned` simulation.

## 6. Index sheets

- `IndexLayout.Build(rows, frame, settings, measurer)` returns the cells of every index sheet: title, column headings, discipline
  headings ("... (CONTINUED)" where a discipline runs on or returns), and per row the sequence number, drawing number and description.
  Widths left at "automatic" fit the entries; a long description wraps and its row grows; a column that would run into a title block
  in the lower right corner ends above it.
- Settings (window: Settings > Index Sheet Layout; during a run it comes up by itself when "Preview and adjust..." is ticked on the
  main page): columns per sheet (empty = automatic, or 1 to 8), font, sizes of text, headings and title, row spacing,
  shrink on small sheets, wrap, sequence column on or off, the four widths, the four margins, the wording of title and headings, how
  entries to check are marked, and ("Edit area") rectangles added to or taken from the area the table may use.
- Every cell is a `/FreeText` markup with `/F 4` (print; not locked, not read-only), `/DA`, `/DS` and `/RC` as Bluebeam writes them, and
  an appearance stream. Subject "Drawing Index", author "AutoDIS".
- An entry to check (orange) or not found (yellow) gets, right after its text box and so on top of it, a `/Highlight` markup whose
  colour multiplies with the text (the lettering stays black). Subject "Index Check"; its comment says why. Deleting it leaves the text
  box as it is. In a markups list, sorting by subject selects them all at once. The other choices are a fill colour on the text box
  itself, or no marking.
- Entries are no longer set bold when flagged: the highlight is the flag, and it goes away.
- Stamps in the title block of the index sheets (their own number and title) are still written by the older `AddFreeTextAnnotation`
  and are locked.

## 7. General conventions, not one set's

- `IdPattern` takes a sheet number as a series and a running number, the number being the last run of up to six digits: `A-101`,
  `A101`, `A1.01`, `12345-C-001`, `00-G-01`, `S-2-01`. A number with a letter suffix (`A-101A`) is kept as read but takes no part in
  sequences.
- `OcrTextCleanup.CleanSheetId` leaves the series as read. `SheetIdReadings` offers the other ways the doubtful characters can be
  taken (a 5 for an S, an I for a 1, a stroke for a thin 1), and `IndexAnalyzer.ChooseReadings` picks one of those only when the set
  bears it out: a series other sheets show, a shape the set uses. Before, a digit in a series was turned into a letter by rule, which
  would have made `A1-01` into `AI-01`.
- A letter and a digit that look alike (O and 0, I and 1, S and 5) are one shape in many drawing fonts, and a reader makes the same
  choice on every sheet of a series. So sheets that show `0Z-A-` and sheets that show `OZ-A-` count as showing the same series
  (`LookAlike`), and where the text layer already shows what the set's numbers look like, a confident reading of a shape the set does
  not use teaches the profile nothing if its look-alike is a shape the set does use (`SetProfile.Build`). The set's shapes then decide.
  With no text layer anywhere and no pattern to go by, the reading stays as read.
- Whether numbers are written with hyphens comes from the text layer, or failing that from what most readings show; it is no longer
  assumed.
- The discipline of a series is learned from the set (`TailLetter`: the lone letter of `A-`, `A1.`, `S-2-`; the last letter group of
  `ST-M-`). No table of discipline letters exists.
- `dictionary\drawing-terms.txt` has about 350 terms across civil, structural, architectural, mechanical, electrical and process work.
- Still specific to the firm, on purpose: the generated numbers of the cover and index sheets (`00–G–00`, `00–G–01`, or `G–01` with the
  check box).
- Tests: `GeneralConventionsTests.cs`. Many older tests use Bachman readings as examples; they pin behaviour, they are not rules.

## 8. Build, test, check

```
dotnet build MbrohDrawingIndexCreator.csproj -c Release -p:Platform=x64
cd tests\AutoDIS.Tests; dotnet test
.\scripts\Build-And-Install.ps1 -Diagnostics   (or -NoDiagnostics, -SkipInstall, -SelfSign, -OcrSelfTest)
```

- Build output: `%LOCALAPPDATA%\My_Scripts_Apps\AutoDIS\build\<hash>\bin\<project>\release\`.
- The first build downloads the OCR models and checks their SHA-256 (`OcrModels.targets`).
- This repository has no GitHub Actions workflow. The copy of the project in `CNL_Arsenal` (`Revu\AutoDIS`) has one,
  `.github\workflows\autodis.yml` there, run only on manual `workflow_dispatch`. Earlier push runs failed because `Restore-OcrAsset.ps1`
  cleanup threw on a missing folder and hid the real download error; cleanup now ignores errors. If a run fails, read the first error in
  the "Build app" log.
- `tools\bench\setbench`: reads a set with the program's own `SheetReader` and `FieldRelocation` and scores it against hand-read
  sheets. See `tools\bench\README.md`. Use it to confirm that a change keeps results, not to race settings.
- `tools\uitest`: an unpackaged test copy of the program and scripts that operate its windows, for checking whole runs with nobody at
  the machine. See its README. `AUTODIS_NO_OPEN=1` in the environment keeps the finished PDF from being opened.
- `--index-selftest`: index sheets for sample entries without any window (see `tools\uitest\README.md`).
- Install: the script builds, signs, checks the package for the OCR files and installs. With `-OcrSelfTest` (off by default since
  2026-12-01, at the user's wish) it then runs `--ocr-selftest` inside the package; use it after changing packages, native libraries
  or OCR models.
  Signing key and certificate notes are in section 8 of `reference\AGENTS-history-to-2026-11-30.md`.
- OCR cache (from the previous handoff's "OCR models (critical)"):
  - The default cache is `%LOCALAPPDATA%\My_Scripts_Apps\AutoDIS\ocr`; set `MY_SCRIPTS_APPS_HOME` to an absolute, writable directory outside the checkout to override its base. Each file is stored under its expected SHA-256. To change an asset, update its URL and hash in `OcrModels.targets`; existing entries under earlier hashes are no longer used.
  - From this directory, `dotnet msbuild .\MbrohDrawingIndexCreator.csproj -t:FetchOcrModels` warms the cache without compiling. Standard app, test, and benchmark builds put build outputs and intermediates under `%LOCALAPPDATA%\My_Scripts_Apps\AutoDIS\build\<checkout-key>` (or the base set by `MY_SCRIPTS_APPS_HOME`). `--artifacts-path` can override the build output path without moving the OCR cache. NuGet uses its normal external global-packages directory.
  - `dotnet clean .\MbrohDrawingIndexCreator.csproj -c Release -p:Platform=x64` cleans build output, not the OCR cache. To prune OCR assets, close active builds and delete the unwanted SHA-256 subdirectories under the resolved cache root. The next build restores missing entries.
- Logs: `export_log.txt` and `settings.txt` in `%LOCALAPPDATA%\Packages\d2bbdbd4-3016-443a-9f1f-e2344ac6a034_xry88mdh4qywy\LocalState\`;
  diagnostics in `%TEMP%\AutoDIS\diagnostics\` when the marker `%TEMP%\AutoDIS\diagnostics.on` exists.

## 9. Things that bite

- **Two ONNX Runtimes.** Windows App SDK 2.x adds its own `onnxruntime.dll` (1.28, for Windows ML) to the package under
  `runtimes\win-x64\native`, a folder .NET searches because PDFium lives there. Loaded in place of ours (1.32, beside the program) it
  fails with "does not support API version ...", and the run falls back to Tesseract. Measured in the window on the Bachman set
  at 4 workers: 83 s of reading against 40 s, 24 rows flagged against 5, 23 s of garbage collection against 1. Two guards: the project drops those copies from the package
  (`DropWindowsMlOnnxRuntime`, which also takes 22 MB off it), and `OnnxRuntimeLibrary.PreferOwn` names the library beside the program.
  Keep both when packages are updated.
- A file just written may be held by the virus scanner for a moment ("user-mapped section open"). Never write a file and at once
  overwrite it; the export retries, the layout picture works from memory and saves under a new name.
- PDFium is not safe to call from two threads: everything goes through `PdfiumPages`' lock, and real parallelism comes from the helper
  processes. PDFium's letter angle is clockwise.
- The file pickers belong to another process (`PickerHost`); UI Automation cannot operate them, window messages can (`tools\uitest\dlg.cs`).
- `MainWindow`'s static fields are also used with no window (self-tests): nothing there may create a WinUI object when the class loads.

