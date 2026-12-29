using System;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;

internal static partial class Recorder
{
    // Run in the interactive session. A second, independent heartbeat distinguishes
    // a nonresponsive compositor API from a complete stop of user-mode logging.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Timing
    {
        public uint size, rateNum, rateDen;
        public ulong period, composeRate, vblank, refresh;
        public uint dxRefresh;
        public ulong composedAt, frame;
        public uint dxPresent;
        public ulong refreshFrame, submitted;
        public uint dxSubmitted;
        public ulong confirmed;
        public uint dxConfirmed;
        public ulong refreshConfirmed;
        public uint dxRefreshConfirmed;
        public ulong late;
        public uint outstanding;
        public ulong first, second, third, fourth, fifth, sixth, seventh, displayed, complete, pending, available,
            dropped, missed, nextDisplayed, nextPresented, refreshesDisplayed, refreshesPresented, started, received,
            drawn, empty;
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref Timing t);
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    struct Mode
    {
        [FieldOffset(68)]
        public ushort size;
        [FieldOffset(168)]
        public uint bpp;
        [FieldOffset(172)]
        public uint width;
        [FieldOffset(176)]
        public uint height;
        [FieldOffset(184)]
        public uint hz;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplaySettingsW(string name, int current, ref Mode mode);
    const string DisplayHead = "monitors;width;height;bits_per_pixel;mode_Hz;dwm_rc;dwm_Hz;dwm_frame;dwm_confirmed;dwm_late;dwm_outstanding;dwm_api_ms";
    static volatile Sample timing;
    static volatile string timingPhase = "starting";
    static void Dwm()
    {
        for (;;)
        {
            long start = Mono.ElapsedMilliseconds;
            timingPhase = "mode";
            Mode m = new Mode
            {
                size = 220
            };
            string mode = GetSystemMetrics(80) + ";" + (EnumDisplaySettingsW(null, -1, ref m) ? string.Join(";", m.width,
                m.height, m.bpp, m.hz) : ";;;");
            Timing t = new Timing
            {
                size = (uint)Marshal.SizeOf(typeof(Timing))
            };
            timingPhase = "DwmGetCompositionTimingInfo";
            long call = Stopwatch.GetTimestamp();
            int rc = DwmGetCompositionTimingInfo(IntPtr.Zero, ref t);
            double elapsed = (Stopwatch.GetTimestamp() - call) * 1000.0 / Stopwatch.Frequency;
            timing = new Sample(mode + ";" + rc.ToString("X") + ";" + (rc == 0 ? string.Join(";",
                t.rateDen == 0 ? "" : ((double)t.rateNum / t.rateDen).ToString("F3"), t.frame, t.confirmed, t.late,
                t.outstanding) : ";;;;") + ";" + elapsed.ToString("F2"));
            timingPhase = "idle";
            Thread.Sleep((int)Math.Max(100, (Detail ? 950 : 4000) - (Mono.ElapsedMilliseconds - start)));
        }
    }

    static volatile Sample gameRead;
    static void Heartbeat()
    {
        const string head = "local_time;uptime_ms;interval_ms;game_reader_age_ms;process_age_ms;game;pid;dwm_pid;windows_session_display;dwm_stage;display_age_ms;" + DisplayHead;
        long prev = -1;
        bool wasStale = false;
        for (;;)
        {
            long t = Mono.ElapsedMilliseconds;
            var p = processes;
            var a = timing;
            var b = gameRead;
            string[] names = (p == null ? Empty(ProcessHead) : p.data).Split(';');
            bool stale = (a == null ? t : t - a.at) > (Detail ? 6600 : 12000);
            if (stale != wasStale)
            {
                Note("compositor", stale ? "stalled on " + timingPhase : "resumed");
                wasStale = stale;
            }

            Row("desktop", head, string.Join(";", Stamp(), GetTickCount64(), prev < 0 ? 0 : t - prev,
                b == null ? -1 : Math.Max(0, t - b.at), p == null ? -1 : Math.Max(0, t - p.at), names[0], names[1],
                names[5], PowerState(), timingPhase, WithAge(a, DisplayHead, t)));
            prev = t;
            Thread.Sleep((int)Math.Max(100, (Detail || stale ? 1000 : 5000) - (Mono.ElapsedMilliseconds - t)));
        }
    }
}
