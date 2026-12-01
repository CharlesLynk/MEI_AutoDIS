using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace MbrohDrawingIndexCreator.Tests;

// The text layer: characters -> words -> lines, and finding a field's text at and around its template box, for level and upright lettering.
public sealed class TextFieldFinderTests
{
	// Characters of a string as a PDF would report them. (x, y) is where the lettering starts: its bottom-left corner for level
	// lettering (quadrant 0), its bottom-right corner for lettering that reads from the bottom up (quadrant 90).
	internal static List<TextGlyph> Glyphs(string text, double x, double y, double size = 10.0, int quadrant = 0)
	{
		List<TextGlyph> glyphs = new List<TextGlyph>();
		double advance = 0.65 * size, width = 0.6 * size, height = 0.7 * size;
		bool pending = true;
		for (int i = 0; i < text.Length; i++)
		{
			if (text[i] == ' ')
			{
				pending = true;
				continue;
			}
			double along = i * advance;
			TextGlyph glyph = quadrant switch
			{
				90 => new TextGlyph(text[i], (float)(x - height), (float)(y + along), (float)x, (float)(y + along + width), 90f, pending),
				270 => new TextGlyph(text[i], (float)x, (float)(y - along - width), (float)(x + height), (float)(y - along), 270f, pending),
				_ => new TextGlyph(text[i], (float)(x + along), (float)y, (float)(x + along + width), (float)(y + height), 0f, pending)
			};
			glyphs.Add(glyph);
			pending = false;
		}
		return glyphs;
	}

	private static List<TextWord> Words(params List<TextGlyph>[] runs) => TextLayer.Words(runs.SelectMany(r => r).ToList());

	[Fact]
	public void CharactersBecomeWordsAtSpaces()
	{
		List<TextWord> words = Words(Glyphs("SITE PLAN II", 100, 50));

		Assert.Equal(new[] { "SITE", "PLAN", "II" }, words.Select(w => w.Text));
		Assert.All(words, w => Assert.Equal(0, w.Quadrant));
	}

	[Fact]
	public void ALetterStruckTwiceForBoldIsOneLetter()
	{
		List<TextGlyph> glyphs = Glyphs("AB", 100, 50);
		glyphs.Insert(1, glyphs[0] with { Left = glyphs[0].Left + 0.3f, Right = glyphs[0].Right + 0.3f, Break = false });

		Assert.Equal("AB", Assert.Single(TextLayer.Words(glyphs)).Text);
	}

	[Fact]
	public void UprightLetteringReadsFromTheBottomUpAndItsFirstLineIsTheLeftOne()
	{
		// Two lines of a title in a title block along the right edge of the sheet: the first line is the left one.
		List<TextWord> words = Words(Glyphs("PUMP STATION", 500, 100, 10, 90), Glyphs("FLOOR PLAN", 515, 100, 10, 90));

		Assert.All(words, w => Assert.Equal(90, w.Quadrant));
		Assert.Equal(new[] { "PUMP STATION", "FLOOR PLAN" }, TextLayer.Lines(words).Select(l => l.Text));
	}

	[Fact]
	public void TextInsideTheBoxIsTakenAsItIs()
	{
		List<TextWord> words = Words(Glyphs("GENERAL NOTES", 100, 56), Glyphs("AND LEGEND", 100, 42), Glyphs("SCALE", 100, 10));

		TextFind title = TextFieldFinder.InBox(words, new FieldRect(95, 38, 300, 70), OcrFieldKind.Title);

		Assert.Equal("GENERAL NOTES AND LEGEND", title.Text);
		Assert.False(title.Searched);
		Assert.Equal(0, title.Quadrant);
	}

	[Fact]
	public void UprightTextInsideAnUprightBoxIsReadInItsOwnDirection()
	{
		List<TextWord> words = Words(Glyphs("PUMP STATION", 500, 100, 10, 90), Glyphs("FLOOR PLAN", 515, 100, 10, 90));

		TextFind title = TextFieldFinder.InBox(words, new FieldRect(488, 95, 520, 300), OcrFieldKind.Title);

		Assert.Equal("PUMP STATION FLOOR PLAN", title.Text);
		Assert.Equal(90, title.Quadrant);
	}

