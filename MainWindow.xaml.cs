using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input; // WICHTIG: Für MouseButtonEventArgs
using System.Windows.Shell;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace LOSTLOADER
{
    public partial class MainWindow : Window
    {
        // --- VARIABLEN ---
        private CancellationTokenSource _downloadCts;

        private YtDlpService _yt;
        private FfmpegCutterService _cutter;

        private CancellationTokenSource _cutCts;
        private CancellationTokenSource _convertCts;

        private readonly DispatcherTimer _previewTimer;
        private TimeSpan _duration = TimeSpan.Zero;
        private string _currentCutFile = null;
        private bool _suppressSliderEvents = false;
        private string _lastDownloadedFile = null;

        // --- KONSTRUKTOR ---
        public MainWindow()
        {
            InitializeComponent();

            ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11 | SecurityProtocolType.Tls;

            string ytPath = ResolveToolPath("yt-dlp.exe");
            string ffmpegPath = ResolveToolPath("ffmpeg.exe");

            _yt = new YtDlpService(ytPath);
            _cutter = new FfmpegCutterService(ffmpegPath);

            FolderTextBox.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

            _previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _previewTimer.Tick += PreviewTimer_Tick;

            Log("System initialized. Welcome to LOSTLOADER Ultra.");

            CheckAndSetupTools();
        }

        // --- TITLE BAR LOGIC (NEU) ---
        private void TitleBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                this.DragMove();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }

        private void BtnMaximize_Click(object sender, RoutedEventArgs e)
        {
            if (this.WindowState == WindowState.Maximized)
                this.WindowState = WindowState.Normal;
            else
                this.WindowState = WindowState.Maximized;
        }

        private void BtnCloseWindow_Click(object sender, RoutedEventArgs e)
        {
            Application.Current.Shutdown();
        }

        // --- AUTO-INSTALLER ---
        private async void CheckAndSetupTools()
        {
            try
            {
                string toolsFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools");
                Directory.CreateDirectory(toolsFolder);

                string ytPath = Path.Combine(toolsFolder, "yt-dlp.exe");
                string ffmpegPath = Path.Combine(toolsFolder, "ffmpeg.exe");

                bool missingYt = !File.Exists(ytPath);
                bool missingFfmpeg = !File.Exists(ffmpegPath);

                if (!missingYt && !missingFfmpeg) return;

                var res = MessageBox.Show(
                    "Missing components detected.\nDo you want to download and install tools automatically?\n(Size: ~130 MB)",
                    "Auto-Installer", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (res != MessageBoxResult.Yes) return;

                LoadingOverlay.Visibility = Visibility.Visible;
                StartButton.IsEnabled = false;

                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromMinutes(20);
                    client.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64)");

                    if (missingYt)
                    {
                        LoadingStatusText.Text = "Downloading yt-dlp...";
                        var url = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
                        await DownloadFileWithProgress(client, url, ytPath);
                        Log("yt-dlp installed! ✔");
                    }

                    if (missingFfmpeg)
                    {
                        LoadingStatusText.Text = "Downloading FFmpeg...";
                        Log("Downloading FFmpeg Shared Build...");

                        var zipUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl-shared.zip";
                        var zipPath = Path.Combine(toolsFolder, "ffmpeg.zip");
                        var extractPath = Path.Combine(toolsFolder, "ffmpeg_temp");

                        try
                        {
                            await DownloadFileWithProgress(client, zipUrl, zipPath);

                            LoadingStatusText.Text = "Extracting files...";
                            LoadingBar.IsIndeterminate = true;

                            if (Directory.Exists(extractPath)) Directory.Delete(extractPath, true);

                            await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, extractPath));

                            var binFolder = Directory.GetDirectories(extractPath, "bin", SearchOption.AllDirectories).FirstOrDefault();

                            if (binFolder != null)
                            {
                                var allFiles = Directory.GetFiles(binFolder, "*.*");
                                foreach (var file in allFiles)
                                {
                                    string destFile = Path.Combine(toolsFolder, Path.GetFileName(file));
                                    if (File.Exists(destFile)) File.Delete(destFile);
                                    File.Move(file, destFile);
                                }
                                Log("FFmpeg installed! ✔");
                            }
                            else
                            {
                                throw new Exception("Could not find 'bin' folder in ZIP.");
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("FFmpeg Install Error: " + ex.Message);
                            MessageBox.Show("Failed to install FFmpeg:\n" + ex.Message);
                        }
                        finally
                        {
                            LoadingBar.IsIndeterminate = false;
                            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                            try { if (Directory.Exists(extractPath)) Directory.Delete(extractPath, true); } catch { }
                        }
                    }
                }

                LoadingOverlay.Visibility = Visibility.Collapsed;
                MessageBox.Show("Setup complete! All tools are ready.", "Success", MessageBoxButton.OK, MessageBoxImage.Information);
                StartButton.IsEnabled = true;
                StartButton.Content = "START DOWNLOAD";

                _yt = new YtDlpService(ytPath);
                _cutter = new FfmpegCutterService(ffmpegPath);
            }
            catch (Exception ex)
            {
                LoadingOverlay.Visibility = Visibility.Collapsed;
                Log("Critical Error: " + ex.Message);
                MessageBox.Show("Error: " + ex.Message);
                StartButton.IsEnabled = true;
            }
        }

        private async Task DownloadFileWithProgress(HttpClient client, string url, string destinationPath)
        {
            using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                var totalBytes = response.Content.Headers.ContentLength ?? -1L;
                var canReportProgress = totalBytes != -1;

                using (var contentStream = await response.Content.ReadAsStreamAsync())
                using (var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true))
                {
                    var buffer = new byte[8192];
                    long totalRead = 0;
                    int bytesRead;
                    int lastPercent = 0;

                    while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await fileStream.WriteAsync(buffer, 0, bytesRead);
                        totalRead += bytesRead;

                        if (canReportProgress)
                        {
                            var progress = (double)totalRead / totalBytes * 100;
                            int pInt = (int)progress;
                            LoadingBar.Value = progress;
                            LoadingPercentText.Text = $"{pInt}%";
                            if (pInt >= lastPercent + 10) { Log($"Install Progress: {pInt}%"); lastPercent = pInt; }
                        }
                    }
                }
            }
        }

        // --- NAVIGATION ---
        private void Tab_Click(object sender, RoutedEventArgs e)
        {
            if (TabDownloader.IsChecked == true)
            {
                ViewDownloader.Visibility = Visibility.Visible;
                ViewCutter.Visibility = Visibility.Collapsed;
            }
            else
            {
                ViewDownloader.Visibility = Visibility.Collapsed;
                ViewCutter.Visibility = Visibility.Visible;

                if (!string.IsNullOrEmpty(_lastDownloadedFile) && File.Exists(_lastDownloadedFile) && string.IsNullOrEmpty(_currentCutFile))
                {
                    _currentCutFile = _lastDownloadedFile;
                    CutInputTextBox.Text = _currentCutFile;
                    ConvertMp4Button.IsEnabled = true;
                    LoadPreview(_currentCutFile);
                }
            }
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            SettingsMenu settings = new SettingsMenu();
            settings.Owner = this;
            settings.ShowDialog();
        }

        // --- DOWNLOADER ---
        private void BrowseButton_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new Forms.FolderBrowserDialog())
            {
                if (dlg.ShowDialog() == Forms.DialogResult.OK) FolderTextBox.Text = dlg.SelectedPath;
            }
        }

        private async void StartButton_Click(object sender, RoutedEventArgs e)
        {
            var url = UrlTextBox.Text.Trim();
            var folder = FolderTextBox.Text.Trim();

            if (string.IsNullOrEmpty(url)) { MessageBox.Show("Please enter a URL."); return; }

            StartButton.IsEnabled = false;
            StartButton.Content = "Downloading...";
            CancelButton.IsEnabled = true;
            DownloadProgressBar.Value = 0;
            ProgressPercentText.Text = "0%";

            TaskbarInfo.ProgressState = TaskbarItemProgressState.Normal;
            TaskbarInfo.ProgressValue = 0;

            _downloadCts = new CancellationTokenSource();
            var mode = (DownloadMode)ModeCombo.SelectedIndex;
            int? height = GetSelectedMaxHeight();

            Log($"Starting download...");

            try
            {
                var before = Directory.GetFiles(folder).ToHashSet();

                int exit = await _yt.DownloadAsync(url, folder, mode, height,
                    msg => Dispatcher.Invoke(() => Log(msg)),
                    p => Dispatcher.Invoke(() => {
                        if (p.Percent.HasValue)
                        {
                            DownloadProgressBar.Value = p.Percent.Value;
                            ProgressPercentText.Text = $"{p.Percent.Value:0}%";
                            TaskbarInfo.ProgressValue = p.Percent.Value / 100.0;
                        }
                    }),
                    _downloadCts.Token);

                if (exit == 0)
                {
                    Log("Download finished! ✔");
                    StartButton.Content = "Success ✔";
                    TaskbarInfo.ProgressState = TaskbarItemProgressState.None;

                    var after = Directory.GetFiles(folder);
                    var newFile = after.Except(before).OrderByDescending(f => new FileInfo(f).LastWriteTime).FirstOrDefault();
                    if (newFile != null) _lastDownloadedFile = newFile;
                    await Task.Delay(2000);
                }
                else
                {
                    Log($"Download failed (Exit Code {exit}).");
                    StartButton.Content = "Failed ❌";
                    TaskbarInfo.ProgressState = TaskbarItemProgressState.Error;
                }
            }
            catch (Exception ex)
            {
                Log($"Error: {ex.Message}");
                StartButton.Content = "Error";
                TaskbarInfo.ProgressState = TaskbarItemProgressState.Error;
            }
            finally
            {
                if (StartButton.Content.ToString() != "Success ✔") StartButton.Content = "START DOWNLOAD";
                StartButton.IsEnabled = true;
                CancelButton.IsEnabled = false;
                _downloadCts?.Dispose(); _downloadCts = null;
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e) => _downloadCts?.Cancel();

        // --- CUTTER ---

        private void ViewCutter_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null && files.Length > 0)
                {
                    var file = files[0];
                    var ext = Path.GetExtension(file).ToLower();

                    if (new[] { ".mp4", ".mkv", ".avi", ".mov", ".webm", ".mp3" }.Contains(ext))
                    {
                        _currentCutFile = file;
                        CutInputTextBox.Text = _currentCutFile;
                        ConvertMp4Button.IsEnabled = true;
                        TabCutter.IsChecked = true;
                        Tab_Click(null, null);
                        LoadPreview(_currentCutFile);
                    }
                    else
                    {
                        MessageBox.Show("File format not supported! Please use a video file.", "Format Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
            }
        }

        private void PickCutFile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Filter = "Media Files|*.mp4;*.mkv;*.webm;*.avi;*.mov;*.mp3|All Files|*.*" };
            if (dlg.ShowDialog() == true)
            {
                _currentCutFile = dlg.FileName;
                CutInputTextBox.Text = _currentCutFile;
                ConvertMp4Button.IsEnabled = true;
                LoadPreview(_currentCutFile);
            }
        }

        private void LoadPreview(string file)
        {
            ReleaseFileLock();
            try
            {
                PreviewMedia.Source = new Uri(file);
                PreviewMedia.Play();
                PreviewMedia.Pause();

                if (PreviewHintPanel != null) PreviewHintPanel.Visibility = Visibility.Collapsed;
                if (PreviewHintText != null) PreviewHintText.Visibility = Visibility.Collapsed;

                Log("File loaded: " + Path.GetFileName(file));
            }
            catch (Exception ex)
            {
                Log("Load Error: " + ex.Message);
                if (PreviewHintText != null) { PreviewHintText.Text = "Load Error"; PreviewHintText.Visibility = Visibility.Visible; }
            }
        }

        private void ReleaseFileLock()
        {
            PreviewMedia.Stop();
            PreviewMedia.Source = null;
            _previewTimer.Stop();
        }

        private void PreviewMedia_MediaOpened(object sender, RoutedEventArgs e)
        {
            if (PreviewMedia.NaturalDuration.HasTimeSpan)
            {
                _duration = PreviewMedia.NaturalDuration.TimeSpan;

                _suppressSliderEvents = true;
                StartSlider.Maximum = _duration.TotalSeconds;
                EndSlider.Maximum = _duration.TotalSeconds;
                StartSlider.Value = 0;
                EndSlider.Value = _duration.TotalSeconds;
                _suppressSliderEvents = false;

                EnableCutterControls(true);
                _previewTimer.Start();

                NowTimeText.Text = "00:00:00";
                DurationText.Text = _duration.ToString(@"hh\:mm\:ss");
                StartTimeText.Text = "00:00:00";
                EndTimeText.Text = _duration.ToString(@"hh\:mm\:ss");
            }
        }

        private void PreviewMedia_MediaFailed(object sender, ExceptionRoutedEventArgs e)
        {
            Log("Format not supported directly by WPF.");
            if (PreviewHintText != null)
            {
                PreviewHintText.Text = "Format Error. Please click 'Fix / Convert'.";
                PreviewHintText.Visibility = Visibility.Visible;
                if (PreviewHintPanel != null) PreviewHintPanel.Visibility = Visibility.Visible;
            }
        }

        private void PreviewMedia_MediaEnded(object sender, RoutedEventArgs e)
        {
            PreviewMedia.Pause();
            PreviewMedia.Position = TimeSpan.FromSeconds(StartSlider.Value);
        }

        private async void ConvertMp4_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCutFile == null) return;
            ReleaseFileLock();

            var directory = Path.GetDirectoryName(_currentCutFile);
            var filename = Path.GetFileNameWithoutExtension(_currentCutFile);
            var outFile = Path.Combine(directory, filename + "_FIXED.mp4");

            ConvertMp4Button.IsEnabled = false;
            Log("Converting / Fixing file...");

            _convertCts = new CancellationTokenSource();
            int exit = await _cutter.ConvertToMp4Async(_currentCutFile, outFile, s => Dispatcher.Invoke(() => Log(s)), _convertCts.Token);

            if (exit == 0)
            {
                Log("Fix successful.");
                _currentCutFile = outFile;
                CutInputTextBox.Text = outFile;
                LoadPreview(outFile);
            }
            else Log("Fix failed.");
            ConvertMp4Button.IsEnabled = true;
        }

        private async void CutButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentCutFile == null) return;
            var start = TimeSpan.FromSeconds(StartSlider.Value);
            var end = TimeSpan.FromSeconds(EndSlider.Value);
            if (end <= start) { MessageBox.Show("End time must be greater than start time."); return; }

            ReleaseFileLock();

            var directory = Path.GetDirectoryName(_currentCutFile);
            var filename = Path.GetFileNameWithoutExtension(_currentCutFile);
            var outFile = Path.Combine(directory, filename + "_CUT.mp4");

            CutButton.IsEnabled = false;
            CancelCutButton.IsEnabled = true;
            Log($"Cutting video...");

            _cutCts = new CancellationTokenSource();
            int exit = await _cutter.CutAsync(_currentCutFile, outFile, start, end, false, s => Dispatcher.Invoke(() => Log(s)), _cutCts.Token);

            if (exit == 0)
            {
                Log($"Cut finished: {Path.GetFileName(outFile)}");
                MessageBox.Show("Cut successful!", "Finished", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else Log("Cut Error.");

            LoadPreview(_currentCutFile);
            CutButton.IsEnabled = true;
            CancelCutButton.IsEnabled = false;
        }

        private void CancelCut_Click(object sender, RoutedEventArgs e) => _cutCts?.Cancel();
        private void Play_Click(object sender, RoutedEventArgs e) => PreviewMedia.Play();
        private void Pause_Click(object sender, RoutedEventArgs e) => PreviewMedia.Pause();
        private void Stop_Click(object sender, RoutedEventArgs e) { PreviewMedia.Stop(); PreviewMedia.Position = TimeSpan.Zero; }

        private void PreviewTimer_Tick(object sender, EventArgs e)
        {
            if (PreviewMedia.Source == null) return;
            NowTimeText.Text = PreviewMedia.Position.ToString(@"hh\:mm\:ss");

            if (PreviewMedia.Position.TotalSeconds >= EndSlider.Value)
            {
                PreviewMedia.Pause();
                PreviewMedia.Position = TimeSpan.FromSeconds(StartSlider.Value);
            }
        }

        private void StartSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressSliderEvents) return;
            if (StartSlider.Value >= EndSlider.Value) EndSlider.Value = StartSlider.Value;
            StartTimeText.Text = TimeSpan.FromSeconds(StartSlider.Value).ToString(@"hh\:mm\:ss");
            if (PreviewMedia.Source != null) PreviewMedia.Position = TimeSpan.FromSeconds(StartSlider.Value);
        }

        private void EndSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_suppressSliderEvents) return;
            if (EndSlider.Value <= StartSlider.Value) StartSlider.Value = EndSlider.Value;
            EndTimeText.Text = TimeSpan.FromSeconds(EndSlider.Value).ToString(@"hh\:mm\:ss");
        }

        private void Log(string msg) { LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}\n"); LogTextBox.ScrollToEnd(); }

        private void EnableCutterControls(bool enable)
        {
            PlayButton.IsEnabled = PauseButton.IsEnabled = StopButton.IsEnabled = CutButton.IsEnabled = StartSlider.IsEnabled = EndSlider.IsEnabled = enable;
        }

        private int? GetSelectedMaxHeight()
        {
            switch (QualityCombo.SelectedIndex) { case 1: return 2160; case 2: return 1080; case 3: return 720; case 4: return 480; default: return null; }
        }

        private string ResolveToolPath(string exe)
        {
            string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", exe);
            if (File.Exists(p)) return p;
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, exe);
        }
    }
}