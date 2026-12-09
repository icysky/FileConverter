// <copyright file="ConversionJob_Ofd.cs" company="icysky">License: http://www.gnu.org/licenses/gpl.html GPL version 3.</copyright>

namespace FileConverter.ConversionJobs
{
    using System;
    using System.Diagnostics;
    using System.Globalization;
    using System.IO;
    using System.Reflection;
    using System.Text;
    using System.Text.RegularExpressions;

    public class ConversionJob_Ofd : ConversionJob
    {
        private const int RasterDpi = 300;

        private static readonly Regex PageCountRegex = new Regex("\"pageCount\"\\s*:\\s*(\\d+)", RegexOptions.CultureInvariant);

        private Process runningProcess;
        private string helperPath;

        public ConversionJob_Ofd()
            : base()
        {
        }

        public ConversionJob_Ofd(ConversionPreset conversionPreset, string inputFilePath)
            : base(conversionPreset, inputFilePath)
        {
        }

        protected override void Initialize()
        {
            base.Initialize();

            this.helperPath = Path.Combine(
                Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),
                "OfdConverter",
                "OfdConverter.exe");

            if (!File.Exists(this.helperPath))
            {
                this.ConversionFailed($"OFD converter is missing: {this.helperPath}. Please reinstall the application.");
                Diagnostics.Debug.Log($"Can't find OFD converter ({this.helperPath}).");
                return;
            }

            if (Path.GetExtension(this.InputFilePath).ToLowerInvariant() != ".ofd")
            {
                this.ConversionFailed(Properties.Resources.ErrorInputTypeIncompatibleWithOutputType);
                return;
            }

            if (this.GetOutputFormat() == null)
            {
                this.ConversionFailed(string.Format(Properties.Resources.ErrorUnsupportedOutputFormat, this.ConversionPreset.OutputType));
            }
        }

        protected override int GetOutputFilesCount()
        {
            if (this.ConversionPreset == null || this.GetOutputFormat() == null)
            {
                return 1;
            }

            string format = this.GetOutputFormat();
            if (format == "pdf" || format == "html")
            {
                return 1;
            }

            try
            {
                string helperPath = Path.Combine(
                    Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),
                    "OfdConverter",
                    "OfdConverter.exe");

                string result = this.RunHelper(helperPath, $"--probe \"{this.InputFilePath}\"");
                Match match = PageCountRegex.Match(result);
                if (!match.Success)
                {
                    throw new FormatException($"Unexpected response from OFD converter: {result}");
                }

                int pageCount = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                Diagnostics.Debug.Log($"OFD page count: {pageCount}.");
                return Math.Max(pageCount, 1);
            }
            catch (Exception exception)
            {
                Diagnostics.Debug.LogError($"Unable to read OFD page count: {exception.Message}");
                return 1;
            }
        }

        protected override void Convert()
        {
            if (this.ConversionPreset == null)
            {
                throw new Exception("The conversion preset must be valid.");
            }

            string format = this.GetOutputFormat();
            if (format == null)
            {
                throw new Exception(string.Format(Properties.Resources.ErrorUnsupportedOutputFormat, this.ConversionPreset.OutputType));
            }

            string manifestPath = PathHelpers.GenerateUniquePath(Path.Combine(Path.GetTempPath(), "file-converter-ofd-manifest.txt"));

            try
            {
                using (StreamWriter writer = new StreamWriter(manifestPath, false, new UTF8Encoding(false)))
                {
                    for (int index = 0; index < this.OutputFilePaths.Length; index++)
                    {
                        int page = format == "pdf" || format == "html" ? 0 : index + 1;
                        writer.WriteLine(page.ToString(CultureInfo.InvariantCulture) + "|" + this.OutputFilePaths[index]);
                    }
                }

                this.UserState = Properties.Resources.ConversionStateConversion;

                string arguments = string.Format(
                    CultureInfo.InvariantCulture,
                    "--convert \"{0}\" --format {1} --manifest \"{2}\" --dpi {3}",
                    this.InputFilePath,
                    format,
                    manifestPath,
                    RasterDpi);

                if (format == "pdf" && this.ConversionPreset.GetSettingsValue<bool>(ConversionPreset.ConversionSettingKeys.OfdPdfRaster))
                {
                    arguments += " --pdf-raster";
                }

                string result = this.RunHelper(this.helperPath, arguments);
                Diagnostics.Debug.Log("OFD conversion result: " + result);
                this.CurrentOutputFilePathIndex = this.OutputFilePaths.Length - 1;
            }
            finally
            {
                try
                {
                    if (File.Exists(manifestPath))
                    {
                        File.Delete(manifestPath);
                    }
                }
                catch (Exception exception)
                {
                    Diagnostics.Debug.Log($"Can't delete temporary OFD manifest '{manifestPath}': {exception.Message}");
                }
            }
        }

        public override void Cancel()
        {
            Process process = this.runningProcess;
            if (process != null && !process.HasExited)
            {
                try
                {
                    process.Kill();
                }
                catch (Exception exception)
                {
                    Diagnostics.Debug.Log($"Can't stop OFD converter process: {exception.Message}");
                }
            }

            base.Cancel();
        }

        private string GetOutputFormat()
        {
            if (this.ConversionPreset == null)
            {
                return null;
            }

            switch (this.ConversionPreset.OutputType)
            {
                case OutputType.Svg:
                    return "svg";
                case OutputType.Png:
                    return "png";
                case OutputType.Jpg:
                    return "jpg";
                case OutputType.Pdf:
                    return "pdf";
                case OutputType.Html:
                    return "html";
                default:
                    return null;
            }
        }

        private string RunHelper(string helperPath, string arguments)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo(helperPath)
            {
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            using (Process process = new Process { StartInfo = startInfo })
            {
                this.runningProcess = process;
                try
                {
                    process.Start();

                    string output = process.StandardOutput.ReadToEnd();
                    string error = process.StandardError.ReadToEnd();
                    process.WaitForExit();

                    if (process.ExitCode != 0)
                    {
                        throw new Exception(string.IsNullOrWhiteSpace(error) ? "OFD conversion failed." : error.Trim());
                    }

                    return output;
                }
                finally
                {
                    this.runningProcess = null;
                }
            }
        }
    }
}
