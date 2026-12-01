using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Tesseract;

namespace MbrohDrawingIndexCreator;

// Reading the title block of every sheet: text layer first, OCR for whatever the text layer lacks, run on several worker threads.
public sealed partial class MainWindow
{
	private enum SheetOutcome
	{
		// Listed in the "skipped" log line (folder mode: not a single-page PDF, or unreadable).
		Skipped,
		// Not part of the output at all (the page could not be opened).
		Dropped,
		// Imported into the output but without an index row (an error while reading its fields).
		KeptWithoutRow,
		Cover,
		Row
	}

	private sealed class SheetRead
	{
		internal SheetOutcome Outcome = SheetOutcome.Row;
		internal string? SkippedName;
		internal int SkippedPages;
		internal string Label = string.Empty;
		internal string DrawingNumber = string.Empty;
		internal string Discipline = string.Empty;
		internal string Title = string.Empty;
		internal bool IdFromOcr;
		internal bool DisciplineFromOcr;
		internal bool TitleFromOcr;
		internal double IdConfidence = 100;
		internal double DisciplineConfidence = 100;
		internal double TitleConfidence = 100;
		internal bool NeededOcr;
		internal bool RenderedForOcr;
		// Found by searching around the template's box rather than at it (see SheetReader).
		internal bool IdSearched;
		internal bool DisciplineSearched;
		internal bool TitleSearched;
		// The reading itself, kept so that the check of the whole set can revise it (see RelocateFields).
		internal SheetReading? Reading;
		// The title block area is empty (a blank page in the set): nothing to read, and nothing to infer from the neighbours.
		internal bool Blank;
		// The OCR text exactly as read, kept so the index can be assembled again after a second look.
		internal string RawDrawingNumber = string.Empty;
		internal string RawDiscipline = string.Empty;
		internal string RawTitle = string.Empty;
		internal double PageWidth;
		internal double PageHeight;
		// Every distinct reading the passes produced, for the index analysis to choose between.
		internal List<ReadingCandidate> IdCandidates = new List<ReadingCandidate>();
		internal List<ReadingCandidate> DisciplineCandidates = new List<ReadingCandidate>();
		internal List<ReadingCandidate> TitleCandidates = new List<ReadingCandidate>();
	}

	// A sheet whose OCR-read fields are still in doubt after the index was checked, and which fields they are.
	private readonly record struct FlaggedSheet(SheetRead Read, int SourceIndex, bool Id, bool Discipline, bool Title);

	private sealed class SheetWorker : IDisposable
	{
		internal PooledPageReader? Pages;
		internal OcrEngineSet? Engines;

		public void Dispose()
		{
			Pages?.Dispose();
			Engines?.Dispose();
		}
	}

	// Helper processes that open and draw pages for this run; see RenderPool. PDFium is not thread-safe (one page at a time per
	// process), so every worker has a helper of its own.
	private static RenderPool? _renderPool;

	// The resource plan of the run in progress.
	private static ResourcePlan _resourcePlan = ResourcePlanner.Plan(ResourcePlanner.Default, HardwareProbe.Probe());

	private const double LowConfidenceLimit = 60.0;


