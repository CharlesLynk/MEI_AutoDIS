using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace MbrohDrawingIndexCreator.Tests;

// The PDFium page layer against small PDFs written by hand: text positions and directions come back in the coordinates of the
// displayed page whether or not the page is stored turned, and only the region asked for is drawn.
public sealed class PdfiumPagesTests : IDisposable
{
	private readonly List<string> _files = new List<string>();

	public void Dispose()
	{
		PdfiumPages.CloseAll();
		foreach (string file in _files)
		{
			try
			{
				File.Delete(file);
			}
			catch (IOException)
			{
			}
		}
	}

	// Level text "A-101" at (600, 50), text reading from the bottom up at (700, 100), and a black bar 50 x 20 at (100, 100).
	private const string Content = "BT /F1 20 Tf 1 0 0 1 600 50 Tm (A-101) Tj ET\nBT /F1 12 Tf 0 1 -1 0 700 100 Tm (UP) Tj ET\n0 g 100 100 50 20 re f\n";

	internal static byte[] BuildPdf(double width, double height, int rotate, string content, int pages = 1)
	{
		List<string> objects = new List<string>();
		string kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{4 + 2 * i} 0 R"));
		objects.Add("<< /Type /Catalog /Pages 2 0 R >>");
		objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>");
		objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
		for (int i = 0; i < pages; i++)
		{
			objects.Add(string.Create(CultureInfo.InvariantCulture, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Rotate {rotate} /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + 2 * i} 0 R >>"));
			objects.Add($"<< /Length {content.Length} >>\nstream\n{content}endstream");
		}
		StringBuilder pdf = new StringBuilder("%PDF-1.4\n");
		List<int> offsets = new List<int>();
		for (int i = 0; i < objects.Count; i++)
		{
			offsets.Add(pdf.Length);
			pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
		}
		int xref = pdf.Length;
		pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
		foreach (int offset in offsets)
		{
			pdf.Append(offset.ToString("0000000000", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
		}
		pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
		return Encoding.ASCII.GetBytes(pdf.ToString());
	}

	private string Save(byte[] pdf, string name = "sheet")
	{
		// A name PDFium could not be handed in the ANSI code page: the file is read through a callback instead.
		string path = Path.Combine(Path.GetTempPath(), $"AutoDIS_test_{name}_\u0394\u03A9_{Guid.NewGuid():N}.pdf");
		File.WriteAllBytes(path, pdf);
		_files.Add(path);
		return path;
	}

	[Fact]
	public void TextOfAnUprightPageComesBackWhereItIsDrawn()
	{
		string path = Save(BuildPdf(792, 612, 0, Content));

		PageText? page = PdfiumPages.ReadText(path, 0, Array.Empty<FieldRect>(), out string? error);

		Assert.Null(error);
		Assert.Equal((792.0, 612.0, 1), (page!.Width, page.Height, page.PageCount));
		List<TextWord> words = TextLayer.Words(page.Glyphs);
		TextWord number = Assert.Single(words, w => w.Text == "A-101");
		Assert.Equal(0, number.Quadrant);
		Assert.InRange(number.Left, 598.0, 604.0);
		Assert.InRange(number.Bottom, 45.0, 52.0);
		TextWord up = Assert.Single(words, w => w.Text == "UP");
		Assert.Equal(90, up.Quadrant);
		Assert.InRange(up.Right, 698.0, 703.0);
		Assert.InRange(up.Bottom, 98.0, 103.0);
	}

	[Fact]
	public void TextOfAPageStoredTurnedComesBackAsThePageIsDisplayed()
	{
		// Turned a quarter clockwise for display: the page is 612 wide and 792 tall, level text reads from the top down and the
		// text that read upwards is now level.
		string path = Save(BuildPdf(792, 612, 90, Content));

		PageText? page = PdfiumPages.ReadText(path, 0, Array.Empty<FieldRect>(), out _);

		Assert.Equal((612.0, 792.0), (page!.Width, page.Height));
		List<TextWord> words = TextLayer.Words(page.Glyphs);
		TextWord number = Assert.Single(words, w => w.Text == "A-101");
		Assert.Equal(270, number.Quadrant);
		Assert.InRange(number.Left, 45.0, 52.0);
		Assert.InRange(number.Top, 188.0, 194.0);
		TextWord up = Assert.Single(words, w => w.Text == "UP");
		Assert.Equal(0, up.Quadrant);
		Assert.InRange(up.Left, 98.0, 103.0);
		Assert.InRange(up.Bottom, 89.0, 94.0);
	}

	[Fact]
	public void OnlyTextInTheWindowsIsReturned()
	{
		string path = Save(BuildPdf(792, 612, 0, Content));

		PageText? page = PdfiumPages.ReadText(path, 0, new[] { new FieldRect(580, 30, 700, 90) }, out _);

		Assert.Equal("A-101", Assert.Single(TextLayer.Words(page!.Glyphs)).Text);
		Assert.True(page.CharacterCount > page.Glyphs.Count);
	}

	[Theory]
	[InlineData(0, 100.0, 100.0, 150.0, 120.0)]
	[InlineData(90, 100.0, 642.0, 120.0, 692.0)]
	public void ARegionIsDrawnInDisplayedPageCoordinates(int rotate, double x1, double y1, double x2, double y2)
	{
		string path = Save(BuildPdf(792, 612, rotate, Content));

		GrayImage? bar = PdfiumPages.Render(path, 0, x1 + 2, y1 + 2, x2 - 2, y2 - 2, 72.0, out string? error);
		GrayImage? beside = PdfiumPages.Render(path, 0, x2 + 5, y2 + 5, x2 + 45, y2 + 25, 72.0, out _);

		Assert.Null(error);
		Assert.True(OcrSheetReader.InkFraction(bar!) > 0.95);
		Assert.Equal(0.0, OcrSheetReader.InkFraction(beside!));
	}

	[Fact]
	public void AMissingPageOrFileIsReportedNotThrown()
	{
		string path = Save(BuildPdf(792, 612, 0, Content, pages: 3));

		Assert.Equal(3, PdfiumPages.PageCount(path, out _));
		Assert.Null(PdfiumPages.ReadText(path, 7, Array.Empty<FieldRect>(), out string? pageError));
		Assert.Equal("page index out of range", pageError);
		Assert.Equal(-1, PdfiumPages.PageCount(Path.Combine(Path.GetTempPath(), "AutoDIS_no_such_file.pdf"), out string? fileError));
		Assert.NotNull(fileError);
		string notPdf = Save(Encoding.ASCII.GetBytes("this is not a PDF"), "broken");
		Assert.Equal(-1, PdfiumPages.PageCount(notPdf, out _));
	}

	[Fact]
	public void AFieldInTheTextLayerIsReadThroughTheWholeChain()
	{
		string path = Save(BuildPdf(792, 612, 0, Content));
		TemplateFields template = new TemplateFields { Id = new FieldRect(590, 40, 680, 75), Discipline = new FieldRect(300, 300, 400, 320), Title = new FieldRect(300, 340, 500, 380), PageWidth = 792, PageHeight = 612 };

		SheetReading reading = SheetReader.Read(new LocalPageReader(), path, 0, template, null, OcrPresets.Get(OcrPreset.Balanced), false, new OcrRunStats(), Path.Combine(Path.GetTempPath(), "AutoDIS_test.log"), new OrientationMemory());

		Assert.Equal("A-101", reading.Id);
		Assert.False(reading.IdFromOcr);
		Assert.False(reading.IdSearched);
		Assert.True(reading.NeededOcr);
		Assert.Equal(string.Empty, reading.Title);
	}
}
