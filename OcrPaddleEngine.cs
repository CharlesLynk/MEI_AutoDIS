using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MbrohDrawingIndexCreator
{
	// A PP-OCR text-line recognition model (ONNX), run on the CPU by ONNX Runtime. It reads one line of lettering per call.
	// One loaded model serves every worker thread: a session may be used from several threads at once, and each call computes on
	// the thread that makes it, so the workers scale like the Tesseract engines do without a copy of the model each.
	// Windows App SDK ships an ONNX Runtime of its own (for Windows ML, older than ours) and the package carries it under
	// runtimes\win-x64\native, a folder .NET searches before the program's own. Loaded in place of ours it fails ("does not support API
	// version ..."), and the run falls back to the slower reader without a word. So the library that sits beside the program is named
	// outright. Where there is none beside the program (tests, the bench), the usual search applies.
	internal static class OnnxRuntimeLibrary
	{
		private static int _done;

		internal static void PreferOwn()
		{
			if (System.Threading.Interlocked.Exchange(ref _done, 1) != 0)
			{
				return;
			}
			string own = Path.Combine(AppContext.BaseDirectory, "onnxruntime.dll");
			if (!File.Exists(own))
			{
				return;
			}
			try
			{
				System.Runtime.InteropServices.NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, (name, assembly, searchPath) =>
					string.Equals(Path.GetFileNameWithoutExtension(name), "onnxruntime", StringComparison.OrdinalIgnoreCase) && System.Runtime.InteropServices.NativeLibrary.TryLoad(own, out IntPtr handle) ? handle : IntPtr.Zero);
			}
			catch (InvalidOperationException)
			{
				// Something else already decides where this library comes from.
			}
		}
	}

	internal sealed class PaddleOcrModel : IDisposable
	{
		// The model's fixed input height; a line is scaled to it, keeping its proportions.
		private const int LineHeight = 48;

		// Narrower lines are padded on the right to this width, as in the model's reference pipeline. Measured on the Bachman set: with
		// less padding short lines read faster but a numeral at the end of a line ("DIAGRAM II") is dropped.
		private const int MinWidth = 320;

		private const int MaxWidth = 4096;

		private readonly InferenceSession _session;
		private readonly string _input;
		private readonly string[] _characters;
		private readonly int[] _readable;

		internal string Name { get; }

		// Drawings are lettered in Latin script. The model also knows several thousand other characters, and thin or broken strokes
		// tip it into them (a full-width comma for a comma, a CJK stroke for an I), so only these are ever read: the characters of
		// Western European text and the signs engineering lettering uses.
		private const string DrawingSigns = "\u2013\u2014\u2018\u2019\u201C\u201D\u2022\u2032\u2033\u2030\u2044\u2126\u2205\u2300\u2248\u2260\u2264\u2265\u00D7\u00F7\u00B1\u00B0\u00B5\u00BD\u00BC\u00BE\u00D8\u00F8\u2190\u2191\u2192\u2193\u20AC";

		private static bool IsReadable(string symbol)
		{
			foreach (char c in symbol)
			{
				if (!((c >= ' ' && c <= '~') || (c >= '\u00A0' && c <= '\u017F') || DrawingSigns.IndexOf(c) >= 0))
				{
					return false;
				}
			}
			return true;
		}

		private PaddleOcrModel(InferenceSession session, string input, string[] characters, string name)
		{
			_session = session;
			_input = input;
			_characters = characters;
			// Class 0 ("no character") first, so a tie goes to it as in a plain search for the likeliest class.
			_readable = Enumerable.Range(0, characters.Length).Where(label => label == 0 || IsReadable(characters[label])).ToArray();
			Name = name;
		}

		// Throws when the file is missing or is not a recognition model of the expected form.
		internal static PaddleOcrModel Load(string path)
		{
			if (!File.Exists(path))
			{
				throw new FileNotFoundException($"the OCR model is missing: {path}", path);
			}
			OnnxRuntimeLibrary.PreferOwn();
			using SessionOptions options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
			InferenceSession session = new InferenceSession(path, options);
			try
			{
				if (session.InputMetadata.Count != 1 || session.OutputMetadata.Count != 1)
				{
					throw new InvalidDataException("expected one image input and one text output");
				}
				KeyValuePair<string, NodeMetadata> entry = session.InputMetadata.Single();
				int[] dims = entry.Value.Dimensions;
				if (entry.Value.ElementType != typeof(float) || dims.Length != 4 || dims[1] != 3 || dims[2] != LineHeight || dims[3] > 0)
				{
					throw new InvalidDataException($"expected a 3 x {LineHeight} x (any width) image input");
				}
				if (!session.ModelMetadata.CustomMetadataMap.TryGetValue("character", out string? alphabet) || string.IsNullOrEmpty(alphabet))
				{
					throw new InvalidDataException("the model does not carry its character list");
				}
				// Output class 0 is the "no character" class; the space is the last class.
				string[] symbols = alphabet.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
				string[] characters = new string[symbols.Length + 2];
				characters[0] = string.Empty;
				Array.Copy(symbols, 0, characters, 1, symbols.Length);
				characters[^1] = " ";
				return new PaddleOcrModel(session, entry.Key, characters, Path.GetFileNameWithoutExtension(path));
			}
			catch
			{
				session.Dispose();
				throw;
			}
		}

		internal (string Text, double Confidence) ReadLine(GrayImage image)
		{
			if (image.Width < 2 || image.Height < 2)
			{
				return (string.Empty, 0.0);
			}
			// Much taller than the model's line: average down first, so thin strokes turn lighter instead of dropping out between samples.
			if (image.Height > LineHeight * 3 / 2)
			{
				image = image.Shrink(LineHeight * 1.5 / image.Height);
			}
			int lineWidth = Math.Clamp((int)Math.Ceiling(LineHeight * (double)image.Width / image.Height), 1, MaxWidth);
			int width = Math.Max(MinWidth, lineWidth);
			DenseTensor<float> tensor = new DenseTensor<float>(new[] { 1, 3, LineHeight, width });
			Span<float> data = tensor.Buffer.Span;
			int plane = LineHeight * width;
			byte[] pixels = image.Pixels;
			for (int y = 0; y < LineHeight; y++)
			{
				double sourceY = Math.Clamp((y + 0.5) * image.Height / LineHeight - 0.5, 0, image.Height - 1);
				int top = (int)sourceY;
				int bottom = Math.Min(top + 1, image.Height - 1);
				double fy = sourceY - top;
				for (int x = 0; x < lineWidth; x++)
				{
					double sourceX = Math.Clamp((x + 0.5) * image.Width / lineWidth - 0.5, 0, image.Width - 1);
					int left = (int)sourceX;
					int right = Math.Min(left + 1, image.Width - 1);
					double fx = sourceX - left;
					double upper = pixels[top * image.Width + left] + (pixels[top * image.Width + right] - pixels[top * image.Width + left]) * fx;
					double lower = pixels[bottom * image.Width + left] + (pixels[bottom * image.Width + right] - pixels[bottom * image.Width + left]) * fx;
					// Gray levels 0..255 become -1..1; the padding beyond the line stays 0.
					float value = (float)((upper + (lower - upper) * fy) / 127.5 - 1.0);
					int offset = y * width + x;
					data[offset] = value;
					data[plane + offset] = value;
					data[2 * plane + offset] = value;
				}
			}
			using IDisposableReadOnlyCollection<DisposableNamedOnnxValue> results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_input, tensor) });
			if (results.Single().AsTensor<float>() is not DenseTensor<float> output || output.Dimensions.Length != 3 || output.Dimensions[2] != _characters.Length)
			{
				throw new InvalidDataException("the OCR model returned an unexpected result");
			}
			// Each step along the line gives a probability per character; the likeliest readable one is taken, repeats are merged and
			// "no character" dropped.
			ReadOnlySpan<float> values = output.Buffer.Span;
			int steps = output.Dimensions[1];
			int classes = _characters.Length;
			int[] readable = _readable;
			StringBuilder text = new StringBuilder();
			double score = 0.0;
			int taken = 0;
			int previous = 0;
			for (int step = 0; step < steps; step++)
			{
				ReadOnlySpan<float> row = values.Slice(step * classes, classes);
				int symbol = 0;
				float best = row[0];
				for (int k = 1; k < readable.Length; k++)
				{
					int label = readable[k];
					if (row[label] > best)
					{
						best = row[label];
						symbol = label;
					}
				}
				if (symbol != previous && symbol != 0)
				{
					text.Append(_characters[symbol]);
					score += best;
					taken++;
				}
				previous = symbol;
			}
			return (text.ToString().Trim(), taken == 0 ? 0.0 : score / taken * 100.0);
		}

		public void Dispose() => _session.Dispose();
	}

	// One worker's handle on a shared PaddleOcrModel.
	internal sealed class PaddleOcrEngine : IOcrEngine
	{
		private readonly PaddleOcrModel _model;

		internal PaddleOcrEngine(PaddleOcrModel model)
		{
			_model = model;
		}

		public string Name => _model.Name;

		public bool ReadsBlocks => false;

		public (string Text, double Confidence) Read(GrayImage image, bool block) => _model.ReadLine(image);

		// The model outlives its users; whoever loaded it disposes of it.
		public void Dispose()
		{
		}
	}
}
