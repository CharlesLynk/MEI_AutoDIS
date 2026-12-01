using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MbrohDrawingIndexCreator;

// What was read from one sheet. Text is as found; the index analysis cleans OCR text later, once the whole set is known.
internal sealed class SheetReading
{
	// The page could not be opened at all.
	internal bool Unreadable;

	// Pages in the file; with NotASheet set, the file was left unread because a sheet file holds exactly one page.
	internal int PageCount;
	internal bool NotASheet;
	internal double PageWidth;
	internal double PageHeight;
	internal string Id = string.Empty;
	internal string Discipline = string.Empty;
	internal string Title = string.Empty;
	internal bool IdFromOcr;
	internal bool DisciplineFromOcr;
	internal bool TitleFromOcr;

	// Found by searching outwards from the template's box (text layer or OCR) rather than at the box.
	internal bool IdSearched;
	internal bool DisciplineSearched;
	internal bool TitleSearched;
	internal double IdConfidence = 100;
	internal double DisciplineConfidence = 100;
	internal double TitleConfidence = 100;

	// At least one field had no text at its box, so the sheet went on to OCR and the outward search.
	internal bool NeededOcr;
	internal bool RenderedForOcr;

	// Nothing is drawn or written anywhere near the fields (a blank page in the set).
	internal bool Blank;

	// Fields that had no text at their box (and so went on to OCR and the search around it).
	internal bool IdNeeded;
	internal bool DisciplineNeeded;
	internal bool TitleNeeded;

	// Nothing was drawn at the boxes OCR looked at; the page is blank if nothing is found around them either.
	internal bool BlankAtBoxes;

	// The wider area around the boxes has been dealt with (searched, or found not to need it).
	internal bool SearchedAround;

	// Read with the template's boxes moved to where the set keeps its fields (see FieldRelocation).
	internal bool Relocated;

	// Every distinct reading of a field, for the index analysis to choose between.
	internal List<ReadingCandidate> IdCandidates = new List<ReadingCandidate>();
	internal List<ReadingCandidate> DisciplineCandidates = new List<ReadingCandidate>();
	internal List<ReadingCandidate> TitleCandidates = new List<ReadingCandidate>();
}

// A worker of the relocation step (FieldRelocation) over a list of sheets: reads through its own page reader and OCR engine.
internal sealed class SheetRelocationWorker : IRelocationWorker
{
	private readonly IPageReader _pages;
	private readonly IDisposable? _ownedPages;
	private readonly OcrEngineSet? _engines;
	private readonly bool _ownsEngines;
	private readonly IReadOnlyList<(string path, int page)> _sources;
	private readonly OcrPresetSettings _preset;
	private readonly bool _forceOcr;
	private readonly bool _singlePageFiles;
	private readonly string _logPath;
	private readonly OrientationMemory _memory;

	// Counted apart from the run's own figures, which the first reading of every sheet has already filled in.
	private readonly OcrRunStats _stats = new OcrRunStats();

	// Something else to dispose of with the worker (a page reader wrapped by the one the worker reads through).
	internal IDisposable? Also { get; init; }

	// The run's own figures, which the search around the boxes completes.
	private readonly OcrRunStats _runStats;

	internal SheetRelocationWorker(IPageReader pages, bool ownsPages, OcrEngineSet? engines, bool ownsEngines, IReadOnlyList<(string path, int page)> sources, OcrPresetSettings preset, bool forceOcr, bool singlePageFiles, string logPath, OrientationMemory memory, OcrRunStats runStats)
	{
		_runStats = runStats;
		_pages = pages;
		_ownedPages = ownsPages ? pages as IDisposable : null;
		_engines = engines;
		_ownsEngines = ownsEngines;
		_sources = sources;
		_preset = preset;
		_forceOcr = forceOcr;
		_singlePageFiles = singlePageFiles;
		_logPath = logPath;
		_memory = memory;
	}

	public SheetReading? Read(int sheet, TemplateFields template) =>
		SheetReader.Read(_pages, _sources[sheet].path, _sources[sheet].page, template, _engines, _preset, _forceOcr, _stats, _logPath, _memory, _singlePageFiles, false);

	public void SearchAround(int sheet, TemplateFields template, SheetReading reading) =>
		SheetReader.SearchAround(_pages, _sources[sheet].path, _sources[sheet].page, template, reading, _engines, _preset, _runStats, _logPath, _memory);

