using System;
using System.Collections.Generic;
using System.Linq;

namespace MbrohDrawingIndexCreator
{
	// One line of lettering found in a picture (pixel coordinates, top-left origin).
	internal sealed class TextLine
	{
		internal int X0;
		internal int Y0;
		internal int X1;
		internal int Y1;

		// Height of its capital letters.
		internal int LetterHeight;

		// Letter-sized shapes in the line (hyphens, full stops and other small marks are not counted).
		internal int Letters;

		// Part of the line lies outside the picture (above, below, or to a side), so what is visible is not the whole of it.
		internal bool CutAbove;
		internal bool CutBelow;
		internal bool CutBeside;

		internal bool CutByEdge => CutAbove || CutBelow || CutBeside;

		internal readonly List<int> Blobs = new List<int>();

		internal double CenterX => (X0 + X1) / 2.0;

		internal double CenterY => (Y0 + Y1) / 2.0;
	}

	// Where the template's field box lies inside a picture, as fractions of the picture's width and height (top-left origin).
	internal readonly record struct FieldBox(double Left, double Top, double Right, double Bottom)
	{
		// A box across the whole width whose centre is at anchorFraction from the top; the pictures of single-line fields are cut
		// with 60% of the box height beyond each side, so the box is 1/2.2 of the picture's height.
		internal static FieldBox FromAnchor(double anchorFraction)
		{
			double half = 0.5 / 2.2;
			return new FieldBox(0.0, Math.Max(0.0, anchorFraction - half), 1.0, Math.Min(1.0, anchorFraction + half));
		}

		// Where the box lies once the picture has been turned with GrayImage.Turn.
		internal FieldBox Turn(int quadrant) => (((quadrant % 360) + 360) % 360) switch
		{
			90 => new FieldBox(1.0 - Bottom, Left, 1.0 - Top, Right),
			270 => new FieldBox(Top, 1.0 - Right, Bottom, 1.0 - Left),
			180 => new FieldBox(1.0 - Right, 1.0 - Bottom, 1.0 - Left, 1.0 - Top),
			_ => this
		};
	}

	// Finds the lines of lettering in a picture of part of a title block. The frame's rules, the border of the sheet, the arcs of a
	// sheet-number oval and scanner specks are told apart from letters by their shape, not by where they are, so the lettering need
	// not sit exactly where the template expects it: the template's boxes say where to start looking, the lines found say what is there.
	// A layout shares its thread's working arrays: use it (Cut) before the same thread finds the next one.
	internal sealed class TextLayout
	{
		private readonly GrayImage _image;
		private readonly int[] _labels;
		private readonly List<TextLine> _lines;
		private readonly List<(int Y, int X0, int X1)> _levelRules;

		private TextLayout(GrayImage image, int[] labels, List<TextLine> lines, List<(int Y, int X0, int X1)> levelRules)
		{
			_image = image;
			_labels = labels;
			_lines = lines;
			_levelRules = levelRules;
		}

		// True when a level rule of the frame runs between the two heights, across most of the stretch from left to right: what lies
		// either side of it belongs to different cells of the title block.
		internal bool RuleBetween(double yA, double yB, int left, int right)
		{
			double top = Math.Min(yA, yB);
			double bottom = Math.Max(yA, yB);
			int needed = Math.Max(1, (right - left + 1) / 2);
			foreach ((int y, int x0, int x1) in _levelRules)
			{
				if (y > top && y < bottom && Math.Min(x1, right) - Math.Max(x0, left) + 1 >= needed)
				{
					return true;
				}
			}
			return false;
		}

		// Top to bottom, then left to right.
		internal IReadOnlyList<TextLine> Lines => _lines;

		[ThreadStatic]
		private static Scratch? _scratch;

		private sealed class Scratch
		{
			internal bool[] Ink = Array.Empty<bool>();
			internal bool[] Erased = Array.Empty<bool>();
			internal bool[] Seen = Array.Empty<bool>();
			internal int[] Labels = Array.Empty<int>();
			internal int[] Stack = Array.Empty<int>();

