using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using PdfSharp.Pdf;

namespace MbrohDrawingIndexCreator
{
	// Writes the cells of an index sheet as markups a PDF editor can change: every cell is a text box (not locked), and an entry the
	// program is unsure about carries a highlight that is a markup of its own, so it can be deleted without touching the text.
	internal static class IndexSheetWriter
	{
		internal const string Author = "AutoDIS";
		internal const string TextSubject = "Drawing Index";
		internal const string CheckSubject = "Index Check";
		internal static readonly (double R, double G, double B) NotFoundColor = (1.0, 1.0, 0.0);
		internal static readonly (double R, double G, double B) UncertainColor = (1.0, 0.72, 0.3);

		// font(bold) gives the font dictionary to draw with. link, when given, is called for every drawing-number cell that has a row,
		// with the rectangle of its text (top-left origin), after the cell and its highlight are in place.
		internal static void Place(PdfDocument document, PdfPage page, IReadOnlyList<IndexCell> cells, IndexLayoutSettings settings, Func<bool, PdfDictionary> font, Action<IndexCell, double, double, double, double>? link = null)
		{
			string stamp = "D:" + DateTime.Now.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
			foreach (IndexCell cell in cells)
			{
				if (string.IsNullOrEmpty(cell.Text))
				{
					continue;
				}
				(double R, double G, double B)? color = cell.Flag == IndexFlag.NotFound ? NotFoundColor : cell.Flag == IndexFlag.Uncertain ? UncertainColor : null;
				AddTextBox(document, page, cell, settings.Font, font(cell.Bold), settings.Highlight == IndexHighlight.Fill ? color : null, stamp);
				if (color.HasValue && settings.Highlight == IndexHighlight.Markup)
				{
					// Over a drawing number the highlight is as wide as the cell, so part of it stays clear of the link on top of it.
					double width = cell.Kind == IndexCellKind.Number ? cell.Width : Math.Min(cell.Width, cell.InkWidth + 2.0 * IndexLayout.Inset + 6.0);
					AddHighlight(document, page, cell.X, cell.Y, width, cell.Height, color.Value, Reason(cell), stamp);
				}
				if (link != null && cell.Kind == IndexCellKind.Number && cell.Row != null)
				{
					link(cell, cell.X, cell.Y, Math.Min(cell.Width, Math.Max(cell.InkWidth + 2.0 * IndexLayout.Inset, 10.0)), cell.Height);
				}
			}
		}

		private static string Reason(IndexCell cell)
		{
			string what = cell.Kind switch
			{
				IndexCellKind.Number => "drawing number",
				IndexCellKind.Description => "description",
				IndexCellKind.Discipline => "discipline heading",
				_ => "entry"
			};
			string reason = cell.Flag == IndexFlag.NotFound
				? $"No {what} was found on the sheet. Type it in the text box, then delete this highlight."
				: $"Check this {what} against the sheet: it could not be read with confidence. Correct the text box if needed, then delete this highlight.";
			string note = cell.Row?.Note ?? string.Empty;
			return note.Length > 0 ? reason + " (" + note + ")" : reason;
		}

		internal static string BaseFontName(string family, bool bold)
		{
			string name = (family ?? string.Empty).ToLowerInvariant();
			if (name.Contains("helvetica"))
			{
				return bold ? "Helvetica-Bold" : "Helvetica";
			}
			if (name.Contains("times"))
			{
				return bold ? "Times-Bold" : "Times-Roman";
			}
			if (name.Contains("courier"))
			{
				return bold ? "Courier-Bold" : "Courier";
			}
			if (name.Contains("narrow"))
			{
				return bold ? "ArialNarrow,Bold" : "ArialNarrow";
			}
			return bold ? "Arial,Bold" : "Arial";
		}

