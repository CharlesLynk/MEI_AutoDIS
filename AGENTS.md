# AGENTS.md — AutoDIS handoff

Written 2026-12-01 after the overhaul described in section 2. This file is the authoritative description of the program as it is now.
The previous handoff (the Tesseract and PdfPig era, with its decision log and measurements) is kept in
`reference\AGENTS-history-to-2026-11-30.md`; where it disagrees with this file, this file is right.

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

## 2. State on 2026-12-01

Nothing is committed and nothing is installed. The installed program is still 1.4.0.0 (Tesseract). The working tree is version 1.5.0.0.

### What changed in this round

- **Reading** (sections 4 and 5): PdfPig and the home-made vector rasteriser are gone from the reading path. PDFium reads the text layer
  and draws only the regions needed, in one helper process per worker.
- **Outward search** (section 5): per sheet (text layer around the box, then OCR around the box) and for the whole set (`FieldRelocation`:
  when a field is wrong on many sheets, the boxes are moved to where the lettering is and the sheets are read again).
- **Index sheets** (section 6): layout worked out in `IndexLayout` (pure, tested), written by `IndexSheetWriter` as unlocked text boxes;
  entries to check carry a separate, deletable highlight; a layout window with a live picture.
- **General conventions** (section 7): sheet numbers of any usual shape; doubtful characters settled by the set, not by rule.
- **Packaging**: the package no longer carries Windows App SDK's own ONNX Runtime, and the program names its own outright (section 9).

### Verified

- `dotnet test`: 330 pass. App builds x64 Release with 0 errors (about 245 nullable warnings are known).
- `setbench` on the Bachman set, template in place, 8 workers: 20 to 24 s for 380 sheets; **0 of 380 rows differ** from the pipeline before
  this round (which took 52 s); 47 of 47 hand-read sheets right; 5 rows flagged.
- `setbench` with the template boxes moved 24 to 50 pt in any direction: 46 to 47 of 47 and 12 of 12 right after relocation (the last
  runs, boxes moved by 0,24 and by 30,-12: 47 of 47 and 12 of 12).
- `setbench --turned` (pages turned a quarter, so the title block runs upright) with the boxes moved: 30 of 32 vector titles right, the
  two wrong ones not flagged; everything else right.
- **The real window, unattended** (unpackaged test copy driven through UI Automation, `tools\uitest`): whole runs on the Bachman set with
  "Include all sheets" and links.
  - Template in place, resource level Normal (4 workers): about 40 s from start to the review window, 2 s to write 385 pages, about 50 s
    in all; 1.2 s of garbage collection; 5 rows flagged; all 1041 page requests answered by the helper processes.
  - Template boxes 24 pt off: the program said so, moved the boxes, read the set again; 122 s; 6 rows flagged.
  - Layout window: opens from the menu and the main page, the picture follows the controls, Save stores the settings; with "show this
    window before each index is saved" it appears in the run with the entries read (381 entries on 4 sheets) and the run continues.
- An unsigned MSIX was built to inspect it: 92.3 MB, all required files present, only one `onnxruntime.dll`.

### Not verified, needs the user

- **Nothing has run in the installed package.** After installing, check the first lines of `export_log.txt` for
  `OCR ready (... model 'PP-OCRv6_rec_small' ...)`. If it says `OCR running with 'eng' only`, the fast reader did not load; the end-of-run
  message now says so too.
- **Bluebeam Revu** was not available to the agent: that the index text boxes edit as expected and that the highlights delete cleanly is
  established from the PDF structure and from PDFium's rendering only. If Revu behaves differently, the layout window offers "Fill
  colour of the text box" instead of a separate highlight.
- Network shares: every run here was on a local disk. In earlier runs the copy of the set from the `P:` share (27 to 31 s) and the copy
  of the result back (15 s) were slow for reasons never found; with reading now at 20 to 40 s these copies may be the largest part of a
  run. The log line `Copied the sheet set to a local working file: ... MB/s` shows it.
- Other drawing sets. The user will bring some with truth tables.
- The Thorough preset's second look (Tesseract `eng_best`) and OCR testing mode were not run with the new pipeline.
- The template instructions (`Assets\AutoDISTemplateInstructions.docx`) do not yet mention the layout window.

### 2026-12-01 morning: first run in the installed package, and the fault it showed

The user installed 1.5.0.0 and ran the Bachman set with the real template (`Bachman Template.pdf` on the share, resource level Maximum).
Reading took 3 min 4 s, 254 rows were flagged and 64 fields were missing. Cause: the direction of a field's lettering was taken from the
rotation recorded on the template's form field. The real template's page is stored turned (`/Rotate 270`) and its fields carry no
rotation, which the program read as "lettering turned a quarter"; every OCR picture was read sideways, and the set-level relocation
then reacted to the nonsense (a second reading of all 380 sheets, then a search around 266). The test template used the night before
was unrotated, so the fault never showed.

- Fixed: the form field's rotation is no longer looked at (`WidgetTurn` is gone). Direction comes from the shape of the box (lettering
  runs along the long side; a box that is neither goes by the other boxes, `TemplateFields.Upright`), from what the sheets show
  (`OrientationMemory`), and from where relocation finds the lettering.
