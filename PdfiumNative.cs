using System;
using System.Runtime.InteropServices;

namespace MbrohDrawingIndexCreator
{
	// The few PDFium functions the app calls, declared directly (the native library comes from the bblanchon.PDFium.Win32 package).
	internal static unsafe class PdfiumNative
	{
		private const string Library = "pdfium";

		internal const int PageObjectImage = 3;

		// FPDF_ANNOT: annotations are drawn too (stamps and mark-ups that carry a sheet number).
		internal const int RenderAnnotations = 0x01;

		[StructLayout(LayoutKind.Sequential)]
		internal struct FileAccess
		{
			internal uint FileLength;
			internal delegate* unmanaged[Cdecl]<IntPtr, uint, byte*, uint, int> GetBlock;
			internal IntPtr Parameter;
		}

		[StructLayout(LayoutKind.Sequential)]
		internal struct Matrix
		{
			internal float A, B, C, D, E, F;
		}

		[StructLayout(LayoutKind.Sequential)]
		internal struct RectF
		{
			internal float Left, Top, Right, Bottom;
		}

		[DllImport(Library)] internal static extern void FPDF_InitLibrary();
		[DllImport(Library)] internal static extern IntPtr FPDF_LoadCustomDocument(FileAccess* access, byte* password);
		[DllImport(Library)] internal static extern void FPDF_CloseDocument(IntPtr document);
		[DllImport(Library)] internal static extern uint FPDF_GetLastError();
		[DllImport(Library)] internal static extern int FPDF_GetPageCount(IntPtr document);
		[DllImport(Library)] internal static extern IntPtr FPDF_LoadPage(IntPtr document, int index);
		[DllImport(Library)] internal static extern void FPDF_ClosePage(IntPtr page);
		[DllImport(Library)] internal static extern double FPDF_GetPageWidth(IntPtr page);
		[DllImport(Library)] internal static extern double FPDF_GetPageHeight(IntPtr page);
		[DllImport(Library)] internal static extern int FPDFPage_GetRotation(IntPtr page);
		[DllImport(Library)] internal static extern int FPDF_PageToDevice(IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, double pageX, double pageY, int* deviceX, int* deviceY);

		[DllImport(Library)] internal static extern IntPtr FPDFText_LoadPage(IntPtr page);
		[DllImport(Library)] internal static extern void FPDFText_ClosePage(IntPtr textPage);
		[DllImport(Library)] internal static extern int FPDFText_CountChars(IntPtr textPage);
		[DllImport(Library)] internal static extern uint FPDFText_GetUnicode(IntPtr textPage, int index);
		[DllImport(Library)] internal static extern int FPDFText_GetCharBox(IntPtr textPage, int index, double* left, double* right, double* bottom, double* top);
		[DllImport(Library)] internal static extern float FPDFText_GetCharAngle(IntPtr textPage, int index);

		[DllImport(Library)] internal static extern int FPDFPage_CountObjects(IntPtr page);
		[DllImport(Library)] internal static extern IntPtr FPDFPage_GetObject(IntPtr page, int index);
		[DllImport(Library)] internal static extern int FPDFPageObj_GetType(IntPtr pageObject);
		[DllImport(Library)] internal static extern int FPDFPageObj_GetBounds(IntPtr pageObject, float* left, float* bottom, float* right, float* top);
		[DllImport(Library)] internal static extern int FPDFImageObj_GetImagePixelSize(IntPtr imageObject, uint* width, uint* height);

		[DllImport(Library)] internal static extern IntPtr FPDFBitmap_Create(int width, int height, int alpha);
		[DllImport(Library)] internal static extern void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
		[DllImport(Library)] internal static extern IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);
		[DllImport(Library)] internal static extern int FPDFBitmap_GetStride(IntPtr bitmap);
		[DllImport(Library)] internal static extern void FPDFBitmap_Destroy(IntPtr bitmap);
		[DllImport(Library)] internal static extern void FPDF_RenderPageBitmapWithMatrix(IntPtr bitmap, IntPtr page, Matrix* matrix, RectF* clipping, int flags);
	}
}
