using System;
using System.Collections.Generic;
using System.Linq;

namespace MbrohDrawingIndexCreator
{
	// What the text layer holds for one field.
	internal sealed class TextFind
	{
		internal string Text = string.Empty;
		internal List<TextWord> Words = new List<TextWord>();

		// Found by searching outwards from the template's box rather than inside it.
		internal bool Searched;

		// How far from the box it was found, in box heights (0 inside).
		internal double Distance;

		// The direction the lettering reads in (0, 90, 180, 270), or -1 when nothing was found.
		internal int Quadrant = -1;

		// Other texts the search would have settled for, best first (the index analysis picks the one that fits the set).
		internal List<ReadingCandidate> Alternatives = new List<ReadingCandidate>();

		internal bool Found => !string.IsNullOrWhiteSpace(Text);
	}

	// Finds a field's text in the page's text layer. The template's box is where to start: what lies inside it is taken as it is
	// (InBox). When a sheet keeps its lettering somewhere else (another drafter's title block, a field moved a cell over), Search
	// looks outwards from the box for the nearest text that reads like the field and is not a caption, a date or a scale. Works in
	// the lettering's own reading frame, so level and upright title blocks are handled alike.
	internal static class TextFieldFinder
	{
		private const double PadAlong = 10.0;
		private const double PadAcross = 4.0;

		// How far beyond the box the outward search reaches, each way (points): twice the box's short side, but at least half an inch
		// and at most an inch and a half, so it takes in the neighbouring cells of a title block and not the drawing.
		internal static FieldRect SearchWindow(FieldRect box, double pageWidth, double pageHeight)
		{
			double reach = Math.Clamp(2.0 * Math.Min(box.X2 - box.X1, box.Y2 - box.Y1), 36.0, 108.0);
			return new FieldRect(Math.Max(0.0, box.X1 - reach), Math.Max(0.0, box.Y1 - reach), Math.Min(pageWidth, box.X2 + reach), Math.Min(pageHeight, box.Y2 + reach));
		}

		private static bool CenterIn(TextWord word, FieldRect r, double padX = 0.0, double padY = 0.0) =>
			word.CenterX >= r.X1 - padX && word.CenterX <= r.X2 + padX && word.CenterY >= r.Y1 - padY && word.CenterY <= r.Y2 + padY;

		private static bool HasLetterAndDigit(string text) => text.Any(char.IsLetter) && text.Any(char.IsDigit);

		private static bool Overlap(TextWord a, TextWord b) => a.Left < b.Right && a.Right > b.Left && a.Bottom < b.Top && a.Top > b.Bottom;

		private static bool IsSheetNumber(string text) =>
			OcrFieldRecognizer.IsPlausible(text, OcrFieldKind.SheetId) && !TitleBlockTerms.IsCaption(text) && !TitleBlockTerms.IsDateOrScale(text);

		// The text inside the template's box (with a little tolerance), exactly as the sheet has it.
		internal static TextFind InBox(IReadOnlyList<TextWord> words, FieldRect box, OcrFieldKind kind)
		{
			TextFind find = new TextFind();
			List<TextWord> near = words.Where(w => CenterIn(w, box, PadAlong, PadAlong)).ToList();
			if (near.Count == 0)
			{
				return find;
			}
			// The direction most of the lettering in the box reads in; a stray note crossing the box the other way is not part of the field.
			int quadrant = near.GroupBy(w => w.Quadrant).OrderByDescending(g => g.Sum(w => w.Text.Length)).First().Key;
			bool level = quadrant is 0 or 180;
			List<TextWord> hits = near.Where(w => w.Quadrant == quadrant && CenterIn(w, box, level ? PadAlong : PadAcross, level ? PadAcross : PadAlong)).ToList();
			List<TextRun> lines = TextLayer.Lines(hits).Where(line => !TitleBlockTerms.IsSheetCount(line.Text)).ToList();
			// A box drawn generously takes in the cell's printed label, or a neighbouring cell's date or scale; neither is the field.
			List<TextRun> values = lines.Where(line => !TitleBlockTerms.IsCaption(line.Text, kind == OcrFieldKind.Title) && !(kind != OcrFieldKind.Title && TitleBlockTerms.IsDateOrScale(line.Text))).ToList();
			if (values.Count > 0 || kind != OcrFieldKind.Title)
			{
				lines = values;
			}
			if (lines.Count == 0)
			{
				return find;
			}
			find.Quadrant = quadrant;
			find.Words = lines.SelectMany(line => line.Words).ToList();
			if (kind == OcrFieldKind.SheetId)
			{
				// A sheet number is one token: labels and dates that share its line or its box are not part of it.
				find.Words = find.Words.Where(w => !TitleBlockTerms.IsCaption(w.Text) && !TitleBlockTerms.IsDateOrScale(w.Text)).ToList();
				if (find.Words.Count == 0)
				{
					return new TextFind();
				}
				find.Text = find.Words.Count == 1 ? find.Words[0].Text : PickSheetNumber(TextLayer.Lines(find.Words), find.Words, box);
				return find;
			}
			find.Text = string.Join(" ", lines.Select(line => line.Text)).Trim();
			return find;
		}

