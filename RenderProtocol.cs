using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MbrohDrawingIndexCreator
{
	// One page region to draw: which file and page, where on the page (page units, origin bottom-left), and at what resolution.
	internal readonly record struct RenderRequest(string Path, int PageIndex, double X1, double Y1, double X2, double Y2, double Dpi);

	// The text and pictures of a page that lie in the given windows (page units, origin bottom-left).
	internal sealed record TextRequest(string Path, int PageIndex, IReadOnlyList<FieldRect> Windows);

	// The messages between the app and a page helper process, over the helper's standard input and output.
	// Request:  'R', path, page index, region (4 doubles), dpi  |  'T', path, page index, window count, windows (4 doubles each)  |  'Q' (quit).
	// Response: 0, then the picture (width, height, width*height gray bytes) or the page text  |  1, message.
	internal static class RenderProtocol
	{
		private const byte RequestRender = (byte)'R';
		private const byte RequestText = (byte)'T';
		private const byte RequestQuit = (byte)'Q';
		private const byte ResponseOk = 0;
		private const byte ResponseFailed = 1;
		private const int MaximumSide = 30000;
		private const long MaximumPixels = 200L * 1000 * 1000;
		private const int MaximumWindows = 64;
		private const int MaximumGlyphs = 5 * 1000 * 1000;

		internal static void WriteRequest(Stream stream, RenderRequest request)
		{
			using BinaryWriter writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
			writer.Write(RequestRender);
			writer.Write(request.Path);
			writer.Write(request.PageIndex);
			writer.Write(request.X1);
			writer.Write(request.Y1);
			writer.Write(request.X2);
			writer.Write(request.Y2);
			writer.Write(request.Dpi);
			writer.Flush();
			stream.Flush();
		}

		internal static void WriteRequest(Stream stream, TextRequest request)
		{
			using BinaryWriter writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
			writer.Write(RequestText);
			writer.Write(request.Path);
			writer.Write(request.PageIndex);
			writer.Write(request.Windows.Count);
			foreach (FieldRect window in request.Windows)
			{
				writer.Write(window.X1);
				writer.Write(window.Y1);
				writer.Write(window.X2);
				writer.Write(window.Y2);
			}
			writer.Flush();
			stream.Flush();
		}

		internal static void WriteQuit(Stream stream)
		{
			using BinaryWriter writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
			writer.Write(RequestQuit);
			writer.Flush();
			stream.Flush();
		}

		// A RenderRequest or a TextRequest; null when the other side asked to quit or closed the stream.
		internal static object? ReadRequest(Stream stream)
		{
			using BinaryReader reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
			int kind = stream.ReadByte();
			if (kind < 0 || kind == RequestQuit)
			{
				return null;
			}
			if (kind == RequestRender)
			{
				return new RenderRequest(reader.ReadString(), reader.ReadInt32(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
			}
			if (kind == RequestText)
			{
				string path = reader.ReadString();
				int pageIndex = reader.ReadInt32();
				int count = reader.ReadInt32();
				if (count < 0 || count > MaximumWindows)
				{
					throw new InvalidDataException($"Implausible window count {count}.");
				}
				List<FieldRect> windows = new List<FieldRect>(count);
				for (int i = 0; i < count; i++)
				{
					windows.Add(new FieldRect(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble()));
				}
				return new TextRequest(path, pageIndex, windows);
			}
			throw new InvalidDataException($"Unexpected request type {kind}.");
		}

		internal static void WriteImage(Stream stream, GrayImage image)
		{
			using BinaryWriter writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
			writer.Write(ResponseOk);
			writer.Write(image.Width);
			writer.Write(image.Height);
			writer.Write(image.Pixels, 0, image.Width * image.Height);
			writer.Flush();
			stream.Flush();
		}

		internal static void WriteText(Stream stream, PageText text)
		{
			using BinaryWriter writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
			writer.Write(ResponseOk);
			writer.Write(text.Width);
			writer.Write(text.Height);
			writer.Write(text.Rotation);
			writer.Write(text.PageCount);
			writer.Write(text.CharacterCount);
			writer.Write(text.ObjectCount);
			writer.Write(text.Glyphs.Count);
			foreach (TextGlyph glyph in text.Glyphs)
			{
				writer.Write(glyph.Code);
				writer.Write(glyph.Left);
				writer.Write(glyph.Bottom);
				writer.Write(glyph.Right);
				writer.Write(glyph.Top);
				writer.Write(glyph.Angle);
				writer.Write(glyph.Break);
			}
			writer.Write(text.Images.Count);
			foreach (PageImage image in text.Images)
			{
				writer.Write(image.Left);
				writer.Write(image.Bottom);
				writer.Write(image.Right);
				writer.Write(image.Top);
				writer.Write(image.PixelWidth);
				writer.Write(image.PixelHeight);
			}
			writer.Flush();
			stream.Flush();
		}

		internal static void WriteFailure(Stream stream, string message)
		{
			using BinaryWriter writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
			writer.Write(ResponseFailed);
			writer.Write(message ?? string.Empty);
			writer.Flush();
			stream.Flush();
		}

		// Throws EndOfStreamException / IOException when the helper has gone away, InvalidDataException when it sends nonsense.
		internal static (GrayImage? image, string? error) ReadResponse(Stream stream)
		{
			using BinaryReader reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
			byte status = reader.ReadByte();
			if (status == ResponseFailed)
			{
				return (null, reader.ReadString());
			}
			if (status != ResponseOk)
			{
				throw new InvalidDataException($"Unexpected render response type {status}.");
			}
			int width = reader.ReadInt32();
			int height = reader.ReadInt32();
			if (width <= 0 || height <= 0 || width > MaximumSide || height > MaximumSide || (long)width * height > MaximumPixels)
			{
				throw new InvalidDataException($"Implausible image size {width} x {height}.");
			}
			byte[] pixels = new byte[width * height];
			stream.ReadExactly(pixels, 0, pixels.Length);
			return (new GrayImage(width, height, pixels), null);
		}

		internal static (PageText? text, string? error) ReadTextResponse(Stream stream)
		{
			using BinaryReader reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
			byte status = reader.ReadByte();
			if (status == ResponseFailed)
			{
				return (null, reader.ReadString());
			}
			if (status != ResponseOk)
			{
				throw new InvalidDataException($"Unexpected text response type {status}.");
			}
			PageText text = new PageText
			{
				Width = reader.ReadDouble(),
				Height = reader.ReadDouble(),
				Rotation = reader.ReadInt32(),
				PageCount = reader.ReadInt32(),
				CharacterCount = reader.ReadInt32(),
				ObjectCount = reader.ReadInt32()
			};
			int glyphs = reader.ReadInt32();
			if (glyphs < 0 || glyphs > MaximumGlyphs)
			{
				throw new InvalidDataException($"Implausible character count {glyphs}.");
			}
			text.Glyphs.Capacity = glyphs;
			for (int i = 0; i < glyphs; i++)
			{
				text.Glyphs.Add(new TextGlyph(reader.ReadInt32(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadBoolean()));
			}
			int images = reader.ReadInt32();
			if (images < 0 || images > MaximumGlyphs)
			{
				throw new InvalidDataException($"Implausible picture count {images}.");
			}
			for (int i = 0; i < images; i++)
			{
				text.Images.Add(new PageImage(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadInt32(), reader.ReadInt32()));
			}
			return (text, null);
		}
	}
}