			internal void Reserve(int pixels)
			{
				if (Ink.Length < pixels)
				{
					int size = pixels + pixels / 4;
					Ink = new bool[size];
					Erased = new bool[size];
					Seen = new bool[size];
					Labels = new int[size];
					Stack = new int[size];
				}
			}
		}

		private struct Blob
		{
			internal int X0, Y0, X1, Y1, Area;
			internal bool TouchesRule;
			internal int Width => X1 - X0 + 1;
			internal int Height => Y1 - Y0 + 1;
		}

		private sealed class Building
		{
			internal readonly List<int> Members = new List<int>();
			internal int X0 = int.MaxValue, X1 = int.MinValue;
			// The span of the most recent letters, which follows a line that is not quite level.
			internal int Top, Bottom;
			internal int Height => Bottom - Top + 1;
		}

		internal static TextLayout Find(GrayImage image)
		{
			int width = image.Width;
			int height = image.Height;
			byte[] pixels = image.Pixels;
			int threshold = image.OtsuThreshold();
			// The working arrays are several times the size of the picture and one is needed per field read, so each thread keeps its own
			// and uses them again (allocating them afresh made the garbage collector stop every worker more often).
			Scratch scratch = _scratch ??= new Scratch();
			scratch.Reserve(pixels.Length);
			bool[] ink = scratch.Ink;
			bool any = false;
			for (int i = 0; i < pixels.Length; i++)
			{
				ink[i] = pixels[i] <= threshold;
				any |= ink[i];
			}
			int[] labels = scratch.Labels;
			Array.Clear(labels, 0, pixels.Length);
			List<TextLine> lines = new List<TextLine>();
			List<(int Y, int X0, int X1)> levelRules = new List<(int, int, int)>();
			if (!any || width < 4 || height < 4)
			{
				return new TextLayout(image, labels, lines, levelRules);
			}
			int[] stack = scratch.Stack;
			bool[] seen = scratch.Seen;

			// 1. How tall is the lettering? Shapes of letter proportions give the scale; rules and frames are far larger or thinner.
			List<Blob> rough = Label(ink, null, null, width, height, stack, seen);
			List<int> heights = rough.Where(b => b.Height >= 6 && b.Height < height * 0.9 && b.Width <= 6 * b.Height && b.Height <= 8 * b.Width)
				.Select(b => b.Height).OrderBy(v => v).ToList();
			if (heights.Count == 0)
			{
				heights = rough.Where(b => b.Height >= 6 && b.Height < height * 0.9 && b.Width <= 6 * b.Height).Select(b => b.Height).OrderBy(v => v).ToList();
			}
			int scale = heights.Count == 0 ? Math.Max(8, height / 4) : heights[Math.Min(heights.Count - 1, heights.Count * 9 / 10)];

			// 2. Rules: straight runs of ink much longer than any stroke of a letter. They are erased (with their gray fringe), which also
			// frees a letter that touches the frame. Upright rules are remembered: lettering either side of one belongs to different cells.
			int looseLimit = threshold + (255 - threshold) / 2;
			int runAcross = Math.Max(40, (int)(2.5 * scale));
			int runDown = Math.Max(30, (int)(1.8 * scale));
			bool[] erased = scratch.Erased;
			Array.Clear(erased, 0, pixels.Length);
			List<int> restore = new List<int>();
			List<(int x, int y0, int y1)> uprights = new List<(int, int, int)>();
			for (int y = 0; y < height; y++)
			{
				int row = y * width;
				int x = 0;
				while (x < width)
				{
					if (pixels[row + x] > looseLimit)
					{
						x++;
						continue;
					}
					int start = x;
					while (x < width && pixels[row + x] <= looseLimit)
					{
						x++;
					}
					if (x - start >= runAcross)
					{
						Array.Fill(erased, true, row + start, x - start);
						levelRules.Add((y, start, x - 1));
					}
				}
			}
			for (int x = 0; x < width; x++)
			{
				int y = 0;
				while (y < height)
				{
					if (pixels[y * width + x] > looseLimit)
					{
						y++;
						continue;
					}
					int start = y;
					while (y < height && pixels[y * width + x] <= looseLimit)
					{
						y++;
					}
					if (y - start >= runDown)
					{
						for (int i = start; i < y; i++)
						{
							erased[i * width + x] = true;
						}
						uprights.Add((x, start, y - 1));
					}
				}
			}
			// A stroke that crosses a rule is not cut in two by its removal: where ink stands on both sides of the gap the rule left, the gap is
			// filled again. Titles wider than their cell cross the frame, and without this the "I" at the end comes apart.
			int widest = Math.Max(3, scale / 3);
			for (int y = 0; y < height; y++)
			{
				int row = y * width;
				int x = 0;
				while (x < width)
				{
					if (!erased[row + x])
					{
						x++;
						continue;
					}
					int start = x;
					while (x < width && erased[row + x])
					{
						x++;
					}
					if (x - start <= widest && StrokeAt(ink, erased, width, height, start - 1, y, -1, 0) && StrokeAt(ink, erased, width, height, x, y, 1, 0))
					{
						for (int i = start; i < x; i++)
						{
							restore.Add(row + i);
						}
					}
				}
			}
			for (int x = 0; x < width; x++)
			{
				int y = 0;
				while (y < height)
				{
					if (!erased[y * width + x])
					{
						y++;
						continue;
					}
					int start = y;
					while (y < height && erased[y * width + x])
					{
						y++;
					}
					if (y - start <= widest && StrokeAt(ink, erased, width, height, x, start - 1, 0, -1) && StrokeAt(ink, erased, width, height, x, y, 0, 1))
					{
						for (int i = start; i < y; i++)
						{
							restore.Add(i * width + x);
						}
					}
				}
			}
			for (int i = 0; i < pixels.Length; i++)
			{
				ink[i] &= !erased[i];
			}
			foreach (int p in restore)
			{
				if (pixels[p] <= threshold)
				{
					ink[p] = true;
					erased[p] = false;
				}
			}

			// 3. The shapes that are left: letters, small marks (hyphens, full stops, quotation marks) and debris.
			List<Blob> blobs = Label(ink, labels, erased, width, height, stack, seen);
			int minLetter = Math.Max(7, (int)(0.2 * scale));
			int maxLetter = Math.Min(height, (int)(2.2 * scale) + 1);
			List<int> letters = new List<int>();
			List<int> marks = new List<int>();
			for (int i = 0; i < blobs.Count; i++)
			{
				Blob b = blobs[i];
				bool atEdge = b.X0 == 0 || b.Y0 == 0 || b.X1 == width - 1 || b.Y1 == height - 1;
				// Large and running off the picture: an arc of the sheet-number oval, a box corner, a neighbouring rule.
				if (atEdge && (b.Width >= 0.35 * width || b.Height >= 0.8 * height))
				{
					continue;
				}
				if (b.Height >= minLetter && b.Height <= maxLetter && b.Width <= 8 * b.Height)
				{
					letters.Add(i);
				}
				else if (b.Height < minLetter && b.Width <= 1.2 * scale && b.Area >= 3)
				{
					marks.Add(i);
				}
			}
			letters.Sort((a, b) => blobs[a].X0 != blobs[b].X0 ? blobs[a].X0.CompareTo(blobs[b].X0) : blobs[a].Y0.CompareTo(blobs[b].Y0));

			// 4. Letters side by side at the same level and of like size make a line.
			List<Building> building = new List<Building>();
			foreach (int index in letters)
			{
				Blob b = blobs[index];
				Building? best = null;
				int bestGap = int.MaxValue;
				foreach (Building line in building)
				{
					int lineHeight = line.Height;
					int overlap = Math.Min(b.Y1, line.Bottom) - Math.Max(b.Y0, line.Top) + 1;
					if (overlap < 0.5 * Math.Min(b.Height, lineHeight) || b.Height > 1.5 * lineHeight || b.Height < 0.45 * lineHeight)
					{
						continue;
					}
					int gap = b.X0 - line.X1;
					if (gap > 2.5 * Math.Max(lineHeight, b.Height) || gap >= bestGap)
					{
						continue;
					}
					if (gap > 0 && RuleBetween(uprights, line.X1, b.X0, line.Top, line.Bottom))
					{
						continue;
					}
					best = line;
					bestGap = gap;
				}
				if (best == null)
				{
					best = new Building();
					building.Add(best);
				}
				best.Members.Add(index);
				best.X0 = Math.Min(best.X0, b.X0);
				best.X1 = Math.Max(best.X1, b.X1);
				// The level of the line is that of its latest letters, so a line that is not quite level is followed along.
				List<int> recent = best.Members.Skip(Math.Max(0, best.Members.Count - 5)).ToList();
				best.Top = Median(recent.Select(m => blobs[m].Y0));
				best.Bottom = Median(recent.Select(m => blobs[m].Y1));
			}

			// A remnant of a rule standing at the end of a line (the "I" a frame leaves beside a title) is not lettering.
			foreach (Building line in building)
			{
				while (line.Members.Count > 1 && IsStrayBar(blobs, line, line.Members[^1], line.Members[^2]))
				{
					line.Members.RemoveAt(line.Members.Count - 1);
				}
				while (line.Members.Count > 1 && IsStrayBar(blobs, line, line.Members[0], line.Members[1]))
				{
					line.Members.RemoveAt(0);
				}
				line.X0 = line.Members.Min(m => blobs[m].X0);
				line.X1 = line.Members.Max(m => blobs[m].X1);
			}
			building.RemoveAll(line => line.Members.Count == 1 && blobs[line.Members[0]].TouchesRule && blobs[line.Members[0]].Height > 4 * blobs[line.Members[0]].Width);

			// 5. Small marks join the line they sit in: the one whose letters they are level with, or failing that the nearest above or
			// below. -1 when no line is near enough.
			int LineFor(int x0, int x1, double centerY, int size, double reach, int except)
			{
				int chosen = -1;
				double nearest = double.MaxValue;
				for (int i = 0; i < building.Count; i++)
				{
					Building line = building[i];
					int lineHeight = line.Height;
					if (i == except || centerY < line.Top - 0.25 * lineHeight || centerY > line.Bottom + 0.25 * lineHeight || size < 0.07 * lineHeight || size > 0.55 * lineHeight)
					{
						continue;
					}
					double gap = Math.Max(0, Math.Max(line.X0 - x1, x0 - line.X1));
					if (gap > reach * lineHeight)
					{
						continue;
					}
					double distance = Math.Max(0.0, Math.Max(line.Top - centerY, centerY - line.Bottom)) * 4.0 + gap;
					if (distance < nearest)
					{
						chosen = i;
						nearest = distance;
					}
				}
				return chosen;
			}

			// Quotation marks, apostrophes and a full stop drawn as a ring are too tall to pass for small marks and too short to join the
			// letters, so they come out as tiny lines of their own, level with a real line and hard against it. They are handed to that line.
			List<List<int>> lineMarks = building.Select(_ => new List<int>()).ToList();
			for (int i = building.Count - 1; i >= 0; i--)
			{
				Building small = building[i];
				if (small.Members.Count > 8)
				{
					continue;
				}
				int y0 = small.Members.Min(m => blobs[m].Y0);
				int y1 = small.Members.Max(m => blobs[m].Y1);
				int owner = LineFor(small.X0, small.X1, (y0 + y1) / 2.0, small.Members.Max(m => blobs[m].Height), 0.6, i);
				if (owner < 0 || building[owner].Members.Count < 2)
				{
					continue;
				}
				lineMarks[owner].AddRange(small.Members);
				lineMarks[owner].AddRange(lineMarks[i]);
				building.RemoveAt(i);
				lineMarks.RemoveAt(i);
			}
			foreach (int index in marks)
			{
				Blob b = blobs[index];
				int owner = LineFor(b.X0, b.X1, (b.Y0 + b.Y1) / 2.0, Math.Max(b.Width, b.Height), 1.2, -1);
				// A scrap of an erased rule beyond the end of the line is not punctuation.
				if (owner >= 0 && !(b.TouchesRule && (b.X1 < building[owner].X0 || b.X0 > building[owner].X1)))
				{
					lineMarks[owner].Add(index);
				}
			}
			for (int i = 0; i < building.Count; i++)
			{
				Building source = building[i];
				TextLine line = new TextLine { Letters = source.Members.Count };
				List<int> sizes = source.Members.Select(m => blobs[m].Height).OrderBy(v => v).ToList();
				line.LetterHeight = sizes[Math.Min(sizes.Count - 1, sizes.Count * 3 / 4)];
				line.X0 = int.MaxValue;
				line.Y0 = int.MaxValue;
				foreach (int member in source.Members.Concat(lineMarks[i]))
				{
					Blob b = blobs[member];
					line.Blobs.Add(member + 1);
					line.X0 = Math.Min(line.X0, b.X0);
					line.Y0 = Math.Min(line.Y0, b.Y0);
					line.X1 = Math.Max(line.X1, b.X1);
					line.Y1 = Math.Max(line.Y1, b.Y1);
					line.CutAbove |= b.Y0 == 0;
					line.CutBelow |= b.Y1 == height - 1;
					line.CutBeside |= b.X0 == 0 || b.X1 == width - 1;
				}
				lines.Add(line);
			}
			lines.Sort((a, b) =>
			{
				bool sameLevel = Math.Min(a.Y1, b.Y1) - Math.Max(a.Y0, b.Y0) >= 0.5 * Math.Min(a.Y1 - a.Y0, b.Y1 - b.Y0);
				return sameLevel ? a.X0.CompareTo(b.X0) : a.CenterY.CompareTo(b.CenterY);
			});
			return new TextLayout(image, labels, lines, levelRules);
		}

