using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PeakScope
{
    internal struct GpuSample
    {
        public double Peak;      // busiest engine utilization for this process
        public double Weight;    // normalized machine-wide contribution
    }

    internal struct GpuEngineSnapshot
    {
        public int EngineCount;      // total engine instances seen
        public int EngineTypeCount;  // sum of distinct engine types across PIDs (for normalization)
    }

    internal static class Native
    {
        public static readonly int ProcessorCount = Environment.ProcessorCount;
        public static bool Is64 = IntPtr.Size == 8;
        public static bool IsElevated;

        static Native()
        {
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                IsElevated = new System.Security.Principal.WindowsPrincipal(id)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { IsElevated = false; }
        }

        // ---------------- NtQuerySystemInformation ----------------
        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_PROCESS_INFORMATION
        {
            public int NextEntryOffset;
            public int NumberOfThreads;
            public long WorkingSetPrivateSize;
            public int HardFaultCount;
            public int NumberOfThreadsHighWatermark;
            public ulong CycleTime;
            public long CreateTime;
            public long UserTime;
            public long KernelTime;
            public UNICODE_STRING ImageName;
            public int BasePriority;
            public IntPtr UniqueProcessId;
            public IntPtr InheritedFromUniqueProcessId;
            public int HandleCount;
            public int SessionId;
            public IntPtr UniqueProcessKey;
            public IntPtr PeakVirtualSize;
            public IntPtr VirtualSize;
            public int PageFaultCount;
            public IntPtr PeakWorkingSetSize;
            public IntPtr WorkingSetSize;
            public IntPtr QuotaPeakPagedPoolUsage;
            public IntPtr QuotaPagedPoolUsage;
            public IntPtr QuotaPeakNonPagedPoolUsage;
            public IntPtr QuotaNonPagedPoolUsage;
            public IntPtr PagefileUsage;
            public IntPtr PeakPagefileUsage;
            public IntPtr PrivatePageCount;
            public long ReadOperationCount;
            public long WriteOperationCount;
            public long OtherOperationCount;
            public long ReadTransferCount;
            public long WriteTransferCount;
            public long OtherTransferCount;
            public SYSTEM_THREAD_INFORMATION Threads;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_THREAD_INFORMATION
        {
            public long KernelTime;
            public long UserTime;
            public long CreateTime;
            public uint WaitTime;
            public IntPtr StartAddress;
            public IntPtr ClientId_UniqueProcess;
            public IntPtr ClientId_UniqueThread;
            public int Priority;
            public int BasePriority;
            public uint ContextSwitchCount;
            public int State;
            public int WaitReason;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct UNICODE_STRING
        {
            public ushort Length;
            public ushort MaximumLength;
            public IntPtr Buffer;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("ntdll.dll")]
        private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int length, out int returnLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX state);

        public sealed class ProcEntry
        {
            public int Pid;
            public string Name;
            public ulong CpuTime100ns;
            public ulong WorkingSet;
            public ulong PrivateBytes;
            public ulong ReadBytes;
            public ulong WriteBytes;
            public uint Handles;
            public uint Threads;
        }

        private static IntPtr _procBuffer = IntPtr.Zero;
        private static int _procBufferSize = 1 << 20;

        public static List<ProcEntry> QueryProcesses(out int capacityUsed)
        {
            capacityUsed = _procBufferSize;
            if (_procBuffer == IntPtr.Zero) _procBuffer = Marshal.AllocHGlobal(_procBufferSize);
            for (int attempt = 0; attempt < 6; attempt++)
            {
                int ret, needed;
                ret = NtQuerySystemInformation(5, _procBuffer, _procBufferSize, out needed);
                if (ret == 0) break;
                if ((uint)ret != 0xC0000004u) return new List<ProcEntry>();   // STATUS_INFO_LENGTH_MISMATCH
                int newSize = Math.Max(_procBufferSize * 2, needed + (1 << 16));
                Marshal.FreeHGlobal(_procBuffer);
                _procBufferSize = newSize;
                _procBuffer = Marshal.AllocHGlobal(_procBufferSize);
            }

            var list = new List<ProcEntry>(200);
            long off = _procBuffer.ToInt64();
            int guard = 0;
            while (guard++ < 20000)
            {
                var spi = (SYSTEM_PROCESS_INFORMATION)Marshal.PtrToStructure((IntPtr)off, typeof(SYSTEM_PROCESS_INFORMATION));
                int pid = spi.UniqueProcessId.ToInt32();
                string name = null;
                if (spi.ImageName.Buffer != IntPtr.Zero && spi.ImageName.Length > 0)
                    name = Marshal.PtrToStringUni(spi.ImageName.Buffer, spi.ImageName.Length / 2);
                var e = new ProcEntry();
                e.Pid = pid;
                e.Name = name;
                e.CpuTime100ns = (ulong)(spi.KernelTime + spi.UserTime);
                e.WorkingSet = (ulong)spi.WorkingSetSize.ToInt64();
                e.PrivateBytes = (ulong)spi.PrivatePageCount.ToInt64();
                e.ReadBytes = (ulong)spi.ReadTransferCount;
                e.WriteBytes = (ulong)spi.WriteTransferCount;
                e.Handles = (uint)spi.HandleCount;
                e.Threads = (uint)spi.NumberOfThreads;
                list.Add(e);
                if (spi.NextEntryOffset == 0) break;
                off += spi.NextEntryOffset;
            }
            return list;
        }

        // ---------------- system CPU ----------------
        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint Low;
            public uint High;
            public ulong Value { get { return ((ulong)High << 32) | Low; } }
        }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemTimes(out FILETIME idle, out FILETIME kernel, out FILETIME user);

        private static ulong _prevIdle, _prevKernel, _prevUser;
        private static bool _haveSysTimes;

        public static double SampleSystemCpu()
        {
            FILETIME idle, kernel, user;
            if (!GetSystemTimes(out idle, out kernel, out user)) return 0;
            ulong i = idle.Value, k = kernel.Value, u = user.Value;
            if (!_haveSysTimes)
            {
                _prevIdle = i; _prevKernel = k; _prevUser = u;
                _haveSysTimes = true;
                return 0;
            }
            ulong di = i - _prevIdle, dk = k - _prevKernel, du = u - _prevUser;
            _prevIdle = i; _prevKernel = k; _prevUser = u;
            ulong total = dk + du;
            if (total == 0) return 0;
            double busy = (double)(total - di) / total * 100.0;
            if (busy < 0) busy = 0;
            if (busy > 100) busy = 100;
            return busy;
        }

        public static void ReadMemory(out ulong total, out ulong avail, out ulong commitTotal, out ulong commitLimit)
        {
            var m = new MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            if (GlobalMemoryStatusEx(ref m))
            {
                total = m.ullTotalPhys; avail = m.ullAvailPhys;
                commitTotal = m.ullTotalPageFile - m.ullAvailPageFile;
                commitLimit = m.ullTotalPageFile;
            }
            else { total = 0; avail = 0; commitTotal = 0; commitLimit = 0; }
        }

        // ---------------- PDH ----------------
        private const uint PDH_FMT_DOUBLE = 0x00000200;
        private const uint PDH_MORE_DATA = 0x800007D2;

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQuery(string dataSource, IntPtr userData, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        private static extern uint PdhAddCounter(IntPtr query, string fullPath, IntPtr userData, out IntPtr counter);
        [DllImport("pdh.dll")]
        private static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll")]
        private static extern uint PdhCloseQuery(IntPtr query);
        [DllImport("pdh.dll")]
        private static extern uint PdhRemoveCounter(IntPtr counter);
        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, ref uint itemCount, IntPtr buffer);
        [DllImport("pdh.dll")]
        private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);

        [StructLayout(LayoutKind.Sequential)]
        private struct PDH_FMT_COUNTERVALUE
        {
            public uint CStatus;
            public double DoubleValue;
            public long LargeValue;
            public IntPtr AnsiStringValue;
            public IntPtr WideStringValue;
        }

        public static void PdhCollectNet(IntPtr query)
        {
            if (query != IntPtr.Zero) PdhCollectQueryData(query);
        }

        private static byte[] ReadBytes(IntPtr p, int offset, int count)
        {
            var b = new byte[count];
            Marshal.Copy((IntPtr)(p.ToInt64() + offset), b, 0, count);
            return b;
        }

        /// <summary>Reads a native UTF-16 string with a hard length limit and no unbounded wcslen.</summary>
        private static string SafeUni(long ptr, int maxChars)
        {
            if (maxChars > 512) maxChars = 512;
            if (maxChars < 2) return null;
            try
            {
                var sb = new StringBuilder(64);
                for (int i = 0; i < maxChars; i++)
                {
                    char c = (char)Marshal.ReadInt16((IntPtr)(ptr + i * 2));
                    if (c == '\0') break;
                    sb.Append(c);
                }
                return sb.ToString();
            }
            catch { return null; }
        }

        private static int ParsePid(string instance)
        {
            if (string.IsNullOrEmpty(instance) || instance.Length < 5) return 0;
            if (instance[0] != 'p' && instance[0] != 'P') return 0;
            int i = 3;
            while (i < instance.Length && instance[i] == '_') i++;
            int end = i;
            while (end < instance.Length && instance[end] >= '0' && instance[end] <= '9') end++;
            if (end == i) return 0;
            int pid;
            if (!int.TryParse(instance.Substring(i, end - i), out pid)) return 0;
            return pid;
        }

        /// <summary>Sum of a wildcard multi-instance formatted counter.</summary>
        public static double SumWildcardCounter(IntPtr counter)
        {
            if (counter == IntPtr.Zero) return 0;
            uint size = 0, count = 0;
            uint r = PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, ref count, IntPtr.Zero);
            if (r != PDH_MORE_DATA || size == 0) return 0;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, ref count, buf) != 0) return 0;
                int itemSize = Is64 ? 40 : 28;
                int valOff = Is64 ? 16 : 8;
                double sum = 0;
                for (int i = 0; i < count; i++)
                {
                    IntPtr p = (IntPtr)(buf.ToInt64() + (long)i * itemSize);
                    uint status = (uint)Marshal.ReadInt32(p, 8);
                    if (status != 0 && status != 1) continue;
                    double v = BitConverter.ToDouble(ReadBytes(p, valOff, 8), 0);
                    if (v > 0) sum += v;
                }
                return sum;
            }
            catch { return 0; }
            finally { Marshal.FreeHGlobal(buf); }
        }

        public static bool OpenNetworkCounters(out IntPtr query, out IntPtr rx, out IntPtr tx)
        {
            query = IntPtr.Zero; rx = IntPtr.Zero; tx = IntPtr.Zero;
            if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) { query = IntPtr.Zero; return false; }
            if (PdhAddCounter(query, @"\Network Interface(*)\Bytes Received/sec", IntPtr.Zero, out rx) != 0 ||
                PdhAddCounter(query, @"\Network Interface(*)\Bytes Sent/sec", IntPtr.Zero, out tx) != 0)
            {
                if (query != IntPtr.Zero) { PdhCloseQuery(query); query = IntPtr.Zero; }
                rx = IntPtr.Zero; tx = IntPtr.Zero;
                return false;
            }
            return true;
        }

        public static void CloseNetCounters(ref IntPtr query, ref IntPtr rx, ref IntPtr tx)
        {
            if (rx != IntPtr.Zero) { try { PdhRemoveCounter(rx); } catch { } rx = IntPtr.Zero; }
            if (tx != IntPtr.Zero) { try { PdhRemoveCounter(tx); } catch { } tx = IntPtr.Zero; }
            if (query != IntPtr.Zero) { try { PdhCloseQuery(query); } catch { } query = IntPtr.Zero; }
        }

        public static void ClosePdh(ref IntPtr query, ref IntPtr counter)
        {
            if (counter != IntPtr.Zero) { try { PdhRemoveCounter(counter); } catch { } counter = IntPtr.Zero; }
            if (query != IntPtr.Zero) { try { PdhCloseQuery(query); } catch { } query = IntPtr.Zero; }
        }

        // ---------------- misc ----------------
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags, StringBuilder exeName, ref int size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll")]
        private static extern bool SetProcessWorkingSetSize(IntPtr proc, IntPtr min, IntPtr max);

        public static string GetProcessPath(int pid)
        {
            IntPtr h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        public static void TrimOwnWorkingSet()
        {
            try { SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1)); } catch { }
        }
    }
}
