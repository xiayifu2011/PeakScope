using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace PeakScope
{
    internal sealed class ProcSample
    {
        public int Pid;
        public string Name;
        public string DisplayName;
        public double Cpu;              // 0..100*cores
        public ulong Memory;
        public ulong PrivateBytes;
        public double Disk;             // bytes/sec
        public double Gpu;              // 0..100
        public double Net;              // bytes/sec (elevated) / connection count (standard)
        public int NetConns;
        public double Power;
        public int Instances = 1;
        public bool HasGpu;
        public bool HasNet;
    }

    internal sealed class SystemSample
    {
        public DateTime Time = DateTime.Now;
        public double Cpu;
        public double Gpu;
        public double MemoryPct;
        public ulong MemoryUsed;
        public ulong MemoryTotal;
        public ulong CommitUsed;
        public ulong CommitLimit;
        public double Disk;
        public double NetDown;          // machine-wide, does not require admin
        public double NetUp;
        public double NetProcSum;       // sum of per-process values (exact mode: bytes)
        public double Power;
        public int ProcessCount;
        public int ThreadCount;
        public int EngineCount;
        public List<ProcSample> Processes = new List<ProcSample>();
        public bool GpuReady;
        public bool NetExact;
        public bool NetCountersReady;
        public string NetNote;
        public double SampleMs;
    }

    internal sealed class SystemSampler : IDisposable
    {
        private readonly object _lock = new object();
        private Thread _thread;
        private volatile bool _running;
        private volatile bool _paused;
        private volatile int _intervalMs = 1000;

        private SystemSample _latest;
        private long _generation;

        private readonly Dictionary<string, string> _displayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<int, ulong> _prevCpu = new Dictionary<int, ulong>();
        private Dictionary<int, ulong> _prevIo = new Dictionary<int, ulong>();
        private Dictionary<int, long> _prevNet = new Dictionary<int, long>();

        private readonly TcpConnectionStats _tcp;
        private bool _tcpProbed;
        private string _tcpNote;

        private GpuWmiReader _gpuReader;
        private IntPtr _netQuery, _netRx, _netTx;
        private bool _netCountersTried;
        private int _prevTicks = -1;
        private Dictionary<int, ulong> _prevCpu2 = new Dictionary<int, ulong>();
        private long _startTicks = Stopwatch.GetTimestamp();
        private bool _lateTrimmed;

        private readonly bool _noGpu = Environment.GetEnvironmentVariable("PEAKSCOPE_NOGPU") == "1";
        private readonly bool _noNetCounters = Environment.GetEnvironmentVariable("PEAKSCOPE_NONET") == "1";
        private readonly bool _noTcp = Environment.GetEnvironmentVariable("PEAKSCOPE_NOTCP") == "1";

        public SystemSampler()
        {
            _tcp = new TcpConnectionStats();
            _gpuReader = new GpuWmiReader();
            _gpuReader.Start();
        }

        public SystemSample Latest { get { lock (_lock) { return _latest; } } }
        public long Generation { get { return Interlocked.Read(ref _generation); } }
        public bool HasData { get { return Latest != null; } }

        public int IntervalMs
        {
            get { return _intervalMs; }
            set { if (value >= 300 && value <= 10000) _intervalMs = value; }
        }

        public void Start()
        {
            if (_running) return;
            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "PeakScope.Sampler";
            _thread.Priority = ThreadPriority.BelowNormal;
            _thread.Start();
        }

        public void Pause() { _paused = true; }
        public void Resume() { _paused = false; }

        public void Dispose()
        {
            _running = false;
            try { if (_thread != null) _thread.Join(1500); } catch { }
            try { _tcp.Dispose(); } catch { }
            if (_gpuReader != null) { _gpuReader.Dispose(); _gpuReader = null; }
            Native.CloseNetCounters(ref _netQuery, ref _netRx, ref _netTx);
        }

        private void Loop()
        {
            while (_running)
            {
                long t0 = Stopwatch.GetTimestamp();
                if (!_paused)
                {
                    try { SampleOnce(); } catch (Exception ex) { Diag.Log(ex, "SampleOnce"); }
                }
                long spentMs = (Stopwatch.GetTimestamp() - t0) * 1000 / Stopwatch.Frequency;
                int wait = _intervalMs - (int)spentMs;
                if (wait < 30) wait = 30;
                int slept = 0;
                while (slept < wait && _running)
                {
                    int slice = Math.Min(100, wait - slept);
                    Thread.Sleep(slice);
                    slept += slice;
                }
            }
        }

        private void SampleOnce()
        {
            var sw = Stopwatch.StartNew();
            double systemCpu = Native.SampleSystemCpu();

            ulong memTotal, memAvail, commitUsed, commitLimit;
            Native.ReadMemory(out memTotal, out memAvail, out commitUsed, out commitLimit);

            int capUsed;
            List<Native.ProcEntry> procs = Native.QueryProcesses(out capUsed);

            int nowTicks = Environment.TickCount;
            double elapsedSec = 0;
            if (_prevTicks >= 0)
            {
                int dt = nowTicks - _prevTicks;
                if (dt < 0) dt += int.MaxValue;
                elapsedSec = Math.Max(0.2, dt / 1000.0);
            }
            _prevTicks = nowTicks;
            bool first = elapsedSec <= 0;

            // ---------------- GPU (collected by a dedicated WMI thread) ----------------
            Dictionary<int, GpuSample> gpu = _gpuReader != null ? _gpuReader.Snapshot : null;
            bool gpuReady = gpu != null && gpu.Count > 0;
            GpuEngineSnapshot engines = new GpuEngineSnapshot();
            if (_gpuReader != null)
            {
                engines.EngineCount = _gpuReader.EngineInstances;
                engines.EngineTypeCount = Math.Max(1, _gpuReader.EngineTypes);
            }
            // ---------------- network (system, no admin needed) ----------------
            if (!_noNetCounters && !_netCountersTried)
            {
                _netCountersTried = true;
                try { Native.OpenNetworkCounters(out _netQuery, out _netRx, out _netTx); } catch { }
            }
            double netDown = 0, netUp = 0;
            bool netCounters = false;
            if (_netQuery != IntPtr.Zero)
            {
                // collect once for both counters
                Native.PdhCollectNet(_netQuery);
                netDown = Native.SumWildcardCounter(_netRx);
                netUp = Native.SumWildcardCounter(_netTx);
                netCounters = true;
            }

            // ---------------- per-process network ----------------
            bool netExact = false;
            if (!_noTcp && !_tcpProbed)
            {
                _tcpProbed = true;
                if (!_tcp.Open()) _tcpNote = "系统未提供 TCP 统计";
                else if (_tcp.Exact) _tcpNote = null;
                else _tcpNote = "标准权限：网络列显示 TCP 连接数（管理员身份可显示精确字节）";
            }
            netExact = _tcp.Opened && _tcp.Exact;
            if (_tcp.Opened)
            {
                try { _tcp.Poll(); } catch { }
            }

            // ---------------- per-process aggregation ----------------
            var nextCpu = new Dictionary<int, ulong>(procs.Count);
            var nextIo = new Dictionary<int, ulong>(procs.Count);
            var nextNet = new Dictionary<int, long>(procs.Count);
            var list = new List<ProcSample>(procs.Count);
            var byName = new Dictionary<string, ProcSample>(StringComparer.OrdinalIgnoreCase);
            double gpuWeightedSum = 0;
            int procCount = 0, threadCount = 0;

            foreach (var p in procs)
            {
                if (p.Pid == 0 || p.Pid == 4) continue;
                procCount++;
                threadCount += (int)p.Threads;
                long io = (long)(p.ReadBytes + p.WriteBytes);
                nextCpu[p.Pid] = p.CpuTime100ns;
                nextIo[p.Pid] = (ulong)io;

                double cpu = 0;
                ulong prevCpu;
                if (!first && _prevCpu.TryGetValue(p.Pid, out prevCpu))
                {
                    long delta = (long)(p.CpuTime100ns - prevCpu);
                    if (delta > 0) cpu = delta / 10000.0 / (elapsedSec * 1000.0) / Native.ProcessorCount * 100.0;
                }

                double disk = 0;
                ulong prevIo;
                if (!first && _prevIo.TryGetValue(p.Pid, out prevIo))
                {
                    long d = io - (long)prevIo;
                    if (d > 0) disk = d / elapsedSec;
                }

                double gpuPct = 0;
                double gpuWeight = 0;
                bool hasGpu = false;
                if (gpu != null)
                {
                    GpuSample gs;
                    if (gpu.TryGetValue(p.Pid, out gs))
                    {
                        gpuPct = gs.Peak;
                        gpuWeight = gs.Weight;
                        hasGpu = gs.Peak > 0;
                    }
                }

                double netVal = 0;
                bool hasNet = false;
                int conns = 0;
                if (_tcp.Opened)
                {
                    conns = _tcp.ConnectionCount(p.Pid);
                    if (netExact)
                    {
                        long nb;
                        if (_tcp.TryGet(p.Pid, out nb))
                        {
                            nextNet[p.Pid] = nb;
                            long prev;
                            if (!first && _prevNet.TryGetValue(p.Pid, out prev) && nb > prev) netVal = (nb - prev) / elapsedSec;
                            hasNet = true;
                        }
                    }
                    else if (conns > 0)
                    {
                        netVal = conns;
                        hasNet = true;
                    }
                }

                string name = string.IsNullOrEmpty(p.Name) ? ("pid" + p.Pid) : p.Name;
                ProcSample target;
                if (!byName.TryGetValue(name, out target))
                {
                    target = new ProcSample();
                    target.Name = name;
                    target.DisplayName = ResolveDisplay(name);
                    target.Pid = p.Pid;
                    byName[name] = target;
                    list.Add(target);
                }
                else target.Instances++;

                target.Cpu += first ? 0 : cpu;
                target.Memory += p.WorkingSet;
                target.PrivateBytes += p.PrivateBytes;
                target.Disk += disk;
                target.Gpu += gpuPct;
                target.Net += netVal;
                target.NetConns += conns;
                if (hasGpu) target.HasGpu = true;
                if (hasNet) target.HasNet = true;
                gpuWeightedSum += gpuWeight;
            }
            foreach (var ps in list) if (ps.Gpu > 100) ps.Gpu = 100;

            _prevCpu = nextCpu;
            _prevIo = nextIo;
            _prevNet = nextNet;

            var sample = new SystemSample();
            sample.Time = DateTime.Now;
            sample.Cpu = systemCpu;
            sample.MemoryPct = memTotal > 0 ? (double)(memTotal - memAvail) / memTotal * 100.0 : 0;
            sample.MemoryUsed = memTotal - memAvail;
            sample.MemoryTotal = memTotal;
            sample.CommitUsed = commitUsed;
            sample.CommitLimit = commitLimit;
            sample.ProcessCount = procCount;
            sample.ThreadCount = threadCount;
            sample.GpuReady = gpuReady;
            sample.NetExact = netExact;
            sample.NetCountersReady = netCounters;
            sample.NetDown = netDown;
            sample.NetUp = netUp;
            sample.NetNote = _tcp.Opened
                ? (_tcpNote ?? "")
                : "网络统计不可用";

            int engineTotal = Math.Max(1, engines.EngineTypeCount);
            sample.EngineCount = engines.EngineCount;
            sample.Gpu = gpuReady ? Math.Min(100.0, gpuWeightedSum / engineTotal) : 0;

            double diskSum = 0;
            foreach (var ps in list) diskSum += ps.Disk;

            double powerSum = 0;
            foreach (var ps in list)
            {
                double memShare = sample.MemoryTotal > 0 ? (double)ps.Memory / sample.MemoryTotal * 100.0 : 0;
                double pwr = ps.Cpu * 0.62 + Math.Min(ps.Gpu, 100) * 0.28 + Math.Min(memShare * 0.55, 10);
                if (diskSum > 0 && ps.Disk > 0) pwr += Math.Min(ps.Disk / diskSum * 5.0, 5.0);
                if (pwr < 0) pwr = 0;
                if (pwr > 100) pwr = 100;
                ps.Power = pwr;
                powerSum += pwr;
            }
            sample.Disk = diskSum;
            sample.Power = Math.Min(100, powerSum);
            double procNetSum = 0;
            foreach (var ps in list) procNetSum += ps.Net;
            sample.NetProcSum = procNetSum;
            sample.Processes = list;
            sample.SampleMs = sw.Elapsed.TotalMilliseconds;

            lock (_lock)
            {
                _latest = sample;
                Interlocked.Increment(ref _generation);
            }

            _tcp.Trim();
            if (!_lateTrimmed && (Stopwatch.GetTimestamp() - _startTicks) / Stopwatch.Frequency > 25)
            {
                _lateTrimmed = true;
                Native.TrimOwnWorkingSet();
            }
        }

        private string ResolveDisplay(string name)
        {
            string display;
            if (_displayNames.TryGetValue(name, out display)) return display;
            display = FriendlyNames.FromProcessName(name);
            _displayNames[name] = display;
            return display;
        }
    }

    internal static class FriendlyNames
    {
        private static readonly Dictionary<string, string> Map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "chrome", "Google Chrome" }, { "msedge", "Microsoft Edge" }, { "firefox", "Firefox" },
            { "Code", "Visual Studio Code" }, { "devenv", "Visual Studio" }, { "explorer", "文件资源管理器" },
            { "SearchApp", "Windows 搜索" }, { "StartMenuExperienceHost", "开始菜单" }, { "ShellExperienceHost", "系统界面" },
            { "dwm", "桌面窗口管理器" }, { "csrss", "客户端/服务器运行库" }, { "winlogon", "Windows 登录" },
            { "services", "服务控制管理器" }, { "svchost", "服务主机" }, { "System", "系统" },
            { "Registry", "注册表" }, { "Memory Compression", "内存压缩" }, { "audiodg", "音频设备图形" },
            { "taskhostw", "任务宿主" }, { "sihost", "Shell 基础结构" }, { "ctfmon", "输入法" },
            { "WeChat", "微信" }, { "WeChatAppEx", "微信小程序" }, { "QQ", "QQ" }, { "DingTalk", "钉钉" },
            { "Telegram", "Telegram" }, { "Discord", "Discord" }, { "Spotify", "Spotify" },
            { "vlc", "VLC" }, { "PotPlayerMini64", "PotPlayer" }, { "wmplayer", "Windows Media Player" },
            { "WINWORD", "Microsoft Word" }, { "EXCEL", "Microsoft Excel" }, { "POWERPNT", "PowerPoint" },
            { "Taskmgr", "任务管理器" }, { "powershell", "PowerShell" }, { "pwsh", "PowerShell 7" },
            { "WindowsTerminal", "Windows 终端" }, { "cmd", "命令提示符" }, { "conhost", "控制台窗口主机" },
            { "msiexec", "Windows 安装程序" }, { "TrustedInstaller", "Windows 模块安装程序" },
            { "TiWorker", "Windows 更新安装" }, { "MsMpEng", "Windows Defender" }, { "SecurityHealthService", "Windows 安全中心" },
            { "NVIDIA Share", "NVIDIA 覆盖层" }, { "nvcontainer", "NVIDIA 容器" }, { "RadeonSoftware", "AMD 设置" },
            { "steam", "Steam" }, { "steamwebhelper", "Steam 网页助手" }, { "EpicGamesLauncher", "Epic 启动器" },
            { "msedgewebview2", "Edge WebView2" }, { "SearchHost", "Windows 搜索" },
            { "OneDrive", "OneDrive" }, { "Dropbox", "Dropbox" }, { "Notepad", "记事本" }, { "mspaint", "画图" },
            { "calc", "计算器" }, { "Photos", "照片" }, { "ApplicationFrameHost", "应用框架宿主" },
            { "DeepSeek Harness", "DeepSeek Harness" }, { "dsh", "DeepSeek Harness" },
            { "node", "Node.js" }, { "python", "Python" }, { "pythonw", "Python" },
            { "java", "Java" }, { "javaw", "Java" }, { "git", "Git" }, { "Docker Desktop", "Docker Desktop" },
            { "vmmem", "虚拟机内存" }, { "vmmemWSL", "WSL 内存" }, { "wslhost", "WSL 主机" },
            { "SearchProtocolHost", "搜索协议宿主" }, { "SearchFilterHost", "搜索筛选器宿主" },
            { "RuntimeBroker", "运行时代理" }, { "dllhost", "COM 代理" }, { "WmiPrvSE", "WMI 提供程序" },
            { "spoolsv", "打印后台处理" }, { "lsass", "本地安全机构" }, { "smss", "会话管理器" },
            { "fontdrvhost", "字体驱动宿主" }, { "wininit", "Windows 启动" }, { "LogonUI", "登录界面" },
            { "LockApp", "锁屏界面" }, { "TextInputHost", "文本输入宿主" }, { "WidgetService", "小组件" },
            { "PhoneExperienceHost", "手机连接" }, { "YourPhone", "手机连接" }, { "Teams", "Microsoft Teams" },
            { "ms-teams", "Microsoft Teams" }, { "OUTLOOK", "Microsoft Outlook" }, { "olk", "Microsoft Outlook" },
            { "Navigator", "Mozilla Firefox" }, { "iexplore", "Internet Explorer" }, { "Safari", "Safari" },
            { "Photoshop", "Adobe Photoshop" }, { "Illustrator", "Adobe Illustrator" }, { "Acrobat", "Adobe Acrobat" },
            { "WINRAR", "WinRAR" }, { "7zFM", "7-Zip" }, { "Everything", "Everything" },
            { "HWiNFO64", "HWiNFO" }, { "GPU-Z", "GPU-Z" }, { "Cinebench", "Cinebench" }, { "FurMark", "FurMark" },
            { "OBS", "OBS Studio" }, { "obs64", "OBS Studio" }, { "Zoom", "Zoom" }
        };

        public static string FromProcessName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "未知进程";
            string friendly;
            if (Map.TryGetValue(name, out friendly)) return friendly;
            return name;
        }
    }
}
