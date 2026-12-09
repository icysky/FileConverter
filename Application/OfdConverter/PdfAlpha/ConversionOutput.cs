namespace OfdConverter.PdfAlpha;

/// <summary>转换器共用的原子输出。</summary>
internal static class ConversionOutput
{
    /// <summary>把已生成的临时 OFD 复制到目标路径；先校验输出预算，再原子替换。</summary>
    public static ConversionResult WriteOfd(ConversionContext context, string tempPath, string outputPath) =>
        WriteFile(context, tempPath, outputPath);

    /// <summary>把已生成的临时文件复制到目标路径；先校验输出预算，再原子替换。</summary>
    public static ConversionResult WriteFile(ConversionContext context, string tempPath, string outputPath)
    {
        var info = new FileInfo(tempPath);
        if (!info.Exists)
            throw new IOException("转换临时文件不存在：" + tempPath);

        context.EnsureOutputBytes(info.Length);

        AtomicFileWriter.Write(
            outputPath,
            stream =>
            {
                using var source = File.OpenRead(tempPath);
                source.CopyTo(stream);
            },
            context.Options.Overwrite);

        return context.CreateResult(ConversionStatus.Succeeded, outputPath, info.Length);
    }
}