		// A picture of the given lines alone, with a white margin: whatever else lies within their bounds (the edge of a neighbouring
		// line, a rule, a speck) is left out.
		internal GrayImage Cut(IReadOnlyCollection<TextLine> lines)
		{
			if (lines.Count == 0)
			{
				return new GrayImage(8, 8);
			}
			int width = _image.Width;
			int height = _image.Height;
			int x0 = lines.Min(l => l.X0);
			int y0 = lines.Min(l => l.Y0);
			int x1 = lines.Max(l => l.X1);
			int y1 = lines.Max(l => l.Y1);
			int margin = Math.Max(6, lines.Max(l => l.LetterHeight) / 3);
			HashSet<int> members = new HashSet<int>(lines.SelectMany(l => l.Blobs));
			int outWidth = x1 - x0 + 1 + 2 * margin;
			int outHeight = y1 - y0 + 1 + 2 * margin;
			GrayImage result = new GrayImage(outWidth, outHeight);
			byte[] source = _image.Pixels;
			byte[] target = result.Pixels;
			for (int y = Math.Max(0, y0 - 1); y <= Math.Min(height - 1, y1 + 1); y++)
			{
				for (int x = Math.Max(0, x0 - 1); x <= Math.Min(width - 1, x1 + 1); x++)
				{
					int label = _labels[y * width + x];
					bool keep = label != 0 && members.Contains(label);
					// The gray fringe around a stroke belongs to it.
					for (int dy = -1; dy <= 1 && !keep && label == 0; dy++)
					{
						int ny = y + dy;
						if (ny < 0 || ny >= height)
						{
							continue;
						}
						for (int dx = -1; dx <= 1; dx++)
						{
							int nx = x + dx;
							if (nx < 0 || nx >= width)
							{
								continue;
							}
							int neighbour = _labels[ny * width + nx];
							if (neighbour != 0 && members.Contains(neighbour))
							{
								keep = true;
								break;
							}
						}
					}
					if (keep)
					{
						target[(y - y0 + margin) * outWidth + (x - x0 + margin)] = source[y * width + x];
					}
				}
			}
			return result;
		}

