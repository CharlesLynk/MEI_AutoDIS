using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MbrohDrawingIndexCreator
{
	// Everything the app asks of a sheet PDF while reading a set goes through PDFium (Google's open-source PDF engine): the page's size,
	// the characters of its text layer near the template's fields, and pictures of those regions for OCR. PDFium parses a page in native
	// code (10-100 ms for a dense CAD sheet, where a managed parser took several times that and filled the heap), draws only what lies
	// inside the region asked for, and decodes the JBIG2 scans other renderers draw blank.
	// PDFium is not thread-safe, so everything here runs under one lock; the helper processes each have their own copy. The page used
	// last stays loaded, so reading its text and then drawing it parses the page once.
	internal static unsafe class PdfiumPages
	{
		private sealed class OpenDocument
		{
			internal IntPtr Handle;
			internal SafeFileHandle? File;
			internal PdfiumNative.FileAccess* Access;
			internal GCHandle Self;
		}

		private static readonly object Gate = new object();
		private static readonly Dictionary<string, OpenDocument> Documents = new Dictionary<string, OpenDocument>(StringComparer.OrdinalIgnoreCase);
		private static bool _initialised;
		private static bool _unavailable;
		private static OpenDocument? _pageDocument;
		private static int _pageIndex = -1;
		private static IntPtr _page;
		private static IntPtr _textPage;

		// Page count of a file, or -1 with the reason.
		internal static int PageCount(string path, out string? error)
		{
			lock (Gate)
			{
				try
				{
					OpenDocument? document = Open(path, out error);
					return document == null ? -1 : PdfiumNative.FPDF_GetPageCount(document.Handle);
				}
				catch (Exception ex) when (IsLoadFailure(ex))
				{
					Unavailable(ex, out error);
					return -1;
				}
			}
		}

		// The page's size, the characters of its text layer that lie in one of the windows (all of them when there are no windows) and
		// the pictures placed there. Null when the page cannot be opened.
		internal static PageText? ReadText(string path, int pageIndex, IReadOnlyList<FieldRect> windows, out string? error)
		{
			lock (Gate)
			{
				try
				{
					if (!LoadPage(path, pageIndex, out error))
					{
						return null;
					}
					return ReadLoadedPage(windows);
				}
				catch (Exception ex) when (IsLoadFailure(ex))
				{
					Unavailable(ex, out error);
					return null;
				}
			}
		}

		// Region in points of the displayed page, origin bottom-left (the same space as the template's field boxes).
		internal static GrayImage? Render(string path, int pageIndex, double x1, double y1, double x2, double y2, double dpi, out string? error)
		{
			lock (Gate)
			{
				try
				{
					if (!LoadPage(path, pageIndex, out error))
					{
						return null;
					}
					return Draw(x1, y1, x2, y2, dpi, out error);
				}
				catch (Exception ex) when (IsLoadFailure(ex))
				{
					Unavailable(ex, out error);
					return null;
				}
			}
		}

		// The whole page in colour, `longSide` pixels along its longer side: BGRA bytes, top row first.
		internal static byte[]? RenderColor(string path, int pageIndex, int longSide, out int width, out int height, out string? error)
		{
			width = 0;
			height = 0;
			lock (Gate)
			{
				try
				{
					if (!LoadPage(path, pageIndex, out error))
					{
						return null;
					}
					double pageWidth = PdfiumNative.FPDF_GetPageWidth(_page), pageHeight = PdfiumNative.FPDF_GetPageHeight(_page);
					if (pageWidth <= 0.0 || pageHeight <= 0.0)
					{
						error = "the page has no size";
						return null;
					}
					float scale = (float)(longSide / Math.Max(pageWidth, pageHeight));
					width = Math.Max(1, (int)Math.Round(pageWidth * scale));
					height = Math.Max(1, (int)Math.Round(pageHeight * scale));
					IntPtr bitmap = PdfiumNative.FPDFBitmap_Create(width, height, 0);
					if (bitmap == IntPtr.Zero)
					{
						error = "PDFium could not make the picture";
						return null;
					}
					try
					{
						PdfiumNative.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
						PdfiumNative.Matrix matrix = new PdfiumNative.Matrix { A = scale, B = 0, C = 0, D = scale, E = 0, F = 0 };
						PdfiumNative.RectF clip = new PdfiumNative.RectF { Left = 0, Top = 0, Right = width, Bottom = height };
						PdfiumNative.FPDF_RenderPageBitmapWithMatrix(bitmap, _page, &matrix, &clip, PdfiumNative.RenderAnnotations);
						byte* buffer = (byte*)PdfiumNative.FPDFBitmap_GetBuffer(bitmap);
						int stride = PdfiumNative.FPDFBitmap_GetStride(bitmap);
						byte[] pixels = new byte[width * height * 4];
						fixed (byte* target = pixels)
						{
							for (int y = 0; y < height; y++)
							{
								Buffer.MemoryCopy(buffer + (long)y * stride, target + (long)y * width * 4, width * 4, width * 4);
							}
							for (int i = 3; i < pixels.Length; i += 4)
							{
								target[i] = 255;
							}
						}
						return pixels;
					}
					finally
					{
						PdfiumNative.FPDFBitmap_Destroy(bitmap);
					}
				}
				catch (Exception ex) when (IsLoadFailure(ex))
				{
					Unavailable(ex, out error);
					return null;
				}
			}
		}

		// Closes every file, so a working copy can be deleted.
		internal static void CloseAll()
		{
			lock (Gate)
			{
				CloseAllLocked();
			}
		}

		private static bool IsLoadFailure(Exception ex) => ex is DllNotFoundException || ex is BadImageFormatException || ex is EntryPointNotFoundException;

		private static void Unavailable(Exception ex, out string? error)
		{
			_unavailable = true;
			error = "PDFium could not be loaded: " + ex.Message;
		}

		private static OpenDocument? Open(string path, out string? error)
		{
			error = null;
			if (_unavailable)
			{
				error = "PDFium is not available";
				return null;
			}
			if (!_initialised)
			{
				PdfiumNative.FPDF_InitLibrary();
				_initialised = true;
			}
			if (Documents.TryGetValue(path, out OpenDocument? document))
			{
				return document;
			}
			// Folder mode opens one small file per sheet; keep only a few open.
			if (Documents.Count >= 3)
			{
				CloseAllLocked();
			}
			document = new OpenDocument();
			try
			{
				// The file is read through a callback rather than by name: PDFium takes names in the ANSI code page, which cannot spell
				// every Windows path.
				document.File = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.RandomAccess);
				long length = RandomAccess.GetLength(document.File);
				if (length <= 0 || length > uint.MaxValue)
				{
					error = length <= 0 ? "the file is empty" : "the file is larger than 4 GB";
					Release(document);
					return null;
				}
				document.Self = GCHandle.Alloc(document);
				document.Access = (PdfiumNative.FileAccess*)NativeMemory.AllocZeroed((nuint)sizeof(PdfiumNative.FileAccess));
				document.Access->FileLength = (uint)length;
				document.Access->GetBlock = &GetBlock;
				document.Access->Parameter = GCHandle.ToIntPtr(document.Self);
				document.Handle = PdfiumNative.FPDF_LoadCustomDocument(document.Access, null);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
			{
				error = "the file could not be opened: " + ex.Message;
				Release(document);
				return null;
			}
			if (document.Handle == IntPtr.Zero)
			{
				error = PdfiumNative.FPDF_GetLastError() switch
				{
					2u => "PDFium could not read the file",
					3u => "the file is not a PDF or is damaged",
					4u => "the PDF is password-protected",
					5u => "the PDF uses a security scheme PDFium does not support",
					_ => "PDFium could not open the file"
				};
				Release(document);
				return null;
			}
			Documents[path] = document;
			return document;
		}

		[UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
		private static int GetBlock(IntPtr parameter, uint position, byte* buffer, uint size)
		{
			try
			{
				if (GCHandle.FromIntPtr(parameter).Target is not OpenDocument document || document.File == null)
				{
					return 0;
				}
				Span<byte> target = new Span<byte>(buffer, checked((int)size));
				long offset = position;
				while (target.Length > 0)
				{
					int read = RandomAccess.Read(document.File, target, offset);
					if (read <= 0)
					{
						return 0;
					}
					target = target.Slice(read);
					offset += read;
				}
				return 1;
			}
			catch (Exception)
			{
				// Nothing may escape into native code; a failed read is an unreadable file to PDFium.
				return 0;
			}
		}

		private static void Release(OpenDocument document)
		{
			if (document.Handle != IntPtr.Zero)
			{
				PdfiumNative.FPDF_CloseDocument(document.Handle);
				document.Handle = IntPtr.Zero;
			}
			if (document.Access != null)
			{
				NativeMemory.Free(document.Access);
				document.Access = null;
			}
			if (document.Self.IsAllocated)
			{
				document.Self.Free();
			}
			document.File?.Dispose();
			document.File = null;
		}

		private static void ClosePageLocked()
		{
			if (_textPage != IntPtr.Zero)
			{
				PdfiumNative.FPDFText_ClosePage(_textPage);
				_textPage = IntPtr.Zero;
			}
			if (_page != IntPtr.Zero)
			{
				PdfiumNative.FPDF_ClosePage(_page);
				_page = IntPtr.Zero;
			}
			_pageDocument = null;
			_pageIndex = -1;
		}

		private static void CloseAllLocked()
		{
			ClosePageLocked();
			foreach (OpenDocument document in Documents.Values)
			{
				Release(document);
			}
			Documents.Clear();
		}

		private static bool LoadPage(string path, int pageIndex, out string? error)
		{
			OpenDocument? document = Open(path, out error);
			if (document == null)
			{
				return false;
			}
			if (ReferenceEquals(document, _pageDocument) && pageIndex == _pageIndex && _page != IntPtr.Zero)
			{
				return true;
			}
			ClosePageLocked();
			if (pageIndex < 0 || pageIndex >= PdfiumNative.FPDF_GetPageCount(document.Handle))
			{
				error = "page index out of range";
				return false;
			}
			IntPtr page = PdfiumNative.FPDF_LoadPage(document.Handle, pageIndex);
			if (page == IntPtr.Zero)
			{
				error = "PDFium could not load the page";
				return false;
			}
			_page = page;
			_pageDocument = document;
			_pageIndex = pageIndex;
			return true;
		}

		// Maps the page's own coordinates (as its content is written) to the displayed page: X = A x + C y + E, Y = B x + D y + F, in
		// points from the bottom-left corner. Rotated pages and pages whose visible box does not start at the origin differ.
		private readonly record struct DisplayTransform(double A, double B, double C, double D, double E, double F)
		{
			internal (double X, double Y) Apply(double x, double y) => (A * x + C * y + E, B * x + D * y + F);
		}

		private static DisplayTransform TransformOf(IntPtr page, double width, double height)
		{
			// PDFium answers in whole device pixels, so the page is mapped onto a device many pixels per point and three points are probed.
			double scale = Math.Min(64.0, 1.0e9 / Math.Max(1.0, Math.Max(width, height)));
			int sizeX = Math.Max(1, (int)Math.Round(width * scale));
			int sizeY = Math.Max(1, (int)Math.Round(height * scale));
			double perPixelX = width / sizeX;
			double perPixelY = height / sizeY;
			const double Probe = 1000.0;
			int ox, oy, ax, ay, bx, by;
			PdfiumNative.FPDF_PageToDevice(page, 0, 0, sizeX, sizeY, 0, 0.0, 0.0, &ox, &oy);
			PdfiumNative.FPDF_PageToDevice(page, 0, 0, sizeX, sizeY, 0, Probe, 0.0, &ax, &ay);
			PdfiumNative.FPDF_PageToDevice(page, 0, 0, sizeX, sizeY, 0, 0.0, Probe, &bx, &by);
			// Whole-pixel answers leave a little noise; an unscaled page has coefficients of exactly 0, 1 or -1.
			static double Snap(double value)
			{
				double rounded = Math.Round(value);
				return Math.Abs(value - rounded) < 2.0e-3 ? rounded : value;
			}
			return new DisplayTransform(
				Snap((ax - ox) / Probe * perPixelX), Snap(-(ay - oy) / Probe * perPixelY),
				Snap((bx - ox) / Probe * perPixelX), Snap(-(by - oy) / Probe * perPixelY),
				ox * perPixelX, height - oy * perPixelY);
		}

		private static bool InWindows(IReadOnlyList<FieldRect> windows, double left, double bottom, double right, double top)
		{
			if (windows.Count == 0)
			{
				return true;
			}
			for (int i = 0; i < windows.Count; i++)
			{
				FieldRect w = windows[i];
				if (right >= w.X1 && left <= w.X2 && top >= w.Y1 && bottom <= w.Y2)
				{
					return true;
				}
			}
			return false;
		}

		private static PageText ReadLoadedPage(IReadOnlyList<FieldRect> windows)
		{
			double width = PdfiumNative.FPDF_GetPageWidth(_page);
			double height = PdfiumNative.FPDF_GetPageHeight(_page);
			PageText result = new PageText { Width = width, Height = height, Rotation = PdfiumNative.FPDFPage_GetRotation(_page), PageCount = _pageDocument == null ? 0 : PdfiumNative.FPDF_GetPageCount(_pageDocument.Handle) };
			DisplayTransform transform = TransformOf(_page, width, height);
			if (_textPage == IntPtr.Zero)
			{
				_textPage = PdfiumNative.FPDFText_LoadPage(_page);
			}
			if (_textPage != IntPtr.Zero)
			{
				int count = PdfiumNative.FPDFText_CountChars(_textPage);
				result.CharacterCount = Math.Max(0, count);
				bool pendingBreak = true;
				for (int i = 0; i < count; i++)
				{
					uint code = PdfiumNative.FPDFText_GetUnicode(_textPage, i);
					if (code <= 0x20 || code == 0xA0 || code == 0xFFFE || code == 0xFFFF || code == 0xAD)
					{
						pendingBreak = true;
						continue;
					}
					double l, r, b, t;
					if (PdfiumNative.FPDFText_GetCharBox(_textPage, i, &l, &r, &b, &t) == 0 || (r <= l && t <= b))
					{
						pendingBreak = true;
						continue;
					}
					(double x1, double y1) = transform.Apply(l, b);
					(double x2, double y2) = transform.Apply(r, t);
					double left = Math.Min(x1, x2), right = Math.Max(x1, x2), bottom = Math.Min(y1, y2), top = Math.Max(y1, y2);
					if (!InWindows(windows, left, bottom, right, top))
					{
						pendingBreak = true;
						continue;
					}
					// PDFium reports the angle from the glyph's matrix as atan2(c, a), which runs clockwise; -1 stands for "unknown".
					double reported = PdfiumNative.FPDFText_GetCharAngle(_textPage, i);
					double radians = reported < 0.0 ? 0.0 : -reported;
					double cos = Math.Cos(radians), sin = Math.Sin(radians);
					double degrees = Math.Atan2(transform.B * cos + transform.D * sin, transform.A * cos + transform.C * sin) * 180.0 / Math.PI;
					if (degrees < 0.0)
					{
						degrees += 360.0;
					}
					result.Glyphs.Add(new TextGlyph((int)code, (float)left, (float)bottom, (float)right, (float)top, (float)degrees, pendingBreak));
					pendingBreak = false;
				}
			}
			int objects = PdfiumNative.FPDFPage_CountObjects(_page);
			result.ObjectCount = Math.Max(0, objects);
			for (int i = 0; i < objects; i++)
			{
				IntPtr pageObject = PdfiumNative.FPDFPage_GetObject(_page, i);
				if (pageObject == IntPtr.Zero || PdfiumNative.FPDFPageObj_GetType(pageObject) != PdfiumNative.PageObjectImage)
				{
					continue;
				}
				float l, b, r, t;
				if (PdfiumNative.FPDFPageObj_GetBounds(pageObject, &l, &b, &r, &t) == 0)
				{
					continue;
				}
				(double x1, double y1) = transform.Apply(l, b);
				(double x2, double y2) = transform.Apply(r, t);
				double left = Math.Min(x1, x2), right = Math.Max(x1, x2), bottom = Math.Min(y1, y2), top = Math.Max(y1, y2);
				if (!InWindows(windows, left, bottom, right, top))
				{
					continue;
				}
				uint pixelWidth = 0, pixelHeight = 0;
				PdfiumNative.FPDFImageObj_GetImagePixelSize(pageObject, &pixelWidth, &pixelHeight);
				result.Images.Add(new PageImage((float)left, (float)bottom, (float)right, (float)top, (int)pixelWidth, (int)pixelHeight));
			}
			return result;
		}

		private static GrayImage? Draw(double x1, double y1, double x2, double y2, double dpi, out string? error)
		{
			error = null;
			int width = Math.Max(1, (int)Math.Ceiling((x2 - x1) * dpi / 72.0));
			int height = Math.Max(1, (int)Math.Ceiling((y2 - y1) * dpi / 72.0));
			if ((long)width * height > 200L * 1000 * 1000)
			{
				error = "the region is too large to draw at this resolution";
				return null;
			}
			IntPtr bitmap = PdfiumNative.FPDFBitmap_Create(width, height, 0);
			if (bitmap == IntPtr.Zero)
			{
				error = "PDFium could not make the picture";
				return null;
			}
			try
			{
				double pageHeight = PdfiumNative.FPDF_GetPageHeight(_page);
				PdfiumNative.FPDFBitmap_FillRect(bitmap, 0, 0, width, height, 0xFFFFFFFF);
				// PDFium first maps the page to a top-left origin at one pixel per point; this matrix then scales to the resolution and
				// moves the wanted region to the corner of the picture. Only what falls inside the picture is drawn.
				float scale = (float)(dpi / 72.0);
				PdfiumNative.Matrix matrix = new PdfiumNative.Matrix { A = scale, B = 0, C = 0, D = scale, E = (float)(-x1 * scale), F = (float)(-(pageHeight - y2) * scale) };
				PdfiumNative.RectF clip = new PdfiumNative.RectF { Left = 0, Top = 0, Right = width, Bottom = height };
				PdfiumNative.FPDF_RenderPageBitmapWithMatrix(bitmap, _page, &matrix, &clip, PdfiumNative.RenderAnnotations);
				byte* buffer = (byte*)PdfiumNative.FPDFBitmap_GetBuffer(bitmap);
				int stride = PdfiumNative.FPDFBitmap_GetStride(bitmap);
				GrayImage image = new GrayImage(width, height);
				fixed (byte* pixels = image.Pixels)
				{
					for (int y = 0; y < height; y++)
					{
						byte* source = buffer + (long)y * stride;
						byte* target = pixels + (long)y * width;
						for (int x = 0; x < width; x++)
						{
							target[x] = (byte)((source[0] * 29 + source[1] * 150 + source[2] * 77) >> 8);
							source += 4;
						}
					}
				}
				return image;
			}
			finally
			{
				PdfiumNative.FPDFBitmap_Destroy(bitmap);
			}
		}
	}
}