	[Fact]
	public void ACaptionInsideTheBoxIsNotTheField()
	{
		List<TextWord> words = Words(Glyphs("DWG NO.", 100, 62, 5), Glyphs("C-101", 100, 44, 14));

		Assert.Equal("C-101", TextFieldFinder.InBox(words, new FieldRect(95, 40, 200, 70), OcrFieldKind.SheetId).Text);
	}

	[Fact]
	public void OfSeveralWordsInASheetNumberBoxTheOneThatReadsLikeASheetNumberWins()
	{
		List<TextWord> words = Words(Glyphs("3 OF 20", 100, 62, 5), Glyphs("12345", 100, 52, 6), Glyphs("M-201", 100, 40, 14));

		Assert.Equal("M-201", TextFieldFinder.InBox(words, new FieldRect(95, 36, 200, 72), OcrFieldKind.SheetId).Text);
	}

	[Fact]
	public void ASheetNumberWrittenWithSpacesIsPutTogether()
	{
		List<TextWord> words = Words(Glyphs("S - 201", 100, 44, 14));

		Assert.Equal("S-201", TextFieldFinder.InBox(words, new FieldRect(95, 40, 220, 60), OcrFieldKind.SheetId).Text);
	}

	[Fact]
	public void SheetNumbersPrintedOverEachOtherAreLeftForOcr()
	{
		List<TextWord> words = Words(Glyphs("C-101", 100, 44, 14), Glyphs("C-102", 103, 45, 14));

		Assert.Equal(string.Empty, TextFieldFinder.InBox(words, new FieldRect(95, 40, 220, 60), OcrFieldKind.SheetId).Text);
	}

	[Fact]
	public void TheSearchFindsASheetNumberThatSitsOutsideItsBox()
	{
		// The sheet keeps its number a cell lower than the template expects; a date and a caption are nearer.
		List<TextWord> words = Words(Glyphs("DATE", 100, 46, 5), Glyphs("05/12/2019", 130, 46, 5), Glyphs("SHEET NO.", 100, 30, 5), Glyphs("E-301", 105, 12, 14));
		FieldRect box = new FieldRect(95, 40, 200, 60);

		Assert.False(TextFieldFinder.InBox(words, box, OcrFieldKind.SheetId).Found);
		TextFind found = TextFieldFinder.Search(words, box, TextFieldFinder.SearchWindow(box, 2448, 1584), OcrFieldKind.SheetId, new HashSet<TextWord>(), Array.Empty<FieldRect>());

		Assert.Equal("E-301", found.Text);
		Assert.True(found.Searched);
		Assert.True(found.Distance > 0.0);
	}

	[Fact]
	public void TheSearchPrefersLettersAndDigitsOverABareNumberThatIsNearer()
	{
		List<TextWord> words = Words(Glyphs("20", 110, 30, 6), Glyphs("A-501", 105, 8, 14));
		FieldRect box = new FieldRect(95, 40, 200, 60);

		TextFind found = TextFieldFinder.Search(words, box, TextFieldFinder.SearchWindow(box, 2448, 1584), OcrFieldKind.SheetId, new HashSet<TextWord>(), Array.Empty<FieldRect>());

		Assert.Equal("A-501", found.Text);
		Assert.Contains(found.Alternatives, a => a.Text == "20");
	}

	[Fact]
	public void TheSearchFindsADisciplineAndLeavesCaptionsAlone()
	{
		List<TextWord> words = Words(Glyphs("DISCIPLINE", 300, 86, 5), Glyphs("STRUCTURAL", 300, 96, 9), Glyphs("DRAWN BY", 300, 110, 5));
		FieldRect box = new FieldRect(295, 60, 500, 76);

		TextFind found = TextFieldFinder.Search(words, box, TextFieldFinder.SearchWindow(box, 2448, 1584), OcrFieldKind.Discipline, new HashSet<TextWord>(), Array.Empty<FieldRect>());

		Assert.Equal("STRUCTURAL", found.Text);
	}

