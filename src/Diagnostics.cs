// Independent collection of direct samples, separate from rolling aggregates.
using System;
using System.Linq;
using System.Threading;
using System.Collections.Generic;

internal static partial class Recorder
{
    const string RawColumns = "local_time;uptime_ms;elapsed_ms;instant_W;core_MHz;reason;fan0_rpm;fan1_rpm;field_call_rc;field_rc;core_rc;mask_rc;rpm0_rc;rpm1_rc;field_us;driver_time_us;slowest;slowest_ms;quality";
    static readonly Queue<string> rawQueue = new Queue<string>();
    static int rawOverrun;
    static void PushRaw(string row)
    {
        lock (rawQueue)
        {
            if (rawQueue.Count >= 100)
            {
                rawQueue.Dequeue();
                rawOverrun++;
            }

            rawQueue.Enqueue(row);
        }
    }

    static void FlushRaw()
    {
        string[] pending;
        int dropped;
        lock (rawQueue)
        {
            pending = rawQueue.ToArray();
            rawQueue.Clear();
            dropped = rawOverrun;
            rawOverrun = 0;
        }

        if (pending.Length > 0)
            Row("fast", RawColumns, string.Join("\r\n", pending));
        if (dropped > 0)
            Note("fast_overflow", "skipped=" + dropped);
    }

    static void RawLoop()
    {
        for (;;)
        {
            FlushRaw();
            Thread.Sleep(900);
        }
    }

    class ApiTrace
    {
        internal readonly long since = Mono.ElapsedMilliseconds;
        long step;
        internal string slowest = "", errors = "";
        internal long max;
        internal bool lost;
        internal ApiTrace()
        {
            step = since;
        }

        internal int Add(string api, int code)
        {
            long t = Mono.ElapsedMilliseconds, ms = t - step;
            step = t;
            if (ms > max)
            {
                slowest = api;
                max = ms;
            }

            if (code != 0)
                errors += (errors.Length == 0 ? "" : ",") + api + "=" + code;
            if (code == 15)
                lost = true;
            return code;
        }
    }

    static string prevSlowErrors = "", prevFastErrors = "";
    static long lastSlow = -10000, lastFast = -10000;
    static string CheckApi(ApiTrace t, bool rapid)
    {
        string prev = rapid ? prevFastErrors : prevSlowErrors;
        long now = Mono.ElapsedMilliseconds;
        bool changed = prev != t.errors;
        if (rapid)
            prevFastErrors = t.errors;
        else
            prevSlowErrors = t.errors;
        if (changed && t.lost)
        {
            Interlocked.Increment(ref nodeRequest);
            if (rapid)
                Mark("fast_gpu_lost", t.errors, DateTimeOffset.Now);
        }

        if (changed || (t.max >= 200 && now - (rapid ? lastFast : lastSlow) >= 5000))
        {
            if (rapid)
                lastFast = now;
            else
                lastSlow = now;
            Note(rapid ? "fast_api" : "gpu_api", "errors=" + (t.errors == "" ? "none" : t.errors) + " longest=" +
                t.slowest + " ms=" + t.max + " total_ms=" + (now - t.since));
        }

        return t.lost ? "lost" : t.max >= 200 ? "slow" : t.errors != "" ? "partial" : "ok";
    }

    static string Quality(Sample sample, long now, bool quick, bool high)
    {
        if (sample == null)
            return "missing";
        if (sample.quality == "lost" || sample.quality == "unavailable")
            return sample.quality;
        if (now - sample.at > (high ? (quick ? 850 : 1600) : 6500))
            return "stale";
        return sample.quality;
    }

    // Comparisons only use successful, current reads. No extrapolation across gaps.
    class LoadTracker
    {
        string session = "", loadStart = "", previousQuality = "";
        long entered, first = -1, previous = -1, loadedMs, runAt = -1, lastRow = -60000, lastGpu = -1;
        int count, n;
        bool confirmed, ever;
        internal const string Header = "local_time;uptime_ms;event;game;pid;session_local;elapsed_ms;load_start_local;load_delay_ms;loaded_ms;gpu_quality;gpu_C;gpu_pct;board_W;limit_W;core_MHz;vram_used_MiB;nvml_rc;sample_count";
        internal void Update(long now, Sample proc, Sample card, string quality, string stamp)
        {
            var p = proc == null ? new string[]
            {
                "",
                ""
            }

            : proc.data.Split(';');
            string next = String.IsNullOrEmpty(p[0]) || String.IsNullOrEmpty(p[1]) ? "" : p[0] + ";" + p[1];
            if (next != session)
            {
                if (session != "")
                    Emit(now, stamp, "process_end", quality, card);
                session = next;
                entered = now;
                first = previous = lastGpu = runAt = -1;
                loadedMs = 0;
                confirmed = ever = false;
                n = 0;
                count = 0;
                loadStart = "";
                previousQuality = "";
                sessionLocal = stamp;
            }

            if (session == "")
                return;
            bool usable = card != null && (quality == "ok" || quality == "partial");
            var f = card == null ? null : card.data.Split(';');
            double load, power;
            bool heavy = usable && f[0] == "0" && double.TryParse(f[2], out load) && load >= 90 && double.TryParse(f[6],
                out power) && power >= 180;
            bool fresh = usable && card.at != lastGpu;
            string kind = n == 0 ? "process_start" : quality != previousQuality ? "quality" : "";
            if (!usable || !heavy || (previous >= 0 && now - previous > 1800))
            {
                count = 0;
                runAt = -1;
                confirmed = false;
                previous = -1;
            }

            if (fresh && heavy)
            {
                if (previous >= 0)
                    loadedMs += now - previous;
                previous = now;
                if (runAt < 0)
                {
                    runAt = now;
                    runStamp = stamp;
                }

                count++;
                if (!confirmed && count >= 10 && now - runAt >= 8500)
                {
                    confirmed = true;
                    if (!ever)
                    {
                        first = runAt;
                        loadStart = runStamp;
                        kind = "first_load";
                        ever = true;
                    }
                }
            }

            if (card != null)
                lastGpu = card.at;
            n++;
            if (kind != "" || now - lastRow >= 30000)
                Emit(now, stamp, kind == "" ? "progress" : kind, quality, card);
            previousQuality = quality;
        }

        string sessionLocal, runStamp;
        void Emit(long now, string stamp, string kind, string quality, Sample card)
        {
            string[] f = card == null ? Empty(GpuHead).Split(';') : card.data.Split(';');
            bool ok = (quality == "ok" || quality == "partial") && f[0] == "0";
            Row("sessions", Header, string.Join(";", stamp, GetTickCount64(), kind, session, sessionLocal, now - entered,
                loadStart, first < 0 ? "" : (first - entered).ToString(), loadedMs, quality, ok ? f[1] : "",
                ok ? f[2] : "", ok ? f[6] : "", ok ? f[7] : "", ok ? f[9] : "", ok ? f[4] : "", f[0], n));
            lastRow = now;
        }
    }

    static readonly LoadTracker sessionTrace = new LoadTracker();
}
