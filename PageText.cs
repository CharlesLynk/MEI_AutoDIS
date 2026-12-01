using System;
using System.Collections.Generic;

namespace MbrohDrawingIndexCreator
{
	// One character of a page's text layer. The box is in points of the page as displayed (rotation applied), measured from the
	// bottom-left corner like the template's field boxes. Angle is the reading direction in degrees, counter-clockwise: 0 reads left
	// to right, 90 reads bottom to top. Break is true when a space or a jump in the text stream precedes the character.
	internal readonly record struct TextGlyph(int Code, float Left, float Bottom, float Right, float Top, float Angle, bool Break);

	// A picture placed on the page (a scan), with its own size in pixels.
	internal readonly record struct PageImage(float Left, float Bottom, float Right, float Top, int PixelWidth, int PixelHeight);

	// What a page shows near the template's fields: its size, the characters of its text layer and the pictures there.
	internal sealed class PageText
	{
		internal double Width;
		internal double Height;

		// Quarter turns the page is stored rotated by (information only; all coordinates are of the displayed page).
		internal int Rotation;

		// Pages in the file the page belongs to.
		internal int PageCount;

		// Characters on the whole page, of which Glyphs holds those in the windows asked for.
		internal int CharacterCount;
		internal int ObjectCount;
		internal List<TextGlyph> Glyphs = new List<TextGlyph>();
		internal List<PageImage> Images = new List<PageImage>();

		// The resolution of a picture that covers most of a region (pixels per inch of the page), or null when none does: a scan has a
		// resolution of its own and gains nothing from being drawn much finer. A small picture in the region (a logo in the title
		// block of a CAD sheet) does not make the sheet a scan.
		internal double? NativeDpi(FieldRect region)
		{
			double best = 0.0;
			double regionArea = Math.Max(1e-6, (region.X2 - region.X1) * (region.Y2 - region.Y1));
			foreach (PageImage image in Images)
			{
				double width = image.Right - image.Left;
				double height = image.Top - image.Bottom;
				double overlapWidth = Math.Min(region.X2, image.Right) - Math.Max(region.X1, image.Left);
				double overlapHeight = Math.Min(region.Y2, image.Top) - Math.Max(region.Y1, image.Bottom);
				if (width > 1.0 && height > 1.0 && image.PixelWidth > 0 && image.PixelHeight > 0 && overlapWidth > 0.0 && overlapHeight > 0.0 && overlapWidth * overlapHeight >= 0.5 * regionArea)
				{
					// By area, so a picture stored sideways (a turned page) measures the same.
					best = Math.Max(best, 72.0 * Math.Sqrt((double)image.PixelWidth * image.PixelHeight / (width * height)));
				}
			}
			return best > 0.0 ? best : null;
		}
	}

	// Where a worker gets its pages from: the text near the fields, and pictures of regions. One per worker thread. The app's
	// implementation asks a helper process (PDFium runs one page at a time per process); tests and tools may read in-process.
	internal interface IPageReader
	{
		// Null when the page cannot be opened.
		PageText? ReadText(string path, int pageIndex, IReadOnlyList<FieldRect> windows);

		// A region of the displayed page (points from the bottom-left corner) as a picture; null when it cannot be drawn.
		GrayImage? Render(string path, int pageIndex, FieldRect region, double dpi);
	}

	// Reads in this process. PDFium allows one call at a time per process, so several of these wait for each other.
	internal sealed class LocalPageReader : IPageReader
	{
		private readonly Action<string>? _log;

		internal LocalPageReader(Action<string>? log = null) => _log = log;

		public PageText? ReadText(string path, int pageIndex, IReadOnlyList<FieldRect> windows)
		{
			PageText? text = PdfiumPages.ReadText(path, pageIndex, windows, out string? problem);
			if (text == null)
			{
				_log?.Invoke($"page {pageIndex + 1} of {System.IO.Path.GetFileName(path)} could not be read: {problem}");
			}
			return text;
		}

		public GrayImage? Render(string path, int pageIndex, FieldRect region, double dpi)
		{
			GrayImage? image = PdfiumPages.Render(path, pageIndex, region.X1, region.Y1, region.X2, region.Y2, dpi, out string? problem);
			if (image == null)
			{
				_log?.Invoke($"page {pageIndex + 1} of {System.IO.Path.GetFileName(path)} could not be drawn: {problem}");
			}
			return image;
		}
	}
}
