using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MonitorOnScreen
{
    class Reading
    {
        public ulong RamUsed, RamTotal;
        public double CpuPercent;
        public double? CpuGhz, CpuTemp;
        public string CpuName, GpuName;
        public int Threads;
        public double? Gpu3D, GpuTemp;
        public double? DedicatedUsed, DedicatedTotal, SharedUsed, SharedTotal;
        public double NetDown, NetUp;
        public double DiskFree, DiskTotal;
        public string TopProcess;
        public TimeSpan Uptime;
        public bool Lite;   // only the RAM figures are filled in
    }

    class Sensors
    {
        [StructLayout(LayoutKind.Sequential)]
        class MemoryStatus
        {
            public uint Length = 64;
            public uint Load;
            public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtended;
        }

        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus status);
        [DllImport("kernel32.dll")]
        static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
        [DllImport("kernel32.dll")]
        static extern ulong GetTickCount64();

        readonly string cpuName;
        readonly double baseGhz;
        long lastIdle, lastTotal, lastDown, lastUp;
        ulong lastNetTick;
        PerformanceCounter cpuSpeed;
        Dictionary<string, CounterSample> lastEngines = new Dictionary<string, CounterSample>();
        int tick;
        double? smiTemp, smiLoad, smiUsed, smiTotal, cpuTemp;
        string gpuName, topProcess;

        public Sensors()
        {
            using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            {
                cpuName = key == null ? "CPU" : Convert.ToString(key.GetValue("ProcessorNameString")).Trim();
                baseGhz = key == null ? 0 : Convert.ToDouble(key.GetValue("~MHz", 0)) / 1000.0;
            }
            try
            {
                cpuSpeed = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total");
                cpuSpeed.NextValue();
            }
            catch (Exception) { cpuSpeed = null; }
        }

        // Each source is optional: a missing counter or tool leaves its value empty.
        public Reading Read() { return Read(true); }

        // While only the small icon is showing, just memory is read: the GPU counters, the process
        // list, the network cards and the nvidia-smi tool are skipped.
        public Reading Read(bool full)
        {
            if (!full)
            {
                var lite = new Reading { Lite = true };
                Try(() => ReadMemory(lite));
                return lite;
            }
            var r = new Reading { CpuName = cpuName, Threads = Environment.ProcessorCount };
            r.Uptime = TimeSpan.FromMilliseconds(GetTickCount64());
            Try(() => ReadMemory(r));
            Try(() => ReadCpu(r));
            Try(() => ReadGpuCounters(r));
            if (tick % 2 == 0) Try(ReadNvidia);
            if (tick % 3 == 0) Try(() => cpuTemp = ReadCpuTemperature());
            if (tick % 5 == 0) Try(ReadTopProcess);
            Try(() => ReadNetwork(r));
            Try(() => ReadDisk(r));
            tick++;

            r.CpuTemp = cpuTemp;
            r.TopProcess = topProcess;
            r.GpuName = gpuName ?? "GPU";
            r.GpuTemp = smiTemp;
            if (r.Gpu3D == null) r.Gpu3D = smiLoad;
            if (r.DedicatedUsed == null) r.DedicatedUsed = smiUsed;
            r.DedicatedTotal = smiTotal;
            r.SharedTotal = r.RamTotal / 2.0; // Windows lets the GPU borrow up to half of RAM
            return r;
        }

        static void Try(Action action)
        {
            try { action(); }
            catch (Exception e) { Debug.WriteLine(e.Message); }
        }

        void ReadMemory(Reading r)
        {
            var m = new MemoryStatus();
            if (!GlobalMemoryStatusEx(m)) return;
            r.RamTotal = m.TotalPhys;
            r.RamUsed = m.TotalPhys - m.AvailPhys;
        }

        void ReadCpu(Reading r)
        {
            long idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return;
            long total = kernel + user;
            if (lastTotal != 0 && total > lastTotal)
                r.CpuPercent = Math.Max(0, Math.Min(100, 100.0 * (1 - (double)(idle - lastIdle) / (total - lastTotal))));
            lastIdle = idle;
            lastTotal = total;
            if (cpuSpeed != null && baseGhz > 0) r.CpuGhz = baseGhz * cpuSpeed.NextValue() / 100.0;
        }

        void ReadGpuCounters(Reading r)
        {
            // Memory: take the adapter that uses the most dedicated memory (the real graphics card).
            var memory = new PerformanceCounterCategory("GPU Adapter Memory").ReadCategory();
            string adapter = null;
            double best = -1;
            foreach (DictionaryEntry e in memory["Dedicated Usage"])
            {
                var data = (InstanceData)e.Value;
                if (data.RawValue > best) { best = data.RawValue; adapter = data.InstanceName; }
            }
            if (adapter == null) return;
            r.DedicatedUsed = best;
            foreach (DictionaryEntry e in memory["Shared Usage"])
            {
                var data = (InstanceData)e.Value;
                if (data.InstanceName == adapter) r.SharedUsed = data.RawValue;
            }

            // 3D load: there is one counter per process, so add them up.
            string luid = adapter.Substring(0, adapter.IndexOf("_phys", StringComparison.OrdinalIgnoreCase));
            var engines = new PerformanceCounterCategory("GPU Engine").ReadCategory();
            var current = new Dictionary<string, CounterSample>();
            double sum = 0;
            foreach (DictionaryEntry e in engines["Utilization Percentage"])
            {
                var data = (InstanceData)e.Value;
                string name = data.InstanceName;
                if (name.IndexOf(luid, StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (!name.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase)) continue;
                current[name] = data.Sample;
                CounterSample previous;
                if (lastEngines.TryGetValue(name, out previous)) sum += CounterSample.Calculate(previous, data.Sample);
            }
            if (lastEngines.Count > 0) r.Gpu3D = Math.Max(0, Math.Min(100, sum));
            lastEngines = current;
        }

        void ReadNvidia()
        {
            string exe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
            if (!File.Exists(exe)) return;
            var info = new ProcessStartInfo(exe,
                "--query-gpu=name,temperature.gpu,utilization.gpu,memory.used,memory.total --format=csv,noheader,nounits")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var process = Process.Start(info))
            {
                if (!process.WaitForExit(3000)) { process.Kill(); return; }
                var parts = process.StandardOutput.ReadLine().Split(',');
                if (parts.Length < 5) return;
                gpuName = parts[0].Trim();
                smiTemp = Number(parts[1]);
                smiLoad = Number(parts[2]);
                smiUsed = Number(parts[3]) * 1048576;
                smiTotal = Number(parts[4]) * 1048576;
            }
        }

        static double? Number(string text)
        {
            double value;
            return double.TryParse(text.Trim().Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                ? value : (double?)null;
        }

        // Windows has no real CPU temperature API. LibreHardwareMonitor, if the user runs it with
        // its web server switched on, serves one on this PC only.
        static double? ReadCpuTemperature()
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:8085/data.json");
                request.Proxy = null;
                request.Timeout = 400;
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    var json = new JavaScriptSerializer { MaxJsonLength = 8000000 };
                    return FindCpuTemperature(json.DeserializeObject(reader.ReadToEnd()), false);
                }
            }
            catch (WebException) { return null; }
        }

        public static double? FindCpuTemperature(object node, bool insideCpu)
        {
            var map = node as IDictionary<string, object>;
            if (map == null) return null;
            object value;
            string image = map.TryGetValue("ImageURL", out value) ? Convert.ToString(value) : "";
            insideCpu = insideCpu || image.EndsWith("cpu.png", StringComparison.OrdinalIgnoreCase);
            string text = map.TryGetValue("Text", out value) ? Convert.ToString(value) : "";
            if (insideCpu && (text.StartsWith("Core (Tctl") || text == "CPU Package" || text == "Core Average")
                && map.TryGetValue("Value", out value) && Convert.ToString(value).Contains("°C"))
                return Number(Convert.ToString(value).Replace(',', '.'));
            object children;
            if (map.TryGetValue("Children", out children) && children is IEnumerable)
                foreach (var child in (IEnumerable)children)
                {
                    var found = FindCpuTemperature(child, insideCpu);
                    if (found != null) return found;
                }
            return null;
        }

        void ReadTopProcess()
        {
            var totals = new Dictionary<string, long>();
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    long sum;
                    totals.TryGetValue(p.ProcessName, out sum);
                    totals[p.ProcessName] = sum + p.WorkingSet64;
                }
            string name = null;
            long best = 0;
            foreach (var pair in totals)
                if (pair.Value > best) { best = pair.Value; name = pair.Key; }
            if (name != null) topProcess = name + " (" + (best / 1073741824.0).ToString("0.0") + " GB)";
        }

        void ReadNetwork(Reading r)
        {
            long down = 0, up = 0;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) continue;
                if (nic.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                    nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211) continue;
                var stats = nic.GetIPv4Statistics();
                down += stats.BytesReceived;
                up += stats.BytesSent;
            }
            ulong now = GetTickCount64();
            if (lastNetTick != 0 && now > lastNetTick)
            {
                double seconds = (now - lastNetTick) / 1000.0;
                r.NetDown = Math.Max(0, (down - lastDown) / seconds);
                r.NetUp = Math.Max(0, (up - lastUp) / seconds);
            }
            lastDown = down;
            lastUp = up;
            lastNetTick = now;
        }

        void ReadDisk(Reading r)
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory));
            r.DiskFree = drive.AvailableFreeSpace;
            r.DiskTotal = drive.TotalSize;
        }
    }
}
