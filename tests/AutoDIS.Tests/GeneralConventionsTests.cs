using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace MbrohDrawingIndexCreator.Tests;

// Drawing sets number their sheets in many ways (A-101, A101, A1.01, 12345-C-001, S-2-01...). Nothing here may assume one of them: what a
// set's numbers look like is learned from the set, and a doubtful character is settled by what the other sheets show.
public sealed class GeneralConventionsTests
{
	[Theory]
	[InlineData("A-101", "A-", 101, 3)]
	[InlineData("A101", "A", 101, 3)]
	[InlineData("A1.01", "A1.", 1, 2)]
	[InlineData("A-1.01", "A-1.", 1, 2)]
	[InlineData("12345-C-001", "12345-C-", 1, 3)]
	[InlineData("00-G-01", "00-G-", 1, 2)]
	[InlineData("S-2-01", "S-2-", 1, 2)]
	[InlineData("FP-601", "FP-", 601, 3)]
	[InlineData("D-10001", "D-", 10001, 5)]
	[InlineData("101", "", 101, 3)]
	public void ASheetNumberIsASeriesAndARunningNumber(string id, string prefix, int number, int width)
	{
		Assert.True(IdPattern.TryParse(id, out string foundPrefix, out int foundNumber, out int foundWidth));
		Assert.Equal((prefix, number, width), (foundPrefix, foundNumber, foundWidth));
		Assert.Equal(id, IdPattern.Format(foundPrefix, foundNumber, foundWidth));
	}

	[Theory]
	[InlineData("A-101A")]
	[InlineData("07/2014")]
	[InlineData("12345678")]
	[InlineData("COVER")]
	[InlineData("")]
	public void WhatDoesNotEndInARunningNumberIsNotParsed(string id)
	{
		Assert.False(IdPattern.TryParse(id, out _, out _, out _));
	}

	[Theory]
	[InlineData("A-", "A")]
	[InlineData("A", "A")]
	[InlineData("A1.", "A")]
	[InlineData("S-2-", "S")]
	[InlineData("ST-M-", "M")]
	[InlineData("12-S-", "S")]
	[InlineData("WT-", null)]
	[InlineData("12345-", null)]
	public void TheDisciplineLetterOfASeries(string prefix, string? letter)
	{
		Assert.Equal(letter, IdPattern.TailLetter(prefix));
	}

	[Theory]
	[InlineData("A-", "C", "C-")]
	[InlineData("A", "C", "C")]
	[InlineData("A1.", "S", "S1.")]
	[InlineData("ST-M-", "E", "ST-E-")]
	public void TheDisciplineLetterOfASeriesCanBeChanged(string prefix, string letter, string expected)
	{
		Assert.Equal(expected, IdPattern.WithLetter(prefix, letter));
	}

	[Theory]
	[InlineData("RW-5-02", true, "RW-5-02")]
	[InlineData("6-13", true, "6-13")]
	[InlineData("A1-01", true, "A1-01")]
	[InlineData("1-A-01", true, "1-A-01")]
	[InlineData("S5-101", true, "S5-101")]
	[InlineData("A101", false, "A101")]
	[InlineData("A1.01", false, "A1.01")]
	[InlineData("A1.01", true, "A1.01")]
	[InlineData("D10001", true, "D-10001")]
	public void TheSeriesOfASheetNumberIsLeftAsRead(string raw, bool expectHyphen, string expected)
	{
		Assert.Equal(expected, OcrTextCleanup.CleanSheetId(raw, expectHyphen));
	}

	[Fact]
	public void DoubtfulCharactersAreOfferedBothWays()
	{
		Assert.Equal(new[] { "RW-5-02", "RW-S-02" }, OcrTextCleanup.SheetIdReadings("RW-5-02", true));
		Assert.Equal(new[] { "6-13", "G-13" }, OcrTextCleanup.SheetIdReadings("6-13", true));
		Assert.Equal(new[] { "G-16", "G-I6" }, OcrTextCleanup.SheetIdReadings("G-I6", true));
		Assert.Equal(new[] { "A-108", "A-10B" }, OcrTextCleanup.SheetIdReadings("A-10B", true));
		Assert.Equal(new[] { "A1.O5", "A1.05" }, OcrTextCleanup.SheetIdReadings("A1.O5", false));
		Assert.Equal(new[] { "A-101" }, OcrTextCleanup.SheetIdReadings("A-101", true));
		Assert.Contains("G-11", OcrTextCleanup.SheetIdReadings("G-//", true));
		Assert.Contains("G-11", OcrTextCleanup.SheetIdReadings("G-/l", true));
		Assert.DoesNotContain("A-111", OcrTextCleanup.SheetIdReadings("A-1/A", true));
		Assert.Empty(OcrTextCleanup.SheetIdReadings(" | ", true).Where(id => id.Length > 0));
	}

	private static IndexRow Text(string id, string discipline, string title) => new IndexRow { Id = id, Discipline = discipline, Title = title };

	private static IndexRow Read(string id, double confidence, string discipline, string title) => new IndexRow
	{
		Id = id, IdOcr = true, IdConfidence = confidence, Discipline = discipline, DisciplineOcr = true, DisciplineConfidence = 95, Title = title, TitleOcr = true, TitleConfidence = 95
	};

