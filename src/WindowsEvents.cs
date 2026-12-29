using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics.Eventing.Reader;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

internal static partial class Recorder
{
    static string Pick(string x, string pattern, int max)
    {
        var m = Regex.Match(x, pattern, RegexOptions.IgnoreCase);
        return m.Success ? m.Value.Substring(0, Math.Min(max, m.Value.Length)) : "";
    }

    static readonly HashSet<string> Seen = new HashSet<string>();
    static readonly object eventLock = new object ();
    static void Capture(EventRecord ev, bool history)
    {
        string src = ev.ProviderName ?? "";
        string log = ev.LogName ?? "";
        int id = ev.Id;
        string text = "";
        var d = ev.Properties.Select(x => x.Value).ToArray();
        Func<int, string> get = i => i >= 0 && i < d.Length && d[i] != null &&
            !(d[i] is byte[]) ? Convert.ToString(d[i]) : "";
        string raw = string.Join(" ", Enumerable.Range(0, Math.Min(40, d.Length)).Select(get));
        if (log == "Application")
        {
            if (src == "Application Error" || src == "Application Hang")
            {
                if (!Regex.IsMatch(get(0),
                    @"^(dwm|vodka|vodka-launcher|Predecessor(Client[\w-]*)?|GTA5_Enhanced|nvcontainer)\.exe$",
                    RegexOptions.IgnoreCase))
                    return;
                text = get(0) + (id == 1000 ? " module=" + Path.GetFileName(get(3)) + " exception=" + get(6) +
                    " offset=" + get(7) : " hung");
            }
            else if (src == "Windows Error Reporting")
            {
                if (!Regex.IsMatch(get(2), @"^(LiveKernelEvent|BlueScreen)$") && !Regex.IsMatch(get(5),
                    @"^(dwm|vodka|Predecessor[\w-]*)\.exe$", RegexOptions.IgnoreCase))
                    return;
                text = get(2) + " " + string.Join(" ", Enumerable.Range(5, 8).Select(get));
            }
            else if (src == "Dwminit" || src == "Desktop Window Manager")
                text = raw;
            else
                return;
        }
        else if (src == "Microsoft-Windows-Kernel-Power")
        {
            if (id == 41)
                text = "bugcheck=" + get(0) + " arg1=" + get(1) + " power_button_filetime=" + get(6) + " long_press=" +
                    get(15);
            else if (id != 42 && id != 107 && id != 109 && id != 86 && id != 125)
                return;
        }
        else if (src == "Microsoft-Windows-WHEA-Logger" || log.Contains("Kernel-WHEA"))
        {
            byte[] b = d.OfType<byte[]>().FirstOrDefault();
            string hex = b == null ? Pick(raw, @"[A-F0-9]{64,}", 1600) : BitConverter.ToString(b, 0, Math.Min(800,
                b.Length)).Replace("-", "");
            text = "hardware " + Pick(raw, @"(?:PCI\\VEN_|WDS100|STORPORT|nvlddmkm)[A-Z0-9&\\_ -]*", 70) + " record=" +
                hex;
        }
        else if (src == "Microsoft-Windows-StorPort" || log.Contains("Storage-Storport"))
        {
            if (id != 548 && id != 549)
                return;
            if (!Regex.IsMatch(raw, "storahci|WDS100T2|Samsung SSD", RegexOptions.IgnoreCase))
                return;
            if (id == 549 && get(16) == "26" && get(24) == "0x0")
                return;
            var xml = new XmlDocument();
            xml.XmlResolver = null;
            xml.LoadXml(ev.ToXml());
            foreach (XmlNode n in xml.GetElementsByTagName("Data"))
            {
                var a = n.Attributes["Name"];
                if (a == null || !Regex.IsMatch(a.Value,
                    @"^(MiniportName|MiniportEventDescription|ProductId|PathID|PortNumber|Command|LBA|SrbStatus|SenseKey|AddSenseQ?|RequestDuration_ms|Parameter[123](Name|Value))$"))
                    continue;
                text += a.Value + "=" + n.InnerText + " ";
            }
        }
        else if (src == "Microsoft-Windows-Kernel-PnP" || log.Contains("Kernel-PnP"))
        {
            if (!Regex.IsMatch(raw, @"VEN_10DE|VEN_8086&DEV_(?:A780|A70D)|^DISPLAY\\|nvlddmkm|stornvme|WDS100T2",
                RegexOptions.IgnoreCase))
                return;
            text = Pick(raw, @"(?:PCI\\VEN_|DISPLAY\\|nvlddmkm|stornvme|WDS100T2)[A-Z0-9&_\\.-]*", 76);
            if (Regex.IsMatch(raw, @"VEN_10DE|VEN_8086&DEV_(?:A780|A70D)|nvlddmkm", RegexOptions.IgnoreCase))
            {
                var xml = new XmlDocument();
                xml.XmlResolver = null;
                xml.LoadXml(ev.ToXml());
                foreach (XmlNode n in xml.GetElementsByTagName("Data"))
                {
                    var attr = n.Attributes["Name"];
                    if (attr != null && Regex.IsMatch(attr.Value,
                        @"^(Problem|Status|ProblemStatus|ServiceName|DriverName|DriverVersion)$", RegexOptions.IgnoreCase))
                        text += " " + attr.Value + "=" + n.InnerText;
                }

                if (!history)
                    Interlocked.Increment(ref nodeRequest);
            }
        }
        else if (src == "Microsoft-Windows-Resource-Exhaustion-Detector" || log.Contains("Resource-Exhaustion"))
        {
            if (id == 1001 || id == 1002)
                return;
            text = "system memory event " + Pick(raw, @"[0-9]{5,}", 24);
        }
        else if (src == "nvlddmkm" || src == "Display" || src == "volmgr" || src == "disk" || src == "storahci" ||
            src == "stornvme" || src == "Microsoft-Windows-DxgKrnl" || src == "Microsoft-Windows-WER-SystemErrorReporting")
        {
            text = raw;
            if (src == "volmgr" || src == "disk" && id == 153)
                foreach (byte[] b in d.OfType<byte[]>())
                    text += " " + BitConverter.ToString(b);
        }
        else if (src == "EventLog" && (id == 6008 || id == 6005 || id == 6006))
        {
            text = get(0) + " " + get(1);
        }
        else if (src == "Microsoft-Windows-Kernel-Boot" && (id == 20 || id == 27))
            text = raw;
        else if (src == "Microsoft-Windows-Kernel-General" && (id == 12 || id == 13))
        {
            text = "boot/shutdown";
        }
        else if (src == "Microsoft-Windows-Kernel-Processor-Power" && id == 37)
        {
            text = "firmware limit";
        }
        else if (src == "User32" && id == 1074)
        {
            text = "shutdown request";
        }
        else
            return;
        string key = log + ":" + ev.RecordId;
        lock (eventLock)
        {
            if (Seen.Count > 16000)
                Seen.Clear();
            if (!Seen.Add(key))
                return;
        }

        string when = (ev.TimeCreated ?? DateTime.Now).ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffzzz");
        Row("events", "local_time;kind;source;event_id;record_id;details", when + ";" + (history ? "history" : "live") +
            ";" + Clean(src) + ";" + id + ";" + ev.RecordId + ";" + Clean(text));
        EventSignal(src, id, text, history, new DateTimeOffset(ev.TimeCreated ?? DateTime.Now), ev.RecordId);
    }

