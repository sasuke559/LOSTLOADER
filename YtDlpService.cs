using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LOSTLOADER
{
    public enum DownloadMode
    {
        Normal = 0,
        AudioOnly = 1,
        VideoOnly = 2,
        Separate = 3
    }

    public class YtDlpProgress
    {
        public double? Percent { get; set; }
    }

    public class YtDlpService
    {
        private readonly string _exePath;
        private readonly string _ffmpegDir;

        public YtDlpService(string exePath)
        {
            _exePath = exePath;
            // Wichtig: ffmpeg.exe muss im gleichen Ordner liegen wie yt-dlp.exe
            _ffmpegDir = Path.GetDirectoryName(exePath);
        }

        public async Task<int> DownloadAsync(string url, string folder, DownloadMode mode, int? maxHeight, Action<string> log, Action<YtDlpProgress> prog, CancellationToken ct)
        {
            Directory.CreateDirectory(folder);

            // Basis-Parameter
            // --ffmpeg-location ist ENTSCHEIDEND für Audio-Extraktion und Merging
            string common = $"--newline --no-color --ffmpeg-location \"{_ffmpegDir}\" ";
            string outputTmpl = Path.Combine(folder, "%(title)s [%(id)s].%(ext)s");

            StringBuilder args = new StringBuilder();
            args.Append(common);

            string qualityFilter = maxHeight.HasValue ? $"[height<={maxHeight}]" : "";

            switch (mode)
            {
                case DownloadMode.Normal:
                    // Video+Audio merged. Bevorzuge MP4 container für Kompatibilität
                    args.Append($"-f \"bv*{qualityFilter}[ext=mp4]+ba[ext=m4a]/b[ext=mp4]/b\" ");
                    args.Append($"--merge-output-format mp4 -o \"{outputTmpl}\" ");
                    break;

                case DownloadMode.AudioOnly:
                    // Nur Audio -> Konvertiere zu MP3
                    args.Append("-f \"ba/b\" -x --audio-format mp3 ");
                    args.Append($"-o \"{outputTmpl}\" "); // yt-dlp ändert Endung auto auf .mp3
                    break;

                case DownloadMode.VideoOnly:
                    args.Append($"-f \"bv*{qualityFilter}[ext=mp4]\" ");
                    args.Append($"-o \"{outputTmpl}\" ");
                    break;

                case DownloadMode.Separate:
                    // Trick: Behalte Video und Audio getrennt (-k für keep video, aber wir nutzen separate commands hier nicht, sondern format selector)
                    // Separate commands sind sicherer für Namensgebung:

                    // 1. Video
                    string vidOut = Path.Combine(folder, "%(title)s_VIDEO.%(ext)s");
                    string audOut = Path.Combine(folder, "%(title)s_AUDIO.%(ext)s");

                    // Video Run
                    string vidArgs = common + $"-f \"bv*{qualityFilter}[ext=mp4]\" -o \"{vidOut}\" \"{url}\"";
                    log("Lade Video-Spur...");
                    int vExit = await RunProcess(vidArgs, log, prog, ct);
                    if (vExit != 0) return vExit;

                    // Audio Run
                    string audArgs = common + $"-f \"ba[ext=m4a]\" -o \"{audOut}\" \"{url}\"";
                    log("Lade Audio-Spur...");
                    return await RunProcess(audArgs, log, prog, ct);
            }

            if (mode != DownloadMode.Separate)
            {
                args.Append($"\"{url}\"");
                return await RunProcess(args.ToString(), log, prog, ct);
            }

            return 0;
        }

        private async Task<int> RunProcess(string args, Action<string> log, Action<YtDlpProgress> prog, CancellationToken ct)
        {
            var psi = new ProcessStartInfo
            {
                FileName = _exePath,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            using (var p = new Process { StartInfo = psi })
            {
                p.Start();

                // Asynchron lesen
                var readTask = ReadOutput(p, log, prog, ct);
                await p.WaitForExitAsync(ct);
                await readTask; // Sicherstellen, dass alles gelesen wurde

                return p.ExitCode;
            }
        }

        private async Task ReadOutput(Process p, Action<string> log, Action<YtDlpProgress> prog, CancellationToken ct)
        {
            // Kombiniert StdOut und StdErr lesen (einfachere Variante)
            while (!p.HasExited || !p.StandardOutput.EndOfStream)
            {
                if (ct.IsCancellationRequested) { p.Kill(); break; }

                var line = await p.StandardOutput.ReadLineAsync();
                if (line != null)
                {
                    // Parse Progress
                    var match = Regex.Match(line, @"(\d{1,3}(?:\.\d+)?)%");
                    if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out double val))
                    {
                        prog(new YtDlpProgress { Percent = val });
                    }
                    else
                    {
                        log(line);
                    }
                }
            }
        }
    }
}