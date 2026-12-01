using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MbrohDrawingIndexCreator
{
	// What title blocks print around their fields, whoever drew them: the captions that label a cell, and the values of the neighbouring
	// cells (dates, scales, "3 OF 20"). None of these is ever a sheet number, a discipline or a title, so a search around a template
	// box steps over them. General drafting vocabulary only; nothing here belongs to one drawing set.
	internal static class TitleBlockTerms
	{
		// Words that label a cell. A line made only of these is a caption ("DWG NO.", "SHEET TITLE", "DRAWN BY", "PROJECT NUMBER").
		private static readonly HashSet<string> CaptionWords = new HashSet<string>(StringComparer.Ordinal)
		{
			"DWG", "DRAWING", "DRG", "SHEET", "SHT", "SH", "PAGE", "PLATE", "FIGURE", "FIG",
			"NO", "NOS", "NUM", "NUMBER", "ID", "OF",
			"TITLE", "DESCRIPTION", "NAME", "DISCIPLINE", "SERIES",
			"DATE", "DATED", "SCALE", "SCALES", "REV", "REVISION", "REVISIONS", "ISSUE", "ISSUED", "FOR", "STATUS", "PHASE",
			"PROJECT", "PROJ", "JOB", "CONTRACT", "CLIENT", "OWNER", "FILE", "FILENAME", "CAD", "CADD", "PLOT", "PLOTTED", "PID",
			"DRAWN", "DESIGNED", "DESIGN", "CHECKED", "CHK", "CHKD", "APPROVED", "APPD", "APP", "REVIEWED", "SUBMITTED", "ENGINEER", "BY",
			"SEAL", "STAMP", "KEY", "PLAN", "NORTH", "SEQ", "SEQUENCE"
		};

		// "KEY PLAN" and "NORTH" are captions of pictures, but PLAN alone is a perfectly good title word: a line counts as a caption
		// only when every word is a caption word and at least one of them is one of these.
		private static readonly HashSet<string> CaptionAnchors = new HashSet<string>(StringComparer.Ordinal)
		{
			"DWG", "DRAWING", "DRG", "SHEET", "SHT", "PAGE", "NO", "NUM", "NUMBER", "TITLE", "DESCRIPTION", "DISCIPLINE", "DATE", "DATED",
			"SCALE", "SCALES", "REV", "REVISION", "REVISIONS", "ISSUE", "ISSUED", "PROJECT", "PROJ", "JOB", "CONTRACT", "CLIENT", "OWNER",
			"FILE", "FILENAME", "CAD", "CADD", "PLOT", "PLOTTED", "PID", "DRAWN", "DESIGNED", "CHECKED", "CHK", "CHKD", "APPROVED", "APPD",
			"REVIEWED", "SUBMITTED", "SEAL", "STAMP", "KEY", "SEQ", "SEQUENCE"
		};

		// Labels of the title cell itself. A title may well be made of caption words ("TITLE SHEET"), so where a title is looked for
		// inside its box only these exact labels count as captions.
		private static readonly HashSet<string> TitleLabels = new HashSet<string>(StringComparer.Ordinal)
		{
			"TITLE", "SHEET TITLE", "DRAWING TITLE", "DWG TITLE", "SHEET DESCRIPTION", "DRAWING DESCRIPTION", "SHEET NAME", "DRAWING NAME"
		};

		// Sheet titles that happen to be made of caption words.
		private static readonly HashSet<string> TitlesOfCaptionWords = new HashSet<string>(StringComparer.Ordinal) { "TITLE SHEET", "SHEET INDEX", "DRAWING INDEX" };

		private static readonly Regex CountOf = new Regex(@"^(?:(?:SEQ|SHEET|SHT|SH|PAGE)\.?\s*)?\d+\s*OF\s*\d+\.?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

		// Dates as title blocks write them. All-digit sheet numbers with hyphens exist ("10-20-001"), so a hyphenated or dotted date
		// must show a four-digit year to count.
		private static readonly Regex Date = new Regex(@"^\d{1,2}\s*/\s*\d{1,2}\s*/\s*\d{2,4}$|^\d{1,2}\s*/\s*\d{2,4}$|^\d{1,2}[.\-]\d{1,2}[.\-](19|20)\d{2}$|^(19|20)\d{2}[.\-/]\d{1,2}[.\-/]\d{1,2}$|\b(JAN|FEB|MAR|APR|MAY|JUN|JUL|AUG|SEP|SEPT|OCT|NOV|DEC)[A-Z]*\.?,?\s*(\d{1,2},?\s*)?(19|20)\d{2}\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

		private static readonly Regex Scale = new Regex("^(N\\.?T\\.?S\\.?|AS\\s+(SHOWN|NOTED|INDICATED)|NONE|NOT\\s+TO\\s+SCALE|VARIES)$|[\"\u201D']\\s*=|=\\s*\\d|^1\\s*:\\s*\\d+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

		// True for a printed label: "DWG NO.", "SHEET TITLE:", "DRAWN BY". Anything with a digit is a value, not a label, except counts
		// such as "SHEET 3 OF 20". forTitle: the text is a candidate title, so only the labels of a title block's cells count.
		internal static bool IsCaption(string? text, bool forTitle = false)
		{
			string trimmed = (text ?? string.Empty).Trim();
			if (trimmed.Length == 0)
			{
				return false;
			}
			if (CountOf.IsMatch(trimmed))
			{
				return true;
			}
			if (trimmed.Any(char.IsDigit))
			{
				return false;
			}
			string[] words = Regex.Split(trimmed.ToUpperInvariant(), "[^A-Z]+").Where(word => word.Length > 0).ToArray();
			if (words.Length == 0)
			{
				return false;
			}
			if (trimmed.EndsWith(':') && words.Length <= 4)
			{
				return true;
			}
			if (forTitle)
			{
				return TitleLabels.Contains(string.Join(" ", words));
			}
			return words.All(CaptionWords.Contains) && words.Any(CaptionAnchors.Contains) && !TitlesOfCaptionWords.Contains(string.Join(" ", words));
		}

		// True for "3 OF 20", "SEQ. 12 OF 300".
		internal static bool IsSheetCount(string? text) => CountOf.IsMatch((text ?? string.Empty).Trim());

		// True for the value of a date or scale cell.
		internal static bool IsDateOrScale(string? text)
		{
			string trimmed = (text ?? string.Empty).Trim();
			return trimmed.Length > 0 && (Date.IsMatch(trimmed) || Scale.IsMatch(trimmed));
		}

		// The captions removed from the ends of a reading that took in a label with its value ("DWG NO. C-101" -> "C-101").
		internal static string StripCaptions(string? text)
		{
			List<string> words = (text ?? string.Empty).Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
			static bool Label(string word)
			{
				string letters = Regex.Replace(word.ToUpperInvariant(), "[^A-Z]", string.Empty);
				return !word.Any(char.IsDigit) && CaptionAnchors.Contains(letters);
			}
			while (words.Count > 1 && Label(words[0]))
			{
				words.RemoveAt(0);
			}
			while (words.Count > 1 && Label(words[^1]))
			{
				words.RemoveAt(words.Count - 1);
			}
			return string.Join(" ", words).TrimStart(':', '.', ' ');
		}
	}
}
