using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MonitorOnScreen
{
    // One picture per key, for the child lock: A is an apple, B a ball, and so on.
    static class KeyPictures
    {
        public struct Picture
        {
            public string Emoji, Caption;
        }

        static readonly string[] Letters = {
            "\U0001F34E", "\u26BD", "\U0001F431", "\U0001F436", "\U0001F418", "\U0001F41F", "\U0001F347", "\U0001F3E0", "\U0001F366",
            "\U0001F9C3", "\U0001FA81", "\U0001F981", "\U0001F319", "\U0001F95C", "\U0001F419", "\U0001F355", "\U0001F451", "\U0001F680",
            "\U0001F31E", "\U0001F333", "\u2614", "\U0001F3BB", "\U0001F433", "\U0001F3B9", "\U0001FA80", "\U0001F993" };

        static readonly string[] Digits = {
            "\U0001F369", "\u2B50", "\U0001F986", "\U0001F388", "\U0001F340", "\u270B", "\U0001F41E", "\U0001F308", "\U0001F3B1", "\U0001F438" };

        // Everything else (space, arrows, function keys, punctuation) draws from this pool.
        static readonly string[] Others = {
            "\U0001F984", "\U0001F95D", "\U0001F42C", "\U0001F36A", "\U0001F43C", "\U0001F353", "\U0001F422", "\U0001F981", "\U0001F98B",
            "\U0001F9F8", "\U0001F3A8", "\U0001F680", "\U0001F40C", "\U0001F36D", "\U0001F43B", "\U0001F34C", "\U0001F430", "\U0001F427" };

        static readonly Random Dice = new Random();

        public static Picture For(int key)
        {
            if (key >= 0x41 && key <= 0x5A) return new Picture { Emoji = Letters[key - 0x41], Caption = ((char)key).ToString() };
            if (key >= 0x30 && key <= 0x39) return new Picture { Emoji = Digits[key - 0x30], Caption = ((char)key).ToString() };
            if (key >= 0x60 && key <= 0x69) return new Picture { Emoji = Digits[key - 0x60], Caption = ((char)(key - 0x30)).ToString() };
            if (key == 0x20) return new Picture { Emoji = "\U0001F308", Caption = "" };
            if (key == 0x0D) return new Picture { Emoji = "\U0001F389", Caption = "" };
            return new Picture { Emoji = Others[Dice.Next(Others.Length)], Caption = "" };
        }
    }

    // Small click-through pictures that pop up in random places and fade away.
    class KeyPops
    {
        const int MaxVisible = 12;
        const int LifeMilliseconds = 1800;
        const int MinGapMilliseconds = 60;

        // Average picture height in device-independent pixels for each size step; each picture varies by about a fifth.
        public static readonly string[] SizeNames = { "Small", "Medium", "Large", "XL", "XXL", "XXXL" };
        public static readonly int[] SizePixels = { 40, 72, 110, 160, 230, 320 };
        public const int DefaultSize = 1;

        public int SizeStep = DefaultSize;

        readonly Random dice = new Random();
        readonly List<Window> live = new List<Window>();
        int lastTick;

        public static FrameworkElement Build(KeyPictures.Picture picture, double size, Color tint)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            var art = EmojiArt.Get(picture.Emoji);
            if (art != null)
                stack.Children.Add(new Image { Source = art, Width = size * 1.1, Height = size * 1.1, Stretch = Stretch.Uniform });
            else
                stack.Children.Add(new TextBlock
                {
                    Text = picture.Emoji,
                    FontFamily = new FontFamily("Segoe UI Emoji"),
                    FontSize = size,
                    Foreground = new SolidColorBrush(tint),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            if (picture.Caption.Length > 0)
                stack.Children.Add(new TextBlock
                {
                    Text = picture.Caption,
                    FontSize = size * 0.34,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White,
                    HorizontalAlignment = HorizontalAlignment.Center
                });
            return stack;
        }

        // Called on the interface thread.
        public void Show(int key) { Show(key, false); }

        void Show(int key, bool preview)
        {
            int now = Environment.TickCount;
            if (!preview && now - lastTick < MinGapMilliseconds) return;
            lastTick = now;
            Shown++;

            while (live.Count >= MaxVisible) { live[0].Close(); live.RemoveAt(0); }

            double size = SizePixels[Math.Max(0, Math.Min(SizePixels.Length - 1, SizeStep))] * (0.8 + dice.NextDouble() * 0.4);
            var area = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                ShowInTaskbar = false,
                ShowActivated = false,
                Topmost = true,
                IsHitTestVisible = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                Left = area.Left + dice.NextDouble() * Math.Max(0, area.Width - size * 1.6),
                Top = area.Top + dice.NextDouble() * Math.Max(0, area.Height - size * 1.9),
                Content = Build(KeyPictures.For(key), size, Color.FromRgb(255, 255, 255))
            };
            var root = (FrameworkElement)window.Content;
            var scale = new ScaleTransform(0.2, 0.2);
            root.RenderTransform = scale;
            root.RenderTransformOrigin = new Point(0.5, 0.5);

            window.SourceInitialized += (s, e) => WindowStyles.ClickThrough(new System.Windows.Interop.WindowInteropHelper(window).Handle);
            live.Add(window);
            window.Closed += (s, e) => live.Remove(window);
            window.Show();

            var grow = new System.Windows.Media.Animation.DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(260))
            {
                EasingFunction = new System.Windows.Media.Animation.BackEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut, Amplitude = 0.6 }
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            var fade = new System.Windows.Media.Animation.DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(500))
            {
                BeginTime = TimeSpan.FromMilliseconds(LifeMilliseconds - 500)
            };
            fade.Completed += (s, e) => window.Close();
            root.BeginAnimation(UIElement.OpacityProperty, fade);
        }

        // Reads the emoji font in the background when the lock starts, so the first key press is not slow.
        public static void Warm()
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                for (int k = 0x41; k <= 0x5A; k++) EmojiArt.Get(KeyPictures.For(k).Emoji);
                for (int k = 0x30; k <= 0x39; k++) EmojiArt.Get(KeyPictures.For(k).Emoji);
            });
        }

        // One sample picture, so the size slider shows what it means.
        public void Preview() { Show(0x41, true); }

        public int Visible { get { return live.Count; } }
        public int Shown { get; private set; }   // how many pictures have popped up so far

        public void CloseAll()
        {
            foreach (var window in live.ToArray()) window.Close();
            live.Clear();
        }
    }
}