	[Fact]
	public void TheSearchTakesTheWholeBlockOfATitle()
	{
		List<TextWord> words = Words(
			Glyphs("SHEET TITLE", 300, 140, 5),
			Glyphs("FILTER BUILDING", 300, 120, 10), Glyphs("FOUNDATION PLAN", 300, 106, 10), Glyphs("AND DETAILS", 300, 92, 10),
			Glyphs("SCALE", 300, 76, 5));
		FieldRect box = new FieldRect(295, 40, 520, 70);

		TextFind found = TextFieldFinder.Search(words, box, TextFieldFinder.SearchWindow(box, 2448, 1584), OcrFieldKind.Title, new HashSet<TextWord>(), Array.Empty<FieldRect>());

		Assert.Equal("FILTER BUILDING FOUNDATION PLAN AND DETAILS", found.Text);
	}

	[Fact]
	public void TheSearchWorksOnUprightLettering()
	{
		List<TextWord> words = Words(Glyphs("DWG NO.", 2390, 40, 5, 90), Glyphs("P-104", 2420, 40, 14, 90));
		FieldRect box = new FieldRect(2330, 30, 2360, 140);

		TextFind found = TextFieldFinder.Search(words, box, TextFieldFinder.SearchWindow(box, 2448, 1584), OcrFieldKind.SheetId, new HashSet<TextWord>(), Array.Empty<FieldRect>());

		Assert.Equal("P-104", found.Text);
		Assert.Equal(90, found.Quadrant);
	}

	[Fact]
	public void WordsAnotherFieldUsesAreNotFoundAgain()
	{
		List<TextWord> words = Words(Glyphs("CIVIL", 300, 96, 9));
		FieldRect box = new FieldRect(295, 60, 500, 76);

		TextFind found = TextFieldFinder.Search(words, box, TextFieldFinder.SearchWindow(box, 2448, 1584), OcrFieldKind.Discipline, new HashSet<TextWord>(words), Array.Empty<FieldRect>());

		Assert.False(found.Found);
	}

	[Theory]
	[InlineData("DWG NO.", true)]
	[InlineData("SHEET TITLE:", true)]
	[InlineData("DRAWN BY", true)]
	[InlineData("SHEET 3 OF 20", true)]
	[InlineData("PROJECT NUMBER", true)]
	[InlineData("C-101", false)]
	[InlineData("SITE PLAN", false)]
	[InlineData("TITLE SHEET", false)]
	[InlineData("DRAWING INDEX", false)]
	[InlineData("GENERAL", false)]
	public void CaptionsAreToldFromFieldText(string text, bool caption)
	{
		Assert.Equal(caption, TitleBlockTerms.IsCaption(text));
	}

	[Theory]
	[InlineData("05/12/2019", true)]
	[InlineData("JAN 2020", true)]
	[InlineData("1\"=20'", true)]
	[InlineData("NTS", true)]
	[InlineData("1:100", true)]
	[InlineData("10-20-001", false)]
	[InlineData("A-101", false)]
	[InlineData("M1.01", false)]
	public void DatesAndScalesAreToldFromSheetNumbers(string text, bool dateOrScale)
	{
		Assert.Equal(dateOrScale, TitleBlockTerms.IsDateOrScale(text));
	}

	[Fact]
	public void ALabelReadTogetherWithItsValueIsStripped()
	{
		Assert.Equal("C-101", TitleBlockTerms.StripCaptions("DWG NO. C-101"));
		Assert.Equal("MECHANICAL", TitleBlockTerms.StripCaptions("DISCIPLINE: MECHANICAL"));
		Assert.Equal("SITE PLAN", TitleBlockTerms.StripCaptions("SITE PLAN"));
	}
}
