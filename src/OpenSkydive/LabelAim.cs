using System.IO;
using System.Text;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace OpenSkydive;

// Resolve a short visible label against the exact frame used for planning.
// The system OCR result stays local. Never snap to a distant or ambiguous row.
internal static class LabelAim
{
    internal static async Task<Step> Resolve(Snapshot view, Step step, CancellationToken ct)
    {
        var result = VisualButton.Resolve(view, step);
        if (result.Button != null || result.Op != "point" || result.Adjusted || result.Retry ||
            !string.IsNullOrEmpty(result.Chat) || view.Image == null ||
            result.Label is not { Length: >= 2 and <= 48 } label || label.Any(char.IsControl)) return result;
        try
        {
            return await Task.Run(() => Read(view.Image, result, label, ct), ct)
                .WaitAsync(TimeSpan.FromMilliseconds(1100), ct);
        }
        catch (Exception ex) when (ex is TimeoutException or System.Runtime.InteropServices.COMException
            or ArgumentException or FormatException or IOException or NotSupportedException)
        {
            // OCR is optional. The normal ownership and frame checks still apply.
            return result;
        }
    }

    static string Key(string s) => string.Concat(s.Normalize(NormalizationForm.FormKC)
        .Where(c => !char.IsWhiteSpace(c))).Trim('“','”','「','」','"');

    static async Task<Step> Read(string image, Step step, string label, CancellationToken ct)
    {
        var key = Key(label);
        if (key.Length < 2) return step;
        var chinese = key.Any(c => c is >= '\u3400' and <= '\u9fff');
        var language = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(l =>
            l.LanguageTag.StartsWith(chinese ? "zh" : "en", StringComparison.OrdinalIgnoreCase));
        var engine = language == null ? OcrEngine.TryCreateFromUserProfileLanguages() : OcrEngine.TryCreateFromLanguage(language);
        if (engine == null) return step;
        using var data = new MemoryStream(Convert.FromBase64String(image));
        using var stream = data.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        ct.ThrowIfCancellationRequested();
        var result = await engine.RecognizeAsync(bitmap);
        Step? match = null;
        foreach (var line in result.Lines)
        {
            if (!Key(line.Text).Equals(key, StringComparison.OrdinalIgnoreCase) || line.Words.Count == 0) continue;
            var left = line.Words.Min(w => w.BoundingRect.Left);
            var right = line.Words.Max(w => w.BoundingRect.Right);
            var top = line.Words.Min(w => w.BoundingRect.Top);
            var bottom = line.Words.Max(w => w.BoundingRect.Bottom);
            var x = (int)Math.Round(500 * (left + right) / bitmap.PixelWidth);
            var y = (int)Math.Round(500 * (top + bottom) / bitmap.PixelHeight);
            if (Math.Abs(step.X - x) > 100 || Math.Abs(step.Y - y) > 110) continue;
            if (match != null) return step;
            match = step with { X = x, Y = y };
        }
        return match ?? step;
    }
}
