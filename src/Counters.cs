using System;
using System.Linq;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;

internal static partial class Recorder
{
    // Windows performance counters via PDH. Match only game/DWM PIDs, never save other names.
    [StructLayout(LayoutKind.Sequential)]
    struct CounterItem
    {
        public IntPtr name;
        public uint status;
        public double value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQueryW(string source, UIntPtr tag, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(IntPtr q, string path, UIntPtr tag, out IntPtr c);
    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(IntPtr q);
    [DllImport("pdh.dll")]
    static extern uint PdhGetFormattedCounterArrayW(IntPtr c, uint fmt, ref uint bytes, out uint count, IntPtr buf);
    const string CounterHead = "pdh_rc;pdh_pid;pdh_dwm_pids;cpu_busiest_pct;dpc_pct;interrupt_pct;cpu_performance_pct;game_gpu_dedicated_MiB;game_gpu_shared_MiB;game_gpu_committed_MiB;game_3d_pct;game_copy_pct;game_compute_pct;dwm_gpu_dedicated_MiB;dwm_gpu_shared_MiB;dwm_gpu_committed_MiB;dwm_3d_pct;dwm_copy_pct;dwm_compute_pct";
    static volatile Sample pdh;
    static readonly string[] counterPaths =
    {
        @"\Processor Information(*)\% Processor Time",
        @"\Processor Information(_Total)\% DPC Time",
        @"\Processor Information(_Total)\% Interrupt Time",
        @"\Processor Information(_Total)\% Processor Performance",
        @"\GPU Process Memory(*)\Dedicated Usage",
        @"\GPU Process Memory(*)\Shared Usage",
        @"\GPU Process Memory(*)\Total Committed",
        @"\GPU Engine(*)\Utilization Percentage"
    };
    static uint Values(IntPtr c, Action<string, double> got)
    {
        if (c == IntPtr.Zero)
            return 0xc0000bb8;
        uint bytes = 0, count;
        const uint format = 0x200 | 0x8000; // double, do not cap at 100
        uint rc = PdhGetFormattedCounterArrayW(c, format, ref bytes, out count, IntPtr.Zero);
        if (rc != 0x800007d2 || bytes == 0 || bytes > 8388608)
            return rc;
        bytes += 32768;
        var ptr = Marshal.AllocHGlobal((int)bytes);
        try
        {
            rc = PdhGetFormattedCounterArrayW(c, format, ref bytes, out count, ptr);
            if (rc == 0)
            {
                int step = Marshal.SizeOf(typeof(CounterItem));
                for (int i = 0; i < Math.Min(count, bytes / (uint)step); i++)
                {
                    var item = (CounterItem)Marshal.PtrToStructure(IntPtr.Add(ptr, i * step), typeof(CounterItem));
                    if (item.status <= 1 && item.name != IntPtr.Zero && !double.IsNaN(item.value) &&
                        !double.IsInfinity(item.value))
                        got(Marshal.PtrToStringUni(item.name), item.value);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }

        return rc;
    }

    static void Merge(double? [] a, int i, double v, bool sum)
    {
        a[i] = !a[i].HasValue ? v : sum ? a[i].Value + v : Math.Max(a[i].Value, v);
    }

    static void Feed(double? [] a, int k, string name, double value, string game, string[] dwm)
    {
        if (k < 4)
        {
            if (k != 0 || name.IndexOf("Total", StringComparison.OrdinalIgnoreCase) < 0)
                Merge(a, k, value, false);
            return;
        }

        if (!name.StartsWith("pid_", StringComparison.OrdinalIgnoreCase))
            return;
        int pos = name.IndexOf('_', 4);
        if (pos < 5)
            return;
        string pid = name.Substring(4, pos - 4);
        int start = pid == game ? 4 : Array.IndexOf(dwm, pid) >= 0 ? 10 : -1;
        if (start < 0)
            return;
        if (k < 7)
        {
            Merge(a, start + k - 4, value / 1048576.0, true);
            return;
        }

        int type = name.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
        if (type < 0)
            return;
        string engine = name.Substring(type + 9);
        int offset = engine.StartsWith("3D", StringComparison.OrdinalIgnoreCase) ? 3 : engine.StartsWith("Copy",
            StringComparison.OrdinalIgnoreCase) ? 4 : engine.StartsWith("Compute",
            StringComparison.OrdinalIgnoreCase) ? 5 : -1;
        if (offset >= 0)
            Merge(a, start + offset, value, false);
    }

    static void Counters()
    {
        IntPtr q;
        uint rc = PdhOpenQueryW(null, UIntPtr.Zero, out q);
        if (rc != 0)
            throw new InvalidOperationException();
        try
        {
            var handles = new IntPtr[counterPaths.Length];
            for (int j = 0; j < handles.Length; j++)
            {
                rc = PdhAddEnglishCounterW(q, counterPaths[j], UIntPtr.Zero, out handles[j]);
                if (rc != 0)
                {
                    handles[j] = IntPtr.Zero;
                    Note("pdh_unavailable", counterPaths[j] + " code=" + rc.ToString("X"));
                }
            }

            string prev = "";
            for (;;)
            {
                long begin = Mono.ElapsedMilliseconds;
                var proc = processes;
                string[] info = (proc == null ? Empty(ProcessHead) : proc.data).Split(';');
                string game = info[1], dwm = info[5];
                string[] ids = dwm.Split(',');
                double? [] result = new double? [16];
                rc = PdhCollectQueryData(q);
                if (rc == 0)
                    for (int j = 0; j < handles.Length; j++)
                    {
                        uint code = Values(handles[j], (name, v) => Feed(result, j, name, v, game, ids));
                        if (code != 0 && rc == 0)
                            rc = code;
                    }

                string status = rc.ToString("X");
                pdh = new Sample(status + ";" + game + ";" + dwm + ";" + string.Join(";",
                    result.Select(x => x.HasValue ? x.Value.ToString("F2") : "")));
                if (status != prev)
                {
                    Note("pdh", status);
                    prev = status;
                }

                Thread.Sleep((int)Math.Max(100, (Detail ? 1000 : 5000) - (Mono.ElapsedMilliseconds - begin)));
            }
        }
        finally
        {
            PdhCloseQuery(q);
        }
    }
}
