using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace MbrohDrawingIndexCreator.Tests;

public sealed class OcrLayoutTests
{
	// A white picture with filled dark rectangles (x, y, width, height).
	private static GrayImage Picture(int width, int height, params (int x, int y, int w, int h)[] marks)
	{
		GrayImage image = new GrayImage(width, height);
		foreach ((int x, int y, int w, int h) in marks)
		{
			for (int row = y; row < y + h; row++)
			{
				for (int column = x; column < x + w; column++)
				{
					image.Pixels[row * width + column] = 0;
				}
			}
		}
		return image;
	}

	// "Letters" 12 wide and 20 tall, 6 apart, starting at (x, y).
	private static IEnumerable<(int x, int y, int w, int h)> Word(int x, int y, int letters) => Enumerable.Range(0, letters).Select(i => (x + i * 18, y, 12, 20));

	private static void Paste(GrayImage canvas, GrayImage piece, int x, int y)
	{
		for (int row = 0; row < piece.Height; row++)
		{
			for (int column = 0; column < piece.Width; column++)
			{
				int target = (y + row) * canvas.Width + x + column;
				canvas.Pixels[target] = Math.Min(canvas.Pixels[target], piece.Pixels[row * piece.Width + column]);
			}
		}
	}

	[Fact]
	public void LinesAreFoundInsideAFrameAndTheFrameIsNot()
	{
		List<(int, int, int, int)> marks = new List<(int, int, int, int)> { (5, 5, 390, 3), (5, 150, 390, 3), (5, 5, 3, 148), (392, 5, 3, 148) };
		marks.AddRange(Word(40, 30, 8));
		marks.AddRange(Word(60, 90, 5));

		TextLayout layout = TextLayout.Find(Picture(400, 160, marks.ToArray()));

		Assert.Equal(2, layout.Lines.Count);
		Assert.Equal((40, 30, 8), (layout.Lines[0].X0, layout.Lines[0].Y0, layout.Lines[0].Letters));
		Assert.Equal((60, 90, 5), (layout.Lines[1].X0, layout.Lines[1].Y0, layout.Lines[1].Letters));
		Assert.All(layout.Lines, line => Assert.False(line.CutByEdge));
		Assert.All(layout.Lines, line => Assert.Equal(20, line.LetterHeight));
	}

	[Fact]
	public void AStrokeThatCrossesARuleIsNotCutInTwo()
	{
		// The third letter is a wide bar that an upright rule runs through.
		List<(int, int, int, int)> marks = new List<(int, int, int, int)>(Word(40, 60, 2)) { (76, 60, 40, 20), (95, 0, 3, 160) };
		marks.AddRange(Word(122, 60, 2));

		TextLayout layout = TextLayout.Find(Picture(300, 160, marks.ToArray()));

		TextLine line = Assert.Single(layout.Lines);
		Assert.Equal((40, 151, 5), (line.X0, line.X1, line.Letters));
	}

	[Fact]
	public void LetteringEitherSideOfARuleIsTwoLines()
	{
		// Two cells of a title block side by side: the rule between them keeps their words apart though they are close.
		List<(int, int, int, int)> marks = new List<(int, int, int, int)>(Word(20, 60, 4)) { (98, 0, 3, 160) };
		marks.AddRange(Word(108, 60, 4));

		TextLayout layout = TextLayout.Find(Picture(300, 160, marks.ToArray()));

		Assert.Equal(2, layout.Lines.Count);
		Assert.Equal(new[] { 20, 108 }, layout.Lines.Select(l => l.X0).ToArray());
	}

	[Fact]
	public void HyphensAndQuotationMarksBelongToTheirLine()
	{
		// G - 1 0 1 with a hyphen, then a letter in quotation marks (two ticks each side, level with the top of the letters).
		List<(int, int, int, int)> marks = new List<(int, int, int, int)> { (40, 60, 12, 20), (56, 68, 6, 3), (66, 60, 12, 20), (84, 60, 12, 20) };
		marks.AddRange(new[] { (120, 60, 2, 7), (124, 60, 2, 7), (130, 60, 12, 20), (146, 60, 2, 7), (150, 60, 2, 7) });

		TextLayout layout = TextLayout.Find(Picture(300, 160, marks.ToArray()));

		TextLine line = Assert.Single(layout.Lines);
		Assert.Equal(4, line.Letters);
		Assert.Equal(9, line.Blobs.Count);
		Assert.Equal((40, 151), (line.X0, line.X1));
	}