		private static PdfDictionary AddTextBox(PdfDocument document, PdfPage page, IndexCell cell, string family, PdfDictionary font, (double R, double G, double B)? fill, string stamp)
		{
			PdfDictionary box = new PdfDictionary(document);
			box.Elements.SetName("/Type", "/Annot");
			box.Elements.SetName("/Subtype", "/FreeText");
			box.Elements.SetString("/Contents", cell.Text);
			box.Elements.SetString("/DA", FormattableString.Invariant($"/{BaseFontName(family, cell.Bold)} {cell.FontSize:0.##} Tf 0 0 0 rg"));
			// Print, and nothing else: not locked, so the text can be edited and the box moved.
			box.Elements.SetInteger("/F", 4);
			box.Elements.SetInteger("/Q", cell.Align);
			string style = FormattableString.Invariant($"font: '{family}' {cell.FontSize:0.##}pt;{(cell.Bold ? " font-weight:bold;" : "")} text-align:{(cell.Align == 1 ? "center" : cell.Align == 2 ? "right" : "left")}; line-height:{cell.FontSize * IndexLayout.WrappedLineFactor:0.##}pt; color:#000000");
			box.Elements.SetString("/DS", style);
			box.Elements.SetString("/RC", "<?xml version=\"1.0\"?><body xmlns:xfa=\"http://www.xfa.org/schema/xfa-data/1.0/\" xfa:contentType=\"text/html\" xfa:APIVersion=\"BluebeamPDFRevu:2018\" xfa:spec=\"2.2.0\" style=\"" + style + "\" xmlns=\"http://www.w3.org/1999/xhtml\"><p>" + EscapeXml(cell.Text) + "</p></body>");
			box.Elements["/Border"] = Numbers(document, 0, 0, 0);
			if (fill.HasValue)
			{
				box.Elements["/IC"] = Numbers(document, fill.Value.R, fill.Value.G, fill.Value.B);
			}
			Describe(box, TextSubject, stamp);
			box.Elements["/Rect"] = Rect(document, page, cell.X, cell.Y, cell.Width, cell.Height);

			StringBuilder content = new StringBuilder();
			if (fill.HasValue)
			{
				content.Append(FormattableString.Invariant($"{fill.Value.R:0.###} {fill.Value.G:0.###} {fill.Value.B:0.###} rg\n0 0 {cell.Width:0.##} {cell.Height:0.##} re\nf\n"));
			}
			content.Append(FormattableString.Invariant($"BT\n/F1 {cell.FontSize:0.##} Tf\n0 0 0 rg\n"));
			double lastX = 0.0, lastY = 0.0;
			for (int i = 0; i < cell.Lines.Count; i++)
			{
				double x = cell.Align == 1 && cell.Lines.Count == 1 ? Math.Max(IndexLayout.Inset, (cell.Width - cell.InkWidth) / 2.0)
					: cell.Align == 2 && cell.Lines.Count == 1 ? Math.Max(IndexLayout.Inset, cell.Width - cell.InkWidth - IndexLayout.Inset)
					: IndexLayout.Inset;
				double first = Math.Max(0.0, cell.Height - (cell.Lines.Count - 1) * cell.FontSize * IndexLayout.WrappedLineFactor - cell.FontSize - IndexLayout.Inset);
				double y = first + (cell.Lines.Count - 1 - i) * cell.FontSize * IndexLayout.WrappedLineFactor;
				content.Append(FormattableString.Invariant($"{x - lastX:0.##} {y - lastY:0.##} Td\n"));
				content.Append('(').Append(EscapeLiteral(cell.Lines[i])).Append(") Tj\n");
				lastX = x;
				lastY = y;
			}
			content.Append("ET\n");
			PdfDictionary fonts = new PdfDictionary(document);
			fonts.Elements["/F1"] = font.Reference != null ? font.Reference : font;
			PdfDictionary resources = new PdfDictionary(document);
			resources.Elements["/Font"] = fonts;
			SetAppearance(document, box, cell.Width, cell.Height, resources, content.ToString());
			Attach(document, page, box);
			return box;
		}

