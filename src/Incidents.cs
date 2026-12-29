using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

internal static partial class Recorder
{
    // Index anomalies without duplicating long rows. Retain one-second sampling during recovery.
    static long until;
    static bool Detail
    {
        get
        {
            return active || Mono.ElapsedMilliseconds < Interlocked.Read(ref until);
        }
    }

    static readonly Dictionary<string, long> marked = new Dictionary<string, long>();
    static void Mark(string category, string context, DateTimeOffset when)
    {
        long now = Mono.ElapsedMilliseconds;
        lock (marked)
        {
            Interlocked.Exchange(ref until, now + 120000);
            long prev;
            if (marked.TryGetValue(category, out prev) && now - prev < 30000)
                return;
            marked[category] = now;
        }

        Row("incidents", "local_time;kind;look_from;look_to;details", string.Join(";",
            when.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"), category,
            when.AddMinutes(-2).ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"),
            when.AddMinutes(2).ToString("yyyy-MM-ddTHH:mm:ss.fffzzz"), Clean(context)));
    }

    static void Signal(string code, string text)
    {
        if (!Desktop && (code == "nvml" || code == "gpu_sampler"))
            Interlocked.Increment(ref nodeRequest);
        if (code == "nvml" && text != "rc=0" || code == "replay" || (code == "compositor" || code == "gpu_sampler") &&
            text.StartsWith("stalled"))
            Mark(code, text, DateTimeOffset.Now);
        if ((code == "UE" || code == "Vodka" || code == "VodkaCrash") &&
            System.Text.RegularExpressions.Regex.IsMatch(text,
            @"0x887A|GPU failure|device remov|DXGI_ERROR|card wait ended|GPU (?:crash|timeout|hang|lost)|out of (?:video )?memory|Fatal error", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            Mark("game_error", text, DateTimeOffset.Now);
    }

    static void EventSignal(string src, int id, string text, bool history, DateTimeOffset when, long? record)
    {
        if (!history && (src == "nvlddmkm" || src == "Display" || src == "Microsoft-Windows-DxgKrnl"))
            Interlocked.Increment(ref nodeRequest);
        if (history && (DateTimeOffset.Now - when).TotalMinutes < 5 && src == "Microsoft-Windows-DxgKrnl" &&
            (id == 456 || id == 457))
            Mark("display_boot", src + " id=" + id + " record=" + record + " " + text, when);
        if (history && !(id == 41 && src == "Microsoft-Windows-Kernel-Power" &&
            (DateTimeOffset.Now - when).TotalMinutes < 10))
            return;
        string tag = "";
        if (src == "nvlddmkm" || src == "Display" || src == "Microsoft-Windows-DxgKrnl")
            tag = "display";
        else if (src == "Microsoft-Windows-Kernel-Power" && id == 41)
            tag = "unexpected_boot";
        else if (src == "volmgr" && id != 162)
            tag = "volmgr";
        else if (src.Contains("WHEA"))
            tag = "hardware_event";
        else if (src == "disk" || src == "storahci" || src == "stornvme" || src.Contains("StorPort") && (id == 549 ||
            text.Contains("Error recovery") || text.Contains("Port reset")))
            tag = "storage";
        else if (src == "Application Error" || src == "Application Hang" || src == "Dwminit" ||
            src == "Desktop Window Manager")
            tag = text.StartsWith("dwm", StringComparison.OrdinalIgnoreCase) || src == "Dwminit" ||
                src == "Desktop Window Manager" ? "dwm" : "application";
        else if (src == "Windows Error Reporting" || src == "Microsoft-Windows-WER-SystemErrorReporting")
            tag = "windows_error";
        else if (src.Contains("Resource-Exhaustion"))
            tag = "memory";
        if (tag != "")
            Mark(tag, src + " id=" + id + " record=" + record + " " + text, when);
    }

    static bool Reuse(string path, string header)
    {
        if (!File.Exists(path))
            return true;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            return false;
        using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (f.Length == 0)
                return true;
            if (f.Length >= 8388608)
                return false;
            f.Seek(-1, SeekOrigin.End);
            if (f.ReadByte() != 10)
                return false;
            f.Seek(0, SeekOrigin.Begin);
            var expected = Utf.GetBytes(header + "\r\n");
            var actual = new byte[expected.Length];
            return f.Read(actual, 0, actual.Length) == actual.Length && actual.SequenceEqual(expected);
        }
    }

    static void Previous(string kind)
    {
        try
        {
            foreach (var f in new DirectoryInfo(Dir).GetFiles("gdr-" + kind +
                "-*.csv").OrderByDescending(x => x.LastWriteTimeUtc).Take(4))
            {
                if ((f.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                using (var s = f.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    s.Position = Math.Max(0, s.Length - 32768);
                    byte[] bytes = new byte[32768];
                    int n = s.Read(bytes, 0, bytes.Length);
                    string[] lines = Utf.GetString(bytes, 0, n).Split('\n');
                    for (int j = lines.Length - 2; j >= 0; j--)
                    {
                        string[] fields = lines[j].TrimEnd('\r').Split(';');
                        DateTimeOffset when;
                        ulong uptime;
                        if (fields.Length < 8 || !DateTimeOffset.TryParse(fields[0], out when) ||
                            !ulong.TryParse(fields[1], out uptime))
                            continue;
                        string msg = "previous=" + fields[0] + " previous_uptime_ms=" + uptime + " now_uptime_ms=" +
                            GetTickCount64() + " file=" + f.Name;
                        Note("previous_sample", msg);
                        if (uptime > GetTickCount64())
                            Mark("previous_session_end", msg, when);
                        return;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Note("previous_error", e.GetType().Name);
        }
    }
}