	public List<FieldCandidate> Candidates(int sheet, OcrFieldKind kind, TemplateFields template) =>
		SheetReader.Candidates(_pages, _sources[sheet].path, _sources[sheet].page, template, kind, _engines, _preset, _memory);

	public void Dispose()
	{
		_ownedPages?.Dispose();
		Also?.Dispose();
		if (_ownsEngines)
		{
			_engines?.Dispose();
		}
	}
}

// Reads the three fields of one sheet, starting at the template's boxes and working outwards:
//   1. the text layer inside each box;
//   2. OCR of the area at each box that has no text (CAD lettering drawn as strokes, scans);
//   3. the text layer around the box, for the nearest text that reads like the field;
//   4. OCR of the wider area around the box.
// Steps 3 and 4 only run for fields the earlier steps left empty or unreadable, and what they find is marked as searched so the
// index analysis can check it against the rest of the set and flag it for review. Lettering may run level or upright.
internal static class SheetReader
{
	private static readonly OcrFieldKind[] Kinds = { OcrFieldKind.SheetId, OcrFieldKind.Discipline, OcrFieldKind.Title };

	// How far beyond the search windows the text layer is fetched. A window's edge cuts through words; with this much to spare, a
	// word whose middle lies inside a window is always whole.
	private const double TextMargin = 144.0;

	private static List<FieldRect> Windows(TemplateFields fields)
	{
		// Without a page size the windows are simply not clipped; the page ends where it ends.
		double width = fields.PageWidth > 0.0 ? fields.PageWidth : 1.0e6;
		double height = fields.PageHeight > 0.0 ? fields.PageHeight : 1.0e6;
		return Kinds.Select(kind => TextFieldFinder.SearchWindow(fields.Box(kind), width, height))
			.Select(w => new FieldRect(w.X1 - TextMargin, w.Y1 - TextMargin, w.X2 + TextMargin, w.Y2 + TextMargin)).ToList();
	}

	private static string Flatten(string text) => string.IsNullOrEmpty(text) ? text : Regex.Replace(Regex.Replace(text, "\\s*[\\r\\n]+\\s*", " "), " {2,}", " ").Trim();

