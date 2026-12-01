using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MbrohDrawingIndexCreator
{
	// A word of the page's text layer. Left/Bottom/Right/Top are points of the displayed page from its bottom-left corner. Quadrant is
	// the direction the word reads in: 0 left to right, 90 bottom to top (a title block along the sheet's right edge), 180, 270.
	internal sealed class TextWord
	{
		internal string Text = string.Empty;
		internal double Left;
		internal double Bottom;
		internal double Right;
		internal double Top;
		internal int Quadrant;

		internal double CenterX => (Left + Right) / 2.0;

		internal double CenterY => (Bottom + Top) / 2.0;

		// The word's extent in its own reading frame: Along runs in the reading direction, Up from the foot of the letters to their top.
		internal (double Along0, double Along1, double Up0, double Up1) Frame => TextFrame.Of(Quadrant, Left, Bottom, Right, Top);

		// Height of the lettering (across the reading direction).
		internal double Height
		{
			get
			{
				(_, _, double up0, double up1) = Frame;
				return up1 - up0;
			}
		}
	}

	// Lettering is handled in the frame it reads in, so one piece of logic serves level and upright title blocks alike.
	internal static class TextFrame
	{
		internal static int Quadrant(double degrees)
		{
			double turned = ((degrees % 360.0) + 360.0) % 360.0;
			return ((int)Math.Round(turned / 90.0) % 4) * 90;
		}

		internal static (double Along0, double Along1, double Up0, double Up1) Of(int quadrant, double left, double bottom, double right, double top) => quadrant switch
		{
			90 => (bottom, top, -right, -left),
			180 => (-right, -left, -top, -bottom),
			270 => (-top, -bottom, left, right),
			_ => (left, right, bottom, top)
		};

		internal static (double Along0, double Along1, double Up0, double Up1) Of(int quadrant, FieldRect box) => Of(quadrant, box.X1, box.Y1, box.X2, box.Y2);
	}

	// Words of one line, in reading order.
	internal sealed class TextRun
	{
		internal readonly List<TextWord> Words = new List<TextWord>();
		internal int Quadrant;
		internal double Along0, Along1, Up0, Up1;

		internal double Height => Up1 - Up0;

		internal string Text => string.Join(" ", Words.Select(w => w.Text));

		internal double Left => Words.Min(w => w.Left);

		internal double Right => Words.Max(w => w.Right);

		internal double Bottom => Words.Min(w => w.Bottom);

		internal double Top => Words.Max(w => w.Top);

		internal void Add(TextWord word)
		{
			(double a0, double a1, double u0, double u1) = word.Frame;
			if (Words.Count == 0)
			{
				(Along0, Along1, Up0, Up1) = (a0, a1, u0, u1);
				Quadrant = word.Quadrant;
			}
			else
			{
				Along0 = Math.Min(Along0, a0);
				Along1 = Math.Max(Along1, a1);
				Up0 = Math.Min(Up0, u0);
				Up1 = Math.Max(Up1, u1);
			}
			Words.Add(word);
		}
	}

	// Turns the characters of a text layer into words and lines. Pure geometry: no PDF library involved.
	internal static class TextLayer
	{
		private static readonly Regex DashOnly = new Regex("^[-\u2013\u2014_]{2,}$", RegexOptions.Compiled);

		// Words in the order of the text stream. A word ends at a space, at a change of direction, or where the next character does
		// not follow on the same line.
		internal static List<TextWord> Words(IReadOnlyList<TextGlyph> glyphs)
		{
			List<TextWord> words = new List<TextWord>();
			StringBuilder text = new StringBuilder();
			TextWord? current = null;
			int lastCode = 0;
			double lastAlong0 = 0.0, lastUp0 = 0.0, lastWidth = 0.0;
			void Flush()
			{
				if (current != null && text.Length > 0)
				{
					current.Text = text.ToString();
					if (!DashOnly.IsMatch(current.Text))
					{
						words.Add(current);
					}
				}
				current = null;
				text.Clear();
			}
			foreach (TextGlyph glyph in glyphs)
			{
				int quadrant = TextFrame.Quadrant(glyph.Angle);
				(double a0, double a1, double u0, double u1) = TextFrame.Of(quadrant, glyph.Left, glyph.Bottom, glyph.Right, glyph.Top);
				bool joins = false;
				if (current != null && !glyph.Break && quadrant == current.Quadrant)
				{
					(_, double wordAlong1, double wordUp0, double wordUp1) = current.Frame;
					double height = Math.Max(wordUp1 - wordUp0, u1 - u0);
					double gap = a0 - wordAlong1;
					joins = gap < 1.0 * height && gap > -1.5 * height && u0 < wordUp1 + 0.5 * height && u1 > wordUp0 - 0.5 * height;
				}
				if (!joins)
				{
					Flush();
					current = new TextWord { Left = glyph.Left, Bottom = glyph.Bottom, Right = glyph.Right, Top = glyph.Top, Quadrant = quadrant };
				}
				else
				{
					// Bold drawn by striking a letter twice a hair apart is one letter.
					double tolerance = Math.Max(0.75, 0.3 * lastWidth);
					if (glyph.Code == lastCode && Math.Abs(a0 - lastAlong0) < tolerance && Math.Abs(u0 - lastUp0) < tolerance)
					{
						continue;
					}
					current!.Left = Math.Min(current.Left, glyph.Left);
					current.Bottom = Math.Min(current.Bottom, glyph.Bottom);
					current.Right = Math.Max(current.Right, glyph.Right);
					current.Top = Math.Max(current.Top, glyph.Top);
				}
				text.Append(char.ConvertFromUtf32(glyph.Code is > 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? glyph.Code : 0xFFFD));
				lastCode = glyph.Code;
				lastAlong0 = a0;
				lastUp0 = u0;
				lastWidth = a1 - a0;
			}
			Flush();
			return words;
		}

		// Groups words into lines, top line first, each line in reading order. Words that read in different directions never share a
		// line. splitGap: a gap of more than this many letter heights starts a new run on the same line (another cell of a table);
		// 0 keeps the whole line together.
		internal static List<TextRun> Lines(IEnumerable<TextWord> words, double splitGap = 0.0)
		{
			List<TextRun> runs = new List<TextRun>();
			foreach (IGrouping<int, TextWord> direction in words.GroupBy(w => w.Quadrant).OrderBy(g => g.Key))
			{
				List<TextWord> ordered = direction.OrderByDescending(w => { (_, _, double u0, double u1) = w.Frame; return (u0 + u1) / 2.0; }).ToList();
				if (ordered.Count == 0)
				{
					continue;
				}
				double tolerance = Math.Max(2.0, ordered.Average(w => w.Height) * 0.6);
				List<List<TextWord>> lines = new List<List<TextWord>>();
				double lineCenter = 0.0;
				foreach (TextWord word in ordered)
				{
					(_, _, double u0, double u1) = word.Frame;
					double center = (u0 + u1) / 2.0;
					if (lines.Count > 0 && Math.Abs(lineCenter - center) <= tolerance)
					{
						lines[^1].Add(word);
						continue;
					}
					lines.Add(new List<TextWord> { word });
					lineCenter = center;
				}
				foreach (List<TextWord> line in lines)
				{
					TextRun run = new TextRun();
					foreach (TextWord word in line.OrderBy(w => w.Frame.Along0))
					{
						if (splitGap > 0.0 && run.Words.Count > 0 && word.Frame.Along0 - run.Along1 > splitGap * Math.Max(run.Height, word.Height))
						{
							runs.Add(run);
							run = new TextRun();
						}
						run.Add(word);
					}
					runs.Add(run);
				}
			}
			return runs;
		}
	}
}
