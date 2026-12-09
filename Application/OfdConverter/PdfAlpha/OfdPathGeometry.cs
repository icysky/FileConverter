using System.Globalization;
using System.Text;
using Ofd.Core.Graph.PathObj;
using PdfSharp.Drawing;
using SkiaSharp;

namespace OfdConverter.PdfAlpha;

/// <summary>OFD 紧缩路径数据 → SVG path / SkiaSharp SKPath 的共用转换。</summary>
internal static class OfdPathGeometry
{
    public static bool TryBuildSvg(CT_Path path, out string data, out string? unsupportedOperator)
    {
        data = string.Empty;
        unsupportedOperator = null;

        var options = path.GetAbbreviatedDataEle()?.GetRawOptVal();
        if (options == null || options.Count == 0) return false;

        var builder = new StringBuilder();
        foreach (var option in options)
        {
            switch (option.Opt)
            {
                case "S":
                case "M":
                    AppendCommand(builder, "M", option.ExpectValues());
                    break;
                case "L":
                    AppendCommand(builder, "L", option.ExpectValues());
                    break;
                case "Q":
                    AppendCommand(builder, "Q", option.ExpectValues());
                    break;
                case "B":
                    AppendCommand(builder, "C", option.ExpectValues());
                    break;
                case "A":
                    AppendCommand(builder, "A", option.ExpectValues());
                    break;
                case "C":
                    builder.Append("Z ");
                    break;
                default:
                    unsupportedOperator = option.Opt;
                    return false;
            }
        }

        data = builder.ToString().Trim();
        return data.Length > 0;
    }

    public static bool TryBuildSkia(CT_Path path, out SKPath? skPath, out string? unsupportedOperator)
    {
        skPath = null;
        unsupportedOperator = null;

        var options = path.GetAbbreviatedDataEle()?.GetRawOptVal();
        if (options == null || options.Count == 0) return false;

        var result = new SKPath();
        foreach (var option in options)
        {
            var values = option.ExpectValues();
            switch (option.Opt)
            {
                case "S":
                case "M":
                    result.MoveTo((float)values[0], (float)values[1]);
                    break;
                case "L":
                    result.LineTo((float)values[0], (float)values[1]);
                    break;
                case "Q":
                    result.QuadTo(
                        (float)values[0], (float)values[1],
                        (float)values[2], (float)values[3]);
                    break;
                case "B":
                    result.CubicTo(
                        (float)values[0], (float)values[1],
                        (float)values[2], (float)values[3],
                        (float)values[4], (float)values[5]);
                    break;
                case "A":
                    result.ArcTo(
                        (float)values[0], (float)values[1], (float)values[2],
                        values[3] != 0d ? SKPathArcSize.Large : SKPathArcSize.Small,
                        values[4] != 0d ? SKPathDirection.Clockwise : SKPathDirection.CounterClockwise,
                        (float)values[5], (float)values[6]);
                    break;
                case "C":
                    result.Close();
                    break;
                default:
                    unsupportedOperator = option.Opt;
                    result.Dispose();
                    return false;
            }
        }

        if (result.IsEmpty)
        {
            result.Dispose();
            return false;
        }

        skPath = result;
        return true;
    }

    public static bool TryBuildPdf(CT_Path path, out XGraphicsPath? pdfPath, out string? unsupportedOperator) =>
        TryBuildPdf(path, null, out pdfPath, out unsupportedOperator);

