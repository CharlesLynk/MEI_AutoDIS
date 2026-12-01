using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text.RegularExpressions;
using Tesseract;

namespace MbrohDrawingIndexCreator
{
	internal enum OcrFieldKind
	{
		SheetId,
		Discipline,
		Title
	}

	internal readonly record struct OcrFieldResult(string Text, double Confidence, int Variant, bool Large = false);

	// Ways of preparing a field image before it is read. CAD lettering is often hairline-thin and italic: thickening keeps thin
	// strokes (a thin italic "II" is otherwise often dropped), de-slanting straightens italics.
	internal enum OcrVariant
	{
		Plain = 0,
		Thick = 1,
		Deslant = 2,
		ThickDeslant = 3
	}

	// How hard to try on one field. The OCR presets (OcrPreset.cs) map onto these.
	// FirstPass: every variant listed is read and the best-scoring reading wins (two cheap reads catch most mistakes).
	// MaxRetries: if that result is still doubtful, up to this many of the other variants are tried, stopping at the first good one.
	internal readonly record struct OcrReadOptions(IReadOnlyList<OcrVariant> FirstPass, int MaxRetries);

	// A reader of lettering. Confidence is 0-100. Instances are not shared between threads.
	internal interface IOcrEngine : IDisposable
	{
		string Name { get; }

		// True when one call reads a block of several lines (Tesseract). A line recogniser (PP-OCR) reads one line per call, so a
		// title is split into its lines first.
		bool ReadsBlocks { get; }

		(string Text, double Confidence) Read(GrayImage image, bool block);
	}

	internal sealed class TesseractOcrEngine : IOcrEngine
	{
		private readonly bool _owns;

		internal TesseractEngine Engine { get; }

		public string Name { get; }

		public bool ReadsBlocks => true;

		internal TesseractOcrEngine(TesseractEngine engine, string name, bool owns = true)
		{
			Engine = engine;
			Name = name;
			_owns = owns;
		}

		public (string Text, double Confidence) Read(GrayImage image, bool block)
		{
			using Pix pix = Pix.LoadFromMemory(image.Pad(24).ToBmp());
			using Page page = Engine.Process(pix, block ? PageSegMode.SingleBlock : PageSegMode.SingleLine);
			return ((page.GetText() ?? string.Empty).Trim(), page.GetMeanConfidence() * 100.0);
		}

		public void Dispose()
		{
			if (_owns)
			{
				Engine.Dispose();
			}
		}
	}

	// Reads one title-block field from a cropped image.
	// No character whitelist is used (switching it per field made every read much slower); OcrTextCleanup repairs the text instead.
	internal static class OcrFieldRecognizer
	{
		private const double ItalicSlope = 0.2;

		private static readonly OcrVariant[] RetryOrder = { OcrVariant.Thick, OcrVariant.Deslant, OcrVariant.ThickDeslant, OcrVariant.Plain };

		// Confidence (0-100) at which a plausible reading is accepted without trying other image variants.
		internal static double AcceptConfidence(OcrFieldKind kind) => kind == OcrFieldKind.Title ? 70.0 : 85.0;

		// Capital letters of about this many pixels read best (44 beat 34 and 54 against hand-read sheets). The reader brings every line to its own working height, so a finer drawing
		// than this does not help; letters taller than TargetLetterHeight * ShrinkTolerance are shrunk to it.
		internal static int TargetLetterHeight { get; set; } = 44;
		private const double ShrinkTolerance = 1.3;

		// Tools and experiments can switch the shrinking off (0) or change the height.

		private static long _heightSum;
		private static int _heightCount;
		private static int _shrunkCount;
		
		internal static void ResetScaleStats()
		{
			Interlocked.Exchange(ref _heightSum, 0);
			Interlocked.Exchange(ref _heightCount, 0);
			Interlocked.Exchange(ref _shrunkCount, 0);
		}

		internal static string DescribeScaleStats()
		{
			int count = Volatile.Read(ref _heightCount);
			if (count == 0)
			{
				return "no letter heights measured";
			}
			return $"letter height before reading averaged {Volatile.Read(ref _heightSum) / (double)count:0} px over {count} image(s) ({Volatile.Read(ref _shrunkCount)} shrunk to about {TargetLetterHeight} px)";
		}

