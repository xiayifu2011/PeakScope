using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace PeakScope
{
    /// <summary>
    /// Per-process network accounting.
    ///  * Elevated: exact per-connection byte deltas via GetPerTcpConnectionEStats.
    ///  * Standard user: TCP connection counts per process (no elevation needed) as an activity proxy.
    /// Works entirely in user mode and costs a few hundred microseconds per poll.
    /// </summary>
    internal sealed class TcpConnectionStats : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct MIB_TCPROW
        {
            public int State;
            public int LocalAddr;
            public int LocalPort;
            public int RemoteAddr;
            public int RemotePort;
            public int OwningPid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TCP_ESTATS_DATA_ROD
        {
            public ulong DataBytesOut;
            public ulong DataSegsOut;
            public ulong DataBytesIn;
            public ulong DataSegsIn;
            public ulong SegsOut;
            public ulong SegsIn;
            public uint SoftErrors;
            public uint SoftErrorReason;
            public uint SndUna;
            public uint SndNxt;
            public uint SndMax;
            public ulong ThruBytesAcked;
            public uint RcvNxt;
            public ulong ThruBytesReceived;
        }

        private struct ConnKey : IEquatable<ConnKey>
        {
            public int Pid;
            public int LocalAddr;
            public int LocalPort;
            public int RemoteAddr;
            public int RemotePort;

            public bool Equals(ConnKey other)
            {
                return Pid == other.Pid && LocalAddr == other.LocalAddr && LocalPort == other.LocalPort
                    && RemoteAddr == other.RemoteAddr && RemotePort == other.RemotePort;
            }

            public override bool Equals(object obj) { return obj is ConnKey && Equals((ConnKey)obj); }
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = Pid;
                    h = h * 397 ^ LocalAddr;
                    h = h * 397 ^ LocalPort;
                    h = h * 397 ^ RemoteAddr;
                    h = h * 397 ^ RemotePort;
                    return h;
                }
            }
        }

        [DllImport("iphlpapi.dll")]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);
        [DllImport("iphlpapi.dll")]
        private static extern uint SetPerTcpConnectionEStats(ref MIB_TCPROW row, int estate, IntPtr rw, uint rwVersion, uint rwSize, uint offset);
        [DllImport("iphlpapi.dll")]
        private static extern uint GetPerTcpConnectionEStats(ref MIB_TCPROW row, int estate, IntPtr rw, uint rwVersion, uint rwSize,
            IntPtr ros, uint rosVersion, uint rosSize, IntPtr rod, uint rodVersion, uint rodSize);

        private const int AF_INET = 2;
        private const int TCP_TABLE_OWNER_PID_ALL = 5;
        private const int TcpConnectionEstatsData = 0;

        private readonly Dictionary<int, long> _bytes = new Dictionary<int, long>();
        private readonly Dictionary<int, int> _conns = new Dictionary<int, int>();
        private readonly Dictionary<ConnKey, long> _connBytes = new Dictionary<ConnKey, long>();
        private readonly Dictionary<ConnKey, int> _failed = new Dictionary<ConnKey, int>();
        private readonly HashSet<ConnKey> _enabled = new HashSet<ConnKey>();
        private IntPtr _table = IntPtr.Zero;
        private int _tableSize;
        private readonly bool _exact;
        private bool _opened;

        public bool Exact { get { return _exact; } }
        public bool Opened { get { return _opened; } }

        public TcpConnectionStats()
        {
            _exact = Native.IsElevated;
        }

        public bool Open()
        {
            // Probe: does GetExtendedTcpTable work at all?
            int size = 0;
            uint ret = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
            if (ret != 0 && ret != 0x0000007A) return false;   // ERROR_INSUFFICIENT_BUFFER expected
            if (size <= 0) return false;
            _tableSize = size + 16384;
            _table = Marshal.AllocHGlobal(_tableSize);
            _opened = true;
            return true;
        }

        /// <summary>Refreshes counters and returns cumulative bytes per PID (or connection counts when not elevated).</summary>
        public long[] Poll()
        {
            if (!_opened) return null;
            _conns.Clear();
            int size = _tableSize;
            uint ret = GetExtendedTcpTable(_table, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
            if (ret == 0x0000007A)   // grew: reallocate and retry once
            {
                Marshal.FreeHGlobal(_table);
                _tableSize = size + 16384;
                _table = Marshal.AllocHGlobal(_tableSize);
                size = _tableSize;
                ret = GetExtendedTcpTable(_table, ref size, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
            }
            if (ret != 0) return null;

            int rows = Marshal.ReadInt32(_table);
            if (rows <= 0) return new long[0];
            int rowSize = Marshal.SizeOf(typeof(MIB_TCPROW));
            if (rowSize < 24) rowSize = 24;

            if (!_exact)
            {
                for (int i = 0; i < rows; i++)
                {
                    IntPtr p = (IntPtr)(_table.ToInt64() + 4 + (long)i * rowSize);
                    int pid = Marshal.ReadInt32(p, 20);
                    int c;
                    _conns.TryGetValue(pid, out c);
                    _conns[pid] = c + 1;
                }
                return null;
            }

            var seen = new HashSet<ConnKey>();
            for (int i = 0; i < rows; i++)
            {
                IntPtr p = (IntPtr)(_table.ToInt64() + 4 + (long)i * rowSize);
                var key = new ConnKey();
                key.LocalAddr = Marshal.ReadInt32(p, 4);
                key.LocalPort = Marshal.ReadInt32(p, 8);
                key.RemoteAddr = Marshal.ReadInt32(p, 12);
                key.RemotePort = Marshal.ReadInt32(p, 16);
                key.Pid = Marshal.ReadInt32(p, 20);
                if (key.Pid <= 0) continue;
                seen.Add(key);

                int fails;
                if (_failed.TryGetValue(key, out fails) && fails > 2) continue;

                var row = new MIB_TCPROW();
                row.LocalAddr = key.LocalAddr; row.LocalPort = key.LocalPort;
                row.RemoteAddr = key.RemoteAddr; row.RemotePort = key.RemotePort;
                row.State = Marshal.ReadInt32(p, 0);

                if (!_connBytes.ContainsKey(key) && !_enabled.Contains(key))
                {
                    IntPtr rw = Marshal.AllocHGlobal(1);
                    Marshal.WriteByte(rw, 0, 1);
                    try { SetPerTcpConnectionEStats(ref row, TcpConnectionEstatsData, rw, 0, 1, 0); }
                    catch { }
                    Marshal.FreeHGlobal(rw);
                    _enabled.Add(key);
                }

                int rodSize = Marshal.SizeOf(typeof(TCP_ESTATS_DATA_ROD));
                IntPtr rod = Marshal.AllocHGlobal(rodSize);
                uint rr;
                try { rr = GetPerTcpConnectionEStats(ref row, TcpConnectionEstatsData, IntPtr.Zero, 0, 0, IntPtr.Zero, 0, 0, rod, 0, (uint)rodSize); }
                catch { rr = 1; }

                if (rr == 0)
                {
                    var v = (TCP_ESTATS_DATA_ROD)Marshal.PtrToStructure(rod, typeof(TCP_ESTATS_DATA_ROD));
                    long total = (long)(v.DataBytesIn + v.DataBytesOut);
                    if (total >= 0)
                    {
                        _connBytes[key] = total;
                        long pidTotal;
                        _bytes.TryGetValue(key.Pid, out pidTotal);
                        _bytes[key.Pid] = pidTotal + total;
                    }
                }
                else
                {
                    _failed[key] = (fails) + 1;
                }
                Marshal.FreeHGlobal(rod);
            }

            // forget connections that vanished (keeps the dictionaries bounded)
            if (_connBytes.Count > seen.Count * 2 + 64)
            {
                var stale = new List<ConnKey>();
                foreach (var k in _connBytes.Keys) if (!seen.Contains(k)) stale.Add(k);
                foreach (var k in stale) { _connBytes.Remove(k); _failed.Remove(k); }
            }
            return null;
        }

        public bool TryGet(int pid, out long bytes)
        {
            bytes = 0;
            if (_exact) return _bytes.TryGetValue(pid, out bytes);
            int c;
            if (_conns.TryGetValue(pid, out c)) { bytes = c; return true; }
            return false;
        }

        public int ConnectionCount(int pid)
        {
            int c;
            _conns.TryGetValue(pid, out c);
            return c;
        }

        public void Trim()
        {
            if (_connBytes.Count > 4000)
            {
                var keys = new List<ConnKey>(_connBytes.Keys);
                for (int i = 0; i < keys.Count / 2; i++) _connBytes.Remove(keys[i]);
            }
            if (_failed.Count > 2000) _failed.Clear();
        }

        public void Dispose()
        {
            if (_table != IntPtr.Zero) { Marshal.FreeHGlobal(_table); _table = IntPtr.Zero; }
            _bytes.Clear(); _conns.Clear(); _connBytes.Clear(); _failed.Clear();
        }
    }
}
