namespace OfdConverter.PdfAlpha;

/// <summary>转换结果状态。</summary>
public enum ConversionStatus
{
    /// <summary>转换成功并已写出结果。</summary>
    Succeeded,

    /// <summary>按策略拒绝转换（输入/输出不满足约束），未写出结果。</summary>
    Rejected,

    /// <summary>转换过程中失败，未写出结果或已回滚。</summary>
    Failed,
}

/// <summary>诊断级别。</summary>
public enum ConversionDiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>转换诊断项：稳定错误码 + 级别 + 可读消息。</summary>
public sealed record ConversionDiagnostic(string Code, ConversionDiagnosticSeverity Severity, string Message);

/// <summary>转换诊断错误码。</summary>
public static class ConversionDiagnosticCodes
{
    public const string InputNotFound = "INPUT_NOT_FOUND";
    public const string InputTooLarge = "INPUT_TOO_LARGE";
    public const string PageLimitExceeded = "PAGE_LIMIT_EXCEEDED";
    public const string OutputTooLarge = "OUTPUT_TOO_LARGE";
    public const string OutputExists = "OUTPUT_EXISTS";
    public const string OutputSameAsInput = "OUTPUT_SAME_AS_INPUT";
    public const string OutputDirectoryMissing = "OUTPUT_DIRECTORY_MISSING";
    public const string Cancelled = "CANCELLED";
    public const string UnsupportedInput = "UNSUPPORTED_INPUT";
    public const string PageOutOfRange = "PAGE_OUT_OF_RANGE";
    public const string SvgUnsupportedElement = "SVG_UNSUPPORTED_ELEMENT";
    public const string SvgUnsupportedClip = "SVG_UNSUPPORTED_CLIP";
    public const string SvgFontNotEmbedded = "SVG_FONT_NOT_EMBEDDED";
    public const string SvgFontMissing = "SVG_FONT_MISSING";
    public const string SvgImageMissing = "SVG_IMAGE_MISSING";
    public const string SvgImageNotEmbedded = "SVG_IMAGE_NOT_EMBEDDED";
    public const string SvgImageMaskUnsupported = "SVG_IMAGE_MASK_UNSUPPORTED";
    public const string SvgPathUnsupported = "SVG_PATH_UNSUPPORTED";
    public const string SvgColorUnsupported = "SVG_COLOR_UNSUPPORTED";
    public const string SvgHScaleUnsupported = "SVG_HSCALE_UNSUPPORTED";
    public const string SvgTextDirectionUnsupported = "SVG_TEXT_DIRECTION_UNSUPPORTED";
    public const string TextEmpty = "TEXT_EMPTY";
    public const string TextInvalidEncoding = "TEXT_INVALID_ENCODING";
    public const string TextFontMissing = "TEXT_FONT_MISSING";
    public const string ImageEmpty = "IMAGE_EMPTY";
    public const string ImageDecodeFailed = "IMAGE_DECODE_FAILED";
    public const string RasterPageTooLarge = "RASTER_PAGE_TOO_LARGE";
    public const string RasterUnsupportedElement = "RASTER_UNSUPPORTED_ELEMENT";
    public const string RasterUnsupportedClip = "RASTER_UNSUPPORTED_CLIP";
    public const string RasterImageMissing = "RASTER_IMAGE_MISSING";
    public const string RasterFontMissing = "RASTER_FONT_MISSING";
    public const string RasterColorUnsupported = "RASTER_COLOR_UNSUPPORTED";
    public const string PdfUnsupportedElement = "PDF_UNSUPPORTED_ELEMENT";
    public const string PdfUnsupportedClip = "PDF_UNSUPPORTED_CLIP";
    public const string PdfTextStrokeUnsupported = "PDF_TEXT_STROKE_UNSUPPORTED";
    public const string PdfImageMissing = "PDF_IMAGE_MISSING";
    public const string PdfFontMissing = "PDF_FONT_MISSING";
    public const string PdfFontNotEmbedded = "PDF_FONT_NOT_EMBEDDED";
    public const string PdfFontEmbedFailed = "PDF_FONT_EMBED_FAILED";
    public const string PdfFontSubstituted = "PDF_FONT_SUBSTITUTED";
    public const string PdfColorUnsupported = "PDF_COLOR_UNSUPPORTED";
    public const string PdfAlphaUnsupported = "PDF_ALPHA_UNSUPPORTED";
    public const string PdfImportFailed = "PDF_IMPORT_FAILED";
    public const string PdfImportEncrypted = "PDF_IMPORT_ENCRYPTED";
    public const string PdfImportUnsupportedElement = "PDF_IMPORT_UNSUPPORTED_ELEMENT";
    public const string PdfImportClipUnsupported = "PDF_IMPORT_CLIP_UNSUPPORTED";
    public const string PdfImportImageFailed = "PDF_IMPORT_IMAGE_FAILED";
    public const string PdfImportFontSubstituted = "PDF_IMPORT_FONT_SUBSTITUTED";
    public const string PdfImportColorUnsupported = "PDF_IMPORT_COLOR_UNSUPPORTED";
    public const string PdfImportTextOrientationUnsupported = "PDF_IMPORT_TEXT_ORIENTATION_UNSUPPORTED";
    public const string HtmlUnsupportedElement = "HTML_UNSUPPORTED_ELEMENT";
    public const string HtmlUnsupportedClip = "HTML_UNSUPPORTED_CLIP";
    public const string HtmlPathUnsupported = "HTML_PATH_UNSUPPORTED";
    public const string HtmlFontMissing = "HTML_FONT_MISSING";
    public const string HtmlFontNotEmbedded = "HTML_FONT_NOT_EMBEDDED";
    public const string HtmlImageMissing = "HTML_IMAGE_MISSING";
    public const string HtmlImageNotEmbedded = "HTML_IMAGE_NOT_EMBEDDED";
    public const string HtmlColorUnsupported = "HTML_COLOR_UNSUPPORTED";
}

/// <summary>转换异常基类；<see cref="Code"/> 为稳定诊断码。</summary>
public class ConversionException : Exception
{
    public ConversionException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    /// <summary>稳定诊断码，见 <see cref="ConversionDiagnosticCodes"/>。</summary>
    public string Code { get; }
}

/// <summary>按策略拒绝转换（输入/输出约束不满足），通常无需重试。</summary>
public sealed class ConversionRejectedException : ConversionException
{
    public ConversionRejectedException(string code, string message, Exception? innerException = null)
        : base(code, message, innerException)
    {
    }
}

/// <summary>转换结果汇总。</summary>
public sealed class ConversionResult
{
    public ConversionStatus Status { get; init; }

    /// <summary>输出文件绝对路径；未写出时为 null。</summary>
    public string? OutputPath { get; init; }

    /// <summary>输出字节数；未写出时为 null。</summary>
    public long? OutputBytes { get; init; }

    public TimeSpan Elapsed { get; init; }

    public IReadOnlyList<ConversionDiagnostic> Diagnostics { get; init; } = Array.Empty<ConversionDiagnostic>();

    public bool IsSuccess => Status == ConversionStatus.Succeeded;

    public IReadOnlyList<ConversionDiagnostic> Warnings =>
        Diagnostics.Where(d => d.Severity == ConversionDiagnosticSeverity.Warning).ToArray();
}