    /// <summary>
    /// 构建 PDF 路径；<paramref name="transform"/> 非 null 时先把所有坐标点映射到目标坐标系
    /// （PDFsharp 的 <see cref="XGraphicsPath"/> 没有变换接口，裁剪区 CTM 只能预乘到点上）。
    /// </summary>
    public static bool TryBuildPdf(
        CT_Path path,
        XMatrix? transform,
        out XGraphicsPath? pdfPath,
        out string? unsupportedOperator)
    {
        pdfPath = null;
        unsupportedOperator = null;

        var options = path.GetAbbreviatedDataEle()?.GetRawOptVal();
        if (options == null || options.Count == 0) return false;

        var result = new XGraphicsPath();
        bool hasCurrent = false;
        double currentX = 0d;
        double currentY = 0d;

        foreach (var option in options)
        {
            var values = option.ExpectValues();
            switch (option.Opt)
            {
                case "S":
                case "M":
                    result.StartFigure();
                    MapPoint(values, 0, 1);
                    currentX = values[0];
                    currentY = values[1];
                    hasCurrent = true;
                    break;

                case "L":
                    if (!hasCurrent)
                    {
                        result.StartFigure();
                        MapPoint(values, 0, 1);
                        currentX = values[0];
                        currentY = values[1];
                        hasCurrent = true;
                        break;
                    }

                    MapPoint(values, 0, 1);
                    result.AddLine(currentX, currentY, values[0], values[1]);
                    currentX = values[0];
                    currentY = values[1];
                    break;

                case "Q":
                {
                    MapPoint(values, 0, 1);
                    MapPoint(values, 2, 3);

                    double controlX = values[0];
                    double controlY = values[1];
                    double endX = values[2];
                    double endY = values[3];

                    double cp1X = currentX + 2d / 3d * (controlX - currentX);
                    double cp1Y = currentY + 2d / 3d * (controlY - currentY);
                    double cp2X = endX + 2d / 3d * (controlX - endX);
                    double cp2Y = endY + 2d / 3d * (controlY - endY);

                    result.AddBezier(currentX, currentY, cp1X, cp1Y, cp2X, cp2Y, endX, endY);
                    currentX = endX;
                    currentY = endY;
                    hasCurrent = true;
                    break;
                }

                case "B":
                    MapPoint(values, 0, 1);
                    MapPoint(values, 2, 3);
                    MapPoint(values, 4, 5);

                    result.AddBezier(
                        currentX, currentY,
                        values[0], values[1],
                        values[2], values[3],
                        values[4], values[5]);
                    currentX = values[4];
                    currentY = values[5];
                    hasCurrent = true;
                    break;

                case "A":
                    MapPoint(values, 5, 6);

                    if (!hasCurrent) result.StartFigure();

                    if (values[0] <= 0d || values[1] <= 0d)
                    {
                        // 半径为 0 的圆弧等价于直线；PDFsharp 对 0 尺寸会抛异常。
                        result.AddLine(currentX, currentY, values[5], values[6]);
                    }
                    else
                    {
                        result.AddArc(
                            new XPoint(currentX, currentY),
                            new XPoint(values[5], values[6]),
                            new XSize(values[0] * GetScale(), values[1] * GetScale()),
                            values[2],
                            values[3] != 0d,
                            values[4] != 0d ? XSweepDirection.Clockwise : XSweepDirection.Counterclockwise);
                    }

                    currentX = values[5];
                    currentY = values[6];
                    hasCurrent = true;
                    break;

                case "C":
                    result.CloseFigure();
                    hasCurrent = false;
                    break;

                default:
                    unsupportedOperator = option.Opt;
                    return false;
            }
        }

        pdfPath = result;
        return true;

        // 变换后的均匀缩放因子，用于把圆弧半径从源坐标系换算到目标坐标系。
        double GetScale() => transform is { } m
            ? Math.Sqrt(Math.Abs(m.M11 * m.M22 - m.M12 * m.M21))
            : 1d;

        void MapPoint(double[] values, int xIndex, int yIndex)
        {
            if (transform is not { } matrix) return;

            double x = values[xIndex];
            double y = values[yIndex];
            values[xIndex] = x * matrix.M11 + y * matrix.M21 + matrix.OffsetX;
            values[yIndex] = x * matrix.M12 + y * matrix.M22 + matrix.OffsetY;
        }
    }

    private static void AppendCommand(StringBuilder builder, string command, double[] values)
    {
        builder.Append(command);
        foreach (double value in values)
            builder.Append(' ').Append(Format(value));
        builder.Append(' ');
    }

    private static string Format(double value) =>
        value.ToString("0.######", CultureInfo.InvariantCulture);
}