		// A sheet number is one token. Of several words in the box, the one that reads like a sheet number wins (letters and digits
		// before digits alone, then the nearest to the middle of the box); a number written with spaces ("S - 201") is put together.
		// Words printed over each other cannot be told apart from the text layer, so the field is left for OCR.
		private static string PickSheetNumber(List<TextRun> lines, List<TextWord> words, FieldRect box)
		{
			double centerX = (box.X1 + box.X2) / 2.0, centerY = (box.Y1 + box.Y2) / 2.0;
			double Off(TextWord w) => Math.Abs(w.CenterX - centerX) + Math.Abs(w.CenterY - centerY);
			List<TextWord> plausible = words.Where(w => IsSheetNumber(w.Text)).ToList();
			if (plausible.Count == 0)
			{
				for (int i = 0; i < words.Count; i++)
				{
					for (int j = i + 1; j < words.Count; j++)
					{
						if (Overlap(words[i], words[j]))
						{
							return string.Empty;
						}
					}
				}
				return words.OrderBy(w => DistanceToBox(w.Left, w.Bottom, w.Right, w.Top, box)).First().Text;
			}
			TextWord best = plausible.OrderByDescending(w => HasLetterAndDigit(w.Text)).ThenBy(Off).First();
			if (plausible.Any(other => !ReferenceEquals(other, best) && Overlap(other, best)))
			{
				return string.Empty;
			}
			if (!HasLetterAndDigit(best.Text) && lines.Count == 1 && lines[0].Words.Count <= 4)
			{
				string joined = string.Concat(lines[0].Words.Select(w => w.Text));
				if (joined.Length <= 16 && HasLetterAndDigit(joined) && IsSheetNumber(joined))
				{
					return joined;
				}
			}
			return best.Text;
		}

		private static double DistanceToBox(double left, double bottom, double right, double top, FieldRect box)
		{
			double dx = Math.Max(0.0, Math.Max(box.X1 - right, left - box.X2));
			double dy = Math.Max(0.0, Math.Max(box.Y1 - top, bottom - box.Y2));
			return Math.Sqrt(dx * dx + dy * dy);
		}

