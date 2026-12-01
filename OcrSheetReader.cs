using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace MbrohDrawingIndexCreator;

// A box on the page in PDF points, from the bottom-left corner of the page as displayed.
internal readonly record struct FieldRect(double X1, double Y1, double X2, double Y2)
{
	internal double Width => X2 - X1;

	internal double Height => Y2 - Y1;
}

// The template: where each field is expected, and which way its lettering runs when the template says so
// (0 level, 90 reading bottom to top, 180, 270; -1 = work it out from the sheets).
internal sealed class TemplateFields
{
	internal FieldRect Id;
	internal FieldRect Discipline;
	internal FieldRect Title;
	internal int IdTurn = -1;
	internal int DisciplineTurn = -1;
	internal int TitleTurn = -1;

	// Size of the template's page, which the boxes are measured on (0 when unknown).
	internal double PageWidth;
	internal double PageHeight;

	internal FieldRect Box(OcrFieldKind kind) => kind switch
	{
		OcrFieldKind.SheetId => Id,
		OcrFieldKind.Discipline => Discipline,
		_ => Title
	};

	// The title block runs upright: at least one box is clearly taller than wide and none is clearly wider than tall.
	internal bool Upright
	{
		get
		{
			FieldRect[] boxes = { Id, Discipline, Title };
			return boxes.Any(box => box.Height >= 1.5 * box.Width && box.Width > 0.0) && !boxes.Any(box => box.Width >= 1.5 * box.Height && box.Height > 0.0);
		}
	}

	internal int Turn(OcrFieldKind kind) => kind switch
	{
		OcrFieldKind.SheetId => IdTurn,
		OcrFieldKind.Discipline => DisciplineTurn,
		_ => TitleTurn
	};

	// A sheet that is a reduced or enlarged print of the template's sheet (same shape, different size: a half-size copy of a drawing)
	// has its title block scaled with it, so the boxes are scaled the same way. Other shapes are left alone.
	internal TemplateFields ForPage(double pageWidth, double pageHeight)
	{
		if (PageWidth <= 0.0 || PageHeight <= 0.0 || pageWidth <= 0.0 || pageHeight <= 0.0)
		{
			return this;
		}
		double sx = pageWidth / PageWidth;
		double sy = pageHeight / PageHeight;
		if ((Math.Abs(sx - 1.0) < 0.02 && Math.Abs(sy - 1.0) < 0.02) || Math.Abs(sx - sy) > 0.03 * sx)
		{
			return this;
		}
		FieldRect Scale(FieldRect r) => new FieldRect(r.X1 * sx, r.Y1 * sx, r.X2 * sx, r.Y2 * sx);
		return new TemplateFields
		{
			Id = Scale(Id), Discipline = Scale(Discipline), Title = Scale(Title),
			IdTurn = IdTurn, DisciplineTurn = DisciplineTurn, TitleTurn = TitleTurn,
			PageWidth = pageWidth, PageHeight = pageHeight
		};
	}
}

// Which way the lettering of each field runs in the set being read, learned as the sheets go by (from text layers, and from the
// direction in which OCR could read a field). Shared by the workers of a run.
internal sealed class OrientationMemory
{
	private readonly int[] _votes = new int[3 * 4];

	internal void Note(OcrFieldKind kind, int quadrant)
	{
		if (quadrant is 0 or 90 or 180 or 270)
		{
			Interlocked.Increment(ref _votes[(int)kind * 4 + quadrant / 90]);
		}
	}

	// The direction most sheets so far agree on, once there is more than a single sheet's word for it.
	internal int? Known(OcrFieldKind kind)
	{
		int best = -1;
		int bestVotes = 0;
		int total = 0;
		for (int q = 0; q < 4; q++)
		{
			int votes = Volatile.Read(ref _votes[(int)kind * 4 + q]);
			total += votes;
			if (votes > bestVotes)
			{
				bestVotes = votes;
				best = q;
			}
		}
		return bestVotes >= 2 && bestVotes * 3 >= total * 2 ? best * 90 : null;
	}
}

internal sealed class FieldReadings
{
	internal OcrFieldResult? Id;
	internal OcrFieldResult? Discipline;
	internal OcrFieldResult? Title;
	internal bool Blank;
	internal readonly List<OcrFieldResult> IdAll = new List<OcrFieldResult>();
	internal readonly List<OcrFieldResult> DisciplineAll = new List<OcrFieldResult>();
	internal readonly List<OcrFieldResult> TitleAll = new List<OcrFieldResult>();
}