		private static GrayImage Normalize(GrayImage image, OcrFieldKind kind)
		{
			if (TargetLetterHeight <= 0)
			{
				return image;
			}
			GrayImage result = image.NormalizeLineHeight(TargetLetterHeight, ShrinkTolerance, out int before, out bool shrunk);
			if (before > 0)
			{
				Interlocked.Add(ref _heightSum, before);
				Interlocked.Increment(ref _heightCount);
				if (shrunk)
				{
					Interlocked.Increment(ref _shrunkCount);
				}
			}
			return result;
		}

		private static GrayImage Prepare(GrayImage cleaned, OcrVariant variant) => variant switch
		{
			OcrVariant.Thick => cleaned.Thicken(),
			OcrVariant.Deslant => cleaned.Deslant(ItalicSlope),
			OcrVariant.ThickDeslant => cleaned.Thicken().Deslant(ItalicSlope),
			_ => cleaned
		};

		internal static OcrFieldResult Read(TesseractEngine engine, GrayImage field, OcrFieldKind kind, OcrReadOptions options) => ReadAll(engine, field, kind, options, out _);

		internal static OcrFieldResult ReadAll(TesseractEngine engine, GrayImage field, OcrFieldKind kind, OcrReadOptions options, out List<OcrFieldResult> all, double anchorFraction = 0.5)
			=> ReadAll(new TesseractOcrEngine(engine, string.Empty, false), field, kind, options, out all, anchorFraction);

		// anchorFraction: where the field's line is expected, from the top of the picture (0.5 = the middle).
		internal static OcrFieldResult ReadAll(IOcrEngine engine, GrayImage field, OcrFieldKind kind, OcrReadOptions options, out List<OcrFieldResult> all, double anchorFraction = 0.5)
			=> ReadAll(engine, field, kind, options, out all, kind == OcrFieldKind.Title ? new FieldBox(0.0, 0.0, 1.0, 1.0) : FieldBox.FromAnchor(anchorFraction));

		// With a line reader (PP-OCR) the lines of lettering are found by their shape and the template's box only says where to start
		// looking (TextLayout). Tesseract keeps the earlier clean-up, which takes the rows of ink of the picture as the lines: measured on
		// the Bachman scans it reads sheet numbers better that way. The bench tools set LayoutOverride to compare the two.
		internal static bool UsesLayout(IOcrEngine engine) => LayoutOverride ?? !engine.ReadsBlocks;

		internal static bool? LayoutOverride { get; set; }

		// Bench tools set this to see each field picture and the lines found in it. // DIAG
		internal static Action<OcrFieldKind, GrayImage, FieldBox, TextLayout>? Trace { get; set; }

		// How a line reader (PP-OCR) takes the lettering on its first read.
		internal static OcrVariant[] LineReaderFirstPass { get; set; } = { OcrVariant.Plain };

		// CAD lettering drawn with a hairline pen: strokes thinner than this share of the letter height. A line reader drops such strokes
		// when they stand alone (the I of "PLANS II"), so those lines are thickened before it reads them. Scanned lettering is heavier and is left alone.
		private const double HairlineFraction = 0.07;

		// A slash, bar or backslash standing alone or ending a title is a thin or slanted stroke misread (an italic "II" read as "/"):
		// no title is written that way, so such a reading is tried again with the strokes thickened.
		private static readonly Regex DanglingMark = new Regex(@"(^|\s)[/\\|]+(\s|$)|[/\\|]\s*$", RegexOptions.Compiled | RegexOptions.Multiline);

		internal static bool HasDanglingMark(string text) => DanglingMark.IsMatch(text ?? string.Empty);

		internal static bool ThickenHairlines { get; set; } = true;

		// Reads one field from a picture cut generously around the template's box (box: where that box lies in the picture), so lettering
		// drawn a little high, low or to one side is still inside. A single-line field (sheet number, discipline) is the line nearest
		// the box; a title is the lines inside it.
		// Also returns every distinct reading the passes produced. The index analysis chooses between them using what the
		// rest of the drawing set looks like, which settles cases where the most confident reading is not the one that fits.
		// others: where the template's other fields lie, in this picture's fractions (they may reach outside it). A line that plainly belongs
		// to one of them is not taken for this field.
		// search: the picture is the wide area around the box, read because nothing was found at the box itself. More of the nearby
		// lines are tried, and a title is the block of lines nearest the box rather than the lines inside it.
		internal static OcrFieldResult ReadAll(IOcrEngine engine, GrayImage field, OcrFieldKind kind, OcrReadOptions options, out List<OcrFieldResult> all, FieldBox box, IReadOnlyList<(OcrFieldKind Kind, FieldBox Box)>? others = null, bool search = false)
		{
			all = new List<OcrFieldResult>();
			return UsesLayout(engine) ? ReadByLayout(engine, field, kind, options, all, box, others ?? Array.Empty<(OcrFieldKind, FieldBox)>(), search) : ReadByRows(engine, field, kind, options, all, (box.Top + box.Bottom) / 2.0);
		}

