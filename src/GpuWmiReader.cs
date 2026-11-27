using System;
using System.Collections.Generic;
using System.Management;
using System.Text;
using System.Threading;

namespace PeakScope
{
    /// <summary>
    /// GPU utilization per process via the WMI performance provider
    /// (Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine).
    ///
    /// PDH's multi-instance GPU counters are unreliable on some Windows 10 builds, and a
    /// crash there would take the whole monitor down. WMI returns the identical engine
    /// data as plain strings/numbers, so this reader runs on its own low-priority thread
    /// and never touches the sampling hot path or native memory.
    /// </summary>
    internal sealed class GpuWmiReader : IDisposable
    {
        private readonly object _lock = new object();
        private Thread _thread;
        private volatile bool _running;
        private Dictionary<int, GpuSample> _latest = new Dictionary<int, GpuSample>();
        private int _engineInstances;
        private int _engineTypes;
        private int _intervalMs = 5000;
        private int _failures;
        private bool _disabled;

        public bool Available { get { lock (_lock) return _latest.Count > 0 || _engineInstances > 0; } }
        public bool Disabled { get { return _disabled; } }
        public int EngineInstances { get { lock (_lock) return _engineInstances; } }
        public int EngineTypes { get { lock (_lock) return _engineTypes; } }

        public Dictionary<int, GpuSample> Snapshot
        {
            get
            {
                lock (_lock) return _latest;
            }
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "PeakScope.GpuWmi";
            _thread.Priority = ThreadPriority.BelowNormal;
            _thread.Start();
        }

        private void Loop()
        {
            // first GPU query can take several seconds on a cold WMI service
            while (_running && !_disabled)
            {
                Sample();
                int slept = 0;
                while (slept < _intervalMs && _running && !_disabled)
                {
                    int slice = Math.Min(200, _intervalMs - slept);
                    Thread.Sleep(slice);
                    slept += slice;
                }
            }
        }

        private void Sample()
        {
            try
            {
                var map = new Dictionary<int, GpuSample>(128);
                var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int engines = 0;
                using (var searcher = new ManagementObjectSearcher(
                    "SELECT Name, UtilizationPercentage FROM Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        string name = mo["Name"] as string;
                        if (string.IsNullOrEmpty(name)) continue;
                        int pid = ParsePid(name);
                        if (pid <= 0) continue;
                        double v = 0;
                        object raw = mo["UtilizationPercentage"];
                        if (raw != null) double.TryParse(raw.ToString(), out v);
                        if (v < 0) v = 0;
                        if (v > 100) v = 100;
                        engines++;
                        GpuSample gs;
                        if (!map.TryGetValue(pid, out gs)) gs = new GpuSample();
                        if (v > gs.Peak) gs.Peak = v;
                        gs.Weight += v;
                        map[pid] = gs;
                        string t = EngineType(name);
                        if (t.Length > 0) types.Add(t);
                    }
                }
                _failures = 0;
                lock (_lock)
                {
                    _latest = map;
                    _engineInstances = engines;
                    _engineTypes = Math.Max(1, types.Count);
                }
            }
            catch
            {
                _failures++;
                // three consecutive failures: the provider is missing on this machine
                if (_failures >= 3) _disabled = true;
            }
        }

        private static string EngineType(string instance)
        {
            int idx = instance.LastIndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return "";
            return instance.Substring(idx + 9).Trim().ToLowerInvariant();
        }

        private static int ParsePid(string instance)
        {
            int i = instance.IndexOf('_');
            if (i < 1) return 0;
            int start = i + 1, end = start;
            while (end < instance.Length && instance[end] >= '0' && instance[end] <= '9') end++;
            int pid;
            return int.TryParse(instance.Substring(start, end - start), out pid) ? pid : 0;
        }

        public void Dispose()
        {
            _running = false;
            try { if (_thread != null) _thread.Join(800); } catch { }
            lock (_lock) { _latest = new Dictionary<int, GpuSample>(); }
        }
    }
}
