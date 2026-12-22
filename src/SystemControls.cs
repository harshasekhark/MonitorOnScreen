using System;
using System.Runtime.InteropServices;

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

    // Sends keyboard shortcuts to the window that was in use, as if they were typed.
    static class Shortcuts
    {
        public class Entry
        {
            public string Glyph, Label, Description;
            public ushort[] Keys;
        }

        const ushort Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Win = 0x5B, Tab = 0x09, Esc = 0x1B;
        const ushort Left = 0x25, Right = 0x27, D = 0x44, S = 0x53, V = 0x56, Period = 0xBE;

        static Entry E(string glyph, string label, string description, params ushort[] keys)
        {
            return new Entry { Glyph = glyph, Label = label, Description = description, Keys = keys };
        }

        // The first two are the small left and right arrows that move between virtual desktops.
        public static readonly Entry[] All = {
            E("◀", "Ctrl+Win+←", "Go to the desktop on the left", Ctrl, Win, Left),
            E("▶", "Ctrl+Win+→", "Go to the desktop on the right", Ctrl, Win, Right),
            E("⇄", "Alt+Tab", "Switch to the previous app", Alt, Tab),
            E("⧉", "Win+Tab", "Show all open windows and desktops", Win, Tab),
            E("◧", "Win+←", "Snap the window to the left half", Win, Left),
            E("◨", "Win+→", "Snap the window to the right half", Win, Right),
            E("🖥", "Win+D", "Show or hide the desktop", Win, D),
            E("✂", "Win+Shift+S", "Capture part of the screen", Win, Shift, S),
            E("📋", "Win+V", "Clipboard history", Win, V),
            E("📊", "Ctrl+Shift+Esc", "Open Task Manager", Ctrl, Shift, Esc),
            E("🔍", "Win+S", "Search Windows", Win, S),
            E("😀", "Win+.", "Emoji and symbols", Win, Period)
        };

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

        // Arrow keys and the Windows key are "extended" keys.
        public static bool IsExtended(ushort key) { return (key >= 0x25 && key <= 0x28) || key == Win; }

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

        // Clicking the widget then does not take the keyboard focus from the app being worked in,
        // so a shortcut button acts on that app and not on the widget.
        public static void NeverActivate(IntPtr window)
        {
            const int ExStyle = -20, NoActivate = 0x08000000;
            SetWindowLong(window, ExStyle, GetWindowLong(window, ExStyle) | NoActivate);
        }
    }
}
