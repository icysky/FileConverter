namespace OfdConverter.PdfAlpha.Pdf;

/// <summary>OFD→PDF 输出选项。</summary>
public sealed class OfdToPdfOptions
{
    /// <summary>是否优先内嵌 OFD 自带的字体文件；默认 true，关闭后改用系统字体。</summary>
    public bool EmbedFonts { get; init; } = true;

    /// <summary>是否压缩内容流；默认 true。关闭便于人工排查生成结果。</summary>
    public bool CompressContent { get; init; } = true;

    /// <summary>写入 PDF 文档标题；null 表示不写。</summary>
    public string? Title { get; init; }

    /// <summary>
    /// 字体文件解析回调：入参为字体族名，返回 TTF/OTF 绝对路径。
    /// 仅在 OFD 未嵌入可用字体文件时调用，用于把「宋体」等族名映射到本机字体文件。
    /// </summary>
    public Func<string, string?>? FontFileResolver { get; init; }

    /// <summary>遇到无法可靠表达的图元时是否中止；默认 false，仅记录警告并跳过。</summary>
    public bool FailOnUnsupported { get; init; }
}
