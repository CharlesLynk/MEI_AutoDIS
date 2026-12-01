using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MbrohDrawingIndexCreator;

// A line of lettering near a field's box, as read (text layer or OCR), placed in the lettering's own reading frame and measured in
// points from the box: Along from the box's start in the reading direction, Across from the box's middle (up is positive).
internal sealed record FieldCandidate(string Text, double Confidence, double Along, double Across, double Length, double LetterHeight, int Quadrant, bool FromText);

// Where a field's box should lie, relative to where the template has it, in the reading frame: the box runs from AlongStart to
// AlongEnd (measured from its old start) and from AcrossLow to AcrossHigh (measured from its old middle).
internal sealed record FieldPlacement(OcrFieldKind Kind, int Quadrant, double AlongStart, double AlongEnd, double AcrossLow, double AcrossHigh, int Support, int Samples)
{
	// The lines of lettering the placement was worked out from.
	internal IReadOnlyList<FieldCandidate> Lines { get; init; } = Array.Empty<FieldCandidate>();

	// Share of those lines that lie inside a box (given relative to the template box as shifts of its edges).
	internal double ShareInside(double alongStart, double alongEnd, double acrossLow, double acrossHigh)
	{
		if (Lines.Count == 0)
		{
			return 0.0;
		}
		int inside = 0;
		foreach (FieldCandidate line in Lines)
		{
			double slack = 1.0 + 0.25 * line.LetterHeight;
			if (line.Along >= alongStart - slack && line.Along + line.Length <= alongEnd + slack && line.Across - line.LetterHeight / 2.0 >= acrossLow - slack && line.Across + line.LetterHeight / 2.0 <= acrossHigh + slack)
			{
				inside++;
			}
		}
		return (double)inside / Lines.Count;
	}

	// The box moved (and, for a title, resized) accordingly, in page coordinates.
	internal FieldRect Apply(FieldRect box)
	{
		(double a0, _, double u0, double u1) = TextFrame.Of(Quadrant, box);
		double middle = (u0 + u1) / 2.0;
		double newA0 = a0 + AlongStart, newA1 = a0 + AlongEnd, newU0 = middle + AcrossLow, newU1 = middle + AcrossHigh;
		return Quadrant switch
		{
			90 => new FieldRect(-newU1, newA0, -newU0, newA1),
			180 => new FieldRect(-newA1, -newU1, -newA0, -newU0),
			270 => new FieldRect(newU0, -newA1, newU1, -newA0),
			_ => new FieldRect(newA0, newU0, newA1, newU1)
		};
	}
}

// One worker of the relocation step: reads a sheet with a given template, and lists the lettering around one field's box.
internal interface IRelocationWorker : IDisposable
{
	SheetReading? Read(int sheet, TemplateFields template);

	List<FieldCandidate> Candidates(int sheet, OcrFieldKind kind, TemplateFields template);

	// OCR of the wider area around the boxes whose fields are still open on a sheet read earlier (SheetReader.SearchAround).
	void SearchAround(int sheet, TemplateFields template, SheetReading reading);
}

// A template says where each field is expected, and drawing sets do not always agree with it: a template drawn a cell off, a
// group of sheets with another drafter's title block. A reading at the box can then be wrong while looking perfectly well-formed
// (the job number where the sheet number should be, the project name for the title), so it cannot be judged sheet by sheet. The
// set as a whole can: a sheet number is not the same on sheet after sheet, a title is not the same on most sheets, a discipline is
// not the firm's name. When enough sheets fail such a check for a field, a sample of them is examined: all the lettering around
// the box is read, and the place where field-like text sits on most of the sample (text that differs from sheet to sheet for a
// sheet number or title, text that names a discipline) is where the field really is. The box is moved there and those sheets are
// read again. Works in the lettering's reading frame, so upright title blocks are handled like level ones.
internal static class FieldRelocation
{
	private static readonly OcrFieldKind[] Kinds = { OcrFieldKind.SheetId, OcrFieldKind.Discipline, OcrFieldKind.Title };

	// Sheets examined to find where a field is.
	private const int SampleSheets = 10;

	// A field is looked for elsewhere when it is in doubt on this share of the sheets (and on at least MinimumSuspects of them).
	private const double SuspectShare = 0.15;
	private const int MinimumSuspects = 4;