	// The first pass reads with the line reader (PP-OCR), or with Tesseract's fast model if the line reader cannot be loaded. For presets
	// with a second look, Tesseract's large model is loaded up front too (it only takes a moment), so the second look cannot stall the
	// run when it starts; being a different reader, it is an independent second opinion.
	private static OcrEngineSet? TryCreateOcrEngines(string logPath, OcrRunStats stats, out OcrEngineSet? largeEngines)
	{
		largeEngines = null;
		OcrEngineSet? engines = OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out string? reason);
		if (engines != null && CurrentOcrPreset.SecondLook)
		{
			largeEngines = OcrSupport.TryCreateEngineSet(OcrSupport.DefaultTessdataDirectory, true, out string? largeReason);
			if (largeEngines != null && largeEngines.Description != OcrSupport.BestModel)
			{
				largeEngines.Dispose();
				largeEngines = null;
			}
			if (largeEngines == null)
			{
				AppLog.TryAppend(logPath, $"{DateTime.Now}: The large OCR model is not available, so the second look is skipped: {largeReason}");
			}
		}
		stats.SecondLookAvailable = largeEngines != null;
		stats.EngineAvailable = engines != null;
		stats.ModelUsed = engines?.Description;
		stats.EngineMessage = reason;
		if (engines == null)
		{
			AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR unavailable (preset {CurrentOcrPreset.Preset}): {reason}");
		}
		else if (reason != null)
		{
			OcrFieldRecognizer.ResetScaleStats();
			AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR running with '{engines.Description}' only (preset {CurrentOcrPreset.Preset}): {reason}");
			// The slower reader takes several times as long and flags more entries: the user should know, not only the log.
			stats.AddNote("The fast line reader could not be loaded, so the slower reader was used for this run (it takes several times as long and leaves more entries to check). Reason: " + reason);
		}
		else
		{
			OcrFieldRecognizer.ResetScaleStats();
			AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR ready (preset {CurrentOcrPreset.Preset}, model '{engines.Description}'{(OcrFieldRecognizer.UsesLayout(engines.Engine) ? " reading the lines found around each template box" : string.Empty)}{(largeEngines != null ? " + large model for a second look" : string.Empty)}, vector lettering drawn at {OcrPresets.Oversample(CurrentOcrPreset.Preset, false):0.##} x the working letter size (second look {OcrPresets.Oversample(CurrentOcrPreset.Preset, true):0.##} x), scans up to {OcrPresets.FirstPassDpi(CurrentOcrPreset.Preset):0} DPI (second look {OcrPresets.SecondLookDpi(CurrentOcrPreset.Preset):0}) but never above 1.5 x their own resolution)");
		}
		return engines;
	}

	// Copy with a status line, so a slow network share shows progress and Cancel still works during the copy. Uses the operating system's
	// copy routine, and a managed read/write loop if that fails. Returns a short description (size, speed, method) for the logs.
	private static string CopyFileWithProgress(string source, string destination, CancellationToken token, IProgress<(int current, int total, string status)>? progress, string activity)
	{
		Stopwatch timer = Stopwatch.StartNew();
		long total = new FileInfo(source).Length;
		string method = "system copy";
		int lastReportedMegabytes = -1;
		void Report(long copied)
		{
			int megabytes = (int)(copied / (1024 * 1024));
			if (megabytes != lastReportedMegabytes)
			{
				lastReportedMegabytes = megabytes;
				progress?.Report((0, 0, $"{activity} ({megabytes} of {total / (1024 * 1024)} MB)..."));
			}
		}
		try
		{
			FastCopy.Copy(source, destination, token, (copied, _) => Report(copied));
		}
		catch (IOException)
		{
			method = "managed copy";
			const int ChunkBytes = 4 * 1024 * 1024;
			lastReportedMegabytes = -1;
			using FileStream input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, ChunkBytes, FileOptions.SequentialScan);
			using FileStream output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, ChunkBytes, FileOptions.SequentialScan);
			byte[] buffer = new byte[ChunkBytes];
			long copied = 0;
			int read;
			while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
			{
				token.ThrowIfCancellationRequested();
				output.Write(buffer, 0, read);
				copied += read;
				Report(copied);
			}
		}
		double seconds = Math.Max(0.001, timer.Elapsed.TotalSeconds);
		return $"{total / (1024.0 * 1024.0):0.0} MB in {seconds:0.0} s ({total / (1024.0 * 1024.0) / seconds:0.0} MB/s, {method})";
	}
	// The template of the run in progress: the three field boxes, which way their lettering runs where the template says so, and the
	// size of the template's page (the boxes are scaled for sheets that are reduced or enlarged prints of it).
	private static TemplateFields _template = new TemplateFields();

	// The directions the template's form fields state (0, 90, 180, 270; -1 = not stated), noted when the template is read.
	private static (int id, int discipline, int title) _templateTurns = (-1, -1, -1);

	// The template with its boxes where the set was found to keep its fields (null when the template's own boxes held up).
	private static TemplateFields? _movedTemplate;

	// Which way each field's lettering has turned out to run on the sheets of the run in progress.
	private static OrientationMemory _orientation = new OrientationMemory();

	private static readonly FieldRect[] NoWindows = { new FieldRect(-2.0, -2.0, -1.0, -1.0) };

	private static SheetRead[] ReadSheets(IReadOnlyList<(string path, int page)> sources, bool combined, OcrEngineSet? probeEngines, OcrRunStats stats, string logPath, ProgressTracker progress, CancellationToken token, bool forceOcr)
	{
		SheetRead[] reads = new SheetRead[sources.Count];
		ConcurrentBag<OcrEngineSet> spareEngines = new ConcurrentBag<OcrEngineSet>();
		if (probeEngines != null)
		{
			spareEngines.Add(probeEngines);
		}
		ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _resourcePlan.Workers, CancellationToken = token };
		try
		{
			// Chunks of one, handed out in page order, so the sheets being read (and the progress shown) advance steadily down the set.
			Parallel.ForEach(Partitioner.Create(0, sources.Count, 1), options,
				() =>
				{
					// Every worker has a helper process of its own that opens its pages, and its own OCR engine, before its first
					// sheet, so nothing stalls the run mid-way.
					SheetWorker worker = new SheetWorker { Pages = new PooledPageReader(_renderPool, m => AppLog.TryAppend(logPath, $"{DateTime.Now}: {m}")) };
					if (stats.EngineAvailable)
					{
						worker.Engines = spareEngines.TryTake(out OcrEngineSet? spare) ? spare : OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out _);
					}
					return worker;
				},
				(range, loopState, worker) =>
				{
					int index = range.Item1;
					reads[index] = ReadOneSheet(index, sources[index], combined, worker, stats, logPath, progress, sources.Count, token, forceOcr);
					return worker;
				},
				worker => worker.Dispose());
		}
		finally
		{
			while (spareEngines.TryTake(out OcrEngineSet? unused))
			{
				unused.Dispose();
			}
		}
		return reads;
	}

	private static (double width, double height) ReadPageSize(string path)
	{
		PageText? page = PdfiumPages.ReadText(path, 0, NoWindows, out _);
		return page == null ? (0.0, 0.0) : (page.Width, page.Height);
	}

	private static SheetRead ReadOneSheet(int index, (string path, int page) source, bool combined, SheetWorker worker, OcrRunStats stats, string logPath, ProgressTracker progress, int totalSources, CancellationToken token, bool forceOcr)
	{
		token.ThrowIfCancellationRequested();
		string path = source.path;
		int pageIndex = source.page;
		string label = combined ? $"page {pageIndex + 1} of the combined set" : Path.GetFileName(path);
		SheetRead read = new SheetRead { Label = label };
		void Skip(int pages)
		{
			read.Outcome = SheetOutcome.Skipped;
			read.SkippedName = Path.GetFileName(path);
			read.SkippedPages = pages;
		}
		try
		{
			progress.Report(count => $"Reading sheet {count} of {totalSources}");
			if (index == 0 && !forceOcr)
			{
				// The first sheet is the cover: kept, not read. In a folder it still has to be a one-page file to count as a sheet.
				if (!combined)
				{
					PageText? first = worker.Pages!.ReadText(path, 0, NoWindows);
					if (first == null || first.PageCount != 1)
					{
						Skip(first?.PageCount ?? -1);
						return read;
					}
				}
				read.Outcome = SheetOutcome.Cover;
				return read;
			}
			// The search of the wider area around the boxes is left until the set as a whole has been checked (RelocateFields).
			SheetReading reading = SheetReader.Read(worker.Pages!, path, pageIndex, _template, worker.Engines, CurrentOcrPreset, forceOcr, stats, logPath, _orientation, !combined, false);
			if (reading.Unreadable)
			{
				if (combined)
				{
					AppLog.TryAppend(logPath, $"{DateTime.Now}: Sheet {label} skipped: the page could not be opened.");
					read.Outcome = SheetOutcome.Dropped;
				}
				else
				{
					Skip(-1);
				}
				return read;
			}
			if (reading.NotASheet)
			{
				Skip(reading.PageCount);
				return read;
			}
			read.Reading = reading;
			CopyReading(read, reading);
			return read;
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			AppLog.TryAppend(logPath, $"{DateTime.Now}: Sheet {Path.GetFileName(path)} (page {pageIndex + 1}) skipped after an error: {ex.Message}");
			read.Outcome = SheetOutcome.KeptWithoutRow;
			return read;
		}
	}

	private static void CopyReading(SheetRead read, SheetReading reading)
	{
		read.NeededOcr = reading.NeededOcr;
		read.RenderedForOcr = reading.RenderedForOcr;
		read.Blank = reading.Blank;
		read.IdFromOcr = reading.IdFromOcr;
		read.DisciplineFromOcr = reading.DisciplineFromOcr;
		read.TitleFromOcr = reading.TitleFromOcr;
		read.IdSearched = reading.IdSearched;
		read.DisciplineSearched = reading.DisciplineSearched;
		read.TitleSearched = reading.TitleSearched;
		read.IdConfidence = reading.IdConfidence;
		read.DisciplineConfidence = reading.DisciplineConfidence;
		read.TitleConfidence = reading.TitleConfidence;
		read.IdCandidates = reading.IdCandidates;
		read.DisciplineCandidates = reading.DisciplineCandidates;
		read.TitleCandidates = reading.TitleCandidates;
		// Text as read; OCR text is cleaned later, once the whole set is known.
		read.DrawingNumber = read.RawDrawingNumber = reading.Id;
		read.Discipline = read.RawDiscipline = reading.Discipline;
		read.Title = read.RawTitle = reading.Title;
		read.PageWidth = reading.PageWidth;
		read.PageHeight = reading.PageHeight;
	}

	// The set as a whole is checked for fields that are not where the template expects them (the same "sheet number" on sheet after
	// sheet, a firm's name for a discipline); where enough sheets are affected the field is looked for around its box and those
	// sheets are read again with the box where the field is. See FieldRelocation.
	private static void RelocateFields(SheetRead[] reads, IReadOnlyList<(string path, int page)> sources, bool combined, OcrRunStats stats, string logPath, ProgressTracker progress, CancellationToken token, bool forceOcr)
	{
		SheetReading?[] readings = reads.Select(r => r != null && r.Outcome == SheetOutcome.Row ? r.Reading : null).ToArray();
		var timer = Diagnostics.Start(); // DIAG
		IRelocationWorker Worker() => new SheetRelocationWorker(new PooledPageReader(_renderPool, m => AppLog.TryAppend(logPath, $"{DateTime.Now}: {m}")), true,
			stats.EngineAvailable ? OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out _) : null, true,
			sources, CurrentOcrPreset, forceOcr, !combined, logPath, _orientation, stats);
		List<string> notes = FieldRelocation.Run(readings, _template, Worker, _resourcePlan.Workers, token, out _movedTemplate, progress.Status);
		Diagnostics.Split("looking for misplaced fields", timer, $"{notes.Count} note(s)"); // DIAG
		foreach (string note in notes)
		{
			AppLog.TryAppend(logPath, $"{DateTime.Now}: Template check: {note}");
			stats.AddNote(note);
		}
		// Last, OCR looks at the wider area around the boxes on the sheets where a field is still missing.
		int searched = FieldRelocation.SearchAround(readings, _template, _movedTemplate, stats, Worker, _resourcePlan.Workers, token, progress.Status);
		Diagnostics.Split("searching around the boxes", timer, $"{searched} sheet(s)"); // DIAG
		if (searched > 0)
		{
			AppLog.TryAppend(logPath, $"{DateTime.Now}: {searched} sheet(s) had a field that was not found at its box; the area around the box was searched.");
		}
		for (int i = 0; i < reads.Length; i++)
		{
			if (readings[i] != null)
			{
				CopyReading(reads[i], readings[i]!);
			}
		}
	}

	// Second look (Thorough preset): the entries still in doubt after the whole index was checked for patterns are
	// read again, drawn finer, with the large and more detailed model. The new reading replaces the old only if it scores at least
	// as well, and the index is then assembled and checked again.
	private static void SecondLook(List<FlaggedSheet> flagged, IReadOnlyList<(string path, int page)> sources, OcrEngineSet? probeLarge, OcrRunStats stats, string logPath, ProgressTracker progress, CancellationToken token)
	{
		OcrPresetSettings preset = CurrentOcrPreset;
		ConcurrentBag<OcrEngineSet> spare = new ConcurrentBag<OcrEngineSet>();
		if (probeLarge != null)
		{
			spare.Add(probeLarge);
		}
		int done = 0;
		ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = _resourcePlan.Workers, CancellationToken = token };
		try
		{
			Parallel.ForEach(Partitioner.Create(0, flagged.Count, 1), options,
				() => (engines: spare.TryTake(out OcrEngineSet? set) ? set : OcrSupport.TryCreateEngineSet(OcrSupport.DefaultTessdataDirectory, true, out _), pages: new PooledPageReader(_renderPool, m => AppLog.TryAppend(logPath, $"{DateTime.Now}: {m}"))),
				(range, loopState, local) =>
				{
					token.ThrowIfCancellationRequested();
					FlaggedSheet item = flagged[range.Item1];
					SheetRead read = item.Read;
					(string path, int page) source = sources[item.SourceIndex];
					progress.Status($"Taking a second look at doubtful entries ({Interlocked.Increment(ref done)} of {flagged.Count})...");
					if (local.engines == null || read.PageWidth <= 0.0)
					{
						return local;
					}
					FieldReadings result = new FieldReadings();
					if (!SheetReader.ReadAgain(local.pages, source.path, source.page, _template, local.engines, preset, item.Id, item.Discipline, item.Title, stats, logPath, result, _orientation))
					{
						return local;
					}
					OcrFieldResult? id = result.Id;
					OcrFieldResult? discipline = result.Discipline;
					OcrFieldResult? title = result.Title;
					// The large model's readings join the first pass's; the analysis picks whichever fits the set best.
					read.IdCandidates.AddRange(result.IdAll.Select(r => new ReadingCandidate(r.Text, r.Confidence, true)));
					read.DisciplineCandidates.AddRange(result.DisciplineAll.Select(r => new ReadingCandidate(r.Text, r.Confidence, true)));
					read.TitleCandidates.AddRange(result.TitleAll.Select(r => new ReadingCandidate(r.Text, r.Confidence, true)));
					if (id.HasValue)
					{
						// A reading that has lost the separated form of a sheet number the first pass read whole is not better.
						bool keepsForm = !Regex.IsMatch(OcrTextCleanup.CleanSheetId(read.RawDrawingNumber ?? string.Empty, true), @"^[A-Z0-9]+(?:[-.][A-Z0-9]+)+$") || Regex.IsMatch(OcrTextCleanup.CleanSheetId(id.Value.Text, true), @"^[A-Z0-9]+(?:[-.][A-Z0-9]+)+$");
						bool better = keepsForm && !string.IsNullOrWhiteSpace(id.Value.Text) && (string.IsNullOrWhiteSpace(read.RawDrawingNumber) || id.Value.Confidence >= read.IdConfidence);
						stats.AddSecondLook(better && !string.Equals(id.Value.Text, read.RawDrawingNumber, StringComparison.Ordinal));
						if (better)
						{
							read.RawDrawingNumber = id.Value.Text;
							read.IdConfidence = id.Value.Confidence;
							read.IdFromOcr = true;
						}
					}
					if (discipline.HasValue)
					{
						bool better = !string.IsNullOrWhiteSpace(discipline.Value.Text) && (string.IsNullOrWhiteSpace(read.RawDiscipline) || discipline.Value.Confidence >= read.DisciplineConfidence);
						stats.AddSecondLook(better && !string.Equals(discipline.Value.Text, read.RawDiscipline, StringComparison.Ordinal));
						if (better)
						{
							read.RawDiscipline = discipline.Value.Text;
							read.DisciplineConfidence = discipline.Value.Confidence;
							read.DisciplineFromOcr = true;
						}
					}
					if (title.HasValue)
					{
						bool better = !string.IsNullOrWhiteSpace(title.Value.Text) && (string.IsNullOrWhiteSpace(read.RawTitle) || title.Value.Confidence >= read.TitleConfidence);
						stats.AddSecondLook(better && !string.Equals(title.Value.Text, read.RawTitle, StringComparison.Ordinal));
						if (better)
						{
							read.RawTitle = title.Value.Text;
							read.TitleConfidence = title.Value.Confidence;
							read.TitleFromOcr = true;
						}
					}
					return local;
				},
				local =>
				{
					local.engines?.Dispose();
					local.pages.Dispose();
				});
		}
		finally
		{
			while (spare.TryTake(out OcrEngineSet? unused))
			{
				unused.Dispose();
			}
		}
	}

	// A picture of part of a page for the review window: a helper process draws it when one is free, this process otherwise.
	private static GrayImage? RenderRegion(string path, int pageIndex, FieldRect region, double dpi, string logPath)
	{
		GrayImage? drawn = _renderPool?.TryRender(new RenderRequest(path, pageIndex, region.X1, region.Y1, region.X2, region.Y2, dpi));
		if (drawn != null)
		{
			return drawn;
		}
		drawn = PdfiumPages.Render(path, pageIndex, region.X1, region.Y1, region.X2, region.Y2, dpi, out string? problem);
		if (drawn == null)
		{
			AppLog.TryAppend(logPath, $"{DateTime.Now}: {Path.GetFileName(path)} page {pageIndex + 1} could not be drawn: {problem ?? "the page could not be opened"}");
		}
		return drawn;
	}

	// Turns the per-sheet reads into index rows, in page order. OCR text is cleaned here, with knowledge of the whole set:
	// disciplines and title words are matched against those seen on text-layer sheets, and sheet IDs that break the numbering
	// pattern are repaired from their neighbours.
	private static (List<DrawingIndexItem> rows, List<(string, int)> sheets, List<(string, int)> skipped, List<FlaggedSheet> flagged, List<IndexRow> index) AssembleSheets(SheetRead[] reads, IReadOnlyList<(string path, int page)> sources, bool shortGeneralNumbers, OcrRunStats stats, string logPath, bool finalPass, IReadOnlyList<IndexRow>? firstPass = null, bool forceOcr = false)
	{
		List<DrawingIndexItem> rows = new List<DrawingIndexItem>();
		List<(string, int)> sheets = new List<(string, int)>();
		List<(string, int)> skipped = new List<(string, int)>();
		List<FlaggedSheet> flagged = new List<FlaggedSheet>();
		List<(SheetRead read, int sourceIndex)> data = new List<(SheetRead, int)>();
		for (int i = 0; i < reads.Length; i++)
		{
			SheetRead read = reads[i];
			switch (read.Outcome)
			{
				case SheetOutcome.Skipped:
					skipped.Add((read.SkippedName ?? string.Empty, read.SkippedPages));
					break;
				case SheetOutcome.Dropped:
					break;
				case SheetOutcome.KeptWithoutRow:
					sheets.Add(sources[i]);
					break;
				case SheetOutcome.Cover:
					sheets.Add(sources[i]);
					break;
				default:
					sheets.Add(sources[i]);
					data.Add((read, i));
					break;
			}
		}
		// In folder mode the first kept sheet is the cover even when earlier files were skipped, so it was read like any other.
		int coverSourceIndex = -1;
		if (sheets.Count > 0)
		{
			coverSourceIndex = sources.Select((s, i) => (s, i)).First(x => x.s == sheets[0]).i;
			if (!forceOcr)
				data.RemoveAll(d => d.sourceIndex == coverSourceIndex);
		}

		// Raw text here; IndexAnalyzer.CleanReadings learns the set from the text-layer fields and cleans the OCR-read ones.
		List<IndexRow> index = data.Select(d => new IndexRow
		{
			Label = d.read.Label,
			Id = d.read.RawDrawingNumber,
			Discipline = d.read.RawDiscipline,
			Title = d.read.RawTitle,
			IdOcr = d.read.IdFromOcr,
			DisciplineOcr = d.read.DisciplineFromOcr,
			TitleOcr = d.read.TitleFromOcr,
			IdSearched = d.read.IdSearched,
			DisciplineSearched = d.read.DisciplineSearched,
			TitleSearched = d.read.TitleSearched,
			IdConfidence = d.read.IdConfidence,
			DisciplineConfidence = d.read.DisciplineConfidence,
			TitleConfidence = d.read.TitleConfidence,
			IdCandidates = d.read.IdFromOcr || d.read.IdSearched ? d.read.IdCandidates : new List<ReadingCandidate>(),
			DisciplineCandidates = d.read.DisciplineFromOcr || d.read.DisciplineSearched ? d.read.DisciplineCandidates : new List<ReadingCandidate>(),
			TitleCandidates = d.read.TitleFromOcr || d.read.TitleSearched ? d.read.TitleCandidates : new List<ReadingCandidate>(),
			Blank = d.read.Blank
		}).ToList();
		OcrVocabulary vocabulary = IndexAnalyzer.CleanReadings(index);
		IndexAnalysisSummary analysis = IndexAnalyzer.Analyze(index, vocabulary, IdExampleSetting);
		if (firstPass != null)
		{
			for (int i = 0; i < index.Count; i++)
			{
				IndexAnalyzer.KeepDisciplineOnDoubt(firstPass[i], index[i]);
			}
			analysis.FlaggedRows = index.Count(r => r.IdUncertain || r.DisciplineUncertain || r.TitleUncertain);
		}
		for (int i = 0; finalPass && i < analysis.IdsRepaired; i++)
		{
			stats.AddIdRepaired();
		}
		if (finalPass)
		AppLog.TryAppend(logPath, $"{DateTime.Now}: Index analysis: {analysis.IdsRepaired} sheet number(s) repaired from numbering patterns, {analysis.TitlesRefined} title(s) refined, {analysis.DisciplinesFilled} discipline(s) inferred, {analysis.FlaggedRows} row(s) flagged for review");

		int sequence = 1;
		if (sheets.Count > 0)
		{
			rows.Add(new DrawingIndexItem
			{
				SeqNo = sequence++,
				DrawingNumber = GeneralDrawingNumber(0, shortGeneralNumbers),
				Discipline = "GENERAL",
				Title = "COVER SHEET",
				SourcePdfPath = sheets[0].Item1,
				SourcePageIndex = sheets[0].Item2
			});
		}
		for (int k = 0; k < data.Count; k++)
		{
			SheetRead read = data[k].read;
			int sourceIndex = data[k].sourceIndex;
			IndexRow analyzed = index[k];
			string id = analyzed.Id;
			string discipline = analyzed.Discipline;
			string title = analyzed.Title;
			id = id.Replace('£', 'E');
			id = id.Replace("/", string.Empty);
			id = id.Replace("=", string.Empty).Replace("%", string.Empty);
			id = CollapseConsecutiveDashes(NormalizeDashesToEnDash(id));
			title = NormalizeDashesToEnDash(title);
			if (read.TitleFromOcr)
			{
				title = CollapseConsecutiveDashes(title);
			}
			if (string.IsNullOrWhiteSpace(id))
			{
				id = "[NOT FOUND]";
			}
			if (string.IsNullOrWhiteSpace(title))
			{
				title = read.Blank ? "[BLANK PAGE]" : "[DESCRIPTION NOT FOUND]";
			}
			bool idUncertain = analyzed.IdUncertain && id != "[NOT FOUND]";
			bool disciplineUncertain = analyzed.DisciplineUncertain;
			bool titleUncertain = analyzed.TitleUncertain && title != "[DESCRIPTION NOT FOUND]";
			bool idBlank = id == "[NOT FOUND]";
			bool titleBlank = title == "[DESCRIPTION NOT FOUND]";
			bool disciplineBlank = string.IsNullOrWhiteSpace(discipline);
			bool wantId = !read.Blank && read.NeededOcr && (idUncertain || idBlank) && (read.IdFromOcr || idBlank);
			bool wantDiscipline = !read.Blank && read.NeededOcr && (disciplineUncertain || disciplineBlank) && (read.DisciplineFromOcr || disciplineBlank);
			bool wantTitle = !read.Blank && read.NeededOcr && (titleUncertain || titleBlank) && (read.TitleFromOcr || titleBlank);
			if (wantId || wantDiscipline || wantTitle)
			{
				flagged.Add(new FlaggedSheet(read, sourceIndex, wantId, wantDiscipline, wantTitle));
			}
			if (read.Blank && finalPass)
			{
				AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR {read.Label}: the title block area is empty, so this page looks blank and nothing was read from it");
			}
			if (read.NeededOcr && !read.Blank)
			{
				bool missing = id == "[NOT FOUND]" || title == "[DESCRIPTION NOT FOUND]" || string.IsNullOrWhiteSpace(discipline);
				if (missing && finalPass)
				{
					stats.AddStillMissing();
				}
				bool doubtful = idUncertain || disciplineUncertain || titleUncertain;
				if ((doubtful || missing) && finalPass)
				{
					string description = $"{read.Label}: {id} | {discipline} | {title}";
					if (doubtful)
					{
						stats.AddLowConfidence(description);
					}
					if (idUncertain)
					{
						AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR candidates for sheet number of {read.Label}: " + string.Join(" | ", read.IdCandidates.Select(c => $"{c.Text.Replace('\n', ' ')}@{c.Confidence:0}{(c.Large ? "L" : string.Empty)}")));
					}
					string why = analyzed.Reasons.Count > 0 ? string.Join("; ", analyzed.Reasons) : (missing ? "field missing" : "low confidence");
					AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR sheet needs review ({why}) - {description}");
				}
				if (finalPass)
				AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR {read.Label}: id=[{id}] (c{analyzed.IdConfidence:0}) discipline=[{discipline}] (c{analyzed.DisciplineConfidence:0}) title=[{title}] (c{read.TitleConfidence:0})");
			}
			rows.Add(new DrawingIndexItem
			{
				SeqNo = sequence++,
				DrawingNumber = id,
				Discipline = discipline,
				Title = title,
				SourcePdfPath = sources[sourceIndex].path,
				SourcePageIndex = sources[sourceIndex].page,
				DrawingNumberUncertain = idUncertain,
				DisciplineUncertain = disciplineUncertain,
				TitleUncertain = titleUncertain,
				Note = string.Join("; ", analyzed.Reasons),
				PageWidth = read.PageWidth,
				PageHeight = read.PageHeight,
				UsesMovedBoxes = read.Reading?.Relocated == true
			});
		}
		return (rows, sheets, skipped, flagged, index);
	}

	private static string ScoreOcrEvaluation(string path, SheetRead[] reads, List<DrawingIndexItem> rows, string logPath)
	{
		void Log(string text) => AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR evaluation: {text}");
		string summary;
		try
		{
			// Load the answer key only after OCR, retries and cross-sheet analysis have finished.
			var truth = OcrEvaluation.Read(path, reads.Length);
			if (truth == null || truth.Count == 0)
			{
				summary = "OCR ran, but no verified labels were embedded in the combined PDF. No accuracy score was calculated.";
			}
			else
			{
				var results = new Dictionary<EvaluationKey, EvaluationReading>();
				foreach (DrawingIndexItem row in rows.Skip(1))
				{
					if (!reads[row.SourcePageIndex].RenderedForOcr)
						continue;
					int page = row.SourcePageIndex + 1;
					bool idMissing = row.DrawingNumber == "[NOT FOUND]";
					bool titleMissing = row.Title is "[DESCRIPTION NOT FOUND]" or "[BLANK PAGE]";
					results[new(page, EvaluationField.SheetId)] = new(idMissing ? "" : row.DrawingNumber, row.DrawingNumberUncertain || idMissing);
					results[new(page, EvaluationField.Discipline)] = new(row.Discipline, row.DisciplineUncertain || string.IsNullOrWhiteSpace(row.Discipline));
					results[new(page, EvaluationField.Title)] = new(titleMissing ? "" : row.Title, row.TitleUncertain || titleMissing);
				}
				summary = "Forced OCR, scored before manual review:\n" + OcrEvaluation.Score(truth, results, Log);
			}
		}
		catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or
			PdfSharp.Pdf.IO.PdfReaderException or InvalidOperationException or FormatException or KeyNotFoundException)
		{
			summary = "No accuracy score was calculated. Could not read the verified OCR labels: " + ex.Message;
		}
		Log(summary.Replace('\n', ' '));
		return summary;
	}
}
