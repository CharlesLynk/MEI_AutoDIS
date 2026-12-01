using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace MbrohDrawingIndexCreator
{
	// How an entry the program is unsure about is marked on the index sheet.
	internal enum IndexHighlight
	{
		// A highlight markup of its own on top of the text: select it and press Delete, and the text box underneath is untouched.
		Markup,
		// The fill colour of the text box itself: cleared in the properties of the text box.
		Fill,
		None
	}

	// What the user can change about the index sheets. Widths, gaps and margins are in inches, type sizes in points; a width or gap of 0
	// and a margin of null mean "work it out from the sheet and the entries".
	internal sealed class IndexLayoutSettings
	{
		// Type sizes are given for a sheet this wide (34 in) and shrink in proportion on smaller sheets when ScaleToSheet is on.
		internal const double ReferenceSheetWidth = 2448.0;
		internal const int MaximumColumns = 8;

		// 0: as many as the sheet holds.
		public int Columns { get; set; }
		public double SequenceWidth { get; set; }
		public double NumberWidth { get; set; }
		public double DescriptionWidth { get; set; }
		public double ColumnGap { get; set; }
		public double TitleSize { get; set; } = 20.0;
		public double HeadingSize { get; set; } = 12.0;
		public double TextSize { get; set; } = 12.0;
		// Height of one row as a multiple of the text size.
		public double LineSpacing { get; set; } = 1.5;
		public bool ScaleToSheet { get; set; } = true;
		public bool ShowSequence { get; set; } = true;
		public bool WrapDescriptions { get; set; } = true;
		public string Font { get; set; } = "Arial";
		public string Title { get; set; } = "DRAWING INDEX";
		public string SequenceHeading { get; set; } = "SEQ. NO.";
		public string NumberHeading { get; set; } = "DWG. NO.";
		public string DescriptionHeading { get; set; } = "DESCRIPTION";
		public double? LeftMargin { get; set; }
		public double? TopMargin { get; set; }
		public double? RightMargin { get; set; }
		public double? BottomMargin { get; set; }
		public IndexHighlight Highlight { get; set; } = IndexHighlight.Markup;
		// Show the layout window, with the entries just read, before each index is written.
		public bool AskBeforeSaving { get; set; }
		// Rectangles the user added to, or took from, the area the table may use, in the order made. They belong to one template, so
		// they are kept with the layout remembered for that template and not with the general settings.
		public IReadOnlyList<IndexAreaEdit> Area { get; set; } = Array.Empty<IndexAreaEdit>();

		internal IndexLayoutSettings Clone() => (IndexLayoutSettings)MemberwiseClone();

		// The same settings with every value brought into its sensible range.
		internal IndexLayoutSettings Clamped()
		{
			IndexLayoutSettings s = Clone();
			s.Columns = Math.Clamp(s.Columns, 0, MaximumColumns);
			s.SequenceWidth = Width(s.SequenceWidth);
			s.NumberWidth = Width(s.NumberWidth);
			s.DescriptionWidth = Width(s.DescriptionWidth);
			s.ColumnGap = Width(s.ColumnGap);
			s.TitleSize = Size(s.TitleSize, 20.0);
			s.HeadingSize = Size(s.HeadingSize, 12.0);
			s.TextSize = Size(s.TextSize, 12.0);
			s.LineSpacing = double.IsFinite(s.LineSpacing) ? Math.Clamp(s.LineSpacing, 1.1, 4.0) : 1.5;
			s.Font = string.IsNullOrWhiteSpace(s.Font) ? "Arial" : s.Font.Trim();
			s.Title = (s.Title ?? string.Empty).Trim();
			s.SequenceHeading = (s.SequenceHeading ?? string.Empty).Trim();
			s.NumberHeading = (s.NumberHeading ?? string.Empty).Trim();
			s.DescriptionHeading = (s.DescriptionHeading ?? string.Empty).Trim();
			s.LeftMargin = Margin(s.LeftMargin);
			s.TopMargin = Margin(s.TopMargin);
			s.RightMargin = Margin(s.RightMargin);
			s.BottomMargin = Margin(s.BottomMargin);
			s.Area ??= Array.Empty<IndexAreaEdit>();
			return s;

			static double Width(double value) => double.IsFinite(value) && value > 0.0 ? Math.Min(value, 60.0) : 0.0;
			static double Size(double value, double fallback) => double.IsFinite(value) && value > 0.0 ? Math.Clamp(value, 4.0, 96.0) : fallback;
			static double? Margin(double? value) => value.HasValue && double.IsFinite(value.Value) && value.Value >= 0.0 ? Math.Min(value.Value, 60.0) : null;
		}

		private const string Prefix = "Index.";
		private const string AreaKey = "Area";
		internal const string AreaSetting = Prefix + AreaKey;

		internal void WriteTo(IDictionary<string, string> store)
		{
			store[Prefix + "Columns"] = Columns.ToString(CultureInfo.InvariantCulture);
			store[Prefix + "SequenceWidth"] = Number(SequenceWidth);
			store[Prefix + "NumberWidth"] = Number(NumberWidth);
			store[Prefix + "DescriptionWidth"] = Number(DescriptionWidth);
			store[Prefix + "ColumnGap"] = Number(ColumnGap);
			store[Prefix + "TitleSize"] = Number(TitleSize);
			store[Prefix + "HeadingSize"] = Number(HeadingSize);
			store[Prefix + "TextSize"] = Number(TextSize);
			store[Prefix + "LineSpacing"] = Number(LineSpacing);
			store[Prefix + "ScaleToSheet"] = ScaleToSheet.ToString();
			store[Prefix + "ShowSequence"] = ShowSequence.ToString();
			store[Prefix + "WrapDescriptions"] = WrapDescriptions.ToString();
			store[Prefix + "Font"] = Font;
			store[Prefix + "Title"] = Title;
			store[Prefix + "SequenceHeading"] = SequenceHeading;
			store[Prefix + "NumberHeading"] = NumberHeading;
			store[Prefix + "DescriptionHeading"] = DescriptionHeading;
			store[Prefix + "LeftMargin"] = Optional(LeftMargin);
			store[Prefix + "TopMargin"] = Optional(TopMargin);
			store[Prefix + "RightMargin"] = Optional(RightMargin);
			store[Prefix + "BottomMargin"] = Optional(BottomMargin);
			store[Prefix + "Highlight"] = Highlight.ToString();
			store[Prefix + "AskBeforeSaving"] = AskBeforeSaving.ToString();
			store[Prefix + AreaKey] = IndexAreaEdit.Join(Area ?? Array.Empty<IndexAreaEdit>());

			static string Number(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);
			static string Optional(double? value) => value.HasValue ? Number(value.Value) : string.Empty;
		}

		// Anything missing or unreadable keeps its default.
		internal static IndexLayoutSettings ReadFrom(IReadOnlyDictionary<string, string> store)
		{
			IndexLayoutSettings s = new IndexLayoutSettings();
			if (Text("Columns") is string columns && int.TryParse(columns, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count))
			{
				s.Columns = count;
			}
			s.SequenceWidth = Number("SequenceWidth") ?? s.SequenceWidth;
			s.NumberWidth = Number("NumberWidth") ?? s.NumberWidth;
			s.DescriptionWidth = Number("DescriptionWidth") ?? s.DescriptionWidth;
			s.ColumnGap = Number("ColumnGap") ?? s.ColumnGap;
			s.TitleSize = Number("TitleSize") ?? s.TitleSize;
			s.HeadingSize = Number("HeadingSize") ?? s.HeadingSize;
			s.TextSize = Number("TextSize") ?? s.TextSize;
			s.LineSpacing = Number("LineSpacing") ?? s.LineSpacing;
			s.ScaleToSheet = Flag("ScaleToSheet") ?? s.ScaleToSheet;
			s.ShowSequence = Flag("ShowSequence") ?? s.ShowSequence;
			s.WrapDescriptions = Flag("WrapDescriptions") ?? s.WrapDescriptions;
			s.Font = Text("Font") ?? s.Font;
			s.Title = Text("Title") ?? s.Title;
			s.SequenceHeading = Text("SequenceHeading") ?? s.SequenceHeading;
			s.NumberHeading = Text("NumberHeading") ?? s.NumberHeading;
			s.DescriptionHeading = Text("DescriptionHeading") ?? s.DescriptionHeading;
			s.LeftMargin = Number("LeftMargin");
			s.TopMargin = Number("TopMargin");
			s.RightMargin = Number("RightMargin");
			s.BottomMargin = Number("BottomMargin");
			if (Text("Highlight") is string highlight && Enum.TryParse(highlight, true, out IndexHighlight parsed) && Enum.IsDefined(parsed))
			{
				s.Highlight = parsed;
			}
			s.AskBeforeSaving = Flag("AskBeforeSaving") ?? s.AskBeforeSaving;
			s.Area = IndexAreaEdit.Parse(Text(AreaKey));
			return s.Clamped();

			string? Text(string key) => store.TryGetValue(Prefix + key, out string? value) ? value : null;
			double? Number(string key) => Text(key) is string value && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) ? number : null;
			bool? Flag(string key) => Text(key) is string value && bool.TryParse(value, out bool flag) ? flag : null;
		}
	}

	// Where on the index sheet the table may go, in points. Left, Right, Top and Bottom are distances from the edges of the sheet.
	// ObstacleLeft is the left edge of a title block that stands in the lower right corner: columns that reach past it end at RaisedBottom.
	// FullWidth says the title block runs along the bottom, so the table may use the whole width above it.
	// OpenAbove says the sheet is empty above that corner title block, so columns may run across the top of it (down to RaisedBottom).
	internal sealed record IndexFrame(double PageWidth, double PageHeight, double Left, double Top, double Right, double Bottom, double RaisedBottom, double? ObstacleLeft, bool FullWidth, bool OpenAbove = false)
	{
		internal double TableRight => (FullWidth || (OpenAbove && ObstacleLeft.HasValue) ? PageWidth : ObstacleLeft.HasValue ? Math.Max(PageWidth * 0.5, ObstacleLeft.Value - 15.0) : PageWidth * 0.8) - Right;

		internal static IndexFrame Plain(double pageWidth, double pageHeight)
		{
			double margin = Math.Min(pageWidth, pageHeight) * 0.04;
			return new IndexFrame(pageWidth, pageHeight, margin, margin, margin, margin, margin, null, true);
		}
	}

	// The sides of a drawn rectangle that lie on a margin: they move with it when the margin changes.
	[Flags]
	internal enum IndexAreaSides { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8 }

	// A rectangle added to (Add) or taken from the area the table may use, in points from the top-left of the sheet.
	internal readonly record struct IndexAreaEdit(bool Add, double X1, double Y1, double X2, double Y2, IndexAreaSides OnMargin = IndexAreaSides.None)
	{
		private const string SideLetters = "LTRB";

		internal static IndexAreaEdit Of(bool add, double xa, double ya, double xb, double yb, IndexAreaSides onMargin = IndexAreaSides.None) => new IndexAreaEdit(add, Math.Min(xa, xb), Math.Min(ya, yb), Math.Max(xa, xb), Math.Max(ya, yb), onMargin);

		// A rectangle as the user drew it: cut off at the margins, and a side that reaches a margin is noted as lying on it.
		// Nothing when too little is left inside the margins.
		internal static IndexAreaEdit? Drawn(bool add, double xa, double ya, double xb, double yb, (double Left, double Top, double Right, double Bottom) margins)
		{
			IndexAreaEdit e = Of(add, xa, ya, xb, yb).Within(margins);
			if (e.X2 - e.X1 < 6.0 || e.Y2 - e.Y1 < 6.0)
			{
				return null;
			}
			const double Near = 0.5;
			IndexAreaSides sides = (e.X1 <= margins.Left + Near ? IndexAreaSides.Left : 0) | (e.Y1 <= margins.Top + Near ? IndexAreaSides.Top : 0)
				| (e.X2 >= margins.Right - Near ? IndexAreaSides.Right : 0) | (e.Y2 >= margins.Bottom - Near ? IndexAreaSides.Bottom : 0);
			return e with { OnMargin = sides };
		}

		// The rectangle between these margins: sides that lie on a margin go where it is now, the others are cut off at it.
		internal IndexAreaEdit Within((double Left, double Top, double Right, double Bottom) m)
		{
			if (m.Right <= m.Left || m.Bottom <= m.Top)
			{
				return this with { X1 = 0.0, Y1 = 0.0, X2 = 0.0, Y2 = 0.0 };
			}
			double x1 = OnMargin.HasFlag(IndexAreaSides.Left) ? m.Left : Math.Clamp(X1, m.Left, m.Right);
			double y1 = OnMargin.HasFlag(IndexAreaSides.Top) ? m.Top : Math.Clamp(Y1, m.Top, m.Bottom);
			double x2 = OnMargin.HasFlag(IndexAreaSides.Right) ? m.Right : Math.Clamp(X2, m.Left, m.Right);
			double y2 = OnMargin.HasFlag(IndexAreaSides.Bottom) ? m.Bottom : Math.Clamp(Y2, m.Top, m.Bottom);
			// A side pushed past its opposite by a margin leaves nothing.
			return this with { X1 = x1, Y1 = y1, X2 = Math.Max(x1, x2), Y2 = Math.Max(y1, y2) };
		}

		// "+x1,y1,x2,y2;-x1,y1,x2,y2,TR": + adds, - takes away; the letters name the sides that lie on a margin (Left, Top, Right, Bottom).
		internal static string Join(IEnumerable<IndexAreaEdit> edits) => string.Join(";", edits.Select(e => FormattableString.Invariant($"{(e.Add ? "+" : "-")}{e.X1:0.#},{e.Y1:0.#},{e.X2:0.#},{e.Y2:0.#}")
			+ (e.OnMargin == IndexAreaSides.None ? "" : "," + string.Concat(SideLetters.Where((letter, i) => e.OnMargin.HasFlag((IndexAreaSides)(1 << i)))))));

		internal static IReadOnlyList<IndexAreaEdit> Parse(string? text)
		{
			List<IndexAreaEdit> edits = new List<IndexAreaEdit>();
			foreach (string part in (text ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				if (part.Length < 2 || (part[0] != '+' && part[0] != '-'))
				{
					continue;
				}
				string[] fields = part.Substring(1).Split(',');
				double[] v = fields.Take(4).Select(n => double.TryParse(n, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) ? value : double.NaN).ToArray();
				if ((fields.Length == 4 || fields.Length == 5) && !v.Any(double.IsNaN) && edits.Count < 200)
				{
					IndexAreaSides sides = IndexAreaSides.None;
					foreach (char letter in fields.Length == 5 ? fields[4].Trim().ToUpperInvariant() : string.Empty)
					{
						sides |= SideLetters.IndexOf(letter) is int i and >= 0 ? (IndexAreaSides)(1 << i) : IndexAreaSides.None;
					}
					edits.Add(Of(part[0] == '+', v[0], v[1], v[2], v[3], sides));
				}
			}
			return edits;
		}
	}

	// The part of the sheet the table may use: rectangles added and taken away in order, the later one deciding where they overlap.
	internal sealed class IndexArea
	{
		private readonly bool[,] _covered;

		// The upright and level lines on which the rectangles' edges lie (what a new rectangle snaps to).
		internal IReadOnlyList<double> Xs { get; }
		internal IReadOnlyList<double> Ys { get; }
		internal bool Empty { get; } = true;
		internal double Left { get; }
		internal double Top { get; }
		internal double Right { get; }
		internal double Bottom { get; }

		internal IndexArea(IEnumerable<IndexAreaEdit> parts)
		{
			List<IndexAreaEdit> list = parts.Where(p => p.X2 - p.X1 > 0.01 && p.Y2 - p.Y1 > 0.01).ToList();
			double[] xs = list.SelectMany(p => new[] { p.X1, p.X2 }).Distinct().OrderBy(v => v).ToArray();
			double[] ys = list.SelectMany(p => new[] { p.Y1, p.Y2 }).Distinct().OrderBy(v => v).ToArray();
			Xs = xs;
			Ys = ys;
			_covered = new bool[Math.Max(0, xs.Length - 1), Math.Max(0, ys.Length - 1)];
			double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
			for (int i = 0; i < xs.Length - 1; i++)
			{
				for (int j = 0; j < ys.Length - 1; j++)
				{
					double x = (xs[i] + xs[i + 1]) / 2.0, y = (ys[j] + ys[j + 1]) / 2.0;
					bool inside = false;
					foreach (IndexAreaEdit part in list)
					{
						if (x > part.X1 && x < part.X2 && y > part.Y1 && y < part.Y2)
						{
							inside = part.Add;
						}
					}
					_covered[i, j] = inside;
					if (inside)
					{
						Empty = false;
						left = Math.Min(left, xs[i]);
						right = Math.Max(right, xs[i + 1]);
						top = Math.Min(top, ys[j]);
						bottom = Math.Max(bottom, ys[j + 1]);
					}
				}
			}
			(Left, Top, Right, Bottom) = Empty ? (0.0, 0.0, 0.0, 0.0) : (left, top, right, bottom);
		}

		// The tallest stretch, from top to bottom, that is inside the area all the way across from x1 to x2.
		internal (double Top, double Bottom)? TallestSpan(double x1, double x2)
		{
			const double Slack = 0.5;
			if (Empty || x2 - x1 <= 2.0 * Slack || x1 < Xs[0] - Slack || x2 > Xs[Xs.Count - 1] + Slack)
			{
				return null;
			}
			(double Top, double Bottom)? best = null;
			double start = double.NaN;
			for (int j = 0; j <= Ys.Count - 1; j++)
			{
				bool free = j < Ys.Count - 1;
				for (int i = 0; free && i < Xs.Count - 1; i++)
				{
					if (Xs[i + 1] > x1 + Slack && Xs[i] < x2 - Slack && !_covered[i, j])
					{
						free = false;
					}
				}
				if (free && double.IsNaN(start))
				{
					start = Ys[j];
				}
				else if (!free && !double.IsNaN(start))
				{
					if (best == null || Ys[j] - start > best.Value.Bottom - best.Value.Top + 0.01)
					{
						best = (start, Ys[j]);
					}
					start = double.NaN;
				}
			}
			return best;
		}

		// The area as rectangles that do not overlap.
		internal List<(double X1, double Y1, double X2, double Y2)> Pieces()
		{
			List<(double, double, double, double)> pieces = new List<(double, double, double, double)>();
			for (int i = 0; i < Xs.Count - 1; i++)
			{
				for (int j = 0; j < Ys.Count - 1; j++)
				{
					if (_covered[i, j])
					{
						pieces.Add((Xs[i], Ys[j], Xs[i + 1], Ys[j + 1]));
					}
				}
			}
			return pieces;
		}

		// The edge of the area as straight pieces.
		internal List<(double X1, double Y1, double X2, double Y2)> Outline()
		{
			List<(double, double, double, double)> lines = new List<(double, double, double, double)>();
			int columns = Xs.Count - 1, rows = Ys.Count - 1;
			bool In(int i, int j) => i >= 0 && j >= 0 && i < columns && j < rows && _covered[i, j];
			for (int i = 0; i <= columns; i++)
			{
				for (int j = 0; j <= rows; j++)
				{
					if (j < rows && In(i - 1, j) != In(i, j))
					{
						lines.Add((Xs[i], Ys[j], Xs[i], Ys[j + 1]));
					}
					if (i < columns && In(i, j - 1) != In(i, j))
					{
						lines.Add((Xs[i], Ys[j], Xs[i + 1], Ys[j]));
					}
				}
			}
			return lines;
		}
	}

	internal interface ITextMeasurer
	{
		double Width(string text, double size, bool bold);
		double LineHeight(double size);
	}

	internal enum IndexCellKind { Title, ColumnHeading, Discipline, Sequence, Number, Description }

	internal enum IndexFlag { None, Uncertain, NotFound }

	// One text box of the index sheet. X and Y are the top-left corner in points measured from the top-left of the sheet. Lines is the
	// text as it is set (more than one line when a description is wrapped); InkWidth is the width of its longest line.
	internal sealed record IndexCell(IndexCellKind Kind, string Text, double X, double Y, double Width, double Height, double FontSize, bool Bold, int Align, IndexFlag Flag, double InkWidth, IReadOnlyList<string> Lines, DrawingIndexItem? Row);

	internal sealed class IndexLayoutResult
	{
		internal List<List<IndexCell>> Pages { get; } = new List<List<IndexCell>>();
		internal double Scale { get; init; }
		internal double SequenceWidth { get; init; }
		internal double NumberWidth { get; init; }
		internal double DescriptionWidth { get; init; }
		internal double Gap { get; init; }
		internal double RowHeight { get; init; }
		internal int Columns { get; init; }
		// True when the columns do not fit between the margins.
		internal bool TooWide { get; init; }
		internal double BlockWidth => SequenceWidth + NumberWidth + DescriptionWidth;
		internal double PageWidth { get; init; }
		internal double PageHeight { get; init; }
		// Where the table may go on this sheet: what the template leaves free, with the user's changes.
		internal IndexArea Area { get; init; } = new IndexArea(Array.Empty<IndexAreaEdit>());
		// The margins as lines on the sheet (points from its top-left corner): nothing the user draws reaches past them.
		internal (double Left, double Top, double Right, double Bottom) Margins { get; init; }
		// With automatic columns and wrapping: the narrowest description column that still keeps most descriptions on one line.
		internal double NarrowestDescription { get; init; }
	}

	// Sets out the index: a title, then columns of "sequence, drawing number, description" rows grouped under discipline headings, flowing
	// down each column, across the sheet and on to further sheets.
	internal static class IndexLayout
	{
		internal const string DisciplineNotFound = "[DISCIPLINE NOT FOUND]";
		internal const string NumberNotFound = "[NOT FOUND]";
		internal const string TitleNotFound = "[DESCRIPTION NOT FOUND]";
		internal const string Continued = " (CONTINUED)";
		// Space between the edge of a text box and its text.
		internal const double Inset = 2.0;
		internal const double WrappedLineFactor = 1.15;

		// Numbers the rows 1, 2, 3... in the order given (SeqNo) and returns where everything goes.
		internal static IndexLayoutResult Build(IReadOnlyList<DrawingIndexItem> rows, IndexFrame frame, IndexLayoutSettings settings, ITextMeasurer measure)
		{
			IndexLayoutSettings s = settings.Clamped();
			for (int i = 0; i < rows.Count; i++)
			{
				rows[i].SeqNo = i + 1;
			}
			// The number of columns is found first with every description at its full length on one line.
			IndexLayoutResult first = Lay(rows, frame, s, measure);
			IndexLayoutResult best = first;
			if (s.Columns != 0 || !s.WrapDescriptions || s.DescriptionWidth > 0.0 || best.Pages.Count < 2)
			{
				return best;
			}
			// Then, where descriptions may wrap, they give up width for more columns while most of them still stay on one line: a little
			// width (the longest ones wrap) whenever a column is gained, more of it only when that saves an index sheet.
			for (int columns = first.Columns + 1; columns <= IndexLayoutSettings.MaximumColumns; columns++)
			{
				IndexLayoutSettings narrower = s.Clone();
				narrower.Columns = columns;
				IndexLayoutResult candidate = Lay(rows, frame, narrower, measure);
				if (candidate.TooWide || candidate.DescriptionWidth < first.NarrowestDescription)
				{
					break;
				}
				bool slight = candidate.DescriptionWidth >= 0.8 * first.DescriptionWidth;
				if (candidate.Pages.Count < best.Pages.Count || (slight && candidate.Pages.Count == best.Pages.Count))
				{
					best = candidate;
				}
			}
			return best;
		}

		private static IndexLayoutResult Lay(IReadOnlyList<DrawingIndexItem> rows, IndexFrame frame, IndexLayoutSettings s, ITextMeasurer measure)
		{
			double scale = s.ScaleToSheet ? Math.Min(1.0, frame.PageWidth / IndexLayoutSettings.ReferenceSheetWidth) : 1.0;
			double titleSize = Scaled(s.TitleSize), headingSize = Scaled(s.HeadingSize), textSize = Scaled(s.TextSize);

			// The area: what the margins and the title block leave, then the user's own rectangles, which stay inside the margins.
			double foot = s.BottomMargin.HasValue ? s.BottomMargin.Value * 72.0 : frame.Bottom;
			(double Left, double Top, double Right, double Bottom) margins = (s.LeftMargin.HasValue ? s.LeftMargin.Value * 72.0 : frame.Left, s.TopMargin.HasValue ? s.TopMargin.Value * 72.0 : frame.Top,
				frame.PageWidth - (s.RightMargin.HasValue ? s.RightMargin.Value * 72.0 : frame.Right), frame.PageHeight - foot);
			List<IndexAreaEdit> parts = new List<IndexAreaEdit>
			{
				new IndexAreaEdit(true, margins.Left, margins.Top, s.RightMargin.HasValue ? margins.Right : frame.TableRight, margins.Bottom)
			};
			if (!s.BottomMargin.HasValue && !s.RightMargin.HasValue && frame.ObstacleLeft.HasValue && frame.RaisedBottom > foot)
			{
				parts.Add(IndexAreaEdit.Of(false, frame.ObstacleLeft.Value, frame.PageHeight - frame.RaisedBottom, frame.PageWidth, frame.PageHeight));
			}
			List<IndexAreaEdit> edits = s.Area.Select(e => e.Within(margins)).ToList();
			IndexArea area = new IndexArea(parts.Concat(edits));
			if (area.Empty)
			{
				edits.Clear();
				area = new IndexArea(parts);
			}
			double left = area.Left;
			double available = Math.Max(0.0, area.Right - left);
			int columns = s.Columns;

			double sequenceWidth = !s.ShowSequence ? 0.0
				: s.SequenceWidth > 0.0 ? s.SequenceWidth * 72.0
				: Math.Max(measure.Width(s.SequenceHeading, headingSize, true), measure.Width(rows.Count.ToString(CultureInfo.InvariantCulture), textSize, false)) + 12.0 * scale;
			double numberWidth = s.NumberWidth > 0.0 ? s.NumberWidth * 72.0
				: Math.Max(measure.Width(s.NumberHeading, headingSize, true), Widest(rows.Select(row => row.DrawingNumber))) + 18.0 * scale;
			double smallestGap = s.ColumnGap > 0.0 ? s.ColumnGap * 72.0 : (frame.FullWidth ? 40.0 : 12.0) * scale;
			double fits = Math.Max(measure.Width(s.DescriptionHeading, headingSize, true), Widest(rows.Select(row => row.Title))) + 16.0 * scale;
			bool automatic = columns == 0;
			double descriptionWidth;
			double narrowest = 0.0;
			if (automatic)
			{
				// As many columns as the sheet holds with every description at its full length on one line.
				double fixedWidth = sequenceWidth + numberWidth;
				descriptionWidth = s.DescriptionWidth > 0.0 ? s.DescriptionWidth * 72.0 : Math.Max(60.0 * scale, Math.Min(fits, available - fixedWidth));
				columns = Math.Clamp((int)Math.Floor((available + smallestGap) / (fixedWidth + descriptionWidth + smallestGap) + 0.001), 1, IndexLayoutSettings.MaximumColumns);
				if (s.WrapDescriptions && s.DescriptionWidth <= 0.0 && rows.Count > 0)
				{
					// Three descriptions in four stay on one line, and no word is wider than the column.
					List<double> lengths = rows.Select(row => measure.Width(row.Title ?? string.Empty, textSize, false)).OrderBy(width => width).ToList();
					double word = Widest(rows.SelectMany(row => (row.Title ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Distinct());
					narrowest = Math.Max(lengths[(lengths.Count - 1) * 3 / 4] + 16.0 * scale, word + 2.0 * Inset + 1.0);
				}
			}
			else if (s.DescriptionWidth > 0.0)
			{
				descriptionWidth = s.DescriptionWidth * 72.0;
			}
			else
			{
				double room = (available - (columns - 1) * smallestGap) / columns - sequenceWidth - numberWidth;
				descriptionWidth = Math.Max(60.0 * scale, Math.Min(room, fits));
			}
			double block = sequenceWidth + numberWidth + descriptionWidth;
			double spread = columns == 1 ? 0.0 : Math.Max(smallestGap, (available - columns * block) / (columns - 1));
			double gap = columns == 1 ? 0.0 : s.ColumnGap > 0.0 ? smallestGap : automatic ? Math.Min(spread, Math.Max(smallestGap, 72.0 * scale)) : spread;

			double headingLine = measure.LineHeight(headingSize);
			double headingGap = headingSize * 0.5;
			// A heading wider than its column goes onto more lines ("SEQ." over "NO."), and everything under the headings moves down.
			IReadOnlyList<string> HeadingLines(string text, double width)
			{
				double room = Math.Max(1.0, width - 2.0 * Inset);
				return text.Length == 0 || measure.Width(text, headingSize, true) <= room ? new[] { text } : Wrap(text, room, part => measure.Width(part, headingSize, true));
			}
			IReadOnlyList<string> sequenceHeading = HeadingLines(s.ShowSequence ? s.SequenceHeading : string.Empty, sequenceWidth);
			IReadOnlyList<string> numberHeading = HeadingLines(s.NumberHeading, numberWidth);
			IReadOnlyList<string> descriptionHeading = HeadingLines(s.DescriptionHeading, descriptionWidth);
			double columnHeading = headingLine + (Math.Max(sequenceHeading.Count, Math.Max(numberHeading.Count, descriptionHeading.Count)) - 1) * headingSize * WrappedLineFactor;
			double rowHeight = textSize * s.LineSpacing;
			double wrappedLine = textSize * WrappedLineFactor;
			bool titled = s.Title.Length > 0;
			double titleBand = titled ? titleSize * 1.8 : 0.0;

			// Each column runs down the tallest stretch the area leaves free across its width. Columns with no room for a heading and a
			// row are left out; the title goes over the columns that start highest.
			double needed = columnHeading + headingGap + headingLine + 2.0 * headingGap + rowHeight;
			bool tooWide = columns * block + (columns - 1) * gap > available + 0.5;
			(double Top, double Bottom)?[] spans = new (double Top, double Bottom)?[columns];
			double titleTop = double.MaxValue;
			IndexArea? beyond = null;
			for (int i = 0; i < columns; i++)
			{
				spans[i] = area.TallestSpan(ColumnX(i), ColumnX(i) + block);
				if (!spans[i].HasValue && tooWide)
				{
					// Columns wider than the area run past its sides (the user is told), still clear of the title block and of what was taken away.
					beyond ??= new IndexArea(parts.Take(1).Select(p => p with { X1 = 0.0, X2 = frame.PageWidth }).Concat(parts.Skip(1)).Concat(edits));
					spans[i] = beyond.TallestSpan(Math.Max(0.0, ColumnX(i)), Math.Min(frame.PageWidth, ColumnX(i) + block));
				}
				if (spans[i].HasValue && spans[i]!.Value.Bottom - spans[i]!.Value.Top >= needed)
				{
					titleTop = Math.Min(titleTop, spans[i]!.Value.Top);
				}
			}
			double[] columnTop = new double[columns], columnBottom = new double[columns];
			List<int> usable = new List<int>();
			int titleFirst = -1, titleLast = -1;
			for (int i = 0; i < columns; i++)
			{
				if (!spans[i].HasValue)
				{
					continue;
				}
				columnTop[i] = Math.Max(spans[i]!.Value.Top, titleTop + titleBand);
				columnBottom[i] = spans[i]!.Value.Bottom;
				if (columnBottom[i] - columnTop[i] < needed)
				{
					continue;
				}
				usable.Add(i);
				if (spans[i]!.Value.Top <= titleTop + 1.0)
				{
					titleFirst = titleFirst < 0 ? i : titleFirst;
					titleLast = i;
				}
			}
			if (usable.Count == 0)
			{
				// Nowhere is there room: the first column is used all the same, so the layout ends.
				usable.Add(0);
				titleTop = area.Top;
				columnTop[0] = area.Top + titleBand;
				columnBottom[0] = Math.Max(columnTop[0], area.Bottom);
				titleFirst = titleLast = 0;
			}
			if (titleFirst < 0)
			{
				titleFirst = usable[0];
				titleLast = usable[usable.Count - 1];
			}

			IndexLayoutResult result = new IndexLayoutResult
			{
				Scale = scale,
				SequenceWidth = sequenceWidth,
				NumberWidth = numberWidth,
				DescriptionWidth = descriptionWidth,
				Gap = gap,
				RowHeight = rowHeight,
				Columns = columns,
				TooWide = tooWide,
				PageWidth = frame.PageWidth,
				PageHeight = frame.PageHeight,
				Area = area,
				Margins = margins,
				NarrowestDescription = narrowest
			};

			// Place among the usable columns.
			int slot = 0;
			int column = usable[0];
			double tableTop = columnTop[column];
			double y = 0.0;
			bool columnEmpty = true;
			// Rows already in the column: the first row of a column is placed however little room there is, so an impossible layout still ends.
			int rowsInColumn = 0;
			List<IndexCell> page = NewPage();

			HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach ((string name, List<DrawingIndexItem> group) in Groups(rows))
			{
				IndexFlag flag = name == DisciplineNotFound ? IndexFlag.NotFound : group.Any(row => row.DisciplineUncertain) ? IndexFlag.Uncertain : IndexFlag.None;
				string heading = seen.Add(name) ? name : name + Continued;
				double headingHeight = headingLine + 2.0 * headingGap;
				List<(DrawingIndexItem row, IReadOnlyList<string> lines, double height)> set = group.Select(row =>
				{
					IReadOnlyList<string> lines = TitleLines(row.Title ?? string.Empty);
					return (row, lines, rowHeight + (lines.Count - 1) * wrappedLine);
				}).ToList();
				// A heading is never left alone at the foot of a column.
				if (!columnEmpty && y + headingHeight + (set.Count > 0 ? set[0].height : 0.0) > Limit(column))
				{
					NextColumn();
				}
				PlaceHeading(heading, flag);
				foreach ((DrawingIndexItem row, IReadOnlyList<string> lines, double height) in set)
				{
					if (rowsInColumn > 0 && y + height > Limit(column))
					{
						NextColumn();
						PlaceHeading(name + Continued, flag);
					}
					PlaceRow(row, lines, height);
				}
			}
			return result;

			double Scaled(double size) => Math.Max(4.0, Math.Round(size * scale * 4.0) / 4.0);

			double Widest(IEnumerable<string?> texts)
			{
				double widest = 0.0;
				foreach (string? text in texts)
				{
					if (!string.IsNullOrEmpty(text))
					{
						widest = Math.Max(widest, measure.Width(text, textSize, false));
					}
				}
				return widest;
			}

			IReadOnlyList<string> TitleLines(string title)
			{
				double room = descriptionWidth - 2.0 * Inset;
				if (!s.WrapDescriptions || title.Length == 0 || measure.Width(title, textSize, false) <= room)
				{
					return new[] { title };
				}
				return Wrap(title, room, text => measure.Width(text, textSize, false));
			}

			double ColumnX(int index) => left + index * (block + gap);

			// Height available to a column below its top.
			double Limit(int index) => columnBottom[index] - columnTop[index];

			List<IndexCell> NewPage()
			{
				List<IndexCell> cells = new List<IndexCell>();
				result.Pages.Add(cells);
				if (titled)
				{
					cells.Add(Cell(IndexCellKind.Title, s.Title, ColumnX(titleFirst), titleTop, ColumnX(titleLast) + block - ColumnX(titleFirst), titleSize * 1.2, titleSize, true, 1, IndexFlag.None, null, null));
				}
				return cells;
			}

			void NextColumn()
			{
				slot++;
				if (slot == usable.Count)
				{
					slot = 0;
					page = NewPage();
				}
				column = usable[slot];
				tableTop = columnTop[column];
				y = 0.0;
				columnEmpty = true;
				rowsInColumn = 0;
			}

			void StartColumnIfEmpty()
			{
				if (!columnEmpty)
				{
					return;
				}
				columnEmpty = false;
				double x = ColumnX(column);
				if (s.ShowSequence && s.SequenceHeading.Length > 0)
				{
					page.Add(Cell(IndexCellKind.ColumnHeading, s.SequenceHeading, x, tableTop, sequenceWidth, columnHeading, headingSize, true, 0, IndexFlag.None, sequenceHeading, null));
				}
				if (s.NumberHeading.Length > 0)
				{
					page.Add(Cell(IndexCellKind.ColumnHeading, s.NumberHeading, x + sequenceWidth, tableTop, numberWidth, columnHeading, headingSize, true, 0, IndexFlag.None, numberHeading, null));
				}
				if (s.DescriptionHeading.Length > 0)
				{
					page.Add(Cell(IndexCellKind.ColumnHeading, s.DescriptionHeading, x + sequenceWidth + numberWidth, tableTop, descriptionWidth, columnHeading, headingSize, true, 0, IndexFlag.None, descriptionHeading, null));
				}
				y = columnHeading + headingGap;
			}

			void PlaceHeading(string text, IndexFlag flag)
			{
				StartColumnIfEmpty();
				page.Add(Cell(IndexCellKind.Discipline, text, ColumnX(column), tableTop + y + headingGap, block, headingLine + 4.0 * scale, headingSize, true, 0, flag, null, null));
				y += headingLine + 2.0 * headingGap;
			}

			void PlaceRow(DrawingIndexItem row, IReadOnlyList<string> lines, double height)
			{
				StartColumnIfEmpty();
				double x = ColumnX(column);
				double rowTop = tableTop + y;
				if (s.ShowSequence)
				{
					page.Add(Cell(IndexCellKind.Sequence, row.SeqNo.ToString(CultureInfo.InvariantCulture), x, rowTop, sequenceWidth, height, textSize, false, 0, IndexFlag.None, null, row));
				}
				string number = row.DrawingNumber ?? string.Empty;
				IndexFlag numberFlag = number == NumberNotFound ? IndexFlag.NotFound : row.DrawingNumberUncertain ? IndexFlag.Uncertain : IndexFlag.None;
				page.Add(Cell(IndexCellKind.Number, number, x + sequenceWidth, rowTop, numberWidth, height, textSize, false, 0, numberFlag, null, row));
				string title = row.Title ?? string.Empty;
				IndexFlag titleFlag = title == TitleNotFound ? IndexFlag.NotFound : row.TitleUncertain ? IndexFlag.Uncertain : IndexFlag.None;
				page.Add(Cell(IndexCellKind.Description, title, x + sequenceWidth + numberWidth, rowTop, descriptionWidth, height, textSize, false, 0, titleFlag, lines, row));
				y += height;
				rowsInColumn++;
			}

			IndexCell Cell(IndexCellKind kind, string text, double x, double top, double width, double height, double size, bool bold, int align, IndexFlag flag, IReadOnlyList<string>? lines, DrawingIndexItem? row)
			{
				lines ??= new[] { text };
				double ink = 0.0;
				foreach (string line in lines)
				{
					ink = Math.Max(ink, measure.Width(line, size, bold));
				}
				return new IndexCell(kind, text, x, top, width, height, size, bold, align, flag, ink, lines, row);
			}
		}

		// Consecutive rows of one discipline; rows without one go under "[DISCIPLINE NOT FOUND]".
		internal static List<(string Name, List<DrawingIndexItem> Rows)> Groups(IReadOnlyList<DrawingIndexItem> rows)
		{
			List<(string, List<DrawingIndexItem>)> groups = new List<(string, List<DrawingIndexItem>)>();
			string? current = null;
			List<DrawingIndexItem>? members = null;
			foreach (DrawingIndexItem row in rows)
			{
				string name = string.IsNullOrWhiteSpace(row.Discipline) ? DisciplineNotFound : row.Discipline;
				if (members == null || !string.Equals(name, current, StringComparison.OrdinalIgnoreCase))
				{
					current = name;
					members = new List<DrawingIndexItem>();
					groups.Add((name, members));
				}
				members.Add(row);
			}
			return groups;
		}

		// Breaks at spaces. A word wider than the room keeps a line to itself.
		internal static List<string> Wrap(string text, double room, Func<string, double> width)
		{
			List<string> lines = new List<string>();
			string line = string.Empty;
			foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
			{
				string longer = line.Length == 0 ? word : line + " " + word;
				if (line.Length > 0 && width(longer) > room)
				{
					lines.Add(line);
					line = word;
				}
				else
				{
					line = longer;
				}
			}
			if (line.Length > 0)
			{
				lines.Add(line);
			}
			if (lines.Count == 0)
			{
				lines.Add(text);
			}
			return lines;
		}
	}
}