	// singlePageFiles: the sheets are separate files, and a file that does not hold exactly one page is not a sheet.
	// searchWide: step 4 is done now; false leaves it for SearchAround, after the set as a whole has been checked (FieldRelocation).
	internal static SheetReading Read(IPageReader pages, string path, int pageIndex, TemplateFields template, OcrEngineSet? engines, OcrPresetSettings preset, bool forceOcr, OcrRunStats stats, string logPath, OrientationMemory memory, bool singlePageFiles = false, bool searchWide = true)
	{
		SheetReading reading = new SheetReading();
		string label = $"{Path.GetFileName(path)} page {pageIndex + 1}";
		var timer = Diagnostics.Start(); // DIAG
		TemplateFields fields = template;
		PageText? page = pages.ReadText(path, pageIndex, Windows(fields));
		if (page == null)
		{
			reading.Unreadable = true;
			return reading;
		}
		reading.PageCount = page.PageCount;
		if (singlePageFiles && page.PageCount != 1)
		{
			reading.NotASheet = true;
			return reading;
		}
		TemplateFields scaled = template.ForPage(page.Width, page.Height);
		if (!ReferenceEquals(scaled, template))
		{
			fields = scaled;
			page = pages.ReadText(path, pageIndex, Windows(fields)) ?? page;
		}
		reading.PageWidth = page.Width;
		reading.PageHeight = page.Height;
		Diagnostics.Split("open sheet", timer, label); // DIAG

		// 1. The text layer at the boxes.
		List<TextWord> words = forceOcr ? new List<TextWord>() : TextLayer.Words(page.Glyphs);
		Dictionary<OcrFieldKind, TextFind> inBox = Kinds.ToDictionary(kind => kind, kind => TextFieldFinder.InBox(words, fields.Box(kind), kind));
		string id = Flatten(inBox[OcrFieldKind.SheetId].Text);
		string discipline = Flatten(inBox[OcrFieldKind.Discipline].Text).Trim(' ', '\t', '|');
		string title = Flatten(inBox[OcrFieldKind.Title].Text);
		if (title.Length > 0)
		{
			title = TextFieldFinder.StripLeadingDuplicate(title, inBox[OcrFieldKind.Title].Words, discipline, inBox[OcrFieldKind.Discipline].Words);
			title = TextFieldFinder.StripLeadingDuplicate(title, inBox[OcrFieldKind.Title].Words, id, inBox[OcrFieldKind.SheetId].Words);
		}
		foreach (OcrFieldKind kind in Kinds)
		{
			if (inBox[kind].Found)
			{
				memory.Note(kind, inBox[kind].Quadrant);
			}
		}
		reading.Id = id;
		reading.Discipline = discipline;
		reading.Title = title;
		Diagnostics.Split("field lookup", timer, label); // DIAG
		bool needId = string.IsNullOrWhiteSpace(id);
		bool needDiscipline = string.IsNullOrWhiteSpace(discipline);
		bool needTitle = string.IsNullOrWhiteSpace(title);
		reading.NeededOcr = needId || needDiscipline || needTitle;
		if (!reading.NeededOcr)
		{
			return reading;
		}
		stats.AddNeedingOcr();

		// 2. OCR at the boxes.
		FieldReadings near = new FieldReadings();
		bool rendered = false;
		if (engines != null)
		{
			rendered = OcrSheetReader.ReadFields(engines, preset, false, pages, page, stats, path, pageIndex, fields, needId, needDiscipline, needTitle, false, logPath, near, memory);
			if (rendered && !near.Blank)
			{
				Take(reading, near, needId, needDiscipline, needTitle, false);
			}
		}
		Diagnostics.Split("ocr at the boxes", timer, label); // DIAG
		bool StillOpen(OcrFieldKind kind) => kind switch
		{
			OcrFieldKind.SheetId => needId && !OcrFieldRecognizer.IsPlausible(reading.Id, kind),
			OcrFieldKind.Discipline => needDiscipline && !OcrFieldRecognizer.IsPlausible(reading.Discipline, kind),
			_ => needTitle && !OcrFieldRecognizer.IsPlausible(reading.Title, kind)
		};

		// 3. The text layer around the boxes.
		bool foundByText = false;
		if (words.Count > 0 && Kinds.Any(StillOpen))
		{
			HashSet<TextWord> taken = new HashSet<TextWord>(inBox.Values.SelectMany(find => find.Words));
			foreach (OcrFieldKind kind in Kinds.Where(StillOpen).ToList())
			{
				FieldRect box = fields.Box(kind);
				TextFind found = TextFieldFinder.Search(words, box, TextFieldFinder.SearchWindow(box, page.Width, page.Height), kind, taken, Kinds.Where(other => other != kind).Select(fields.Box).ToList());
				if (!found.Found)
				{
					continue;
				}
				foundByText = true;
				foreach (TextWord word in found.Words)
				{
					taken.Add(word);
				}
				memory.Note(kind, found.Quadrant);
				switch (kind)
				{
					case OcrFieldKind.SheetId:
						reading.Id = Flatten(found.Text);
						reading.IdFromOcr = false;
						reading.IdSearched = true;
						reading.IdConfidence = 100;
						reading.IdCandidates = found.Alternatives;
						break;
					case OcrFieldKind.Discipline:
						reading.Discipline = Flatten(found.Text);
						reading.DisciplineFromOcr = false;
						reading.DisciplineSearched = true;
						reading.DisciplineConfidence = 100;
						reading.DisciplineCandidates = found.Alternatives;
						break;
					default:
						reading.Title = Flatten(found.Text);
						reading.TitleFromOcr = false;
						reading.TitleSearched = true;
						reading.TitleConfidence = 100;
						reading.TitleCandidates = found.Alternatives;
						break;
				}
			}
		}
		Diagnostics.Split("text search around the boxes", timer, label); // DIAG
		reading.IdNeeded = needId;
		reading.DisciplineNeeded = needDiscipline;
		reading.TitleNeeded = needTitle;
		reading.RenderedForOcr = rendered;
		reading.BlankAtBoxes = rendered && near.Blank;
		if (!rendered && engines != null && !foundByText)
		{
			stats.AddRenderFailure();
		}
		// 4. OCR of the wider area, for what is still open (now, or after the set as a whole has been checked).
		if (searchWide)
		{
			SearchAround(pages, page, fields, reading, engines, preset, stats, path, pageIndex, logPath, memory);
		}
		return reading;
	}

