namespace OfdConverter;

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

/// <summary>
/// 将 OFD 页图元的 Boundary 位移并入 CTM，使第三方转换器也能正确定位对象。
/// 只生成临时副本，不修改用户原始文件。
/// </summary>
internal static class OfdLayoutNormalizer
{
    private const double Epsilon = 1e-9;

    private static readonly XNamespace Ofd = "http://www.ofdspec.org/2016";
    private static readonly Regex NumberPattern = new(@"-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?", RegexOptions.Compiled);
    private static readonly UTF8Encoding Utf8WithoutBom = new(false);

    public static string Normalize(string inputPath)
    {
        string outputPath = Path.Combine(Path.GetTempPath(), "ofd-layout-" + Guid.NewGuid().ToString("N") + ".ofd");

        try
        {
            using var input = ZipFile.OpenRead(inputPath);
            using var output = ZipFile.Open(outputPath, ZipArchiveMode.Create);

            foreach (ZipArchiveEntry entry in input.Entries)
            {
                ZipArchiveEntry copied = output.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using Stream source = entry.Open();
                using Stream destination = copied.Open();

                if (!IsContentEntry(entry.FullName))
                {
                    source.CopyTo(destination);
                    continue;
                }

                using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                string xml = reader.ReadToEnd();
                bool isTemplate = entry.FullName.Contains("/TPLS/", StringComparison.OrdinalIgnoreCase);
                byte[] normalized = Utf8WithoutBom.GetBytes(NormalizeContent(xml, isTemplate));
                destination.Write(normalized, 0, normalized.Length);
            }

            return outputPath;
        }
        catch
        {
            TryDelete(outputPath);
            throw;
        }
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 临时文件清理失败不影响转换结果。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    private static bool IsContentEntry(string fullName)
    {
        if (!fullName.EndsWith("Content.xml", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return fullName.Contains("/TPLS/", StringComparison.OrdinalIgnoreCase)
            || fullName.Contains("/Pages/", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeContent(string xml, bool isTemplate)
    {
        XDocument document = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);

        foreach (XElement element in document.Descendants())
        {
            string localName = element.Name.LocalName;
            if (localName is not ("TextObject" or "PathObject" or "ImageObject" or "CompositeObject"))
            {
                continue;
            }

            double[] boundary = ParseNumbers(element.Attribute("Boundary")?.Value);
            if (boundary.Length < 4)
            {
                continue;
            }

            XAttribute? ctmAttribute = element.Attribute("CTM");
            double[] ctm = ctmAttribute == null ? new[] { 1d, 0d, 0d, 1d, 0d, 0d } : ParseNumbers(ctmAttribute.Value);
            if (ctm.Length != 6)
            {
                continue;
            }

            bool hasNoTranslation = Math.Abs(ctm[4]) < Epsilon && Math.Abs(ctm[5]) < Epsilon;
            bool boundaryHasOffset = Math.Abs(boundary[0]) > Epsilon || Math.Abs(boundary[1]) > Epsilon;

            if (localName == "ImageObject")
            {
                // 转换器按 Boundary 绘制图片；CTM 自带的缩放会造成二次放大。
                if (ctmAttribute == null || hasNoTranslation)
                {
                    element.SetAttributeValue("CTM", "1 0 0 1 0 0");
                }

                continue;
            }

            if (ctmAttribute == null)
            {
                if (boundaryHasOffset)
                {
                    element.SetAttributeValue("CTM", Format(new[] { 1d, 0d, 0d, 1d, boundary[0], boundary[1] }));
                }

                continue;
            }

            if (hasNoTranslation && boundaryHasOffset)
            {
                ctm[4] = boundary[0];
                ctm[5] = boundary[1];
                element.SetAttributeValue("CTM", Format(ctm));
            }
        }

        if (isTemplate)
        {
            RemoveDuplicateGlyphOutlines(document);
        }

        string declaration = document.Declaration?.ToString() ?? "<?xml version=\"1.0\" encoding=\"UTF-8\"?>";
        return declaration + document.ToString(SaveOptions.DisableFormatting);
    }

    private static void RemoveDuplicateGlyphOutlines(XDocument document)
    {
        var textBoxes = new List<double[]>();
        foreach (XElement text in document.Descendants(Ofd + "TextObject"))
        {
            if (!text.Elements(Ofd + "CGTransform").Any())
            {
                continue;
            }

            double[] box = ParseNumbers(text.Attribute("Boundary")?.Value);
            if (box.Length >= 4 && box[2] > 0 && box[3] > 0)
            {
                textBoxes.Add(box);
            }
        }

        if (textBoxes.Count == 0)
        {
            return;
        }

        foreach (XElement path in document.Descendants(Ofd + "PathObject").ToList())
        {
            double[] box = ParseNumbers(path.Attribute("Boundary")?.Value);
            if (box.Length < 4 || box[2] <= 0 || box[3] <= 0 || box[2] * box[3] > 200d)
            {
                continue;
            }

            double centerX = box[0] + box[2] / 2d;
            double centerY = box[1] + box[3] / 2d;

            bool duplicate = textBoxes.Any(text =>
                Math.Abs(centerX - (text[0] + text[2] / 2d)) < 2d
                && Math.Abs(centerY - (text[1] + text[3] / 2d)) < 2d
                && Math.Abs(box[2] - text[2]) < text[2] * 0.7d
                && Math.Abs(box[3] - text[3]) < text[3] * 0.7d);

            if (duplicate)
            {
                path.Remove();
            }
        }
    }

    private static double[] ParseNumbers(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<double>();
        }

        return NumberPattern.Matches(value)
            .Select(match => double.Parse(match.Value, CultureInfo.InvariantCulture))
            .ToArray();
    }

    private static string Format(double[] values)
    {
        return string.Join(" ", values.Select(value => value.ToString("0.######", CultureInfo.InvariantCulture)));
    }
}
