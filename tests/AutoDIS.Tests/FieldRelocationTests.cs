using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xunit;

namespace MbrohDrawingIndexCreator.Tests;

// Fields that are not where the template expects them: found out from the set as a whole, located on a sample of sheets, and read
// again there. Made-up sets with common numbering conventions; nothing here is taken from one real drawing set.
public sealed class FieldRelocationTests
{
	private static SheetReading Sheet(string id, string discipline, string title) => new SheetReading { Id = id, Discipline = discipline, Title = title, PageWidth = 2448, PageHeight = 1584 };

	private static FieldCandidate Line(string text, double across, double along = 4.0, double height = 8.0, int quadrant = 0) =>
		new FieldCandidate(text, 95.0, along, across, text.Length * 0.65 * height, height, quadrant, false);

	[Fact]
	public void ANumberPrintedOnSheetAfterSheetIsNotASheetNumber()
	{
		SheetReading?[] readings = Enumerable.Range(1, 12).Select(n => (SheetReading?)Sheet(n <= 9 ? "20417" : $"A-10{n}", "ARCHITECTURAL", $"FLOOR PLAN {n}")).ToArray();

		bool[] suspects = FieldRelocation.Suspects(OcrFieldKind.SheetId, readings);

		Assert.Equal(9, suspects.Count(s => s));
		Assert.False(suspects[10]);
	}

	[Fact]
	public void AFirmsNameIsNotADisciplineAndTheProjectsNameIsNotATitle()
	{
		SheetReading?[] readings = Enumerable.Range(1, 10).Select(n => (SheetReading?)Sheet($"S-{200 + n}", n <= 5 ? "SMITH & JONES ENGINEERS INC" : "STRUCTURAL", n <= 6 ? "RIVERSIDE PUMP STATION UPGRADE" : $"FRAMING PLAN {n}")).ToArray();

		Assert.Equal(5, FieldRelocation.Suspects(OcrFieldKind.Discipline, readings).Count(s => s));
		Assert.Equal(6, FieldRelocation.Suspects(OcrFieldKind.Title, readings).Count(s => s));
		Assert.Equal(0, FieldRelocation.Suspects(OcrFieldKind.SheetId, readings).Count(s => s));
	}

	[Fact]
	public void ASetReadWhereItsFieldsAreHasNoSuspects()
	{
		SheetReading?[] readings = Enumerable.Range(1, 30).Select(n => (SheetReading?)Sheet($"M{n / 10 + 1}.{n % 10:00}", "MECHANICAL", n % 7 == 0 ? "DETAILS" : $"LEVEL {n} HVAC PLAN")).ToArray();

		foreach (OcrFieldKind kind in new[] { OcrFieldKind.SheetId, OcrFieldKind.Discipline, OcrFieldKind.Title })
		{
			Assert.True(FieldRelocation.Suspects(kind, readings).Count(s => s) <= 4, kind.ToString());
		}
	}

	[Fact]
	public void TheSheetNumberIsWhereTextDiffersFromSheetToSheet()
	{
		// At the template's box every sheet prints the job number; the sheet numbers are 24 pt lower.
		List<IReadOnlyList<FieldCandidate>> samples = Enumerable.Range(1, 8).Select(n => (IReadOnlyList<FieldCandidate>)new List<FieldCandidate>
		{
			Line("20417", 0.0, 6, 6), Line("DWG NO.", -12.0, 2, 4), Line($"E-{300 + n}", -24.0, 5, 12), Line("05/12/2019", 14.0, 3, 5)
		}).ToList();

		FieldPlacement? placement = FieldRelocation.Locate(OcrFieldKind.SheetId, samples, 64.0, 18.0);

		Assert.NotNull(placement);
		Assert.Equal(8, placement!.Support);
		Assert.InRange((placement.AcrossLow + placement.AcrossHigh) / 2.0, -25.0, -23.0);
		FieldRect moved = placement.Apply(new FieldRect(1937, 65, 2001, 83));
		Assert.InRange(moved.Y1, 40.0, 42.0);
		Assert.InRange(moved.Y2, 58.0, 60.0);
		Assert.Equal((1937.0, 2001.0), (moved.X1, moved.X2));
	}

