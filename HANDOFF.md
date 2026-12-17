# AutoDIS handoff

State as of 2026-12-16. Earlier detail (the 2026-12-01 and 2026-12-02 sessions, with all measurements) is in git: `git show abdd12f:HANDOFF.md`. Measurements of 2026-11-30 and earlier: `git show fc6d7a2:reference/AGENTS-history-to-2026-11-30.md`.

## True now

- The working tree is version 1.5.0.0 and is committed. The installed package (`Get-AppxPackage`) is also 1.5.0.0; the version number did not change between builds, so which build is installed is not recorded.
- `dotnet test` in `tests\AutoDIS.Tests`: 342 passed, 0 failed (run on 2026-12-16).
- The PDFium reader with the PP-OCR line model, the outward search and set-level relocation (`FieldRelocation`), and the index-sheet layout window with area editing are in the code (see `AGENTS.md` for how they work).
- Narrow lettering is done by offering Arial Narrow where it is installed (it comes with Office). Horizontal text scaling was tried and removed because Revu redraws an edited text box at the font's normal width. The code removes the old `Index.TextWidth` key from saved layouts.
- `Assets\AutoDISTemplateInstructions.docx` does not exist; the template help button shows a "not found" message.

## Known limits

- **`--turned` simulation.** With the pages pretended a quarter turn round and the template boxes moved, `setbench --turned` got 30 of 32 vector titles right on the Bachman set; the two wrong ones were not flagged. Evidence: the 2026-12-01 section of `git show abdd12f:HANDOFF.md`. No result file was saved, and the Bachman test data (`%TEMP%\bachdata`, `%TEMP%\gt`) is not on this machine now, so it was not re-run (checked again 2026-12-16: `bach.pdf` is absent and the `P:` share is not reachable, so `setbench read --turned` could not run here).
- **Page 335 of the Bachman set** read `OOZ-A-06` for `OZ-A-06` (part of the oval round the number read as a letter), not flagged, although both neighbours are `OZ-A-05` and `OZ-A-07`. Found on 2026-12-01 with a narrow sheet-number box. Nothing in the code or tests addresses it since; not re-checked.
- Only the Bachman set has been tested.

## Open, and who decides

- Not verified by anyone: that index text boxes edit as expected in Bluebeam Revu and the highlights delete cleanly (checked only from the PDF structure and PDFium's rendering; if Revu differs, the layout window offers a fill colour instead of a separate highlight); that an entry edited in Revu stays in Arial Narrow; the layout window's "Edit area" tools in a real window. The user checks these.
- Whether the copies of a set from and to the `P:` share are slow (log line `Copied the sheet set to a local working file: ... MB/s`). The user checks with a real run.
- The user brings other drawing sets with answers for `setbench --truth`.
- `tools\uitest\run.ps1` now calls `ui.ps1` by its path; not run since that change.

## Next steps

1. With the user: run the Bachman set from its usual place in the installed package, read the first lines of `export_log.txt` (`OCR ready (... PP-OCRv6_rec_small ...)`, not `eng` only), open the result in Revu, edit an entry, delete a highlight.
2. Test other drawing sets as the user provides them.
3. Repair or at least flag a confident reading whose series no other sheet shows and that is one edit from the series both neighbours share (the page 335 case).
4. Update the template instructions document for the layout window (area editing, narrow font) and add it as `Assets\AutoDISTemplateInstructions.docx`.
5. Run `tools\uitest` once to confirm `run.ps1` still drives the windows.
6. Add a test with a real Revu template (its form fields) on a page stored turned; the suite has only synthetic PDFs for turned pages (`PdfiumPagesTests`) and no PDF fixtures.
7. Open, for the user: OCR titles are snapped to the set's own vocabulary (`OcrVocabulary.SnapTitle`, called in `OcrIndexAnalysis.cs`). That fixes OCR noise, but it can also change a real misspelling on the drawing (page 5 "ABREVIATIONS"), and then the index no longer matches the title block. Keep the snap as it is, or skip it when the OCR text is already a confident read?
