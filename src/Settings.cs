using System;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace MonitorOnScreen
{
    class Settings
    {
        public double Opacity = 0.85;
        public bool SolidOnHover = true;
        public bool AlwaysOnTop = true;
        public int LockMinutes = 30;
        public double Left = double.NaN;
        public double Top = double.NaN;
        public string IconStyle = "kid";      // "kid", "ram", "photo" or the name of a built-in icon
        public bool RamOnIcon = true;
        public int PictureSize = KeyPops.DefaultSize;   // 0 (small) to 5 (XXXL)
        public bool KeyPictures = true;       // pictures pop up on screen for key presses while the keyboard is locked
        public string AccentColor = Theme.DefaultAccent, PanelColor = Theme.DefaultPanel, ButtonColor = Theme.DefaultButton;

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "MonitorOnScreen";

        // The tests point this at a temporary folder, so they never touch real settings.
        public static string FolderOverride;

        static string FilePath
        {
            get
            {
                return Path.Combine(FolderOverride ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MonitorOnScreen"), "settings.txt");
            }
        }

        public static string Folder { get { return Path.GetDirectoryName(FilePath); } }
        public static string PhotoPath { get { return Path.Combine(Folder, "icon.png"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    var parts = line.Split(new[] { '=' }, 2);
                    if (parts.Length != 2) continue;
                    if (parts[0] == "iconStyle") { s.IconStyle = parts[1]; continue; }
                    if (parts[0] == "accentColor") { s.AccentColor = Theme.Normalize(parts[1]) ?? s.AccentColor; continue; }
                    if (parts[0] == "panelColor") { s.PanelColor = Theme.Normalize(parts[1]) ?? s.PanelColor; continue; }
                    if (parts[0] == "buttonColor") { s.ButtonColor = Theme.Normalize(parts[1]) ?? s.ButtonColor; continue; }
                    double number;
                    if (!double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out number)) continue;
                    switch (parts[0])
                    {
                        case "opacity": s.Opacity = Math.Max(0.2, Math.Min(1.0, number)); break;
                        case "solidOnHover": s.SolidOnHover = number != 0; break;
                        case "alwaysOnTop": s.AlwaysOnTop = number != 0; break;
                        case "lockMinutes": s.LockMinutes = (int)Math.Max(1, Math.Min(240, number)); break;
                        case "left": s.Left = number; break;
                        case "top": s.Top = number; break;
                        case "ramOnIcon": s.RamOnIcon = number != 0; break;
                        case "keyPictures": s.KeyPictures = number != 0; break;
                        case "pictureSize": s.PictureSize = (int)Math.Max(0, Math.Min(KeyPops.SizePixels.Length - 1, number)); break;
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return s;
        }

        public void Save()
        {
            var c = CultureInfo.InvariantCulture;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, new[] {
                    "opacity=" + Opacity.ToString(c),
                    "solidOnHover=" + (SolidOnHover ? "1" : "0"),
                    "alwaysOnTop=" + (AlwaysOnTop ? "1" : "0"),
                    "lockMinutes=" + LockMinutes.ToString(c),
                    "left=" + Left.ToString("R", c),
                    "top=" + Top.ToString("R", c),
                    "iconStyle=" + IconStyle,
                    "ramOnIcon=" + (RamOnIcon ? "1" : "0"),
                    "keyPictures=" + (KeyPictures ? "1" : "0"),
                    "pictureSize=" + PictureSize.ToString(c),
                    "accentColor=" + AccentColor,
                    "panelColor=" + PanelColor,
                    "buttonColor=" + ButtonColor
                });
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static bool StartsWithWindows
        {
            get
            {
                using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
                    return key != null && key.GetValue(RunName) != null;
            }
            set
            {
                using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (value)
                        key.SetValue(RunName, "\"" + System.Reflection.Assembly.GetExecutingAssembly().Location + "\"");
                    else
                        key.DeleteValue(RunName, false);
                }
            }
        }
    }
}
