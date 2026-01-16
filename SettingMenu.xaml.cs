using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace LOSTLOADER
{
    public partial class SettingsMenu : Window
    {
        public SettingsMenu()
        {
            InitializeComponent();
            LoadCurrentSettings();
        }

        private void LoadCurrentSettings()
        {
            // Pfade laden
            TxtDefaultPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

            string toolsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "ffmpeg.exe");
            TxtFfmpegPath.Text = File.Exists(toolsPath) ? toolsPath : "Not found (System default)";
        }

        // WICHTIG: Fenster bewegen
        private void Header_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
                this.DragMove();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            MessageBox.Show("Settings saved successfully!", "Settings", MessageBoxButton.OK, MessageBoxImage.Information);
            this.Close();
        }

        private void BtnBrowse_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new Forms.FolderBrowserDialog())
            {
                if (dlg.ShowDialog() == Forms.DialogResult.OK)
                {
                    TxtDefaultPath.Text = dlg.SelectedPath;
                }
            }
        }

        private void BtnResetTools_Click(object sender, RoutedEventArgs e)
        {
            var res = MessageBox.Show("Do you really want to delete tools and re-download them on next start?", "Reset Tools", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (res == MessageBoxResult.Yes)
            {
                try
                {
                    string toolsFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools");
                    if (Directory.Exists(toolsFolder))
                    {
                        Directory.Delete(toolsFolder, true);
                        MessageBox.Show("Tools deleted. Please restart the app to re-download.", "Done", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Error deleting tools: " + ex.Message);
                }
            }
        }
    }
}