		private static OcrFieldResult ReadByLayout(IOcrEngine engine, GrayImage field, OcrFieldKind kind, OcrReadOptions options, List<OcrFieldResult> collected, FieldBox box, IReadOnlyList<(OcrFieldKind Kind, FieldBox Box)> others, bool search)
		{
			TextLayout layout = TextLayout.Find(field);
			Trace?.Invoke(kind, field, box, layout); // DIAG
			// Tesseract reads the variants its preset lists. A line reader reads each line once, as it is; hairline lettering was given some
			// weight when the line was cut out (ForReader). The other variants are only tried when a reading is doubtful.
			IReadOnlyList<OcrVariant> firstPass = engine.ReadsBlocks ? options.FirstPass : LineReaderFirstPass;
			GrayImage ForReader(TextLine line) => PrepareLine(engine, layout, line, kind);
			OcrFieldResult? best = null;
			List<GrayImage>? bestPictures = null;
			void Take(List<GrayImage> pictures)
			{
				foreach (OcrVariant variant in firstPass)
				{
					OcrFieldResult candidate = Recognize(engine, pictures, kind, variant);
					if (kind != OcrFieldKind.Title && IsCaption(candidate.Text))
					{
						continue;
					}
					collected.Add(candidate);
					if (best == null || Score(candidate, kind) > Score(best.Value, kind))
					{
						best = candidate;
						bestPictures = pictures;
					}
				}
			}
			if (kind == OcrFieldKind.Title)
			{
				List<TextLine> lines = TitleLines(layout, field, box, others);
				if (lines.Count == 0 && search)
				{
					lines = NearestTitleBlock(layout, field, box, others);
				}
				if (lines.Count > 0)
				{
					// One picture of the whole title for an engine that reads a block, one per line otherwise.
					Take(engine.ReadsBlocks ? new List<GrayImage> { Normalize(layout.Cut(lines), kind) } : lines.Select(ForReader).ToList());
				}
			}
			else
			{
				// The line nearest the box first. If it does not read as the field it may be a neighbour's line or a printed caption (a
				// discipline drawn above its box, a sheet number beside "DWG NO."), so the search moves outwards, line by line, until one
				// does; the analysis picks among the readings by fit.
				foreach (TextLine line in RankLines(layout, field, box, others).Take(search ? MaxLinesSearched : MaxLinesTried))
				{
					Take(new List<GrayImage> { ForReader(line) });
					if (best != null && IsAcceptable(best.Value, kind))
					{
						break;
					}
				}
			}
			if (best == null || bestPictures == null)
			{
				OcrFieldResult nothing = new OcrFieldResult(string.Empty, 0.0, 0);
				collected.Add(nothing);
				return nothing;
			}
			int tries = 0;
			foreach (OcrVariant variant in RetryOrder)
			{
				if (tries >= options.MaxRetries || IsAcceptable(best.Value, kind))
				{
					break;
				}
				if (firstPass.Contains(variant))
				{
					continue;
				}
				tries++;
				OcrFieldResult candidate = Recognize(engine, bestPictures, kind, variant);
				collected.Add(candidate);
				if (Score(candidate, kind) > Score(best.Value, kind))
				{
					best = candidate;
				}
			}
			// Lines that were read on the way to the one that reads as the field (a caption, a neighbouring cell) are not readings of it.
			if (kind != OcrFieldKind.Title && IsPlausible(best.Value.Text, kind))
			{
				collected.RemoveAll(reading => !IsPlausible(reading.Text, kind));
			}
			return best.Value;
		}

		// One line cut out alone and made ready for the reader: brought to the working letter height, and given some weight if its
		// strokes are hairlines.
		private static GrayImage PrepareLine(IOcrEngine engine, TextLayout layout, TextLine line, OcrFieldKind kind)
		{
			GrayImage cut = layout.Cut(line);
			bool hairline = !engine.ReadsBlocks && ThickenHairlines && cut.StrokeWidth() < HairlineFraction * line.LetterHeight;
			cut = Normalize(cut, kind);
			return hairline ? cut.Thicken() : cut;
		}

