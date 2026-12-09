namespace OfdConverter.PdfAlpha;

/// <summary>转换预算与输出策略；默认值面向单文档离线转换。</summary>
public sealed class ConversionOptions
{
    /// <summary>默认输入上限：512 MiB。</summary>
    public const long DefaultMaxInputBytes = 512L * 1024 * 1024;

    /// <summary>默认页数上限：5000 页。</summary>
    public const int DefaultMaxPages = 5000;

    /// <summary>默认输出上限：1 GiB。</summary>
    public const long DefaultMaxOutputBytes = 1024L * 1024 * 1024;

    /// <summary>输入文件最大字节数。</summary>
    public long MaxInputBytes { get; init; } = DefaultMaxInputBytes;

    /// <summary>最大页数。</summary>
    public int MaxPages { get; init; } = DefaultMaxPages;

    /// <summary>输出文件最大字节数。</summary>
    public long MaxOutputBytes { get; init; } = DefaultMaxOutputBytes;

    /// <summary>是否允许覆盖已存在的输出文件；默认 false。</summary>
    public bool Overwrite { get; init; }

    /// <summary>临时工作目录根路径；null 时使用系统临时目录。</summary>
    public string? WorkDirectory { get; init; }

    internal void Validate()
    {
        if (MaxInputBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxInputBytes), "输入上限必须大于0");
        if (MaxPages <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxPages), "页数上限必须大于0");
        if (MaxOutputBytes <= 0)
            throw new ArgumentOutOfRangeException(nameof(MaxOutputBytes), "输出上限必须大于0");
        if (WorkDirectory != null && string.IsNullOrWhiteSpace(WorkDirectory))
            throw new ArgumentException("临时目录不能为空白", nameof(WorkDirectory));
    }
}