	[Fact]
	public void ABoxMovesAlongTheLineOnlyAsFarAsItMust()
	{
		// The numbers start 30 pt before the box's start and would fit in it.
		List<IReadOnlyList<FieldCandidate>> samples = Enumerable.Range(1, 6).Select(n => (IReadOnlyList<FieldCandidate>)new List<FieldCandidate> { Line($"C-{100 + n}", 0.0, -30.0, 12) }).ToList();

		FieldPlacement? placement = FieldRelocation.Locate(OcrFieldKind.SheetId, samples, 64.0, 18.0);

		Assert.InRange(placement!.AlongStart, -38.0, -30.0);
		Assert.InRange(placement.AlongEnd - placement.AlongStart, 63.9, 64.1);
		Assert.True(FieldRelocation.Moves(placement, 64.0, 18.0));
	}

	[Fact]
	public void ATitleBoxTakesInTheWholeBlockOfLines()
	{
		// Titles of one to three lines, 40 pt above the box; a caption and the firm's name are not part of them.
		List<IReadOnlyList<FieldCandidate>> samples = Enumerable.Range(1, 8).Select(n =>
		{
			List<FieldCandidate> lines = new List<FieldCandidate> { Line("SHEET TITLE", 80.0, 0, 4), Line("ACME CONSULTING ENGINEERS INC", -30.0, 0, 6), Line($"BUILDING {n} FLOOR PLAN", 64.0, 2, 9) };
			if (n % 2 == 0)
			{
				lines.Add(Line($"AND SECTION {n}", 51.0, 2, 9));
			}
			if (n % 4 == 0)
			{
				lines.Add(Line("NORTH WING", 38.0, 2, 9));
			}
			return (IReadOnlyList<FieldCandidate>)lines;
		}).ToList();

		FieldPlacement? placement = FieldRelocation.Locate(OcrFieldKind.Title, samples, 380.0, 50.0);

		Assert.NotNull(placement);
		Assert.True(placement!.AcrossHigh >= 68.0 && placement.AcrossHigh <= 78.0, $"top {placement.AcrossHigh}");
		Assert.True(placement.AcrossLow <= 34.0 && placement.AcrossLow >= 24.0, $"bottom {placement.AcrossLow}");
	}

	[Fact]
	public void NoPlaceStandsOutWhenNothingFieldLikeIsAround()
	{
		List<IReadOnlyList<FieldCandidate>> samples = Enumerable.Range(1, 6).Select(n => (IReadOnlyList<FieldCandidate>)new List<FieldCandidate> { Line("DWG NO.", 10.0), Line("SCALE", -10.0), Line("NTS", -20.0) }).ToList();

		Assert.Null(FieldRelocation.Locate(OcrFieldKind.SheetId, samples, 64.0, 18.0));
	}

	[Fact]
	public void AMovedBoxOfUprightLetteringMovesInThePagesOwnDirections()
	{
		// Lettering that reads from the bottom up: "along" is up the page, "across" (up from the letters' feet) is to the left.
		FieldPlacement placement = new FieldPlacement(OcrFieldKind.SheetId, 90, 10.0, 80.0, -3.0, 15.0, 5, 5);

		FieldRect moved = placement.Apply(new FieldRect(2380, 100, 2400, 170));

		Assert.Equal((2375.0, 110.0, 2393.0, 180.0), (moved.X1, moved.Y1, moved.X2, moved.Y2));
	}

	// A set whose sheet numbers (and, when the whole title block is off, the other fields) sit 24 pt below the template's boxes.
	private sealed class FakeWorker : IRelocationWorker
	{
		internal static int Reads;
		private readonly TemplateFields _original;
		private readonly bool _wholeBlockIsOff;

		internal FakeWorker(TemplateFields original, bool wholeBlockIsOff)
		{
			_original = original;
			_wholeBlockIsOff = wholeBlockIsOff;
		}

		public List<FieldCandidate> Candidates(int sheet, OcrFieldKind kind, TemplateFields template) => kind switch
		{
			OcrFieldKind.SheetId => new List<FieldCandidate> { Line("20417", 0.0, 6, 6), Line($"C-{101 + sheet}", -24.0, 5, 12) },
			OcrFieldKind.Discipline => new List<FieldCandidate> { Line("CIVIL", _wholeBlockIsOff ? -24.0 : 0.0, 4, 8) },
			_ => new List<FieldCandidate> { Line($"GRADING PLAN AREA {sheet + 1}", _wholeBlockIsOff ? -24.0 : 0.0, 4, 10) }
		};

