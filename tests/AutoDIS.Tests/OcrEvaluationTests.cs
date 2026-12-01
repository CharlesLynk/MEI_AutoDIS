using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PdfSharp.Pdf;
using Xunit;

namespace MbrohDrawingIndexCreator.Tests;

public sealed class OcrEvaluationTests
{
	private const string Labels = """
		{"version":1,"pageCount":2,"labels":[
		  {"page":1,"field":"SheetId","expected":"A-101"},
		  {"page":1,"field":"Discipline","expected":""},
		  {"page":2,"field":"Title","expected":"Plan – Section"}]}
		""";

	[Fact]
	public void ReadsNamedAttachmentAndMatchesOneBasedPhysicalPageNumbers()
	{
		string path = Path.Combine(Path.GetTempPath(), $"autodis-eval-{Guid.NewGuid():N}.pdf");
		try
		{
			using (var pdf = new PdfDocument())
			{
				pdf.AddPage();
				pdf.AddPage();
				using var data = new MemoryStream(Encoding.UTF8.GetBytes(Labels));
				pdf.AddEmbeddedFile(OcrEvaluation.Attachment, data);
				pdf.Save(path);
			}
			AssertFixture(path);
			if (Environment.GetEnvironmentVariable("AUTODIS_PREP_TEST_PDF") is { Length: > 0 } prepFixture)
				AssertFixture(prepFixture);
		}
		finally
		{
			File.Delete(path);
		}
	}

	private static void AssertFixture(string path)
	{
		var truth = Assert.IsType<Dictionary<EvaluationKey, string>>(OcrEvaluation.Read(path, 2));
		Assert.Equal(3, truth.Count);
		Assert.Equal("A-101", truth[new(1, EvaluationField.SheetId)]);
		Assert.Equal("", truth[new(1, EvaluationField.Discipline)]);
		Assert.Equal("Plan – Section", truth[new(2, EvaluationField.Title)]);
	}

	[Fact]
	public void KeepsUnprocessedLabelsInDenominatorAndReportsUnflaggedMismatches()
	{
		var truth = OcrEvaluation.Parse(Encoding.UTF8.GetBytes(Labels), 2);
		var actual = new Dictionary<EvaluationKey, EvaluationReading>
		{
			[new(1, EvaluationField.SheetId)] = new("A-102", false),
			[new(2, EvaluationField.Title)] = new(" plan -  SECTION ", false),
			[new(2, EvaluationField.Discipline)] = new("not labeled", false)
		};
		var log = new List<string>();
		string result = OcrEvaluation.Score(truth, actual, log.Add);
		Assert.Contains("Sheet ID: 0/1 correct", result);
		Assert.Contains("Discipline: 0/1 correct", result);
		Assert.Contains("Title: 1/1 correct", result);
		Assert.Contains(log, line => line.Contains("not flagged"));
		Assert.Contains(log, line => line.Contains("did not produce an evaluable read"));
		Assert.Equal(2, log.Count);
	}

	[Fact]
	public void RejectsWrongPageCountAndDuplicateLabels()
	{
		Assert.Throws<InvalidDataException>(() => OcrEvaluation.Parse(Encoding.UTF8.GetBytes(Labels), 3));
		const string label = """{"page":1,"field":"Title","expected":""}""";
		byte[] duplicate = Encoding.UTF8.GetBytes($$"""{"version":1,"pageCount":1,"labels":[{{label}},{{label}}]}""");
		Assert.Throws<InvalidDataException>(() => OcrEvaluation.Parse(duplicate, 1));
	}
}
