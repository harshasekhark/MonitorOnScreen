using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MonitorOnScreen
{
    static class IconArt
    {
        // Built-in icons come from the Segoe MDL2 Assets font that is part of Windows.
        public static readonly Dictionary<string, string> Choices = new Dictionary<string, string>
        {
            { "kid", "" },     // the app logo
            { "ram", "" },
            { "computer", "\uE7F4" },
            { "laptop", "\uE7F8" },
            { "chip", "\uE950" },
            { "speed", "\uEC4A" },
            { "game", "\uE7FC" },
            { "heart", "\uEB52" },
            { "star", "\uE735" },
            { "home", "\uE80F" },
            { "lightning", "\uE945" },
            { "globe", "\uE774" },
            { "music", "\uE8D6" },
            { "camera", "\uE722" },
            { "lock", "\uE72E" },
            { "smile", "\uE76E" },
            { "shield", "\uEA18" }
        };

        public static ImageBrush Logo()
        {
            var image = new BitmapImage();
            using (var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
            }
            return new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        }

        // Keeps a small copy, so the icon still works if the original file is moved or deleted.
        public static void SavePhoto(string source, string target)
        {
            var image = new BitmapImage();
            using (var file = File.OpenRead(source))
            {
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 256;
                image.StreamSource = file;
                image.EndInit();
            }
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using (var file = File.Create(target)) png.Save(file);
        }

        // Returns null when there is no usable photo; the icon then falls back to the numbers.
        public static ImageBrush LoadPhoto(string path)
        {
            try
            {
                var image = new BitmapImage();
                using (var file = File.OpenRead(path))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = file;
                    image.EndInit();
                }
                return new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (FileFormatException) { return null; }   // damaged picture
        }
    }
}
