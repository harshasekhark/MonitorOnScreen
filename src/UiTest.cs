using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace MonitorOnScreen
{
    // Drives the real window and keyboard hook. It locks the keyboard for a few seconds while it runs.
    static class UiTest
    {
        [DllImport("user32.dll")]
        static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr window, int index);

        static bool NoActivate(Window w)
        {
            return (GetWindowLong(new System.Windows.Interop.WindowInteropHelper(w).Handle, -20) & 0x08000000) != 0;
        }

        const byte F24 = 0x87;      // a key that does nothing
        static int failures;

        static void Check(bool ok, string name)
        {
            Console.WriteLine((ok ? "PASS " : "FAIL ") + name);
            if (!ok) failures++;
        }

        // Keeps the window and the hook running while the test waits.
        static void Pump(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }

        static void Send(byte key, bool down)
        {
            var thread = new Thread(() => keybd_event(key, 0, down ? 0u : 2u, UIntPtr.Zero));
            thread.Start();
            Pump(150);
        }

        static bool KeyArrives()
        {
            Send(F24, true);
            bool arrived = (GetAsyncKeyState(F24) & 0x8000) != 0;
            Send(F24, false);
            return arrived;
        }

        public static int Run()
        {
            var folder = Path.Combine(Path.GetTempPath(), "MonitorOnScreen-uitest-" + Guid.NewGuid().ToString("N"));
            Settings.FolderOverride = folder;
            // Park the pointer away from the test windows: hovering changes what they do.
            var pointer = System.Windows.Forms.Cursor.Position;
            var screen = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            System.Windows.Forms.Cursor.Position = new System.Drawing.Point(screen.Width / 2, screen.Height / 2);
            try
            {
                Placement();
                Controls();
                Lock();
            }
            catch (Exception e) { Check(false, "no unexpected errors: " + e); }
            finally
            {
                System.Windows.Forms.Cursor.Position = pointer;
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
            Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
            return failures == 0 ? 0 : 1;
        }

        static void Placement()
        {
            var area = SystemParameters.WorkArea;
            var corners = new[] {
                new Point(area.Left, area.Top), new Point(area.Right - 64, area.Top),
                new Point(area.Left, area.Bottom - 64), new Point(area.Right - 64, area.Bottom - 64) };
            var names = new[] { "top left", "top right", "bottom left", "bottom right" };
            for (int i = 0; i < 4; i++)
            {
                using (var widget = new Widget(new Settings { Left = corners[i].X, Top = corners[i].Y }))
                {
                    var w = widget.Window;
                    w.Show();
                    foreach (bool settingsPage in new[] { false, true })
                    {
                        widget.Expand();
                        widget.ShowSettings(settingsPage);
                        Pump(100);
                        Check(w.Left >= area.Left - 1 && w.Top >= area.Top - 1 && w.Left + w.Width <= area.Right + 1
                            && w.Top + w.Height <= area.Bottom + 1,
                            names[i] + ": " + (settingsPage ? "settings" : "details") + " stay on screen");
                        widget.Collapse();
                        Pump(500);
                    }
                    Check(w.Width == 64 && Math.Abs(w.Left - corners[i].X) < 1 && Math.Abs(w.Top - corners[i].Y) < 1,
                        names[i] + ": collapses back to the same spot");
                    w.Close();
                }
            }
        }

        static void Controls()
        {
            var settings = new Settings();
            using (var widget = new Widget(settings))
            {
                var w = widget.Window;
                w.Show();
                widget.Expand();
                Check(NoActivate(w), "main page does not take the keyboard focus");
                widget.ShowSettings(true);
                Pump(100);
                Check(!NoActivate(w), "settings pages can take the keyboard focus, for typing");

                // Shortcuts: add one through the form, then remove it again.
                widget.ShowPage("Shortcuts");
                var grid = (System.Windows.Controls.Primitives.UniformGrid)w.FindName("ShortcutGrid");
                int before = grid.Children.Count;
                ((TextBox)w.FindName("NewKeys")).Text = "Ctrl+Nope";
                ((Button)w.FindName("AddShortcutButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(grid.Children.Count == before && ((TextBlock)w.FindName("ShortcutError")).Visibility == Visibility.Visible,
                    "a wrong key name is refused with a message");
                ((TextBox)w.FindName("NewKeys")).Text = "Ctrl+Alt+T";
                ((Button)w.FindName("AddShortcutButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(grid.Children.Count == before + 1 && ((TextBlock)w.FindName("ShortcutError")).Visibility == Visibility.Collapsed
                    && ((TextBox)w.FindName("NewKeys")).Text.Length == 0, "a new shortcut becomes a button");
                var rows = (StackPanel)w.FindName("ShortcutList");
                ((Button)((DockPanel)rows.Children[rows.Children.Count - 1]).Children[0]).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(grid.Children.Count == before && rows.Children.Count == before, "a shortcut can be removed");

                // Colors: a valid code is applied at once, a half-typed one is not.
                widget.ShowPage("Colors");
                var accent = (TextBox)w.FindName("AccentBox");
                accent.Text = "#112233";
                Check(settings.AccentColor == "#112233" && ((SolidColorBrush)w.Resources["AccentBrush"]).Color == Color.FromRgb(0x11, 0x22, 0x33),
                    "typing a color changes the look");
                accent.Text = "#1122";
                Check(settings.AccentColor == "#112233" && ((TextBlock)w.FindName("ColorError")).Visibility == Visibility.Visible,
                    "a half-typed color is ignored and explained");
                ((TextBox)w.FindName("PanelBox")).Text = "#FFFFFF";
                Check(((SolidColorBrush)w.Resources["TextBrush"]).Color.R < 100, "text turns dark on a light background");
                ((Button)w.FindName("ResetColorsButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(settings.AccentColor == Theme.DefaultAccent && accent.Text == Theme.DefaultAccent, "reset colors restores the defaults");
                widget.ShowPage("General");

                ((Slider)w.FindName("OpacitySlider")).Value = 40;
                Check(Math.Abs(w.Opacity - 0.4) < 0.001, "transparency slider changes the window");
                widget.ShowSettings(false);
                Check(NoActivate(w), "closing settings gives the focus rules back");
                ((Slider)w.FindName("MinutesSlider")).Value = 45;
                Check(settings.LockMinutes == 45, "lock time slider works");
                ((Slider)w.FindName("PictureSizeSlider")).Value = 5;
                Check(settings.PictureSize == 5 && widget.Pops.SizeStep == 5 && ((TextBlock)w.FindName("PictureSizeText")).Text.EndsWith("XXXL"), "picture size slider works");
                ((Slider)w.FindName("PictureSizeSlider")).Value = 1;
                widget.Pops.CloseAll();

                var glyph = (TextBlock)w.FindName("IconGlyph");
                int count = 0;
                bool all = true;
                foreach (Button button in ((WrapPanel)w.FindName("IconList")).Children)
                {
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    var name = (string)button.Tag;
                    all = all && settings.IconStyle == name
                        && glyph.Visibility == (name == "ram" || name == "kid" ? Visibility.Collapsed : Visibility.Visible)
                        && glyph.Text == IconArt.Choices[name];
                    count++;
                }
                Check(all && count == IconArt.Choices.Count, "all " + count + " built-in icons can be chosen");
                var panel = (Border)w.FindName("Panel");
                ((Button)w.FindName("MinimizeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump(60);
                Check(panel.Visibility == Visibility.Visible && panel.Opacity < 1 || panel.HasAnimatedProperties, "closing is animated");
                Pump(500);
                Check(!widget.IsExpanded && w.Width == 64 && w.IsVisible, "minimize leaves the icon on screen");

                widget.Expand();
                Pump(60);
                widget.Collapse();
                Pump(40);
                widget.Expand();      // pointer comes back half way through closing
                Pump(500);
                Check(widget.IsExpanded && panel.Visibility == Visibility.Visible && panel.Opacity == 1
                    && w.Width == 320, "coming back while it closes opens it again");
                w.Close();
            }
        }

        static void Mouse_(Button button, RoutedEvent routed)
        {
            button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = routed });
        }

        static void Lock()
        {
            var settings = new Settings();
            using (var widget = new Widget(settings))
            {
                var w = widget.Window;
                w.Show();
                widget.Start();
                widget.Expand();
                var button = (Button)w.FindName("LockButton");
                Action click = () => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

                Check(KeyArrives(), "keys arrive while unlocked");
                click();
                Check(widget.Keyboard.Locked, "button locks the keyboard");
                Check(!KeyArrives(), "keys are blocked while locked");
                Check(widget.Keyboard.Remaining.TotalMinutes > 29, "countdown starts at 30 minutes");
                int before = widget.Pops.Shown;   // the test key above may still have its picture showing
                Send(0x41, true); Send(0x41, false);
                Pump(500);
                Check(widget.Pops.Shown == before + 1, "a key pressed while locked pops up a picture");
                Send(0x42, true); Pump(100); Send(0x42, true); Send(0x42, false);
                Pump(300);
                Check(widget.Pops.Shown == before + 2, "holding a key down shows only one picture");

                Mouse_(button, UIElement.PreviewMouseLeftButtonDownEvent);
                Pump(800);
                Mouse_(button, UIElement.PreviewMouseLeftButtonUpEvent);
                click();
                Pump(1600);
                Check(widget.Keyboard.Locked, "a short tap does not unlock");

                Mouse_(button, UIElement.PreviewMouseLeftButtonDownEvent);
                Pump(2600);
                Mouse_(button, UIElement.PreviewMouseLeftButtonUpEvent);
                click();
                Check(!widget.Keyboard.Locked, "holding 2 seconds unlocks and stays unlocked");
                Check(KeyArrives(), "keys arrive again after unlocking");

                click();
                Send(0xA2, true); Send(0xA4, true); Send(0x55, true);
                Send(0x55, false); Send(0xA4, false); Send(0xA2, false);
                Check(!widget.Keyboard.Locked, "Ctrl+Alt+U unlocks");

                widget.Keyboard.Lock(0);    // time already up
                Pump(1800);
                Check(!widget.Keyboard.Locked, "unlocks by itself when the time is up");
                Check(KeyArrives(), "keys arrive after the automatic unlock");
                w.Close();
            }
        }
    }
}
