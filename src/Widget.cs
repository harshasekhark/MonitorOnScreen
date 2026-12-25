using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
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
        const int OpenMilliseconds = 240, CloseMilliseconds = 170;

        public readonly Window Window;
        public KeyboardLock Keyboard { get { return keyboard; } }
        public KeyPops Pops { get { return pops; } }
        public bool IsExpanded { get { return expanded && !closing; } }
        readonly Settings settings;
        readonly KeyboardLock keyboard = new KeyboardLock();
        readonly KeyPops pops = new KeyPops();
        readonly DispatcherTimer second = new DispatcherTimer();
        readonly DispatcherTimer collapse = new DispatcherTimer();
        readonly DispatcherTimer hold = new DispatcherTimer();
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        Forms.NotifyIcon tray;
        readonly ImageBrush logoBrush = IconArt.Logo();
        ImageBrush photoBrush;   // read once, not on every clock tick
        double ramPercent = double.NaN;

        Point anchor;            // top-left corner of the collapsed icon
        bool expanded, dragging, choosingFile, alignRight, alignBottom;
        bool closing, keepMinimized;
        int animation;           // lets a newer animation cancel the end step of an older one
        bool syncing;            // true while sliders are being set from the system, not by the user
        readonly object brightnessLock = new object();
        int brightnessWanted = -1;   // newest value waiting to be sent; the monitor answers slowly
        bool brightnessBusy, brightnessReading;
        List<Shortcuts.Entry> shortcuts;
        string tab = "General";
        bool settingsOpen;
        bool lockShown = true;   // starts "wrong" so the first update paints the unlocked look
        volatile bool details;   // the statistics are on screen, so full sensor readings are worth taking
        readonly AutoResetEvent wake = new AutoResetEvent(false);

        public Widget(Settings settings)
        {
            this.settings = settings;
            using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Widget.xaml"))
                Window = (Window)XamlReader.Load(xaml);
            Wire();
        }

        T Find<T>(string name) where T : class { return (T)Window.FindName(name); }
        // Setting the same text again would still cost a layout pass, so skip it.
        void Text(string name, string value)
        {
            var block = Find<TextBlock>(name);
            if (block.Text != value) block.Text = value;
        }

        static void SetContent(Button button, string value)
        {
            if (!value.Equals(button.Content)) button.Content = value;
        }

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
            Window.SourceInitialized += (s, e) => WindowStyles.NeverActivate(new WindowInteropHelper(Window).Handle, true);

            collapse.Interval = TimeSpan.FromMilliseconds(500);
            collapse.Tick += (s, e) =>
            {
                if (Window.IsMouseOver || dragging || choosingFile || Mouse.Captured != null || (settingsOpen && Window.IsKeyboardFocusWithin)) return;
                collapse.Stop();
                Collapse();
            };
            var grip = Find<Border>("MoveGrip");
            Window.MouseEnter += (s, e) => { collapse.Stop(); if (!keepMinimized && !(grip.IsVisible && grip.IsMouseOver)) Expand(); };
            // Leaving the handle onto the rest of the icon opens it like any other hover.
            grip.MouseLeave += (s, e) => { if (!expanded && !dragging && !keepMinimized && Window.IsMouseOver) { collapse.Stop(); Expand(); } };
            Window.MouseLeave += (s, e) => { if (!closing) keepMinimized = false; collapse.Start(); };
            Window.MouseLeftButtonDown += Drag;

            Find<Button>("MinimizeButton").Click += (s, e) => Minimize();
            Find<Button>("CloseButton").Click += (s, e) => Window.Close();
            Find<Button>("BackButton").Click += (s, e) => ShowSettings(false);
            Find<Button>("SettingsButton").Click +=(s, e) => ShowSettings(Find<StackPanel>("SettingsPanel").Visibility != Visibility.Visible);

            WireControls();
            WireCustomize();

            var opacity = Find<Slider>("OpacitySlider");
            opacity.Value = settings.Opacity * 100;
            opacity.ValueChanged += (s, e) => { settings.Opacity = opacity.Value / 100; ApplyOpacity(); LabelSettings(); };

            var pictureSize = Find<Slider>("PictureSizeSlider");
            pictureSize.Value = settings.PictureSize;
            pops.SizeStep = settings.PictureSize;
            pictureSize.ValueChanged += (s, e) =>
            {
                settings.PictureSize = pops.SizeStep = (int)pictureSize.Value;
                LabelSettings();
                if (settings.KeyPictures && settingsOpen) pops.Preview();   // shows the size right away
            };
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

            Check("KeyPicturesBox", settings.KeyPictures, on => { settings.KeyPictures = on; if (!on) pops.CloseAll(); });
            // Only a message is queued here: the keyboard hook must return at once.
            keyboard.KeyPressed += key => { if (settings.KeyPictures) Window.Dispatcher.BeginInvoke(new Action<int>(pops.Show), System.Windows.Threading.DispatcherPriority.Background, key); };
            keyboard.EmergencyUnlock += () => Window.Dispatcher.BeginInvoke(new Action(Unlock));

            second.Interval = TimeSpan.FromSeconds(1);
            // Nothing to do each second unless the lock is counting down or the controls are on screen.
            second.Tick += (s, e) =>
            {
                if (keyboard.Locked)
                {
                    if (keyboard.Remaining <= TimeSpan.Zero) Unlock();
                    else UpdateLock();
                }
                if (expanded && !closing && !settingsOpen) SyncVolume();   // follows the volume keys and other apps
            };

            photoBrush = IconArt.LoadPhoto(Settings.PhotoPath);
            ApplyTheme();
            LabelSettings();
            ApplyOpacity();
            UpdateLock();
        }

        void WireControls()
        {
            var volume = Find<Slider>("VolumeSlider");
            volume.ValueChanged += (s, e) =>
            {
                if (syncing) return;
                Volume.Set((int)volume.Value);
                SyncVolume();
            };
            Find<Button>("MuteButton").Click += (s, e) =>
            {
                int level;
                bool muted;
                if (Volume.TryRead(out level, out muted)) Volume.SetMuted(!muted);
                SyncVolume();
            };

            var brightness = Find<Slider>("BrightnessSlider");
            brightness.ValueChanged += (s, e) =>
            {
                if (syncing) return;
                Text("BrightnessText", ((int)brightness.Value) + "%");
                SetBrightness((int)brightness.Value);
            };

            shortcuts = Shortcuts.Load();
            BuildShortcuts();
        }

        static readonly FontFamily GlyphFont = new FontFamily("Segoe UI Symbol, Segoe UI Emoji");

        // Draws both the buttons on the main page and the list on the settings page.
        void BuildShortcuts()
        {
            var grid = Find<UniformGrid>("ShortcutGrid");
            var list = Find<StackPanel>("ShortcutList");
            grid.Children.Clear();
            list.Children.Clear();
            foreach (var shortcut in shortcuts)
            {
                var entry = shortcut;
                var glyph = new TextBlock { Text = entry.Glyph, FontFamily = GlyphFont, FontSize = 16, HorizontalAlignment = HorizontalAlignment.Center };
                glyph.SetResourceReference(TextBlock.ForegroundProperty, "ButtonTextBrush");
                var label = new TextBlock { Text = entry.Label, FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center };
                label.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
                var button = new Button {
                    Margin = new Thickness(0, 4, 4, 0), Padding = new Thickness(0, 4, 0, 3),
                    ToolTip = entry.Label + "  -  " + entry.Description,
                    Content = new StackPanel { Children = { glyph, label } }
                };
                // The hint opens above the button, so it never lands on the next row of buttons.
                ToolTipService.SetPlacement(button, PlacementMode.Top);
                ToolTipService.SetInitialShowDelay(button, 300);
                button.Click += (s, e) => { if (!keyboard.Locked) Shortcuts.Send(entry.Codes); };
                grid.Children.Add(button);

                var remove = new Button { Content = "\u2715", Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove this shortcut" };
                remove.Click += (s, e) => { shortcuts.Remove(entry); Shortcuts.Save(shortcuts); BuildShortcuts(); Relayout(); };
                DockPanel.SetDock(remove, Dock.Right);
                var icon = new TextBlock { Text = entry.Glyph, FontFamily = GlyphFont, Width = 28, VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(icon, Dock.Left);
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0), ToolTip = entry.Description };
                row.Children.Add(remove);
                row.Children.Add(icon);
                row.Children.Add(new TextBlock { Text = entry.Label, VerticalAlignment = VerticalAlignment.Center });
                list.Children.Add(row);
            }
            Find<TextBlock>("NoShortcutsNote").Visibility = shortcuts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void Relayout() { if (expanded) Resize(); }

        // Shows or hides one line of text and fits the window to the change.
        void Note(string name, string text)
        {
            var note = Find<TextBlock>(name);
            var visibility = text == null ? Visibility.Collapsed : Visibility.Visible;
            if (text != null) note.Text = text;
            if (note.Visibility == visibility) return;
            note.Visibility = visibility;
            Relayout();
        }

        void WireCustomize()
        {
            foreach (var name in new[] { "General", "Shortcuts", "Colors" })
            {
                var page = name;
                Find<Button>(page + "Tab").Click += (s, e) => ShowTab(page);
            }

            Find<Button>("AddShortcutButton").Click += (s, e) => AddShortcut();
            foreach (var box in new[] { "NewIcon", "NewKeys", "NewHint" })
                Find<TextBox>(box).KeyDown += (s, e) => { if (e.Key == Key.Enter) AddShortcut(); };
            Find<Button>("RestoreShortcutsButton").Click += (s, e) =>
            {
                Shortcuts.RestoreDefaults();
                shortcuts = Shortcuts.Load();
                BuildShortcuts();
                Relayout();
            };

            foreach (var preset in Theme.Presets)
            {
                var theme = preset;
                Color accent, panel;
                Theme.TryParse(theme.Accent, out accent);
                Theme.TryParse(theme.Panel, out panel);
                var button = new Button {
                    Width = 36, Height = 30, Margin = new Thickness(0, 4, 4, 0), Padding = new Thickness(0), ToolTip = theme.Name,
                    Content = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(11), Background = Theme.Frozen(panel),
                        BorderBrush = Theme.Frozen(accent), BorderThickness = new Thickness(4) }
                };
                button.Click += (s, e) =>
                {
                    settings.AccentColor = theme.Accent;
                    settings.PanelColor = theme.Panel;
                    settings.ButtonColor = theme.Button;
                    ApplyTheme();
                    ShowColorValues();
                    Note("ColorError", null);
                };
                Find<WrapPanel>("ThemeList").Children.Add(button);
            }

            BindColor("AccentBox", hex => settings.AccentColor = hex);
            BindColor("PanelBox", hex => settings.PanelColor = hex);
            BindColor("ButtonBox", hex => settings.ButtonColor = hex);
            Find<Button>("ResetColorsButton").Click += (s, e) =>
            {
                settings.AccentColor = Theme.DefaultAccent;
                settings.PanelColor = Theme.DefaultPanel;
                settings.ButtonColor = Theme.DefaultButton;
                ApplyTheme();
                ShowColorValues();
                Note("ColorError", null);
            };
            ShowColorValues();
        }

        // A colour is applied as soon as what was typed is a full valid code.
        void BindColor(string box, Action<string> store)
        {
            var field = Find<TextBox>(box);
            field.TextChanged += (s, e) =>
            {
                if (syncing) return;
                var hex = Theme.Normalize(field.Text);
                if (hex == null) { Note("ColorError", "Use six hex digits, like #4F8DF7."); return; }
                Note("ColorError", null);
                store(hex);
                ApplyTheme();
            };
        }

        void ShowColorValues()
        {
            syncing = true;
            Find<TextBox>("AccentBox").Text = settings.AccentColor;
            Find<TextBox>("PanelBox").Text = settings.PanelColor;
            Find<TextBox>("ButtonBox").Text = settings.ButtonColor;
            syncing = false;
        }

        // Works out every colour on the page from the three the user picks.
        void ApplyTheme()
        {
            Color accent, panel, button;
            if (!Theme.TryParse(settings.AccentColor, out accent)) Theme.TryParse(Theme.DefaultAccent, out accent);
            if (!Theme.TryParse(settings.PanelColor, out panel)) Theme.TryParse(Theme.DefaultPanel, out panel);
            if (!Theme.TryParse(settings.ButtonColor, out button)) Theme.TryParse(Theme.DefaultButton, out button);
            var text = Theme.TextOn(panel);
            bool darkText = Theme.Brightness(panel) > 0.6;

            var r = Window.Resources;
            r["AccentBrush"] = Theme.Frozen(accent);
            r["AccentStrongBrush"] = Theme.Frozen(Theme.Mix(accent, Colors.Black, 0.2));
            r["HeadingBrush"] = Theme.Frozen(Theme.Mix(accent, darkText ? Colors.Black : Colors.White, darkText ? 0.25 : 0.35));
            r["PanelBrush"] = Theme.Frozen(panel);
            r["ButtonBrush"] = Theme.Frozen(button);
            r["TrackBrush"] = Theme.Frozen(Theme.Mix(panel, darkText ? Colors.Black : Colors.White, 0.15));
            r["EdgeBrush"] = Theme.Frozen(Theme.Mix(panel, darkText ? Colors.Black : Colors.White, 0.14));
            r["ShadeBrush"] = Theme.Frozen(panel, 0xCC);
            r["TextBrush"] = Theme.Frozen(text);
            r["ButtonTextBrush"] = Theme.Frozen(Theme.TextOn(button));
            r["MutedBrush"] = Theme.Frozen(Theme.Mix(text, panel, 0.4));
            r["WarnBrush"] = Theme.Frozen(darkText ? Color.FromRgb(0xA5, 0x55, 0x00) : Color.FromRgb(0xFF, 0xC5, 0x6B));

            Find<Border>("AccentSwatch").Background = Theme.Frozen(accent);
            Find<Border>("PanelSwatch").Background = Theme.Frozen(panel);
            Find<Border>("ButtonSwatch").Background = Theme.Frozen(button);
        }

        void ShowTab(string name)
        {
            tab = name;
            foreach (var page in new[] { "General", "Shortcuts", "Colors" })
            {
                Find<StackPanel>(page + "Panel").Visibility = page == name ? Visibility.Visible : Visibility.Collapsed;
                var button = Find<Button>(page + "Tab");
                if (page == name) button.SetResourceReference(Control.BackgroundProperty, "AccentStrongBrush");
                else button.ClearValue(Control.BackgroundProperty);
            }
            Relayout();
        }

        void AddShortcut()
        {
            Shortcuts.Entry entry;
            string error = null;
            if (shortcuts.Count >= Shortcuts.MaxShortcuts) error = "There is room for " + Shortcuts.MaxShortcuts + " shortcuts. Remove one first.";
            else if (!Shortcuts.TryMake(Find<TextBox>("NewIcon").Text, Find<TextBox>("NewKeys").Text, Find<TextBox>("NewHint").Text, out entry, out error))
                { }
            else
            {
                shortcuts.Add(entry);
                Shortcuts.Save(shortcuts);
                foreach (var box in new[] { "NewIcon", "NewKeys", "NewHint" }) Find<TextBox>(box).Clear();
                BuildShortcuts();
                Note("ShortcutError", null);
                Relayout();
                return;
            }
            Note("ShortcutError", error);
        }

        void SyncVolume()
        {
            var slider = Find<Slider>("VolumeSlider");
            int level;
            bool muted;
            bool ok = Volume.TryRead(out level, out muted);
            syncing = true;
            if (ok && !slider.IsMouseCaptureWithin) slider.Value = level;
            syncing = false;
            slider.IsEnabled = Find<Button>("MuteButton").IsEnabled = ok;
            Text("VolumeText", ok ? (muted ? "muted" : level + "%") : "--");
            Find<Button>("MuteButton").Content = muted ? "🔇" : level < 40 ? "🔉" : "🔊";
        }

        // Reads the brightness of the screen the widget is on, away from the UI thread.
        void SyncBrightness()
        {
            if (brightnessReading) return;
            brightnessReading = true;
            var screen = Brightness.MonitorOf(new WindowInteropHelper(Window).Handle);
            ThreadPool.QueueUserWorkItem(state =>
            {
                int level;
                bool ok = Brightness.Read(screen, out level);
                Window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    brightnessReading = false;
                    var slider = Find<Slider>("BrightnessSlider");
                    syncing = true;
                    if (ok) slider.Value = level;
                    syncing = false;
                    slider.IsEnabled = ok;
                    Text("BrightnessText", ok ? level + "%" : "--");
                    Note("BrightnessNote", ok ? null : "Brightness needs DDC/CI turned on in this monitor's own menu.");
                }));
            });
        }

        // Only the newest slider position is sent: a monitor takes a moment per change.
        void SetBrightness(int percent)
        {
            var screen = Brightness.MonitorOf(new WindowInteropHelper(Window).Handle);
            lock (brightnessLock)
            {
                brightnessWanted = percent;
                if (brightnessBusy) return;
                brightnessBusy = true;
            }
            ThreadPool.QueueUserWorkItem(state =>
            {
                while (true)
                {
                    int value;
                    lock (brightnessLock)
                    {
                        value = brightnessWanted;
                        brightnessWanted = -1;
                        if (value < 0) { brightnessBusy = false; return; }
                    }
                    Brightness.Write(screen, value);
                }
            });
        }

        void AddIconButton(string name, string glyph)
        {
            var button = new Button {
                Tag = name, Width = 36, Height = 32, Margin = new Thickness(0, 4, 4, 0), Padding = new Thickness(0),
                ToolTip = name == "ram" ? "RAM percentage only" : name,
                Content = name == "kid" ? new System.Windows.Shapes.Ellipse { Width = 24, Height = 24, Fill = logoBrush } :
                    glyph.Length == 0 ? (object)"%" : new TextBlock {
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

            ImageBrush picture = settings.IconStyle == "photo" ? photoBrush
                : settings.IconStyle == "kid" ? logoBrush : null;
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
            if (badge || (locked && picture != null)) shade.SetResourceReference(Border.BackgroundProperty, "ShadeBrush");
            else shade.Background = Brushes.Transparent;
            Find<TextBlock>("IconTop").Visibility = badge ? Visibility.Collapsed : Visibility.Visible;
            Find<TextBlock>("IconValue").FontSize = badge ? 11 : 16;
            glyph.Margin = new Thickness(0, 0, 0, settings.RamOnIcon ? 10 : 0);

            foreach (Button button in Find<WrapPanel>("IconList").Children)
                button.SetResourceReference(Control.BackgroundProperty, (string)button.Tag == settings.IconStyle ? "AccentStrongBrush" : "ButtonBrush");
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

            tray = new Forms.NotifyIcon { Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location), Text = "MonitorOnScreen", Visible = true };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open", null, (s, e) => { keepMinimized = false; Expand(); });
            tray.DoubleClick += (s, e) => { keepMinimized = false; Expand(); };
            menu.Items.Add("Lock keyboard", null, (s, e) => Lock());
            menu.Items.Add("Unlock keyboard", null, (s, e) => Unlock());
            menu.Items.Add("Bring widget back to corner", null, (s, e) => ResetPosition());
            menu.Items.Add("Exit", null, (s, e) => Window.Close());
            tray.ContextMenuStrip = menu;

            // Sensors are read off the UI thread so the keyboard hook always answers quickly.
            var reader = new Thread(() =>
            {
                var sensors = new Sensors();
                var signals = new WaitHandle[] { stop, wake };
                int which;
                do
                {
                    // With only the small icon showing, just memory is read, and less often.
                    var reading = sensors.Read(details);
                    Window.Dispatcher.BeginInvoke(new Action(() => Show(reading)));
                    which = WaitHandle.WaitAny(signals, details ? 1500 : 4000);
                }
                while (which != 0);
            });
            reader.IsBackground = true;
            reader.Start();
        }

        void Drag(object sender, MouseButtonEventArgs e)
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            for (var node = e.OriginalSource as DependencyObject; node != null; node = (node is Visual ? VisualTreeHelper.GetParent(node) : null))
                if (node is Slider || node is TextBoxBase || node is ScrollBar) return;   // these must not move the window
            bool onGrip = false;
            for (var node = e.OriginalSource as DependencyObject; node != null; node = (node is Visual ? VisualTreeHelper.GetParent(node) : null))
                if (node == Find<Border>("MoveGrip")) onGrip = true;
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
            else if (!onGrip && (!expanded || closing))
            {
                keepMinimized = false;   // a click on the icon opens it again
                Expand();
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
            FinishCollapse();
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
            var panel = Find<Border>("Panel");
            if (expanded)
            {
                if (closing) { closing = false; Animate(panel, true, null); }
                return;
            }
            expanded = true;
            var area = WorkAreaAt(anchor);
            alignRight = anchor.X + IconSize / 2 > area.Left + area.Width / 2;
            alignBottom = anchor.Y + IconSize / 2 > area.Top + area.Height / 2;
            Find<Border>("Icon").Visibility = Visibility.Collapsed;
            panel.Visibility = Visibility.Visible;
            panel.Opacity = 0;       // nothing is drawn until the animation starts
            Resize();
            ApplyOpacity();
            Animate(panel, true, null);
            UpdateDetails();
            SyncVolume();
            SyncBrightness();
        }

        // Full sensor readings are only taken while the statistics page is showing.
        void UpdateDetails()
        {
            bool want = expanded && !settingsOpen;
            if (want == details) return;
            details = want;
            if (want) wake.Set();
        }

        // Grows or shrinks an element out of the corner where the icon sits.
        void Animate(FrameworkElement element, bool show, Action done)
        {
            int mine = ++animation;
            var scale = element.RenderTransform as ScaleTransform;
            if (scale == null || scale.IsFrozen) element.RenderTransform = scale = new ScaleTransform(1, 1);
            element.RenderTransformOrigin = new Point(alignRight ? 1 : 0, alignBottom ? 1 : 0);

            var time = TimeSpan.FromMilliseconds(show ? OpenMilliseconds : CloseMilliseconds);
            var ease = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn };
            var fade = new DoubleAnimation(show ? 0 : 1, show ? 1 : 0, time) { EasingFunction = ease };
            var grow = new DoubleAnimation(show ? 0.82 : 1, show ? 1 : 0.82, time) { EasingFunction = ease };
            fade.Completed += (s, e) => { if (mine == animation && done != null) done(); };

            element.Opacity = show ? 1 : 0;   // the value that stays after the animation
            fade.FillBehavior = grow.FillBehavior = FillBehavior.Stop;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            element.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        void Resize()
        {
            var panel = Find<Border>("Panel");
            var area = WorkAreaAt(anchor);
            // Taller content than the screen scrolls inside the panel (26 = its padding and border).
            Find<ScrollViewer>("PanelScroll").MaxHeight = Math.Max(240, area.Height - 26);
            panel.Measure(new Size(PanelWidth, double.PositiveInfinity));
            double height = panel.DesiredSize.Height;
            double left = alignRight ? anchor.X + IconSize - PanelWidth : anchor.X;
            double top = alignBottom ? anchor.Y + IconSize - height : anchor.Y;
            Window.Left = Math.Max(area.Left, Math.Min(left, area.Right - PanelWidth));
            Window.Top = Math.Max(area.Top, Math.Min(top, area.Bottom - height));
            Window.Width = PanelWidth;
            Window.Height = height;
        }

        public void Collapse()
        {
            if (!expanded || closing) return;
            closing = true;
            Animate(Find<Border>("Panel"), false, FinishCollapse);
        }

        // Stays small even while the pointer is still on top of it.
        public void Minimize()
        {
            keepMinimized = true;
            Collapse();
        }

        void FinishCollapse()
        {
            if (!expanded) return;
            expanded = closing = false;
            ShowSettings(false);
            UpdateDetails();
            settings.Save();
            var icon = Find<Border>("Icon");
            Find<Border>("Panel").Visibility = Visibility.Collapsed;
            icon.Visibility = Visibility.Visible;
            Window.Width = IconSize;
            Window.Height = IconSize;
            Window.Left = anchor.X;
            Window.Top = anchor.Y;
            ApplyOpacity();
            if (keepMinimized && !PointerOver(new Rect(anchor.X, anchor.Y, IconSize, IconSize))) keepMinimized = false;
            Animate(icon, true, null);
        }

        bool PointerOver(Rect area)
        {
            var source = PresentationSource.FromVisual(Window);
            if (source == null) return false;
            var pixel = Forms.Cursor.Position;
            return area.Contains(source.CompositionTarget.TransformFromDevice.Transform(new Point(pixel.X, pixel.Y)));
        }

        // Opens the settings on one of its pages: "General", "Shortcuts" or "Colors".
        public void ShowPage(string name)
        {
            tab = name;
            ShowSettings(true);
        }

        public void ShowSettings(bool show)
        {
            settingsOpen = show;
            Find<StackPanel>("SettingsPanel").Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            Find<StackPanel>("Stats").Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            Find<StackPanel>("Quick").Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            // Text boxes need the keyboard focus, so the settings pages may take it; the main page may not.
            var handle = new WindowInteropHelper(Window).Handle;
            if (handle != IntPtr.Zero) WindowStyles.NeverActivate(handle, !show);
            UpdateDetails();
            if (show) ShowTab(tab);
            else
            {
                Relayout();
                settings.Save();
            }
        }

        void ApplyOpacity()
        {
            // The settings page shows the chosen transparency live, so the slider has a visible effect.
            Window.Opacity = expanded && settings.SolidOnHover && !settingsOpen ? 1.0 : settings.Opacity;
        }

        void LabelSettings()
        {
            Text("OpacityText", (settings.Opacity * 100).ToString("0") + "% visible");
            Text("PictureSizeText", "Picture size: " + KeyPops.SizeNames[settings.PictureSize]);
            Text("MinutesText", "Unlock automatically after " + settings.LockMinutes + " minutes");
        }

        void Lock()
        {
            if (settings.KeyPictures) KeyPops.Warm();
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
            pops.CloseAll();
            hold.Stop();
            UpdateLock();
        }

        static readonly Brush LockedButton = Brush("#C4502F"), LockedEdge = Brush("#FF7A45");

        // Runs every second while locked, so the countdown text is all it touches then. The colours,
        // the icon and the note change only when the lock turns on or off.
        void UpdateLock()
        {
            bool locked = keyboard.Locked;
            var button = Find<Button>("LockButton");
            if (locked)
            {
                var left = keyboard.Remaining;
                string time = ((int)left.TotalMinutes) + ":" + left.Seconds.ToString("00");
                SetContent(button, "Hold 2 seconds to unlock  (" + time + ")");
                Text("IconValue", time);
            }
            else SetContent(button, "\U0001F512  Child lock keyboard for " + settings.LockMinutes + " min");

            if (locked == lockShown) return;
            lockShown = locked;
            var note = Find<TextBlock>("LockNote");
            var icon = Find<Border>("Icon");
            if (locked)
            {
                button.Background = LockedButton;
                note.Text = "Keyboard is locked. The mouse still works. Ctrl+Alt+U also unlocks.";
                Text("IconTop", "LOCKED");
                icon.BorderBrush = LockedEdge;
            }
            else
            {
                button.SetResourceReference(Control.BackgroundProperty, "AccentStrongBrush");
                Text("IconTop", "RAM");
                Text("IconValue", double.IsNaN(ramPercent) ? "--" : ramPercent.ToString("0") + "%");
                icon.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            }
            UpdateIcon();
            var visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            if (note.Visibility != visibility)
            {
                note.Visibility = visibility;
                Relayout();
            }
        }

        static SolidColorBrush Brush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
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
            if (r.Lite) return;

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
