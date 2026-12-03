# AutoDIS handoff: state and next steps

Dated session state, moved out of `AGENTS.md` on 2026-12-02 so that the lasting rules and the changing state are kept apart. Section numbers in this file refer to `AGENTS.md`. Update this file with each round: what changed, what was verified, what still needs the user, and the next steps. When something here becomes a lasting rule or fact about the program, move it into `AGENTS.md`.

## State on 2026-12-01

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
  stays in Arial Narrow.
- **Automatic column fit** (`IndexLayout.Build` now calls `Lay` more than once): first the number of columns that fit with every
  description at its full length on one line (no half-width cap any more). With wrapping off that is the answer. With wrapping on,
  and only when the index needs more than one sheet, further columns are tried in turn: one is taken when the description column
  stays at 80 % or more of the full length (only the longest wrap), and beyond that only when it saves a sheet; never narrower
  than the width that keeps three descriptions in four on one line, nor than the longest word. On the Bachman template with the
  sample entries: 3 columns on 3 sheets without wrapping, 4 columns on 2 sheets with it.

Still open: page 335 `OOZ-A-06` (see above); whether an entry edited in Revu stays in Arial Narrow; the area tools in a real window.

### 2026-12-02: agent instruction files

Brought in line with the `My_Scripts_Apps` workspace: rules only in `AGENTS.md` (now with precedence and hard limits, since this
repository stands outside that workspace); `CLAUDE.md` and `.github/copilot-instructions.md` are pointers; dated state moved here. The
script-block workaround for blocked scripts was dropped from `AGENTS.md` and `tools\uitest\README.md` (it is against the hard limits),
and `tools\uitest\run.ps1` now calls `ui.ps1` by its path instead of loading it as text. Not yet run since that change: this repository
lies outside the folder where IT allows scripts, so a blocked `ui.ps1` now stops `run.ps1` (see the hard limits). The `My_Scripts_Apps`
copy of `run.ps1` got the same change.

## Next steps

1. With the user: install, run the Bachman set from its usual place, read the log (reader in use, copy speeds), open the result in Revu
   and try editing an entry and deleting a highlight.
2. Other drawing sets with truth tables, as the user provides them; `setbench --truth`.
3. If the copies from and to the share are slow, find out why (the program reads the set in 20 to 40 s once it is local).
4. Possible: look for a misplaced template after the first few dozen sheets instead of after the whole set (halves the time of that
   case; the first sheets of a set are often general sheets with other title blocks, so it needs care).
5. Possible: make the generated numbers of cover and index sheets a setting; unlock the title block stamps of the index sheets.
6. Update the template instructions document for the layout window (area editing, narrow font).
7. With the user: try "Edit area" in the window; make an index in Arial Narrow, edit an entry in Revu and see that it stays narrow.
8. Next `tools\uitest` run: confirm that `run.ps1` still drives the windows now that it calls `ui.ps1` by path.
