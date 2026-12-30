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
            !string.IsNullOrEmpty(result.Chat) && result is not { Chat: "send", Purpose: "submit" } || view.Image == null ||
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

    // A painted button may have neither a control ID nor model coordinates.
    // Only locate an unambiguous Send caption near the confirmed composer.
    internal static async Task<Step?> FindSubmit(Snapshot view, DirectMessage request,
        Native.Pt composer, CancellationToken ct)
    {
        if (view.Image == null || view.InMenu || view.InPopup || !view.Bounds.Contains(composer) ||
            view.Items.Any(MessageReceipt.SendButton) || view.Buttons.Any(b => DirectMessage.IsSendLabel(b.Name))) return null;
        var search = new Step("point", Chat: "send", Recipient: request.To) { Purpose = "submit" };
        try
        {
            var hit = await Task.Run(() => Read(view.Image, search, "发送", ct, discover: true), ct)
                .WaitAsync(TimeSpan.FromMilliseconds(1100), ct);
            if (hit.X < 0 || hit.Y < 0) return null;
            var p = WindowImage.PointFor(view.Bounds, hit);
            // Reject text in history, and never click the text just entered.
            if (p.Y < composer.Y - 40 || p.Y - composer.Y > Math.Max(160, view.Bounds.Height / 3) ||
                Math.Abs(p.X - composer.X) < 32 && Math.Abs(p.Y - composer.Y) < 25) return null;
            return hit;
        }
        catch (Exception ex) when (ex is TimeoutException or System.Runtime.InteropServices.COMException
            or ArgumentException or FormatException or IOException or NotSupportedException) { return null; }
    }

    static string Key(string s) => string.Concat(s.Normalize(NormalizationForm.FormKC)
        .Where(c => !char.IsWhiteSpace(c))).Trim('“','”','「','」','"');

    static async Task<Step> Read(string image, Step step, string label, CancellationToken ct, bool discover = false)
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
        // Small glyphs (especially CJK) can merge at preview resolution.
        // Magnify just the neighborhood, keeping coordinates in frame units.
        if (key.Length <= 12 && step.X is >= 0 and <= 1000 && step.Y is >= 0 and <= 1000 &&
            decoder.PixelWidth <= 2400 && decoder.PixelHeight <= 2400)
        {
            uint scale = decoder.PixelWidth <= 1000 ? 3u : 2u;
            uint width = scale * decoder.PixelWidth, height = scale * decoder.PixelHeight;
            uint x0 = width * (uint)Math.Max(0, step.X - 260) / 1000;
            uint y0 = height * (uint)Math.Max(0, step.Y - 200) / 1000;
            uint x1 = width * (uint)Math.Min(1000, step.X + 260) / 1000;
            uint y1 = height * (uint)Math.Min(1000, step.Y + 200) / 1000;
            var transform = new BitmapTransform
            {
                ScaledWidth = width, ScaledHeight = height, InterpolationMode = BitmapInterpolationMode.Cubic,
                Bounds = new BitmapBounds { X = x0, Y = y0, Width = x1 - x0, Height = y1 - y0 }
            };
            using var crop = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var nearby = await Find(crop, x0, y0, width, height);
            if (nearby != null) return nearby;
        }
        if (discover && Math.Max(decoder.PixelWidth, decoder.PixelHeight) <= 1100)
        {
            var transform = new BitmapTransform { ScaledWidth = decoder.PixelWidth * 2, ScaledHeight = decoder.PixelHeight * 2,
                InterpolationMode = BitmapInterpolationMode.Cubic };
            using var larger = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore,
                transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return await Find(larger, 0, 0, transform.ScaledWidth, transform.ScaledHeight) ?? step;
        }
        using var full = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
        return await Find(full, 0, 0, decoder.PixelWidth, decoder.PixelHeight) ?? step;

        async Task<Step?> Find(SoftwareBitmap bitmap, uint x0, uint y0, uint width, uint height)
        {
            ct.ThrowIfCancellationRequested();
            var result = await engine.RecognizeAsync(bitmap);
            Step? match = null;
            foreach (var line in result.Lines)
            {
                if (line.Words.Count == 0) continue;
                if (!Key(line.Text).Equals(key, StringComparison.OrdinalIgnoreCase) &&
                    !(step is { Chat: "send", Purpose: "submit" } && DirectMessage.IsSendLabel(label) &&
                      DirectMessage.IsSendLabel(Key(line.Text)))) continue;
                var left = line.Words.Min(w => w.BoundingRect.Left);
                var right = line.Words.Max(w => w.BoundingRect.Right);
                var top = line.Words.Min(w => w.BoundingRect.Top);
                var bottom = line.Words.Max(w => w.BoundingRect.Bottom);
                if (x0 > 0 && left < 4 || y0 > 0 && top < 4 ||
                    x0 + bitmap.PixelWidth < width && right > bitmap.PixelWidth - 4 ||
                    y0 + bitmap.PixelHeight < height && bottom > bitmap.PixelHeight - 4) continue;
                var x = (int)Math.Round(500 * (2 * x0 + left + right) / width);
                var y = (int)Math.Round(500 * (2 * y0 + top + bottom) / height);
                if (!discover && (Math.Abs(step.X - x) > 100 || Math.Abs(step.Y - y) > 110)) continue;
                if (match != null) return step;
                match = discover ? step with { X = x, Y = y, Text = Key(line.Text), Label = Key(line.Text) }
                    : step with { X = x, Y = y };
            }
            return match;
        }
    }
}
