using System.Globalization;
using Ofd.Core.BasicStructure.PageObj.Layer.Block;
using Ofd.Core.BasicType;
using Ofd.Core.Graph.PathObj;
using Ofd.Core.PageDescription.Clips;
using Ofd.Core.PageDescription.Color.Color;
using Ofd.Core.PageDescription.DrawParam;
using Ofd.Core.Text.Font;
using Ofd.Core.Text.Text;
using Ofd.Reader;
using Ofd.Reader.Tools;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;
using SkiaSharp;

namespace OfdConverter.PdfAlpha.Pdf;

/// <summary>
/// OFD → PDF：按页遍历 <see cref="PageContentWalker"/> 的图元，用 PDFsharp 直接写矢量页面
/// （文字、路径、图片保持矢量，不经过位图）。无法可靠表达的图元记录诊断并跳过，不静默丢失。
/// </summary>
public sealed class OfdToPdfConverter
{
    /// <summary>把整份文档转换为单个 PDF 文件。</summary>
    public ConversionResult Convert(
        string inputPath,
        string outputPath,
        ConversionOptions? options = null,
        OfdToPdfOptions? pdfOptions = null,
        CancellationToken cancellationToken = default)
    {
        var conversionOptions = options ?? new ConversionOptions();
        using var context = new ConversionContext(conversionOptions, cancellationToken);

        context.ValidateInputFile(inputPath);
        string fullOutputPath = context.ValidateOutputPath(outputPath, inputPath);

        using var reader = new OFDReader(inputPath);
        int pageCount = reader.GetNumberOfPages();
        context.EnsurePageCount(pageCount);

        int[] pages = Enumerable.Range(1, pageCount).ToArray();
        return Render(context, reader, pages, fullOutputPath, pdfOptions);
    }

    /// <summary>把指定页转换为单页 PDF 文件。</summary>
    public ConversionResult ConvertPage(
        string inputPath,
        int pageNum,
        string outputPath,
        ConversionOptions? options = null,
        OfdToPdfOptions? pdfOptions = null,
        CancellationToken cancellationToken = default)
    {
        var conversionOptions = options ?? new ConversionOptions();
        using var context = new ConversionContext(conversionOptions, cancellationToken);

        context.ValidateInputFile(inputPath);
        string fullOutputPath = context.ValidateOutputPath(outputPath, inputPath);

        using var reader = new OFDReader(inputPath);
        int pageCount = reader.GetNumberOfPages();
        context.EnsurePageCount(pageCount);

        if (pageNum < 1 || pageNum > pageCount)
            throw new ConversionRejectedException(
                ConversionDiagnosticCodes.PageOutOfRange,
                $"页码超出范围：{pageNum}，总页数 {pageCount}");

        return Render(context, reader, new[] { pageNum }, fullOutputPath, pdfOptions);
    }

    private static ConversionResult Render(
        ConversionContext context,
        OFDReader reader,
        int[] pages,
        string outputPath,
        OfdToPdfOptions? pdfOptions)
    {
        var options = pdfOptions ?? new OfdToPdfOptions();
        string tempPath = Path.Combine(context.EnsureWorkDirectory(), "output.pdf");

        for (int attempt = 0; attempt < 2; attempt++)
        {
            bool retryWithoutEmbeddedFonts = attempt == 1;
            var diagnostics = new List<ConversionDiagnostic>();

            using var builder = new PdfDocumentBuilder(
                reader,
                options,
                diagnostics,
                context.CancellationToken,
                retryWithoutEmbeddedFonts ? false : null);
            using var document = builder.Build(pages);

            if (options.FailOnUnsupported && builder.HasUnsupported)
                throw new ConversionRejectedException(
                    ConversionDiagnosticCodes.PdfUnsupportedElement,
                    "存在无法可靠表达的图元，已按配置中止转换");

            try
            {
                document.Save(tempPath);
            }
            catch (ArgumentOutOfRangeException) when (!retryWithoutEmbeddedFonts && options.EmbedFonts)
            {
                continue;
            }

            foreach (var diagnostic in diagnostics)
            {
                if (diagnostic.Severity == ConversionDiagnosticSeverity.Error)
                    context.AddError(diagnostic.Code, diagnostic.Message);
                else
                    context.AddWarning(diagnostic.Code, diagnostic.Message);
            }

            if (retryWithoutEmbeddedFonts)
            {
                context.AddWarning(
                    ConversionDiagnosticCodes.PdfFontEmbedFailed,
                    "字体子集化失败，已禁用内嵌字体重试并改用回退字体");
            }

            return ConversionOutput.WriteFile(context, tempPath, outputPath);
        }

        throw new InvalidOperationException("PDF 字体子集化重试失败。");
    }
}