		internal GrayImage Cut(TextLine line) => Cut(new[] { line });

		// A stroke arriving at the edge of a rule: ink beside the rule at (x, y), give or take two pixels along it, that carries on
		// away from the rule (stepX, stepY) for a few pixels. The ragged edge a scanner gives a rule does not carry on.
		private static bool StrokeAt(bool[] ink, bool[] erased, int width, int height, int x, int y, int stepX, int stepY)
		{
			bool Ink(int px, int py)
			{
				if (px < 0 || py < 0 || px >= width || py >= height)
				{
					return false;
				}
				int p = py * width + px;
				return ink[p] && !erased[p];
			}
			bool touching = false;
			bool beyond = false;
			for (int along = -2; along <= 2 && !touching; along++)
			{
				touching = Ink(x + (stepX == 0 ? along : 0), y + (stepY == 0 ? along : 0));
			}
			for (int away = 3; away <= 5 && !beyond; away++)
			{
				for (int along = -4; along <= 4 && !beyond; along++)
				{
					beyond = Ink(x + stepX * away + (stepX == 0 ? along : 0), y + stepY * away + (stepY == 0 ? along : 0));
				}
			}
			return touching && beyond;
		}
		private static bool RuleBetween(List<(int x, int y0, int y1)> uprights, int left, int right, int top, int bottom)
		{
			int needed = (bottom - top + 1) / 2;
			foreach ((int x, int y0, int y1) in uprights)
			{
				if (x > left && x < right && Math.Min(y1, bottom) - Math.Max(y0, top) + 1 >= needed)
				{
					return true;
				}
			}
			return false;
		}