	private static readonly HashSet<string> DisciplineWords = new HashSet<string>(StringComparer.Ordinal)
	{
		"GENERAL", "CIVIL", "SITE", "SITEWORK", "YARD", "SURVEY", "GEOTECHNICAL", "LANDSCAPE", "LANDSCAPING", "IRRIGATION", "STRUCTURAL", "STRUCTURE", "STRUCTURES",
		"ARCHITECTURAL", "ARCHITECTURE", "INTERIOR", "INTERIORS", "MECHANICAL", "HVAC", "PLUMBING", "PIPING", "PROCESS", "ELECTRICAL", "POWER", "LIGHTING",
		"INSTRUMENTATION", "CONTROLS", "CONTROL", "TELECOMMUNICATIONS", "COMMUNICATIONS", "TECHNOLOGY", "SECURITY", "FIRE", "PROTECTION", "ALARM", "DEMOLITION",
		"UTILITIES", "UTILITY", "TRAFFIC", "ROADWAY", "HIGHWAY", "SIGNING", "STRIPING", "DRAINAGE", "STORMWATER", "WATER", "WASTEWATER", "SEWER", "EROSION",
		"ENVIRONMENTAL", "EQUIPMENT", "FOOD", "SERVICE", "CONVEYING", "OPERATIONS", "HAZARDOUS", "MATERIALS", "RESOURCE", "DISTRIBUTED", "ENERGY", "CONTRACTOR",
		"SPECIFICATIONS", "COVER", "INDEX", "TITLE", "ARCH", "MECH", "ELEC", "STRUCT", "INSTR"
	};

	private static readonly HashSet<string> FirmWords = new HashSet<string>(StringComparer.Ordinal)
	{
		"INC", "LLC", "LLP", "LTD", "CORP", "CORPORATION", "COMPANY", "ASSOCIATES", "CONSULTANTS", "CONSULTING", "ENGINEERS", "ARCHITECTS", "PARTNERS", "PLLC", "PC"
	};

	// Names that are a discipline and nothing else: a "title" that is exactly one of these is the discipline read from the wrong place.
	private static readonly HashSet<string> BareDisciplines = new HashSet<string>(StringComparer.Ordinal)
	{
		"GENERAL", "CIVIL", "STRUCTURAL", "ARCHITECTURAL", "MECHANICAL", "ELECTRICAL", "PLUMBING", "HVAC", "INSTRUMENTATION", "LANDSCAPE"
	};

	private static string[] WordsOf(string text) => Regex.Split((text ?? string.Empty).ToUpperInvariant(), "[^A-Z0-9&]+").Where(w => w.Length > 0).ToArray();

	private static string Key(string text) => Regex.Replace((text ?? string.Empty).ToUpperInvariant(), "[^A-Z0-9]", string.Empty);

	internal static bool NamesADiscipline(string text) => WordsOf(text).Any(DisciplineWords.Contains) || Key(text) == "IC";

	internal static bool IsFirmName(string text) => WordsOf(text).Any(FirmWords.Contains);

	private static bool IsSheetNumber(string text) =>
		OcrFieldRecognizer.IsPlausible(text, OcrFieldKind.SheetId) && !TitleBlockTerms.IsCaption(text) && !TitleBlockTerms.IsDateOrScale(text);

	// Which sheets' reading of a field cannot be relied on, judged against the whole set (null and blank sheets are never suspects).
	internal static bool[] Suspects(OcrFieldKind kind, IReadOnlyList<SheetReading?> readings)
	{
		bool[] suspect = new bool[readings.Count];
		List<int> read = Enumerable.Range(0, readings.Count).Where(i => readings[i] != null && !readings[i]!.Blank && !readings[i]!.Unreadable && !readings[i]!.NotASheet).ToList();
		string TextOf(SheetReading r) => kind == OcrFieldKind.SheetId ? r.Id : kind == OcrFieldKind.Discipline ? r.Discipline : r.Title;
		bool SearchedOf(SheetReading r) => kind == OcrFieldKind.SheetId ? r.IdSearched : kind == OcrFieldKind.Discipline ? r.DisciplineSearched : r.TitleSearched;
		Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (int i in read)
		{
			string key = Key(TextOf(readings[i]!));
			if (key.Length > 0)
			{
				counts[key] = counts.GetValueOrDefault(key) + 1;
			}
		}
		foreach (int i in read)
		{
			SheetReading r = readings[i]!;
			string text = TextOf(r);
			string key = Key(text);
			if (string.IsNullOrWhiteSpace(text) || SearchedOf(r) || !OcrFieldRecognizer.IsPlausible(text, kind))
			{
				suspect[i] = true;
				continue;
			}
			int sameOn = counts.GetValueOrDefault(key);
			switch (kind)
			{
				case OcrFieldKind.SheetId:
					// A sheet number belongs to one sheet; what repeats is something else printed in the title block.
					suspect[i] = sameOn >= 3 || TitleBlockTerms.IsDateOrScale(text);
					break;
				case OcrFieldKind.Discipline:
					// Disciplines repeat and are a few words; a firm's name, or text met on this one sheet that names no discipline, is not one.
					suspect[i] = IsFirmName(text) || WordsOf(text).Length > 5 || (!NamesADiscipline(text) && sameOn == 1 && read.Count >= 8);
					break;
				default:
					// A title that most sheets share is the project's name; one that is exactly a discipline is the discipline.
					suspect[i] = (sameOn >= 3 && sameOn * 4 >= read.Count) || IsFirmName(text) || BareDisciplines.Contains(Key(text));
					break;
			}
		}
		return suspect;
	}

