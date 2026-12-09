namespace OfdConverter.PdfAlpha;

/// <summary>
/// 原子写出：先写同目录临时文件，成功后再替换目标；失败时保留原文件并清理临时文件。
/// </summary>
public static class AtomicFileWriter
{
    /// <summary>写出文件并返回最终字节数；<paramref name="overwrite"/> 为 false 时目标已存在会拒绝。</summary>
    public static long Write(string outputPath, Action<Stream> write, bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(write);
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("输出路径不能为空", nameof(outputPath));

        string fullPath = Path.GetFullPath(outputPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
            throw new ConversionRejectedException(
                ConversionDiagnosticCodes.OutputDirectoryMissing,
                $"输出目录不存在：{directory}");

        if (!overwrite && File.Exists(fullPath))
            throw new ConversionRejectedException(
                ConversionDiagnosticCodes.OutputExists,
                $"输出文件已存在：{fullPath}");

        string tempPath = Path.Combine(
            directory,
            "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");

        try
        {
            using (var stream = new FileStream(
                       tempPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 64 * 1024,
                       FileOptions.SequentialScan))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, fullPath, overwrite);
            return new FileInfo(fullPath).Length;
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch (IOException)
                {
                    // 临时文件清理失败不覆盖原始异常。
                }
                catch (UnauthorizedAccessException)
                {
                    // 同上。
                }
            }
        }
    }
}
