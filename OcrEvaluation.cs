using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;

namespace MbrohDrawingIndexCreator;

internal enum EvaluationField { SheetId, Discipline, Title }
internal readonly record struct EvaluationKey(int Page, EvaluationField Field);
internal readonly record struct EvaluationReading(string Text, bool Flagged);

internal static class OcrEvaluation
{
	internal const string Attachment = "autodis-ocr-truth-v1.json";
	private const int MaxBytes = 4 * 1024 * 1024;

	internal static Dictionary<EvaluationKey, string>? Read(string path, int pages)
	{
		using PdfDocument pdf = PdfReader.Open(path, PdfDocumentOpenMode.Import);
		PdfDictionary? names = Resolve(pdf.Internals.Catalog.Elements["/Names"]) as PdfDictionary;
		PdfDictionary? tree = names == null ? null : Resolve(names.Elements["/EmbeddedFiles"]) as PdfDictionary;
		PdfDictionary? spec = tree == null ? null : FindAttachment(tree, 0);
		if (spec == null)
			return null;
		PdfDictionary? files = Resolve(spec.Elements["/EF"]) as PdfDictionary;
		PdfDictionary? embedded = files == null ? null : Resolve(files.Elements["/F"]) as PdfDictionary;
		byte[] data = embedded?.Stream?.Value ?? throw new InvalidDataException("Missing OCR truth attachment stream.");
		if (data.Length > MaxBytes)
			throw new InvalidDataException("The OCR truth attachment exceeds 4 MiB.");
		PdfItem? filter = Resolve(embedded!.Elements["/Filter"]);
		if (filter is PdfName { Value: "/FlateDecode" })
		{
			using var compressed = new MemoryStream(data);
			using var inflater = new ZLibStream(compressed, CompressionMode.Decompress);
			using var expanded = new MemoryStream();
			byte[] buffer = new byte[8192];
			int count;
			while ((count = inflater.Read(buffer)) > 0)
			{
				if (expanded.Length + count > MaxBytes)
					throw new InvalidDataException("The decoded OCR truth attachment exceeds 4 MiB.");
				expanded.Write(buffer, 0, count);
			}
			data = expanded.ToArray();
		}
		else if (filter != null && filter is not PdfNull)
		{
			throw new InvalidDataException("Unsupported OCR truth attachment compression.");
		}
		return Parse(data, pages);
	}

	private static PdfItem? Resolve(PdfItem? item) => item is PdfReference reference ? reference.Value : item;

	private static PdfDictionary? FindAttachment(PdfDictionary node, int depth)
	{
		if (depth > 16)
			throw new InvalidDataException("Invalid PDF attachment name tree.");
		PdfDictionary? result = null;
		if (Resolve(node.Elements["/Names"]) is PdfArray names)
		{
			for (int i = 0; i + 1 < names.Elements.Count; i += 2)
			{
				if (Resolve(names.Elements[i]) is PdfString name && name.Value == Attachment)
				{
					if (result != null)
						throw new InvalidDataException("Duplicate OCR truth attachment.");
					result = Resolve(names.Elements[i + 1]) as PdfDictionary
						?? throw new InvalidDataException("Invalid OCR truth attachment reference.");
				}
			}
		}
		if (Resolve(node.Elements["/Kids"]) is PdfArray children)
		{
			foreach (PdfItem child in children.Elements)
			{
				if (Resolve(child) is PdfDictionary dictionary && FindAttachment(dictionary, depth + 1) is { } found)
				{
					if (result != null)
						throw new InvalidDataException("Duplicate OCR truth attachment.");
					result = found;
				}
			}
		}
		return result;
	}

	internal static Dictionary<EvaluationKey, string> Parse(byte[] data, int pages)
	{
		using JsonDocument json = JsonDocument.Parse(data);
		JsonElement root = json.RootElement;
		var labels = new Dictionary<EvaluationKey, string>();
		if (root.GetProperty("version").GetInt32() != 1 || root.GetProperty("pageCount").GetInt32() != pages)
			throw new InvalidDataException("OCR truth version or physical page count does not match this PDF.");
		foreach (JsonElement label in root.GetProperty("labels").EnumerateArray())
		{
			int page = label.GetProperty("page").GetInt32();
			string? value = label.GetProperty("expected").GetString();
			EvaluationField? field = label.GetProperty("field").GetString() switch
			{
				"SheetId" => EvaluationField.SheetId,
				"Discipline" => EvaluationField.Discipline,
				"Title" => EvaluationField.Title,
				_ => null
			};
			if (page <= 0 || page > pages || value == null || field == null
				|| !labels.TryAdd(new EvaluationKey(page, field.Value), value))
				throw new InvalidDataException("OCR truth contains an invalid or duplicate page/field label.");
		}
		return labels;
	}

	internal static string Score(IReadOnlyDictionary<EvaluationKey, string> truth,
		IReadOnlyDictionary<EvaluationKey, EvaluationReading> readings, Action<string> log)
	{
		var lines = new List<string>();
		foreach (var group in truth.GroupBy(item => item.Key.Field).OrderBy(group => group.Key))
		{
			int correct = 0, unread = 0, unflagged = 0;
			foreach ((EvaluationKey key, string expected) in group.OrderBy(item => item.Key.Page))
			{
				if (!readings.TryGetValue(key, out EvaluationReading actual))
				{
					unread++;
					log($"page {key.Page}, {key.Field}: OCR did not produce an evaluable read");
				}
				else if (Normalize(expected) == Normalize(actual.Text))
				{
					correct++;
				}
				else
				{
					if (!actual.Flagged)
						unflagged++;
					log($"page {key.Page}, {key.Field}: expected {JsonSerializer.Serialize(expected)}, got {JsonSerializer.Serialize(actual.Text)}, {(actual.Flagged ? "flagged" : "not flagged")}");
				}
			}
			lines.Add($"{group.Key switch { EvaluationField.SheetId => "Sheet ID", EvaluationField.Title => "Title", _ => "Discipline" }}: " +
				$"{correct}/{group.Count()} correct ({(double)correct / group.Count():P1}); {unread} not evaluated, {unflagged} unflagged mismatch(es)");
		}
		return string.Join("\n", lines);
	}

	private static string Normalize(string value) =>
		Regex.Replace(value.Replace('\u2013', '-').Replace('\u2014', '-'), @"\s+", " ").Trim().ToUpperInvariant();
}
