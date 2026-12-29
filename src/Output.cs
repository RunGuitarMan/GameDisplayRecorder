using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal static partial class Recorder
{
    const string Root = @"C:\ProgramData\GameDisplayRecorder";
    static readonly Stopwatch Mono = Stopwatch.StartNew();
    static string Dir;
    static readonly object Sync = new object ();
    static readonly UTF8Encoding Utf = new UTF8Encoding(false);
    static string Stamp()
    {
        return DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz");
    }

    static readonly Dictionary<string, string> Paths = new Dictionary<string, string>();
    static string Day = "";
    static long cleanupAt = -1;
    static bool HasRoom = true;
    static bool Desktop;
    static void KeepBounded()
    {
        if (Mono.ElapsedMilliseconds < cleanupAt)
            return;
        cleanupAt = Mono.ElapsedMilliseconds + 300000;
        try
        {
            long total = 0;
            var entries = new DirectoryInfo(Dir).GetFiles("gdr-*.csv").Where(x => Regex.IsMatch(x.Name,
                @"^gdr-(metrics|events|games|desktop|incidents|hwinfo|nodes|fast|sessions)-[0-9]{8}-[0-9]{3,6}\.csv$")).OrderByDescending(x => x.LastWriteTimeUtc);
            foreach (var f in entries)
            {
                if ((f.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                total += f.Length;
                if ((f.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-14) || total > (Desktop ? 96L : 384L) * 1048576) &&
                    !Paths.ContainsValue(f.FullName))
                {
                    try
                    {
                        f.Delete();
                    }
                    catch
                    {
                    }
                }
            }

            HasRoom = new DriveInfo("C").AvailableFreeSpace > 2L * 1024 * 1024 * 1024;
        }
        catch
        {
        }
    }

    static void Row(string kind, string header, string line)
    {
        lock (Sync)
        {
            try
            {
                string today = DateTime.Now.ToString("yyyyMMdd");
                if (today != Day)
                {
                    Paths.Clear();
                    Day = today;
                }

                KeepBounded();
                if (!HasRoom)
                    return;
                string path;
                if (!Paths.TryGetValue(kind, out path) || new FileInfo(path).Length >= 8388608)
                {
                    string prefix = "gdr-" + kind + "-" + Day + "-";
                    int seq = 0;
                    do
                    {
                        path = Path.Combine(Dir, prefix + (seq++).ToString("000") + ".csv");
                    }
                    while (!Reuse(path, header));
                    Paths[kind] = path;
                }

                using (var f = new FileStream(path, FileMode.Append, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    string data = (f.Length == 0 ? header + "\r\n" : "") + line + "\r\n";
                    byte[] buf = Utf.GetBytes(data);
                    f.Write(buf, 0, buf.Length);
                    f.Flush(true);
                }
            }
            catch
            {
                Paths.Remove(kind);
            }
        }
    }

    static string Clean(string s)
    {
        if (s == null)
            return "";
        s = Regex.Replace(s, @"[\x00-\x1f;]+", " ").Trim();
        if (s.Length > 2200)
            s = s.Substring(0, 2200);
        if (Regex.IsMatch(s, @"^[=+\-@]"))
            s = "'" + s;
        return s;
    }

    static void Note(string code, string text)
    {
        Row(Desktop ? "games" : "events", "local_time;kind;source;event_id;record_id;details", Stamp() + ";" + code +
            ";GDR;;;" + Clean(text));
        Signal(code, text);
    }

    static void Start(string name, ThreadStart action)
    {
        new Thread(delegate ()
        {
            for (;;)
            {
                try
                {
                    action();
                }
                catch (Exception e)
                {
                    Note("error", name + " " + e.GetType().Name + " " + e.HResult.ToString("X"));
                }

                Thread.Sleep(15000);
            }
        })
        {
            IsBackground = true,
            Name = name
        }.Start();
    }
}
