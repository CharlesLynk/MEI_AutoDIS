using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using Xunit;

namespace MbrohDrawingIndexCreator.Tests;

#pragma warning disable CA1416 // Windows-only System.Drawing is intentional; the app and tests run on Windows.

// One sheet read from start to finish: text layer at the boxes, OCR at the boxes, then the search around them, for level and
// upright title blocks. The pages are made up here; the OCR is the real line reader.
public sealed class SheetReaderTests
{
	private static readonly string Log = Path.Combine(Path.GetTempPath(), "AutoDIS_test.log");

	// A page that exists only as a list of lettering: served as a text layer (Text) or as drawings (Ink), like a CAD sheet whose
	// lettering is strokes.
	private sealed class FakePages : IPageReader
	{
		internal double Width = 2448, Height = 1584;
		internal int PageCount = 1;
		internal bool Missing;
		internal int Renders;
		internal readonly List<(string text, double x, double y, double size, int quadrant)> Text = new();
		internal readonly List<(string text, double x, double y, double size, int quadrant)> Ink = new();

		public PageText? ReadText(string path, int pageIndex, IReadOnlyList<FieldRect> windows)
		{
			if (Missing)
			{
				return null;
			}
			PageText page = new PageText { Width = Width, Height = Height, PageCount = PageCount };
			foreach ((string text, double x, double y, double size, int quadrant) in Text)
			{
				page.Glyphs.AddRange(TextFieldFinderTests.Glyphs(text, x, y, size, quadrant));
			}
			return page;
		}

		public GrayImage? Render(string path, int pageIndex, FieldRect region, double dpi)
		{
			Renders++;
			double scale = dpi / 72.0;
			using Bitmap bitmap = new Bitmap(Math.Max(1, (int)Math.Ceiling(region.Width * scale)), Math.Max(1, (int)Math.Ceiling(region.Height * scale)));
			using (Graphics g = Graphics.FromImage(bitmap))
			{
				g.Clear(Color.White);
				g.TextRenderingHint = TextRenderingHint.AntiAlias;
				foreach ((string text, double x, double y, double size, int quadrant) in Ink)
				{
					using Font font = new Font("Arial", (float)(size * scale), FontStyle.Bold, GraphicsUnit.Pixel);
					g.ResetTransform();
					if (quadrant == 90)
					{
						// (x, y) is the bottom-left corner of lettering that reads from the bottom up.
						g.TranslateTransform((float)((x - region.X1) * scale), (float)((region.Y2 - y) * scale));
						g.RotateTransform(-90f);
					}
					else
					{
						// (x, y) is the bottom-left corner of level lettering.
						g.TranslateTransform((float)((x - region.X1) * scale), (float)((region.Y2 - y - size) * scale));
					}
					g.DrawString(text, font, Brushes.Black, 0f, 0f, StringFormat.GenericTypographic);
				}
			}
			return GrayImage.FromBitmap(bitmap);
		}
	}

	private static readonly TemplateFields Level = new TemplateFields
	{
		Id = new FieldRect(1937, 65, 2001, 83), Discipline = new FieldRect(2024, 258, 2413, 275), Title = new FieldRect(2024, 208, 2413, 258),
		PageWidth = 2448, PageHeight = 1584
	};

	private static readonly TemplateFields Upright = new TemplateFields
	{
		Id = new FieldRect(2380, 100, 2400, 190), Discipline = new FieldRect(2300, 100, 2318, 300), Title = new FieldRect(2330, 100, 2362, 420),
		PageWidth = 2448, PageHeight = 1584
	};