	// How field-like a candidate is (0 = not at all). boilerplate: the same text is printed on most of the sample.
	private static double Score(OcrFieldKind kind, FieldCandidate candidate, bool boilerplate, double tallest)
	{
		string text = candidate.Text.Replace('\n', ' ').Trim();
		double size = tallest <= 0.0 ? 0.0 : Math.Min(1.0, candidate.LetterHeight / tallest);
		switch (kind)
		{
			case OcrFieldKind.SheetId:
				if (boilerplate || !IsSheetNumber(text))
				{
					return 0.0;
				}
				return 1.0 + (text.Any(char.IsLetter) && text.Any(char.IsDigit) ? 1.0 : 0.0) + 0.5 * size;
			case OcrFieldKind.Discipline:
				text = TitleBlockTerms.StripCaptions(text).Trim(' ', '|', ':');
				if (!OcrFieldRecognizer.IsPlausible(text, kind) || TitleBlockTerms.IsCaption(text) || TitleBlockTerms.IsDateOrScale(text) || IsFirmName(text) || WordsOf(text).Length > 5 || (boilerplate && WordsOf(text).Length >= 4))
				{
					return 0.0;
				}
				return NamesADiscipline(text) ? 2.0 : 0.4;
			default:
				if (boilerplate || !OcrFieldRecognizer.IsPlausible(text, kind) || TitleBlockTerms.IsCaption(text) || TitleBlockTerms.IsDateOrScale(text) || IsFirmName(text))
				{
					return 0.0;
				}
				// Titles are lettered larger than the notes and stamps around them, are read with confidence, and the template is
				// seldom far off: each counts, so that a block of small notes or a scribble does not outweigh the title.
				return (0.5 + 0.5 * Math.Min(1.0, WordsOf(text).Length / 3.0)) * (0.2 + 0.8 * size * size) * Math.Clamp(candidate.Confidence / 100.0, 0.0, 1.0) / (1.0 + Math.Abs(candidate.Across) / 80.0);
		}
	}

	private static double Median(IEnumerable<double> values)
	{
		List<double> sorted = values.OrderBy(v => v).ToList();
		return sorted.Count == 0 ? 0.0 : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2.0;
	}

	// Where the field sits on most of the sample sheets, or null when no place stands out. boxAlong / boxAcross: the template box's
	// size along and across the reading direction.
	// barriers: per sample sheet, heights (across) of lettering that belongs to another field; a title block does not reach over one.
	internal static FieldPlacement? Locate(OcrFieldKind kind, IReadOnlyList<IReadOnlyList<FieldCandidate>> samples, double boxAlong, double boxAcross, IReadOnlyList<IReadOnlyList<double>>? barriers = null)
	{
		List<int> kept = Enumerable.Range(0, samples.Count).Where(i => samples[i].Count > 0).ToList();
		List<IReadOnlyList<FieldCandidate>> sheets = kept.Select(i => samples[i]).ToList();
		List<IReadOnlyList<double>> walls = kept.Select(i => barriers != null && i < barriers.Count ? barriers[i] : (IReadOnlyList<double>)Array.Empty<double>()).ToList();
		if (sheets.Count < 3)
		{
			return null;
		}
		int quadrant = sheets.SelectMany(s => s).GroupBy(c => c.Quadrant).OrderByDescending(g => g.Count()).First().Key;
		Dictionary<string, int> printedOn = new Dictionary<string, int>(StringComparer.Ordinal);
		foreach (IReadOnlyList<FieldCandidate> sheet in sheets)
		{
			foreach (string key in sheet.Select(c => Key(c.Text)).Where(k => k.Length > 0).Distinct())
			{
				printedOn[key] = printedOn.GetValueOrDefault(key) + 1;
			}
		}
		int boilerplateFrom = Math.Max(3, (sheets.Count + 1) / 2);
		List<List<(FieldCandidate candidate, double score)>> scored = sheets.Select(sheet =>
		{
			double tallest = sheet.Max(c => c.LetterHeight);
			return sheet.Where(c => c.Quadrant == quadrant).Select(c => (c, Score(kind, c, printedOn.GetValueOrDefault(Key(c.Text)) >= boilerplateFrom, tallest))).Where(p => p.Item2 > 0.0).ToList();
		}).ToList();
		List<(FieldCandidate candidate, double score)> all = scored.SelectMany(s => s).ToList();
		if (all.Count == 0)
		{
			return null;
		}
		// The field lies at the same height on sheet after sheet (its line may start anywhere along the cell): the heights are binned
		// and the bin most sheets have field-like text in wins.
		double letter = Median(all.Select(p => p.candidate.LetterHeight));
		if (kind == OcrFieldKind.Title)
		{
			return LocateTitle(scored, walls, sheets.Count, quadrant, letter, boxAlong);
		}
		double bin = Math.Max(3.0, 0.75 * letter);
		(FieldCandidate candidate, double score)? BestNear(List<(FieldCandidate candidate, double score)> sheet, double across)
		{
			(FieldCandidate candidate, double score)? best = null;
			foreach ((FieldCandidate candidate, double score) pair in sheet)
			{
				if (Math.Abs(pair.candidate.Across - across) <= bin && (best == null || pair.score > best.Value.score))
				{
					best = pair;
				}
			}
			return best;
		}
		double bestAcross = 0.0;
		double bestTotal = 0.0;
		foreach (double across in all.Select(p => Math.Round(p.candidate.Across / bin) * bin).Distinct())
		{
			double total = scored.Sum(sheet => BestNear(sheet, across)?.score ?? 0.0);
			// Between equally good places the one nearer the template's box is the likelier.
			if (total > bestTotal + 1e-9 || (Math.Abs(total - bestTotal) <= 1e-9 && Math.Abs(across) < Math.Abs(bestAcross)))
			{
				bestTotal = total;
				bestAcross = across;
			}
		}
		List<FieldCandidate> chosen = scored.Select(sheet => BestNear(sheet, bestAcross)?.candidate).Where(c => c != null).Select(c => c!).ToList();
		if (chosen.Count < Math.Max(3, (int)Math.Ceiling(0.6 * sheets.Count)))
		{
			return null;
		}
		double center = Median(chosen.Select(c => c.Across));
		(double start, double end) = AlongExtent(chosen, boxAlong, letter);
		return new FieldPlacement(kind, quadrant, start, end, center - boxAcross / 2.0, center + boxAcross / 2.0, chosen.Count, sheets.Count) { Lines = chosen };
	}