	private static bool Open(SheetReading reading, OcrFieldKind kind) => kind switch
	{
		OcrFieldKind.SheetId => reading.IdNeeded && !OcrFieldRecognizer.IsPlausible(reading.Id, kind),
		OcrFieldKind.Discipline => reading.DisciplineNeeded && !OcrFieldRecognizer.IsPlausible(reading.Discipline, kind),
		_ => reading.TitleNeeded && !OcrFieldRecognizer.IsPlausible(reading.Title, kind)
	};

	// True when a field of the sheet has nothing readable yet and OCR could still look around its box.
	internal static bool HasOpenFields(SheetReading reading) => !reading.Unreadable && !reading.NotASheet && !reading.SearchedAround && reading.RenderedForOcr && Kinds.Any(kind => Open(reading, kind));

	// Step 4 for a sheet read earlier without it: OCR of the wider area around the boxes whose fields are still open.
	internal static void SearchAround(IPageReader pages, string path, int pageIndex, TemplateFields template, SheetReading reading, OcrEngineSet? engines, OcrPresetSettings preset, OcrRunStats stats, string logPath, OrientationMemory memory)
	{
		if (!HasOpenFields(reading) || engines == null)
		{
			Finish(reading, true, stats);
			return;
		}
		PageText? page = pages.ReadText(path, pageIndex, Windows(template));
		if (page == null)
		{
			Finish(reading, true, stats);
			return;
		}
		SearchAround(pages, page, template.ForPage(page.Width, page.Height), reading, engines, preset, stats, path, pageIndex, logPath, memory);
	}

	private static void SearchAround(IPageReader pages, PageText page, TemplateFields fields, SheetReading reading, OcrEngineSet? engines, OcrPresetSettings preset, OcrRunStats stats, string path, int pageIndex, string logPath, OrientationMemory memory)
	{
		bool wideBlank = true;
		if (engines != null && HasOpenFields(reading))
		{
			var timer = Diagnostics.Start(); // DIAG
			FieldReadings wide = new FieldReadings();
			bool wideId = Open(reading, OcrFieldKind.SheetId), wideDiscipline = Open(reading, OcrFieldKind.Discipline), wideTitle = Open(reading, OcrFieldKind.Title);
			bool ok = OcrSheetReader.ReadFields(engines, preset, false, pages, page, stats, path, pageIndex, fields, wideId, wideDiscipline, wideTitle, true, logPath, wide, memory);
			wideBlank = !ok || wide.Blank;
			if (ok && !wide.Blank)
			{
				bool takeId = wideId && wide.Id.HasValue && OcrFieldRecognizer.IsPlausible(wide.Id.Value.Text, OcrFieldKind.SheetId);
				bool takeDiscipline = wideDiscipline && wide.Discipline.HasValue && OcrFieldRecognizer.IsPlausible(wide.Discipline.Value.Text, OcrFieldKind.Discipline);
				bool takeTitle = wideTitle && wide.Title.HasValue && OcrFieldRecognizer.IsPlausible(wide.Title.Value.Text, OcrFieldKind.Title);
				Take(reading, wide, takeId, takeDiscipline, takeTitle, true);
			}
			Diagnostics.Split("ocr around the boxes", timer, $"{System.IO.Path.GetFileName(path)} page {pageIndex + 1}"); // DIAG
		}
		Finish(reading, wideBlank, stats);
	}

	// A page with nothing at its boxes is only called blank when there is nothing around them either, in text or in ink.
	internal static void Finish(SheetReading reading, bool nothingAround, OcrRunStats stats)
	{
		if (reading.SearchedAround)
		{
			return;
		}
		reading.SearchedAround = true;
		bool nothingRead = string.IsNullOrWhiteSpace(reading.Id) && string.IsNullOrWhiteSpace(reading.Discipline) && string.IsNullOrWhiteSpace(reading.Title);
		if (reading.BlankAtBoxes && nothingAround && nothingRead)
		{
			reading.Blank = true;
			stats.AddBlank();
		}
		else if (reading.RenderedForOcr)
		{
			stats.AddAttempted();
		}
	}

	private static List<ReadingCandidate> Candidates(List<OcrFieldResult> all) => all.Select(r => new ReadingCandidate(r.Text, r.Confidence, r.Large)).ToList();

