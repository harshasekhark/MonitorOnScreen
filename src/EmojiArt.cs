using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;

namespace MonitorOnScreen
{
    // WPF draws emoji in one flat color. Windows' own emoji font keeps each picture as stacked colored
    // layers (the COLR and CPAL tables, OpenType specification), so this reads those layers and draws
    // them one on top of the other. If anything is missing, the caller falls back to the flat glyph.
    static class EmojiArt
    {
        static readonly object Gate = new object();
        static readonly Dictionary<string, DrawingImage> Cache = new Dictionary<string, DrawingImage>();
        static GlyphTypeface face;
        static string path;
        static Dictionary<ushort, int[]> bases;   // glyph -> first layer, layer count
        static long layersAt, colorsAt;
        static bool failed;

        static ushort U16(byte[] b, int at) { return (ushort)((b[at] << 8) | b[at + 1]); }
        static uint U32(byte[] b, int at) { return (uint)((b[at] << 24) | (b[at + 1] << 16) | (b[at + 2] << 8) | b[at + 3]); }

        static byte[] Read(FileStream file, long at, int count)
        {
            var bytes = new byte[count];
            file.Seek(at, SeekOrigin.Begin);
            int done = 0;
            while (done < count)
            {
                int n = file.Read(bytes, done, count - done);
                if (n <= 0) throw new EndOfStreamException();
                done += n;
            }
            return bytes;
        }

        static bool Open()
        {
            if (face != null) return true;
            if (failed) return false;
            try
            {
                path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "seguiemj.ttf");
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var head = Read(file, 0, 12);
                    int tables = U16(head, 4);
                    var directory = Read(file, 12, tables * 16);
                    long colr = -1, cpal = -1;
                    for (int i = 0; i < tables; i++)
                    {
                        string tag = "" + (char)directory[i * 16] + (char)directory[i * 16 + 1] + (char)directory[i * 16 + 2] + (char)directory[i * 16 + 3];
                        if (tag == "COLR") colr = U32(directory, i * 16 + 8);
                        if (tag == "CPAL") cpal = U32(directory, i * 16 + 8);
                    }
                    if (colr < 0 || cpal < 0) throw new InvalidDataException();

                    var colrHead = Read(file, colr, 14);
                    int baseCount = U16(colrHead, 2);
                    var records = Read(file, colr + U32(colrHead, 4), baseCount * 6);
                    bases = new Dictionary<ushort, int[]>(baseCount);
                    for (int i = 0; i < baseCount; i++)
                        bases[U16(records, i * 6)] = new[] { (int)U16(records, i * 6 + 2), (int)U16(records, i * 6 + 4) };
                    layersAt = colr + U32(colrHead, 8);

                    var cpalHead = Read(file, cpal, 14);
                    colorsAt = cpal + U32(cpalHead, 8);   // the first palette starts at the first record
                }
                face = new GlyphTypeface(new Uri(path));
                return true;
            }
            catch (Exception)
            {
                failed = true;
                return false;
            }
        }

        // The colored picture for one emoji (a single code point), or null if it cannot be drawn in color.
        public static DrawingImage Get(string emoji)
        {
            lock (Gate)
            {
                DrawingImage image;
                if (Cache.TryGetValue(emoji, out image)) return image;
                try { image = Open() ? Make(emoji) : null; }
                catch (Exception) { image = null; }
                Cache[emoji] = image;
                return image;
            }
        }

        static DrawingImage Make(string emoji)
        {
            int code = char.ConvertToUtf32(emoji, 0);
            ushort glyph;
            int[] layers;
            if (!face.CharacterToGlyphMap.TryGetValue(code, out glyph) || !bases.TryGetValue(glyph, out layers)) return null;

            const double Em = 100;
            double baseline = face.Baseline * Em;
            var group = new DrawingGroup();
            // An invisible box the size of the character cell, so every emoji scales the same way.
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null,
                new RectangleGeometry(new Rect(0, 0, face.AdvanceWidths[glyph] * Em, face.Height * Em))));

            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var layerBytes = Read(file, layersAt + layers[0] * 4L, layers[1] * 4);
                for (int i = 0; i < layers[1]; i++)
                {
                    ushort layerGlyph = U16(layerBytes, i * 4);
                    int paletteEntry = U16(layerBytes, i * 4 + 2);
                    Brush paint = Brushes.Black;
                    if (paletteEntry != 0xFFFF)
                    {
                        var c = Read(file, colorsAt + paletteEntry * 4L, 4);   // blue, green, red, alpha
                        paint = new SolidColorBrush(Color.FromArgb(c[3], c[2], c[1], c[0]));
                        paint.Freeze();
                    }
                    var run = new GlyphRun(face, 0, false, Em, new[] { layerGlyph }, new Point(0, baseline), new[] { face.AdvanceWidths[layerGlyph] * Em },
                                           null, null, null, null, null, null);
                    var shape = run.BuildGeometry();
                    shape.Freeze();
                    group.Children.Add(new GeometryDrawing(paint, null, shape));
                }
            }
            group.Freeze();
            var picture = new DrawingImage(group);
            picture.Freeze();
            return picture;
        }
    }
}