	// A title is a block of one or more lines, and where its lines fall depends on how many there are. On each sheet the block is
	// the run of title-like lines, one under the other in the same lettering, that scores best; the box is then made to hold the
	// blocks of the sample.
	private static FieldPlacement? LocateTitle(List<List<(FieldCandidate candidate, double score)>> scored, List<IReadOnlyList<double>> walls, int sheets, int quadrant, double letter, double boxAlong)
	{
		List<(double top, double bottom, List<FieldCandidate> lines)> blocks = new List<(double, double, List<FieldCandidate>)>();
		for (int s = 0; s < scored.Count; s++)
		{
			List<(FieldCandidate candidate, double score)> sheet = scored[s];
			IReadOnlyList<double> wall = walls[s];
			List<(FieldCandidate candidate, double score)> ordered = sheet.OrderByDescending(p => p.candidate.Across).ToList();
			List<(FieldCandidate candidate, double score)>? best = null;
			List<(FieldCandidate candidate, double score)> current = new List<(FieldCandidate, double)>();
			void Close()
			{
				if (current.Count > 0 && (best == null || current.Sum(p => p.score) > best.Sum(p => p.score) + 1e-9
					|| (Math.Abs(current.Sum(p => p.score) - best.Sum(p => p.score)) <= 1e-9 && current.Min(p => Math.Abs(p.candidate.Across)) < best.Min(p => Math.Abs(p.candidate.Across)))))
				{
					best = current;
				}
				current = new List<(FieldCandidate, double)>();
			}
			foreach ((FieldCandidate candidate, double score) pair in ordered)
			{
				if (current.Count > 0)
				{
					FieldCandidate last = current[^1].candidate;
					double ratio = pair.candidate.LetterHeight / Math.Max(1e-6, last.LetterHeight);
					bool follows = last.Across - pair.candidate.Across <= 2.4 * Math.Max(last.LetterHeight, pair.candidate.LetterHeight) && ratio >= 0.6 && ratio <= 1.6
						&& !wall.Any(height => height < last.Across && height > pair.candidate.Across);
					if (!follows)
					{
						Close();
					}
				}
				current.Add(pair);
			}
			Close();
			if (best != null)
			{
				blocks.Add((best.Max(p => p.candidate.Across + p.candidate.LetterHeight / 2.0), best.Min(p => p.candidate.Across - p.candidate.LetterHeight / 2.0), best.Select(p => p.candidate).ToList()));
			}
		}
		if (blocks.Count < Math.Max(3, (int)Math.Ceiling(0.6 * sheets)))
		{
			return null;
		}
		// The blocks of most sheets lie in one place; a sheet whose best block is somewhere else has no say.
		double middle = Median(blocks.Select(b => (b.top + b.bottom) / 2.0));
		double reach = Median(blocks.Select(b => b.top - b.bottom)) / 2.0 + 2.0 * Math.Max(letter, 1.0);
		List<(double top, double bottom, List<FieldCandidate> lines)> together = blocks.Where(b => Math.Abs((b.top + b.bottom) / 2.0 - middle) <= reach).ToList();
		if (together.Count < Math.Max(3, (int)Math.Ceiling(0.6 * sheets)))
		{
			return null;
		}
		List<double> tops = together.Select(b => b.top).OrderBy(v => v).ToList();
		List<double> bottoms = together.Select(b => b.bottom).OrderBy(v => v).ToList();
		double high = tops[Math.Min(tops.Count - 1, tops.Count * 9 / 10)] + 0.6 * letter;
		double low = bottoms[bottoms.Count / 10] - 0.6 * letter;
		(double start, double end) = AlongExtent(together.SelectMany(b => b.lines).ToList(), boxAlong, letter);
		return new FieldPlacement(OcrFieldKind.Title, quadrant, start, end, low, high, together.Count, sheets) { Lines = together.SelectMany(b => b.lines).ToList() };
	}