		// Every line of lettering in a picture of the area around a box, nearest the box first, each read once. Used to find out where
		// a field really sits when it is not where the template says (FieldRelocation).
		internal static List<(TextLine Line, string Text, double Confidence)> ReadLines(IOcrEngine engine, GrayImage picture, OcrFieldKind kind, FieldBox box, int maximum)
		{
			TextLayout layout = TextLayout.Find(picture);
			List<(TextLine, string, double)> read = new List<(TextLine, string, double)>();
			foreach (TextLine line in layout.Lines.Where(l => l.Letters >= 2 && !l.CutByEdge).OrderBy(l => Distance(l, picture, box)).Take(maximum).ToList())
			{
				(string text, double confidence) = engine.Read(PrepareLine(engine, layout, line, kind), false);
				if (!string.IsNullOrWhiteSpace(text))
				{
					read.Add((line, text.Trim(), confidence));
				}
			}
			return read;
		}

		// How many lines around a single-line field's box are read, nearest first, before giving up on finding one that reads as the field.
		private const int MaxLinesTried = 6;

		// The same when the wide area around the box is searched (more cells are in view).
		private const int MaxLinesSearched = 10;

		private static bool IsCaption(string text) => TitleBlockTerms.IsCaption(text) || TitleBlockTerms.IsDateOrScale(text);

		// The reading from before the layout finder: the rows of ink of the picture are taken as its lines.
		private static OcrFieldResult ReadByRows(IOcrEngine engine, GrayImage field, OcrFieldKind kind, OcrReadOptions options, List<OcrFieldResult> collected, double anchorFraction)
		{
			GrayImage lined = field.RemoveLongLines(0.25, 0.85, kind != OcrFieldKind.Title);
			GrayImage cleaned = Normalize((kind == OcrFieldKind.Title ? lined.RemoveFrameBands().KeepTextLines(false).RemoveEdgeBars() : lined.SelectNearestLine(anchorFraction).KeepMainCluster()).CropToInk(), kind);
			List<GrayImage> pictures = kind == OcrFieldKind.Title && !engine.ReadsBlocks ? cleaned.SplitLines() : new List<GrayImage> { cleaned };
			OcrFieldResult? best = null;
			foreach (OcrVariant variant in options.FirstPass)
			{
				OcrFieldResult candidate = Recognize(engine, pictures, kind, variant);
				collected.Add(candidate);
				if (best == null || Score(candidate, kind) > Score(best.Value, kind))
				{
					best = candidate;
				}
			}
			if (best == null)
			{
				best = Recognize(engine, pictures, kind, OcrVariant.Plain);
				collected.Add(best.Value);
			}
			if (options.MaxRetries > 0 && !IsAcceptable(best.Value, kind))
			{
				int tries = 0;
				foreach (OcrVariant variant in RetryOrder)
				{
					if (tries >= options.MaxRetries)
					{
						break;
					}
					if (options.FirstPass.Contains(variant))
					{
						continue;
					}
					tries++;
					OcrFieldResult candidate = Recognize(engine, pictures, kind, variant);
					collected.Add(candidate);
					if (Score(candidate, kind) > Score(best.Value, kind))
					{
						best = candidate;
					}
					if (IsAcceptable(best.Value, kind))
					{
						break;
					}
				}
			}
			// A single-line field whose nearest line did not read as the field may be one of its neighbours' lines (a discipline drawn above its
			// box, a sheet number beside a "DWG NO." caption): the next nearest lines are read too and the analysis picks by fit.
			if (kind != OcrFieldKind.Title && !IsAcceptable(best.Value, kind))
			{
				for (int rank = 1; rank <= 2; rank++)
				{
					GrayImage? other = lined.SelectLine(anchorFraction, rank)?.CropToInk();
					other = other == null ? null : Normalize(other.KeepMainCluster().CropToInk(), kind);
					if (other == null)
					{
						break;
					}
					OcrFieldResult candidate = Recognize(engine, new[] { other }, kind, OcrVariant.Plain);
					if (IsCaption(candidate.Text))
					{
						continue;
					}
					collected.Add(candidate);
					if (Score(candidate, kind) > Score(best.Value, kind))
					{
						best = candidate;
					}
				}
			}
			return best.Value;
		}
		// How far a line lies from a box, in box heights. The distance that counts is up and down: a short word may stand at either end
		// of a wide box.
		private static double Distance(TextLine line, GrayImage picture, FieldBox box)
		{
			double left = box.Left * picture.Width;
			double right = box.Right * picture.Width;
			double top = box.Top * picture.Height;
			double bottom = box.Bottom * picture.Height;
			double boxHeight = Math.Max(1.0, bottom - top);
			double beside = Math.Max(0.0, Math.Max(left - line.X1, line.X0 - right));
			return Math.Abs(line.CenterY - (top + bottom) / 2.0) / boxHeight + 0.5 * beside / boxHeight;
		}