    static void Watch(string log, string selector)
    {
        string filter = "*[System[" + selector + "]]";
        using (var reset = new ManualResetEvent(false))
        using (var w = new EventLogWatcher(new EventLogQuery(log, PathType.LogName, filter)))
        {
            w.EventRecordWritten += (sender, args) =>
            {
                try
                {
                    if (args.EventException != null)
                    {
                        Note("channel_error", log + " " + args.EventException.Message);
                        reset.Set();
                        return;
                    }

                    using (var e = args.EventRecord)
                    {
                        if (e != null)
                            Capture(e, false);
                    }
                }
                catch (Exception ex)
                {
                    Note("decode", log + " " + ex.GetType().Name);
                }
            };
            w.Enabled = true;
            Note("watching", log);
            // Also recover nearby events persisted before the task came up, including the previous boot.
            var q = new EventLogQuery(log, PathType.LogName, "*[System[(" + selector +
                ") and TimeCreated[timediff(@SystemTime) <= 21600000]]]")
            {
                ReverseDirection = true
            };
            try
            {
                using (var r = new EventLogReader(q))
                {
                    for (int i = 0; i < 500; i++)
                    {
                        using (var e = r.ReadEvent())
                        {
                            if (e == null)
                                break;
                            Capture(e, true);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Note("history_error", log + " " + ex.GetType().Name);
            }

            reset.WaitOne();
        }
    }

    static void Channel(string log, string filter)
    {
        Start(log, () => Watch(log, filter));
    }
}
