using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;

internal static partial class Recorder
{
    const string FastHead = "instant_W;sampled_peak_W;fast_n;core_min_MHz;core_max_MHz;reason_or;fan0_rpm;fan1_rpm";
    [StructLayout(LayoutKind.Sequential)]
    struct NvField
    {
        public uint id, scope;
        public long at, latency;
        public int type, rc;
        public ulong value;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Fan
    {
        public uint version, index, rpm;
    }

    [DllImport(Nv)]
    static extern int nvmlDeviceGetFieldValues(IntPtr d, int n, ref NvField f);
    [DllImport(Nv)]
    static extern int nvmlDeviceGetFanSpeedRPM(IntPtr d, ref Fan f);
    class Point
    {
        internal long at;
        internal uint? mw, clock;
        internal ulong? mask;
    }

    static readonly Queue<Point> points = new Queue<Point>();
    static volatile Sample fast;
    static volatile string fastStage = "starting";
    static IntPtr adapter;
    static bool hasFields = true, hasRpm = true;
    static string Rpm(IntPtr d, uint i, out int? rc)
    {
        rc = null;
        if (!hasRpm)
            return "";
        try
        {
            Fan f = new Fan
            {
                version = 0x100000c,
                index = i
            };
            rc = nvmlDeviceGetFanSpeedRPM(d, ref f);
            return Val(rc.Value, f.rpm);
        }
        catch (EntryPointNotFoundException)
        {
            hasRpm = false;
            return "";
        }
    }

    static string PointSummary(long now)
    {
        while (points.Count > 0 && now - points.Peek().at >= 1000)
            points.Dequeue();
        if (points.Count == 0)
            return Empty(FastHead.Substring(0, FastHead.IndexOf(";fan0")));
        var watts = points.Select(x => x.mw);
        var clocks = points.Select(x => x.clock);
        var reasons = points.Where(x => x.mask.HasValue).Select(x => x.mask.Value).ToArray();
        uint? end = watts.Last(), peak = watts.Max();
        return string.Join(";", end.HasValue ? Watt(0, end.Value) : "", peak.HasValue ? Watt(0, peak.Value) : "",
            watts.Count(x => x.HasValue), clocks.Min(), clocks.Max(), reasons.Length == 0 ? "" : "0x" +
            reasons.Aggregate(0UL, (a, b) => a | b).ToString("X"));
    }

    // A separate sampler keeps a one-second rolling window, without blocking the main log.
    static void Rapid()
    {
        string fan0 = "", fan1 = "";
        long fanAt = -1;
        IntPtr last = IntPtr.Zero;
        for (;;)
        {
            long start = Mono.ElapsedMilliseconds;
            IntPtr d = Interlocked.CompareExchange(ref adapter, IntPtr.Zero, IntPtr.Zero);
            if (last != d)
            {
                points.Clear();
                last = d;
                fanAt = -1;
                fan0 = fan1 = "";
            }

            if (d == IntPtr.Zero)
            {
                fastStage = "waiting";
                Thread.Sleep(250);
                continue;
            }

            Point p = new Point();
            uint n;
            ulong mask;
            string stamp = Stamp();
            ulong up = GetTickCount64();
            var tr = new ApiTrace();
            fastStage = "instant";
            NvField f = new NvField
            {
                id = 186
            };
            int? call = null, field = null, r0 = null, r1 = null;
            if (hasFields)
            {
                try
                {
                    call = tr.Add("field", nvmlDeviceGetFieldValues(d, 1, ref f));
                    if (call == 0)
                    {
                        field = tr.Add("instant", f.rc);
                        if (f.rc == 0 && f.type == 1)
                            p.mw = (uint)f.value;
                    }
                }
                catch (EntryPointNotFoundException)
                {
                    hasFields = false;
                }
            }

            fastStage = "core";
            int clock = tr.Add("core", nvmlDeviceGetClockInfo(d, 0, out n));
            if (clock == 0)
                p.clock = n;
            fastStage = "mask";
            int reason = tr.Add("mask", nvmlDeviceGetCurrentClocksThrottleReasons(d, out mask));
            if (reason == 0)
                p.mask = mask;
            if (start >= fanAt)
            {
                fastStage = "rpm0";
                fan0 = Rpm(d, 0, out r0);
                if (r0.HasValue)
                    tr.Add("rpm0", r0.Value);
                fastStage = "rpm1";
                fan1 = Rpm(d, 1, out r1);
                if (r1.HasValue)
                    tr.Add("rpm1", r1.Value);
                fanAt = start + 950;
            }

            p.at = Mono.ElapsedMilliseconds;
            fastStage = "publish";
            string state = CheckApi(tr, true);
            if (tr.lost || tr.max >= 200)
            {
                points.Clear();
                fan0 = fan1 = "";
            }
            else
                points.Enqueue(p);
            fast = new Sample(PointSummary(p.at) + ";" + fan0 + ";" + fan1, state);
            PushRaw(string.Join(";", stamp, up, p.at - start, p.mw.HasValue ? Watt(0, p.mw.Value) : "", p.clock,
                p.mask.HasValue ? "0x" + p.mask.Value.ToString("X") : "", r0.HasValue ? fan0 : "",
                r1.HasValue ? fan1 : "", call, field, clock, reason, r0, r1, field == 0 ? f.latency.ToString() : "",
                field == 0 ? f.at.ToString() : "", tr.slowest, tr.max, state));
            fastStage = "idle";
            Thread.Sleep((int)Math.Max(60, (Detail ? 200 : 4000) - (Mono.ElapsedMilliseconds - start)));
        }
    }
}