	// Along the line a box only moves as far as it must to hold the lines found.
	private static (double start, double end) AlongExtent(List<FieldCandidate> lines, double boxAlong, double letter)
	{
		double start = 0.0, end = boxAlong;
		double margin = Math.Max(2.0, 0.5 * letter);
		List<double> starts = lines.Select(c => c.Along).OrderBy(v => v).ToList();
		List<double> ends = lines.Select(c => c.Along + c.Length).OrderBy(v => v).ToList();
		double firstStart = starts[starts.Count / 10];
		double lastEnd = ends[Math.Min(ends.Count - 1, ends.Count * 9 / 10)];
		bool before = firstStart < start - 1.0;
		bool beyond = lastEnd > end + 1.0;
		double lineStart = firstStart - margin;
		double lineEnd = lastEnd + margin;
		if (before && !beyond)
		{
			double shift = Math.Min(start - lineStart, Math.Max(0.0, end - lineEnd));
			start -= shift;
			end -= shift;
			start = Math.Min(start, lineStart);
		}
		else if (beyond && !before)
		{
			double shift = Math.Min(lineEnd - end, Math.Max(0.0, lineStart - start));
			start += shift;
			end += shift;
			end = Math.Max(end, lineEnd);
		}
		else if (before && beyond)
		{
			start = lineStart;
			end = lineEnd;
		}
		return (start, end);
	}

	// True when the placement differs from the template's box by enough to matter.
	internal static bool Moves(FieldPlacement placement, double boxAlong, double boxAcross, double letter = 6.0)
	{
		double tolerance = Math.Max(2.0, 0.25 * Math.Min(boxAcross, Math.Max(letter, 4.0) * 2.0));
		return Math.Abs(placement.AlongStart) > tolerance || Math.Abs(placement.AlongEnd - boxAlong) > tolerance
			|| Math.Abs(placement.AcrossLow + boxAcross / 2.0) > tolerance || Math.Abs(placement.AcrossHigh - boxAcross / 2.0) > tolerance;
	}

	private static void Adopt(SheetReading into, SheetReading from, OcrFieldKind kind)
	{
		switch (kind)
		{
			case OcrFieldKind.SheetId:
				(into.Id, into.IdFromOcr, into.IdSearched, into.IdConfidence, into.IdCandidates, into.IdNeeded) = (from.Id, from.IdFromOcr, from.IdSearched, from.IdConfidence, from.IdCandidates, from.IdNeeded);
				break;
			case OcrFieldKind.Discipline:
				(into.Discipline, into.DisciplineFromOcr, into.DisciplineSearched, into.DisciplineConfidence, into.DisciplineCandidates, into.DisciplineNeeded) = (from.Discipline, from.DisciplineFromOcr, from.DisciplineSearched, from.DisciplineConfidence, from.DisciplineCandidates, from.DisciplineNeeded);
				break;
			default:
				(into.Title, into.TitleFromOcr, into.TitleSearched, into.TitleConfidence, into.TitleCandidates, into.TitleNeeded) = (from.Title, from.TitleFromOcr, from.TitleSearched, from.TitleConfidence, from.TitleCandidates, from.TitleNeeded);
				break;
		}
	}

