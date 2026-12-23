using System;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace MonitorOnScreen
{
    // The three colours a user can change, and the colours worked out from them.
    static class Theme
    {
        public const string DefaultAccent = "#4F8DF7", DefaultPanel = "#1B202B", DefaultButton = "#2F3848";

        public class Preset
        {
            public string Name, Accent, Panel, Button;
        }

        public static readonly Preset[] Presets = {
            new Preset { Name = "Midnight", Accent = DefaultAccent, Panel = DefaultPanel, Button = DefaultButton },
            new Preset { Name = "Forest", Accent = "#3FB27F", Panel = "#14221C", Button = "#243A30" },
            new Preset { Name = "Violet", Accent = "#A371F7", Panel = "#1E1A2B", Button = "#342D48" },
            new Preset { Name = "Sunset", Accent = "#FF8A3D", Panel = "#241A14", Button = "#3D2D22" },
            new Preset { Name = "Rose", Accent = "#F0588C", Panel = "#261820", Button = "#40283A" },
            new Preset { Name = "Graphite", Accent = "#8B98AD", Panel = "#101216", Button = "#242933" },
            new Preset { Name = "Daylight", Accent = "#2F6FE4", Panel = "#F3F5F9", Button = "#DCE2EC" }
        };

        static readonly Regex HexColor = new Regex("^#?[0-9A-Fa-f]{6}$");

        // "4f8df7" or "#4F8DF7" become "#4F8DF7"; anything else is null.
        public static string Normalize(string text)
        {
            if (text == null) return null;
            text = text.Trim();
            if (!HexColor.IsMatch(text)) return null;
            return "#" + text.TrimStart('#').ToUpperInvariant();
        }

        public static bool TryParse(string text, out Color color)
        {
            color = Colors.Black;
            var hex = Normalize(text);
            if (hex == null) return false;
            color = Color.FromRgb(
                byte.Parse(hex.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(hex.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                byte.Parse(hex.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            return true;
        }

        // t = 0 gives a, t = 1 gives b.
        public static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)Math.Round(a.R + (b.R - a.R) * t),
                                 (byte)Math.Round(a.G + (b.G - a.G) * t),
                                 (byte)Math.Round(a.B + (b.B - a.B) * t));
        }

        // Perceived brightness from 0 (black) to 1 (white).
        public static double Brightness(Color c) { return (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0; }

        // Dark text on a light colour, light text on a dark one.
        public static Color TextOn(Color background)
        {
            return Brightness(background) > 0.6 ? Color.FromRgb(0x1B, 0x20, 0x2B) : Color.FromRgb(0xE8, 0xEC, 0xF2);
        }

        // Frozen brushes are cheaper to draw and can be shared without copying.
        public static SolidColorBrush Frozen(Color color, byte alpha = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }
    }
}
