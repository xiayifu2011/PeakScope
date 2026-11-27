using System;
using System.Collections.Generic;
using System.Drawing;

namespace PeakScope
{
    internal sealed class MetricDef
    {
        public string Id;            // cpu / gpu / mem / disk / net / power
        public string Title;         // 卡片标题
        public string Hint;          // 卡片标题右侧的说明
        public string Explain;       // 详情气泡里的解释
        public Color Color;
        public Func<SystemSample, string> SystemText;
        public Func<SystemSample, string> SystemSub;
        public Func<SystemSample, double> SystemRatio;
        public Func<ProcSample, double> ProcValue;
        public Func<ProcSample, string> ProcText;
        public Func<ProcSample, double> ProcWeight;
        public Func<ProcSample, string> ProcSub;
        public Func<SystemSample, bool> Available;
    }

    internal static class Metrics
    {
        public static readonly List<MetricDef> All = Build();

        public static MetricDef Get(string id)
        {
            foreach (var m in All) if (m.Id == id) return m;
            return null;
        }

        /// <summary>Set by the form: byte-rate formatting under elevation, connection count otherwise.</summary>
        public static Func<ProcSample, string> NetText = p => p.Net >= 1024 ? Fmt.Speed(p.Net) : "—";

        private static List<MetricDef> Build()
        {
            var list = new List<MetricDef>();

            list.Add(new MetricDef
            {
                Id = "cpu",
                Title = "CPU",
                Hint = "处理器占用",
                Explain = "按进程的 CPU 时间增量计算，100% 表示占满全部逻辑核心。数值按机器总处理能力归一，与任务管理器一致。",
                Color = Color.FromArgb(72, 161, 255),
                SystemText = s => s == null ? "—" : Fmt.Pct(s.Cpu, 0),
                SystemSub = s => s == null ? "等待采样…" : (s.ProcessCount + " 个进程 · " + Environment.ProcessorCount + " 逻辑核心"),
                SystemRatio = s => s == null ? 0 : s.Cpu / 100.0,
                ProcValue = p => p.Cpu,
                ProcText = p => Fmt.Pct(p.Cpu, 1),
                ProcWeight = p => Math.Min(100, p.Cpu),
                ProcSub = p => p.Instances > 1 ? (p.Instances + " 个实例") : null
            });

            list.Add(new MetricDef
            {
                Id = "gpu",
                Title = "GPU",
                Hint = "显卡占用",
                Explain = "取进程最繁忙的 GPU 引擎利用率（与任务管理器口径接近）。多显卡 / 多引擎时以峰值引擎为准。",
                Color = Color.FromArgb(166, 124, 255),
                SystemText = s => s == null || !s.GpuReady ? "—" : Fmt.Pct(s.Gpu, 0),
                SystemSub = s => s == null || !s.GpuReady ? "等待 GPU 计数器…" : ("GPU 引擎 " + s.EngineCount + " 个 · 全部显卡"),
                SystemRatio = s => s == null ? 0 : s.Gpu / 100.0,
                ProcValue = p => p.Gpu,
                ProcText = p => p.Gpu > 0 ? Fmt.Pct(p.Gpu, 1) : "—",
                ProcWeight = p => Math.Min(100, p.Gpu),
                ProcSub = p => p.Gpu > 0 ? "GPU 引擎" : null,
                Available = s => s != null && s.GpuReady
            });

            list.Add(new MetricDef
            {
                Id = "mem",
                Title = "内存",
                Hint = "物理内存占用",
                Explain = "按进程工作集（Working Set）统计，同名进程实例合并显示。",
                Color = Color.FromArgb(72, 209, 140),
                SystemText = s => s == null ? "—" : Fmt.Pct(s.MemoryPct, 0),
                SystemSub = s => s == null ? "等待采样…" : (Fmt.Bytes(s.MemoryUsed, 1) + " / " + Fmt.Bytes(s.MemoryTotal, 1)),
                SystemRatio = s => s == null ? 0 : s.MemoryPct / 100.0,
                ProcValue = p => p.Memory,
                ProcText = p => Fmt.Bytes(p.Memory, 1),
                ProcWeight = p => p.Memory,
                ProcSub = p => p.Instances > 1 ? (p.Instances + " 个实例") : "工作集"
            });

            list.Add(new MetricDef
            {
                Id = "disk",
                Title = "磁盘",
                Hint = "磁盘读写吞吐",
                Explain = "进程读写的字节增量。系统缓存命中也会计入，量级与真实磁盘负载一致，适合发现正在疯狂读写磁盘的进程。",
                Color = Color.FromArgb(255, 168, 76),
                SystemText = s => s == null ? "—" : Fmt.BytesPerSec(s.Disk),
                SystemSub = s => s == null || s.Disk <= 0 ? "当前磁盘空闲" : "所有进程读写合计",
                SystemRatio = s => s == null ? 0 : Math.Min(1.0, s.Disk / (200.0 * 1024 * 1024)),
                ProcValue = p => p.Disk,
                ProcText = p => p.Disk >= 1024 ? Fmt.BytesPerSec(p.Disk) : (p.Disk > 0 ? ((long)p.Disk) + " B/s" : "—"),
                ProcWeight = p => p.Disk,
                ProcSub = p => p.Disk > 0 ? "读写" : null
            });

            list.Add(new MetricDef
            {
                Id = "net",
                Title = "网络",
                Hint = "网络吞吐",
                Explain = "以管理员身份运行时按 TCP 连接精确统计每个进程的收发字节；标准权限下改用 TCP 连接数表示网络活跃度。UDP 与极短连接不计入。",
                Color = Color.FromArgb(64, 205, 214),
                SystemText = s => s == null ? "—" : (s.NetCountersReady ? Fmt.Speed(s.NetDown + s.NetUp) : (s.NetExact ? Fmt.Speed(s.NetProcSum) : Fmt.Count((int)Math.Round(s.NetProcSum)))),
                SystemSub = s => s == null ? "等待采样…" : (s.NetCountersReady ? ("↓ " + Fmt.Speed(s.NetDown) + "   ↑ " + Fmt.Speed(s.NetUp)) : "网络吞吐计数器不可用"),
                SystemRatio = s => s == null ? 0 : (s.NetCountersReady ? Math.Min(1.0, (s.NetDown + s.NetUp) / (50.0 * 1024 * 1024)) : 0),
                ProcValue = p => p.Net,
                ProcText = p => NetText(p),
                ProcWeight = p => p.Net,
                ProcSub = p => p.NetConns > 0 ? (p.NetConns + " 条连接") : null
            });

            list.Add(new MetricDef
            {
                Id = "power",
                Title = "电源",
                Hint = "功耗占用（估算）",
                Explain = "Windows 未公开每个进程的实时功耗。此处按 CPU 62%、GPU 28%、内存与磁盘约 10% 加权估算，用于找出最耗电的进程，属于相对值。",
                Color = Color.FromArgb(255, 96, 118),
                SystemText = s => s == null ? "—" : Fmt.Pct(s.Power, 0),
                SystemSub = s => "相对估算值 · 见详情",
                SystemRatio = s => s == null ? 0 : s.Power / 100.0,
                ProcValue = p => p.Power,
                ProcText = p => p.Power >= 0.05 ? Fmt.Pct(p.Power, 1) : "—",
                ProcWeight = p => p.Power,
                ProcSub = p => p.Power > 0 ? "估算" : null
            });

            return list;
        }

        public static readonly string[] DefaultOrder = { "cpu", "gpu", "mem", "disk", "net", "power" };
    }

    internal sealed class Sparkline
    {
        private readonly double[] _values;
        private int _count;
        private int _next;

        public Sparkline(int capacity) { _values = new double[capacity]; }

        public int Capacity { get { return _values.Length; } }
        public int Count { get { return _count; } }

        public double Max
        {
            get
            {
                double m = 0;
                for (int i = 0; i < _count; i++) if (_values[i] > m) m = _values[i];
                return m;
            }
        }

        public void Add(double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) v = 0;
            _values[_next] = v;
            _next = (_next + 1) % _values.Length;
            if (_count < _values.Length) _count++;
        }

        public void Clear() { _count = 0; _next = 0; }

        public double this[int i]
        {
            get
            {
                if (i < 0 || i >= _count) return 0;
                int start = _count == _values.Length ? _next : 0;
                return _values[(start + i) % _values.Length];
            }
        }
    }
}
