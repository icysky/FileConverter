using System.Diagnostics;

namespace OfdConverter.PdfAlpha;

/// <summary>
/// 单次转换的上下文：预算校验、取消、临时目录、诊断收集与结果汇总。
/// </summary>
/// <remarks>
/// 转换器应先调用 <see cref="ValidateInputFile"/> / <see cref="ValidateOutputPath"/>，
/// 在解析、分页与写出阶段分别调用 <see cref="EnsurePageCount"/> / <see cref="EnsureOutputBytes"/>，
/// 并在长耗时循环中调用 <see cref="ThrowIfCancellationRequested"/>。
/// 取消使用标准 <see cref="OperationCanceledException"/>；策略拒绝抛出
/// <see cref="ConversionRejectedException"/>。
/// </remarks>
public sealed class ConversionContext : IDisposable
{
    private readonly List<ConversionDiagnostic> _diagnostics = new();
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private bool _workDirectoryCreated;
    private bool _disposed;

    public ConversionContext(ConversionOptions? options = null, CancellationToken cancellationToken = default)
    {
        Options = options ?? new ConversionOptions();
        Options.Validate();
        CancellationToken = cancellationToken;

        string root = string.IsNullOrWhiteSpace(Options.WorkDirectory)
            ? Path.GetTempPath()
            : Options.WorkDirectory!;
        WorkDirectory = Path.Combine(root, "ofd-conversion-" + Guid.NewGuid().ToString("N"));
    }

    public ConversionOptions Options { get; }

    public CancellationToken CancellationToken { get; }

    /// <summary>本次转换的临时工作目录（调用 <see cref="EnsureWorkDirectory"/> 后才创建）。</summary>
    public string WorkDirectory { get; }

    public TimeSpan Elapsed => _stopwatch.Elapsed;

    public IReadOnlyList<ConversionDiagnostic> Diagnostics => _diagnostics;

    /// <summary>创建并返回临时工作目录。</summary>
    public string EnsureWorkDirectory()
    {
        ThrowIfDisposed();
        if (!_workDirectoryCreated)
        {
            Directory.CreateDirectory(WorkDirectory);
            _workDirectoryCreated = true;
        }
        return WorkDirectory;
    }

    /// <summary>校验输入文件存在且未超过输入预算。</summary>
    public FileInfo ValidateInputFile(string inputPath)
    {
        if (string.IsNullOrWhiteSpace(inputPath))
            throw new ArgumentException("输入路径不能为空", nameof(inputPath));

        string fullPath = Path.GetFullPath(inputPath);
        if (!File.Exists(fullPath))
            throw new ConversionRejectedException(
                ConversionDiagnosticCodes.InputNotFound,
                $"输入文件不存在：{fullPath}");

        var info = new FileInfo(fullPath);
        EnsureInputBytes(info.Length);
        return info;
    }

    /// <summary>校验输入字节数未超过预算。</summary>
    public void EnsureInputBytes(long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes), "字节数不能为负数");
        if (bytes > Options.MaxInputBytes)
            throw new ConversionRejectedException(
                ConversionDiagnosticCodes.InputTooLarge,
                $"输入大小 {bytes} 字节超过上限 {Options.MaxInputBytes} 字节");
    }

    /// <summary>校验页数未超过预算。</summary>
    public void EnsurePageCount(int pages)
    {
        if (pages < 0) throw new ArgumentOutOfRangeException(nameof(pages), "页数不能为负数");
        if (pages > Options.MaxPages)
            throw new ConversionRejectedException(
                ConversionDiagnosticCodes.PageLimitExceeded,
                $"页数 {pages} 超过上限 {Options.MaxPages}");
    }

    /// <summary>校验输出字节数未超过预算。</summary>
    public void EnsureOutputBytes(long bytes)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes), "字节数不能为负数");
        if (bytes > Options.MaxOutputBytes)
            throw new ConversionRejectedException(
                ConversionDiagnosticCodes.OutputTooLarge,
                $"输出大小 {bytes} 字节超过上限 {Options.MaxOutputBytes} 字节");
    }

    /// <summary>
    /// 校验输出路径：目录存在、不与输入相同、未允许覆盖时文件不存在。
    /// 返回规范化后的绝对路径。
    /// </summary>
    public string ValidateOutputPath(string outputPath, string? inputPath = null)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("输出路径不能为空", nameof(outputPath));

        string fullPath = Path.GetFullPath(outputPath);

        if (!string.IsNullOrWhiteSpace(inputPath))
        {
            string fullInput = Path.GetFullPath(inputPath);
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (string.Equals(fullPath, fullInput, comparison))
                throw new ConversionRejectedException(
                    ConversionDiagnosticCodes.OutputSameAsInput,
                    "输出路径不能与输入路径相同");
        }

        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            throw new ConversionRejectedException(
                ConversionDiagnosticCodes.OutputDirectoryMissing,
                $"输出目录不存在：{directory}");

        if (!Options.Overwrite && File.Exists(fullPath))
            throw new ConversionRejectedException(
                ConversionDiagnosticCodes.OutputExists,
                $"输出文件已存在：{fullPath}");

        return fullPath;
    }

    /// <summary>取消请求已触发时抛出 <see cref="OperationCanceledException"/>。</summary>
    public void ThrowIfCancellationRequested()
    {
        ThrowIfDisposed();
        CancellationToken.ThrowIfCancellationRequested();
    }

    public void AddInfo(string code, string message) =>
        _diagnostics.Add(new ConversionDiagnostic(code, ConversionDiagnosticSeverity.Info, message));

    public void AddWarning(string code, string message) =>
        _diagnostics.Add(new ConversionDiagnostic(code, ConversionDiagnosticSeverity.Warning, message));

    public void AddError(string code, string message) =>
        _diagnostics.Add(new ConversionDiagnostic(code, ConversionDiagnosticSeverity.Error, message));

    /// <summary>按当前诊断与耗时创建结果。</summary>
    public ConversionResult CreateResult(ConversionStatus status, string? outputPath = null, long? outputBytes = null) =>
        new()
        {
            Status = status,
            OutputPath = outputPath,
            OutputBytes = outputBytes,
            Elapsed = Elapsed,
            Diagnostics = _diagnostics.ToArray(),
        };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (!_workDirectoryCreated) return;

        try
        {
            if (Directory.Exists(WorkDirectory)) Directory.Delete(WorkDirectory, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响转换结果。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ConversionContext));
    }
}