// Reads title-block fields of one sheet by OCR from pictures of the field areas, which PDFium draws (only what lies in the area is
// drawn, so the drawing itself costs nothing). No user interface involved, so the app, the tests and the bench tools run the same code.
internal static class OcrSheetReader
{
	private const double OcrFieldMargin = 4.0;
	private const double OcrTitleMarginAlong = 6.0;
	private const double OcrTitleMarginAcross = 2.0;

	// Share of the title block image that must be dark for the page not to count as blank (a real title block has frame lines and text).
	private const double BlankInkFraction = 0.0005;

	// Cap on the size of one drawing, so a huge field or a tiny letter cannot ask for a gigabyte.
	private const double MaxFieldPixels = 24.0e6;

	// A first drawing at this resolution measures the lettering; the real one is then made as fine as that lettering needs.
	private const double ProbeDpi = 150.0;

	// A reading in one direction is taken as the field's direction when it reads as the field with at least this confidence.
	private const double TurnAcceptConfidence = 70.0;

	internal static double InkFraction(GrayImage image)
	{
		int dark = 0;
		foreach (byte value in image.Pixels)
		{
			if (value < 128)
			{
				dark++;
			}
		}
		return image.Pixels.Length == 0 ? 0.0 : (double)dark / image.Pixels.Length;
	}

	// The area drawn for a field: generously around the template's box, because sheets drawn by hand or by different people place
	// the lettering a little high, low or to one side, and the line nearest the expected place is read. Lettering runs along the
	// box's long side, so "across" is its short side: a sheet number takes a sixth of the box's length beyond each end and 60% of
	// its height above and below; a title 30% of its height (lines lying mostly outside the box are then left out by position).
	internal static FieldRect Cut(FieldRect box, OcrFieldKind kind, bool layout, double pageWidth, double pageHeight)
	{
		bool flat = box.Width >= box.Height;
		double along = flat ? box.Width : box.Height;
		double across = flat ? box.Height : box.Width;
		double padAlong;
		double padAcross;
		switch (kind)
		{
			case OcrFieldKind.SheetId:
				padAlong = Math.Max(OcrFieldMargin, along / 6.0);
				padAcross = Math.Max(OcrFieldMargin, 0.6 * across);
				break;
			case OcrFieldKind.Discipline:
				padAlong = OcrFieldMargin;
				padAcross = Math.Max(OcrFieldMargin, 0.6 * across);
				break;
			default:
				padAlong = OcrTitleMarginAlong;
				padAcross = layout ? Math.Max(OcrTitleMarginAcross, 0.3 * across) : OcrTitleMarginAcross;
				break;
		}
		double padX = flat ? padAlong : padAcross;
		double padY = flat ? padAcross : padAlong;
		return new FieldRect(Math.Max(0.0, box.X1 - padX), Math.Max(0.0, box.Y1 - padY), Math.Min(pageWidth, box.X2 + padX), Math.Min(pageHeight, box.Y2 + padY));
	}

	// The directions to try a field's lettering in, likeliest first. A direction found on the sheets themselves (settled: where the
	// set's lettering was located) is believed; otherwise what the set has shown so far comes first, then what the box's shape
	// suggests (lettering runs along a box's long side; upright lettering on drawings reads from the bottom up far more often than
	// from the top down). A box that is neither long nor tall goes by the other boxes of the template (upright: true when they are tall).
	internal static int[] Turns(FieldRect box, int settled, int? known, bool upright = false)
	{
		if (settled >= 0)
		{
			return new[] { settled };
		}
		int[] byShape = box.Width >= 1.5 * box.Height ? new[] { 0 } : box.Height >= 1.5 * box.Width || upright ? new[] { 90, 270, 0 } : new[] { 0, 90, 270 };
		if (!known.HasValue || byShape[0] == known.Value || (byShape.Length == 1 && known.Value != 180))
		{
			return byShape;
		}
		return new[] { known.Value }.Concat(byShape.Where(turn => turn != known.Value)).ToArray();
	}

