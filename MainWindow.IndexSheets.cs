using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Windows.Globalization.NumberFormatting;
using Windows.Storage.Streams;

namespace MbrohDrawingIndexCreator;

// The index sheets: the layout the user chooses (columns, widths, sizes, spacing, margins), the window where it is chosen with a picture of
// the result, and the writing of the cells. Where things go is worked out in IndexLayout; the PDF objects are made in IndexSheetWriter.
public sealed partial class MainWindow
{
	private static IndexLayoutSettings LayoutSetting = LoadIndexLayout();

	// The entries of the last index made in this session, so the layout window can show them.
	private static List<DrawingIndexItem>? _lastIndexRows;

	private static readonly string[] IndexFonts = AvailableIndexFonts();

	private const string NarrowFont = "Arial Narrow";

	// Narrow lettering is a font of its own, not the same font squeezed: a PDF editor redraws an edited text box with the font named
	// in it at its normal width, so squeezed letters (PDF horizontal scaling) would not survive an edit.
	// Arial Narrow comes with Office, not with Windows: it is offered where it is installed.
	private static string[] AvailableIndexFonts()
	{
		List<string> fonts = new List<string> { "Arial", "Helvetica", "Times New Roman", "Courier New" };
		try
		{
			if (File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arialn.ttf")))
			{
				fonts.Insert(1, NarrowFont);
			}
		}
		catch (Exception)
		{
		}
		return fonts.ToArray();
	}

	private static IndexLayoutSettings LoadIndexLayout()
	{
		try
		{
			return IndexLayoutSettings.ReadFrom(LoadSettingsFile());
		}
		catch (Exception)
		{
			return new IndexLayoutSettings();
		}
	}

	// The general settings: everything but the changes to the area, which belong to one template (see RememberLayoutFor).
	private static void SaveIndexLayout(IndexLayoutSettings settings)
	{
		Dictionary<string, string> store = LoadSettingsFile();
		settings.WriteTo(store);
		store.Remove(IndexLayoutSettings.AreaSetting);
		// A setting that was tried and dropped (letter width).
		store.Remove("Index.TextWidth");
		SaveSettingsFile(store);
	}

	// The template's margins as the index table needs them (see IndexFrame).
	private sealed record IndexMargins(bool FullWidth, double Bottom, double Left, double Top, double Right, double RaisedBottom, double? ObstacleLeft, bool OpenAbove = false)
	{
		internal IndexFrame Frame(double pageWidth, double pageHeight) => new IndexFrame(pageWidth, pageHeight, Left, Top, Right, Bottom, RaisedBottom, ObstacleLeft, FullWidth, OpenAbove);
	}

	// A title block in the lower right corner leaves the sheet free above it. The template is looked at there: where nothing is drawn
	// between the title block and the top border, columns may run across, ending above whatever is drawn (RaisedBottom).
	private static IndexMargins WithSpaceAboveTitleBlock(IndexMargins margins, string template, double fieldsTop, string logPath)
	{
		if (margins.FullWidth || !margins.ObstacleLeft.HasValue)
		{
			return margins;
		}
		try
		{
			PageText? page = PdfiumPages.ReadText(template, 0, NoWindows, out string? _);
			if (page == null)
			{
				return margins;
			}
			const double Dpi = 36.0;
			double x1 = margins.ObstacleLeft.Value - 15.0, x2 = page.Width - margins.Right, y1 = fieldsTop + 2.0, y2 = page.Height - margins.Top;
			GrayImage? picture = x2 - x1 > 40.0 && y2 - y1 > 40.0 ? PdfiumPages.Render(template, 0, x1, y1, x2, y2, Dpi, out string? _) : null;
			if (picture == null)
			{
				return margins;
			}
			// Rows from the top down until something is drawn; a thin upright rule (the edge of a strip) does not count.
			int limit = Math.Max(2, picture.Width / 50);
			int free = 0;
			for (; free < picture.Height; free++)
			{
				int dark = 0;
				for (int x = 0; x < picture.Width; x++)
				{
					if (picture.Pixels[free * picture.Width + x] < 128)
					{
						dark++;
					}
				}
				if (dark > limit)
				{
					break;
				}
			}
			double freeHeight = free * 72.0 / Dpi;
			bool open = freeHeight >= 0.2 * page.Height;
			AppLog.TryAppend(logPath, FormattableString.Invariant($"{DateTime.Now}: Above the title block the template is empty for {freeHeight:0} pt below the top margin: {(open ? "index columns may run across there" : "not enough for index columns")}"));
			return open ? margins with { OpenAbove = true, RaisedBottom = Math.Max(margins.RaisedBottom, y2 - freeHeight + 20.0) } : margins;
		}
		catch (Exception ex)
		{
			AppLog.TryAppend(logPath, $"{DateTime.Now}: The space above the title block could not be examined: {ex.Message}");
			return margins;
		}
	}

	// The layout last used for a template and drawing set, kept beside the settings so the user does not set it again.
	private static string? _layoutKey;
	// The template and set the changes to the area now in force were made for.
	private static string? _areaKey;

	private static string? LayoutKeyFor(string? template, string? set)
	{
		if (string.IsNullOrWhiteSpace(template))
		{
			return null;
		}
		try
		{
			string setName = !string.IsNullOrWhiteSpace(set) ? Path.GetFileNameWithoutExtension(set) : new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(template)) ?? ".").Name;
			string key = Path.GetFileNameWithoutExtension(template) + "__" + setName;
			foreach (char c in Path.GetInvalidFileNameChars())
			{
				key = key.Replace(c, (char)95);
			}
			return key.Length > 150 ? key.Substring(0, 150) : key;
		}
		catch (Exception)
		{
			return null;
		}
	}

	private static string LayoutMemoryFile(string key) => Path.Combine(Path.GetDirectoryName(GetSettingsFilePath()) ?? ".", "layouts", key + ".txt");

	// Makes the layout remembered for this template and set the one in force (whether the layout window is shown stays as it is).
	// Changes to the area made for another template do not carry over.
	private static bool RecallLayoutFor(string? key)
	{
		try
		{
			if (key == null || !File.Exists(LayoutMemoryFile(key)))
			{
				if (!string.Equals(key, _areaKey, StringComparison.OrdinalIgnoreCase))
				{
					LayoutSetting.Area = Array.Empty<IndexAreaEdit>();
					_areaKey = key;
				}
				return false;
			}
			Dictionary<string, string> store = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (string line in File.ReadAllLines(LayoutMemoryFile(key)))
			{
				string[] parts = line.Split((char)61, 2);
				if (parts.Length == 2)
				{
					store[parts[0].Trim()] = parts[1].Trim();
				}
			}
			IndexLayoutSettings remembered = IndexLayoutSettings.ReadFrom(store);
			remembered.AskBeforeSaving = LayoutSetting.AskBeforeSaving;
			LayoutSetting = remembered;
			_areaKey = key;
			return true;
		}
		catch (Exception)
		{
			return false;
		}
	}

	private static void RememberLayoutFor(string? key)
	{
		try
		{
			if (key == null)
			{
				return;
			}
			Dictionary<string, string> store = new Dictionary<string, string>();
			LayoutSetting.WriteTo(store);
			Directory.CreateDirectory(Path.GetDirectoryName(LayoutMemoryFile(key))!);
			File.WriteAllLines(LayoutMemoryFile(key), store.Select(pair => pair.Key + "=" + pair.Value));
		}
		catch (Exception)
		{
		}
	}

	private bool _settingPreviewBox;

	private void PreviewLayoutCheckBox_Changed(object? sender, RoutedEventArgs e)
	{
		if (_settingPreviewBox)
		{
			return;
		}
		LayoutSetting.AskBeforeSaving = PreviewLayoutCheckBox.IsChecked == true;
		SaveIndexLayout(LayoutSetting);
	}

	// Draws one page of any PDF to a picture file, without a window: --render-page <pdf> <page number> <output.bmp> [pixels along the long side]
	internal const string RenderPageSwitch = "--render-page";

	internal static int RunRenderPage(string[] args)
	{
		try
		{
			byte[]? pixels = PdfiumPages.RenderColor(args[1], int.Parse(args[2]) - 1, args.Length > 4 ? int.Parse(args[4]) : 1600, out int width, out int height, out string? _);
			if (pixels == null)
			{
				return 1;
			}
			File.WriteAllBytes(args[3], ToBmp(pixels, width, height));
			return 0;
		}
		catch (Exception)
		{
			return 2;
		}
	}

	// Measures with the font the PDF is written in.
	private sealed class PdfTextMeasurer : ITextMeasurer, IDisposable
	{
		private readonly PdfSharp.Pdf.PdfDocument _document = new PdfSharp.Pdf.PdfDocument();
		private readonly XGraphics _graphics;
		private readonly string _family;
		private readonly Dictionary<(double, bool), XFont> _fonts = new Dictionary<(double, bool), XFont>();
		private readonly Dictionary<(string, double, bool), double> _widths = new Dictionary<(string, double, bool), double>();

		internal PdfTextMeasurer(string family)
		{
			if (GlobalFontSettings.FontResolver == null)
			{
				GlobalFontSettings.FontResolver = new SystemFontResolver();
			}
			_family = family;
			_graphics = XGraphics.FromPdfPage(_document.AddPage());
		}

		private XFont Font(double size, bool bold)
		{
			if (!_fonts.TryGetValue((size, bold), out XFont? font))
			{
				font = new XFont(_family, size, bold ? XFontStyleEx.Bold : XFontStyleEx.Regular);
				_fonts[(size, bold)] = font;
			}
			return font;
		}

		public double Width(string text, double size, bool bold)
		{
			if (string.IsNullOrEmpty(text))
			{
				return 0.0;
			}
			if (!_widths.TryGetValue((text, size, bold), out double width))
			{
				width = _graphics.MeasureString(text, Font(size, bold)).Width;
				_widths[(text, size, bold)] = width;
			}
			return width;
		}

		public double LineHeight(double size) => Font(size, false).GetHeight();

		public void Dispose()
		{
			_graphics.Dispose();
			_document.Dispose();
		}
	}

	private static void PlaceIndexCells(PdfSharp.Pdf.PdfDocument document, PdfSharp.Pdf.PdfPage page, IReadOnlyList<IndexCell> cells, IndexLayoutSettings settings, Dictionary<DrawingIndexItem, (PdfSharp.Pdf.PdfPage page, PdfDictionary annot)>? links, bool hyperlinks)
	{
		IndexSheetWriter.Place(document, page, cells, settings, bold => GetOrCreateFontResource(document, settings.Font, bold), !hyperlinks ? null : (cell, x, y, width, height) =>
		{
			PdfDictionary link = AddLinkAnnotation(document, page, x, y, width, height);
			if (links != null)
			{
				links[cell.Row!] = (page, link);
			}
		});
	}

	// What the layout window draws: the template sheet (or a blank one) with these entries on it.
	private sealed class IndexPreviewSource
	{
		internal string? TemplatePath;
		internal string? TemporaryTemplate;
		// The template file, read once.
		internal byte[]? TemplateBytes;
		internal IndexMargins? Margins;
		internal List<DrawingIndexItem> Rows = new List<DrawingIndexItem>();
		internal bool Sample;
	}

	private sealed record IndexPreviewPicture(byte[]? Bmp, int Sheets, int Sheet, IndexLayoutResult? Layout, string? Problem);

	private static DrawingIndexItem CopyRow(DrawingIndexItem row) => new DrawingIndexItem
	{
		SeqNo = row.SeqNo,
		DrawingNumber = row.DrawingNumber,
		Discipline = row.Discipline,
		Title = row.Title,
		DrawingNumberUncertain = row.DrawingNumberUncertain,
		DisciplineUncertain = row.DisciplineUncertain,
		TitleUncertain = row.TitleUncertain,
		Note = row.Note
	};

	// Entries to show before any drawing set has been read: the usual disciplines of a building or plant set, in the usual order.
	private static List<DrawingIndexItem> SampleIndexRows()
	{
		(string discipline, string letter, int count, string[] titles)[] groups =
		{
			("GENERAL", "G", 6, new[] { "COVER SHEET", "DRAWING INDEX", "GENERAL NOTES AND ABBREVIATIONS", "SYMBOLS AND LEGEND", "CODE SUMMARY", "PROJECT LOCATION MAP" }),
			("CIVIL", "C", 16, new[] { "EXISTING CONDITIONS AND DEMOLITION PLAN", "SITE PLAN", "GRADING AND DRAINAGE PLAN", "UTILITY PLAN", "EROSION AND SEDIMENT CONTROL PLAN", "CIVIL DETAILS" }),
			("STRUCTURAL", "S", 22, new[] { "STRUCTURAL GENERAL NOTES", "FOUNDATION PLAN", "FRAMING PLAN", "SECTIONS", "CONCRETE DETAILS", "STEEL DETAILS AND SCHEDULES" }),
			("ARCHITECTURAL", "A", 24, new[] { "FLOOR PLAN", "REFLECTED CEILING PLAN", "ROOF PLAN", "EXTERIOR ELEVATIONS", "BUILDING SECTIONS", "WALL SECTIONS AND DETAILS", "DOOR AND WINDOW SCHEDULES" }),
			("MECHANICAL", "M", 26, new[] { "MECHANICAL LEGEND AND GENERAL NOTES", "EQUIPMENT PLAN", "PIPING PLAN", "PIPING SECTIONS", "HVAC PLAN", "EQUIPMENT SCHEDULES", "MECHANICAL DETAILS" }),
			("ELECTRICAL", "E", 24, new[] { "ELECTRICAL LEGEND AND ABBREVIATIONS", "ONE-LINE DIAGRAM", "POWER PLAN", "LIGHTING PLAN", "GROUNDING PLAN", "PANEL SCHEDULES", "CONDUIT AND CABLE SCHEDULE" }),
			("INSTRUMENTATION", "I", 14, new[] { "PROCESS AND INSTRUMENTATION DIAGRAM - LEGEND AND SYMBOLS", "PROCESS AND INSTRUMENTATION DIAGRAM", "CONTROL SYSTEM ARCHITECTURE", "INSTRUMENT INSTALLATION DETAILS", "LOOP DIAGRAMS" })
		};
		List<DrawingIndexItem> rows = new List<DrawingIndexItem>();
		foreach ((string discipline, string letter, int count, string[] titles) in groups)
		{
			for (int i = 0; i < count; i++)
			{
				string title = titles[i % titles.Length];
				int repeat = i / titles.Length;
				rows.Add(new DrawingIndexItem
				{
					DrawingNumber = $"{letter}-{101 + i}",
					Discipline = discipline,
					Title = repeat == 0 ? title : $"{title} - {repeat + 1}"
				});
			}
		}
		rows[9].TitleUncertain = true;
		rows[14].DrawingNumberUncertain = true;
		rows[30].Title = IndexLayout.TitleNotFound;
		return rows;
	}

	// One sheet of the index, drawn as it will be written. Runs off the window's thread.
	private static IndexPreviewPicture DrawIndexPreview(IndexPreviewSource source, IndexLayoutSettings settings, int sheet)
	{
		string work = Path.Combine(Path.GetTempPath(), $"AutoDIS_preview_{Guid.NewGuid():N}.pdf");
		try
		{
			if (GlobalFontSettings.FontResolver == null)
			{
				GlobalFontSettings.FontResolver = new SystemFontResolver();
			}
			PdfSharp.Pdf.PdfDocument? document = null;
			if (source.TemplatePath != null)
			{
				try
				{
					// Opened from memory and saved as a new file: a file just written cannot always be written again at once (a virus
					// scanner may be reading it).
					source.TemplateBytes ??= File.ReadAllBytes(source.TemplatePath);
					document = PdfReader.Open(new MemoryStream(source.TemplateBytes), PdfDocumentOpenMode.Modify);
				}
				catch (Exception)
				{
					document = null;
				}
			}
			if (document == null || document.PageCount == 0)
			{
				document?.Dispose();
				document = new PdfSharp.Pdf.PdfDocument();
				PdfSharp.Pdf.PdfPage blank = document.AddPage();
				blank.Width = XUnit.FromPoint(IndexLayoutSettings.ReferenceSheetWidth);
				blank.Height = XUnit.FromPoint(1584.0);
			}
			IndexLayoutResult layout;
			using (document)
			{
				while (document.PageCount > 1)
				{
					document.Pages.RemoveAt(document.PageCount - 1);
				}
				PdfSharp.Pdf.PdfPage page = document.Pages[0];
				double width = page.Width.Point, height = page.Height.Point;
				IndexFrame frame = source.Margins?.Frame(width, height) ?? IndexFrame.Plain(width, height);
				using PdfTextMeasurer measurer = new PdfTextMeasurer(settings.Font);
				layout = IndexLayout.Build(source.Rows.Select(CopyRow).ToList(), frame, settings, measurer);
				sheet = Math.Clamp(sheet, 0, layout.Pages.Count - 1);
				try
				{
					RemoveTemplateFormFieldWidgets(document, page);
				}
				catch (Exception)
				{
				}
				PlaceIndexCells(document, page, layout.Pages[sheet], settings, null, false);
				document.Save(work);
			}
			byte[]? pixels = PdfiumPages.RenderColor(work, 0, 2200, out int pixelWidth, out int pixelHeight, out string? problem);
			return new IndexPreviewPicture(pixels == null ? null : ToBmp(pixels, pixelWidth, pixelHeight), layout.Pages.Count, sheet, layout, problem);
		}
		catch (Exception ex)
		{
			return new IndexPreviewPicture(null, 1, 0, null, ex.Message);
		}
		finally
		{
			PdfiumPages.CloseAll();
			lock (StalePreviews)
			{
				StalePreviews.Add(work);
				StalePreviews.RemoveAll(file =>
				{
					FileHygiene.DeleteQuietly(file);
					return !File.Exists(file);
				});
			}
		}
	}

	// Working files of the preview that could not be deleted yet (still being read by something else); tried again at the next drawing.
	private static readonly List<string> StalePreviews = new List<string>();

	// BGRA rows (top first) as a 24-bit BMP file.
	private static byte[] ToBmp(byte[] bgra, int width, int height)
	{
		int stride = (width * 3 + 3) & ~3;
		byte[] file = new byte[54 + stride * height];
		file[0] = (byte)'B';
		file[1] = (byte)'M';
		BitConverter.GetBytes(file.Length).CopyTo(file, 2);
		BitConverter.GetBytes(54).CopyTo(file, 10);
		BitConverter.GetBytes(40).CopyTo(file, 14);
		BitConverter.GetBytes(width).CopyTo(file, 18);
		BitConverter.GetBytes(height).CopyTo(file, 22);
		BitConverter.GetBytes((short)1).CopyTo(file, 26);
		BitConverter.GetBytes((short)24).CopyTo(file, 28);
		BitConverter.GetBytes(stride * height).CopyTo(file, 34);
		for (int y = 0; y < height; y++)
		{
			int source = y * width * 4;
			int target = 54 + (height - 1 - y) * stride;
			for (int x = 0; x < width; x++)
			{
				file[target++] = bgra[source];
				file[target++] = bgra[source + 1];
				file[target++] = bgra[source + 2];
				source += 4;
			}
		}
		return file;
	}

	private async void IndexLayout_Click(object? sender, RoutedEventArgs e)
	{
		if (RecallLayoutFor(LayoutKeyFor(PdfPathTextBox.Text, CombinedSetPathTextBox.Text)))
		{
			SyncPreviewLayoutBox();
		}
		IndexPreviewSource source = new IndexPreviewSource { Rows = _lastIndexRows ?? SampleIndexRows(), Sample = _lastIndexRows == null };
		string templatePath = PdfPathTextBox.Text;
		if (!string.IsNullOrWhiteSpace(templatePath) && File.Exists(templatePath))
		{
			string logPath = GetLogFilePath("export_log.txt");
			await Task.Run(() =>
			{
				try
				{
					source.TemporaryTemplate = NormalizeTemplateRotationIfNeeded(templatePath, logPath);
					source.TemplatePath = source.TemporaryTemplate ?? templatePath;
					if (TryGetTemplateFieldRects(source.TemplatePath, out FieldRect number, out FieldRect discipline, out FieldRect title, out FieldRect? _, out string _))
					{
						source.Margins = EstimateIndexMargins(source.TemplatePath, number, discipline, title, logPath);
					}
				}
				catch (Exception ex)
				{
					AppLog.TryAppend(logPath, $"{DateTime.Now}: The template could not be prepared for the layout preview: {ex.Message}");
				}
			});
		}
		try
		{
			await ShowIndexLayoutWindowAsync(source, false);
		}
		finally
		{
			if (source.TemporaryTemplate != null)
			{
				FileHygiene.DeleteQuietly(source.TemporaryTemplate);
			}
		}
	}

	// Called from the worker thread that builds the index, when the user asked to see the layout before each index is saved: shows the
	// layout window with the entries just read and waits. Whatever the user decides, the run goes on (with the layout then in force).
	private static void ConfirmIndexLayout(List<DrawingIndexItem> rows, string templatePath, IndexMargins margins, string logPath, IProgress<(int current, int total, string status)> progress, CancellationToken token)
	{
		_lastIndexRows = rows.Select(CopyRow).ToList();
		MainWindow? host = _reviewHost;
		if (host == null || !LayoutSetting.AskBeforeSaving || rows.Count == 0)
		{
			return;
		}
		progress.Report((0, 0, "Waiting for you to choose the layout of the index sheets..."));
		var waitTimer = Diagnostics.Start(); // DIAG
		using ManualResetEventSlim finished = new ManualResetEventSlim(false);
		Exception? failure = null;
		IndexPreviewSource source = new IndexPreviewSource { TemplatePath = templatePath, Margins = margins, Rows = _lastIndexRows };
		bool queued = host.DispatcherQueue.TryEnqueue(async () =>
		{
			try
			{
				await host.ShowIndexLayoutWindowAsync(source, true);
			}
			catch (Exception ex)
			{
				failure = ex;
			}
			finally
			{
				finished.Set();
			}
		});
		if (!queued)
		{
			return;
		}
		finished.Wait(token);
		Diagnostics.Split("layout window (waiting for the user)", waitTimer); // DIAG
		if (failure != null)
		{
			AppLog.TryAppend(logPath, $"{DateTime.Now}: The layout window could not be shown: {failure.Message}");
		}
	}

	// The window where the layout of the index sheets is chosen, with a picture of the result that follows every change. Returns true
	// when the layout was saved.
	private async Task<bool> ShowIndexLayoutWindowAsync(IndexPreviewSource source, bool beforeSaving)
	{
		bool filling = false;
		int sheet = 0;
		int sheets = 1;

		NumberBox columns = Number("Columns per sheet", 1.0, IndexLayoutSettings.MaximumColumns, 1.0, true);
		ComboBox font = new ComboBox { Header = "Font", HorizontalAlignment = HorizontalAlignment.Stretch };
		foreach (string name in IndexFonts)
		{
			font.Items.Add(name);
		}
		NumberBox textSize = Number("Text size (pt)", 4.0, 96.0, 0.5, false);
		NumberBox headingSize = Number("Heading size (pt)", 4.0, 96.0, 0.5, false);
		NumberBox titleSize = Number("Title size (pt)", 4.0, 96.0, 1.0, false);
		NumberBox spacing = Number("Row spacing (x text size)", 1.1, 4.0, 0.05, false);
		CheckBox scale = Check("Shrink the sizes on sheets narrower than 34 in");
		CheckBox wrap = Check("Wrap long descriptions onto more lines");
		CheckBox sequence = Check("Show the sequence number column");
		NumberBox sequenceWidth = Number("Sequence no.", 0.0, 60.0, 0.05, true);
		NumberBox numberWidth = Number("Drawing no.", 0.0, 60.0, 0.05, true);
		NumberBox descriptionWidth = Number("Description", 0.0, 60.0, 0.25, true);
		NumberBox gap = Number("Space between columns", 0.0, 60.0, 0.25, true);
		NumberBox leftMargin = Number("Left", 0.0, 60.0, 0.25, true);
		NumberBox topMargin = Number("Top", 0.0, 60.0, 0.25, true);
		NumberBox rightMargin = Number("Right", 0.0, 60.0, 0.25, true);
		NumberBox bottomMargin = Number("Bottom", 0.0, 60.0, 0.25, true);
		TextBox title = Text("Title of the sheet");
		TextBox sequenceHeading = Text("Sequence heading");
		TextBox numberHeading = Text("Drawing number heading");
		TextBox descriptionHeading = Text("Description heading");
		ComboBox highlight = new ComboBox { Header = "Entries to check (orange) and entries not found (yellow)", HorizontalAlignment = HorizontalAlignment.Stretch };
		highlight.Items.Add("Highlight on top of the text (delete it once checked)");
		highlight.Items.Add("Fill colour of the text box");
		highlight.Items.Add("No highlighting");
		CheckBox ask = Check("Show this window, with the entries read, before each index is saved");
		Button reset = new Button { Content = "Reset to defaults" };

		Image picture = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
		// On top of the picture, and exactly its size: the area the table may use, and the rectangle being drawn.
		Canvas overlay = new Canvas { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), IsHitTestVisible = false, Visibility = Visibility.Collapsed };
		Grid sheetHolder = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
		sheetHolder.Children.Add(picture);
		sheetHolder.Children.Add(overlay);
		ScrollViewer viewer = new ScrollViewer
		{
			Content = sheetHolder,
			ZoomMode = ZoomMode.Enabled,
			MinZoomFactor = 1f,
			MaxZoomFactor = 8f,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollMode = ScrollMode.Auto,
			VerticalScrollMode = ScrollMode.Auto
		};
		viewer.SizeChanged += (object s, SizeChangedEventArgs a) =>
		{
			picture.MaxWidth = Math.Max(50.0, a.NewSize.Width - 4.0);
			picture.MaxHeight = Math.Max(50.0, a.NewSize.Height - 4.0);
		};
		Border frame = new Border
		{
			Child = viewer,
			BorderThickness = new Thickness(1.0),
			BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 96, 96, 96)),
			Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 128, 128, 128))
		};
		Button previous = new Button { Content = "\u25C0" };
		Button next = new Button { Content = "\u25B6" };
		TextBlock sheetLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center, MinWidth = 96.0, TextAlignment = TextAlignment.Center };
		Button zoomOut = new Button { Content = "\u2212" };
		Button zoomIn = new Button { Content = "+" };
		Button zoomFit = new Button { Content = "Fit" };
		ToolTipService.SetToolTip(previous, "Previous index sheet");
		ToolTipService.SetToolTip(next, "Next index sheet");
		ToolTipService.SetToolTip(zoomOut, "Zoom out");
		ToolTipService.SetToolTip(zoomIn, "Zoom in (or Ctrl + mouse wheel)");
		ToolTipService.SetToolTip(zoomFit, "Show the whole sheet");
		TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.85 };
		ProgressRing busy = new ProgressRing { IsActive = false, Width = 20.0, Height = 20.0, VerticalAlignment = VerticalAlignment.Center };

		// The area tools stay out of the way until asked for.
		Microsoft.UI.Xaml.Controls.Primitives.ToggleButton editArea = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = "Edit area" };
		Microsoft.UI.Xaml.Controls.Primitives.ToggleButton addArea = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = "Add", IsChecked = true };
		Microsoft.UI.Xaml.Controls.Primitives.ToggleButton removeArea = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { Content = "Remove" };
		Button undoArea = new Button { Content = "Undo" };
		Button resetArea = new Button { Content = "Reset area" };
		TextBlock areaHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12.0, VerticalAlignment = VerticalAlignment.Center };
		ToolTipService.SetToolTip(editArea, "Show the area the index table may use, and add to it or take from it");
		ToolTipService.SetToolTip(addArea, "Drag a rectangle on the sheet to add it to the area");
		ToolTipService.SetToolTip(removeArea, "Drag a rectangle on the sheet to take it out of the area");
		ToolTipService.SetToolTip(undoArea, "Take back the last rectangle");
		ToolTipService.SetToolTip(resetArea, "Go back to the area found on the template");
		Grid areaTools = new Grid { ColumnSpacing = 6.0, Visibility = Visibility.Collapsed };
		List<IndexAreaEdit> areaEdits = new List<IndexAreaEdit>();
		IndexLayoutResult? shown = null;
		(double X, double Y)? dragFrom = null;
		Microsoft.UI.Xaml.Shapes.Rectangle? rubber = null;

		void ShowAreaState()
		{
			undoArea.IsEnabled = areaEdits.Count > 0;
			resetArea.IsEnabled = areaEdits.Count > 0;
			areaHint.Text = (areaEdits.Count == 0 ? "The shaded area is what the program found free on the template. " : $"The shaded area includes {areaEdits.Count} change{(areaEdits.Count == 1 ? "" : "s")} of yours. ")
				+ "Drag a rectangle on the sheet to add to it or take from it. Corners snap to its edges; nothing reaches past the margins (dashed), and a side drawn up to a margin moves with that margin. It is remembered for this template and drawing set.";
		}

		// Sheet points to overlay units.
		double OverlayScale() => shown == null || shown.PageWidth <= 0.0 || overlay.ActualWidth < 1.0 ? 0.0 : overlay.ActualWidth / shown.PageWidth;

		void DrawOverlay()
		{
			overlay.Children.Clear();
			rubber = null;
			double k = OverlayScale();
			if (editArea.IsChecked != true || shown == null || k <= 0.0)
			{
				return;
			}
			SolidColorBrush shade = new SolidColorBrush(Windows.UI.Color.FromArgb(48, 0, 120, 215));
			SolidColorBrush edge = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 99, 177));
			foreach ((double x1, double y1, double x2, double y2) in shown.Area.Pieces())
			{
				Microsoft.UI.Xaml.Shapes.Rectangle piece = new Microsoft.UI.Xaml.Shapes.Rectangle { Width = (x2 - x1) * k, Height = (y2 - y1) * k, Fill = shade, IsHitTestVisible = false };
				Canvas.SetLeft(piece, x1 * k);
				Canvas.SetTop(piece, y1 * k);
				overlay.Children.Add(piece);
			}
			foreach ((double x1, double y1, double x2, double y2) in shown.Area.Outline())
			{
				overlay.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = x1 * k, Y1 = y1 * k, X2 = x2 * k, Y2 = y2 * k, Stroke = edge, StrokeThickness = 1.5, IsHitTestVisible = false });
			}
			// The margins: as far as the area can go.
			(double Left, double Top, double Right, double Bottom) m = shown.Margins;
			if (m.Right > m.Left && m.Bottom > m.Top)
			{
				Microsoft.UI.Xaml.Shapes.Rectangle limit = new Microsoft.UI.Xaml.Shapes.Rectangle
				{
					Width = (m.Right - m.Left) * k,
					Height = (m.Bottom - m.Top) * k,
					Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(200, 96, 96, 96)),
					StrokeThickness = 1.0,
					StrokeDashArray = new DoubleCollection { 6.0, 4.0 },
					IsHitTestVisible = false
				};
				Canvas.SetLeft(limit, m.Left * k);
				Canvas.SetTop(limit, m.Top * k);
				overlay.Children.Add(limit);
			}
		}

		// Where the pointer is on the sheet, in points: kept inside the margins and pulled onto a nearby edge of the area or margin.
		(double X, double Y) SheetPoint(Windows.Foundation.Point position)
		{
			double k = OverlayScale();
			double reach = 8.0 / (k * Math.Max(0.1, viewer.ZoomFactor));
			(double Left, double Top, double Right, double Bottom) m = shown!.Margins;
			double x = Math.Min(Math.Max(position.X / k, m.Left), Math.Max(m.Left, m.Right)), y = Math.Min(Math.Max(position.Y / k, m.Top), Math.Max(m.Top, m.Bottom));
			return (Snap(shown.Area.Xs.Append(m.Left).Append(m.Right), x), Snap(shown.Area.Ys.Append(m.Top).Append(m.Bottom), y));

			double Snap(IEnumerable<double> lines, double value)
			{
				double best = value, distance = reach;
				foreach (double line in lines)
				{
					if (Math.Abs(line - value) <= distance)
					{
						best = line;
						distance = Math.Abs(line - value);
					}
				}
				return best;
			}
		}

		void ShowRubber((double X, double Y) to)
		{
			double k = OverlayScale();
			if (dragFrom == null || k <= 0.0)
			{
				return;
			}
			if (rubber == null)
			{
				bool adding = addArea.IsChecked == true;
				Windows.UI.Color color = adding ? Windows.UI.Color.FromArgb(255, 16, 124, 16) : Windows.UI.Color.FromArgb(255, 196, 43, 28);
				rubber = new Microsoft.UI.Xaml.Shapes.Rectangle
				{
					Stroke = new SolidColorBrush(color),
					StrokeThickness = 2.0,
					StrokeDashArray = new DoubleCollection { 4.0, 3.0 },
					Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(56, color.R, color.G, color.B)),
					IsHitTestVisible = false
				};
				overlay.Children.Add(rubber);
			}
			rubber.Width = Math.Abs(to.X - dragFrom.Value.X) * k;
			rubber.Height = Math.Abs(to.Y - dragFrom.Value.Y) * k;
			Canvas.SetLeft(rubber, Math.Min(to.X, dragFrom.Value.X) * k);
			Canvas.SetTop(rubber, Math.Min(to.Y, dragFrom.Value.Y) * k);
		}

		IndexLayoutSettings Read()
		{
			IndexLayoutSettings s = new IndexLayoutSettings
			{
				Columns = (int)Math.Round(Value(columns, 0.0)),
				Font = font.SelectedItem as string ?? "Arial",
				TextSize = Value(textSize, 12.0),
				HeadingSize = Value(headingSize, 12.0),
				TitleSize = Value(titleSize, 20.0),
				LineSpacing = Value(spacing, 1.5),
				ScaleToSheet = scale.IsChecked == true,
				WrapDescriptions = wrap.IsChecked == true,
				ShowSequence = sequence.IsChecked == true,
				SequenceWidth = Value(sequenceWidth, 0.0),
				NumberWidth = Value(numberWidth, 0.0),
				DescriptionWidth = Value(descriptionWidth, 0.0),
				ColumnGap = Value(gap, 0.0),
				LeftMargin = Optional(leftMargin),
				TopMargin = Optional(topMargin),
				RightMargin = Optional(rightMargin),
				BottomMargin = Optional(bottomMargin),
				Title = title.Text ?? string.Empty,
				SequenceHeading = sequenceHeading.Text ?? string.Empty,
				NumberHeading = numberHeading.Text ?? string.Empty,
				DescriptionHeading = descriptionHeading.Text ?? string.Empty,
				Highlight = (IndexHighlight)Math.Clamp(highlight.SelectedIndex, 0, 2),
				AskBeforeSaving = LayoutSetting.AskBeforeSaving,
				Area = areaEdits.ToArray()
			};
			return s.Clamped();
		}

		void Fill(IndexLayoutSettings s)
		{
			filling = true;
			columns.Value = s.Columns > 0 ? s.Columns : double.NaN;
			font.SelectedIndex = Math.Max(0, Array.FindIndex(IndexFonts, name => string.Equals(name, s.Font, StringComparison.OrdinalIgnoreCase)));
			textSize.Value = s.TextSize;
			areaEdits = s.Area.ToList();
			ShowAreaState();
			headingSize.Value = s.HeadingSize;
			titleSize.Value = s.TitleSize;
			spacing.Value = s.LineSpacing;
			scale.IsChecked = s.ScaleToSheet;
			wrap.IsChecked = s.WrapDescriptions;
			sequence.IsChecked = s.ShowSequence;
			sequenceWidth.Value = s.SequenceWidth > 0.0 ? s.SequenceWidth : double.NaN;
			numberWidth.Value = s.NumberWidth > 0.0 ? s.NumberWidth : double.NaN;
			descriptionWidth.Value = s.DescriptionWidth > 0.0 ? s.DescriptionWidth : double.NaN;
			gap.Value = s.ColumnGap > 0.0 ? s.ColumnGap : double.NaN;
			leftMargin.Value = s.LeftMargin ?? double.NaN;
			topMargin.Value = s.TopMargin ?? double.NaN;
			rightMargin.Value = s.RightMargin ?? double.NaN;
			bottomMargin.Value = s.BottomMargin ?? double.NaN;
			title.Text = s.Title;
			sequenceHeading.Text = s.SequenceHeading;
			numberHeading.Text = s.NumberHeading;
			descriptionHeading.Text = s.DescriptionHeading;
			highlight.SelectedIndex = (int)s.Highlight;
			ask.IsChecked = s.AskBeforeSaving;
			filling = false;
		}

		// The picture follows the controls a moment after the last change; while one is being drawn, the next waits its turn.
		bool closed = false;
		bool drawing = false;
		bool stale = false;
		DispatcherTimer pause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250.0) };

		async Task DrawAsync()
		{
			if (drawing)
			{
				stale = true;
				return;
			}
			drawing = true;
			busy.IsActive = true;
			try
			{
				do
				{
					stale = false;
					IndexLayoutSettings settings = Read();
					int wanted = sheet;
					IndexPreviewPicture drawn = await Task.Run(() => DrawIndexPreview(source, settings, wanted));
					if (closed)
					{
						return;
					}
					sheets = drawn.Sheets;
					sheet = drawn.Sheet;
					sheetLabel.Text = $"Sheet {sheet + 1} of {sheets}";
					previous.IsEnabled = sheet > 0;
					next.IsEnabled = sheet < sheets - 1;
					if (drawn.Bmp != null)
					{
						BitmapImage bitmap = new BitmapImage();
						using InMemoryRandomAccessStream stream = new InMemoryRandomAccessStream();
						using (DataWriter writer = new DataWriter(stream))
						{
							writer.WriteBytes(drawn.Bmp);
							await writer.StoreAsync();
							writer.DetachStream();
						}
						stream.Seek(0UL);
						await bitmap.SetSourceAsync(stream);
						picture.Source = bitmap;
					}
					shown = drawn.Layout;
					DrawOverlay();
					status.Text = DescribeIndexPreview(source, settings, drawn);
				}
				while (stale && !closed);
			}
			catch (Exception ex)
			{
				status.Text = "The picture could not be drawn: " + ex.Message;
			}
			finally
			{
				drawing = false;
				busy.IsActive = false;
			}
		}

		pause.Tick += async (object? s, object a) =>
		{
			pause.Stop();
			await DrawAsync();
		};

		void Changed()
		{
			if (filling || closed)
			{
				return;
			}
			pause.Stop();
			pause.Start();
		}

		foreach (NumberBox box in new[] { columns, textSize, headingSize, titleSize, spacing, sequenceWidth, numberWidth, descriptionWidth, gap, leftMargin, topMargin, rightMargin, bottomMargin })
		{
			box.ValueChanged += (NumberBox s, NumberBoxValueChangedEventArgs a) => Changed();
		}

		// The area: shown and changed only while "Edit area" is on.
		editArea.Click += (object s, RoutedEventArgs a) =>
		{
			bool on = editArea.IsChecked == true;
			areaTools.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
			overlay.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
			overlay.IsHitTestVisible = on;
			dragFrom = null;
			DrawOverlay();
		};
		addArea.Click += (object s, RoutedEventArgs a) =>
		{
			addArea.IsChecked = true;
			removeArea.IsChecked = false;
		};
		removeArea.Click += (object s, RoutedEventArgs a) =>
		{
			removeArea.IsChecked = true;
			addArea.IsChecked = false;
		};
		async Task AreaChangedAsync()
		{
			ShowAreaState();
			sheet = Math.Min(sheet, Math.Max(0, sheets - 1));
			pause.Stop();
			await DrawAsync();
		}
		undoArea.Click += async (object s, RoutedEventArgs a) =>
		{
			if (areaEdits.Count > 0)
			{
				areaEdits.RemoveAt(areaEdits.Count - 1);
				await AreaChangedAsync();
			}
		};
		resetArea.Click += async (object s, RoutedEventArgs a) =>
		{
			areaEdits.Clear();
			await AreaChangedAsync();
		};
		overlay.SizeChanged += (object s, SizeChangedEventArgs a) => DrawOverlay();
		overlay.PointerPressed += (object s, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs a) =>
		{
			if (shown == null || OverlayScale() <= 0.0 || !a.GetCurrentPoint(overlay).Properties.IsLeftButtonPressed)
			{
				return;
			}
			dragFrom = SheetPoint(a.GetCurrentPoint(overlay).Position);
			overlay.CapturePointer(a.Pointer);
			a.Handled = true;
		};
		overlay.PointerMoved += (object s, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs a) =>
		{
			if (dragFrom != null && shown != null)
			{
				ShowRubber(SheetPoint(a.GetCurrentPoint(overlay).Position));
				a.Handled = true;
			}
		};
		overlay.PointerReleased += async (object s, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs a) =>
		{
			if (dragFrom == null || shown == null)
			{
				return;
			}
			(double X, double Y) from = dragFrom.Value, to = SheetPoint(a.GetCurrentPoint(overlay).Position);
			dragFrom = null;
			overlay.ReleasePointerCapture(a.Pointer);
			a.Handled = true;
			if (rubber != null)
			{
				overlay.Children.Remove(rubber);
				rubber = null;
			}
			// A click, or a sliver, changes nothing. What is drawn stays inside the margins, and a side on a margin follows it from then on.
			if (IndexAreaEdit.Drawn(addArea.IsChecked == true, from.X, from.Y, to.X, to.Y, shown.Margins) is IndexAreaEdit made)
			{
				areaEdits.Add(made);
				await AreaChangedAsync();
			}
		};
		overlay.PointerCaptureLost += (object s, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs a) =>
		{
			if (dragFrom != null)
			{
				dragFrom = null;
				DrawOverlay();
			}
		};
		foreach (CheckBox box in new[] { scale, wrap, sequence })
		{
			box.Checked += (object s, RoutedEventArgs a) => Changed();
			box.Unchecked += (object s, RoutedEventArgs a) => Changed();
		}
		foreach (TextBox box in new[] { title, sequenceHeading, numberHeading, descriptionHeading })
		{
			box.TextChanged += (object s, TextChangedEventArgs a) => Changed();
		}
		font.SelectionChanged += (object s, SelectionChangedEventArgs a) => Changed();
		highlight.SelectionChanged += (object s, SelectionChangedEventArgs a) => Changed();
		reset.Click += (object s, RoutedEventArgs a) =>
		{
			Fill(new IndexLayoutSettings { AskBeforeSaving = LayoutSetting.AskBeforeSaving });
			sheet = 0;
			Changed();
		};
		previous.Click += async (object s, RoutedEventArgs a) =>
		{
			sheet = Math.Max(0, sheet - 1);
			await DrawAsync();
		};
		next.Click += async (object s, RoutedEventArgs a) =>
		{
			sheet = Math.Min(sheets - 1, sheet + 1);
			await DrawAsync();
		};
		zoomIn.Click += (object s, RoutedEventArgs a) => viewer.ChangeView(null, null, Math.Min(viewer.MaxZoomFactor, viewer.ZoomFactor * 1.5f));
		zoomOut.Click += (object s, RoutedEventArgs a) => viewer.ChangeView(null, null, Math.Max(viewer.MinZoomFactor, viewer.ZoomFactor / 1.5f));
		zoomFit.Click += (object s, RoutedEventArgs a) => viewer.ChangeView(0.0, 0.0, 1f);

		StackPanel controls = new StackPanel { Spacing = 8.0 };
		controls.Children.Add(Section("Table"));
		controls.Children.Add(Pair(columns, font));
		controls.Children.Add(Pair(textSize, headingSize));
		controls.Children.Add(Pair(titleSize, spacing));
		controls.Children.Add(Hint(IndexFonts.Contains(NarrowFont) ? "For narrower lettering choose the font " + NarrowFont + ": it stays narrow when an entry is edited in the PDF." : "A narrow font (" + NarrowFont + ") is offered here on computers where it is installed; it comes with Microsoft Office."));
		controls.Children.Add(scale);
		controls.Children.Add(wrap);
		controls.Children.Add(sequence);
		controls.Children.Add(Section("Widths in inches"));
		controls.Children.Add(Hint("Leave a box empty and the program fits the width to the entries and the sheet."));
		controls.Children.Add(Pair(sequenceWidth, numberWidth));
		controls.Children.Add(Pair(descriptionWidth, gap));
		controls.Children.Add(Section("Margins in inches from the edge of the sheet"));
		controls.Children.Add(Hint("Leave a box empty and the program keeps the table inside the border of the template and clear of its title block."));
		controls.Children.Add(Pair(leftMargin, rightMargin));
		controls.Children.Add(Pair(topMargin, bottomMargin));
		controls.Children.Add(Section("Wording"));
		controls.Children.Add(title);
		controls.Children.Add(Pair(sequenceHeading, numberHeading));
		controls.Children.Add(descriptionHeading);
		controls.Children.Add(Section("Entries to check"));
		controls.Children.Add(highlight);
		controls.Children.Add(Hint("Every entry of the index is a text box that can be edited in the PDF. With the first choice, the orange or yellow mark is a highlight of its own on top of the text box: click it and press Delete, or select all markups with the subject \"" + IndexSheetWriter.CheckSubject + "\" in the markups list and delete them together."));
		controls.Children.Add(reset);

		StackPanel bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
		bar.Children.Add(previous);
		bar.Children.Add(sheetLabel);
		bar.Children.Add(next);
		bar.Children.Add(new Border { Width = 12.0 });
		bar.Children.Add(zoomOut);
		bar.Children.Add(zoomIn);
		bar.Children.Add(zoomFit);
		bar.Children.Add(new Border { Width = 12.0 });
		bar.Children.Add(editArea);
		bar.Children.Add(busy);

		areaTools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
		areaTools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		StackPanel areaButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6.0 };
		areaButtons.Children.Add(addArea);
		areaButtons.Children.Add(removeArea);
		areaButtons.Children.Add(undoArea);
		areaButtons.Children.Add(resetArea);
		areaTools.Children.Add(areaButtons);
		Grid.SetColumn(areaHint, 1);
		areaTools.Children.Add(areaHint);

		Grid right = new Grid { RowSpacing = 8.0 };
		right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
		right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
		right.Children.Add(bar);
		Grid.SetRow(areaTools, 1);
		right.Children.Add(areaTools);
		Grid.SetRow(frame, 2);
		right.Children.Add(frame);
		Grid.SetRow(status, 3);
		right.Children.Add(status);

		ScrollViewer left = new ScrollViewer
		{
			Content = controls,
			VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
			HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
			Padding = new Thickness(0.0, 0.0, 16.0, 0.0)
		};
		Grid body = new Grid { ColumnSpacing = 16.0 };
		body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(380.0) });
		body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
		body.Children.Add(left);
		Grid.SetColumn(right, 1);
		body.Children.Add(right);

		Fill(LayoutSetting);
		bool saved = false;
		Task<bool> popup = ShowPopupWindowAsync("Index sheet layout", null, body, beforeSaving ? "Use this layout" : "Save", beforeSaving ? "Keep the layout as it was" : "Cancel", 1280.0, 820.0, onPrimary: () =>
		{
			LayoutSetting = Read();
			SaveIndexLayout(LayoutSetting);
			string? key = beforeSaving ? _layoutKey : LayoutKeyFor(PdfPathTextBox.Text, CombinedSetPathTextBox.Text);
			_areaKey = key;
			RememberLayoutFor(key);
			SyncPreviewLayoutBox();
			saved = true;
		}, scrollBody: false);
		await DrawAsync();
		await popup;
		closed = true;
		pause.Stop();
		return saved;

		static NumberBox Number(string header, double minimum, double maximum, double step, bool automatic)
		{
			NumberBox box = new NumberBox
			{
				Header = header,
				Minimum = minimum,
				Maximum = maximum,
				SmallChange = step,
				LargeChange = step * 4.0,
				SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
				HorizontalAlignment = HorizontalAlignment.Stretch,
				NumberFormatter = new DecimalFormatter
				{
					IntegerDigits = 1,
					FractionDigits = 0,
					NumberRounder = new IncrementNumberRounder { Increment = 0.01, RoundingAlgorithm = RoundingAlgorithm.RoundHalfUp }
				}
			};
			if (automatic)
			{
				box.PlaceholderText = "Automatic";
			}
			return box;
		}

		static double Value(NumberBox box, double fallback) => double.IsNaN(box.Value) ? fallback : box.Value;

		static double? Optional(NumberBox box) => double.IsNaN(box.Value) ? null : box.Value;

		static CheckBox Check(string text) => new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } };

		static TextBox Text(string header) => new TextBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };

		static TextBlock Section(string text) => new TextBlock { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0.0, 8.0, 0.0, 0.0) };

		static TextBlock Hint(string text) => new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12.0 };

		static Grid Pair(FrameworkElement first, FrameworkElement second)
		{
			Grid grid = new Grid { ColumnSpacing = 10.0 };
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
			grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
			grid.Children.Add(first);
			Grid.SetColumn(second, 1);
			grid.Children.Add(second);
			return grid;
		}
	}

	internal const string IndexSelfTestSwitch = "--index-selftest";

	// Writes the index sheets for sample entries without any window, to check the whole path from template to PDF:
	//   --index-selftest <template.pdf> <output.pdf> <report.txt> [rows=N] [Index.Key=value ...]
	// With fields=x1,y1,x2,y2;x1,y1,x2,y2;x1,y1,x2,y2 (number; discipline; title) the first page of <template.pdf> is first made into a
	// template with those three fields (blank=width,height uses an empty bordered sheet instead; savetemplate=path keeps the template).
	// A picture of the first sheet is written next to the output (.bmp).
	internal static int RunIndexSelfTest(string[] args)
	{
		if (args.Length < 4)
		{
			return 64;
		}
		System.Text.StringBuilder report = new System.Text.StringBuilder();
		int code = 0;
		string? made = null;
		try
		{
			string template = args[1], output = args[2];
			Dictionary<string, string> store = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			foreach (string arg in args.Skip(4))
			{
				string[] parts = arg.Split('=', 2);
				if (parts.Length == 2)
				{
					store[parts[0].Trim()] = parts[1].Trim();
				}
			}
			IndexLayoutSettings settings = IndexLayoutSettings.ReadFrom(store);
			List<DrawingIndexItem> rows = SampleIndexRows();
			if (store.TryGetValue("rows", out string? wanted) && int.TryParse(wanted, out int count) && count > 0)
			{
				List<DrawingIndexItem> sample = rows;
				rows = Enumerable.Range(0, count).Select(i => CopyRow(sample[i % sample.Count])).ToList();
			}
			if (GlobalFontSettings.FontResolver == null)
			{
				GlobalFontSettings.FontResolver = new SystemFontResolver();
			}
			if (store.TryGetValue("fields", out string? fields))
			{
				made = Path.Combine(Path.GetTempPath(), $"AutoDIS_selftest_template_{Guid.NewGuid():N}.pdf");
				using PdfSharp.Pdf.PdfDocument to = new PdfSharp.Pdf.PdfDocument();
				PdfSharp.Pdf.PdfPage page;
				if (store.TryGetValue("blank", out string? blank))
				{
					// blank=width,height: an empty sheet with a border and a title block strip down its right side.
					double[] sheet = blank.Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
					page = to.AddPage();
					page.Width = XUnit.FromPoint(sheet[0]);
					page.Height = XUnit.FromPoint(sheet[1]);
					using XGraphics drawing = XGraphics.FromPdfPage(page);
					XPen pen = new XPen(XColors.Black, 2.0);
					drawing.DrawRectangle(pen, 36.0, 36.0, sheet[0] - 72.0, sheet[1] - 72.0);
					drawing.DrawLine(pen, sheet[0] - 480.0, 36.0, sheet[0] - 480.0, sheet[1] - 36.0);
				}
				else
				{
					using PdfSharp.Pdf.PdfDocument from = PdfReader.Open(template, PdfDocumentOpenMode.Import);
					page = to.AddPage(from.Pages[0]);
				}
				PdfArray widgets = new PdfArray(to);
				string[] names = { "SheetID", "SheetDisc", "SheetTitle" };
				string[] boxes = fields.Split(';');
				for (int i = 0; i < names.Length && i < boxes.Length; i++)
				{
					double[] v = boxes[i].Split(',').Select(s => double.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
					PdfDictionary widget = new PdfDictionary(to);
					widget.Elements.SetName("/Type", "/Annot");
					widget.Elements.SetName("/Subtype", "/Widget");
					widget.Elements.SetName("/FT", "/Tx");
					widget.Elements.SetString("/T", names[i]);
					PdfArray rect = new PdfArray(to);
					foreach (double value in v)
					{
						rect.Elements.Add(new PdfReal(value));
					}
					widget.Elements["/Rect"] = rect;
					to.Internals.AddObject(widget);
					widgets.Elements.Add(widget.Reference);
				}
				page.Elements["/Annots"] = widgets;
				to.Save(made);
				template = made;
				if (store.TryGetValue("savetemplate", out string? keep))
				{
					File.Copy(made, keep, true);
				}
			}
			string log = GetLogFilePath("export_log.txt");
			string? normalized = NormalizeTemplateRotationIfNeeded(template, log);
			string path = normalized ?? template;
			IndexMargins margins;
			if (TryGetTemplateFieldRects(path, out FieldRect number, out FieldRect discipline, out FieldRect title, out FieldRect? _, out string problem))
			{
				margins = EstimateIndexMargins(path, number, discipline, title, log);
			}
			else
			{
				report.AppendLine("template fields not found (" + problem + "); plain margins are used");
				margins = new IndexMargins(true, 36.0, 36.0, 36.0, 36.0, 36.0, null);
			}
			report.AppendLine(FormattableString.Invariant($"margins: left {margins.Left:0.#}, top {margins.Top:0.#}, right {margins.Right:0.#}, bottom {margins.Bottom:0.#}, raised bottom {margins.RaisedBottom:0.#}, obstacle {margins.ObstacleLeft?.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) ?? "none"}, full width {margins.FullWidth}"));
			var timer = System.Diagnostics.Stopwatch.StartNew();
			ExportResultsToPdf(rows, path, output, out List<DrawingIndexItem> written, margins.FullWidth, margins.Bottom, margins.Left, null, false, true, margins.Top, margins.Right, margins.RaisedBottom, null, default, margins.ObstacleLeft, settings.Font, P_24: settings, P_25: margins.OpenAbove);
			report.AppendLine($"export: {written.Count} rows in {timer.ElapsedMilliseconds} ms");
			using (PdfSharp.Pdf.PdfDocument check = PdfReader.Open(output, PdfDocumentOpenMode.Import))
			{
				report.AppendLine($"pages: {check.PageCount}");
				for (int i = 0; i < check.PageCount; i++)
				{
					PdfItem? item = check.Pages[i].Elements["/Annots"];
					PdfArray? list = item as PdfArray ?? (item as PdfSharp.Pdf.Advanced.PdfReference)?.Value as PdfArray;
					Dictionary<string, int> kinds = new Dictionary<string, int>();
					int locked = 0;
					foreach (PdfItem element in list?.Elements.ToArray() ?? Array.Empty<PdfItem>())
					{
						PdfDictionary? annotation = (element as PdfSharp.Pdf.Advanced.PdfReference)?.Value as PdfDictionary ?? element as PdfDictionary;
						if (annotation == null)
						{
							continue;
						}
						string kind = annotation.Elements.GetName("/Subtype");
						kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
						if (kind == "/FreeText" && (annotation.Elements.GetInteger("/F") & 128) != 0)
						{
							locked++;
						}
					}
					report.AppendLine($"page {i + 1}: " + string.Join(", ", kinds.OrderBy(pair => pair.Key).Select(pair => $"{pair.Value} {pair.Key}")) + $"; locked text boxes: {locked}");
				}
			}
			timer.Restart();
			IndexPreviewPicture picture = DrawIndexPreview(new IndexPreviewSource { TemplatePath = path, Margins = margins, Rows = rows, Sample = true }, settings, 0);
			report.AppendLine($"preview: {(picture.Bmp == null ? "none" : picture.Bmp.Length + " bytes")} in {timer.ElapsedMilliseconds} ms, {picture.Sheets} sheet(s){(picture.Problem == null ? "" : ", problem: " + picture.Problem)}");
			if (picture.Bmp != null)
			{
				File.WriteAllBytes(Path.ChangeExtension(output, ".bmp"), picture.Bmp);
			}
			report.AppendLine(DescribeIndexPreview(new IndexPreviewSource { TemplatePath = path, Margins = margins, Rows = rows, Sample = true }, settings, picture));
			if (normalized != null)
			{
				FileHygiene.DeleteQuietly(normalized);
			}
		}
		catch (Exception ex)
		{
			report.AppendLine("FAILED: " + ex);
			code = 1;
		}
		finally
		{
			if (made != null)
			{
				FileHygiene.DeleteQuietly(made);
			}
		}
		try
		{
			File.WriteAllText(args[3], report.ToString());
		}
		catch (Exception)
		{
			code = code == 0 ? 2 : code;
		}
		return code;
	}

	// The check box on the main page follows the setting.
	private void SyncPreviewLayoutBox()
	{
		_settingPreviewBox = true;
		PreviewLayoutCheckBox.IsChecked = LayoutSetting.AskBeforeSaving;
		_settingPreviewBox = false;
	}

	private static string DescribeIndexPreview(IndexPreviewSource source, IndexLayoutSettings settings, IndexPreviewPicture drawn)
	{
		List<string> parts = new List<string>();
		if (drawn.Layout is IndexLayoutResult layout)
		{
			parts.Add(FormattableString.Invariant($"{source.Rows.Count} {(source.Sample ? "sample entries" : "entries")} on {drawn.Sheets} index sheet{(drawn.Sheets == 1 ? "" : "s")}. Columns: sequence {layout.SequenceWidth / 72.0:0.##} in, drawing number {layout.NumberWidth / 72.0:0.##} in, description {layout.DescriptionWidth / 72.0:0.##} in, {layout.Gap / 72.0:0.##} in apart; rows {layout.RowHeight / 72.0:0.###} in high."));
			if (layout.Scale < 0.999)
			{
				parts.Add(FormattableString.Invariant($"The sheet is narrower than 34 in, so the sizes are at {layout.Scale * 100.0:0}% (text {settings.TextSize * layout.Scale:0.#} pt)."));
			}
			if (layout.TooWide)
			{
				parts.Add("The columns are wider than the space between the margins: use fewer columns, a narrower description or smaller text.");
			}
			if (settings.Area.Count > 0)
			{
				parts.Add($"The area for the table carries {settings.Area.Count} change{(settings.Area.Count == 1 ? "" : "s")} made by hand (Edit area).");
			}
		}
		if (drawn.Problem != null)
		{
			parts.Add("The picture could not be drawn: " + drawn.Problem + ".");
		}
		if (source.Sample)
		{
			parts.Add("These are sample entries; after an index has been made in this session, its entries are shown instead.");
		}
		if (source.TemplatePath == null)
		{
			parts.Add("No template is selected, so a blank 22 x 34 in sheet is shown.");
		}
		else if (source.Margins == null)
		{
			parts.Add("The template's fields were not found, so its border and title block are not taken into account here.");
		}
		return string.Join(" ", parts);
	}
}
