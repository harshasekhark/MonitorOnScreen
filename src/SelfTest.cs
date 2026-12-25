using System;
using System.IO;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitorOnScreen
{
    // Checks that run without touching the real keyboard or showing a window.
    static class SelfTest
    {
        static int failures;

        static void Check(bool ok, string name)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
            if (!ok) failures++;
        }

        public static int Run()
        {
            Check(KeyboardLock.ShouldBlock(true, false), "key presses are blocked while locked");
            Check(KeyboardLock.ShouldBlock(false, false), "key releases are blocked too, so a player cannot act on them");
            Check(!KeyboardLock.ShouldBlock(false, true), "release of a key held at lock time passes, so it cannot stick");
            Check(KeyboardLock.IsUnlockCombo(0x55, true, true), "Ctrl+Alt+U unlocks");
            Check(!KeyboardLock.IsUnlockCombo(0x55, true, false), "Ctrl+U does not unlock");
            using (var keyboard = new KeyboardLock())
                Check(!keyboard.Locked && keyboard.Remaining == TimeSpan.Zero, "starts unlocked");

            Check(Shortcuts.InputSize == 40, "keyboard input record has the 64-bit Windows size");
            var defaults = Shortcuts.Defaults();
            Check(defaults.Count == 12 && defaults[0].Label == "Ctrl+Win+\u2190" && defaults[1].Label == "Ctrl+Win+\u2192",
                "built-in shortcuts start with the desktop left and right arrows");
            bool tidy = true;
            foreach (var entry in defaults) tidy &= entry.Codes.Length >= 2 && entry.Label.Length > 0 && entry.Description.Length > 0;
            Check(tidy, "every built-in shortcut has keys, a label and a hint");
            ShortcutAndColorChecks();
            Check(Shortcuts.IsExtended(0x25) && Shortcuts.IsExtended(0x5B) && Shortcuts.IsExtended(0x2E) && !Shortcuts.IsExtended(0x09), "arrows, Delete and Win are extended keys");
            int level;
            bool muted;
            Console.WriteLine("INFO volume " + (Volume.TryRead(out level, out muted) ? level + "%" + (muted ? " muted" : "") : "not available"));
            Console.WriteLine("INFO brightness " + (Brightness.Read(Brightness.MonitorOf(IntPtr.Zero), out level) ? level + "%" : "not available"));

            var sample = new JavaScriptSerializer().DeserializeObject(
                "{\"Text\":\"PC\",\"Children\":[{\"Text\":\"Ryzen\",\"ImageURL\":\"images_icon/cpu.png\",\"Children\":" +
                "[{\"Text\":\"Temperatures\",\"Children\":[{\"Text\":\"Core (Tctl/Tdie)\",\"Value\":\"52.5 °C\"}]}]}]}");
            Check(Sensors.FindCpuTemperature(sample, false) == 52.5, "reads CPU temperature from monitor data");

            var folder = Path.Combine(Path.GetTempPath(), "MonitorOnScreen-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var source = Path.Combine(folder, "in.png");
            var copy = Path.Combine(folder, "out.png");
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(600, 400, 96, 96, PixelFormats.Bgra32, null, new byte[600 * 400 * 4], 2400)));
            using (var file = File.Create(source)) png.Save(file);
            IconArt.SavePhoto(source, copy);
            var loaded = IconArt.LoadPhoto(copy);
            Check(loaded != null && ((BitmapSource)loaded.ImageSource).PixelWidth == 256, "uploaded photo is saved small and loads");
            Check(IconArt.LoadPhoto(Path.Combine(folder, "missing.png")) == null, "missing photo falls back safely");
            File.WriteAllText(copy, "this is not a picture");
            Check(IconArt.LoadPhoto(copy) == null, "damaged photo falls back safely");

            Settings.FolderOverride = folder;
            new Settings { Opacity = 0.4, LockMinutes = 45, Left = 12, Top = 34, IconStyle = "heart", RamOnIcon = false, AlwaysOnTop = false }.Save();
            var back = Settings.Load();
            Check(back.Opacity == 0.4 && back.LockMinutes == 45 && back.Left == 12 && back.Top == 34
                && back.IconStyle == "heart" && !back.RamOnIcon && !back.AlwaysOnTop, "settings survive a restart");
            new Settings { PictureSize = 5 }.Save();
            Check(Settings.Load().PictureSize == 5, "picture size survives a restart");
            File.WriteAllText(Path.Combine(Settings.Folder, "settings.txt"), "pictureSize=99\n");
            Check(Settings.Load().PictureSize == 5, "a picture size out of range is pulled back in");
            new Settings().Save();
            Check(Settings.Load().KeyPictures && Settings.Load().PictureSize == KeyPops.DefaultSize, "key pictures are on by default, at medium size");
            File.WriteAllText(Path.Combine(folder, "settings.txt"), "opacity=0\nlockMinutes=99999\nrubbish\nleft=abc");
            back = Settings.Load();
            Check(back.Opacity == 0.2 && back.LockMinutes == 240 && double.IsNaN(back.Left), "bad settings are kept in range");
            Settings.FolderOverride = null;
            Directory.Delete(folder, true);

            var sensors = new Sensors();
            sensors.Read();
            Thread.Sleep(1200);
            var r = sensors.Read();
            Check(r.RamTotal > 0 && r.RamUsed > 0 && r.RamUsed < r.RamTotal, "reads RAM");
            Check(r.CpuPercent >= 0 && r.CpuPercent <= 100, "reads CPU load");
            Console.WriteLine("RAM {0:0.0}/{1:0.0} GB | CPU {2:0}% {3:0.00} GHz temp {4}",
                r.RamUsed / 1073741824.0, r.RamTotal / 1073741824.0, r.CpuPercent, r.CpuGhz, r.CpuTemp.HasValue ? r.CpuTemp.ToString() : "n/a");
            Console.WriteLine("{0} | 3D {1:0}% temp {2} | dedicated {3:0.00}/{4:0.0} GB | shared {5:0.00}/{6:0.0} GB",
                r.GpuName, r.Gpu3D, r.GpuTemp, r.DedicatedUsed / 1073741824.0, r.DedicatedTotal / 1073741824.0,
                r.SharedUsed / 1073741824.0, r.SharedTotal / 1073741824.0);
            return failures == 0 ? 0 : 1;
        }

        // Draws the icon, the panel and the settings page into one picture, off screen.
        public static int Snapshot(string path)
        {
            var sensors = new Sensors();
            sensors.Read();
            Thread.Sleep(1200);
            var reading = sensors.Read();

            var visual = new DrawingVisual();
            using (var canvas = visual.RenderOpen())
            {
                canvas.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1100, 720));
                var light = Theme.Presets[Theme.Presets.Length - 1];
                Draw(canvas, reading, "Icon", null, 10, new Settings());
                Draw(canvas, reading, "Panel", null, 90, new Settings());
                Draw(canvas, reading, "Panel", "General", 425, new Settings());
                Draw(canvas, reading, "Panel", "Shortcuts", 760, new Settings());
                Draw(canvas, reading, "Panel", "Colors", 760, new Settings { AccentColor = light.Accent, PanelColor = light.Panel, ButtonColor = light.Button }, 340);
                double px = 10;
                foreach (var key in new[] { 0x41, 0x42, 0x43, 0x5A, 0x35, 0x20 })
                {
                    var pop = KeyPops.Build(KeyPictures.For(key), 64, Colors.White);
                    pop.Measure(new Size(200, 200));
                    pop.Arrange(new Rect(pop.DesiredSize));
                    var shot = new RenderTargetBitmap((int)Math.Ceiling(pop.DesiredSize.Width), (int)Math.Ceiling(pop.DesiredSize.Height), 96, 96, PixelFormats.Pbgra32);
                    shot.Render(pop);
                    canvas.DrawRectangle(Brushes.DimGray, null, new Rect(px - 5, 595, shot.PixelWidth + 10, shot.PixelHeight + 10));
                    canvas.DrawImage(shot, new Rect(px, 600, shot.PixelWidth, shot.PixelHeight));
                    px += 90;
                }
            }
            var bitmap = new RenderTargetBitmap(1100, 720, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) png.Save(file);
            return 0;
        }

        static void ShortcutAndColorChecks()
        {
            Shortcuts.Entry entry;
            string error;
            Check(Shortcuts.TryMake("x", "win+ctrl+left", "", out entry, out error) && entry.Keys == "Ctrl+Win+Left" && entry.Label == "Ctrl+Win+\u2190",
                "keys are read in any order and case, and sorted modifiers first");
            Check(Shortcuts.TryMake("x", "Win+Plus", "", out entry, out error) && entry.Keys == "Win+=", "Plus names the plus key");
            Check(Shortcuts.TryMake("", "F5", "", out entry, out error) && entry.Codes.Length == 1 && entry.Description.Length > 0 && entry.Glyph.Length > 0,
                "a single key works, with a default icon and hint");
            foreach (var bad in new[] { "", "   ", "Ctrl++T", "Ctrl+Foo", "A+B", "Ctrl+Ctrl", "Ctrl+Shift+Alt+Win+A+B" })
                Check(!Shortcuts.TryMake("x", bad, "", out entry, out error) && !string.IsNullOrEmpty(error), "rejects keys \"" + bad + "\"");

            var folder = Path.Combine(Path.GetTempPath(), "MonitorOnScreen-test-" + Guid.NewGuid().ToString("N"));
            Settings.FolderOverride = folder;
            try
            {
                Check(Shortcuts.Load().Count == 12, "no shortcuts file means the built-in list");
                var list = Shortcuts.Defaults();
                Shortcuts.TryMake("\U0001F3B5", "Ctrl+Alt+T", "Open | the terminal", out entry, out error);
                list.Add(entry);
                Shortcuts.Save(list);
                var back = Shortcuts.Load();
                Check(back.Count == 13 && back[12].Keys == "Ctrl+Alt+T" && back[12].Glyph == "\U0001F3B5" && back[12].Description == "Open   the terminal",
                    "added shortcuts are saved and loaded again");
                File.AppendAllText(Path.Combine(folder, "shortcuts.txt"), "\nnot a shortcut\n# comment\nx | Ctrl+Nope | broken\n");
                Check(Shortcuts.Load().Count == 13, "broken lines in the shortcuts file are skipped");
                Shortcuts.Save(new System.Collections.Generic.List<Shortcuts.Entry>());
                Check(Shortcuts.Load().Count == 0, "removing every shortcut is remembered");
                Shortcuts.RestoreDefaults();
                Check(Shortcuts.Load().Count == 12, "restore defaults brings the built-in list back");

                var settings = new Settings { AccentColor = "#112233", PanelColor = "#F0F0F0", ButtonColor = "#445566" };
                settings.Save();
                var loaded = Settings.Load();
                Check(loaded.AccentColor == "#112233" && loaded.PanelColor == "#F0F0F0" && loaded.ButtonColor == "#445566", "colors survive a restart");
                File.WriteAllText(Path.Combine(folder, "settings.txt"), "accentColor=banana\npanelColor=12345\n");
                loaded = Settings.Load();
                Check(loaded.AccentColor == Theme.DefaultAccent && loaded.PanelColor == Theme.DefaultPanel, "bad colors fall back to the defaults");
            }
            finally
            {
                Settings.FolderOverride = null;
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }

            Check(Theme.Normalize("4f8df7") == "#4F8DF7" && Theme.Normalize(" #4f8df7 ") == "#4F8DF7", "color codes are tidied");
            Check(Theme.Normalize("#12345") == null && Theme.Normalize("zzzzzz") == null && Theme.Normalize(null) == null, "bad color codes are refused");
            Check(Theme.TextOn(Colors.White).R < 100 && Theme.TextOn(Colors.Black).R > 200, "text turns dark on light colors and light on dark ones");

            bool growing = KeyPops.SizeNames.Length == 6 && KeyPops.SizePixels.Length == 6;
            for (int i = 1; i < KeyPops.SizePixels.Length; i++) growing &= KeyPops.SizePixels[i] > KeyPops.SizePixels[i - 1];
            Check(growing && KeyPops.SizeNames[0] == "Small" && KeyPops.SizeNames[5] == "XXXL", "six picture sizes from Small to XXXL");
            var seen = new System.Collections.Generic.HashSet<string>();
            bool lettersOk = true;
            for (int k = 0x41; k <= 0x5A; k++)
            {
                var picture = KeyPictures.For(k);
                lettersOk &= seen.Add(picture.Emoji) && picture.Caption == ((char)k).ToString();
            }
            Check(lettersOk, "every letter has its own picture and caption");
            Check(KeyPictures.For(0x41).Emoji == "\U0001F34E" && KeyPictures.For(0x70).Emoji.Length > 0, "A is an apple, and function keys still get a picture");
            Check(EmojiArt.Get("\U0001F34E") != null && EmojiArt.Get("\U0001F34E").Width > 0, "emoji are drawn in color from the system emoji font");
            bool allDraw = true;
            for (int k = 0x41; k <= 0x5A; k++) allDraw &= EmojiArt.Get(KeyPictures.For(k).Emoji) != null;
            for (int k = 0x30; k <= 0x39; k++) allDraw &= EmojiArt.Get(KeyPictures.For(k).Emoji) != null;
            Check(allDraw, "every letter and digit picture has a colored drawing");

            var lite = new Sensors().Read(false);
            Check(lite.Lite && lite.RamTotal > 0 && lite.CpuName == null, "the light reading has memory only");
        }

        static void Draw(DrawingContext canvas, Reading reading, string part, string page, double x, Settings settings, double y = 10)
        {
            var widget = new Widget(settings);
            widget.Show(reading);
            if (page != null) widget.ShowPage(page);
            var element = (Grid)widget.Window.Content;
            widget.Window.Content = null;
            ((Border)widget.Window.FindName("Icon")).Visibility = part == "Icon" ? Visibility.Visible : Visibility.Collapsed;
            ((Border)widget.Window.FindName("Panel")).Visibility = part == "Panel" ? Visibility.Visible : Visibility.Collapsed;
            element.Resources.MergedDictionaries.Add(widget.Window.Resources);
            System.Windows.Documents.TextElement.SetForeground(element, Brushes.White);
            element.Width = part == "Icon" ? 64 : 320;
            element.Measure(new Size(element.Width, 640));
            element.Arrange(new Rect(element.DesiredSize));
            element.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)element.DesiredSize.Width, (int)element.DesiredSize.Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);
            canvas.DrawImage(bitmap, new Rect(x, y, bitmap.PixelWidth, bitmap.PixelHeight));
        }
    }
}