		// A highlight markup: its colour multiplies with what is underneath, so the text stays black.
		private static void AddHighlight(PdfDocument document, PdfPage page, double x, double y, double width, double height, (double R, double G, double B) color, string note, string stamp)
		{
			PdfDictionary mark = new PdfDictionary(document);
			mark.Elements.SetName("/Type", "/Annot");
			mark.Elements.SetName("/Subtype", "/Highlight");
			mark.Elements.SetString("/Contents", note);
			mark.Elements.SetInteger("/F", 4);
			mark.Elements["/C"] = Numbers(document, color.R, color.G, color.B);
			Describe(mark, CheckSubject, stamp);
			PdfArray rect = Rect(document, page, x, y, width, height);
			mark.Elements["/Rect"] = rect;
			double left = ((PdfReal)rect.Elements[0]).Value, bottom = ((PdfReal)rect.Elements[1]).Value, right = ((PdfReal)rect.Elements[2]).Value, top = ((PdfReal)rect.Elements[3]).Value;
			mark.Elements["/QuadPoints"] = Numbers(document, left, top, right, top, left, bottom, right, bottom);
			PdfDictionary blend = new PdfDictionary(document);
			blend.Elements.SetName("/Type", "/ExtGState");
			blend.Elements.SetName("/BM", "/Multiply");
			PdfDictionary states = new PdfDictionary(document);
			states.Elements["/GS0"] = blend;
			PdfDictionary resources = new PdfDictionary(document);
			resources.Elements["/ExtGState"] = states;
			SetAppearance(document, mark, width, height, resources, FormattableString.Invariant($"/GS0 gs\n{color.R:0.###} {color.G:0.###} {color.B:0.###} rg\n0 0 {width:0.##} {height:0.##} re\nf\n"));
			Attach(document, page, mark);
		}

		private static int _serial;

		private static void Describe(PdfDictionary annotation, string subject, string stamp)
		{
			annotation.Elements.SetString("/T", Author);
			annotation.Elements.SetString("/Subj", subject);
			annotation.Elements.SetString("/M", stamp);
			annotation.Elements.SetString("/CreationDate", stamp);
			annotation.Elements.SetString("/NM", "AUTODIS" + System.Threading.Interlocked.Increment(ref _serial).ToString("D9", CultureInfo.InvariantCulture));
		}

		private static void SetAppearance(PdfDocument document, PdfDictionary annotation, double width, double height, PdfDictionary resources, string content)
		{
			PdfDictionary form = new PdfDictionary(document);
			form.Elements.SetName("/Type", "/XObject");
			form.Elements.SetName("/Subtype", "/Form");
			form.Elements.SetInteger("/FormType", 1);
			form.Elements["/BBox"] = Numbers(document, 0, 0, width, height);
			form.Elements["/Resources"] = resources;
			form.CreateStream(EncodeWinAnsi(content));
			document.Internals.AddObject(form);
			PdfDictionary appearance = new PdfDictionary(document);
			appearance.Elements["/N"] = form.Reference;
			annotation.Elements["/AP"] = appearance;
		}

		private static void Attach(PdfDocument document, PdfPage page, PdfDictionary annotation)
		{
			document.Internals.AddObject(annotation);
			PdfItem? existing = page.Elements["/Annots"];
			PdfArray? list = existing as PdfArray ?? (existing as PdfSharp.Pdf.Advanced.PdfReference)?.Value as PdfArray;
			if (list == null)
			{
				list = new PdfArray(document);
				page.Elements["/Annots"] = list;
			}
			list.Elements.Add(annotation.Reference != null ? annotation.Reference : annotation);
		}

		// x and y are the top-left corner measured from the top-left of the sheet.
		private static PdfArray Rect(PdfDocument document, PdfPage page, double x, double y, double width, double height)
		{
			double pageHeight = page.Height.Point;
			double originX = page.MediaBox.X1, originY = page.MediaBox.Y1;
			return Numbers(document, x + originX, pageHeight - y - height + originY, x + width + originX, pageHeight - y + originY);
		}

		private static PdfArray Numbers(PdfDocument document, params double[] values)
		{
			PdfArray array = new PdfArray(document);
			foreach (double value in values)
			{
				array.Elements.Add(new PdfReal(value));
			}
			return array;
		}

		private static string EscapeXml(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

		private static string EscapeLiteral(string text) => text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

		// Content streams here are written for a WinAnsi font: what the encoding cannot show becomes "?".
		internal static byte[] EncodeWinAnsi(string text)
		{
			byte[] bytes = new byte[text.Length];
			for (int i = 0; i < text.Length; i++)
			{
				char c = text[i];
				bytes[i] = c switch
				{
					'\u2013' => 150,
					'\u2014' => 151,
					'\u2018' => 145,
					'\u2019' => 146,
					'\u201C' => 147,
					'\u201D' => 148,
					'\u2022' => 149,
					'\u2026' => 133,
					_ => c > '\u00FF' ? (byte)63 : (byte)c
				};
			}
			return bytes;
		}
	}
}
