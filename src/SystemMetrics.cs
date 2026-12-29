using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;

internal static partial class Recorder
{
    [StructLayout(LayoutKind.Sequential)]
    struct Perf
    {
        public uint size;
        public UIntPtr committed, limit, peak, ram, available, cache, kernel, paged, nonpaged, pageSize;
        public uint handles, processes, threads;
    }

    [DllImport("psapi.dll")]
    static extern bool GetPerformanceInfo(out Perf p, int bytes);
    [DllImport("kernel32.dll")]
    static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    [DllImport("kernel32.dll")]
    static extern ulong GetTickCount64();
    static string MiB(UIntPtr a, Perf p)
    {
        return (a.ToUInt64() * p.pageSize.ToUInt64() >> 20).ToString();
    }

    static void Processes()
    {
        string last = "";
        for (;;)
        {
            string game = "", pid = "", priv = "", working = "", handles = "";
            var dwms = new List<int>();
            long dp = 0, dw = 0, dh = 0;
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string name = p.ProcessName.ToLowerInvariant();
                    if (name == "dwm")
                    {
                        dwms.Add(p.Id);
                        dp += p.PrivateMemorySize64;
                        dw += p.WorkingSet64;
                        dh += p.HandleCount;
                    }

                    if (name == "vodka" || name.StartsWith("predecessorclient") || name == "predecessor" ||
                        name == "gta5_enhanced")
                    {
                        if (game != "" && name == "predecessor")
                            continue;
                        game = name;
                        pid = p.Id.ToString();
                        priv = (p.PrivateMemorySize64 >> 20).ToString();
                        working = (p.WorkingSet64 >> 20).ToString();
                        handles = p.HandleCount.ToString();
                    }
                }
                catch
                {
                }
                finally
                {
                    p.Dispose();
                }
            }

            dwms.Sort();
            string d = string.Join(",", dwms);
            active = game != "";
            processes = new Sample(string.Join(";", game, pid, priv, working, handles, d, dp >> 20, dw >> 20, dh));
            if (last != "" && !last.EndsWith(" dwm=" + d, StringComparison.Ordinal))
                Mark("dwm_pid_change", "from " + last + " to dwm=" + d, DateTimeOffset.Now);
            string info = game + " pid=" + pid + " dwm=" + d;
            if (info != last)
            {
                Note("process", info);
                last = info;
            }

            Thread.Sleep(Detail ? 1500 : 3500);
        }
    }

    static void Metrics()
    {
        string head = "local_time;uptime_ms;interval_ms;cpu_pct;ram_free_MiB;commit_MiB;commit_limit_MiB;kernel_paged_MiB;kernel_nonpaged_MiB;sys_handles;proc_age_ms;" + ProcessHead + ";nvml_age_ms;nvml_stage;" + GpuHead + ";fast_stage;fast_age_ms;" + FastHead + ";pdh_age_ms;" + CounterHead + ";C_age_ms;" + Prefix("C_", DiskHead) + ";D_age_ms;" + Prefix("D_", DiskHead) + ";commit_free_MiB;system_cache_MiB;system_threads;system_processes;last_write_ms;windows_console_display;gpu_quality;fast_quality;pnp_age_ms;pnp_summary";
        long previous = -1;
        ulong oldIdle = 0, oldTotal = 0;
        bool stalled = false, pciStuck = false;
        long cost = -1;
        for (;;)
        {
            long t = Mono.ElapsedMilliseconds;
            try
            {
                Perf p;
                GetPerformanceInfo(out p, Marshal.SizeOf(typeof(Perf)));
                ulong idle, k, u;
                GetSystemTimes(out idle, out k, out u);
                ulong tot = k + u;
                string cpu = oldTotal != 0 &&
                    tot > oldTotal ? (100.0 * (1.0 - (idle - oldIdle) / (double)(tot - oldTotal))).ToString("F1") : "";
                oldIdle = idle;
                oldTotal = tot;
                var g = gpu;
                var a = processes;
                var quick = fast;
                var pci = nodeSample;
                string stamp = Stamp(), accuracy = Quality(g, t, false, Detail), fastAccuracy = Quality(quick, t, true,
                    Detail);
                if (accuracy == "lost" || accuracy == "unavailable")
                    fastAccuracy = "unavailable";
                try
                {
                    sessionTrace.Update(t, a, g, accuracy, stamp);
                }
                catch (Exception e)
                {
                    Note("session_error", e.GetType().Name);
                }

                if (pci != null && t - pci.at > 15000 && !pciStuck)
                    Note("pci_sampler", "delayed");
                pciStuck = pci != null && t - pci.at > 15000;
                long age = g == null ? t : Math.Max(0, t - g.at);
                bool stuck = age > (Detail ? 1600 : 12000);
                if (stuck != stalled)
                {
                    Note("gpu_sampler", stuck ? "stalled on " + phase : "resumed");
                    stalled = stuck;
                }

                string row = string.Join(";", stamp, GetTickCount64(), previous < 0 ? 0 : t - previous, cpu,
                    MiB(p.available, p), MiB(p.committed, p), MiB(p.limit, p), MiB(p.paged, p), MiB(p.nonpaged, p),
                    p.handles, a == null ? -1 : Math.Max(0, t - a.at), a == null ? Empty(ProcessHead) : a.data,
                    g == null ? -1 : age, phase, g == null ? Empty(GpuHead) : g.data, fastStage, WithAge(quick, FastHead,
                    t), WithAge(pdh, CounterHead, t), WithAge(diskC, DiskHead, t), WithAge(diskD, DiskHead, t),
                    ((long)p.limit.ToUInt64() - (long)p.committed.ToUInt64()) * (long)p.pageSize.ToUInt64() / 1048576,
                    MiB(p.cache, p), p.threads, p.processes, cost < 0 ? "" : cost.ToString(), PowerState(), accuracy,
                    fastAccuracy, pci == null ? -1 : Math.Max(0, t - pci.at), pci == null ? "" : pci.data);
                long write = Mono.ElapsedMilliseconds;
                Row("metrics", head, row);
                cost = Mono.ElapsedMilliseconds - write;
                if (previous >= 0 && t - previous > 7500 && active)
                    Mark("sample_gap", "ms=" + (t - previous), DateTimeOffset.Now);
                previous = t;
            }
            catch (Exception e)
            {
                Note("metrics", e.GetType().Name);
            }

            Thread.Sleep((int)Math.Max(50, (Detail || stalled ? 1000 : 5000) - (Mono.ElapsedMilliseconds - t)));
        }
    }
}