/// <summary>PDF 文档构建器：一页一页按 OFD 图元绘制。</summary>
internal sealed class PdfDocumentBuilder : IDisposable
{
    private const double PointsPerMillimeter = 72d / 25.4d;

    private readonly OFDReader _reader;
    private readonly OfdToPdfOptions _options;
    private readonly bool _embedFonts;
    private readonly List<ConversionDiagnostic> _diagnostics;
    private readonly CancellationToken _cancellationToken;

    private readonly HashSet<string> _warned = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Id, double Size), XFont?> _fonts = new();
    private readonly Dictionary<string, XFontSource> _fontSources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XImage?> _images = new(StringComparer.Ordinal);
    private readonly List<IDisposable> _resources = new();

    static PdfDocumentBuilder()
    {
        // PDFsharp Core 默认不解析系统字体；Windows 下打开内置解析器，供未嵌入字体的文档兜底。
        if (!OperatingSystem.IsWindows() || GlobalFontSettings.UseWindowsFontsUnderWindows) return;

        try
        {
            GlobalFontSettings.UseWindowsFontsUnderWindows = true;
        }
        catch (InvalidOperationException)
        {
            // 宿主已初始化字体工厂且拒绝修改，忽略即可：后续会退到内置字体。
        }
    }

    public PdfDocumentBuilder(
        OFDReader reader,
        OfdToPdfOptions options,
        List<ConversionDiagnostic> diagnostics,
        CancellationToken cancellationToken,
        bool? embedFontsOverride = null)
    {
        _reader = reader;
        _options = options;
        _embedFonts = embedFontsOverride ?? options.EmbedFonts;
        _diagnostics = diagnostics;
        _cancellationToken = cancellationToken;
    }

    public bool HasUnsupported { get; private set; }

    public PdfDocument Build(IReadOnlyList<int> pages)
    {
        var document = new PdfDocument();
        document.Options.CompressContentStreams = _options.CompressContent;
        if (!string.IsNullOrWhiteSpace(_options.Title)) document.Info.Title = _options.Title!;

        try
        {
            foreach (int pageNum in pages)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                AddPage(document, pageNum);
            }

            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private void AddPage(PdfDocument document, int pageNum)
    {
        var pageSize = _reader.GetPageSize(pageNum);
        var page = document.AddPage();
        page.Width = XUnit.FromMillimeter(pageSize.Width);
        page.Height = XUnit.FromMillimeter(pageSize.Height);

        var pageInfo = _reader.GetPageInfo(pageNum);
        using var graphics = XGraphics.FromPdfPage(page);

        foreach (var item in PageContentWalker.Walk(pageInfo))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            RenderItem(item, graphics);
        }
    }

    private void RenderItem(PageGraphicItem item, XGraphics graphics)
    {
        graphics.Save();
        try
        {
            var matrix = ToPageMatrix(item.Ctm);
            if (matrix.HasValue) graphics.MultiplyTransform(matrix.Value);

            var clips = GetClips(item.Element);
            if (clips != null && clips.GetClips().Count > 0 && !TryApplyClips(clips, graphics)) return;

            switch (item.Element)
            {
                case TextObject text:
                    RenderText(text, graphics);
                    break;
                case PathObject path:
                    RenderPath(path, graphics);
                    break;
                case ImageObject image:
                    RenderImage(image, graphics);
                    break;
                case CompositeObject:
                    Unsupported(
                        ConversionDiagnosticCodes.PdfUnsupportedElement,
                        "CompositeObject 需要解析 ResourceID 指向的矢量内容，暂不支持");
                    break;
                default:
                    Unsupported(
                        ConversionDiagnosticCodes.PdfUnsupportedElement,
                        $"不支持的页块类型：{item.Element.GetType().Name}");
                    break;
            }
        }
        finally
        {
            graphics.Restore();
        }
    }

    private void RenderText(TextObject text, XGraphics graphics)
    {
        var codes = text.GetTextCodes();
        if (codes.Count == 0) return;

        double size;
        try
        {
            size = text.GetSize();
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            Unsupported(ConversionDiagnosticCodes.PdfUnsupportedElement, "文字对象缺少有效字号（Size）");
            return;
        }

        bool fill = text.GetFill();
        bool stroke = text.GetStroke();
        if (!fill && !stroke) return;

        var drawParam = ResolveDrawParam(text.GetDrawParam());
        CT_Color? fillColor = text.GetFillColor() ?? drawParam?.GetFillColor();
        CT_Color? strokeColor = text.GetStrokeColor() ?? drawParam?.GetStrokeColor();
        int alpha = text.GetAlpha();

        if (Math.Abs(text.GetHScale() - 1d) > 1e-9)
        {
            Warn(
                ConversionDiagnosticCodes.PdfUnsupportedElement,
                "文字水平缩放（HScale）暂不应用，按原始字形宽度输出");
        }

        if (text.GetCharDirection() != Direction.Angle_0)
        {
            Warn(
                ConversionDiagnosticCodes.PdfUnsupportedElement,
                "逐字符方向（CharDirection）暂不应用");
        }

        if (stroke)
        {
            Unsupported(
                ConversionDiagnosticCodes.PdfTextStrokeUnsupported,
                fill ? "文字描边暂不输出，仅输出填充" : "无填充的描边文字暂按填充输出");
        }

        if (!fill) fillColor = strokeColor;

        var font = ResolveFont(text, size);
        if (font == null)
        {
            Unsupported(ConversionDiagnosticCodes.PdfFontMissing, "文字字体不可用，已跳过该文字对象");
            return;
        }

        var brush = new XSolidBrush(ToXColor(fillColor, alpha));
        int rotation = (int)text.GetReadDirection() * 90;

        foreach (var code in codes)
        {
            string? content = code.GetContent();
            if (string.IsNullOrEmpty(content)) continue;

            double x = code.GetX() ?? 0d;
            double y = code.GetY() ?? 0d;
            double[] deltaX = ReadDelta(code.GetDeltaX());
            double[] deltaY = ReadDelta(code.GetDeltaY());

            if (deltaX.Length == 0 && deltaY.Length == 0)
            {
                DrawTextAt(content, x, y);
                continue;
            }

            for (int i = 0; i < content.Length; i++)
            {
                if (i > 0)
                {
                    if (i - 1 < deltaX.Length) x += deltaX[i - 1];
                    if (i - 1 < deltaY.Length) y += deltaY[i - 1];
                }

                DrawTextAt(content[i].ToString(), x, y);
            }
        }

        void DrawTextAt(string value, double x, double y)
        {
            bool rotated = rotation != 0;
            if (rotated)
            {
                graphics.Save();
                graphics.RotateAtTransform(rotation, new XPoint(x, y));
            }

            graphics.DrawString(value, font, brush, x, y);

            if (rotated) graphics.Restore();
        }
    }

    private void RenderPath(PathObject path, XGraphics graphics)
    {
        bool fill = path.GetFill();
        bool stroke = path.GetStroke();
        if (!fill && !stroke) return;

        if (!OfdPathGeometry.TryBuildPdf(path, out XGraphicsPath? pdfPath, out string? unsupportedOperator)
            || pdfPath == null)
        {
            if (unsupportedOperator != null)
            {
                Unsupported(
                    ConversionDiagnosticCodes.PdfUnsupportedElement,
                    $"路径操作符 {unsupportedOperator} 暂不支持，已跳过该图元");
            }

            return;
        }

        var drawParam = ResolveDrawParam(path.GetDrawParam());
        CT_Color? fillColor = path.GetFillColor() ?? drawParam?.GetFillColor();
        CT_Color? strokeColor = path.GetStrokeColor() ?? drawParam?.GetStrokeColor();
        double lineWidth = path.GetLineWidth() ?? drawParam?.GetLineWidth() ?? 0.353d;
        var dash = path.GetDashPattern() ?? drawParam?.GetDashPattern();
        int alpha = path.GetAlpha();

        pdfPath.FillMode = path.GetRule() == Rule.Even_Odd ? XFillMode.Alternate : XFillMode.Winding;

        XBrush? brush = fill ? new XSolidBrush(ToXColor(fillColor, alpha)) : null;
        XPen? pen = stroke
            ? CreatePen(
                strokeColor,
                alpha,
                lineWidth,
                dash,
                path.GetDashOffset(),
                path.GetCap(),
                path.GetJoin(),
                path.GetMiterLimit())
            : null;

        if (brush != null && pen != null) graphics.DrawPath(pen, brush, pdfPath);
        else if (brush != null) graphics.DrawPath(brush, pdfPath);
        else if (pen != null) graphics.DrawPath(pen, pdfPath);
    }

    private void RenderImage(ImageObject image, XGraphics graphics)
    {
        var resourceId = image.GetResourceID();
        if (resourceId == null)
        {
            Unsupported(ConversionDiagnosticCodes.PdfImageMissing, "图像对象缺少 ResourceID，已跳过");
            return;
        }

        string id = resourceId.ToString();
        byte[]? bytes;
        try
        {
            bytes = _reader.GetResMgt()?.GetImageByteArray(id);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            Unsupported(ConversionDiagnosticCodes.PdfImageMissing, $"读取图像资源 {id} 失败：{ex.Message}");
            return;
        }

        if (bytes == null)
        {
            Unsupported(ConversionDiagnosticCodes.PdfImageMissing, $"图像资源 {id} 不存在或不是图片");
            return;
        }

        var xImage = GetXImage(id, bytes);
        if (xImage == null)
        {
            Unsupported(ConversionDiagnosticCodes.PdfImageMissing, $"图像资源 {id} 解码失败");
            return;
        }

        var boundary = image.GetBoundary();
        if (boundary == null)
        {
            Unsupported(ConversionDiagnosticCodes.PdfImageMissing, $"图像资源 {id} 缺少 Boundary");
            return;
        }

        if (image.GetImageMask() != null)
        {
            Warn(ConversionDiagnosticCodes.PdfImageMissing, $"图像资源 {id} 带蒙版，当前仅绘制原图");
        }

        int alpha = image.GetAlpha();
        if (alpha != 255)
        {
            Warn(ConversionDiagnosticCodes.PdfAlphaUnsupported, $"图像资源 {id} 的透明度暂不输出");
        }

        graphics.DrawImage(
            xImage,
            boundary.TopLeftX,
            boundary.TopLeftY,
            boundary.Width,
            boundary.Height);
    }

    private bool TryApplyClips(Clips clips, XGraphics graphics)
    {
        foreach (var clip in clips.GetClips())
        {
            var areas = clip.GetAreas();
            if (areas.Count == 0)
            {
                Unsupported(ConversionDiagnosticCodes.PdfUnsupportedClip, "裁剪区没有 Area，已跳过该图元");
                return false;
            }

            var combined = new XGraphicsPath();

            foreach (var area in areas)
            {
                IClipAble? clipObject;
                try
                {
                    clipObject = area.GetClipObj();
                }
                catch (ArgumentException)
                {
                    Unsupported(ConversionDiagnosticCodes.PdfUnsupportedClip, "裁剪对象类型未知，已跳过该图元");
                    return false;
                }

                if (clipObject is not CT_Path clipPath)
                {
                    Unsupported(
                        ConversionDiagnosticCodes.PdfUnsupportedClip,
                        $"文字裁剪（{clipObject?.GetType().Name ?? "null"}）暂不支持，已跳过该图元");
                    return false;
                }

                var areaMatrix = ToMatrix(area.GetCTM());
                if (!OfdPathGeometry.TryBuildPdf(clipPath, areaMatrix, out XGraphicsPath? areaPath, out _)
                    || areaPath == null)
                {
                    Unsupported(ConversionDiagnosticCodes.PdfUnsupportedClip, "裁剪路径为空或含不支持的操作符");
                    return false;
                }

                combined.AddPath(areaPath, connect: false);
            }

            graphics.IntersectClip(combined);
        }

        return true;
    }

    private XPen CreatePen(
        CT_Color? color,
        int alpha,
        double lineWidth,
        ST_Array? dash,
        double dashOffset,
        LineCapType cap,
        LineJoinType join,
        double miterLimit)
    {
        var pen = new XPen(ToXColor(color, alpha), lineWidth)
        {
            LineCap = cap switch
            {
                LineCapType.Round => XLineCap.Round,
                LineCapType.Square => XLineCap.Square,
                _ => XLineCap.Flat,
            },
            LineJoin = join switch
            {
                LineJoinType.Round => XLineJoin.Round,
                LineJoinType.Bevel => XLineJoin.Bevel,
                _ => XLineJoin.Miter,
            },
        };

        if (miterLimit > 0d) pen.MiterLimit = miterLimit;

        double[] pattern = dash?.ToDouble() ?? Array.Empty<double>();
        if (pattern.Length == 0) return pen;

        try
        {
            pen.DashStyle = XDashStyle.Custom;
            pen.DashPattern = pattern;
            if (dashOffset != 0d) pen.DashOffset = dashOffset;
        }
        catch (ArgumentException)
        {
            // PDFsharp 拒绝非法虚线数组时退回实线，避免整页转换失败。
            Warn(ConversionDiagnosticCodes.PdfUnsupportedElement, "虚线参数非法，已按实线输出");
            pen.DashStyle = XDashStyle.Solid;
        }

        return pen;
    }

    private XFont? ResolveFont(CT_Text text, double size)
    {
        var refId = text.GetFont();
        if (refId == null)
        {
            Warn(ConversionDiagnosticCodes.PdfFontNotEmbedded, "文字对象未引用字体资源，使用内置字体");
            return CreateFallbackFont(size, "(未引用)");
        }

        string id = refId.ToString();
        var key = (id, size);
        if (_fonts.TryGetValue(key, out XFont? cached)) return cached;

        CT_Font? font = null;
        try
        {
            font = _reader.GetResMgt()?.GetFont(id);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException)
        {
            Warn(ConversionDiagnosticCodes.PdfFontMissing, $"读取字体资源 {id} 失败：{ex.Message}");
        }

        if (font == null)
        {
            Warn(ConversionDiagnosticCodes.PdfFontMissing, $"字体资源 {id} 不存在，使用内置字体");
            var fallback = CreateFallbackFont(size, id);
            _fonts[key] = fallback;
            return fallback;
        }

        var result = TryCreateEmbeddedFont(font, size) ?? TryCreateResolvedFont(font, size);
        result ??= CreateFallbackFont(size, font.GetFamilyName() ?? font.GetFontName() ?? id);

        _fonts[key] = result;
        return result;
    }

    private XFont? TryCreateEmbeddedFont(CT_Font font, double size)
    {
        if (!_embedFonts) return null;

        string family = font.GetFamilyName() ?? font.GetFontName() ?? "(未知)";
        var fontFile = font.GetFontFile();
        if (fontFile == null)
        {
            Warn(ConversionDiagnosticCodes.PdfFontNotEmbedded, $"字体 {family} 未嵌入字体文件，尝试使用系统字体");
            return null;
        }

        string path = Path.GetFullPath(Path.Combine(
            _reader.GetWorkDir(),
            fontFile.Loc.TrimStart('/').Replace('/', Path.DirectorySeparatorChar)));

        if (!File.Exists(path))
        {
            Warn(ConversionDiagnosticCodes.PdfFontMissing, $"字体文件不存在：{path}");
            return null;
        }

        if (Path.GetExtension(path).Equals(".ttc", StringComparison.OrdinalIgnoreCase))
        {
            Warn(ConversionDiagnosticCodes.PdfFontNotEmbedded, $"字体 {family} 为 TTC 字体集合，暂不内嵌");
            return null;
        }

        if (!IsUsableFontFile(path))
        {
            Warn(
                ConversionDiagnosticCodes.PdfFontNotEmbedded,
                $"字体 {family} 的文件 {Path.GetFileName(path)} 不是 PDFsharp 可用的 TrueType/OpenType 字体，改用回退字体");
            return null;
        }

        return CreateFontFromFile(path, size, family);
    }

    private XFont? TryCreateResolvedFont(CT_Font font, double size)
    {
        string family = font.GetFamilyName() ?? font.GetFontName() ?? string.Empty;

        string? mapped = _options.FontFileResolver?.Invoke(family);
        if (!string.IsNullOrWhiteSpace(mapped) && File.Exists(mapped))
        {
            var fromResolver = CreateFontFromFile(mapped, size, family);
            if (fromResolver != null) return fromResolver;
        }

        if (string.IsNullOrWhiteSpace(family)) return null;

        try
        {
            return new XFont(
                family,
                size,
                XFontStyleEx.Regular,
                new XPdfFontOptions(PdfFontEmbedding.TryComputeSubset));
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NullReferenceException)
        {
            Warn(ConversionDiagnosticCodes.PdfFontNotEmbedded, $"系统字体 {family} 不可用：{ex.Message}");
            return null;
        }
    }

    private XFont? CreateFallbackFont(double size, string family)
    {
        string? path = Ofd.Font.BuiltinFonts.NotoSerifPath();
        if (path == null)
        {
            Warn(ConversionDiagnosticCodes.PdfFontMissing, "内置兜底字体缺失，无法输出文字");
            return null;
        }

        var font = CreateFontFromFile(path, size, family);
        if (font != null)
        {
            Warn(
                ConversionDiagnosticCodes.PdfFontSubstituted,
                $"字体 {family} 未嵌入且无法解析，已改用内置 Noto Serif SC（OFL）");
        }

        return font;
    }

    private static bool IsUsableFontFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[12];
            stream.ReadExactly(header);

            uint version = ReadUInt32BigEndian(header);
            if (version != 0x00010000u && version != 0x4F54544Fu) return false;

            int tableCount = ReadUInt16BigEndian(header[4..6]);
            if (tableCount < 8 || tableCount > 256) return false;

            var directory = new byte[tableCount * 16];
            stream.ReadExactly(directory);

            var tags = new HashSet<string>(StringComparer.Ordinal);
            for (int index = 0; index < tableCount; index++)
            {
                int offset = index * 16;
                string tag = $"{(char)directory[offset]}{(char)directory[offset + 1]}{(char)directory[offset + 2]}{(char)directory[offset + 3]}";
                ulong tableOffset = ReadUInt32BigEndian(directory.AsSpan(offset + 8, 4));
                ulong tableLength = ReadUInt32BigEndian(directory.AsSpan(offset + 12, 4));
                if (tableOffset + tableLength > (ulong)stream.Length) return false;
                tags.Add(tag);
            }

            string[] required = version == 0x4F54544Fu
                ? ["head", "hhea", "hmtx", "maxp", "name", "cmap", "post", "OS/2", "CFF "]
                : ["head", "hhea", "hmtx", "maxp", "name", "cmap", "post", "OS/2", "glyf", "loca"];

            return required.All(tags.Contains);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static uint ReadUInt32BigEndian(ReadOnlySpan<byte> bytes) =>
        ((uint)bytes[0] << 24) | ((uint)bytes[1] << 16) | ((uint)bytes[2] << 8) | bytes[3];

    private static int ReadUInt16BigEndian(ReadOnlySpan<byte> bytes) =>
        (bytes[0] << 8) | bytes[1];

    private XFont? CreateFontFromFile(string path, double size, string family)
    {
        try
        {
            if (!_fontSources.TryGetValue(path, out var source))
            {
                source = XFontSource.CreateFromFile(path);
                _fontSources[path] = source;
            }

            var typeface = new XGlyphTypeface(source);
            return new XFont(
                typeface,
                size,
                new XPdfFontOptions(PdfFontEmbedding.TryComputeSubset));
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException
                                       or NotSupportedException or NullReferenceException)
        {
            Warn(
                ConversionDiagnosticCodes.PdfFontEmbedFailed,
                $"字体 {family} 嵌入失败（{Path.GetFileName(path)}）：{ex.Message}");
            return null;
        }
    }

    private XImage? GetXImage(string id, byte[] bytes)
    {
        if (_images.TryGetValue(id, out XImage? cached)) return cached;

        XImage? image = null;
        try
        {
            byte[] data = bytes;
            if (IsJbig2(bytes))
            {
                using var bitmap = ImageUtils.ReadJb2(new MemoryStream(bytes));
                using var skImage = SKImage.FromBitmap(bitmap);
                using var encoded = skImage.Encode(SKEncodedImageFormat.Png, 100);
                data = encoded.ToArray();
            }

            var stream = new MemoryStream(data, writable: false);
            _resources.Add(stream);
            image = XImage.FromStream(stream);
            _resources.Add(image);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException
                                       or NotSupportedException or InvalidOperationException)
        {
            Warn(ConversionDiagnosticCodes.PdfImageMissing, $"图像资源 {id} 解码失败：{ex.Message}");
        }

        _images[id] = image;
        return image;
    }

    private static bool IsJbig2(byte[] bytes) =>
        bytes.Length >= 4
        && bytes[0] == 0x97
        && bytes[1] == (byte)'J'
        && bytes[2] == (byte)'B'
        && bytes[3] == (byte)'2';

    private CT_DrawParam? ResolveDrawParam(ST_RefID? id) =>
        id == null ? null : _reader.GetResMgt()?.GetDrawParamFinal(id.ToString());

    private XColor ToXColor(CT_Color? color, int alpha)
    {
        int opacity = Math.Clamp(alpha, 0, 255);

        if (color == null) return XColor.FromArgb(opacity, XColors.Black);

        if (color.GetIndex() != null)
        {
            Warn(ConversionDiagnosticCodes.PdfColorUnsupported, "索引颜色暂不解析，使用默认颜色");
            return XColor.FromArgb(opacity, XColors.Black);
        }

        var value = color.GetValue();
        if (value == null) return XColor.FromArgb(opacity, XColors.Black);

        var raw = value.GetArray();
        if (raw.Count == 1)
        {
            int gray = Channel(raw[0]);
            return XColor.FromArgb(opacity, gray, gray, gray);
        }

        if (raw.Count == 3)
        {
            return XColor.FromArgb(opacity, Channel(raw[0]), Channel(raw[1]), Channel(raw[2]));
        }

        Warn(
            ConversionDiagnosticCodes.PdfColorUnsupported,
            $"颜色通道数 {raw.Count} 暂不支持，使用默认颜色");
        return XColor.FromArgb(opacity, XColors.Black);
    }

    private static int Channel(string value)
    {
        try
        {
            int channel = value.StartsWith('#')
                ? int.Parse(value[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                : (int)Math.Round(double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture));
            return Math.Clamp(channel, 0, 255);
        }
        catch (FormatException)
        {
            return 0;
        }
        catch (OverflowException)
        {
            return 255;
        }
    }

    private static Clips? GetClips(Ofd.Core.BasicStructure.PageObj.Layer.IPageBlockType element) =>
        element switch
        {
            TextObject text => text.GetClips(),
            PathObject path => path.GetClips(),
            ImageObject image => image.GetClips(),
            _ => null,
        };

    private static double[] ReadDelta(ST_Array? delta)
    {
        if (delta == null) return Array.Empty<double>();

        try
        {
            return delta.ToDouble();
        }
        catch (FormatException)
        {
            return Array.Empty<double>();
        }
    }

    private static XMatrix? ToMatrix(ST_Array? ctm)
    {
        if (ctm == null || ctm.Size() != 6) return null;

        double[] values;
        try
        {
            values = ctm.ToDouble();
        }
        catch (FormatException)
        {
            return null;
        }

        // OFD 的 CTM 与 PDFsharp 同为行向量约定：[a b c d e f] → (x, y, 1) 乘 3×3 矩阵。
        return new XMatrix(values[0], values[1], values[2], values[3], values[4], values[5]);
    }

    /// <summary>
    /// 图元矩阵：OFD 用毫米、PDFsharp 用点，先把 CTM 右乘缩放矩阵再交给 XGraphics。
    /// 这样页内所有绘制坐标都可以直接沿用 OFD 的毫米值。
    /// </summary>
    private static XMatrix? ToPageMatrix(ST_Array? ctm)
    {
        var matrix = ToMatrix(ctm);
        if (matrix == null) return null;

        var m = matrix.Value;
        return new XMatrix(
            m.M11 * PointsPerMillimeter,
            m.M12 * PointsPerMillimeter,
            m.M21 * PointsPerMillimeter,
            m.M22 * PointsPerMillimeter,
            m.OffsetX * PointsPerMillimeter,
            m.OffsetY * PointsPerMillimeter);
    }

    private void Unsupported(string code, string message) => Warn(code, message, unsupported: true);

    private void Warn(string code, string message, bool unsupported = false)
    {
        if (unsupported) HasUnsupported = true;
        if (_warned.Add(code + "\u0000" + message))
            _diagnostics.Add(new ConversionDiagnostic(code, ConversionDiagnosticSeverity.Warning, message));
    }

    public void Dispose()
    {
        for (int i = _resources.Count - 1; i >= 0; i--)
        {
            try
            {
                _resources[i].Dispose();
            }
            catch (ObjectDisposedException)
            {
                // 已释放的资源忽略。
            }
        }

        _resources.Clear();
    }
}