	// As the program does it: the readings are cleaned, then the set is analysed.
	private static List<IndexRow> Run(IEnumerable<IndexRow> rows)
	{
		List<IndexRow> list = rows.ToList();
		OcrVocabulary vocabulary = IndexAnalyzer.CleanReadings(list);
		IndexAnalyzer.Analyze(list, vocabulary);
		return list;
	}

	[Fact]
	public void ASeriesWithADigitInItIsNotTurnedIntoLetters()
	{
		// Building A, level 1: "A1-01", "A1-02"... Sheet 5 has no text layer and is read correctly; it must stay as read.
		List<IndexRow> rows = Enumerable.Range(1, 10).Select(n => n == 5
			? Read("A1-05", 91, "ARCHITECTURAL", "FLOOR PLAN - AREA E")
			: Text($"A1-{n:00}", "ARCHITECTURAL", $"FLOOR PLAN - AREA {(char)('A' + n - 1)}")).ToList();

		List<IndexRow> result = Run(rows);

		Assert.Equal("A1-05", result[4].Id);
		Assert.False(result[4].IdUncertain);
	}

	[Fact]
	public void ADigitReadForALetterOfTheSeriesIsSettledByTheOtherSheets()
	{
		List<IndexRow> rows = Enumerable.Range(1, 10).Select(n => n == 4
			? Read("RW-5-04", 88, "STRUCTURAL", "FOUNDATION PLAN - AREA D")
			: Text($"RW-S-{n:00}", "STRUCTURAL", $"FOUNDATION PLAN - AREA {(char)('A' + n - 1)}")).ToList();

		List<IndexRow> result = Run(rows);

		Assert.Equal("RW-S-04", result[3].Id);
	}

	[Fact]
	public void ALetterAndADigitThatLookAlikeAreSettledByTheShapesOfTheSet()
	{
		// In many drawing fonts O and 0 are one shape. Every sheet of the OZ-A series is read "0Z-A-..": the misreading repeats, but the
		// set's numbers start with two letters, so it is the letter.
		List<IndexRow> rows = new List<IndexRow>();
		for (int n = 1; n <= 12; n++)
		{
			rows.Add(Text($"OZ-M-{n:00}", "MECHANICAL", $"PIPING PLAN - AREA {n}"));
		}
		for (int n = 1; n <= 6; n++)
		{
			rows.Add(Read($"0Z-A-{n:00}", 90, "ARCHITECTURAL", $"BUILDING ELEVATIONS - SHEET {n}"));
		}
		Assert.Equal(Enumerable.Range(1, 6).Select(n => $"OZ-A-{n:00}"), Run(rows).Skip(12).Select(row => row.Id));

		// The other way round: the set's numbers start with a number, and one sheet has a letter read for its zero.
		rows = new List<IndexRow>();
		for (int n = 1; n <= 12; n++)
		{
			rows.Add(n == 7 ? Read("1O-M-07", 90, "MECHANICAL", "PIPING PLAN - AREA 7") : Text($"10-M-{n:00}", "MECHANICAL", $"PIPING PLAN - AREA {n}"));
		}
		Assert.Equal("10-M-07", Run(rows)[6].Id);
	}

	[Fact]
	public void ASetReadEntirelyByOcrKeepsItsOwnWayOfWritingNumbers()
	{
		// No hyphens anywhere: none may be put in.
		List<IndexRow> plain = Run(Enumerable.Range(1, 10).Select(n => Read($"A{100 + n}", 95, "ARCHITECTURAL", $"FLOOR PLAN - LEVEL {n}")));
		Assert.Equal(Enumerable.Range(1, 10).Select(n => $"A{100 + n}"), plain.Select(row => row.Id));

		// Points between the parts, and one sheet with the letter O read for a zero.
		List<IndexRow> dotted = Run(Enumerable.Range(1, 10).Select(n => Read(n == 5 ? "A1.O5" : $"A1.{n:00}", n == 5 ? 62 : 95, "ARCHITECTURAL", $"FLOOR PLAN - LEVEL {n}")));
		Assert.Equal(Enumerable.Range(1, 10).Select(n => $"A1.{n:00}"), dotted.Select(row => row.Id));

		// Hyphens on most sheets, lost on one: that one gets its hyphen back.
		List<IndexRow> hyphenated = Run(Enumerable.Range(1, 10).Select(n => Read(n == 3 ? "M103" : $"M-{100 + n}", 95, "MECHANICAL", $"PIPING PLAN - LEVEL {n}")));
		Assert.Equal(Enumerable.Range(1, 10).Select(n => $"M-{100 + n}"), hyphenated.Select(row => row.Id));
	}

	[Fact]
	public void ADisciplineIsFilledInFromTheLetterOfADottedSeries()
	{
		List<IndexRow> rows = new List<IndexRow>();
		for (int n = 1; n <= 6; n++)
		{
			rows.Add(Text($"A1.{n:00}", "ARCHITECTURAL", $"FLOOR PLAN - LEVEL {n}"));
		}
		for (int n = 1; n <= 6; n++)
		{
			rows.Add(n == 3 ? Read("S1.03", 93, "", "FRAMING PLAN - LEVEL 3") : Text($"S1.{n:00}", "STRUCTURAL", $"FRAMING PLAN - LEVEL {n}"));
		}

		List<IndexRow> result = Run(rows);

		Assert.Equal("STRUCTURAL", result[8].Discipline);
	}
}