		// A thin upright stroke that was joined to a rule, standing apart from the letters beside it.
		private static bool IsStrayBar(List<Blob> blobs, Building line, int end, int neighbour)
		{
			Blob b = blobs[end];
			if (!b.TouchesRule || b.Height < 3 * b.Width)
			{
				return false;
			}
			Blob n = blobs[neighbour];
			int gap = Math.Max(b.X0 - n.X1, n.X0 - b.X1);
			return gap > 0.8 * line.Height || b.Height > 1.25 * line.Height;
		}

		private static int Median(IEnumerable<int> values)
		{
			List<int> sorted = values.OrderBy(v => v).ToList();
			return sorted[sorted.Count / 2];
		}

		// Labels the connected shapes of ink (8-connected). labels (optional) receives each pixel's shape number, from 1;
		// erased (optional) marks removed rules, so a shape that stood against one is known.
		private static List<Blob> Label(bool[] ink, int[]? labels, bool[]? erased, int width, int height, int[] stack, bool[] seen)
		{
			List<Blob> blobs = new List<Blob>();
			int count = width * height;
			Array.Clear(seen, 0, count);
			for (int start = 0; start < count; start++)
			{
				if (!ink[start] || seen[start])
				{
					continue;
				}
				Blob blob = new Blob { X0 = width, Y0 = height, X1 = -1, Y1 = -1 };
				int number = blobs.Count + 1;
				int top = 0;
				stack[top++] = start;
				seen[start] = true;
				while (top > 0)
				{
					int p = stack[--top];
					int y = p / width;
					int x = p - y * width;
					if (labels != null)
					{
						labels[p] = number;
					}
					blob.Area++;
					blob.X0 = Math.Min(blob.X0, x);
					blob.X1 = Math.Max(blob.X1, x);
					blob.Y0 = Math.Min(blob.Y0, y);
					blob.Y1 = Math.Max(blob.Y1, y);
					for (int dy = -1; dy <= 1; dy++)
					{
						int ny = y + dy;
						if (ny < 0 || ny >= height)
						{
							continue;
						}
						for (int dx = -1; dx <= 1; dx++)
						{
							int nx = x + dx;
							if (nx < 0 || nx >= width)
							{
								continue;
							}
							int q = ny * width + nx;
							if (erased != null && erased[q])
							{
								blob.TouchesRule = true;
							}
							if (ink[q] && !seen[q])
							{
								seen[q] = true;
								stack[top++] = q;
							}
						}
					}
				}
				blobs.Add(blob);
			}
			return blobs;
		}
	}
}
