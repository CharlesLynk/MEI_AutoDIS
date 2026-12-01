using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MbrohDrawingIndexCreator;
using Tesseract;

// Whole-set bench: reads every sheet of a combined PDF with the app's own reading code (OcrSheetReader), runs the app's index
// analysis over the result and scores it against hand-read answers. See tools\bench\README.md.
internal static class Program
{
	private sealed class Candidate
	{
		public string Text { get; set; } = string.Empty;
		public double Confidence { get; set; }
	}

	private sealed class FieldReading
	{
		public string Text { get; set; } = string.Empty;
		public double Confidence { get; set; } = 100.0;
		public bool Ocr { get; set; }
		public bool Searched { get; set; }
		public List<Candidate> Candidates { get; set; } = new List<Candidate>();
	}

	private sealed class PageReading
	{
		public int Page { get; set; }
		public bool Blank { get; set; }
		public bool NeededOcr { get; set; }
		public bool Rendered { get; set; }
		public FieldReading Id { get; set; } = new FieldReading();
		public FieldReading Discipline { get; set; } = new FieldReading();
		public FieldReading Title { get; set; } = new FieldReading();
	}

	private sealed class ReadingsFile
	{
		public string Pdf { get; set; } = string.Empty;
		public string Engine { get; set; } = string.Empty;
		public string Preset { get; set; } = string.Empty;
		public int Workers { get; set; }
		public double ReadSeconds { get; set; }
		public string Notes { get; set; } = string.Empty;
		public List<PageReading> Pages { get; set; } = new List<PageReading>();
	}

	// Counts the calls and the time spent inside an engine, and can save every picture it is given.
	private sealed class MeasuredEngine : IOcrEngine
	{
		internal static long Ticks;
		internal static int Calls;
		internal static string? DumpFolder;
		[ThreadStatic] internal static int CurrentPage;
		[ThreadStatic] private static int _sequence;
		[ThreadStatic] private static int _sequencePage;

		private readonly IOcrEngine _inner;

		internal MeasuredEngine(IOcrEngine inner) => _inner = inner;

		public string Name => _inner.Name;

		public bool ReadsBlocks => _inner.ReadsBlocks;

		public (string Text, double Confidence) Read(GrayImage image, bool block)
		{
			long start = Stopwatch.GetTimestamp();
			(string Text, double Confidence) result = _inner.Read(image, block);
			Interlocked.Add(ref Ticks, Stopwatch.GetTimestamp() - start);
			Interlocked.Increment(ref Calls);
			if (DumpFolder != null)
			{
				if (_sequencePage != CurrentPage)
				{
					_sequencePage = CurrentPage;
					_sequence = 0;
				}
				string name = Path.Combine(DumpFolder, $"p{CurrentPage:000}_{_sequence++:00}");
				SavePng(image, name + ".png");
				File.WriteAllText(name + ".txt", $"{result.Text}\n@{result.Confidence:0.0} {(block ? "block" : "line")} {image.Width}x{image.Height}");
			}
			return result;
		}

		public void Dispose() => _inner.Dispose();
	}

