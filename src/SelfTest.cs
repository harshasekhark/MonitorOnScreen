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
            Check(Shortcuts.All.Length > 2 && Shortcuts.All[0].Label == "Ctrl+Win+\u2190" && Shortcuts.All[1].Label == "Ctrl+Win+\u2192",
                "first two shortcuts are the desktop left and right arrows");
            bool tidy = true;
            foreach (var entry in Shortcuts.All) tidy &= entry.Keys.Length >= 2 && entry.Label.Length > 0 && entry.Description.Length > 0;
            Check(tidy, "every shortcut has keys, a label and a hint");
            Check(Shortcuts.IsExtended(0x25) && Shortcuts.IsExtended(0x5B) && !Shortcuts.IsExtended(0x09), "arrows and Win are extended keys");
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
                canvas.DrawRectangle(Brushes.White, null, new Rect(0, 0, 760, 640));
                Draw(canvas, reading, "Icon", false, 10);
                Draw(canvas, reading, "Panel", false, 90);
                Draw(canvas, reading, "Panel", true, 425);
            }
            var bitmap = new RenderTargetBitmap(760, 640, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = File.Create(path)) png.Save(file);
            return 0;
        }

        static void Draw(DrawingContext canvas, Reading reading, string part, bool settingsPage, double x)
        {
            var widget = new Widget(new Settings());
            widget.Show(reading);
            if (settingsPage) widget.ShowSettings(true);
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
            canvas.DrawImage(bitmap, new Rect(x, 10, bitmap.PixelWidth, bitmap.PixelHeight));
        }
    }
}