		// The share of the line's height that lies inside the box.
		private static double ShareInside(TextLine line, GrayImage picture, FieldBox box)
		{
			if (line.X1 < box.Left * picture.Width || line.X0 > box.Right * picture.Width)
			{
				return 0.0;
			}
			double overlap = Math.Min(line.Y1, box.Bottom * picture.Height) - Math.Max(line.Y0, box.Top * picture.Height) + 1;
			return Math.Clamp(overlap / (line.Y1 - line.Y0 + 1), 0.0, 1.0);
		}

		private static bool AcrossARule(TextLayout layout, TextLine line, GrayImage picture, FieldBox box) =>
			layout.RuleBetween(line.CenterY, (box.Top + box.Bottom) / 2.0 * picture.Height, line.X0, line.X1);

		// The lines a single-line field could be, nearest the template's box first. Tried only after the others: a line that runs off
		// the picture (a neighbour seen in part), one lone shape (rarely lettering), a line beyond a rule of the frame (another cell),
		// and a line that sits inside the title's box.
		private static List<TextLine> RankLines(TextLayout layout, GrayImage picture, FieldBox box, IReadOnlyList<(OcrFieldKind Kind, FieldBox Box)> others)
		{
			double Rank(TextLine line)
			{
				double rank = Distance(line, picture, box) + (line.CutByEdge ? 0.75 : 0.0) + (line.Letters < 2 ? 0.75 : 0.0) + (AcrossARule(layout, line, picture, box) ? 1.0 : 0.0);
				foreach ((OcrFieldKind kind, FieldBox other) in others)
				{
					if (kind == OcrFieldKind.Title && ShareInside(line, picture, other) >= 0.5 && ShareInside(line, picture, box) < 0.5)
					{
						rank += 0.75;
					}
				}
				return rank;
			}
			return layout.Lines.OrderBy(Rank).ToList();
		}

		// The lines of a title: those that lie at least half inside the template's box, top to bottom, in the same cell of the frame.
		// Left out: a line the picture cuts off at its top or bottom, lettering much smaller than the title's own, and smaller lettering
		// that stands at another field's box (the discipline printed over the title, when the box takes it in).
		private static List<TextLine> TitleLines(TextLayout layout, GrayImage picture, FieldBox box, IReadOnlyList<(OcrFieldKind Kind, FieldBox Box)> others)
		{
			List<TextLine> inside = layout.Lines.Where(line => ShareInside(line, picture, box) >= 0.5).ToList();
			List<TextLine> whole = inside.Where(line => !line.CutAbove && !line.CutBelow && line.Letters >= 2).ToList();
			if (whole.Count == 0)
			{
				whole = inside.Where(line => line.Letters >= 2).ToList();
			}
			List<TextLine> sameCell = whole.Where(line => !AcrossARule(layout, line, picture, box)).ToList();
			if (sameCell.Count > 0)
			{
				whole = sameCell;
			}
			if (whole.Count == 0)
			{
				return whole;
			}
			int tallest = whole.Max(line => line.LetterHeight);
			whole = whole.Where(line => line.LetterHeight >= 0.5 * tallest).ToList();
			foreach ((OcrFieldKind kind, FieldBox other) in others)
			{
				if (kind == OcrFieldKind.Title || whole.Count < 2)
				{
					continue;
				}
				// Of the lines taken so far, the one nearest the other field's box, when it is close to that box and lettered smaller.
				TextLine claimed = whole.OrderBy(line => Distance(line, picture, other)).First();
				if (Distance(claimed, picture, other) <= 1.0 && claimed.LetterHeight < 0.8 * tallest)
				{
					whole.Remove(claimed);
				}
			}
			return whole;
		}

