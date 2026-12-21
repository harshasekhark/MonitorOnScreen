using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MonitorOnScreen
{
    // Blocks key presses with a low-level keyboard hook. The hook exists only while locked and
    // Windows removes it if this process ends, so the keyboard can never stay locked after exit.
    class KeyboardLock : IDisposable
    {
        delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
        [DllImport("user32.dll")]
        static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")]
        static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();

        readonly HookProc proc;
        IntPtr hook;
        ulong deadline;
        bool ctrl, alt;

        public event Action EmergencyUnlock;

        public KeyboardLock() { proc = Callback; }

        public bool Locked { get { return hook != IntPtr.Zero; } }

        public TimeSpan Remaining
        {
            get
            {
                ulong now = GetTickCount64();
                return Locked && deadline > now ? TimeSpan.FromMilliseconds(deadline - now) : TimeSpan.Zero;
            }
        }

        public void Lock(int minutes)
        {
            deadline = GetTickCount64() + (ulong)minutes * 60000UL;
            if (Locked) return;
            ctrl = alt = false;
            using (var module = Process.GetCurrentProcess().MainModule)
                hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, proc, GetModuleHandle(module.ModuleName), 0);
            if (hook == IntPtr.Zero) throw new Win32Exception();
        }

        public void Unlock()
        {
            if (!Locked) return;
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }

        // Returns true when the key event must be swallowed. Key releases always pass through,
        // so a key held at the moment of locking cannot get stuck down.
        public static bool ShouldBlock(bool isKeyDown) { return isKeyDown; }

        public static bool IsUnlockCombo(int key, bool ctrlDown, bool altDown)
        {
            return ctrlDown && altDown && key == 0x55; // Ctrl+Alt+U
        }

        IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0) return CallNextHookEx(hook, code, wParam, lParam);
            int message = wParam.ToInt32();
            int key = Marshal.ReadInt32(lParam);
            bool down = message == 0x100 || message == 0x104;

            if (key == 0xA2 || key == 0xA3) ctrl = down;
            if (key == 0xA4 || key == 0xA5) alt = down;

            if (down && IsUnlockCombo(key, ctrl, alt))
            {
                var handler = EmergencyUnlock;
                if (handler != null) handler();
                return (IntPtr)1;
            }
            return ShouldBlock(down) ? (IntPtr)1 : CallNextHookEx(hook, code, wParam, lParam);
        }

        public void Dispose() { Unlock(); }
    }
}