		// Looks outwards from the box, within the window, for the nearest text that reads like the field. taken: words other fields
		// already use. others: the template's other boxes (text sitting in one of them more likely belongs to that field).
		internal static TextFind Search(IReadOnlyList<TextWord> words, FieldRect box, FieldRect window, OcrFieldKind kind, ICollection<TextWord> taken, IReadOnlyList<FieldRect> others)
		{
			TextFind find = new TextFind { Searched = true };
			List<TextWord> pool = words.Where(w => CenterIn(w, window) && !taken.Contains(w)).ToList();
			if (pool.Count == 0)
			{
				return find;
			}
			double unit = Math.Max(4.0, Math.Min(box.X2 - box.X1, box.Y2 - box.Y1));
			double tallest = pool.Max(w => w.Height);
			List<TextRun> runs = TextLayer.Lines(pool, 2.5);
			double Away(double left, double bottom, double right, double top) => DistanceToBox(left, bottom, right, top, box) / unit;
			bool InOther(double x, double y) => others.Any(o => x >= o.X1 && x <= o.X2 && y >= o.Y1 && y <= o.Y2);

			if (kind == OcrFieldKind.SheetId)
			{
				List<(string text, double score, double away, TextWord word)> tokens = new List<(string, double, double, TextWord)>();
				foreach (TextRun run in runs)
				{
					if (TitleBlockTerms.IsCaption(run.Text) || TitleBlockTerms.IsDateOrScale(run.Text))
					{
						continue;
					}
					List<(string text, TextWord word)> options = run.Words.Select(w => (w.Text, w)).ToList();
					if (run.Words.Count is >= 2 and <= 4)
					{
						string joined = string.Concat(run.Words.Select(w => w.Text));
						if (joined.Length <= 16 && HasLetterAndDigit(joined) && !run.Words.Any(w => HasLetterAndDigit(w.Text)))
						{
							options.Add((joined, run.Words[0]));
						}
					}
					foreach ((string text, TextWord word) in options)
					{
						if (!IsSheetNumber(text))
						{
							continue;
						}
						double away = Away(word.Left, word.Bottom, word.Right, word.Top);
						// Sheet numbers are lettered large and mix letters with digits; a bare number nearby is more often a count or a job number.
						double score = away + (HasLetterAndDigit(text) ? 0.0 : 0.75) + (InOther(word.CenterX, word.CenterY) ? 1.0 : 0.0) - 0.25 * Math.Min(1.0, word.Height / Math.Max(1e-6, tallest));
						tokens.Add((text, score, away, word));
					}
				}
				List<(string text, double score, double away, TextWord word)> ranked = tokens.OrderBy(t => t.score).Take(3).ToList();
				if (ranked.Count > 0)
				{
					find.Text = ranked[0].text;
					find.Words.Add(ranked[0].word);
					find.Distance = ranked[0].away;
					find.Quadrant = ranked[0].word.Quadrant;
					for (int i = 0; i < ranked.Count; i++)
					{
						find.Alternatives.Add(new ReadingCandidate(ranked[i].text, 80.0 - 10.0 * i));
					}
				}
				return find;
			}

			if (kind == OcrFieldKind.Discipline)
			{
				List<(string text, double score, double away, TextRun run)> lines = new List<(string, double, double, TextRun)>();
				foreach (TextRun run in runs.Where(r => r.Words.Count <= 5))
				{
					if (TitleBlockTerms.IsCaption(run.Text) || TitleBlockTerms.IsDateOrScale(run.Text))
					{
						continue;
					}
					string text = TitleBlockTerms.StripCaptions(run.Text).Trim(' ', '|', ':');
					if (!OcrFieldRecognizer.IsPlausible(text, OcrFieldKind.Discipline) || TitleBlockTerms.IsCaption(text))
					{
						continue;
					}
					double away = Away(run.Left, run.Bottom, run.Right, run.Top);
					lines.Add((text, away + (InOther((run.Left + run.Right) / 2.0, (run.Bottom + run.Top) / 2.0) ? 1.0 : 0.0), away, run));
				}
				List<(string text, double score, double away, TextRun run)> ranked = lines.OrderBy(l => l.score).Take(3).ToList();
				if (ranked.Count > 0)
				{
					find.Text = ranked[0].text;
					find.Words.AddRange(ranked[0].run.Words);
					find.Distance = ranked[0].away;
					find.Quadrant = ranked[0].run.Quadrant;
					for (int i = 0; i < ranked.Count; i++)
					{
						find.Alternatives.Add(new ReadingCandidate(ranked[i].text, 80.0 - 10.0 * i));
					}
				}
				return find;
			}

			// A title: the nearest line that reads like one, with the lines of the same lettering directly above and below it.
			bool TitleLine(TextRun run) =>
				OcrFieldRecognizer.IsPlausible(run.Text, OcrFieldKind.Title) && !TitleBlockTerms.IsCaption(run.Text) && !TitleBlockTerms.IsDateOrScale(run.Text)
				&& !InOther((run.Left + run.Right) / 2.0, (run.Bottom + run.Top) / 2.0);
			TextRun? seed = runs.Where(TitleLine).OrderBy(r => Away(r.Left, r.Bottom, r.Right, r.Top)).FirstOrDefault();
			if (seed == null)
			{
				return find;
			}
			List<TextRun> block = new List<TextRun> { seed };
			List<TextRun> sameWay = runs.Where(r => r.Quadrant == seed.Quadrant && !ReferenceEquals(r, seed) && TitleLine(r)).ToList();
			bool grew = true;
			while (grew)
			{
				grew = false;
				double up0 = block.Min(r => r.Up0), up1 = block.Max(r => r.Up1), along0 = block.Min(r => r.Along0), along1 = block.Max(r => r.Along1);
				foreach (TextRun run in sameWay)
				{
					double ratio = run.Height / Math.Max(1e-6, seed.Height);
					double gap = Math.Max(run.Up0 - up1, up0 - run.Up1);
					if (ratio >= 0.7 && ratio <= 1.4 && gap <= 1.2 * seed.Height && gap > -0.5 * seed.Height && run.Along0 < along1 && run.Along1 > along0)
					{
						block.Add(run);
						sameWay.Remove(run);
						grew = true;
						break;
					}
				}
			}
			block = block.OrderByDescending(r => r.Up1).ToList();
			find.Text = string.Join(" ", block.Select(r => r.Text)).Trim();
			find.Words.AddRange(block.SelectMany(r => r.Words));
			find.Distance = Away(block.Min(r => r.Left), block.Min(r => r.Bottom), block.Max(r => r.Right), block.Max(r => r.Top));
			find.Quadrant = seed.Quadrant;
			find.Alternatives.Add(new ReadingCandidate(find.Text, 80.0));
			return find;
		}

		// A title that begins with the text of another field whose words lie in the same place (overlapping boxes read the same
		// lettering twice) loses that beginning.
		internal static string StripLeadingDuplicate(string title, List<TextWord> titleWords, string other, List<TextWord> otherWords)
		{
			if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(other) || titleWords.Count == 0 || otherWords.Count == 0)
			{
				return title;
			}
			string lead = other.Trim();
			if (title.Length <= lead.Length || !title.StartsWith(lead, StringComparison.OrdinalIgnoreCase))
			{
				return title;
			}
			string rest = title.Substring(lead.Length);
			if (rest.Length == 0 || !char.IsWhiteSpace(rest[0]))
			{
				return title;
			}
			List<TextWord> first = titleWords.Take(Math.Min(otherWords.Count, titleWords.Count)).ToList();
			bool overlap = first.Min(w => w.Left) < otherWords.Max(w => w.Right) && first.Max(w => w.Right) > otherWords.Min(w => w.Left)
				&& first.Min(w => w.Bottom) < otherWords.Max(w => w.Top) && first.Max(w => w.Top) > otherWords.Min(w => w.Bottom);
			return overlap ? rest.TrimStart() : title;
		}
	}
}
