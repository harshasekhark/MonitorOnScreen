using System;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace MonitorOnScreen
{
    class Widget : IDisposable
    {
        const double IconSize = 64;
        const double PanelWidth = 320;
        const double UnlockHoldSeconds = 2;

        public readonly Window Window;
        public KeyboardLock Keyboard { get { return keyboard; } }
        public bool IsExpanded { get { return expanded; } }
        readonly Settings settings;
        readonly KeyboardLock keyboard = new KeyboardLock();
        readonly DispatcherTimer second = new DispatcherTimer();
        readonly DispatcherTimer collapse = new DispatcherTimer();
        readonly DispatcherTimer hold = new DispatcherTimer();
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        Forms.NotifyIcon tray;
        ImageBrush photoBrush;   // read once, not on every clock tick
        double ramPercent = double.NaN;

        Point anchor;            // top-left corner of the collapsed icon
        bool expanded, dragging, choosingFile, alignRight, alignBottom;

        public Widget(Settings settings)
        {
            this.settings = settings;
            using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Widget.xaml"))
                Window = (Window)XamlReader.Load(xaml);
            Wire();
        }

        T Find<T>(string name) where T : class { return (T)Window.FindName(name); }
        void Text(string name, string value) { Find<TextBlock>(name).Text = value; }

        void Wire()
        {
            var area = SystemParameters.WorkArea;
            bool saved = !double.IsNaN(settings.Left) && !double.IsNaN(settings.Top)
                && settings.Left >= SystemParameters.VirtualScreenLeft
                && settings.Top >= SystemParameters.VirtualScreenTop
                && settings.Left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 20
                && settings.Top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 20;
            anchor = saved ? new Point(settings.Left, settings.Top) : new Point(area.Right - IconSize - 20, area.Top + 80);
            Window.Left = anchor.X;
            Window.Top = anchor.Y;
            Window.Topmost = settings.AlwaysOnTop;

            collapse.Interval = TimeSpan.FromMilliseconds(500);
            collapse.Tick += (s, e) =>
            {
                if (Window.IsMouseOver || dragging || choosingFile || Mouse.Captured != null) return;
                collapse.Stop();
                Collapse();
            };
            Window.MouseEnter += (s, e) => { collapse.Stop(); Expand(); };
            Window.MouseLeave += (s, e) => collapse.Start();
            Window.MouseLeftButtonDown += Drag;

            Find<Button>("CloseButton").Click += (s, e) => Window.Close();
            Find<Button>("SettingsButton").Click += (s, e) => ShowSettings(Find<StackPanel>("SettingsPanel").Visibility != Visibility.Visible);

            var opacity = Find<Slider>("OpacitySlider");
            opacity.Value = settings.Opacity * 100;
            opacity.ValueChanged += (s, e) => { settings.Opacity = opacity.Value / 100; ApplyOpacity(); LabelSettings(); };

            var minutes = Find<Slider>("MinutesSlider");
            minutes.Value = settings.LockMinutes;
            minutes.ValueChanged += (s, e) => { settings.LockMinutes = (int)minutes.Value; LabelSettings(); UpdateLock(); };

            Check("SolidBox", settings.SolidOnHover, on => { settings.SolidOnHover = on; ApplyOpacity(); });
            Check("TopBox", settings.AlwaysOnTop, on => { settings.AlwaysOnTop = on; Window.Topmost = on; });
            Check("StartupBox", Settings.StartsWithWindows, on => Settings.StartsWithWindows = on);

            foreach (var choice in IconArt.Choices) AddIconButton(choice.Key, choice.Value);
            Find<Button>("PhotoButton").Click += (s, e) => ChoosePhoto();
            Check("RamOnIconBox", settings.RamOnIcon, on => { settings.RamOnIcon = on; UpdateIcon(); });

            // Locking takes one click; unlocking needs the button held down, so a child cannot tap it open.
            var lockButton = Find<Button>("LockButton");
            hold.Interval = TimeSpan.FromSeconds(UnlockHoldSeconds);
            hold.Tick += (s, e) => { hold.Stop(); Unlock(); };
            bool lockedAtPress = false;
            lockButton.PreviewMouseLeftButtonDown += (s, e) =>
            {
                lockedAtPress = keyboard.Locked;
                if (lockedAtPress) hold.Start();
            };
            lockButton.PreviewMouseLeftButtonUp += (s, e) => hold.Stop();
            lockButton.MouseLeave += (s, e) => hold.Stop();
            lockButton.Click += (s, e) => { if (!keyboard.Locked && !lockedAtPress) Lock(); lockedAtPress = false; };

            keyboard.EmergencyUnlock += () => Window.Dispatcher.BeginInvoke(new Action(Unlock));

            second.Interval = TimeSpan.FromSeconds(1);
            second.Tick += (s, e) =>
            {
                if (keyboard.Locked && keyboard.Remaining <= TimeSpan.Zero) Unlock();
                else UpdateLock();
            };

            photoBrush = IconArt.LoadPhoto(Settings.PhotoPath);
            LabelSettings();
            ApplyOpacity();
            UpdateLock();
        }

        void AddIconButton(string name, string glyph)
        {
            var button = new Button {
                Tag = name, Width = 36, Height = 32, Margin = new Thickness(0, 4, 4, 0), Padding = new Thickness(0),
                ToolTip = name == "ram" ? "RAM percentage only" : name,
                Content = glyph.Length == 0 ? (object)"%" : new TextBlock {
                    Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 16 }
            };
            button.Click += (s, e) => { settings.IconStyle = name; UpdateIcon(); };
            Find<WrapPanel>("IconList").Children.Add(button);
        }

        void ChoosePhoto()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog {
                Title = "Choose a photo for the icon",
                Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif" };
            choosingFile = true;
            try
            {
                if (dialog.ShowDialog(Window) != true) return;
                IconArt.SavePhoto(dialog.FileName, Settings.PhotoPath);
                photoBrush = IconArt.LoadPhoto(Settings.PhotoPath);
                settings.IconStyle = "photo";
                UpdateIcon();
                settings.Save();
            }
            catch (Exception e)
            {
                // Broken or unsupported picture files surface as several exception types.
                MessageBox.Show("That picture could not be used: " + e.Message, "MonitorOnScreen");
            }
            finally
            {
                choosingFile = false;
                if (!Window.IsMouseOver) collapse.Start();
            }
        }

        void UpdateIcon()
        {
            var photo = Find<System.Windows.Shapes.Ellipse>("IconPhoto");
            var glyph = Find<TextBlock>("IconGlyph");
            var shade = Find<Border>("IconShade");

            ImageBrush picture = settings.IconStyle == "photo" ? photoBrush : null;
            string symbol;
            if (!IconArt.Choices.TryGetValue(settings.IconStyle, out symbol)) symbol = "";

            bool locked = keyboard.Locked;
            bool plain = picture == null && symbol.Length == 0;   // numbers only
            photo.Fill = picture;
            photo.Visibility = picture != null ? Visibility.Visible : Visibility.Collapsed;
            glyph.Text = symbol;
            glyph.Visibility = symbol.Length > 0 && !locked ? Visibility.Visible : Visibility.Collapsed;

            // Numbers sit in the middle on their own, or in a small badge at the bottom of a picture.
            shade.Visibility = locked || plain || settings.RamOnIcon ? Visibility.Visible : Visibility.Collapsed;
            bool badge = !locked && !plain;
            shade.VerticalAlignment = badge ? VerticalAlignment.Bottom : VerticalAlignment.Center;
            shade.Background = badge || (locked && picture != null) ? Brush("#CC1B202B") : Brushes.Transparent;
            Find<TextBlock>("IconTop").Visibility = badge ? Visibility.Collapsed : Visibility.Visible;
            Find<TextBlock>("IconValue").FontSize = badge ? 11 : 16;
            glyph.Margin = new Thickness(0, 0, 0, settings.RamOnIcon ? 10 : 0);

            foreach (Button button in Find<WrapPanel>("IconList").Children)
                button.Background = Brush((string)button.Tag == settings.IconStyle ? "#2F6FE4" : "#2F3848");
        }

        void Check(string name, bool value, Action<bool> changed)
        {
            var box = Find<CheckBox>(name);
            box.IsChecked = value;
            box.Click += (s, e) => changed(box.IsChecked == true);
        }

        public void Start()
        {
            second.Start();

            tray = new Forms.NotifyIcon { Icon = System.Drawing.SystemIcons.Application, Text = "MonitorOnScreen", Visible = true };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Lock keyboard", null, (s, e) => Lock());
            menu.Items.Add("Unlock keyboard", null, (s, e) => Unlock());
            menu.Items.Add("Bring widget back to corner", null, (s, e) => ResetPosition());
            menu.Items.Add("Exit", null, (s, e) => Window.Close());
            tray.ContextMenuStrip = menu;

            // Sensors are read off the UI thread so the keyboard hook always answers quickly.
            var reader = new Thread(() =>
            {
                var sensors = new Sensors();
                do
                {
                    var reading = sensors.Read();
                    Window.Dispatcher.BeginInvoke(new Action(() => Show(reading)));
                }
                while (!stop.WaitOne(1500));
            });
            reader.IsBackground = true;
            reader.Start();
        }

        void Drag(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            dragging = true;
            double left = Window.Left, top = Window.Top;
            Window.DragMove();
            dragging = false;
            if (Window.Left != left || Window.Top != top)
            {
                anchor = expanded
                    ? new Point(alignRight ? Window.Left + Window.Width - IconSize : Window.Left,
                                alignBottom ? Window.Top + Window.Height - IconSize : Window.Top)
                    : new Point(Window.Left, Window.Top);
                SavePosition();
            }
        }

        void SavePosition()
        {
            settings.Left = anchor.X;
            settings.Top = anchor.Y;
            settings.Save();
        }

        void ResetPosition()
        {
            Collapse();
            var area = SystemParameters.WorkArea;
            anchor = new Point(area.Right - IconSize - 20, area.Top + 80);
            Window.Left = anchor.X;
            Window.Top = anchor.Y;
            SavePosition();
        }

        Rect WorkAreaAt(Point point)
        {
            var source = PresentationSource.FromVisual(Window);
            if (source == null) return SystemParameters.WorkArea;
            var toDevice = source.CompositionTarget.TransformToDevice;
            var fromDevice = source.CompositionTarget.TransformFromDevice;
            var pixel = toDevice.Transform(point);
            var area = Forms.Screen.FromPoint(new System.Drawing.Point((int)pixel.X, (int)pixel.Y)).WorkingArea;
            return new Rect(fromDevice.Transform(new Point(area.Left, area.Top)),
                            fromDevice.Transform(new Point(area.Right, area.Bottom)));
        }

        public void Expand()
        {
            if (expanded) return;
            expanded = true;
            var area = WorkAreaAt(anchor);
            alignRight = anchor.X + IconSize / 2 > area.Left + area.Width / 2;
            alignBottom = anchor.Y + IconSize / 2 > area.Top + area.Height / 2;
            Find<Border>("Icon").Visibility = Visibility.Collapsed;
            Find<Border>("Panel").Visibility = Visibility.Visible;
            Resize();
            ApplyOpacity();
        }

        void Resize()
        {
            var panel = Find<Border>("Panel");
            panel.Measure(new Size(PanelWidth, double.PositiveInfinity));
            double height = panel.DesiredSize.Height;
            var area = WorkAreaAt(anchor);
            double left = alignRight ? anchor.X + IconSize - PanelWidth : anchor.X;
            double top = alignBottom ? anchor.Y + IconSize - height : anchor.Y;
            Window.Left = Math.Max(area.Left, Math.Min(left, area.Right - PanelWidth));
            Window.Top = Math.Max(area.Top, Math.Min(top, area.Bottom - height));
            Window.Width = PanelWidth;
            Window.Height = height;
        }

        public void Collapse()
        {
            if (!expanded) return;
            expanded = false;
            ShowSettings(false);
            settings.Save();
            Find<Border>("Panel").Visibility = Visibility.Collapsed;
            Find<Border>("Icon").Visibility = Visibility.Visible;
            Window.Width = IconSize;
            Window.Height = IconSize;
            Window.Left = anchor.X;
            Window.Top = anchor.Y;
            ApplyOpacity();
        }

        public void ShowSettings(bool show)
        {
            Find<StackPanel>("SettingsPanel").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Find<StackPanel>("Stats").Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (expanded) Resize();
            if (!show) settings.Save();
        }

        void ApplyOpacity()
        {
            // The settings page shows the chosen transparency live, so the slider has a visible effect.
            bool settingsOpen = Find<StackPanel>("SettingsPanel").Visibility == Visibility.Visible;
            Window.Opacity = expanded && settings.SolidOnHover && !settingsOpen ? 1.0 : settings.Opacity;
        }

        void LabelSettings()
        {
            Text("OpacityText", (settings.Opacity * 100).ToString("0") + "% visible");
            Text("MinutesText", "Unlock automatically after " + settings.LockMinutes + " minutes");
        }

        void Lock()
        {
            try { keyboard.Lock(settings.LockMinutes); }
            catch (System.ComponentModel.Win32Exception e)
            {
                MessageBox.Show("The keyboard could not be locked: " + e.Message, "MonitorOnScreen");
            }
            UpdateLock();
        }

        void Unlock()
        {
            keyboard.Unlock();
            hold.Stop();
            UpdateLock();
        }

        void UpdateLock()
        {
            bool locked = keyboard.Locked;
            var button = Find<Button>("LockButton");
            var note = Find<TextBlock>("LockNote");
            var icon = Find<Border>("Icon");
            if (locked)
            {
                var left = keyboard.Remaining;
                string time = ((int)left.TotalMinutes) + ":" + left.Seconds.ToString("00");
                button.Content = "Hold 2 seconds to unlock  (" + time + ")";
                button.Background = Brush("#C4502F");
                note.Text = "Keyboard is locked. The mouse still works. Ctrl+Alt+U also unlocks.";
                Text("IconTop", "LOCKED");
                Text("IconValue", time);
                icon.BorderBrush = Brush("#FF7A45");
            }
            else
            {
                button.Content = "🔒  Child lock keyboard for " + settings.LockMinutes + " min";
                button.Background = Brush("#2F6FE4");
                Text("IconTop", "RAM");
                Text("IconValue", double.IsNaN(ramPercent) ? "--" : ramPercent.ToString("0") + "%");
                icon.BorderBrush = Brush("#4F8DF7");
            }
            UpdateIcon();
            var visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            if (note.Visibility != visibility)
            {
                note.Visibility = visibility;
                if (expanded) Resize();
            }
        }

        static SolidColorBrush Brush(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }

        static string Gb(double bytes) { return (bytes / 1073741824.0).ToString("0.0"); }

        static string Speed(double bytes)
        {
            return bytes >= 1048576 ? (bytes / 1048576).ToString("0.0") + " MB/s" : (bytes / 1024).ToString("0") + " KB/s";
        }

        void Bar(string name, double? used, double? total)
        {
            Find<ProgressBar>(name).Value = used.HasValue && total.HasValue && total > 0 ? 100 * used.Value / total.Value : 0;
        }

        static string Memory(double? used, double? total)
        {
            return (used.HasValue ? Gb(used.Value) : "--") + " / " + (total.HasValue ? Gb(total.Value) : "--") + " GB";
        }

        public void Show(Reading r)
        {
            ramPercent = r.RamTotal > 0 ? 100.0 * r.RamUsed / r.RamTotal : 0;
            if (!keyboard.Locked) Text("IconValue", ramPercent.ToString("0") + "%");

            Text("RamText", "RAM " + Memory(r.RamUsed, r.RamTotal) + "  (" + ramPercent.ToString("0") + "%)");
            Bar("RamBar", ramPercent, 100);
            Text("TopText", "Biggest: " + (r.TopProcess ?? "--"));

            Text("CpuName", r.CpuName);
            Text("CpuText", "Load " + r.CpuPercent.ToString("0") + "%   " +
                (r.CpuGhz.HasValue ? r.CpuGhz.Value.ToString("0.00") + " GHz   " : "") + r.Threads + " threads");
            Bar("CpuBar", r.CpuPercent, 100);
            Text("CpuTempText", r.CpuTemp.HasValue
                ? "Temperature " + r.CpuTemp.Value.ToString("0") + " °C"
                : "Temperature: needs LibreHardwareMonitor (see README)");

            Text("GpuName", r.GpuName);
            Text("GpuText", "3D load " + (r.Gpu3D.HasValue ? r.Gpu3D.Value.ToString("0") + "%" : "--") +
                (r.GpuTemp.HasValue ? "   " + r.GpuTemp.Value.ToString("0") + " °C" : ""));
            Bar("GpuBar", r.Gpu3D, 100);
            Text("DedicatedText", "Dedicated " + Memory(r.DedicatedUsed, r.DedicatedTotal));
            Bar("DedicatedBar", r.DedicatedUsed, r.DedicatedTotal);
            Text("SharedText", "Shared " + Memory(r.SharedUsed, r.SharedTotal));
            Bar("SharedBar", r.SharedUsed, r.SharedTotal);

            Text("NetText", "Network  ↓ " + Speed(r.NetDown) + "   ↑ " + Speed(r.NetUp));
            Text("DiskText", "System drive  " + Gb(r.DiskFree) + " GB free of " + Gb(r.DiskTotal) + " GB");
            Text("UptimeText", "Running for " + (int)r.Uptime.TotalDays + "d " + r.Uptime.Hours + "h " + r.Uptime.Minutes + "m");
        }

        public void Dispose()
        {
            stop.Set();
            second.Stop();
            keyboard.Dispose();
            settings.Save();
            if (tray != null) tray.Dispose();
        }
    }
}
