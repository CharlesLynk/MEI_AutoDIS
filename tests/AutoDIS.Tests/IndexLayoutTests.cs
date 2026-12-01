using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using Xunit;

namespace MbrohDrawingIndexCreator.Tests;

// The index sheets: where the entries go for the layout the user chose, and what is written to the PDF for them.
public sealed class IndexLayoutTests : IDisposable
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

	// Half the type size for every letter, a little more in bold.
	private sealed class FixedMeasurer : ITextMeasurer
	{
		public double Width(string text, double size, bool bold) => text.Length * size * (bold ? 0.55 : 0.5);

		public double LineHeight(double size) => size * 1.15;
	}

	private static readonly FixedMeasurer Measure = new FixedMeasurer();

	// A 34 x 22 in sheet with one-inch margins and nothing in the way.
	private static IndexFrame Frame() => new IndexFrame(2448.0, 1584.0, 72.0, 72.0, 72.0, 72.0, 72.0, null, true);

	private static List<DrawingIndexItem> Rows(params (string discipline, int count)[] groups)
	{
		List<DrawingIndexItem> rows = new List<DrawingIndexItem>();
		foreach ((string discipline, int count) in groups)
		{
			for (int i = 0; i < count; i++)
			{
				rows.Add(new DrawingIndexItem { Discipline = discipline, DrawingNumber = $"{discipline[0]}-{101 + i}", Title = $"{discipline} SHEET {i + 1}" });
			}
		}
		return rows;
	}

	private static List<IndexCell> Cells(IndexLayoutResult layout, IndexCellKind kind) => layout.Pages.SelectMany(page => page).Where(cell => cell.Kind == kind).ToList();

	[Fact]
	public void EveryRowIsPlacedOnceInOrderAndNumbered()
	{
		List<DrawingIndexItem> rows = Rows(("GENERAL", 5), ("CIVIL", 120), ("STRUCTURAL", 140));
		IndexLayoutResult layout = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings { Columns = 2 }, Measure);

		List<IndexCell> numbers = Cells(layout, IndexCellKind.Number);
		Assert.Equal(rows.Select(row => row.DrawingNumber), numbers.Select(cell => cell.Text));
		Assert.Equal(Enumerable.Range(1, rows.Count), rows.Select(row => row.SeqNo));
		Assert.Equal(rows.Count, Cells(layout, IndexCellKind.Description).Count);
		Assert.Equal(rows.Count, Cells(layout, IndexCellKind.Sequence).Count);
		Assert.True(layout.Pages.Count > 1);
		Assert.All(layout.Pages, page => Assert.Single(page, cell => cell.Kind == IndexCellKind.Title));
	}

	[Fact]
	public void NothingReachesBelowTheBottomMarginOrPastTheRightOne()
	{
		List<DrawingIndexItem> rows = Rows(("GENERAL", 5), ("CIVIL", 120), ("STRUCTURAL", 140));
		IndexFrame frame = Frame();
		IndexLayoutResult layout = IndexLayout.Build(rows, frame, new IndexLayoutSettings { Columns = 3 }, Measure);

		Assert.False(layout.TooWide);
		Assert.All(layout.Pages.SelectMany(page => page), cell =>
		{
			Assert.True(cell.Y + cell.Height <= frame.PageHeight - frame.Bottom + 0.01, $"{cell.Kind} {cell.Text} ends at {cell.Y + cell.Height}");
			Assert.True(cell.X >= frame.Left - 0.01 && cell.X + cell.Width <= frame.PageWidth - frame.Right + 0.01, $"{cell.Kind} {cell.Text} spans {cell.X}..{cell.X + cell.Width}");
		});
	}

	[Theory]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	[InlineData(5)]
	public void TheNumberOfColumnsIsTheOneAskedFor(int columns)
	{
		List<DrawingIndexItem> rows = Rows(("MECHANICAL", 600));
		IndexLayoutResult layout = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings { Columns = columns }, Measure);

		List<double> starts = layout.Pages[0].Where(cell => cell.Kind == IndexCellKind.Number).Select(cell => Math.Round(cell.X, 1)).Distinct().ToList();
		Assert.Equal(columns, starts.Count);
		Assert.Equal(columns, layout.Columns);
	}

	[Fact]
	public void LeftToItselfTheLayoutUsesAsManyColumnsAsTheSheetHolds()
	{
		// Descriptions about 19 letters long: a column is about 3 in wide, and a 32 in wide space holds many of them.
		IndexLayoutResult layout = IndexLayout.Build(Rows(("MECHANICAL", 900)), Frame(), new IndexLayoutSettings(), Measure);

		Assert.True(layout.Columns >= 4, $"columns: {layout.Columns}");
		Assert.False(layout.TooWide);
		Assert.Equal(layout.Columns, layout.Pages[0].Where(cell => cell.Kind == IndexCellKind.Number).Select(cell => Math.Round(cell.X, 1)).Distinct().Count());
	}

	[Fact]
	public void AHeadingWiderThanItsColumnGoesOntoTwoLinesAndTheRowsMoveDown()
	{
		List<DrawingIndexItem> rows = Rows(("CIVIL", 5));
		IndexLayoutSettings wide = new IndexLayoutSettings { Columns = 2, ScaleToSheet = false };
		IndexLayoutSettings narrow = new IndexLayoutSettings { Columns = 2, ScaleToSheet = false, SequenceWidth = 0.4 };
		IndexLayoutResult before = IndexLayout.Build(rows, Frame(), wide, Measure);
		IndexLayoutResult after = IndexLayout.Build(rows, Frame(), narrow, Measure);

		IndexCell heading = after.Pages[0].First(cell => cell.Kind == IndexCellKind.ColumnHeading);
		Assert.Equal(new[] { "SEQ.", "NO." }, heading.Lines);
		Assert.Single(before.Pages[0].First(cell => cell.Kind == IndexCellKind.ColumnHeading).Lines);
		Assert.All(after.Pages[0].Where(cell => cell.Kind == IndexCellKind.ColumnHeading), cell => Assert.Equal(heading.Height, cell.Height));
		double moved = Cells(after, IndexCellKind.Number)[0].Y - Cells(before, IndexCellKind.Number)[0].Y;
		Assert.Equal(12.0 * IndexLayout.WrappedLineFactor, moved, 3);
	}

	[Fact]
	public void WhereTheSheetIsEmptyAboveTheTitleBlockAShortColumnGoesThere()
	{
		// Title block in the lower right corner from x = 1900, reaching 300 pt up; the sheet is empty above it.
		IndexFrame closed = new IndexFrame(2448.0, 1584.0, 72.0, 72.0, 72.0, 72.0, 300.0, 1900.0, false);
		IndexFrame open = closed with { OpenAbove = true };
		List<DrawingIndexItem> rows = Rows(("CIVIL", 600));
		IndexLayoutSettings settings = new IndexLayoutSettings { DescriptionWidth = 5.0 };

		IndexLayoutResult without = IndexLayout.Build(rows, closed, settings, Measure);
		IndexLayoutResult with = IndexLayout.Build(rows, open, settings, Measure);

		Assert.True(with.Columns > without.Columns);
		Assert.All(without.Pages[0], cell => Assert.True(cell.X + cell.Width <= 1900.0));
		List<IndexCell> over = with.Pages[0].Where(cell => cell.Kind == IndexCellKind.Number && cell.X + with.BlockWidth > 1900.0).ToList();
		Assert.NotEmpty(over);
		Assert.True(over.Max(cell => cell.Y + cell.Height) <= 1584.0 - 300.0 + 0.01);
		Assert.True(with.Pages[0].Max(cell => cell.X + cell.Width) <= 2448.0 - 72.0 + 0.01);
	}
	[Fact]
	public void WidthsAndGapGivenInInchesAreUsedAsGiven()
	{
		IndexLayoutSettings settings = new IndexLayoutSettings { Columns = 2, SequenceWidth = 0.75, NumberWidth = 1.5, DescriptionWidth = 5.0, ColumnGap = 1.0, ScaleToSheet = false };
		IndexLayoutResult layout = IndexLayout.Build(Rows(("ELECTRICAL", 300)), Frame(), settings, Measure);

		Assert.Equal(54.0, layout.SequenceWidth, 3);
		Assert.Equal(108.0, layout.NumberWidth, 3);
		Assert.Equal(360.0, layout.DescriptionWidth, 3);
		Assert.Equal(72.0, layout.Gap, 3);
		List<double> starts = layout.Pages[0].Where(cell => cell.Kind == IndexCellKind.Sequence).Select(cell => Math.Round(cell.X, 1)).Distinct().OrderBy(x => x).ToList();
		Assert.Equal(new[] { 72.0, 72.0 + 54.0 + 108.0 + 360.0 + 72.0 }, starts);
	}

	[Fact]
	public void AutomaticWidthsFitTheLongestNumberWhateverItsShape()
	{
		List<DrawingIndexItem> rows = Rows(("PROCESS", 10));
		rows[3].DrawingNumber = "2024-117-PR-M-0501.02";
		IndexLayoutResult layout = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings(), Measure);

		Assert.True(layout.NumberWidth >= Measure.Width(rows[3].DrawingNumber, 12.0, false));
	}

	[Fact]
	public void RowSpacingAndTextSizeSetTheHeightOfARow()
	{
		List<DrawingIndexItem> rows = Rows(("CIVIL", 30));
		IndexLayoutResult tight = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings { TextSize = 10.0, LineSpacing = 1.2 }, Measure);
		IndexLayoutResult loose = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings { TextSize = 10.0, LineSpacing = 2.0 }, Measure);

		Assert.Equal(12.0, tight.RowHeight, 3);
		Assert.Equal(20.0, loose.RowHeight, 3);
		List<IndexCell> cells = Cells(loose, IndexCellKind.Number);
		Assert.Equal(20.0, cells[1].Y - cells[0].Y, 3);
	}

	[Fact]
	public void SizesShrinkOnASmallSheetOnlyWhenAsked()
	{
		IndexFrame small = new IndexFrame(1224.0, 792.0, 36.0, 36.0, 36.0, 36.0, 36.0, null, true);
		List<DrawingIndexItem> rows = Rows(("CIVIL", 10));

		Assert.Equal(6.0, Cells(IndexLayout.Build(rows, small, new IndexLayoutSettings(), Measure), IndexCellKind.Number)[0].FontSize, 3);
		Assert.Equal(12.0, Cells(IndexLayout.Build(rows, small, new IndexLayoutSettings { ScaleToSheet = false }, Measure), IndexCellKind.Number)[0].FontSize, 3);
	}

	[Fact]
	public void ALongDescriptionWrapsAndItsRowGrows()
	{
		List<DrawingIndexItem> rows = Rows(("CIVIL", 4));
		rows[1].Title = "SITE GRADING AND DRAINAGE PLAN WITH EROSION AND SEDIMENT CONTROL MEASURES AND CONSTRUCTION SEQUENCE NOTES";
		IndexLayoutSettings settings = new IndexLayoutSettings { DescriptionWidth = 3.0, ScaleToSheet = false };
		IndexLayoutResult layout = IndexLayout.Build(rows, Frame(), settings, Measure);

		List<IndexCell> descriptions = Cells(layout, IndexCellKind.Description);
		Assert.True(descriptions[1].Lines.Count > 1);
		Assert.All(descriptions[1].Lines, line => Assert.True(Measure.Width(line, 12.0, false) <= 216.0));
		Assert.Equal(rows[1].Title, string.Join(" ", descriptions[1].Lines));
		Assert.True(descriptions[1].Height > descriptions[0].Height);
		Assert.Equal(descriptions[1].Y + descriptions[1].Height, descriptions[2].Y, 3);

		settings.WrapDescriptions = false;
		Assert.Single(Cells(IndexLayout.Build(rows, Frame(), settings, Measure), IndexCellKind.Description)[1].Lines);
	}

	[Fact]
	public void ADisciplineThatRunsOnIsHeadedAgainAndNoHeadingStandsAlone()
	{
		List<DrawingIndexItem> rows = Rows(("GENERAL", 3), ("CIVIL", 200), ("GENERAL", 2));
		IndexLayoutResult layout = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings(), Measure);

		List<IndexCell> headings = Cells(layout, IndexCellKind.Discipline);
		Assert.Equal("GENERAL", headings[0].Text);
		Assert.Equal("CIVIL", headings[1].Text);
		Assert.Contains(headings, heading => heading.Text == "CIVIL (CONTINUED)");
		Assert.Equal("GENERAL (CONTINUED)", headings[^1].Text);
		foreach (List<IndexCell> page in layout.Pages)
		{
			for (int i = 0; i < page.Count; i++)
			{
				if (page[i].Kind == IndexCellKind.Discipline)
				{
					Assert.True(i + 1 < page.Count && page[i + 1].Kind != IndexCellKind.Discipline && Math.Abs(page[i + 1].X - page[i].X) < 0.01 && page[i + 1].Y > page[i].Y, $"heading {page[i].Text} has no row under it");
				}
			}
		}
	}

	[Fact]
	public void AColumnOverTheTitleBlockEndsHigher()
	{
		// The title block stands in the lower right corner, from x = 1700 up to 400 pt above the bottom edge.
		IndexFrame frame = new IndexFrame(2448.0, 1584.0, 72.0, 72.0, 72.0, 72.0, 400.0, 1700.0, false);
		IndexLayoutSettings settings = new IndexLayoutSettings { Columns = 2, DescriptionWidth = 10.0, ColumnGap = 0.5 };
		IndexLayoutResult layout = IndexLayout.Build(Rows(("CIVIL", 400)), frame, settings, Measure);

		List<IndexCell> first = layout.Pages[0].Where(cell => cell.Kind == IndexCellKind.Number && cell.X < 400.0).ToList();
		List<IndexCell> second = layout.Pages[0].Where(cell => cell.Kind == IndexCellKind.Number && cell.X > 400.0).ToList();
		Assert.NotEmpty(second);
		Assert.True(second[0].X + layout.NumberWidth + layout.DescriptionWidth > 1700.0);
		Assert.True(first.Max(cell => cell.Y + cell.Height) > 1584.0 - 400.0);
		Assert.True(second.Max(cell => cell.Y + cell.Height) <= 1584.0 - 400.0 + 0.01);
	}

	[Fact]
	public void MarginsGivenByTheUserReplaceTheOnesFoundOnTheTemplate()
	{
		IndexLayoutSettings settings = new IndexLayoutSettings { LeftMargin = 3.0, TopMargin = 2.0, BottomMargin = 4.0, RightMargin = 2.0 };
		IndexLayoutResult layout = IndexLayout.Build(Rows(("CIVIL", 300)), Frame(), settings, Measure);

		List<IndexCell> all = layout.Pages.SelectMany(page => page).ToList();
		Assert.Equal(216.0, all.Min(cell => cell.X), 3);
		Assert.Equal(144.0, all.Min(cell => cell.Y), 3);
		Assert.True(all.Max(cell => cell.Y + cell.Height) <= 1584.0 - 288.0 + 0.01);
		Assert.True(all.Max(cell => cell.X + cell.Width) <= 2448.0 - 144.0 + 0.01);
	}

	[Fact]
	public void EntriesToCheckAndEntriesNotFoundAreFlagged()
	{
		List<DrawingIndexItem> rows = Rows(("CIVIL", 3));
		rows[0].TitleUncertain = true;
		rows[1].DrawingNumber = IndexLayout.NumberNotFound;
		rows[2].Discipline = "";
		rows[2].Title = IndexLayout.TitleNotFound;
		IndexLayoutResult layout = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings(), Measure);

		Assert.Equal(IndexFlag.Uncertain, Cells(layout, IndexCellKind.Description)[0].Flag);
		Assert.Equal(IndexFlag.None, Cells(layout, IndexCellKind.Number)[0].Flag);
		Assert.Equal(IndexFlag.NotFound, Cells(layout, IndexCellKind.Number)[1].Flag);
		Assert.Equal(IndexFlag.NotFound, Cells(layout, IndexCellKind.Description)[2].Flag);
		List<IndexCell> headings = Cells(layout, IndexCellKind.Discipline);
		Assert.Equal(IndexLayout.DisciplineNotFound, headings[1].Text);
		Assert.Equal(IndexFlag.NotFound, headings[1].Flag);
	}

	[Fact]
	public void WithoutTheSequenceColumnTheNumbersStartTheRow()
	{
		IndexLayoutResult layout = IndexLayout.Build(Rows(("CIVIL", 5)), Frame(), new IndexLayoutSettings { ShowSequence = false }, Measure);

		Assert.Empty(Cells(layout, IndexCellKind.Sequence));
		Assert.Equal(0.0, layout.SequenceWidth);
		Assert.Equal(72.0, Cells(layout, IndexCellKind.Number)[0].X, 3);
	}

	[Fact]
	public void AnEmptyIndexStillHasItsSheet()
	{
		IndexLayoutResult layout = IndexLayout.Build(new List<DrawingIndexItem>(), Frame(), new IndexLayoutSettings(), Measure);

		Assert.Single(layout.Pages);
		Assert.Single(layout.Pages[0]);
	}

	[Fact]
	public void ASheetTooSmallForARowStillEnds()
	{
		IndexFrame frame = new IndexFrame(300.0, 100.0, 10.0, 10.0, 10.0, 60.0, 60.0, null, true);
		IndexLayoutResult layout = IndexLayout.Build(Rows(("CIVIL", 6)), frame, new IndexLayoutSettings { ScaleToSheet = false }, Measure);

		Assert.Equal(6, Cells(layout, IndexCellKind.Number).Count);
	}

	[Fact]
	public void SettingsSurviveBeingSavedAndReadBack()
	{
		IndexLayoutSettings settings = new IndexLayoutSettings
		{
			Columns = 4, SequenceWidth = 0.6, NumberWidth = 1.25, DescriptionWidth = 4.5, ColumnGap = 0.4, TitleSize = 24.0, HeadingSize = 11.0, TextSize = 9.5,
			LineSpacing = 1.35, ScaleToSheet = false, ShowSequence = false, WrapDescriptions = false, Font = "Times New Roman", Title = "LIST OF DRAWINGS = ALL",
			SequenceHeading = "NO.", NumberHeading = "SHEET", DescriptionHeading = "TITLE", LeftMargin = 1.5, BottomMargin = 0.0, Highlight = IndexHighlight.Fill, AskBeforeSaving = true,
			Area = new[] { IndexAreaEdit.Of(true, 1900.0, 72.0, 2376.0, 900.5, IndexAreaSides.Top | IndexAreaSides.Right), IndexAreaEdit.Of(false, 400.0, 300.0, 100.0, 200.0) }
		};
		Dictionary<string, string> store = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["OcrPreset"] = "Balanced" };
		settings.WriteTo(store);
		IndexLayoutSettings back = IndexLayoutSettings.ReadFrom(store);

		Assert.Equal("Balanced", store["OcrPreset"]);
		Dictionary<string, string> again = new Dictionary<string, string>();
		back.WriteTo(again);
		store.Remove("OcrPreset");
		Assert.Equal(store.OrderBy(pair => pair.Key), again.OrderBy(pair => pair.Key));
		Assert.Equal(4, back.Columns);
		Assert.Null(back.TopMargin);
		Assert.Equal(0.0, back.BottomMargin);
		Assert.Equal(IndexHighlight.Fill, back.Highlight);
		Assert.Equal(new[] { new IndexAreaEdit(true, 1900.0, 72.0, 2376.0, 900.5, IndexAreaSides.Top | IndexAreaSides.Right), new IndexAreaEdit(false, 100.0, 200.0, 400.0, 300.0) }, back.Area);
		Assert.EndsWith(",TR;-100,200,400,300", store["Index.Area"]);
	}

	[Fact]
	public void SettingsOutOfRangeOrUnreadableFallBack()
	{
		Dictionary<string, string> store = new Dictionary<string, string> { ["Index.Columns"] = "40", ["Index.TextSize"] = "abc", ["Index.LineSpacing"] = "0.2", ["Index.Highlight"] = "17", ["Index.LeftMargin"] = "-3", ["Index.Area"] = "+1,2,3;x;-10,10,50,60;+a,b,c,d" };
		IndexLayoutSettings settings = IndexLayoutSettings.ReadFrom(store);

		Assert.Equal(IndexLayoutSettings.MaximumColumns, settings.Columns);
		Assert.Equal(12.0, settings.TextSize);
		Assert.Equal(1.1, settings.LineSpacing);
		Assert.Equal(IndexHighlight.Markup, settings.Highlight);
		Assert.Null(settings.LeftMargin);
		Assert.Equal(new[] { new IndexAreaEdit(false, 10.0, 10.0, 50.0, 60.0) }, settings.Area);
	}

	[Fact]
	public void TheColumnCountComesFromTheFullLengthOfTheDescriptions()
	{
		// One description of 150 letters among short ones: at its full length a column is about 13 in wide, so two fit across 32 in.
		List<DrawingIndexItem> rows = Rows(("CIVIL", 40));
		rows[7].Title = string.Join(" ", Enumerable.Repeat("LONG", 30));
		IndexLayoutResult layout = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings { WrapDescriptions = false }, Measure);

		Assert.Equal(2, layout.Columns);
		Assert.True(layout.DescriptionWidth >= Measure.Width(rows[7].Title!, 12.0, false));

		// With wrapping on, nothing changes while the index fits on one sheet as it is.
		IndexLayoutResult wrapping = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings(), Measure);
		Assert.Equal(2, wrapping.Columns);
		Assert.All(Cells(wrapping, IndexCellKind.Description), cell => Assert.Single(cell.Lines));
	}

	[Fact]
	public void WithWrappingAColumnIsGainedWhereOnlyTheLongestDescriptionsHaveToWrap()
	{
		// Two columns at full length (a 120-letter description), on two sheets. A third column costs the descriptions under a fifth of
		// their width and is taken, though it saves no sheet; a fourth would make the 71-letter descriptions (a third of them all) wrap.
		List<DrawingIndexItem> rows = Rows(("CIVIL", 290));
		rows[7].Title = string.Join(" ", Enumerable.Repeat("LONG", 24));
		for (int i = 200; i < rows.Count; i++)
		{
			rows[i].Title = string.Join(" ", Enumerable.Repeat("WORDS", 12));
		}
		IndexLayoutResult plain = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings { WrapDescriptions = false }, Measure);
		IndexLayoutResult wrapping = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings(), Measure);

		Assert.Equal(2, plain.Columns);
		Assert.Equal(2, plain.Pages.Count);
		Assert.Equal(3, wrapping.Columns);
		Assert.Equal(2, wrapping.Pages.Count);
		Assert.Equal(1, Cells(wrapping, IndexCellKind.Description).Count(cell => cell.Lines.Count > 1));
	}

	[Fact]
	public void WithWrappingTheDescriptionsNarrowFurtherOnlyToSaveASheet()
	{
		// 400 entries need two sheets at two columns; the long description wraps and the rest stay on one line when the columns narrow.
		List<DrawingIndexItem> rows = Rows(("CIVIL", 400));
		rows[7].Title = string.Join(" ", Enumerable.Repeat("LONG", 30));
		IndexLayoutResult plain = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings { WrapDescriptions = false }, Measure);
		IndexLayoutResult wrapping = IndexLayout.Build(rows, Frame(), new IndexLayoutSettings(), Measure);

		Assert.Equal(2, plain.Columns);
		Assert.True(plain.Pages.Count > 1);
		Assert.True(wrapping.Columns > plain.Columns);
		Assert.True(wrapping.Pages.Count < plain.Pages.Count);
		Assert.False(wrapping.TooWide);
		List<IndexCell> descriptions = Cells(wrapping, IndexCellKind.Description);
		Assert.Equal(400, descriptions.Count);
		Assert.True(descriptions.Count(cell => cell.Lines.Count > 1) <= 100);
		Assert.True(descriptions[7].Lines.Count > 1);
	}

	[Fact]
	public void NarrowLetteringIsAFontOfItsOwnNamedInTheTextBoxAndNeverSqueezedLetters()
	{
		Assert.Equal("ArialNarrow", IndexSheetWriter.BaseFontName("Arial Narrow", false));
		Assert.Equal("ArialNarrow,Bold", IndexSheetWriter.BaseFontName("Arial Narrow", true));
		Assert.Equal("Arial", IndexSheetWriter.BaseFontName("Arial", false));

		// An editor redraws an edited text box from its font name alone: horizontal scaling (Tz) would be lost, so none is written.
		string path = WriteSheet(IndexHighlight.None, out IndexLayoutResult _, "Arial Narrow");
		using PdfDocument document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
		Assert.All(Annotations(document), box =>
		{
			Assert.StartsWith("/ArialNarrow", box.Elements.GetString("/DA"));
			Assert.DoesNotContain("Tz", box.Elements.GetString("/DA"));
			Assert.Contains("font: 'Arial Narrow' ", box.Elements.GetString("/DS"));
			Assert.DoesNotContain("font-stretch", box.Elements.GetString("/DS"));
			PdfDictionary form = Assert.IsAssignableFrom<PdfDictionary>(((PdfReference)Assert.IsAssignableFrom<PdfDictionary>(box.Elements["/AP"]).Elements["/N"]!).Value);
			Assert.DoesNotContain(" Tz", System.Text.Encoding.Latin1.GetString(form.Stream.UnfilteredValue));
		});
	}
	[Fact]
	public void AnAreaIsWhatItsRectanglesLeaveTheLaterOneDeciding()
	{
		IndexArea area = new IndexArea(new[]
		{
			IndexAreaEdit.Of(true, 100.0, 100.0, 1000.0, 800.0),
			IndexAreaEdit.Of(false, 600.0, 500.0, 1000.0, 800.0),
			IndexAreaEdit.Of(true, 1000.0, 100.0, 1200.0, 300.0),
			IndexAreaEdit.Of(false, 200.0, 350.0, 300.0, 400.0)
		});

		Assert.Equal((100.0, 100.0, 1200.0, 800.0), (area.Left, area.Top, area.Right, area.Bottom));
		Assert.Equal((100.0, 800.0), area.TallestSpan(100.0, 200.0));
		Assert.Equal((100.0, 500.0), area.TallestSpan(500.0, 700.0));
		Assert.Equal((100.0, 300.0), area.TallestSpan(900.0, 1100.0));
		// Around the hole, the taller stretch is the one under it.
		Assert.Equal((400.0, 800.0), area.TallestSpan(150.0, 350.0));
		Assert.Null(area.TallestSpan(50.0, 200.0));
		Assert.Null(area.TallestSpan(1100.0, 1300.0));
		Assert.Contains(600.0, area.Xs);
		Assert.Contains(500.0, area.Ys);
		// The outline is closed: every corner is met by an even number of line ends.
		Assert.All(area.Outline().SelectMany(line => new[] { (line.X1, line.Y1), (line.X2, line.Y2) }).GroupBy(point => point), corner => Assert.Equal(0, corner.Count() % 2));
		Assert.Equal(900.0 * 700.0 - 400.0 * 300.0 + 200.0 * 200.0 - 100.0 * 50.0, area.Pieces().Sum(piece => (piece.X2 - piece.X1) * (piece.Y2 - piece.Y1)), 3);
		Assert.True(new IndexArea(new[] { IndexAreaEdit.Of(false, 0.0, 0.0, 10.0, 10.0) }).Empty);
	}

	[Fact]
	public void ARectangleTakenFromTheAreaIsKeptClearAndOneAddedIsUsed()
	{
		List<DrawingIndexItem> rows = Rows(("CIVIL", 600));
		IndexLayoutSettings settings = new IndexLayoutSettings { DescriptionWidth = 5.0 };
		IndexLayoutResult before = IndexLayout.Build(rows, Frame(), settings, Measure);

		// A stamp in the lower left corner of the sheet.
		settings.Area = new[] { IndexAreaEdit.Of(false, 0.0, 1000.0, 500.0, 1584.0) };
		IndexLayoutResult around = IndexLayout.Build(rows, Frame(), settings, Measure);
		Assert.Equal(before.Columns, around.Columns);
		Assert.All(around.Pages.SelectMany(page => page), cell => Assert.False(cell.X < 500.0 && cell.Y + cell.Height > 1000.0 + 0.01, $"{cell.Kind} at {cell.X:0},{cell.Y:0}"));
		Assert.Contains(around.Pages[0], cell => cell.X < 500.0 && cell.Kind == IndexCellKind.Number);
		Assert.Equal(600, Cells(around, IndexCellKind.Number).Count);

		// A title block in the corner that the program kept clear of, and the space above it given back by hand.
		IndexFrame corner = new IndexFrame(2448.0, 1584.0, 72.0, 72.0, 72.0, 72.0, 300.0, 1900.0, false);
		IndexLayoutResult closed = IndexLayout.Build(rows, corner, new IndexLayoutSettings { DescriptionWidth = 5.0 }, Measure);
		settings.Area = new[] { IndexAreaEdit.Of(true, 1800.0, 72.0, 2376.0, 1100.0) };
		IndexLayoutResult opened = IndexLayout.Build(rows, corner, settings, Measure);
		Assert.True(opened.Columns > closed.Columns);
		List<IndexCell> added = opened.Pages[0].Where(cell => cell.X + cell.Width > 1900.0 && cell.Kind != IndexCellKind.Title).ToList();
		Assert.NotEmpty(added);
		Assert.True(added.Max(cell => cell.Y + cell.Height) <= 1100.0 + 0.01);
		Assert.True(opened.Pages[0].Max(cell => cell.X + cell.Width) <= 2376.0 + 0.01);
	}

	[Fact]
	public void WhatIsDrawnIsCutOffAtTheMarginsAndASideOnAMarginIsNoted()
	{
		(double, double, double, double) margins = (72.0, 72.0, 2376.0, 1512.0);

		// Dragged from inside the sheet out past its top right corner.
		IndexAreaEdit? corner = IndexAreaEdit.Drawn(true, 1800.0, 1100.0, 2440.0, 10.0, margins);
		Assert.Equal(new IndexAreaEdit(true, 1800.0, 72.0, 2376.0, 1100.0, IndexAreaSides.Top | IndexAreaSides.Right), corner);

		IndexAreaEdit? inside = IndexAreaEdit.Drawn(false, 500.0, 500.0, 300.0, 400.0, margins);
		Assert.Equal(new IndexAreaEdit(false, 300.0, 400.0, 500.0, 500.0), inside);

		// Wholly outside the margins, or a mere click: nothing.
		Assert.Null(IndexAreaEdit.Drawn(true, 0.0, 0.0, 60.0, 60.0, margins));
		Assert.Null(IndexAreaEdit.Drawn(true, 500.0, 500.0, 503.0, 900.0, margins));
	}

	[Fact]
	public void ASideDrawnUpToAMarginMovesWithItAndTheOthersAreCutOffByIt()
	{
		// Title block in the lower right corner; the space above it added by hand, once up to the top and right margins and once just short of them.
		IndexFrame corner = new IndexFrame(2448.0, 1584.0, 72.0, 72.0, 72.0, 72.0, 300.0, 1900.0, false);
		List<DrawingIndexItem> rows = Rows(("CIVIL", 100));
		IndexAreaEdit onMargins = IndexAreaEdit.Drawn(true, 1800.0, 0.0, 2448.0, 1100.0, (72.0, 72.0, 2376.0, 1512.0))!.Value;
		IndexAreaEdit free = IndexAreaEdit.Of(true, 1800.0, 80.0, 2300.0, 1100.0);

		IndexArea Area(IndexAreaEdit edit, double? top, double? left = null) => IndexLayout.Build(rows, corner, new IndexLayoutSettings { TopMargin = top, LeftMargin = left, Area = new[] { edit } }, Measure).Area;

		Assert.Equal((72.0, 1100.0), Area(onMargins, null).TallestSpan(1950.0, 2376.0));
		// The top margin moved up to half an inch and down to two inches: the side on it goes along, the other rectangle stays or is cut.
		Assert.Equal((36.0, 1100.0), Area(onMargins, 0.5).TallestSpan(1950.0, 2376.0));
		Assert.Equal((144.0, 1100.0), Area(onMargins, 2.0).TallestSpan(1950.0, 2376.0));
		Assert.Equal((80.0, 1100.0), Area(free, 0.5).TallestSpan(1950.0, 2300.0));
		Assert.Equal((144.0, 1100.0), Area(free, 2.0).TallestSpan(1950.0, 2300.0));
		Assert.Null(Area(free, 0.5).TallestSpan(1950.0, 2376.0));
		// A left margin inside the rectangle cuts it; one beyond it leaves nothing of it.
		Assert.Equal((1872.0, 2300.0), (Area(free, null, 26.0).Left, Area(free, null, 26.0).Right));
		Assert.True(Area(free, null, 32.5).Empty);
	}

	[Fact]
	public void WithTheWholeAreaTakenAwayTheTemplateAreaIsUsed()
	{
		IndexLayoutSettings settings = new IndexLayoutSettings { Area = new[] { IndexAreaEdit.Of(false, 0.0, 0.0, 2448.0, 1584.0) } };
		IndexLayoutResult layout = IndexLayout.Build(Rows(("CIVIL", 50)), Frame(), settings, Measure);

		Assert.Equal(50, Cells(layout, IndexCellKind.Number).Count);
		Assert.Equal(72.0, layout.Area.Left);
	}

	private static PdfDictionary StandardFont(PdfDocument document, bool bold)
	{
		PdfDictionary font = new PdfDictionary(document);
		font.Elements.SetName("/Type", "/Font");
		font.Elements.SetName("/Subtype", "/Type1");
		font.Elements.SetName("/BaseFont", bold ? "/Helvetica-Bold" : "/Helvetica");
		font.Elements.SetName("/Encoding", "/WinAnsiEncoding");
		document.Internals.AddObject(font);
		return font;
	}

	// One sheet with two rows: the first description is to be checked, the second number was not found.
	private string WriteSheet(IndexHighlight highlight, out IndexLayoutResult layout, string font = "Helvetica")
	{
		string path = Path.Combine(Path.GetTempPath(), $"AutoDIS_test_index_{Guid.NewGuid():N}.pdf");
		_files.Add(path);
		File.WriteAllBytes(path, PdfiumPagesTests.BuildPdf(792.0, 612.0, 0, "1 1 1 rg 0 0 1 1 re f\n"));
		List<DrawingIndexItem> rows = Rows(("CIVIL", 2));
		rows[0].Title = "SITE PLAN (NORTH)";
		rows[0].TitleUncertain = true;
		rows[0].Note = "read by OCR";
		rows[1].DrawingNumber = IndexLayout.NumberNotFound;
		IndexLayoutSettings settings = new IndexLayoutSettings { ScaleToSheet = false, Highlight = highlight, Font = font };
		layout = IndexLayout.Build(rows, new IndexFrame(792.0, 612.0, 36.0, 36.0, 36.0, 36.0, 36.0, null, true), settings, Measure);
		using (PdfDocument document = PdfReader.Open(path, PdfDocumentOpenMode.Modify))
		{
			Dictionary<bool, PdfDictionary> fonts = new Dictionary<bool, PdfDictionary>();
			List<string> linked = new List<string>();
			IndexSheetWriter.Place(document, document.Pages[0], layout.Pages[0], settings, bold => fonts.TryGetValue(bold, out PdfDictionary? font) ? font : fonts[bold] = StandardFont(document, bold), (cell, x, y, width, height) => linked.Add(cell.Text));
			Assert.Equal(new[] { "C-101", IndexLayout.NumberNotFound }, linked);
			document.Save(path);
		}
		return path;
	}

	private static List<PdfDictionary> Annotations(PdfDocument document)
	{
		PdfItem? item = document.Pages[0].Elements["/Annots"];
		PdfArray list = Assert.IsType<PdfArray>(item is PdfReference reference ? reference.Value : item);
		return list.Elements.Select(element => Assert.IsAssignableFrom<PdfDictionary>(element is PdfReference r ? r.Value : element)).ToList();
	}

	[Fact]
	public void EveryCellIsAnUnlockedTextBoxAndTheMarkIsAHighlightOfItsOwn()
	{
		string path = WriteSheet(IndexHighlight.Markup, out IndexLayoutResult layout);
		using PdfDocument document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
		List<PdfDictionary> annotations = Annotations(document);

		List<PdfDictionary> boxes = annotations.Where(a => a.Elements.GetName("/Subtype") == "/FreeText").ToList();
		List<PdfDictionary> marks = annotations.Where(a => a.Elements.GetName("/Subtype") == "/Highlight").ToList();
		Assert.Equal(layout.Pages[0].Count, boxes.Count);
		Assert.Equal(2, marks.Count);
		Assert.All(boxes, box =>
		{
			// Bit 8 (128) is Locked and bit 7 (64) ReadOnly: neither may be set, or the text could not be edited.
			Assert.Equal(4, box.Elements.GetInteger("/F"));
			Assert.False(box.Elements.ContainsKey("/IC"));
			Assert.True(box.Elements.ContainsKey("/AP"));
			Assert.True(box.Elements.ContainsKey("/DA"));
			Assert.True(box.Elements.ContainsKey("/RC"));
			Assert.Equal(IndexSheetWriter.TextSubject, box.Elements.GetString("/Subj"));
		});
		Assert.Contains(boxes, box => box.Elements.GetString("/Contents") == "SITE PLAN (NORTH)");
		Assert.All(marks, mark =>
		{
			Assert.Equal(4, mark.Elements.GetInteger("/F"));
			Assert.Equal(IndexSheetWriter.CheckSubject, mark.Elements.GetString("/Subj"));
			Assert.Equal(8, Assert.IsType<PdfArray>(mark.Elements["/QuadPoints"]).Elements.Count);
			Assert.True(mark.Elements.ContainsKey("/AP"));
		});
		Assert.Contains("read by OCR", marks[0].Elements.GetString("/Contents"));
		Assert.Contains("No drawing number was found", marks[1].Elements.GetString("/Contents"));
		// Each mark comes right after the text box it belongs to, so it lies on top of it.
		int title = annotations.FindIndex(a => a.Elements.GetString("/Contents") == "SITE PLAN (NORTH)");
		Assert.Same(marks[0], annotations[title + 1]);
		Assert.Equal(annotations.Select(a => a.Elements.GetString("/NM")).Distinct().Count(), annotations.Count);
	}

	[Fact]
	public void WithTheFillChoiceTheColourBelongsToTheTextBox()
	{
		string path = WriteSheet(IndexHighlight.Fill, out _);
		using PdfDocument document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
		List<PdfDictionary> annotations = Annotations(document);

		Assert.DoesNotContain(annotations, a => a.Elements.GetName("/Subtype") == "/Highlight");
		Assert.Equal(2, annotations.Count(a => a.Elements.ContainsKey("/IC")));
	}

	[Fact]
	public void WithNoHighlightingNothingIsMarked()
	{
		string path = WriteSheet(IndexHighlight.None, out _);
		using PdfDocument document = PdfReader.Open(path, PdfDocumentOpenMode.Import);
		List<PdfDictionary> annotations = Annotations(document);

		Assert.DoesNotContain(annotations, a => a.Elements.GetName("/Subtype") == "/Highlight" || a.Elements.ContainsKey("/IC"));
	}

	[Fact]
	public void TheSheetDrawsWithTheTextDarkUnderItsHighlight()
	{
		string path = WriteSheet(IndexHighlight.Markup, out IndexLayoutResult layout);
		byte[]? pixels = PdfiumPages.RenderColor(path, 0, 2376, out int width, out int height, out string? problem);
		Assert.True(pixels != null, problem);
		Assert.Equal(2376, width);
		Assert.Equal(1836, height);

		IndexCell marked = layout.Pages[0].First(cell => cell.Kind == IndexCellKind.Description && cell.Flag == IndexFlag.Uncertain);
		IndexCell plain = layout.Pages[0].Last(cell => cell.Kind == IndexCellKind.Description);
		(int orange, int dark, int white) inMarked = Count(pixels!, width, marked, 3.0);
		(int orange, int dark, int white) inPlain = Count(pixels!, width, plain, 3.0);
		Assert.True(inMarked.orange > 200, $"orange pixels: {inMarked.orange}");
		Assert.True(inMarked.dark > 50, $"dark pixels under the highlight: {inMarked.dark}");
		Assert.Equal(0, inPlain.orange);
		Assert.True(inPlain.dark > 50, $"dark pixels in the plain cell: {inPlain.dark}");
		Assert.True(inPlain.white > 200);
	}

	// Pixels of the inked part of a cell by colour: orange (the highlight), dark (lettering), white (paper).
	private static (int orange, int dark, int white) Count(byte[] bgra, int width, IndexCell cell, double scale)
	{
		int orange = 0, dark = 0, white = 0;
		for (int y = (int)(cell.Y * scale) + 1; y < (int)((cell.Y + cell.Height) * scale) - 1; y++)
		{
			for (int x = (int)(cell.X * scale) + 1; x < (int)((cell.X + cell.InkWidth + 2.0) * scale) - 1; x++)
			{
				int i = (y * width + x) * 4;
				int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
				if (r < 90 && g < 90 && b < 90)
				{
					dark++;
				}
				else if (r > 230 && g > 230 && b > 230)
				{
					white++;
				}
				else if (r > 220 && g > 140 && g < 220 && b < 140)
				{
					orange++;
				}
			}
		}
		return (orange, dark, white);
	}
}