	private static void Take(SheetReading reading, FieldReadings read, bool id, bool discipline, bool title, bool searched)
	{
		if (id && read.Id.HasValue)
		{
			reading.Id = read.Id.Value.Text;
			reading.IdFromOcr = true;
			reading.IdSearched = searched;
			reading.IdConfidence = read.Id.Value.Confidence;
			reading.IdCandidates = searched ? reading.IdCandidates.Concat(Candidates(read.IdAll)).ToList() : Candidates(read.IdAll);
		}
		if (discipline && read.Discipline.HasValue)
		{
			reading.Discipline = read.Discipline.Value.Text;
			reading.DisciplineFromOcr = true;
			reading.DisciplineSearched = searched;
			reading.DisciplineConfidence = read.Discipline.Value.Confidence;
			reading.DisciplineCandidates = searched ? reading.DisciplineCandidates.Concat(Candidates(read.DisciplineAll)).ToList() : Candidates(read.DisciplineAll);
		}
		if (title && read.Title.HasValue)
		{
			reading.Title = read.Title.Value.Text;
			reading.TitleFromOcr = true;
			reading.TitleSearched = searched;
			reading.TitleConfidence = read.Title.Value.Confidence;
			reading.TitleCandidates = searched ? reading.TitleCandidates.Concat(Candidates(read.TitleAll)).ToList() : Candidates(read.TitleAll);
		}
	}

	// Everything lettered around one field's box, each line with where it lies relative to the box (see FieldRelocation). From the
	// text layer when that holds anything field-like there; by OCR otherwise.
	internal static List<FieldCandidate> Candidates(IPageReader pages, string path, int pageIndex, TemplateFields template, OcrFieldKind kind, OcrEngineSet? engines, OcrPresetSettings preset, OrientationMemory memory)
	{
		List<FieldCandidate> candidates = new List<FieldCandidate>();
		PageText? page = pages.ReadText(path, pageIndex, Windows(template));
		if (page == null)
		{
			return candidates;
		}
		TemplateFields fields = template.ForPage(page.Width, page.Height);
		if (!ReferenceEquals(fields, template))
		{
			page = pages.ReadText(path, pageIndex, Windows(fields)) ?? page;
		}
		FieldRect box = fields.Box(kind);
		FieldRect window = TextFieldFinder.SearchWindow(box, page.Width, page.Height);
		bool fieldLike = false;
		foreach (TextRun run in TextLayer.Lines(TextLayer.Words(page.Glyphs).Where(w => w.CenterX >= window.X1 && w.CenterX <= window.X2 && w.CenterY >= window.Y1 && w.CenterY <= window.Y2), 2.5))
		{
			(double boxAlong0, _, double boxUp0, double boxUp1) = TextFrame.Of(run.Quadrant, box);
			string text = run.Text;
			candidates.Add(new FieldCandidate(text, 100.0, run.Along0 - boxAlong0, (run.Up0 + run.Up1) / 2.0 - (boxUp0 + boxUp1) / 2.0, run.Along1 - run.Along0, run.Height, run.Quadrant, true));
			fieldLike |= OcrFieldRecognizer.IsPlausible(text, kind) && !TitleBlockTerms.IsCaption(text) && !TitleBlockTerms.IsDateOrScale(text);
		}
		if (!fieldLike && engines != null)
		{
			candidates.AddRange(OcrSheetReader.ReadCandidates(engines, preset, pages, page, path, pageIndex, fields, kind, memory));
		}
		return candidates;
	}

	// A second, finer look at fields still in doubt after the whole index was analysed (the Thorough preset, with the large model).
	internal static bool ReadAgain(IPageReader pages, string path, int pageIndex, TemplateFields template, OcrEngineSet engines, OcrPresetSettings preset, bool id, bool discipline, bool title, OcrRunStats stats, string logPath, FieldReadings result, OrientationMemory memory)
	{
		PageText? page = pages.ReadText(path, pageIndex, Windows(template));
		if (page == null)
		{
			return false;
		}
		TemplateFields fields = template.ForPage(page.Width, page.Height);
		return OcrSheetReader.ReadFields(engines, preset, true, pages, page, stats, path, pageIndex, fields, id, discipline, title, false, logPath, result, memory) && !result.Blank;
	}
}
