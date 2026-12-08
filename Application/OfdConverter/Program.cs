namespace OfdConverter;

using System.Collections;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

using Ofd.Conversion;
using Ofd.Conversion.Html;
using Ofd.Conversion.Pdf;
using Ofd.Conversion.Svg;
using Ofd.Reader;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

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

        switch (format.ToLowerInvariant())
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

                    if (format == "svg")
                    {
                        var result = new OfdToSvgConverter().ConvertPage(inputPath, entry.Page, entry.OutputPath, options);
                        CollectWarnings(result?.Warnings, warnings);
                    }
                    else
                    {
                        var imageOptions = new OfdToImageOptions
                        {
                            Format = format == "png" ? OfdRasterFormat.Png : OfdRasterFormat.Jpeg,
                            JpegQuality = 90,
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
                var pdfResult = new OfdToPdfConverter().Convert(inputPath, entries[0].OutputPath, options);
                CollectWarnings(pdfResult?.Warnings, warnings);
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

        Console.Write(JsonSerializer.Serialize(new ConvertResult(true, files, warnings), JsonOptions));
        return 0;
    }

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
}
