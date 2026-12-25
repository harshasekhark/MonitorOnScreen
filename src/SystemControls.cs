using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace MonitorOnScreen
{
    // Master volume of the default speakers, through the Windows Core Audio API.
    static class Volume
    {
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int flow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            int Activate(ref Guid id, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object endpoint);
        }

        // Only the methods up to GetMute are declared; the order must match the Windows header.
        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            int RegisterControlChangeNotify(IntPtr notify);
            int UnregisterControlChangeNotify(IntPtr notify);
            int GetChannelCount(out uint count);
            int SetMasterVolumeLevel(float decibels, ref Guid context);
            int SetMasterVolumeLevelScalar(float level, ref Guid context);
            int GetMasterVolumeLevel(out float decibels);
            int GetMasterVolumeLevelScalar(out float level);
            int SetChannelVolumeLevel(uint channel, float decibels, ref Guid context);
            int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
            int GetChannelVolumeLevel(uint channel, out float decibels);
            int GetChannelVolumeLevelScalar(uint channel, out float level);
            int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        static IAudioEndpointVolume Open()
        {
            var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type);
            IMMDevice device;
            // 0 = speakers (render), 1 = multimedia role
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null) return null;
            var id = typeof(IAudioEndpointVolume).GUID;
            object endpoint;
            if (device.Activate(ref id, 23 /* all contexts */, IntPtr.Zero, out endpoint) != 0) return null;
            return (IAudioEndpointVolume)endpoint;
        }

        static bool Use(Func<IAudioEndpointVolume, bool> work)
        {
            try
            {
                var volume = Open();
                if (volume == null) return false;
                try { return work(volume); }
                finally { Marshal.ReleaseComObject(volume); }
            }
            catch (COMException) { return false; }
            catch (InvalidCastException) { return false; }
        }

        public static bool TryRead(out int percent, out bool muted)
        {
            int level = 0;
            bool mute = false;
            bool ok = Use(v =>
            {
                float scalar;
                if (v.GetMasterVolumeLevelScalar(out scalar) != 0 || v.GetMute(out mute) != 0) return false;
                level = (int)Math.Round(scalar * 100);
                return true;
            });
            percent = level;
            muted = mute;
            return ok;
        }

        // Raising or lowering the volume also unmutes, as the Windows volume keys do.
        public static bool Set(int percent)
        {
            return Use(v =>
            {
                var none = Guid.Empty;
                float scalar = Math.Max(0, Math.Min(100, percent)) / 100f;
                if (v.SetMasterVolumeLevelScalar(scalar, ref none) != 0) return false;
                return v.SetMute(false, ref none) == 0;
            });
        }

        public static bool SetMuted(bool muted)
        {
            return Use(v => { var none = Guid.Empty; return v.SetMute(muted, ref none) == 0; });
        }
    }

    // Brightness of an external monitor over its DDC/CI cable channel (the Windows monitor
    // configuration API). The monitor menu must have DDC/CI switched on. Built-in laptop
    // panels are not driven this way.
    static class Brightness
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)]
        struct PhysicalMonitor
        {
            public IntPtr Handle;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        }

        [DllImport("user32.dll")]
        static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
        [DllImport("dxva2.dll")]
        static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);
        [DllImport("dxva2.dll")]
        static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] monitors);
        [DllImport("dxva2.dll")]
        static extern bool GetMonitorBrightness(IntPtr monitor, out uint min, out uint current, out uint max);
        [DllImport("dxva2.dll")]
        static extern bool SetMonitorBrightness(IntPtr monitor, uint value);
        [DllImport("dxva2.dll")]
        static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] monitors);

        // The screen the window is on (or the nearest one).
        public static IntPtr MonitorOf(IntPtr window) { return MonitorFromWindow(window, 2 /* nearest */); }

        // Runs the work on each monitor behind a screen, then releases them. True when any one worked.
        static bool EachMonitor(IntPtr screen, Func<IntPtr, bool> work)
        {
            uint count;
            if (screen == IntPtr.Zero || !GetNumberOfPhysicalMonitorsFromHMONITOR(screen, out count) || count == 0) return false;
            var monitors = new PhysicalMonitor[count];
            if (!GetPhysicalMonitorsFromHMONITOR(screen, count, monitors)) return false;
            bool any = false;
            try { foreach (var m in monitors) any |= work(m.Handle); }
            finally { DestroyPhysicalMonitors(count, monitors); }
            return any;
        }

        public static bool Read(IntPtr screen, out int percent)
        {
            int result = 0;
            bool ok = EachMonitor(screen, handle =>
            {
                uint min, now, max;
                if (!GetMonitorBrightness(handle, out min, out now, out max) || max <= min) return false;
                result = (int)Math.Round(100.0 * (now - min) / (max - min));
                return true;
            });
            percent = result;
            return ok;
        }

        public static bool Write(IntPtr screen, int percent)
        {
            return EachMonitor(screen, handle =>
            {
                uint min, now, max;
                if (!GetMonitorBrightness(handle, out min, out now, out max) || max <= min) return false;
                return SetMonitorBrightness(handle, (uint)Math.Round(min + (max - min) * Math.Max(0, Math.Min(100, percent)) / 100.0));
            });
        }
    }

    // Key names people type ("Ctrl", "Win", "PgUp", "F5") and the Windows key codes behind them.
    static class KeyNames
    {
        static readonly string[] ModifierOrder = { "Ctrl", "Shift", "Alt", "Win" };
        static readonly Dictionary<string, ushort> ByName = new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<ushort, string> Canonical = new Dictionary<ushort, string>();

        static void Add(string name, ushort code, params string[] aliases)
        {
            ByName[name] = code;
            Canonical[code] = name;
            foreach (var alias in aliases) ByName[alias] = code;
        }

        static KeyNames()
        {
            Add("Ctrl", 0x11, "Control"); Add("Shift", 0x10); Add("Alt", 0x12, "Menu");
            Add("Win", 0x5B, "Windows", "Super", "Cmd");
            Add("Tab", 0x09); Add("Esc", 0x1B, "Escape"); Add("Enter", 0x0D, "Return"); Add("Space", 0x20, "Spacebar");
            Add("Backspace", 0x08); Add("Delete", 0x2E, "Del"); Add("Insert", 0x2D, "Ins");
            Add("Home", 0x24); Add("End", 0x23); Add("PgUp", 0x21, "PageUp"); Add("PgDn", 0x22, "PageDown");
            Add("Left", 0x25); Add("Up", 0x26); Add("Right", 0x27); Add("Down", 0x28);
            Add("PrintScreen", 0x2C, "PrtSc");
            Add("VolumeUp", 0xAF); Add("VolumeDown", 0xAE); Add("VolumeMute", 0xAD, "Mute");
            Add("PlayPause", 0xB3); Add("NextTrack", 0xB0); Add("PrevTrack", 0xB1);
            for (int i = 1; i <= 24; i++) Add("F" + i, (ushort)(0x6F + i));
            for (char c = 'A'; c <= 'Z'; c++) Add(c.ToString(), c);
            for (char c = '0'; c <= '9'; c++) Add(c.ToString(), c);
            Add(".", 0xBE, "Period"); Add(",", 0xBC, "Comma"); Add("-", 0xBD, "Minus");
            Add("=", 0xBB, "Equals", "Plus"); Add(";", 0xBA); Add("/", 0xBF, "Slash"); Add("`", 0xC0);
            Add("[", 0xDB); Add("\\", 0xDC); Add("]", 0xDD); Add("'", 0xDE);
        }

        static bool IsModifier(ushort code) { return code == 0x11 || code == 0x10 || code == 0x12 || code == 0x5B; }

        // "Win+Ctrl+Left" becomes the key codes in a fixed order: modifiers first, then the one other key.
        public static bool TryParse(string text, out ushort[] codes, out string error)
        {
            codes = null;
            error = null;
            if (string.IsNullOrWhiteSpace(text)) { error = "Type the keys, for example Ctrl+Alt+T."; return false; }
            var modifiers = new List<ushort>();
            var others = new List<ushort>();
            foreach (var raw in text.Split('+'))
            {
                var name = raw.Trim();
                ushort code;
                if (name.Length == 0) { error = "There is an extra + sign. For the plus key, write Plus."; return false; }
                if (!ByName.TryGetValue(name, out code)) { error = "Unknown key \"" + name + "\"."; return false; }
                if (modifiers.Contains(code) || others.Contains(code)) { error = name + " appears twice."; return false; }
                (IsModifier(code) ? modifiers : others).Add(code);
            }
            if (others.Count > 1) { error = "Only one key besides Ctrl, Shift, Alt and Win, like Ctrl+Shift+T."; return false; }
            modifiers.Sort((x, y) => Array.IndexOf(ModifierOrder, Canonical[x]).CompareTo(Array.IndexOf(ModifierOrder, Canonical[y])));
            modifiers.AddRange(others);
            codes = modifiers.ToArray();
            return true;
        }

        public static string Name(ushort[] codes)
        {
            var names = new string[codes.Length];
            for (int i = 0; i < codes.Length; i++) names[i] = Canonical[codes[i]];
            return string.Join("+", names);
        }

        // The same with arrows drawn as arrows, for button labels.
        public static string Label(ushort[] codes)
        {
            return Name(codes).Replace("Left", "\u2190").Replace("Right", "\u2192").Replace("Up", "\u2191").Replace("Down", "\u2193");
        }
    }

    // Keyboard shortcuts shown as buttons, and the way to send them to the window that was in use.
    static class Shortcuts
    {
        public class Entry
        {
            public string Glyph, Keys, Label, Description;   // Keys is the typed form, for example "Ctrl+Win+Left"
            public ushort[] Codes;
        }

        public const int MaxShortcuts = 24;

        // Pipes separate the fields of the saved file, so they cannot appear in the text.
        static string Clean(string text, int max)
        {
            text = (text ?? "").Replace("|", " ").Replace("\r", " ").Replace("\n", " ").Trim();
            return text.Length > max ? text.Substring(0, max) : text;
        }

        public static bool TryMake(string glyph, string keys, string description, out Entry entry, out string error)
        {
            entry = null;
            ushort[] codes;
            if (!KeyNames.TryParse(keys, out codes, out error)) return false;
            glyph = Clean(glyph, 4);
            entry = new Entry {
                Glyph = glyph.Length == 0 ? "\u2328" : glyph, Codes = codes, Keys = KeyNames.Name(codes),
                Label = KeyNames.Label(codes), Description = Clean(description, 60)
            };
            if (entry.Description.Length == 0) entry.Description = "Send " + entry.Label;
            return true;
        }

        // The first two are the small left and right arrows that move between virtual desktops.
        static readonly string[][] Built = {
            new[] { "\u25C0", "Ctrl+Win+Left", "Go to the desktop on the left" },
            new[] { "\u25B6", "Ctrl+Win+Right", "Go to the desktop on the right" },
            new[] { "\u21C4", "Alt+Tab", "Switch to the previous app" },
            new[] { "\u29C9", "Win+Tab", "Show all open windows and desktops" },
            new[] { "\u25E7", "Win+Left", "Snap the window to the left half" },
            new[] { "\u25E8", "Win+Right", "Snap the window to the right half" },
            new[] { "\U0001F5A5", "Win+D", "Show or hide the desktop" },
            new[] { "\u2702", "Win+Shift+S", "Capture part of the screen" },
            new[] { "\U0001F4CB", "Win+V", "Clipboard history" },
            new[] { "\U0001F4CA", "Ctrl+Shift+Esc", "Open Task Manager" },
            new[] { "\U0001F50D", "Win+S", "Search Windows" },
            new[] { "\U0001F600", "Win+.", "Emoji and symbols" }
        };

        public static List<Entry> Defaults()
        {
            var list = new List<Entry>();
            foreach (var row in Built)
            {
                Entry entry;
                string error;
                if (TryMake(row[0], row[1], row[2], out entry, out error)) list.Add(entry);
            }
            return list;
        }

        static string FilePath { get { return Path.Combine(Settings.Folder, "shortcuts.txt"); } }

        // No file means the built-in list. A file replaces it, so users can remove built-in buttons too.
        public static List<Entry> Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return Defaults();
                var list = new List<Entry>();
                foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                {
                    if (line.Trim().Length == 0 || line.TrimStart().StartsWith("#")) continue;
                    var parts = line.Split(new[] { '|' }, 3);
                    if (parts.Length < 2) continue;
                    Entry entry;
                    string error;
                    if (TryMake(parts[0], parts[1], parts.Length > 2 ? parts[2] : "", out entry, out error)) list.Add(entry);
                    if (list.Count == MaxShortcuts) break;
                }
                return list;
            }
            catch (IOException) { return Defaults(); }
            catch (UnauthorizedAccessException) { return Defaults(); }
        }

        public static void Save(List<Entry> list)
        {
            try
            {
                Directory.CreateDirectory(Settings.Folder);
                var lines = new List<string> { "# icon | keys | hint   (one shortcut per line)" };
                foreach (var e in list) lines.Add(e.Glyph + " | " + e.Keys + " | " + e.Description);
                File.WriteAllLines(FilePath, lines.ToArray(), new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static void RestoreDefaults()
        {
            try { File.Delete(FilePath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MouseInput { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct KeyInput { public ushort Key, Scan; public uint Flags, Time; public IntPtr Extra; }
        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion { [FieldOffset(0)] public MouseInput Mouse; [FieldOffset(0)] public KeyInput Key; }
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public uint Type; public InputUnion Union; }

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint count, Input[] inputs, int size);

        public static int InputSize { get { return Marshal.SizeOf(typeof(Input)); } }

        // Page and cursor keys, Insert, Delete and the Windows key are "extended" keys.
        public static bool IsExtended(ushort key) { return (key >= 0x21 && key <= 0x28) || key == 0x2D || key == 0x2E || key == 0x5B; }

        // All keys go down in order and come up in reverse, in one call so nothing can slip between them.
        public static bool Send(ushort[] keys)
        {
            var inputs = new Input[keys.Length * 2];
            for (int i = 0; i < keys.Length; i++)
            {
                inputs[i] = Key(keys[i], false);
                inputs[inputs.Length - 1 - i] = Key(keys[i], true);
            }
            return SendInput((uint)inputs.Length, inputs, InputSize) == inputs.Length;
        }

        static Input Key(ushort key, bool up)
        {
            var input = new Input { Type = 1 /* keyboard */ };
            input.Union.Key = new KeyInput { Key = key, Flags = (IsExtended(key) ? 1u : 0u) | (up ? 2u : 0u) };
            return input;
        }
    }

    static class WindowStyles
    {
        [DllImport("user32.dll")]
        static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")]
        static extern int SetWindowLong(IntPtr window, int index, int value);

        // With this on, clicking the widget does not take the keyboard focus from the app being worked in,
        // so a shortcut button acts on that app and not on the widget. The settings pages turn it off,
        // because typing in a text box needs the focus.
        public static void NeverActivate(IntPtr window, bool on)
        {
            const int ExStyle = -20, NoActivate = 0x08000000;
            int style = GetWindowLong(window, ExStyle);
            SetWindowLong(window, ExStyle, on ? style | NoActivate : style & ~NoActivate);
        }

        // Mouse clicks go straight through to whatever is underneath, and the window stays out of Alt+Tab.
        public static void ClickThrough(IntPtr window)
        {
            const int ExStyle = -20, Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
            SetWindowLong(window, ExStyle, GetWindowLong(window, ExStyle) | Transparent | ToolWindow | NoActivate);
        }
    }
}