	// Reads the wanted fields. wide = false: from the area at each template box. wide = true: from the search window around it (for
	// fields that had nothing readable at the box). Readings are added to result; false if no picture of the sheet could be made.
	internal static bool ReadFields(OcrEngineSet engines, OcrPresetSettings preset, bool secondLook, IPageReader pages, PageText info, OcrRunStats stats, string path, int pageIndex, TemplateFields fields, bool needId, bool needDiscipline, bool needTitle, bool wide, string logPath, FieldReadings result, OrientationMemory? memory = null)
	{
		double pageWidth = info.Width;
		double pageHeight = info.Height;
		bool layout = OcrFieldRecognizer.UsesLayout(engines.Engine);
		string sheetName = Path.GetFileName(path);
		List<(OcrFieldKind kind, FieldRect cut)> wanted = new List<(OcrFieldKind, FieldRect)>();
		foreach (OcrFieldKind kind in new[] { OcrFieldKind.SheetId, OcrFieldKind.Discipline, OcrFieldKind.Title })
		{
			bool need = kind == OcrFieldKind.SheetId ? needId : kind == OcrFieldKind.Discipline ? needDiscipline : needTitle;
			if (need)
			{
				wanted.Add((kind, wide ? TextFieldFinder.SearchWindow(fields.Box(kind), pageWidth, pageHeight) : Cut(fields.Box(kind), kind, layout, pageWidth, pageHeight)));
			}
		}
		if (wanted.Count == 0)
		{
			return true;
		}
		if (wanted.Any(w => w.cut.Width < 1.0 || w.cut.Height < 1.0))
		{
			AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR skipped for {sheetName} page {pageIndex + 1}: the page ({pageWidth:0} x {pageHeight:0} pt) is smaller than the template's title block area, so it is probably a different sheet size.");
			return false;
		}
		FieldRect region = new FieldRect(wanted.Min(w => w.cut.X1), wanted.Min(w => w.cut.Y1), wanted.Max(w => w.cut.X2), wanted.Max(w => w.cut.Y2));
		double unionArea = region.Width * region.Height;
		// Only the field areas are ever drawn. When they lie far apart (so the box around all of them would take in a lot of the drawing
		// itself) each is drawn on its own; drawing takes about the same time whatever the size, so one drawing is preferred.
		bool separate = unionArea > 3.0 * wanted.Sum(w => w.cut.Width * w.cut.Height);
		var timer = Diagnostics.Start(); // DIAG

		// Draws the field areas; the second value is the resolution actually used (a very large area is drawn coarser).
		(Func<FieldRect, GrayImage>? picture, double dpi) Draw(double dpi)
		{
			double pixels = (separate ? wanted.Max(w => w.cut.Width * w.cut.Height) : unionArea) * dpi * dpi / (72.0 * 72.0);
			if (pixels > 2.0 * MaxFieldPixels)
			{
				dpi *= Math.Sqrt(2.0 * MaxFieldPixels / pixels);
			}
			if (separate)
			{
				Dictionary<FieldRect, GrayImage> byField = new Dictionary<FieldRect, GrayImage>();
				foreach ((_, FieldRect cut) in wanted)
				{
					if (byField.ContainsKey(cut))
					{
						continue;
					}
					GrayImage? one = pages.Render(path, pageIndex, cut, dpi);
					if (one == null)
					{
						return (null, dpi);
					}
					byField[cut] = one;
				}
				return (cut => byField[cut], dpi);
			}
			GrayImage? whole = pages.Render(path, pageIndex, region, dpi);
			if (whole == null)
			{
				return (null, dpi);
			}
			double scaleX = whole.Width / region.Width;
			double scaleY = whole.Height / region.Height;
			Dictionary<FieldRect, GrayImage> crops = new Dictionary<FieldRect, GrayImage>();
			return (cut =>
			{
				if (!crops.TryGetValue(cut, out GrayImage? crop))
				{
					crop = whole.Crop((int)Math.Floor((cut.X1 - region.X1) * scaleX), (int)Math.Floor((region.Y2 - cut.Y2) * scaleY), (int)Math.Ceiling(cut.Width * scaleX), (int)Math.Ceiling(cut.Height * scaleY));
					crops[cut] = crop;
				}
				return crop;
			}, dpi);
		}

		// A scan has a resolution of its own: drawing it much finer only enlarges the scanner's noise and the reading gets worse
		// (measured: good at 300-450 DPI, garbage from 600), so it is drawn at the preset's resolution but never above 1.5 times its own.
		// Vector lettering has no resolution: a first drawing measures the letters of each field, and the real one is made fine enough
		// for the smallest of them to come out at the height the reader works at times the preset's oversample (a sheet printed at
		// half size has half-size lettering and so gets twice the DPI). Fields with larger lettering are then reduced to the same
		// letter height, so every field reaches the reader as if it had been drawn for itself.
		double drawDpi;
		Dictionary<FieldRect, double> fieldDpi = new Dictionary<FieldRect, double>();
		bool scan = info.NativeDpi(region) is double nativeDpi && nativeDpi > 0.0;
		if (scan)
		{
			drawDpi = secondLook ? OcrPresets.SecondLookDpi(preset.Preset) : OcrPresets.FirstPassDpi(preset.Preset);
			drawDpi = Math.Min(drawDpi, Math.Max(200.0, info.NativeDpi(region)!.Value * 1.5));
		}
		else
		{
			(Func<FieldRect, GrayImage>? probe, double probeDpi) = Draw(ProbeDpi);
			if (probe == null)
			{
				return false;
			}
			if (wanted.All(w => InkFraction(probe(w.cut)) < BlankInkFraction))
			{
				result.Blank = true;
				return true;
			}
			int target = OcrFieldRecognizer.TargetLetterHeight > 0 ? OcrFieldRecognizer.TargetLetterHeight : 44;
			double oversample = OcrPresets.Oversample(preset.Preset, secondLook);
			foreach ((_, FieldRect cut) in wanted)
			{
				int height = probe(cut).TypicalLetterHeight();
				if (height > 0)
				{
					fieldDpi[cut] = Math.Clamp(probeDpi * target * oversample / height, 100.0, 1200.0);
				}
			}
			drawDpi = fieldDpi.Count == 0 ? 300.0 : fieldDpi.Values.Max();
			Diagnostics.Split("ocr probe render", timer, sheetName); // DIAG
		}
		(Func<FieldRect, GrayImage>? drawn, double usedDpi) = Draw(drawDpi);
		Diagnostics.Split("ocr render", timer, sheetName); // DIAG
		if (drawn == null)
		{
			return false;
		}
		GrayImage picture(FieldRect cut)
		{
			GrayImage crop = drawn(cut);
			return fieldDpi.TryGetValue(cut, out double own) && own < usedDpi / 1.1 ? crop.Shrink(own / usedDpi) : crop;
		}
		if (scan && wanted.All(w => InkFraction(picture(w.cut)) < BlankInkFraction))
		{
			result.Blank = true;
			return true;
		}
		if (scan)
		{
			stats.AddImageRead(false);
		}
		else
		{
			stats.AddVectorRead();
		}

		// Where a field's box lies within a cut, as fractions from the cut's top-left corner (other fields' boxes may reach outside it).
		FieldBox BoxIn(FieldRect field, FieldRect cut, bool clamp)
		{
			double w = Math.Max(1e-6, cut.Width);
			double h = Math.Max(1e-6, cut.Height);
			FieldBox box = new FieldBox((field.X1 - cut.X1) / w, (cut.Y2 - field.Y2) / h, (field.X2 - cut.X1) / w, (cut.Y2 - field.Y1) / h);
			return clamp ? new FieldBox(Math.Clamp(box.Left, 0.0, 1.0), Math.Clamp(box.Top, 0.0, 1.0), Math.Clamp(box.Right, 0.0, 1.0), Math.Clamp(box.Bottom, 0.0, 1.0)) : box;
		}

		try
		{
			foreach ((OcrFieldKind kind, FieldRect cut) in wanted)
			{
				GrayImage field = picture(cut);
				FieldBox box = BoxIn(fields.Box(kind), cut, true);
				List<(OcrFieldKind, FieldBox)> others = new[] { OcrFieldKind.SheetId, OcrFieldKind.Discipline, OcrFieldKind.Title }.Where(other => other != kind).Select(other => (other, BoxIn(fields.Box(other), cut, false))).ToList();
				OcrFieldResult? best = null;
				List<OcrFieldResult> bestAll = new List<OcrFieldResult>();
				foreach (int turn in Turns(fields.Box(kind), fields.Turn(kind), memory?.Known(kind), fields.Upright))
				{
					OcrFieldResult read = OcrFieldRecognizer.ReadAll(engines.Engine, field.Turn(turn), kind, preset.OptionsFor(kind, secondLook), out List<OcrFieldResult> all, box.Turn(turn), others.Select(o => (o.Item1, o.Item2.Turn(turn))).ToList(), wide);
					bool reads = OcrFieldRecognizer.IsPlausible(read.Text, kind);
					if (best == null || Preferred(best, read, kind).Equals(read))
					{
						best = read;
						bestAll = all;
					}
					if (reads && read.Confidence >= TurnAcceptConfidence)
					{
						memory?.Note(kind, turn);
						break;
					}
				}
				switch (kind)
				{
					case OcrFieldKind.SheetId:
						result.IdAll.AddRange(bestAll);
						result.Id = Preferred(result.Id, best!.Value, kind);
						break;
					case OcrFieldKind.Discipline:
						result.DisciplineAll.AddRange(bestAll);
						result.Discipline = Preferred(result.Discipline, best!.Value, kind);
						break;
					default:
						result.TitleAll.AddRange(bestAll);
						result.Title = Preferred(result.Title, best!.Value, kind);
						break;
				}
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			AppLog.TryAppend(logPath, $"{DateTime.Now}: OCR failed on {sheetName} page {pageIndex + 1}: {ex.Message}");
			return false;
		}
		Diagnostics.Split("ocr recognize", timer, sheetName); // DIAG
		return true;
	}

	// Every line of lettering in the search window around one field's box, read once each, with where it lies relative to the box
	// (see FieldRelocation). Used on a sample of sheets to find out where a field really is.
	internal static List<FieldCandidate> ReadCandidates(OcrEngineSet engines, OcrPresetSettings preset, IPageReader pages, PageText info, string path, int pageIndex, TemplateFields fields, OcrFieldKind kind, OrientationMemory? memory, int maximum = 16)
	{
		List<FieldCandidate> candidates = new List<FieldCandidate>();
		FieldRect box = fields.Box(kind);
		FieldRect cut = TextFieldFinder.SearchWindow(box, info.Width, info.Height);
		if (cut.Width < 1.0 || cut.Height < 1.0)
		{
			return candidates;
		}
		double dpi;
		if (info.NativeDpi(cut) is double native && native > 0.0)
		{
			dpi = Math.Min(OcrPresets.FirstPassDpi(preset.Preset), Math.Max(200.0, native * 1.5));
		}
		else
		{
			GrayImage? probe = pages.Render(path, pageIndex, cut, ProbeDpi);
			if (probe == null)
			{
				return candidates;
			}
			int height = probe.TypicalLetterHeight();
			int target = OcrFieldRecognizer.TargetLetterHeight > 0 ? OcrFieldRecognizer.TargetLetterHeight : 44;
			dpi = height <= 0 ? 300.0 : Math.Clamp(ProbeDpi * target * OcrPresets.Oversample(preset.Preset, false) / height, 100.0, 1200.0);
		}
		double pixels = cut.Width * cut.Height * dpi * dpi / (72.0 * 72.0);
		if (pixels > MaxFieldPixels)
		{
			dpi *= Math.Sqrt(MaxFieldPixels / pixels);
		}
		GrayImage? picture = pages.Render(path, pageIndex, cut, dpi);
		if (picture == null)
		{
			return candidates;
		}
		int turn = Turns(box, fields.Turn(kind), memory?.Known(kind), fields.Upright)[0];
		GrayImage turned = picture.Turn(turn);
		FieldBox inPicture = new FieldBox((box.X1 - cut.X1) / cut.Width, (cut.Y2 - box.Y2) / cut.Height, (box.X2 - cut.X1) / cut.Width, (cut.Y2 - box.Y1) / cut.Height).Turn(turn);
		double perPixel = (turn is 0 or 180 ? cut.Width : cut.Height) / turned.Width;
		double boxStart = inPicture.Left * turned.Width;
		double boxMiddle = (inPicture.Top + inPicture.Bottom) / 2.0 * turned.Height;
		try
		{
			foreach ((TextLine line, string text, double confidence) in OcrFieldRecognizer.ReadLines(engines.Engine, turned, kind, inPicture, maximum))
			{
				candidates.Add(new FieldCandidate(text, confidence, (line.X0 - boxStart) * perPixel, (boxMiddle - line.CenterY) * perPixel, (line.X1 - line.X0 + 1) * perPixel, line.LetterHeight * perPixel, turn, false));
			}
		}
		catch (Exception ex) when (ex is not OperationCanceledException)
		{
			candidates.Clear();
		}
		return candidates;
	}

	// The better of two readings of the same field: a usable one beats an unusable one, then higher confidence wins.
	internal static OcrFieldResult Preferred(OcrFieldResult? current, OcrFieldResult candidate, OcrFieldKind kind)
	{
		if (!current.HasValue)
		{
			return candidate;
		}
		bool currentUsable = OcrFieldRecognizer.IsPlausible(current.Value.Text, kind);
		bool candidateUsable = OcrFieldRecognizer.IsPlausible(candidate.Text, kind);
		if (currentUsable != candidateUsable)
		{
			return candidateUsable ? candidate : current.Value;
		}
		return candidate.Confidence > current.Value.Confidence ? candidate : current.Value;
	}
}