	[Fact]
	public void ALineRunningOffThePictureIsMarkedAndItsPictureHoldsOnlyItsOwnInk()
	{
		List<(int, int, int, int)> marks = new List<(int, int, int, int)>(Word(40, 0, 6));
		marks.AddRange(Word(40, 26, 6));

		TextLayout layout = TextLayout.Find(Picture(300, 120, marks.ToArray()));

		Assert.Equal(2, layout.Lines.Count);
		Assert.True(layout.Lines[0].CutAbove);
		Assert.False(layout.Lines[1].CutByEdge);
		GrayImage cut = layout.Cut(layout.Lines[1]);
		Assert.Equal(6 * 12 * 20, cut.Pixels.Count(p => p == 0));
		Assert.True(cut.Height >= 20 + 12);
	}

	[Fact]
	public void ABlankPictureHasNoLines()
	{
		Assert.Empty(TextLayout.Find(Picture(200, 80)).Lines);
	}

	[Fact]
	public void TheLineReaderLoadsAndReadsALine()
	{
		using OcrEngineSet? engines = OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out string? reason);

		Assert.NotNull(engines);
		Assert.Null(reason);
		Assert.False(engines!.Engine.ReadsBlocks);
		(string text, double confidence) = engines.Engine.Read(OcrSelfTest.DrawLine(OcrSelfTest.Sample), false);
		Assert.Equal(OcrSelfTest.Sample, text);
		Assert.True(confidence > 80);
	}

	[Fact]
	public void WithoutTheLineModelTheFirstPassFallsBackToTesseractAndSaysWhy()
	{
		using OcrEngineSet? engines = OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, Path.Combine(Path.GetTempPath(), "no-such-model.onnx"), out string? reason);

		Assert.NotNull(engines);
		Assert.True(engines!.Engine.ReadsBlocks);
		Assert.Contains("line-reading model", reason);
		Assert.Equal(reason, engines.Message);
	}

	[Fact]
	public void ASheetNumberDrawnAwayFromItsBoxIsStillFoundBetweenTheCaptionsAroundIt()
	{
		using OcrEngineSet engines = OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out _)!;
		// A sheet-number oval as on a real sheet: "DWG" above, the number in the middle, "NO." below, rules between. The template's box
		// (the lower two fifths of the picture) sits over "NO.", as it does on sheets by a drafter who placed the number higher.
		GrayImage picture = new GrayImage(560, 330);
		Paste(picture, OcrSelfTest.DrawLine("DWG"), 180, 5);
		Paste(picture, OcrSelfTest.DrawLine("ST-M-104"), 110, 110);
		Paste(picture, OcrSelfTest.DrawLine("NO."), 190, 225);
		Paste(picture, Picture(520, 3, (0, 0, 520, 3)), 20, 102);
		Paste(picture, Picture(520, 3, (0, 0, 520, 3)), 20, 212);

		OcrFieldResult read = OcrFieldRecognizer.ReadAll(engines.Engine, picture, OcrFieldKind.SheetId, OcrPresets.Get(OcrPreset.Balanced).OptionsFor(OcrFieldKind.SheetId), out List<OcrFieldResult> all, new FieldBox(0.0, 0.6, 1.0, 1.0));

		Assert.Equal("ST-M-104", read.Text);
		Assert.DoesNotContain(all, r => r.Text.StartsWith("NO", StringComparison.Ordinal) || r.Text == "DWG");
	}

	[Fact]
	public void ATitleIsTheLinesInsideItsBoxWithoutTheSmallerLetteringAroundThem()
	{
		using OcrEngineSet engines = OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out _)!;
		// Two title lines; a discipline in smaller lettering above the box and another cell's text below it, behind a rule.
		GrayImage picture = new GrayImage(900, 420);
		Paste(picture, OcrSelfTest.DrawLine("CIVIL").Shrink(0.5), 380, 8);
		Paste(picture, OcrSelfTest.DrawLine("PUMP STATION"), 150, 70);
		Paste(picture, OcrSelfTest.DrawLine("SECTIONS AND DETAILS"), 60, 160);
		Paste(picture, Picture(880, 3, (0, 0, 880, 3)), 10, 290);
		Paste(picture, OcrSelfTest.DrawLine("WATER TREATMENT PLANT"), 60, 310);

		OcrFieldResult read = OcrFieldRecognizer.ReadAll(engines.Engine, picture, OcrFieldKind.Title, OcrPresets.Get(OcrPreset.Balanced).OptionsFor(OcrFieldKind.Title), out _, new FieldBox(0.0, 0.2, 1.0, 0.66));

		Assert.Equal("PUMP STATION\nSECTIONS AND DETAILS", read.Text);
	}

	[Fact]
	public void ATemplateSetTooHighStillGivesTheTitleAndTheDiscipline()
	{
		using OcrEngineSet engines = OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out _)!;
		// As above, but both boxes sit most of a line too high: the title's box takes in the discipline and half misses the title's
		// last line; the discipline's box lies over the cell above, whose text cannot be a discipline.
		GrayImage picture = new GrayImage(900, 520);
		Paste(picture, OcrSelfTest.DrawLine("CONTRACT NO. 13-125"), 120, 0);
		Paste(picture, Picture(880, 3, (0, 0, 880, 3)), 10, 92);
		Paste(picture, OcrSelfTest.DrawLine("CIVIL").Shrink(0.5), 380, 108);
		Paste(picture, OcrSelfTest.DrawLine("PUMP STATION"), 150, 170);
		Paste(picture, OcrSelfTest.DrawLine("SECTIONS AND DETAILS"), 60, 260);
		Paste(picture, Picture(880, 3, (0, 0, 880, 3)), 10, 390);
		Paste(picture, OcrSelfTest.DrawLine("WATER TREATMENT PLANT"), 60, 410);
		FieldBox disciplineBox = new FieldBox(0.0, 40 / 520.0, 1.0, 110 / 520.0);
		FieldBox titleBox = new FieldBox(0.0, 110 / 520.0, 1.0, 310 / 520.0);

		OcrFieldResult title = OcrFieldRecognizer.ReadAll(engines.Engine, picture, OcrFieldKind.Title, OcrPresets.Get(OcrPreset.Balanced).OptionsFor(OcrFieldKind.Title), out _, titleBox, new[] { (OcrFieldKind.Discipline, disciplineBox) });
		OcrFieldResult discipline = OcrFieldRecognizer.ReadAll(engines.Engine, picture, OcrFieldKind.Discipline, OcrPresets.Get(OcrPreset.Balanced).OptionsFor(OcrFieldKind.Discipline), out List<OcrFieldResult> all, disciplineBox, new[] { (OcrFieldKind.Title, titleBox) });

		Assert.Equal("PUMP STATION\nSECTIONS AND DETAILS", title.Text);
		Assert.Equal("CIVIL", discipline.Text);
		Assert.DoesNotContain(all, r => r.Text.Contains("CONTRACT", StringComparison.Ordinal));
	}

	[Fact]
	public void ALineBeyondARuleOfTheFrameIsNotPartOfTheTitle()
	{
		using OcrEngineSet engines = OcrSupport.TryCreateFirstPassEngines(OcrSupport.DefaultTessdataDirectory, OcrSupport.DefaultLineModelPath, out _)!;
		// The box reaches down over the next cell's text, which is lettered like the title.
		GrayImage picture = new GrayImage(900, 330);
		Paste(picture, OcrSelfTest.DrawLine("PUMP STATION"), 150, 20);
		Paste(picture, OcrSelfTest.DrawLine("SECTIONS"), 250, 110);
		Paste(picture, Picture(880, 3, (0, 0, 880, 3)), 10, 205);
		Paste(picture, OcrSelfTest.DrawLine("WATER TREATMENT PLANT"), 60, 215);

		OcrFieldResult read = OcrFieldRecognizer.ReadAll(engines.Engine, picture, OcrFieldKind.Title, OcrPresets.Get(OcrPreset.Balanced).OptionsFor(OcrFieldKind.Title), out _, new FieldBox(0.0, 0.0, 1.0, 1.0));

		Assert.Equal("PUMP STATION\nSECTIONS", read.Text);
	}
}