	private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };

	private static int Main(string[] args)
	{
		// The bench starts copies of itself as page helpers, as the app does.
		if (args.Length > 0 && args[0] == RenderHelper.Switch)
		{
			return RenderHelper.RunHelper();
		}
		if (args.Length == 0 || args[0] is not ("read" or "score"))
		{
			Console.Error.WriteLine("Usage:");
			Console.Error.WriteLine("  setbench read  [--engine tess|tess-best|paddle-small|paddle-medium] [--preset Balanced] [--workers N] [--pdf file] [--pages a-b,c] [--rows|--layout] [--shift dx,dy] [--out readings.json] [--dump folder] [score options]");
			Console.Error.WriteLine("  setbench score <readings.json> [--merge other.json] [--truth file]... [--verbose] [--result file]");
			Console.Error.WriteLine("Field boxes default to the Bachman template; override with --id/--discipline/--title x1,y1,x2,y2 (PDF points from the bottom-left).");
			return 2;
		}
		Diagnostics.Enabled = false;
		Dictionary<string, List<string>> options = ParseOptions(args.Skip(1).ToArray(), out List<string> positional);
		string Option(string name, string fallback) => options.TryGetValue(name, out List<string>? values) ? values[^1] : fallback;
		try
		{
			ReadingsFile readings;
			if (args[0] == "read")
			{
				readings = ReadSet(Option, options.ContainsKey("dump") ? Option("dump", string.Empty) : null);
				if (options.ContainsKey("out"))
				{
					File.WriteAllText(Option("out", string.Empty), JsonSerializer.Serialize(readings, Json), new UTF8Encoding(false));
				}
			}
			else
			{
				if (positional.Count != 1)
				{
					Console.Error.WriteLine("score needs one readings file.");
					return 2;
				}
				readings = Load(positional[0]);
				foreach (string other in options.GetValueOrDefault("merge") ?? new List<string>())
				{
					Merge(readings, Load(other));
				}
			}
			List<string> truthFiles = options.GetValueOrDefault("truth") ?? DefaultTruthFiles();
			Score(readings, truthFiles, options.ContainsKey("verbose"), options.ContainsKey("result") ? Option("result", string.Empty) : null);
			return 0;
		}
		catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or FormatException or TesseractException or ArgumentException)
		{
			Console.Error.WriteLine(ex.Message);
			return 1;
		}
	}

	private static Dictionary<string, List<string>> ParseOptions(string[] args, out List<string> positional)
	{
		Dictionary<string, List<string>> options = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
		positional = new List<string>();
		for (int i = 0; i < args.Length; i++)
		{
			if (!args[i].StartsWith("--", StringComparison.Ordinal))
			{
				positional.Add(args[i]);
				continue;
			}
			string name = args[i].Substring(2);
			bool hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
			if (!options.TryGetValue(name, out List<string>? values))
			{
				options[name] = values = new List<string>();
			}
			values.Add(hasValue ? args[++i] : "true");
		}
		return options;
	}

	private static List<string> DefaultTruthFiles()
	{
		string[] candidates =
		{
			Path.Combine(Path.GetTempPath(), "gt", "truth.txt"),
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "My_Scripts_Apps", "AutoDIS", "review", "bachman", "20261125-batch-01", "bachman-batch-01.txt")
		};
		return candidates.Where(File.Exists).ToList();
	}

	private static ReadingsFile Load(string path) => JsonSerializer.Deserialize<ReadingsFile>(File.ReadAllText(path), Json) ?? throw new InvalidDataException($"{path} holds no readings.");

	// Adds another run's readings of the same pages as further candidates, so the analysis chooses among both engines' readings.
	private static void Merge(ReadingsFile into, ReadingsFile other)
	{
		Dictionary<int, PageReading> byPage = other.Pages.ToDictionary(p => p.Page);
		foreach (PageReading page in into.Pages)
		{
			if (!byPage.TryGetValue(page.Page, out PageReading? extra))
			{
				continue;
			}
			foreach ((FieldReading mine, FieldReading theirs) in new[] { (page.Id, extra.Id), (page.Discipline, extra.Discipline), (page.Title, extra.Title) })
			{
				if (mine.Ocr && theirs.Ocr)
				{
					mine.Candidates.AddRange(theirs.Candidates);
				}
			}
		}
		into.Engine += " + " + other.Engine;
	}

	private static FieldRect ParseRect(string text)
	{
		double[] v = text.Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
		if (v.Length != 4)
		{
			throw new FormatException("A field box needs four numbers: x1,y1,x2,y2.");
		}
		return new FieldRect(Math.Min(v[0], v[2]), Math.Min(v[1], v[3]), Math.Max(v[0], v[2]), Math.Max(v[1], v[3]));
	}

	private static HashSet<int>? ParsePages(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}
		HashSet<int> pages = new HashSet<int>();
		foreach (string part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
		{
			string[] ends = part.Split('-');
			int from = int.Parse(ends[0], CultureInfo.InvariantCulture);
			int to = ends.Length > 1 ? int.Parse(ends[1], CultureInfo.InvariantCulture) : from;
			for (int p = from; p <= to; p++)
			{
				pages.Add(p);
			}
		}
		return pages;
	}

	private static ReadingsFile ReadSet(Func<string, string, string> option, string? dumpFolder)
	{
		string pdf = Path.GetFullPath(option("pdf", Path.Combine(Path.GetTempPath(), "bachdata", "bach.pdf")));
		string engineName = option("engine", "tess");
		OcrPresetSettings preset = OcrPresets.Get(Enum.Parse<OcrPreset>(option("preset", "Balanced"), true));
		int workers = int.Parse(option("workers", Math.Max(1, Environment.ProcessorCount / 2).ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
		// The Bachman template (the same boxes the earlier bench tools use).
		FieldRect idRect = ParseRect(option("id", "1937.43,65.46,2000.94,83.16"));
		FieldRect disciplineRect = ParseRect(option("discipline", "2023.8,258.61,2413.11,275.31"));
		FieldRect titleRect = ParseRect(option("title", "2023.8,208.17,2413.11,258.61"));
		// --shift dx,dy moves all three boxes (points; up is positive), to see how far a template may be off before readings suffer.
		if (option("shift", string.Empty) is { Length: > 0 } shift)
		{
			double[] by = shift.Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
			FieldRect Moved(FieldRect r) => new FieldRect(r.X1 + by[0], r.Y1 + by[1], r.X2 + by[0], r.Y2 + by[1]);
			(idRect, disciplineRect, titleRect) = (Moved(idRect), Moved(disciplineRect), Moved(titleRect));
		}
		HashSet<int>? only = ParsePages(option("pages", string.Empty));
		// By default a line reader uses the layout finder and Tesseract the earlier row clean-up, as in the app. --rows and --layout force one.
		OcrFieldRecognizer.LayoutOverride = option("rows", "false") == "true" ? false : option("layout", "false") == "true" ? true : null;
		OcrFieldRecognizer.ThickenHairlines = option("no-thicken", "false") != "true";
		// --line-variants Plain,Thick: how a line reader takes the lettering on its first read (every one listed is read).
		if (option("line-variants", string.Empty) is { Length: > 0 } variants)
		{
			OcrFieldRecognizer.LineReaderFirstPass = variants.Split(',').Select(v => Enum.Parse<OcrVariant>(v, true)).ToArray();
		}
		if (dumpFolder != null)
		{
			Directory.CreateDirectory(dumpFolder);
			MeasuredEngine.DumpFolder = dumpFolder;
			// Each field picture as the reader gets it, with the template's box (gray) and the lines found (black frames).
			OcrFieldRecognizer.Trace = (kind, picture, box, layout) =>
			{
				GrayImage marked = new GrayImage(picture.Width, picture.Height, (byte[])picture.Pixels.Clone());
				void Frame(int x0, int y0, int x1, int y1, byte shade)
				{
					for (int x = Math.Max(0, x0); x <= Math.Min(marked.Width - 1, x1); x++)
					{
						if (y0 >= 0 && y0 < marked.Height) marked.Pixels[y0 * marked.Width + x] = shade;
						if (y1 >= 0 && y1 < marked.Height) marked.Pixels[y1 * marked.Width + x] = shade;
					}
					for (int y = Math.Max(0, y0); y <= Math.Min(marked.Height - 1, y1); y++)
					{
						if (x0 >= 0 && x0 < marked.Width) marked.Pixels[y * marked.Width + x0] = shade;
						if (x1 >= 0 && x1 < marked.Width) marked.Pixels[y * marked.Width + x1] = shade;
					}
				}
				Frame((int)(box.Left * picture.Width), (int)(box.Top * picture.Height), (int)(box.Right * picture.Width) - 1, (int)(box.Bottom * picture.Height) - 1, 160);
				foreach (TextLine line in layout.Lines)
				{
					Frame(line.X0 - 2, line.Y0 - 2, line.X1 + 2, line.Y1 + 2, 0);
				}
				string name = Path.Combine(dumpFolder, $"p{MeasuredEngine.CurrentPage:000}_field_{kind}");
				SavePng(marked, name + ".png");
				File.WriteAllLines(name + ".txt", layout.Lines.Select(l => $"line x {l.X0}-{l.X1} y {l.Y0}-{l.Y1} letter height {l.LetterHeight} letters {l.Letters} shapes {l.Blobs.Count}{(l.CutByEdge ? " cut" : string.Empty)}"));
			};
		}
		Environment.SetEnvironmentVariable("OMP_THREAD_LIMIT", "1");
		string logPath = Path.Combine(Path.GetTempPath(), "setbench", "reader.log");
		Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
		File.Delete(logPath);

		Stopwatch startup = Stopwatch.StartNew();
		Func<OcrEngineSet> openEngine = EngineFactory(engineName, out IDisposable? shared);
		using OcrEngineSet probe = openEngine();
		double startupSeconds = startup.Elapsed.TotalSeconds;

		int pageCount = PdfiumPages.PageCount(pdf, out string? openProblem);
		if (pageCount < 0)
		{
			throw new IOException($"{pdf}: {openProblem}");
		}
		PdfiumPages.CloseAll();
		// Page 1 is the cover sheet, which the app does not read.
		List<int> pages = Enumerable.Range(2, pageCount - 1).Where(p => only == null || only.Contains(p)).ToList();
		PageReading[] results = new PageReading[pages.Count];
		SheetReading?[] readings = new SheetReading?[pages.Count];
		OcrRunStats stats = new OcrRunStats();
		// --turns id,discipline,title: the direction each field's lettering runs in (0, 90, 180, 270), as a template may state it; -1 = work it out.
		int[] turns = option("turns", "-1,-1,-1").Split(',').Select(t => int.Parse(t, CultureInfo.InvariantCulture)).ToArray();
		TemplateFields template = new TemplateFields { Id = idRect, Discipline = disciplineRect, Title = titleRect, IdTurn = turns[0], DisciplineTurn = turns[1], TitleTurn = turns[2] };
		// --turned: read the set as if every sheet had an upright title block (pages and boxes turned a quarter counter-clockwise).
		double turnedHeight = 0.0;
		if (option("turned", "false") == "true")
		{
			turnedHeight = PdfiumPages.ReadText(pdf, 1, new[] { new FieldRect(-2, -2, -1, -1) }, out _)?.Height ?? 0.0;
			PdfiumPages.CloseAll();
			template = new TemplateFields { Id = TurnedPageReader.Turn(idRect, turnedHeight), Discipline = TurnedPageReader.Turn(disciplineRect, turnedHeight), Title = TurnedPageReader.Turn(titleRect, turnedHeight), IdTurn = turns[0], DisciplineTurn = turns[1], TitleTurn = turns[2] };
		}
		IPageReader Pages(IPageReader inner) => turnedHeight > 0.0 ? new TurnedPageReader(inner, turnedHeight) : inner;
		bool forceOcr = option("force-ocr", "false") == "true";
		// Pages come from helper processes, one per worker, as in the app; --inprocess reads them in this process (one at a time).
		using RenderPool? pool = option("inprocess", "false") == "true" ? null : new RenderPool(workers, () => new ProcessRenderConnection(m => AppLog.TryAppend(logPath, m)), m => AppLog.TryAppend(logPath, m));
		OrientationMemory memory = new OrientationMemory();
		int next = -1;
		long pageTicks = 0;
		long sourceTicks = 0;
		int renders = 0;
		int texts = 0;
		OcrFieldRecognizer.ResetScaleStats();
		Stopwatch wall = Stopwatch.StartNew();
		Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, _ =>
		{
			using PooledPageReader source = new PooledPageReader(pool, m => AppLog.TryAppend(logPath, m));
			TimedPageReader reader = new TimedPageReader(Pages(source), dumpFolder);
			using OcrEngineSet engines = openEngine();
			while (true)
			{
				int slot = Interlocked.Increment(ref next);
				if (slot >= pages.Count)
				{
					break;
				}
				MeasuredEngine.CurrentPage = pages[slot];
				long start = Stopwatch.GetTimestamp();
				readings[slot] = SheetReader.Read(reader, pdf, pages[slot] - 1, template, engines, preset, forceOcr, stats, logPath, memory, false, false);
				Interlocked.Add(ref pageTicks, Stopwatch.GetTimestamp() - start);
			}
			Interlocked.Add(ref sourceTicks, reader.Ticks);
			Interlocked.Add(ref renders, reader.Renders);
			Interlocked.Add(ref texts, reader.Texts);
		});
		double firstPassSeconds = wall.Elapsed.TotalSeconds;
		// Fields that are in doubt on many sheets are looked for around their boxes and read again where they are (as in the app).
		List<(string path, int page)> sources = pages.Select(p => (pdf, p - 1)).ToList();
		IRelocationWorker Worker()
		{
			PooledPageReader own = new PooledPageReader(pool, m => AppLog.TryAppend(logPath, m));
			return new SheetRelocationWorker(Pages(own), false, openEngine(), true, sources, preset, forceOcr, false, logPath, memory, stats) { Also = own };
		}
		TemplateFields? movedTemplate = null;
		List<string> relocation = option("no-relocate", "false") == "true" ? new List<string>() : FieldRelocation.Run(readings, template, Worker, workers, CancellationToken.None, out movedTemplate);
		double relocationSeconds = wall.Elapsed.TotalSeconds;
		int searchedAround = FieldRelocation.SearchAround(readings, template, movedTemplate, stats, Worker, workers, CancellationToken.None);
		wall.Stop();
		shared?.Dispose();
		for (int i = 0; i < pages.Count; i++)
		{
			results[i] = ToPageReading(readings[i]!, pages[i]);
		}
		foreach (string line in relocation)
		{
			Console.WriteLine("RELOCATION " + line);
		}

		double engineSeconds = MeasuredEngine.Ticks / (double)Stopwatch.Frequency;
		double sourceSeconds = sourceTicks / (double)Stopwatch.Frequency;
		int ocrSheets = results.Count(r => r.NeededOcr);
		string notes = $"{pages.Count} sheet(s), {ocrSheets} with a field not in the text layer at its box; wall {wall.Elapsed.TotalSeconds:0.0} s with {workers} worker(s) (first reading {firstPassSeconds:0.0} s, looking for misplaced fields {relocationSeconds - firstPassSeconds:0.0} s, searching around the boxes of {searchedAround} sheet(s) {wall.Elapsed.TotalSeconds - relocationSeconds:0.0} s); engine start {startupSeconds:0.00} s; "
			+ $"inside the engine {engineSeconds:0.0} s over {MeasuredEngine.Calls} call(s) ({(MeasuredEngine.Calls == 0 ? 0 : engineSeconds * 1000.0 / MeasuredEngine.Calls):0.0} ms each); "
			+ $"waiting for pages {sourceSeconds:0.0} s ({texts} page text read(s), {renders} drawing(s){(pool == null ? ", in this process" : $", {pool.ProcessesStarted} helper process(es)")}); "
			+ $"all workers together {pageTicks / (double)Stopwatch.Frequency:0.0} s, of which everything else (finding fields and lines) {pageTicks / (double)Stopwatch.Frequency - engineSeconds - sourceSeconds:0.0} s; "
			+ $"garbage collection paused the workers for {GC.GetTotalPauseDuration().TotalSeconds:0.0} s ({GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)} collections of generation 0/1/2, {GC.GetTotalAllocatedBytes() / 1e9:0.0} GB allocated); "
			+ $"fields found by searching around a box: {results.Sum(r => (r.Id.Searched ? 1 : 0) + (r.Discipline.Searched ? 1 : 0) + (r.Title.Searched ? 1 : 0))}; "
			+ $"drawn from vector content {stats.VectorReads}, from scans {stats.ImageReads}, blank {stats.BlankPages}; {OcrFieldRecognizer.DescribeScaleStats()}";
		Console.WriteLine($"READ  engine={engineName} preset={preset.Preset}: {notes}");
		return new ReadingsFile { Pdf = pdf, Engine = engineName, Preset = preset.Preset.ToString(), Workers = workers, ReadSeconds = wall.Elapsed.TotalSeconds, Notes = notes, Pages = results.ToList() };
	}

	// The set as it would be if its sheets were drawn with an upright title block: every page turned a quarter counter-clockwise,
	// so level lettering reads from the bottom up. For checking that upright title blocks read as well as level ones (--turned).
	private sealed class TurnedPageReader : IPageReader
	{
		private readonly IPageReader _inner;
		private readonly double _pageHeight;

		internal TurnedPageReader(IPageReader inner, double pageHeight)
		{
			_inner = inner;
			_pageHeight = pageHeight;
		}

		// A box of the turned page, back on the page as it is, and the other way round.
		private FieldRect Back(FieldRect r) => new FieldRect(r.Y1, _pageHeight - r.X2, r.Y2, _pageHeight - r.X1);

		internal static FieldRect Turn(FieldRect r, double pageHeight) => new FieldRect(pageHeight - r.Y2, r.X1, pageHeight - r.Y1, r.X2);

		public PageText? ReadText(string path, int pageIndex, IReadOnlyList<FieldRect> windows)
		{
			PageText? page = _inner.ReadText(path, pageIndex, windows.Select(Back).ToList());
			if (page == null)
			{
				return null;
			}
			PageText turned = new PageText { Width = page.Height, Height = page.Width, Rotation = page.Rotation, PageCount = page.PageCount, CharacterCount = page.CharacterCount, ObjectCount = page.ObjectCount };
			foreach (TextGlyph g in page.Glyphs)
			{
				turned.Glyphs.Add(new TextGlyph(g.Code, (float)(page.Height - g.Top), g.Left, (float)(page.Height - g.Bottom), g.Right, (g.Angle + 90f) % 360f, g.Break));
			}
			foreach (PageImage i in page.Images)
			{
				turned.Images.Add(new PageImage((float)(page.Height - i.Top), i.Left, (float)(page.Height - i.Bottom), i.Right, i.PixelWidth, i.PixelHeight));
			}
			return turned;
		}

		public GrayImage? Render(string path, int pageIndex, FieldRect region, double dpi) => _inner.Render(path, pageIndex, Back(region), dpi)?.Turn(270);
	}

	// Times what a worker spends waiting for its pages, and can save every drawing.
	private sealed class TimedPageReader : IPageReader
	{
		private readonly IPageReader _inner;
		private readonly string? _dumpFolder;
		internal long Ticks;
		internal int Renders;
		internal int Texts;

		internal TimedPageReader(IPageReader inner, string? dumpFolder)
		{
			_inner = inner;
			_dumpFolder = dumpFolder;
		}

		public PageText? ReadText(string path, int pageIndex, IReadOnlyList<FieldRect> windows)
		{
			long start = Stopwatch.GetTimestamp();
			PageText? text = _inner.ReadText(path, pageIndex, windows);
			Ticks += Stopwatch.GetTimestamp() - start;
			Texts++;
			return text;
		}

		public GrayImage? Render(string path, int pageIndex, FieldRect region, double dpi)
		{
			long start = Stopwatch.GetTimestamp();
			GrayImage? image = _inner.Render(path, pageIndex, region, dpi);
			Ticks += Stopwatch.GetTimestamp() - start;
			Renders++;
			if (image != null && _dumpFolder != null)
			{
				SavePng(image, Path.Combine(_dumpFolder, $"p{pageIndex + 1:000}_render_{dpi:0}dpi_{region.X1:0}_{region.Y1:0}_{region.X2:0}_{region.Y2:0}.png"));
			}
			return image;
		}
	}

	private static Func<OcrEngineSet> EngineFactory(string name, out IDisposable? shared)
	{
		shared = null;
		string tessdata = Path.Combine(AppContext.BaseDirectory, "tessdata");
		switch (name.ToLowerInvariant())
		{
			case "tess":
			case "tess-best":
				string model = name.Equals("tess", StringComparison.OrdinalIgnoreCase) ? "eng" : "eng_best";
				return () => new OcrEngineSet(new MeasuredEngine(new TesseractOcrEngine(new TesseractEngine(tessdata, model, EngineMode.LstmOnly), model)), model, null);
			case "paddle-small":
			case "paddle-medium":
				string size = name.Substring(name.IndexOf('-') + 1).ToLowerInvariant();
				PaddleOcrModel loaded = PaddleOcrModel.Load(Path.Combine(AppContext.BaseDirectory, "ocrmodels", $"PP-OCRv6_rec_{size}.onnx"));
				shared = loaded;
				return () => new OcrEngineSet(new MeasuredEngine(new PaddleOcrEngine(loaded)), loaded.Name, null);
			default:
				throw new ArgumentException($"Unknown engine '{name}'.");
		}
	}

	// The app's own reading of one sheet (SheetReader.Read: text layer at the boxes, OCR at the boxes, then the search around them), as the bench keeps it.
	private static PageReading ToPageReading(SheetReading read, int pageNumber)
	{
		PageReading reading = new PageReading { Page = pageNumber, Blank = read.Blank, NeededOcr = read.NeededOcr, Rendered = read.RenderedForOcr };
		static void Take(FieldReading field, string text, bool ocr, bool searched, double confidence, List<ReadingCandidate> candidates)
		{
			field.Text = text;
			field.Ocr = ocr;
			field.Searched = searched;
			field.Confidence = confidence;
			field.Candidates = candidates.Select(c => new Candidate { Text = c.Text, Confidence = c.Confidence }).ToList();
		}
		Take(reading.Id, read.Id, read.IdFromOcr, read.IdSearched, read.IdConfidence, read.IdCandidates);
		Take(reading.Discipline, read.Discipline, read.DisciplineFromOcr, read.DisciplineSearched, read.DisciplineConfidence, read.DisciplineCandidates);
		Take(reading.Title, read.Title, read.TitleFromOcr, read.TitleSearched, read.TitleConfidence, read.TitleCandidates);
		return reading;
	}

	private static string Normalize(string? value) =>
		Regex.Replace((value ?? string.Empty).Replace('\u2013', '-').Replace('\u2014', '-'), @"\s+", " ").Trim().ToUpperInvariant();

	private static void Score(ReadingsFile readings, List<string> truthFiles, bool verbose, string? resultPath)
	{
		List<IndexRow> rows = readings.Pages.Select(p => new IndexRow
		{
			Label = "page " + p.Page,
			Id = p.Id.Text,
			Discipline = p.Discipline.Text,
			Title = p.Title.Text,
			IdOcr = p.Id.Ocr,
			DisciplineOcr = p.Discipline.Ocr,
			TitleOcr = p.Title.Ocr,
			IdSearched = p.Id.Searched,
			DisciplineSearched = p.Discipline.Searched,
			TitleSearched = p.Title.Searched,
			IdConfidence = p.Id.Confidence,
			DisciplineConfidence = p.Discipline.Confidence,
			TitleConfidence = p.Title.Confidence,
			IdCandidates = p.Id.Candidates.Select(c => new ReadingCandidate(c.Text, c.Confidence)).ToList(),
			DisciplineCandidates = p.Discipline.Candidates.Select(c => new ReadingCandidate(c.Text, c.Confidence)).ToList(),
			TitleCandidates = p.Title.Candidates.Select(c => new ReadingCandidate(c.Text, c.Confidence)).ToList(),
			Blank = p.Blank
		}).ToList();
		Stopwatch timer = Stopwatch.StartNew();
		OcrVocabulary vocabulary = IndexAnalyzer.CleanReadings(rows);
		IndexAnalysisSummary summary = IndexAnalyzer.Analyze(rows, vocabulary);
		timer.Stop();
		Dictionary<int, IndexRow> byPage = new Dictionary<int, IndexRow>();
		Dictionary<int, PageReading> readingByPage = new Dictionary<int, PageReading>();
		for (int i = 0; i < rows.Count; i++)
		{
			// What the app does to a sheet number after the analysis.
			rows[i].Id = rows[i].Id.Replace('£', 'E').Replace("/", string.Empty).Replace("=", string.Empty).Replace("%", string.Empty);
			byPage[readings.Pages[i].Page] = rows[i];
			readingByPage[readings.Pages[i].Page] = readings.Pages[i];
		}
		int ocrRows = readings.Pages.Count(p => p.NeededOcr);
		int flaggedOcrRows = readings.Pages.Where(p => p.NeededOcr).Count(p => byPage[p.Page].IdUncertain || byPage[p.Page].DisciplineUncertain || byPage[p.Page].TitleUncertain);
		Console.WriteLine($"ANALYSIS engine={readings.Engine}: {rows.Count} row(s), {ocrRows} read by OCR, {flaggedOcrRows} of those flagged ({summary.FlaggedRows} flagged in all); {summary.IdsRepaired} number(s) repaired, {summary.TitlesRefined} title(s) refined, {summary.DisciplinesFilled} discipline(s) inferred; analysis {timer.Elapsed.TotalSeconds:0.00} s");
		if (resultPath != null)
		{
			File.WriteAllLines(resultPath, readings.Pages.Select(p =>
			{
				IndexRow r = byPage[p.Page];
				return $"{p.Page}\t{(r.IdUncertain ? "?" : " ")}{r.Id}\t{(r.DisciplineUncertain ? "?" : " ")}{r.Discipline}\t{(r.TitleUncertain ? "?" : " ")}{r.Title}\t{string.Join("; ", r.Reasons)}";
			}), new UTF8Encoding(false));
		}

		foreach (string truthFile in truthFiles)
		{
			Console.WriteLine($"TRUTH {truthFile}");
			List<string[]> truth = File.ReadAllLines(truthFile).Select(l => l.Split('|')).Where(f => f.Length >= 3 && int.TryParse(f[0], out _)).ToList();
			foreach (IGrouping<string, string[]> cohort in truth.GroupBy(f => int.Parse(f[0], CultureInfo.InvariantCulture) <= 337 ? "vector" : "scan"))
			{
				int[] labeled = new int[3], correct = new int[3], silent = new int[3];
				int sheets = 0, sheetsCorrect = 0, missing = 0;
				List<string> lines = new List<string>();
				foreach (string[] f in cohort)
				{
					int page = int.Parse(f[0], CultureInfo.InvariantCulture);
					if (!byPage.TryGetValue(page, out IndexRow? row))
					{
						missing++;
						continue;
					}
					PageReading reading = readingByPage[page];
					(string name, string got, string expected, bool flagged, FieldReading field)[] fields =
					{
						("ID", row.Id, f[1], row.IdUncertain, reading.Id),
						("DISCIPLINE", row.Discipline, f[2], row.DisciplineUncertain, reading.Discipline),
						("TITLE", row.Title, f.Length > 3 ? f[3] : string.Empty, row.TitleUncertain, reading.Title)
					};
					bool allCorrect = true;
					for (int k = 0; k < 3; k++)
					{
						if (string.IsNullOrWhiteSpace(fields[k].expected))
						{
							continue;
						}
						labeled[k]++;
						if (Normalize(fields[k].got) == Normalize(fields[k].expected))
						{
							correct[k]++;
							continue;
						}
						allCorrect = false;
						if (!fields[k].flagged)
						{
							silent[k]++;
						}
						string raw = fields[k].field.Ocr ? string.Join(" | ", fields[k].field.Candidates.Select(c => $"{c.Text.Replace('\n', '/')}@{c.Confidence:0}")) : "text layer";
						lines.Add($"    p{page} {fields[k].name}{(fields[k].flagged ? " (flagged)" : " (NOT FLAGGED)")}: [{fields[k].got}] expected [{fields[k].expected}]  raw: {raw}");
					}
					sheets++;
					if (allCorrect)
					{
						sheetsCorrect++;
					}
				}
				Console.WriteLine($"  {cohort.Key,-6} ids {correct[0]}/{labeled[0]}  disciplines {correct[1]}/{labeled[1]}  titles {correct[2]}/{labeled[2]}  sheets {sheetsCorrect}/{sheets}  wrong and not flagged: ids {silent[0]}, disciplines {silent[1]}, titles {silent[2]}{(missing > 0 ? $"  ({missing} labeled page(s) not read)" : string.Empty)}");
				if (verbose)
				{
					lines.ForEach(Console.WriteLine);
				}
			}
		}
	}

	private static void SavePng(GrayImage image, string path)
	{
		using MemoryStream stream = new MemoryStream(image.ToBmp());
		using System.Drawing.Bitmap bitmap = new System.Drawing.Bitmap(stream);
		bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
	}
}