		// Where a sheet keeps its title away from the template's box: the line of lettering nearest the box that is not another
		// field's, with the lines of the same lettering directly above and below it in the same cell of the frame.
		private static List<TextLine> NearestTitleBlock(TextLayout layout, GrayImage picture, FieldBox box, IReadOnlyList<(OcrFieldKind Kind, FieldBox Box)> others)
		{
			bool Elsewhere(TextLine line) => others.Any(o => o.Kind != OcrFieldKind.Title && ShareInside(line, picture, o.Box) >= 0.5);
			List<TextLine> usable = layout.Lines.Where(line => line.Letters >= 3 && !line.CutAbove && !line.CutBelow && !Elsewhere(line)).ToList();
			if (usable.Count == 0)
			{
				return usable;
			}
			TextLine seed = usable.OrderBy(line => Distance(line, picture, box)).First();
			List<TextLine> block = new List<TextLine> { seed };
			usable.Remove(seed);
			bool grew = true;
			while (grew)
			{
				grew = false;
				int top = block.Min(l => l.Y0), bottom = block.Max(l => l.Y1), left = block.Min(l => l.X0), right = block.Max(l => l.X1);
				foreach (TextLine line in usable)
				{
					double ratio = line.LetterHeight / (double)Math.Max(1, seed.LetterHeight);
					int gap = Math.Max(line.Y0 - bottom, top - line.Y1);
					if (ratio >= 0.7 && ratio <= 1.4 && gap <= 1.2 * seed.LetterHeight && line.X0 < right && line.X1 > left
						&& !layout.RuleBetween(line.CenterY, seed.CenterY, Math.Max(left, line.X0), Math.Min(right, line.X1)))
					{
						block.Add(line);
						usable.Remove(line);
						grew = true;
						break;
					}
				}
			}
			return block.OrderBy(l => l.Y0).ToList();
		}

		private static OcrFieldResult Recognize(IOcrEngine engine, IReadOnlyList<GrayImage> pictures, OcrFieldKind kind, OcrVariant variant)
		{
			bool block = kind == OcrFieldKind.Title && engine.ReadsBlocks;
			List<string> lines = new List<string>();
			double weighted = 0.0;
			int characters = 0;
			double only = 0.0;
			foreach (GrayImage picture in pictures)
			{
				(string text, double confidence) = engine.Read(Prepare(picture, variant), block);
				text = text.Trim();
				only = confidence;
				if (text.Length == 0)
				{
					continue;
				}
				lines.Add(text);
				weighted += confidence * text.Length;
				characters += text.Length;
			}
			// One picture: the engine's own confidence. Several lines: the average over their characters.
			double overall = pictures.Count == 1 ? only : characters == 0 ? 0.0 : weighted / characters;
			return new OcrFieldResult(string.Join("\n", lines), overall, (int)variant);
		}

		internal static bool IsAcceptable(OcrFieldResult result, OcrFieldKind kind)
		{
			return result.Confidence >= AcceptConfidence(kind) && IsPlausible(result.Text, kind) && !(kind == OcrFieldKind.Title && HasDanglingMark(result.Text));
		}

		private static double Score(OcrFieldResult result, OcrFieldKind kind)
		{
			return result.Confidence + (IsPlausible(result.Text, kind) ? 20.0 : 0.0) - (string.IsNullOrWhiteSpace(result.Text) ? 100.0 : 0.0) - (kind == OcrFieldKind.Title && HasDanglingMark(result.Text) ? 25.0 : 0.0);
		}

		internal static bool IsPlausible(string text, OcrFieldKind kind)
		{
			if (string.IsNullOrWhiteSpace(text))
			{
				return false;
			}
			switch (kind)
			{
				case OcrFieldKind.SheetId:
					return OcrTextCleanup.IsPlausibleSheetId(OcrTextCleanup.CleanSheetId(text, true));
				case OcrFieldKind.Discipline:
					// A few words of letters; disciplines are also written "MECHANICAL - HVAC", "INSTRUMENTATION & CONTROLS", "ELEC.".
					return Regex.IsMatch(text.Trim(), @"^[A-Za-z][A-Za-z &/\-.,()']{2,40}$") && text.Count(char.IsLetter) >= 3;
				default:
					int letters = 0;
					foreach (char c in text)
					{
						if (char.IsLetter(c))
						{
							letters++;
						}
					}
					return letters >= 3 && letters >= text.Length * 0.6;
			}
		}
	}
}