	// The last step of reading a set: on the sheets where a field is still open after everything above, OCR looks at the wider
	// area around its box. Left until now so that a template that is off as a whole is put right first, rather than every sheet
	// being searched one by one. Returns how many sheets were searched.
	internal static int SearchAround(SheetReading?[] readings, TemplateFields template, TemplateFields? movedTemplate, OcrRunStats stats, Func<IRelocationWorker> createWorker, int workers, CancellationToken token, Action<string>? progress = null)
	{
		List<int> open = new List<int>();
		for (int i = 0; i < readings.Length; i++)
		{
			SheetReading? reading = readings[i];
			if (reading == null || reading.Unreadable || reading.NotASheet || reading.SearchedAround || !reading.RenderedForOcr)
			{
				continue;
			}
			if (SheetReader.HasOpenFields(reading))
			{
				open.Add(i);
			}
			else
			{
				SheetReader.Finish(reading, true, stats);
			}
		}
		if (open.Count == 0)
		{
			return 0;
		}
		int done = 0;
		Parallel.For(0, open.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, workers), CancellationToken = token }, createWorker, (k, state, worker) =>
		{
			token.ThrowIfCancellationRequested();
			SheetReading reading = readings[open[k]]!;
			worker.SearchAround(open[k], reading.Relocated && movedTemplate != null ? movedTemplate : template, reading);
			progress?.Invoke($"Looking around the boxes for fields that were not found ({Interlocked.Increment(ref done)} of {open.Count})...");
			return worker;
		}, worker => worker.Dispose());
		return open.Count;
	}

	private static string Describe(OcrFieldKind kind) => kind == OcrFieldKind.SheetId ? "sheet number" : kind == OcrFieldKind.Discipline ? "discipline" : "title";

	// Checks every field against the set and, where a field is in doubt on enough sheets, finds where it really is and reads those
	// sheets again there. A title block is one drawing, so its fields move together: when one field is found elsewhere, the other
	// boxes follow by the same amount wherever the lettering around them agrees. readings are updated in place; the returned lines
	// say what was done (for the log and the user).
	internal static List<string> Run(SheetReading?[] readings, TemplateFields template, Func<IRelocationWorker> createWorker, int workers, CancellationToken token, Action<string>? progress = null) =>
		Run(readings, template, createWorker, workers, token, out _, progress);

	// movedTemplate: the template with its boxes where the fields were found (null when nothing was moved); the sheets that were
	// read with it are marked Relocated.
	internal static List<string> Run(SheetReading?[] readings, TemplateFields template, Func<IRelocationWorker> createWorker, int workers, CancellationToken token, out TemplateFields? movedTemplate, Action<string>? progress = null)
	{
		movedTemplate = null;
		List<string> notes = new List<string>();
		int read = readings.Count(r => r != null && !r.Blank && !r.Unreadable && !r.NotASheet);
		if (read < MinimumSuspects)
		{
			return notes;
		}
		Dictionary<OcrFieldKind, bool[]> suspects = Kinds.ToDictionary(kind => kind, kind => Suspects(kind, readings));
		List<OcrFieldKind> triggered = Kinds.Where(kind => suspects[kind].Count(f => f) >= Math.Max(MinimumSuspects, (int)Math.Ceiling(SuspectShare * read))).ToList();
		if (triggered.Count == 0)
		{
			return notes;
		}
		progress?.Invoke("Some fields are not where the template expects them; looking for them...");
		// 1. A sample of the sheets in doubt, spread over the set: everything lettered around each of the three boxes is read.
		List<int> off = Enumerable.Range(0, readings.Length).Where(i => triggered.Any(kind => suspects[kind][i])).ToList();
		List<int> sample = new List<int>();
		int take = Math.Min(SampleSheets, off.Count);
		for (int k = 0; k < take; k++)
		{
			sample.Add(off[(int)((long)k * off.Count / take)]);
		}
		List<(OcrFieldKind kind, int sheet)> jobs = Kinds.SelectMany(kind => sample.Select(sheet => (kind, sheet))).ToList();
		List<FieldCandidate>?[] found = new List<FieldCandidate>?[jobs.Count];
		ParallelOptions options = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, workers), CancellationToken = token };
		Parallel.For(0, jobs.Count, options, createWorker, (j, state, worker) =>
		{
			token.ThrowIfCancellationRequested();
			found[j] = worker.Candidates(jobs[j].sheet, jobs[j].kind, template);
			return worker;
		}, worker => worker.Dispose());
		// 2. Where each field sits on most of the sample. Sheet number and discipline first; the title last, with the lettering that
		// lies in the other two fields' boxes left out (a discipline printed over the title is not the title's first line).
		TemplateFields moved = new TemplateFields
		{
			Id = template.Id, Discipline = template.Discipline, Title = template.Title,
			IdTurn = template.IdTurn, DisciplineTurn = template.DisciplineTurn, TitleTurn = template.TitleTurn,
			PageWidth = template.PageWidth, PageHeight = template.PageHeight
		};
		void Move(OcrFieldKind kind, FieldRect box, int quadrant)
		{
			switch (kind)
			{
				case OcrFieldKind.SheetId:
					moved.Id = box;
					moved.IdTurn = quadrant == 0 ? template.IdTurn : quadrant;
					break;
				case OcrFieldKind.Discipline:
					moved.Discipline = box;
					moved.DisciplineTurn = quadrant == 0 ? template.DisciplineTurn : quadrant;
					break;
				default:
					moved.Title = box;
					moved.TitleTurn = quadrant == 0 ? template.TitleTurn : quadrant;
					break;
			}
		}
		(FieldPlacement placement, FieldRect box)? Place(OcrFieldKind kind, IReadOnlyList<FieldRect> taken)
		{
			FieldRect box = template.Box(kind);
			List<int> mine = Enumerable.Range(0, jobs.Count).Where(j => jobs[j].kind == kind && found[j] != null).ToList();
			List<IReadOnlyList<FieldCandidate>> samples = mine.Select(j => (IReadOnlyList<FieldCandidate>)found[j]!.Where(c => !taken.Any(zone => Inside(c, box, zone))).ToList()).ToList();
			List<IReadOnlyList<double>> barriers = mine.Select(j => (IReadOnlyList<double>)found[j]!.Where(c => taken.Any(zone => Inside(c, box, zone))).Select(c => c.Across).ToList()).ToList();
			int quadrant = samples.SelectMany(s => s).GroupBy(c => c.Quadrant).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
			(double a0, double a1, double u0, double u1) = TextFrame.Of(quadrant, box);
			FieldPlacement? placement = Locate(kind, samples, a1 - a0, u1 - u0, barriers);
			return placement != null && Moves(placement, a1 - a0, u1 - u0) ? (placement, placement.Apply(box)) : null;
		}
		Dictionary<OcrFieldKind, (FieldPlacement placement, FieldRect box)> located = new Dictionary<OcrFieldKind, (FieldPlacement, FieldRect)>();
		foreach (OcrFieldKind kind in new[] { OcrFieldKind.SheetId, OcrFieldKind.Discipline })
		{
			if (Place(kind, Array.Empty<FieldRect>()) is { } place)
			{
				located[kind] = place;
			}
		}
		// The move itself comes from the smallest box in doubt, which pins it down best (a short line in a long box can sit
		// anywhere along it); a title in doubt alone has to serve.
		List<OcrFieldKind> anchors = triggered.Where(located.ContainsKey).OrderBy(kind => template.Box(kind).Width * template.Box(kind).Height).ToList();
		if (anchors.Count == 0 && triggered.Contains(OcrFieldKind.Title) && Place(OcrFieldKind.Title, new[] { template.Id, template.Discipline }) is { } alone)
		{
			located[OcrFieldKind.Title] = alone;
			anchors.Add(OcrFieldKind.Title);
		}
		if (anchors.Count == 0)
		{
			foreach (OcrFieldKind kind in triggered)
			{
				notes.Add($"The {Describe(kind)} is in doubt on {suspects[kind].Count(f => f)} of {read} sheets, but no better place for it than the template's box was found; those entries are marked for review.");
			}
			return notes;
		}
		FieldRect anchorOld = template.Box(anchors[0]);
		FieldRect anchorNew = located[anchors[0]].box;
		double shiftX = (anchorNew.X1 + anchorNew.X2 - anchorOld.X1 - anchorOld.X2) / 2.0;
		double shiftY = (anchorNew.Y1 + anchorNew.Y2 - anchorOld.Y1 - anchorOld.Y2) / 2.0;
		List<OcrFieldKind> relocated = new List<OcrFieldKind>();
		void Settle(OcrFieldKind kind)
		{
			FieldRect box = template.Box(kind);
			if (triggered.Contains(kind) && located.ContainsKey(kind))
			{
				Move(kind, located[kind].box, located[kind].placement.Quadrant);
				relocated.Add(kind);
				notes.Add($"The {Describe(kind)} was not at the template's box on {suspects[kind].Count(f => f)} of {read} sheets. It was found {DescribeMove(box, located[kind].box)} on {located[kind].placement.Support} of {located[kind].placement.Samples} sheets examined. Consider moving the box in the template.");
				return;
			}
			if (triggered.Contains(kind))
			{
				notes.Add($"The {Describe(kind)} is in doubt on {suspects[kind].Count(f => f)} of {read} sheets, but no better place for it than the template's box was found; those entries are marked for review.");
				return;
			}
			// A box not in doubt by itself follows the others when the move brings it onto the lettering found around it: the place
			// its field was found at lies clearly more inside the moved box than inside the box as it is.
			FieldRect shifted = new FieldRect(box.X1 + shiftX, box.Y1 + shiftY, box.X2 + shiftX, box.Y2 + shiftY);
			if (located.TryGetValue(kind, out (FieldPlacement placement, FieldRect box) own))
			{
				int quadrant = own.placement.Quadrant;
				(double a0, double a1, double u0, double u1) = TextFrame.Of(quadrant, box);
				(double m0, double m1, double mu0, double mu1) = TextFrame.Of(quadrant, shifted);
				double middle = (u0 + u1) / 2.0;
				double insideAsIs = own.placement.ShareInside(0.0, a1 - a0, u0 - middle, u1 - middle);
				double insideMoved = own.placement.ShareInside(m0 - a0, m1 - a0, mu0 - middle, mu1 - middle);
				if (insideMoved >= 0.8 && insideMoved >= insideAsIs + 0.1)
				{
					Move(kind, shifted, quadrant);
					relocated.Add(kind);
					notes.Add($"The {Describe(kind)} box was moved with it ({DescribeMove(box, shifted)}): the lettering around it lies there too.");
				}
			}
		}
		Settle(OcrFieldKind.SheetId);
		Settle(OcrFieldKind.Discipline);
		if (!located.ContainsKey(OcrFieldKind.Title) && Place(OcrFieldKind.Title, new[] { moved.Id, moved.Discipline }) is { } title)
		{
			located[OcrFieldKind.Title] = title;
		}
		Settle(OcrFieldKind.Title);
		if (relocated.Count == 0)
		{
			return notes;
		}
		// 3. Sheets are read again with the boxes where the fields are. When most of the set is affected the template itself is off
		// and every sheet is read again; otherwise only the sheets in doubt (a group with a title block of its own).
		bool mostOfTheSet = off.Count * 2 >= read;
		HashSet<int> offSet = new HashSet<int>(off);
		List<int> again = mostOfTheSet ? Enumerable.Range(0, readings.Length).Where(i => readings[i] != null && !readings[i]!.Unreadable && !readings[i]!.NotASheet).ToList() : off;
		SheetReading?[] second = new SheetReading?[again.Count];
		int done = 0;
		Parallel.For(0, again.Count, options, createWorker, (k, state, worker) =>
		{
			token.ThrowIfCancellationRequested();
			second[k] = worker.Read(again[k], moved);
			progress?.Invoke($"Reading sheets again where the fields were found ({Interlocked.Increment(ref done)} of {again.Count})...");
			return worker;
		}, worker => worker.Dispose());
		int replaced = 0;
		for (int k = 0; k < again.Count; k++)
		{
			SheetReading? fresh = second[k];
			SheetReading? old = readings[again[k]];
			if (fresh == null || old == null || fresh.Unreadable)
			{
				continue;
			}
			static string TextOf(SheetReading r, OcrFieldKind kind) => kind == OcrFieldKind.SheetId ? r.Id : kind == OcrFieldKind.Discipline ? r.Discipline : r.Title;
			// The sheet keeps whichever reading gives it more good fields; on equal terms the moved boxes win where the sheet (or
			// most of the set) was in doubt.
			int goodOld = relocated.Count(kind => !suspects[kind][again[k]] && OcrFieldRecognizer.IsPlausible(TextOf(old, kind), kind));
			int goodNew = relocated.Count(kind => OcrFieldRecognizer.IsPlausible(TextOf(fresh, kind), kind));
			if (goodNew < goodOld || (goodNew == goodOld && !offSet.Contains(again[k]) && !mostOfTheSet))
			{
				continue;
			}
			bool any = false;
			foreach (OcrFieldKind kind in relocated)
			{
				if (OcrFieldRecognizer.IsPlausible(TextOf(fresh, kind), kind))
				{
					Adopt(old, fresh, kind);
					any = true;
				}
			}
			if (any)
			{
				old.NeededOcr |= fresh.NeededOcr;
				old.RenderedForOcr |= fresh.RenderedForOcr;
				old.Blank = false;
				old.BlankAtBoxes = false;
				old.Relocated = true;
				replaced++;
			}
		}
		movedTemplate = moved;
		notes.Add($"{again.Count} sheet(s) were read again with the boxes where the fields were found; {replaced} took their entries from that reading.");
		return notes;
	}

	// True when a candidate (placed relative to its own field's box) lies in another box.
	private static bool Inside(FieldCandidate candidate, FieldRect ownBox, FieldRect zone)
	{
		(double a0, _, double u0, double u1) = TextFrame.Of(candidate.Quadrant, ownBox);
		(double z0, double z1, double zu0, double zu1) = TextFrame.Of(candidate.Quadrant, zone);
		double up = (u0 + u1) / 2.0 + candidate.Across;
		double start = a0 + candidate.Along;
		return up >= zu0 && up <= zu1 && start < z1 && start + candidate.Length > z0;
	}

	private static string DescribeMove(FieldRect from, FieldRect to)
	{
		double dx = (to.X1 + to.X2 - from.X1 - from.X2) / 2.0;
		double dy = (to.Y1 + to.Y2 - from.Y1 - from.Y2) / 2.0;
		List<string> parts = new List<string>();
		if (Math.Abs(dy) >= 1.0)
		{
			parts.Add($"{Math.Abs(dy):0} pt {(dy > 0 ? "higher" : "lower")}");
		}
		if (Math.Abs(dx) >= 1.0)
		{
			parts.Add($"{Math.Abs(dx):0} pt to the {(dx > 0 ? "right" : "left")}");
		}
		return parts.Count == 0 ? "in a box of a different size" : string.Join(" and ", parts);
	}
}