- Checked without a window: 330 tests; the real template through `--index-selftest`; `setbench` with the real sheet-number box
  (`--id 1941.5,65.67,1998.02,82.51`): 19.4 s, 47 of 47 and 12 of 12, 5 flagged.
- **Open:** with that narrower box, page 335 reads `OOZ-A-06` for `OZ-A-06` (part of the oval round the number read as a letter) and is
  not flagged, although both neighbours are `OZ-A-05` and `OZ-A-07`. A confident reading whose series no other sheet shows, one edit
  from the series both neighbours share, should be repaired or at least flagged.
- **Open:** a whole run in the window with the real template has not been done since the fix (the installed package is still the
  faulty build).
- Good news from the same run: in the package the fast reader loaded (`OCR ready ... PP-OCRv6_rec_small`), all 2960 page requests were
  answered by the helper processes, and the copies from and to the `P:` share took 1.2 s each.
- For test runs: the program deletes `AutoDIS_*.pdf` in `%TEMP%` when it starts. Never keep a test template under such a name there.
- Always test with a real template made in Revu on a page that is stored turned, not only with a generated one.

### 2026-12-01 later morning: layout improvements after the first good run (1.5.0.0 with the direction fix worked well for the user)

Installed by the user afterwards (the space above the title block was reported to work well); checked by 333 tests and by `--index-selftest` with the real template:

- **Space above a corner title block** (`WithSpaceAboveTitleBlock` in `MainWindow.IndexSheets.cs`): the template is drawn at 36 DPI
  over the strip above its fields; if it is empty for a fifth of the sheet height or more, `IndexMargins.OpenAbove` is set and
  `RaisedBottom` goes to just above whatever is drawn. `IndexFrame.TableRight` then reaches the right margin, and a column that
  crosses the title block ends above it. On the Bachman template: 4 columns instead of 3, the fourth stopping above the stamps;
  381 entries on 2 index sheets instead of 3.
- **Automatic columns** (`Columns = 0`, now the default; an empty "Columns per sheet" box). The gap is at most 1 in. The rule for the
  count was replaced at midday (see below).
- **Headings wrap** when a column is narrower than its heading ("SEQ." over "NO."); the rows move down by the extra lines.
- **Main page check box** under "Short index numbers": "Preview and adjust the index layout, with the entries found, before the index
  is saved" (it is `IndexLayoutSettings.AskBeforeSaving`; the same box inside the layout window is gone).
- **Layout remembered per template and drawing set**: `layouts\<template>__<set>.txt` beside `settings.txt` (`LayoutKeyFor`,
  `RecallLayoutFor` at the start of a run and when the layout window opens, `RememberLayoutFor` when a run writes its index or the
  window is saved). Whether the window is shown is not part of it.
