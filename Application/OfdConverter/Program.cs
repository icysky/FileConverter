namespace OfdConverter;

using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using Ofd.Conversion;
using Ofd.Conversion.Html;
using Ofd.Conversion.Svg;
using AlphaConversionOptions = OfdConverter.PdfAlpha.ConversionOptions;
using OfdPdfConverter = OfdConverter.PdfAlpha.Pdf.OfdToPdfConverter;
using Ofd.Core;
using Ofd.Core.Dom;
using Ofd.Core.Signatures.Appearance;
using Ofd.Reader;
using Ofd.Reader.Model;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using SkiaSharp;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    private static readonly Regex HtmlPageRegex = new(@"(<div class=""ofd-page""[^>]*>)([\s\S]*?)(\n</div>)", RegexOptions.Compiled);

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                return Fail("Missing command. Use --probe or --convert.");
            }

            return args[0] switch
            {
                "--probe" => Probe(args),
                "--convert" => Convert(args),
                _ => Fail($"Unknown command: {args[0]}"),
            };
        }
        catch (Exception exception)
        {
            return Fail(exception.Message);
        }
    }

    private static int Probe(string[] args)
    {
        if (args.Length < 2)
        {
            return Fail("--probe requires an input .ofd path.");
        }

        using var reader = new OFDReader(args[1]);
        int pageCount = reader.GetNumberOfPages();
        Console.Write(JsonSerializer.Serialize(new ProbeResult(pageCount), JsonOptions));
        return 0;
    }

    private static int Convert(string[] args)
    {
        string inputPath = null;
        string format = null;
        string manifestPath = null;
        double dpi = 96;
        bool rasterPdf = false;

        // Accept the input as a positional argument as well, to keep --probe and --convert symmetric.
        if (args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal))
        {
            inputPath = args[1];
        }

        for (int index = inputPath == null ? 1 : 2; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--input":
                    inputPath = Value(args, ref index);
                    break;
                case "--format":
                    format = Value(args, ref index);
                    break;
                case "--manifest":
                    manifestPath = Value(args, ref index);
                    break;
                case "--dpi":
                    dpi = double.Parse(Value(args, ref index), CultureInfo.InvariantCulture);
                    break;
                case "--pdf-raster":
                    rasterPdf = true;
                    break;
                default:
                    return Fail($"Unknown argument: {args[index]}");
            }
        }

        if (string.IsNullOrEmpty(inputPath) || string.IsNullOrEmpty(format) || string.IsNullOrEmpty(manifestPath))
        {
            return Fail("--convert requires --input, --format and --manifest.");
        }

        if (!File.Exists(inputPath))
        {
            return Fail($"Input file does not exist: {inputPath}");
        }

        List<ManifestEntry> entries = ReadManifest(manifestPath);
        if (entries.Count == 0)
        {
            return Fail("The conversion manifest is empty.");
        }

        var options = new ConversionOptions { Overwrite = true };
        var warnings = new List<string>();
        var files = new List<string>();
        string normalizedFormat = format.ToLowerInvariant();

        switch (normalizedFormat)
        {
            case "svg":
            case "png":
            case "jpg":
                foreach (ManifestEntry entry in entries)
                {
                    if (entry.Page < 1)
                    {
                        return Fail($"Invalid page number in manifest: {entry.Page}");
                    }

                    EnsureOutputDirectory(entry.OutputPath);

                    if (normalizedFormat == "svg")
                    {
                        var result = new OfdToSvgConverter().ConvertPage(inputPath, entry.Page, entry.OutputPath, options);
                        CollectWarnings(result?.Warnings, warnings);
                    }
                    else
                    {
                        var imageOptions = new OfdToImageOptions
                        {
                            Format = normalizedFormat == "png" ? OfdRasterFormat.Png : OfdRasterFormat.Jpeg,
                            Dpi = dpi,
                            JpegQuality = 92,
                        };
                        var result = new OfdToImageConverter().ConvertPage(inputPath, entry.Page, entry.OutputPath, options, imageOptions);
                        CollectWarnings(result?.Warnings, warnings);
                    }

                    files.Add(entry.OutputPath);
                }
                break;

            case "pdf":
                if (entries.Count != 1)
                {
                    return Fail("PDF conversion requires exactly one manifest entry.");
                }
                EnsureOutputDirectory(entries[0].OutputPath);
                if (rasterPdf)
                {
                    CreateRasterPdf(inputPath, entries[0].OutputPath, dpi, options);
                }
                else
                {
                    var pdfOptions = new AlphaConversionOptions { Overwrite = true };
                    var pdfResult = new OfdPdfConverter().Convert(inputPath, entries[0].OutputPath, pdfOptions);
                    CollectWarnings(pdfResult?.Warnings, warnings);
                }
                files.Add(entries[0].OutputPath);
                break;

            case "html":
                if (entries.Count != 1)
                {
                    return Fail("HTML conversion requires exactly one manifest entry.");
                }
                EnsureOutputDirectory(entries[0].OutputPath);
                var htmlResult = new OfdToHtmlConverter().Convert(inputPath, entries[0].OutputPath, options);
                CollectWarnings(htmlResult?.Warnings, warnings);
                files.Add(entries[0].OutputPath);
                break;

            default:
                return Fail($"Unsupported output format: {format}");
        }

        // ofdrw-net renders page content only; electronic seals live in signature annotations.
        // Composite the seal image ourselves so that it appears in every output format.
        try
        {
            List<SealPlacement> seals = LoadSeals(inputPath);
            if (seals.Count > 0)
            {
                switch (normalizedFormat)
                {
                    case "svg":
                        OverlaySvg(entries, seals);
                        break;
                    case "png":
                    case "jpg":
                        OverlayRaster(inputPath, entries, seals, normalizedFormat == "png");
                        break;
                    case "pdf":
                        OverlayPdf(entries[0].OutputPath, seals);
                        break;
                    case "html":
                        OverlayHtml(entries[0].OutputPath, seals);
                        break;
                }
            }
        }
        catch (Exception exception)
        {
            warnings.Add("SEAL_OVERLAY_FAILED: " + exception.Message);
        }

        Console.Write(JsonSerializer.Serialize(new ConvertResult(true, files, warnings), JsonOptions));
        return 0;
    }

    private static List<SealPlacement> LoadSeals(string inputPath)
    {
        var result = new List<SealPlacement>();
        using var reader = new OFDReader(inputPath);
        var proxyProperty = typeof(OFDElement).GetProperty("Proxy", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        foreach (StampAnnotEntity entity in reader.GetStampAnnots())
        {
            byte[] imageBytes = entity.GetImageByte();
            if (imageBytes == null || imageBytes.Length == 0)
            {
                continue;
            }

            string imageType = entity.GetImgType() ?? "PNG";
            foreach (StampAnnot annot in entity.GetStampAnnots())
            {
                if (proxyProperty?.GetValue(annot) is not DomElement dom)
                {
                    continue;
                }

                double[] box = ParseNumbers(dom.Attr("Boundary"));
                if (box.Length != 4)
                {
                    continue;
                }

                int page = int.Parse(dom.Attr("PageRef"), CultureInfo.InvariantCulture);
                result.Add(new SealPlacement(page, box[0], box[1], box[2], box[3], imageBytes, imageType));
            }
        }

        return result;
    }

    private static double[] ParseNumbers(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<double>();
        }

        return value.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(part => double.Parse(part, CultureInfo.InvariantCulture))
            .ToArray();
    }

    private static void CreateRasterPdf(string inputPath, string outputPath, double dpi, ConversionOptions options)
    {
        string temporaryDirectory = Path.Combine(Path.GetTempPath(), "ofd-raster-pdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryDirectory);

        try
        {
            using var reader = new OFDReader(inputPath);
            using var document = new PdfDocument();
            int pageCount = reader.GetNumberOfPages();

            for (int page = 1; page <= pageCount; page++)
            {
                string pageImage = Path.Combine(temporaryDirectory, "page-" + page + ".png");
                var imageOptions = new OfdToImageOptions
                {
                    Format = OfdRasterFormat.Png,
                    Dpi = dpi,
                };
                new OfdToImageConverter().ConvertPage(inputPath, page, pageImage, options, imageOptions);

                var pageSize = reader.GetPageSize(page);
                PdfPage pdfPage = document.AddPage();
                pdfPage.Width = XUnit.FromMillimeter(pageSize.Width);
                pdfPage.Height = XUnit.FromMillimeter(pageSize.Height);

                using XGraphics graphics = XGraphics.FromPdfPage(pdfPage);
                using XImage image = XImage.FromFile(pageImage);
                graphics.DrawImage(image, 0, 0, pdfPage.Width.Point, pdfPage.Height.Point);
            }

            document.Save(outputPath);
        }
        finally
        {
            try
            {
                Directory.Delete(temporaryDirectory, true);
            }
            catch (IOException)
            {
                // Temporary files are best-effort only.
            }
        }
    }

    private static void OverlaySvg(List<ManifestEntry> entries, List<SealPlacement> seals)
    {
        foreach (ManifestEntry entry in entries)
        {
            List<SealPlacement> pageSeals = seals.Where(s => s.Page == entry.Page).ToList();
            if (pageSeals.Count == 0)
            {
                continue;
            }

            string svg = File.ReadAllText(entry.OutputPath);
            var fragment = new StringBuilder();
            foreach (SealPlacement seal in pageSeals)
            {
                fragment.Append("<image x=\"").Append(N(seal.X))
                    .Append("\" y=\"").Append(N(seal.Y))
                    .Append("\" width=\"").Append(N(seal.Width))
                    .Append("\" height=\"").Append(N(seal.Height))
                    .Append("\" preserveAspectRatio=\"none\" href=\"data:image/")
                    .Append(MimeType(seal))
                    .Append(";base64,").Append(System.Convert.ToBase64String(seal.ImageBytes)).Append("\"/>");
            }

            int close = svg.LastIndexOf("</svg>", StringComparison.Ordinal);
            if (close >= 0)
            {
                File.WriteAllText(entry.OutputPath, svg.Insert(close, fragment.ToString()));
            }
        }
    }

    private static void OverlayHtml(string outputPath, List<SealPlacement> seals)
    {
        string html = File.ReadAllText(outputPath);
        int pageIndex = 1;
        html = HtmlPageRegex.Replace(html, match =>
        {
            List<SealPlacement> pageSeals = seals.Where(s => s.Page == pageIndex).ToList();
            pageIndex++;
            if (pageSeals.Count == 0)
            {
                return match.Value;
            }

            var fragment = new StringBuilder();
            foreach (SealPlacement seal in pageSeals)
            {
                fragment.Append("<img class=\"ofd-seal\" style=\"position:absolute;left:")
                    .Append(N(seal.X)).Append("mm;top:").Append(N(seal.Y))
                    .Append("mm;width:").Append(N(seal.Width))
                    .Append("mm;height:").Append(N(seal.Height))
                    .Append("mm;z-index:10\" src=\"data:image/")
                    .Append(MimeType(seal))
                    .Append(";base64,").Append(System.Convert.ToBase64String(seal.ImageBytes)).Append("\"/>");
            }

            return match.Groups[1].Value + match.Groups[2].Value + fragment + match.Groups[3].Value;
        });
        File.WriteAllText(outputPath, html);
    }

    private static void OverlayRaster(string inputPath, List<ManifestEntry> entries, List<SealPlacement> seals, bool png)
    {
        using var reader = new OFDReader(inputPath);
        foreach (ManifestEntry entry in entries)
        {
            List<SealPlacement> pageSeals = seals.Where(s => s.Page == entry.Page).ToList();
            if (pageSeals.Count == 0)
            {
                continue;
            }

            var pageSize = reader.GetPageSize(entry.Page);
            byte[] bytes = File.ReadAllBytes(entry.OutputPath);
            using var bitmap = SKBitmap.Decode(bytes);
            if (bitmap == null)
            {
                continue;
            }

            using (var canvas = new SKCanvas(bitmap))
            {
                float scaleX = bitmap.Width / (float)pageSize.Width;
                float scaleY = bitmap.Height / (float)pageSize.Height;
                foreach (SealPlacement seal in pageSeals)
                {
                    using var sealBitmap = SKBitmap.Decode(seal.ImageBytes);
                    if (sealBitmap == null)
                    {
                        continue;
                    }

                    canvas.DrawBitmap(sealBitmap, new SKRect(
                        (float)(seal.X * scaleX),
                        (float)(seal.Y * scaleY),
                        (float)((seal.X + seal.Width) * scaleX),
                        (float)((seal.Y + seal.Height) * scaleY)));
                }
            }

            SKData encoded = bitmap.Encode(png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 92);
            if (encoded != null)
            {
                using (encoded)
                {
                    File.WriteAllBytes(entry.OutputPath, encoded.ToArray());
                }
            }
        }
    }

    private static void OverlayPdf(string outputPath, List<SealPlacement> seals)
    {
        using var document = PdfReader.Open(outputPath, PdfDocumentOpenMode.Modify);
        foreach (SealPlacement seal in seals)
        {
            if (seal.Page < 1 || seal.Page > document.PageCount)
            {
                continue;
            }

            using var stream = new MemoryStream(seal.ImageBytes);
            XImage image = XImage.FromStream(stream);
            using (XGraphics graphics = XGraphics.FromPdfPage(document.Pages[seal.Page - 1]))
            {
                graphics.DrawImage(
                    image,
                    XUnit.FromMillimeter(seal.X).Point,
                    XUnit.FromMillimeter(seal.Y).Point,
                    XUnit.FromMillimeter(seal.Width).Point,
                    XUnit.FromMillimeter(seal.Height).Point);
            }
        }
        document.Save(outputPath);
    }

    private static string MimeType(SealPlacement seal)
    {
        string type = seal.ImageType.ToUpperInvariant();
        return type == "JPG" || type == "JPEG" ? "jpeg" : "png";
    }

    private static string N(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Value(string[] args, ref int index)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"Missing value for {args[index]}.");
        }

        index++;
        return args[index];
    }

    private static List<ManifestEntry> ReadManifest(string manifestPath)
    {
        var entries = new List<ManifestEntry>();
        foreach (string line in File.ReadAllLines(manifestPath))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            int separator = line.IndexOf('|');
            if (separator <= 0 || separator == line.Length - 1)
            {
                throw new FormatException($"Invalid manifest line: {line}");
            }

            int page = int.Parse(line[..separator], CultureInfo.InvariantCulture);
            entries.Add(new ManifestEntry(page, line[(separator + 1)..]));
        }

        return entries;
    }

    private static void EnsureOutputDirectory(string outputPath)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    private static void CollectWarnings(IEnumerable source, List<string> warnings)
    {
        if (source == null)
        {
            return;
        }

        foreach (object warning in source)
        {
            if (warning == null)
            {
                continue;
            }

            string code = GetProperty(warning, "Code");
            string message = GetProperty(warning, "Message");
            warnings.Add(string.IsNullOrEmpty(code) ? message ?? warning.ToString() : $"{code}: {message}");
        }
    }

    private static string GetProperty(object value, string name)
    {
        return value.GetType().GetProperty(name)?.GetValue(value)?.ToString();
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private sealed record ProbeResult(int PageCount);

    private sealed record ConvertResult(bool Ok, List<string> Files, List<string> Warnings);

    private sealed record ManifestEntry(int Page, string OutputPath);

    private sealed record SealPlacement(int Page, double X, double Y, double Width, double Height, byte[] ImageBytes, string ImageType);
}
