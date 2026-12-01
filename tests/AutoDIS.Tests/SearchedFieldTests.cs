using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace MbrohDrawingIndexCreator.Tests;

// What the outward search finds is nearby text that reads like the field. The rest of the set decides whether it is the field.
// The sheet numbers here follow common conventions (discipline letter and number) rather than any one drawing set.
public sealed class SearchedFieldTests
{
	private static IndexRow Text(string id, string discipline, string title) => new IndexRow { Id = id, Discipline = discipline, Title = title };

	private static List<IndexRow> Analyze(params IndexRow[] rows)
	{
		List<IndexRow> list = rows.ToList();
		OcrVocabulary vocabulary = IndexAnalyzer.CleanReadings(list);
		IndexAnalyzer.Analyze(list, vocabulary);
		return list;
	}

	private static IndexRow[] Series(string letter, string discipline, int from, int to) =>
		Enumerable.Range(from, to - from + 1).Select(n => Text($"{letter}-{n}", discipline, $"PLAN {n}")).ToArray();

	[Fact]
	public void ASearchedSheetNumberThatContinuesTheNumberingIsNotFlagged()
	{
		IndexRow searched = Text("C-105", "CIVIL", "GRADING PLAN");
		searched.IdSearched = true;
		searched.IdCandidates = new List<ReadingCandidate> { new ReadingCandidate("C-105", 80) };

		List<IndexRow> rows = Analyze(Series("C", "CIVIL", 101, 104).Append(searched).Concat(Series("C", "CIVIL", 106, 110)).ToArray());

		Assert.Equal("C-105", rows[4].Id);
		Assert.False(rows[4].IdUncertain);
	}

	[Fact]
	public void OfTheNumbersFoundNearABoxTheOneShapedLikeTheSetsNumbersIsKept()
	{
		// The nearest token to the box was a job number; the sheet number was a little further off.
		IndexRow searched = Text("20417", "CIVIL", "GRADING PLAN");
		searched.IdSearched = true;
		searched.IdCandidates = new List<ReadingCandidate> { new ReadingCandidate("20417", 80), new ReadingCandidate("C-105", 70) };

		List<IndexRow> rows = Analyze(Series("C", "CIVIL", 101, 104).Append(searched).Concat(Series("C", "CIVIL", 106, 110)).ToArray());

		Assert.Equal("C-105", rows[4].Id);
		Assert.False(rows[4].IdUncertain);
	}

	[Fact]
	public void ASearchedSheetNumberThatFitsNothingIsKeptButFlagged()
	{
		IndexRow searched = Text("20417", "CIVIL", "GRADING PLAN");
		searched.IdSearched = true;
		searched.IdCandidates = new List<ReadingCandidate> { new ReadingCandidate("20417", 80) };

		List<IndexRow> rows = Analyze(Series("C", "CIVIL", 101, 104).Append(searched).Concat(Series("C", "CIVIL", 106, 110)).ToArray());

		Assert.Equal("20417", rows[4].Id);
		Assert.True(rows[4].IdUncertain);
		Assert.Contains(rows[4].Reasons, r => r.Contains("away from its template box"));
	}

	[Fact]
	public void ASearchedDisciplineTheSetUsesIsAccepted()
	{
		IndexRow searched = Text("S-203", "STRUCTURAL", "FRAMING PLAN");
		searched.DisciplineSearched = true;

		List<IndexRow> rows = Analyze(Series("S", "STRUCTURAL", 201, 202).Append(searched).Concat(Series("S", "STRUCTURAL", 204, 206)).ToArray());

		Assert.Equal("STRUCTURAL", rows[2].Discipline);
		Assert.False(rows[2].DisciplineUncertain);
	}

	[Fact]
	public void ASearchedDisciplineNoOtherSheetUsesGivesWayToTheSeries()
	{
		// The nearest words to the empty discipline box were the engineer's name.
		IndexRow searched = Text("S-204", "ACME CONSULTING", "FRAMING PLAN");
		searched.DisciplineSearched = true;
		searched.DisciplineCandidates = new List<ReadingCandidate> { new ReadingCandidate("ACME CONSULTING", 80) };

		List<IndexRow> rows = Analyze(Series("S", "STRUCTURAL", 201, 203).Append(searched).Concat(Series("S", "STRUCTURAL", 205, 207)).ToArray());

		Assert.Equal("STRUCTURAL", rows[3].Discipline);
		Assert.True(rows[3].DisciplineUncertain);
	}

	[Fact]
	public void ADisciplineFoundBesideItsBoxOnSheetAfterSheetIsTheSetsOwn()
	{
		// Every sheet keeps its discipline just off the template's box, and it is not one of the usual names.
		IndexRow[] rows = Enumerable.Range(1, 5).Select(n =>
		{
			IndexRow row = Text($"W-{n}", "WATER RECLAMATION", $"PLAN {n}");
			row.DisciplineSearched = true;
			return row;
		}).ToArray();

		List<IndexRow> analyzed = Analyze(rows);

		Assert.All(analyzed, row => Assert.Equal("WATER RECLAMATION", row.Discipline));
		Assert.All(analyzed, row => Assert.False(row.DisciplineUncertain));
	}

	[Fact]
	public void ASearchedTitleIsAlwaysShownForReview()
	{
		IndexRow searched = Text("C-102", "CIVIL", "SITE PLAN");
		searched.TitleSearched = true;

		List<IndexRow> rows = Analyze(Text("C-101", "CIVIL", "GENERAL NOTES"), searched, Text("C-103", "CIVIL", "DETAILS"));

		Assert.Equal("SITE PLAN", rows[1].Title);
		Assert.True(rows[1].TitleUncertain);
	}

	[Fact]
	public void TextTakenFromTheTextLayerIsNeverRewrittenByTheNumbering()
	{
		// A searched number between C-101 and C-103 that reads C-112: flagged, but left as the sheet has it.
		IndexRow searched = Text("C-112", "CIVIL", "SITE PLAN");
		searched.IdSearched = true;
		searched.IdCandidates = new List<ReadingCandidate> { new ReadingCandidate("C-112", 80) };

		List<IndexRow> rows = Analyze(Text("C-101", "CIVIL", "GENERAL NOTES"), searched, Text("C-103", "CIVIL", "DETAILS"), Text("C-104", "CIVIL", "SECTIONS"));

		Assert.Equal("C-112", rows[1].Id);
	}
}