- `--render-page <pdf> <page> <out.bmp> [pixels]` draws any page without a window (used to look at the user's results).

### 2026-12-01 midday: area editing, narrow font, column fit, main page tidied

Done in the working tree, **not yet installed and the new window parts not yet run in a window**; checked by 342 tests and by
`--index-selftest` with the real template (pictures looked at):

- **Main page**: the "Layout..." button and its summary line are gone; the layout window is reached from Settings > Index Sheet
  Layout (disabled during a run, `IndexLayoutMenuItem`) or through the "Preview and adjust..." check box during a run. The
  "Generate bookmarks based on:" box and its label are greyed whenever "Include bookmarks" is not ticked, from the start
  (`SetBookmarkSourceEnabled`).
- **Area the table may use** (`IndexArea`, `IndexAreaEdit` in `IndexLayout.cs`): the area is a list of rectangles added and taken
  away in order, the later one deciding where they overlap. `Lay` starts it from the margins and the title block (the old frame
  rules, expressed as one rectangle added and one taken away) and then applies the user's rectangles (`IndexLayoutSettings.Area`,
  saved as `Index.Area=+x1,y1,x2,y2,TR;-x1,y1,x2,y2`, points from the top-left of the upright sheet).
  - Each column runs down the tallest stretch that is free across its whole width (`IndexArea.TallestSpan`); a column with no room
    for a heading and a row is left out; the title sits over the columns that start highest.
  - The user's rectangles are cut off at the margins (`IndexAreaEdit.Within`). A side drawn up to a margin is noted (`OnMargin`,
    the letters L T R B) and from then on lies wherever that margin is, so it stretches and shrinks with the margin boxes.
  - The rectangles belong to one template: they are saved only in the per template+set memory (`layouts\`), never in `settings.txt`
    (`SaveIndexLayout` removes the key), and `_areaKey` clears them when another template or set comes up without a memory of its own.
  - In the layout window: "Edit area" in the bar above the picture (off by default; nothing else changes while it is off). On, it
    shades the area, outlines it, shows the margins dashed, and shows "Add", "Remove", "Undo", "Reset area". Dragging on the sheet
    draws a rectangle (green adds, red removes); its corners snap within 8 px to the edges of the area and to the margins. The
    overlay is a `Canvas` in the same `Grid` as the `Image`, so it has the picture's size and zooms with it.
- **Narrow lettering is a font, not squeezed letters.** PDF horizontal scaling (`Tz`, with `font-stretch` in the rich text) was
  tried as a "Letter width (%)" setting and **taken out again the same day**: the user found that Revu redraws a text box at the
  font's normal width as soon as its text is edited. Do not bring it back. Instead **Arial Narrow** is offered in the font list
  where it is installed (it comes with Office, not Windows: `AvailableIndexFonts`, `NarrowFont`; `SystemFontResolver` reads
  `arialn.ttf` / `arialnb.ttf`; `/DA` names `ArialNarrow`, `/DS` names `'Arial Narrow'`; the font is embedded). Of the fonts offered
  it is the only one with a narrow sibling on a usual Windows computer. Not yet confirmed by the user: that an entry edited in Revu
  stays in Arial Narrow.- **Automatic column fit** (`IndexLayout.Build` now calls `Lay` more than once): first the number of columns that fit with every
  description at its full length on one line (no half-width cap any more). With wrapping off that is the answer. With wrapping on,
  and only when the index needs more than one sheet, further columns are tried in turn: one is taken when the description column
  stays at 80 % or more of the full length (only the longest wrap), and beyond that only when it saves a sheet; never narrower
  than the width that keeps three descriptions in four on one line, nor than the longest word. On the Bachman template with the
  sample entries: 3 columns on 3 sheets without wrapping, 4 columns on 2 sheets with it.

Still open: page 335 `OOZ-A-06` (see above); whether an entry edited in Revu stays in Arial Narrow; the area tools in a real window.
## 3. Working rules

- Do not commit unless asked. Update this file with every significant change.
- Ask the user to close the program before every reinstall; use `scripts\Build-And-Install.ps1` (it uninstalls first).
- A repair may change read text only on strong, local evidence; otherwise keep the text and flag it. Nothing that helps one set by
  assuming its conventions.
- Run tests to answer a specific question or to confirm that something works; the user measures performance.
- Diagnostics stay toggleable and tagged `// DIAG`. OCR engines load at the start of a run, not lazily.
- Pop-ups are real windows (`ShowPopupWindowAsync`), never wider than the screen, without horizontal scroll bars.
- Windows paths; Windows PowerShell 5.1 (no `&&`; `R` is an alias for `Invoke-History`, so never name a function `R`). Cylance blocks
  running `.ps1` files: load them as text, `& ([scriptblock]::Create([IO.File]::ReadAllText($path))) -Arg value`.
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

Which way the lettering runs: the template field's own rotation, else what the set has shown so far (`OrientationMemory`), else the
shape of the box (a tall box is tried upright first).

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
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\Build-And-Install.ps1 -Diagnostics   (or -NoDiagnostics, -SkipInstall, -SelfSign, -OcrSelfTest)
```

- Build output: `%LOCALAPPDATA%\My_Scripts_Apps\AutoDIS\build\<hash>\bin\<project>\release\`.
- The first build downloads the OCR models and checks their SHA-256 (`OcrModels.targets`).
- GitHub Actions (`.github\workflows\autodis.yml`) runs only on manual `workflow_dispatch`, not on push or pull request (changed
  2026-12-01 at the user's wish). Earlier push runs failed because `Restore-OcrAsset.ps1` cleanup threw on a missing folder and hid the
  real download error; cleanup now ignores errors. If a manual run still fails, read the first error in the "Build app" log.
- `tools\bench\setbench`: reads a set with the program's own `SheetReader` and `FieldRelocation` and scores it against hand-read
  sheets. See `tools\bench\README.md`. Use it to confirm that a change keeps results, not to race settings.
- `tools\uitest`: an unpackaged test copy of the program and scripts that operate its windows, for checking whole runs with nobody at
  the machine. See its README. `AUTODIS_NO_OPEN=1` in the environment keeps the finished PDF from being opened.
- `--index-selftest`: index sheets for sample entries without any window (see `tools\uitest\README.md`).
- Install: the script builds, signs, checks the package for the OCR files and installs. With `-OcrSelfTest` (off by default since
  2026-12-01, at the user's wish) it then runs `--ocr-selftest` inside the package; use it after changing packages, native libraries
  or OCR models.
  Signing key and certificate notes are in the history file, section 8.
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

## 10. Next steps

1. With the user: install, run the Bachman set from its usual place, read the log (reader in use, copy speeds), open the result in Revu
   and try editing an entry and deleting a highlight.
2. Other drawing sets with truth tables, as the user provides them; `setbench --truth`.
3. If the copies from and to the share are slow, find out why (the program reads the set in 20 to 40 s once it is local).
4. Possible: look for a misplaced template after the first few dozen sheets instead of after the whole set (halves the time of that
   case; the first sheets of a set are often general sheets with other title blocks, so it needs care).
5. Possible: make the generated numbers of cover and index sheets a setting; unlock the title block stamps of the index sheets.
6. Update the template instructions document for the layout window (area editing, narrow font).
7. With the user: try "Edit area" in the window; make an index in Arial Narrow, edit an entry in Revu and see that it stays narrow.