	private static SheetReading Read(FakePages pages, TemplateFields template, bool withOcr, bool singlePageFiles = false)
	{
		using OcrEngineSet? engines = withOcr ? OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out _) : null;
		return SheetReader.Read(pages, "set.pdf", 4, template, engines, OcrPresets.Get(OcrPreset.Balanced), false, new OcrRunStats(), Log, new OrientationMemory(), singlePageFiles);
	}

	[Fact]
	public void FieldsInTheTextLayerAtTheirBoxesNeedNoPicture()
	{
		FakePages pages = new FakePages();
		pages.Text.Add(("C-101", 1945, 68, 14, 0));
		pages.Text.Add(("CIVIL", 2030, 261, 9, 0));
		pages.Text.Add(("SITE PLAN", 2030, 238, 12, 0));
		pages.Text.Add(("AND DETAILS", 2030, 220, 12, 0));

		SheetReading reading = Read(pages, Level, withOcr: false);

		Assert.Equal(("C-101", "CIVIL", "SITE PLAN AND DETAILS"), (reading.Id, reading.Discipline, reading.Title));
		Assert.False(reading.NeededOcr);
		Assert.False(reading.IdSearched || reading.DisciplineSearched || reading.TitleSearched);
		Assert.Equal(0, pages.Renders);
	}

	[Fact]
	public void TextThatSitsBesideItsBoxIsFoundAndMarkedAsSearched()
	{
		FakePages pages = new FakePages();
		pages.Text.Add(("SHEET NO.", 1940, 50, 5, 0));
		pages.Text.Add(("C-101", 1945, 32, 14, 0));
		pages.Text.Add(("CIVIL", 2030, 261, 9, 0));
		pages.Text.Add(("SITE PLAN", 2030, 238, 12, 0));

		SheetReading reading = Read(pages, Level, withOcr: false);

		Assert.Equal("C-101", reading.Id);
		Assert.True(reading.IdSearched);
		Assert.False(reading.IdFromOcr);
		Assert.False(reading.DisciplineSearched);
	}

	[Fact]
	public void AHalfSizePrintIsReadWithTheBoxesScaled()
	{
		FakePages pages = new FakePages { Width = 1224, Height = 792 };
		pages.Text.Add(("C-101", 972.5, 34, 7, 0));
		pages.Text.Add(("CIVIL", 1015, 130.5, 4.5, 0));
		pages.Text.Add(("SITE PLAN", 1015, 119, 6, 0));

		SheetReading reading = Read(pages, Level, withOcr: false);

		Assert.Equal(("C-101", "CIVIL", "SITE PLAN"), (reading.Id, reading.Discipline, reading.Title));
		Assert.Equal((1224.0, 792.0), (reading.PageWidth, reading.PageHeight));
	}

	[Fact]
	public void AFileOfSeveralPagesIsNotASheetInAFolderOfSheets()
	{
		Assert.True(Read(new FakePages { PageCount = 12 }, Level, withOcr: false, singlePageFiles: true).NotASheet);
		Assert.False(Read(new FakePages { PageCount = 12 }, Level, withOcr: false).NotASheet);
		Assert.True(Read(new FakePages { Missing = true }, Level, withOcr: false).Unreadable);
	}

	[Fact]
	public void LetteringDrawnAsStrokesIsReadByOcrAtItsBoxes()
	{
		FakePages pages = new FakePages();
		pages.Ink.Add(("C-101", 1942, 67, 14, 0));
		pages.Ink.Add(("CIVIL", 2030, 260, 11, 0));
		pages.Ink.Add(("SITE PLAN", 2030, 236, 14, 0));
		pages.Ink.Add(("AND DETAILS", 2030, 216, 14, 0));

		SheetReading reading = Read(pages, Level, withOcr: true);

		Assert.Equal(("C-101", "CIVIL", "SITE PLAN\nAND DETAILS"), (reading.Id, reading.Discipline, reading.Title));
		Assert.True(reading.IdFromOcr && reading.DisciplineFromOcr && reading.TitleFromOcr);
		Assert.False(reading.IdSearched || reading.DisciplineSearched || reading.TitleSearched);
		Assert.False(reading.Blank);
	}

	[Fact]
	public void OcrLooksAroundABoxThatHoldsNothing()
	{
		// The sheet number is lettered well below its box and the title well above its own.
		FakePages pages = new FakePages();
		pages.Ink.Add(("M-204", 1942, 34, 14, 0));
		pages.Ink.Add(("MECHANICAL", 2030, 260, 11, 0));
		pages.Ink.Add(("PIPING PLAN", 2030, 300, 14, 0));

		SheetReading reading = Read(pages, Level, withOcr: true);

		Assert.Equal(("M-204", "MECHANICAL", "PIPING PLAN"), (reading.Id, reading.Discipline, reading.Title));
		Assert.True(reading.IdSearched && reading.TitleSearched);
		Assert.False(reading.DisciplineSearched);
	}

	[Fact]
	public void UprightLetteringIsReadByOcr()
	{
		FakePages pages = new FakePages();
		pages.Ink.Add(("E-301", 2383, 110, 14, 90));
		pages.Ink.Add(("ELECTRICAL", 2303, 110, 11, 90));
		pages.Ink.Add(("POWER PLAN", 2338, 110, 14, 90));
		OrientationMemory memory = new OrientationMemory();
		using OcrEngineSet? engines = OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out _);

		SheetReading reading = SheetReader.Read(pages, "set.pdf", 4, Upright, engines, OcrPresets.Get(OcrPreset.Balanced), false, new OcrRunStats(), Log, memory);
		SheetReader.Read(pages, "set.pdf", 5, Upright, engines, OcrPresets.Get(OcrPreset.Balanced), false, new OcrRunStats(), Log, memory);

		Assert.Equal(("E-301", "ELECTRICAL", "POWER PLAN"), (reading.Id, reading.Discipline, reading.Title));
		// Two sheets read the same way settle the direction for the rest of the set.
		Assert.Equal(90, memory.Known(OcrFieldKind.SheetId));
		Assert.Equal(90, memory.Known(OcrFieldKind.Title));
	}

	[Fact]
	public void APageWithNothingAtOrAroundItsBoxesIsBlank()
	{
		SheetReading reading = Read(new FakePages(), Level, withOcr: true);

		Assert.True(reading.Blank);
		Assert.Equal(string.Empty, reading.Id);
	}

	[Fact]
	public void TheDirectionsTriedFollowTheTemplateThenTheSetThenTheShapeOfTheBox()
	{
		FieldRect flat = new FieldRect(0, 0, 200, 20), tall = new FieldRect(0, 0, 20, 200), square = new FieldRect(0, 0, 40, 40);

		Assert.Equal(new[] { 270 }, OcrSheetReader.Turns(flat, 270, 90));
		Assert.Equal(new[] { 0 }, OcrSheetReader.Turns(flat, -1, null));
		Assert.Equal(new[] { 90, 270, 0 }, OcrSheetReader.Turns(tall, -1, null));
		Assert.Equal(new[] { 0, 90, 270 }, OcrSheetReader.Turns(tall, -1, 0));
		Assert.Equal(new[] { 270, 0, 90 }, OcrSheetReader.Turns(square, -1, 270));
		// A box that is neither long nor tall goes by the other boxes of the template.
		Assert.Equal(new[] { 0, 90, 270 }, OcrSheetReader.Turns(square, -1, null));
		Assert.Equal(new[] { 90, 270, 0 }, OcrSheetReader.Turns(square, -1, null, upright: true));
		Assert.Equal(new[] { 0 }, OcrSheetReader.Turns(flat, -1, null, upright: true));
		Assert.True(new TemplateFields { Id = square, Discipline = tall, Title = tall }.Upright);
		Assert.False(new TemplateFields { Id = square, Discipline = flat, Title = tall }.Upright);
		Assert.False(new TemplateFields { Id = square, Discipline = flat, Title = flat }.Upright);
	}

	[Fact]
	public void ATurnedPictureAndItsBoxStayTogether()
	{
		// One dark pixel near the top-left corner, and a box around it.
		GrayImage picture = new GrayImage(40, 20);
		picture.Pixels[2 * 40 + 5] = 0;
		FieldBox box = new FieldBox(0.1, 0.05, 0.2, 0.2);
		foreach (int turn in new[] { 90, 180, 270 })
		{
			GrayImage turned = picture.Turn(turn);
			FieldBox turnedBox = box.Turn(turn);
			int index = Array.IndexOf(turned.Pixels, (byte)0);
			double x = (index % turned.Width + 0.5) / turned.Width, y = (index / turned.Width + 0.5) / turned.Height;

			Assert.Equal(turn == 180 ? (40, 20) : (20, 40), (turned.Width, turned.Height));
			Assert.InRange(x, turnedBox.Left, turnedBox.Right);
			Assert.InRange(y, turnedBox.Top, turnedBox.Bottom);
		}
	}
}
