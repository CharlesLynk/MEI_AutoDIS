# Bench tools

Small console projects used to measure OCR accuracy and speed against hand-read answers. They are not part of the app or its tests (the app project excludes `tools\**`). Use the .NET 10 SDK on Windows and run each tool with `dotnet run -c Release` in its directory. Linked source paths are relative to the project. `replay`, `vecbench`, and `scanbench` share the app's [external OCR cache](../../AGENTS.md#ocr-models-critical) and copy models and dictionaries to their build output. Benchmark input files are separate from the build: tools using the Bachman fixture resolve it under the current user's temporary directory, not the checkout.

Test data is not committed. Recreate it under `%TEMP%`:

| Path | What |
|---|---|
| `%TEMP%\bachdata\bach.pdf` | the 380-sheet DWU Bachman set (client drawings; get it from the project share) |
| `%TEMP%\bachdata\mini.pdf` | a small set with a few OCR sheets |
| `%TEMP%\gt\truth.txt` | hand-read answers, one line per sheet: `page\|sheet id\|discipline\|title` (47 Bachman sheets: pages up to 337 are vector-lettered, 338 and up are scans). A copy is in `tools\bench\data\` (ignored by git) and in the Copilot session `files\bachman-truth.txt` |

| Tool | Use |
|---|---|
| `eval` | `dotnet run -- <export_log.txt> <truth.txt> [runIndex]` scores every `OCR ready` run in the app log against the truth (sheet-number, discipline and title errors); the run index lists the wrong entries. Reads the post-analysis `OCR page N ...` lines. |
| `replay` | runs the current `IndexAnalyzer` over a TSV of candidate readings written by the former `vecbench` tool and prints errors against the truth (`<tsv> v <truth>`). Kept for old TSV files; `setbench score` does the same from saved readings. |
| `setbench` | reads the whole set with the app's own reading, searching and analysis code and scores it; the tool to use for any change to reading or normalisation. See [Whole-set bench](#whole-set-bench-setbench). |
| `imginfo` | prints page sizes and picture resolution of a page. |

Rules of thumb that came out of using them: do not run an experiment unless it answers a specific question; measure before and after a change on the truth set; scans and vector sheets behave differently, so score them separately.

## Whole-set bench (`setbench`)

`setbench` reads every sheet of a combined PDF through `SheetReader` and `FieldRelocation` (the code the app runs, with the same helper processes), then runs `IndexAnalyzer.CleanReadings` and `IndexAnalyzer.Analyze` over the whole index and scores the result against hand-read answers.

```powershell
$exe = Join-Path $env:LOCALAPPDATA 'My_Scripts_Apps\AutoDIS\build\<checkout key>\bin\setbench\release\setbench.exe'   # printed by dotnet build
dotnet build .\tools\bench\setbench\setbench.csproj -c Release
& $exe read --engine paddle-small --workers 8 --out readings.json --result result.txt --verbose 2>$null
& $exe read --engine tess --workers 8            # the pipeline shipped before the line reader
& $exe score readings.json --merge other.json    # analyse saved readings again, optionally with another run's readings as extra candidates
```

| Option | Meaning |
|---|---|
| `--engine tess\|tess-best\|paddle-small\|paddle-medium` | the reader. By default a line reader (PP-OCR) uses the layout finder and Tesseract the row clean-up, as in the app |
| `--rows`, `--layout` | force one reading route whatever the engine |
| `--preset Fast\|Balanced\|Thorough`, `--workers N`, `--pages 2-337,340` | as named; page 1 is the cover and is never read |
| `--pdf file`, `--id/--discipline/--title x1,y1,x2,y2` | another set and its template boxes (PDF points from the bottom-left); the defaults are the Bachman set and template |
| `--shift dx,dy` | move all three boxes (points, up is positive): the per-sheet search and the set-level relocation then have to find the entries |
| `--turned`, `--turns id,discipline,title` | pretend every page is stored a quarter turn round, so the title block runs upright; say which way each field's lettering runs (quadrants) instead of letting the reader find out |
| `--no-relocate`, `--force-ocr`, `--inprocess` | skip the set-level relocation; ignore the text layer; read pages in this process instead of helper processes |
| `--truth file` (repeatable) | answers, `page\|id\|discipline\|title`; an empty title is not scored. Defaults: `%TEMP%\gt\truth.txt` and the Batch 01 worksheet |
| `--dump folder` | every picture a reader was given with what it read (`pNNN_nn.png/.txt`), each field picture with the template box (gray) and the lines found (black frames) (`pNNN_field_<kind>.png/.txt`), and each PDFium render |
| `--out file`, `--result file`, `--verbose` | keep the raw readings (JSON); write the final rows (`?` marks a flagged field, reasons last); list every wrong field with its raw readings |

The `READ` line gives wall time, time and calls inside the engine, PDFium time, the time all workers spent in total with page opening apart, garbage-collection pauses and gigabytes allocated. The score counts, per cohort (pages up to 337 are vector-lettered, later ones scans), the fields right and the wrong fields that were **not flagged**.

The tools `vecbench`, `scanbench`, `textbench` and `gt` were removed on 2026-12-01: they measured parts (the vector rasteriser, PdfPig text lookup) that no longer exist. What they found is in `reference\AGENTS-history-to-2026-11-30.md`.

Batch 01's worksheet has wrong labels on pages 357 and 359: it has page 346's values on line 357 and page 357's on line 359 (the pages
themselves print `SHI-Y-17` and `SHI-Y-19`, both `CIVIL DETAILS`). The user's file is untouched; a corrected copy is
`%LOCALAPPDATA%\My_Scripts_Apps\AutoDIS\review\bachman\setbench-20261130\bachman-batch-01-corrected.txt`. Pass the corrected copy with `--truth`.

## Checking that a change keeps the results

`tools\bench\data\bachman-rows-before-2026-12-01.txt` (not in git) holds the rows the program produced for the Bachman set before the
2026-12-01 overhaul. A change to reading or analysis should leave them as they are:

```powershell
& $exe read --engine paddle-small --workers 8 --result "$env:TEMP\rows.txt"
$a = [IO.File]::ReadAllLines('tools\bench\data\bachman-rows-before-2026-12-01.txt'); $b = [IO.File]::ReadAllLines("$env:TEMP\rows.txt")
0..($a.Count - 1) | Where-Object { (($a[$_] -split "`t")[0..3] -join '|') -ne (($b[$_] -split "`t")[0..3] -join '|') } | ForEach-Object { $a[$_]; $b[$_] }
```

No output means no row changed (page, number, discipline and title are compared; flags and reasons are not). With `--shift 0,24` or
`--shift 30,-12` the set-level relocation has to put the boxes back; pass `--truth` files to score those runs.