		public SheetReading? Read(int sheet, TemplateFields template)
		{
			Interlocked.Increment(ref Reads);
			bool idBoxMoved = Math.Abs(template.Id.Y1 - (_original.Id.Y1 - 24.0)) < 2.0;
			bool titleBoxMoved = Math.Abs(template.Title.Y1 - (_original.Title.Y1 - 24.0)) < 2.0;
			return Sheet(idBoxMoved ? $"C-{101 + sheet}" : "20417", "CIVIL", !_wholeBlockIsOff || titleBoxMoved ? $"GRADING PLAN AREA {sheet + 1}" : "GRADING PLAN");
		}

		public void SearchAround(int sheet, TemplateFields template, SheetReading reading)
		{
		}

		public void Dispose()
		{
		}
	}

	private static readonly TemplateFields Template = new TemplateFields
	{
		Id = new FieldRect(1937, 65, 2001, 83), Discipline = new FieldRect(2024, 258, 2413, 275), Title = new FieldRect(2024, 208, 2413, 258), PageWidth = 2448, PageHeight = 1584
	};

	[Fact]
	public void ABoxThatIsOffIsFoundAndTheSheetsAreReadAgainThere()
	{
		SheetReading?[] readings = Enumerable.Range(0, 20).Select(n => (SheetReading?)Sheet("20417", "CIVIL", $"GRADING PLAN AREA {n + 1}")).ToArray();

		List<string> notes = FieldRelocation.Run(readings, Template, () => new FakeWorker(Template, false), 2, CancellationToken.None, out TemplateFields? moved);

		Assert.NotNull(moved);
		Assert.InRange(moved!.Id.Y1, 40.0, 42.0);
		// The other boxes hold their fields where they are, so they stay.
		Assert.Equal(Template.Discipline, moved.Discipline);
		Assert.Equal(Template.Title, moved.Title);
		Assert.Equal(Enumerable.Range(0, 20).Select(n => $"C-{101 + n}"), readings.Select(r => r!.Id));
		Assert.All(readings, r => Assert.True(r!.Relocated));
		Assert.Contains(notes, n => n.Contains("sheet number") && n.Contains("24 pt lower"));
	}

	[Fact]
	public void TheOtherBoxesFollowWhenTheLetteringAroundThemAgrees()
	{
		// Only the sheet numbers give the template away (the same job number everywhere); the titles read plausibly but short.
		SheetReading?[] readings = Enumerable.Range(0, 20).Select(n => (SheetReading?)Sheet("20417", "CIVIL", $"GRADING PLAN {n}")).ToArray();

		FieldRelocation.Run(readings, Template, () => new FakeWorker(Template, true), 2, CancellationToken.None, out TemplateFields? moved);

		Assert.InRange(moved!.Title.Y1, Template.Title.Y1 - 25.0, Template.Title.Y1 - 23.0);
		Assert.InRange(moved.Discipline.Y1, Template.Discipline.Y1 - 25.0, Template.Discipline.Y1 - 23.0);
		Assert.Equal((moved.Title.Width, moved.Title.Height), (Template.Title.Width, Template.Title.Height));
		Assert.Equal(Enumerable.Range(0, 20).Select(n => $"GRADING PLAN AREA {n + 1}"), readings.Select(r => r!.Title));
	}

	[Fact]
	public void ASetReadCorrectlyIsLeftAlone()
	{
		SheetReading?[] readings = Enumerable.Range(0, 20).Select(n => (SheetReading?)Sheet($"C-{101 + n}", "CIVIL", $"GRADING PLAN AREA {n + 1}")).ToArray();
		FakeWorker.Reads = 0;

		List<string> notes = FieldRelocation.Run(readings, Template, () => new FakeWorker(Template, false), 2, CancellationToken.None, out TemplateFields? moved);

		Assert.Empty(notes);
		Assert.Null(moved);
		Assert.Equal(0, FakeWorker.Reads);
	}

	[Fact]
	public void OnlyTheSheetsInDoubtAreReadAgainWhenMostOfTheSetIsFine()
	{
		// Five sheets of another firm's title block inside a set of thirty.
		SheetReading?[] readings = Enumerable.Range(0, 30).Select(n => (SheetReading?)Sheet(n >= 10 && n < 15 ? "20417" : $"C-{101 + n}", "CIVIL", $"GRADING PLAN AREA {n + 1}")).ToArray();
		FakeWorker.Reads = 0;

		FieldRelocation.Run(readings, Template, () => new FakeWorker(Template, false), 1, CancellationToken.None, out _);

		Assert.Equal(5, FakeWorker.Reads);
		Assert.Equal(Enumerable.Range(0, 30).Select(n => $"C-{101 + n}"), readings.Select(r => r!.Id));
		Assert.Equal(5, readings.Count(r => r!.Relocated));
	}
}
