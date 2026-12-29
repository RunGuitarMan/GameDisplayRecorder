using System;
using System.Linq;
using System.Text;
using System.Threading;
using System.Runtime.InteropServices;

internal static partial class Recorder
{
    // GPU operations never hold the file lock. A stuck call will be visible as an increasing age.
    const string Nv = @"C:\Windows\System32\nvml.dll";
    [StructLayout(LayoutKind.Sequential)]
    struct Mem
    {
        public ulong total, free, used;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Util
    {
        public uint gpu, mem;
    }

    [DllImport(Nv)]
    static extern int nvmlInit_v2();
    [DllImport(Nv)]
    static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr d);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetName(IntPtr d, StringBuilder b, uint n);
    [DllImport(Nv)]
    static extern int nvmlSystemGetDriverVersion(StringBuilder b, uint n);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetTemperature(IntPtr d, uint type, out uint t);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetUtilizationRates(IntPtr d, out Util u);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetMemoryInfo(IntPtr d, out Mem m);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetPowerUsage(IntPtr d, out uint mw);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr d, out uint mw);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetFanSpeed(IntPtr d, out uint percent);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetClockInfo(IntPtr d, uint type, out uint mhz);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetPerformanceState(IntPtr d, out uint p);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr d, out ulong mask);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr d, out uint gen);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr d, out uint w);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetPcieReplayCounter(IntPtr d, out uint count);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetPcieThroughput(IntPtr d, uint direction, out uint kb);
    class Sample
    {
        internal long at;
        internal string data;
        internal string quality;
        internal Sample(string x, string q = "ok")
        {
            quality = q;
            data = x;
            at = Mono.ElapsedMilliseconds;
        }
    }

    static volatile Sample gpu, processes;
    static volatile bool active;
    static volatile string phase = "starting";
    const string GpuHead = "nvml_rc;gpu_C;gpu_pct;memctrl_pct;vram_used_MiB;vram_total_MiB;board_W;limit_W;fan_target_pct;core_MHz;mem_MHz;pstate;reason_mask;thermal_limit;power_brake;pcie_gen;pcie_lanes;replays;tx_KiBs;rx_KiBs";
    const string ProcessHead = "game;pid;private_MiB;working_MiB;handles;dwm_pids;dwm_private_MiB;dwm_working_MiB;dwm_handles";
    static string Empty(string head)
    {
        return new string (';', head.Count(x => x == ';'));
    }

    static string Val(int rc, ulong n)
    {
        return rc == 0 ? n.ToString() : "";
    }

    static string Watt(int rc, uint n)
    {
        return rc == 0 ? (n / 1000.0).ToString("F2") : "";
    }

    static void Gpu()
    {
        bool init = false;
        IntPtr d = IntPtr.Zero;
        int last = -1;
        uint? prevReplay = null;
        for (;;)
        {
            long begin = Mono.ElapsedMilliseconds;
            int rc = 0;
            var tr = new ApiTrace();
            if (!init)
            {
                phase = "init";
                rc = tr.Add("Init_v2", nvmlInit_v2());
                init = rc == 0;
            }

            if (init && d == IntPtr.Zero)
            {
                phase = "adapter";
                rc = tr.Add("HandleByIndex_v2", nvmlDeviceGetHandleByIndex_v2(0, out d));
                if (rc == 0 && last != 15)
                {
                    var name = new StringBuilder(128);
                    var ver = new StringBuilder(96);
                    nvmlDeviceGetName(d, name, 128);
                    nvmlSystemGetDriverVersion(ver, 96);
                    Note("adapter", name + " driver=" + ver);
                }
            }

            string[] data = new string[GpuHead.Split(';').Length];
            if (rc == 0 && d != IntPtr.Zero)
            {
                Util u;
                Mem m;
                uint n;
                ulong mask;
                phase = "temperature";
                rc = tr.Add("Temperature", nvmlDeviceGetTemperature(d, 0, out n));
                data[1] = Val(rc, n);
                if (rc == 0)
                {
                    phase = "util";
                    int a = tr.Add("UtilizationRates", nvmlDeviceGetUtilizationRates(d, out u));
                    data[2] = Val(a, u.gpu);
                    data[3] = Val(a, u.mem);
                    phase = "memory";
                    int b = tr.Add("MemoryInfo", nvmlDeviceGetMemoryInfo(d, out m));
                    data[4] = Val(b, m.used >> 20);
                    data[5] = Val(b, m.total >> 20);
                    phase = "power";
                    int c = tr.Add("PowerUsage", nvmlDeviceGetPowerUsage(d, out n));
                    data[6] = Watt(c, n);
                    phase = "power_limit";
                    data[7] = Watt(tr.Add("EnforcedPowerLimit", nvmlDeviceGetEnforcedPowerLimit(d, out n)), n);
                    phase = "fan";
                    data[8] = Val(tr.Add("FanSpeed", nvmlDeviceGetFanSpeed(d, out n)), n);
                    phase = "clock";
                    data[9] = Val(tr.Add("ClockInfo0", nvmlDeviceGetClockInfo(d, 0, out n)), n);
                    phase = "mem_clock";
                    data[10] = Val(tr.Add("ClockInfo2", nvmlDeviceGetClockInfo(d, 2, out n)), n);
                    phase = "pstate";
                    data[11] = Val(tr.Add("PerformanceState", nvmlDeviceGetPerformanceState(d, out n)), n);
                    phase = "limit";
                    if (tr.Add("Throttle", nvmlDeviceGetCurrentClocksThrottleReasons(d, out mask)) == 0)
                    {
                        data[12] = "0x" + mask.ToString("X");
                        data[13] = (mask & 96) != 0 ? "1" : "0";
                        data[14] = (mask & 128) != 0 ? "1" : "0";
                    }

                    phase = "pcie";
                    data[15] = Val(tr.Add("CurrPcieLinkGeneration", nvmlDeviceGetCurrPcieLinkGeneration(d, out n)), n);
                    phase = "width";
                    data[16] = Val(tr.Add("CurrPcieLinkWidth", nvmlDeviceGetCurrPcieLinkWidth(d, out n)), n);
                    phase = "replay";
                    int replay = tr.Add("PcieReplayCounter", nvmlDeviceGetPcieReplayCounter(d, out n));
                    data[17] = Val(replay, n);
                    if (replay == 0)
                    {
                        if (prevReplay.HasValue && n != prevReplay.Value)
                            Note("replay", "old=" + prevReplay + " new=" + n);
                        prevReplay = n;
                    }

                    phase = "tx";
                    data[18] = Val(tr.Add("PcieThroughput0", nvmlDeviceGetPcieThroughput(d, 0, out n)), n);
                    phase = "rx";
                    data[19] = Val(tr.Add("PcieThroughput1", nvmlDeviceGetPcieThroughput(d, 1, out n)), n);
                }
            }

            phase = "publish";
            if (tr.lost)
            {
                rc = 15;
                Array.Clear(data, 1, data.Length - 1);
            }

            string state = CheckApi(tr, false);
            if (rc != 0 && rc != 15)
                state = "unavailable";
            phase = "idle";
            data[0] = rc.ToString();
            gpu = new Sample(string.Join(";", data), state);
            if (rc != last)
            {
                Note("nvml", "rc=" + rc);
                last = rc;
            }

            if (rc != 0)
                d = IntPtr.Zero;
            Interlocked.Exchange(ref adapter, d);
            Thread.Sleep((int)Math.Max(100, (Detail ? 750 : 4000) - (Mono.ElapsedMilliseconds - begin)));
        }
    }
}
