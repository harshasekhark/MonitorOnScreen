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
        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        readonly HookProc proc;
        IntPtr hook;
        ulong deadline;
        bool ctrl, alt;
        readonly bool[] heldAtLock = new bool[256];   // keys already down when the lock began

        public event Action EmergencyUnlock;
        // Raised from the hook for each fresh key press (not for auto-repeat) with the virtual key code.
        // Handlers must return quickly: the hook runs on the interface thread and Windows times it out.
        public event Action<int> KeyPressed;
        readonly bool[] isDown = new bool[256];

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
            Array.Clear(isDown, 0, isDown.Length);
            for (int k = 1; k < 256; k++) heldAtLock[k] = (GetAsyncKeyState(k) & 0x8000) != 0;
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

        // Returns true when the key event must be swallowed. Presses are blocked. Releases are blocked
        // too, because some pages (video players) act on the release; the only release that passes is
        // that of a key already held when the lock began, so that key cannot get stuck down.
        public static bool ShouldBlock(bool isKeyDown, bool heldAtLock) { return isKeyDown || !heldAtLock; }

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
            if (key > 0 && key < 256)
            {
                bool fresh = down && !isDown[key];
                isDown[key] = down;
                var pressed = KeyPressed;
                if (fresh && pressed != null) pressed(key);
            }
            bool held = key > 0 && key < 256 && heldAtLock[key];
            if (!down && held) heldAtLock[key] = false;   // its release goes through once
            return ShouldBlock(down, held) ? (IntPtr)1 : CallNextHookEx(hook, code, wParam, lParam);
        }

        public void Dispose() { Unlock(); }
    }
}
