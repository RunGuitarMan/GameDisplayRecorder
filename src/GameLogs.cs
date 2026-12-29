using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Runtime.InteropServices;

internal static partial class Recorder
{
    // Interactive, unelevated half. Reads only game-specific data in this user's profile.
    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int i);
    class Tail
    {
        readonly string path, tag;
        long pos = -1, created = -1, modified = -1;
        string carry = "";
        internal Tail(string p, string t)
        {
            path = p;
            tag = t;
        }

        internal void Read()
        {
            try
            {
                var fi = new FileInfo(path);
                if (!fi.Exists || (fi.Attributes & FileAttributes.ReparsePoint) != 0)
                    return;
                if (pos == fi.Length && modified == fi.LastWriteTimeUtc.Ticks)
                    return;
                if (created != fi.CreationTimeUtc.Ticks || pos > fi.Length || (pos == fi.Length &&
                    modified != fi.LastWriteTimeUtc.Ticks))
                {
                    pos = -1;
                    carry = "";
                    created = fi.CreationTimeUtc.Ticks;
                }

                bool history = pos < 0;
                modified = fi.LastWriteTimeUtc.Ticks;
                if (history && fi.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-12))
                {
                    pos = fi.Length;
                    return;
                }

                using (var f = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    if (pos < 0)
                        pos = Math.Max(0, f.Length - 3145728);
                    if (f.Length - pos > 4194304)
                    {
                        pos = f.Length - 4194304;
                        carry = "";
                        Note("tail_gap", tag);
                    }

                    f.Position = pos;
                    byte[] b = new byte[(int)Math.Min(4194304, Math.Max(0, f.Length - pos))];
                    int n = f.Read(b, 0, b.Length);
                    pos += n;
                    string content = carry + Utf.GetString(b, 0, n);
                    int end = content.LastIndexOf('\n');
                    carry = content.Substring(end + 1);
                    if (carry.Length > 50000)
                        carry = "";
                    if (end < 0)
                        return;
                    foreach (string s in content.Substring(0, end).Split('\n'))
                    {
                        if (s.Length > 50000)
                            continue;
                        string info = tag == "UE" ? Unreal(s) : Vodka(s);
                        if (!string.IsNullOrEmpty(info))
                            Note((history ? "prior_" : "") + tag, Pick(s,
                                @"20\d\d[-.]\d\d[-.]\d\d[ T-]\d\d[:.]\d\d[:.]\d\d(?:[.:]\d+Z?)?", 33) + " " + info);
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    static string Fields(string s, string pattern)
    {
        return string.Join(" ", Regex.Matches(s, pattern,
            RegexOptions.IgnoreCase).Cast<Match>().Take(90).Select(m => m.Value));
    }

    static string Vodka(string s)
    {
        if (s.Contains(" INFO vodka: vodka build version="))
            return "game started";
        if (s.StartsWith("[stdout] console"))
            return Pick(s, @"(?:Xbox )?Series [XS]|PS5 Pro", 32);
        if (s.StartsWith("[stdout] settings") && s.Contains("options set:"))
            return "settings " + Fields(s.Substring(s.IndexOf("options set:")), @"\b[a-z_0-9]{2,44}=[a-z0-9%.+-]{1,28}");
        if (s.Contains("card memory summary"))
            return "memory " + Fields(s,
                @"\b(?:card_mb|budget_mb|target_mb|ram_mb|committed_mb|pc_ram_free_mb|pc_commit_free_mb|budget_samples|min_headroom_mb|at_budget_samples|over_target_samples|window_refused|level)=\d+");
        if (s.Contains(" fps,") && s.Contains("draws/frame"))
            return Fields(s, @"\d+(?:\.\d+)? (?:fps|draws/frame|ms/frame)");
        if (s.Contains("card wait ended") || s.Contains("GPU device removed") || s.Contains("host GPU failure") ||
            s.Contains("GPU failure (") || s.Contains("device removal:") || s.Contains("device removed:") ||
            s.Contains("0x887A") || s.StartsWith("unix time ") || s.Contains("Play finished") ||
            s.Contains("DXGI_ERROR_") || s.Contains("out of memory") || s.Contains("DLSS frame generation: on") ||
            s.Contains("G-buffer conversion pass ready"))
        {
            return "signal " + Fields(s,
                @"(?:unix time \d+|process \d+|card wait ended|ms=\d+|host GPU failure|GPU failure|device remov(?:al|ed)|\d+ submissions|\d+ lists|no page fault recorded|DRED returned no command lists|0x[0-9a-f]{8}|DXGI_ERROR_[A-Z_]+|Play finished|out of memory|DLSS frame generation: on|G-buffer conversion pass ready)");
        }

        return "";
    }

    static string Unreal(string s)
    {
        if (!Regex.IsMatch(s,
            @"DXGI_ERROR|GPU (?:crash|timeout|hang|lost)|device (?:removed|lost|hung)|DRED:|Fatal error|EXCEPTION_ACCESS_VIOLATION|LogD3D12RHI: Error|out of (?:video )?memory|Driver Version:|LogRHI:.*NVIDIA GeForce|RHI Selected|0x887A|D3D device", RegexOptions.IgnoreCase))
            return "";
        return Fields(s, @"DXGI_ERROR_[A-Z_]+|0x[0-9a-f]{8}|GPU (?:crash|timeout|hang|lost)|device (?:removed|lost|hung)|DRED|Fatal error|EXCEPTION_ACCESS_VIOLATION|LogD3D12RHI: Error|out of (?:video )?memory|Driver Version: [0-9.]+|NVIDIA GeForce RTX [0-9A-Za-z ]+|D3D1[12]|D3D device|page fault|[0-9.]+ (?:ms|seconds|MB|GB)");
    }

    static DateTime CheckSmall(string path, DateTime last, string tag)
    {
        try
        {
            var f = new FileInfo(path);
            if (!f.Exists || f.LastWriteTimeUtc == last || f.Length > 262144 ||
                (f.Attributes & FileAttributes.ReparsePoint) != 0)
                return last;
            string txt;
            using (var sr = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete)))
            {
                char[] b = new char[262144];
                int n = sr.ReadBlock(b, 0, b.Length);
                txt = new string (b, 0, n);
            }

            string x = tag == "VRAM" ? Fields(txt.Replace("\"", ""),
                @"\b(?:driverVersion|console|resolution|upscalerMode|rayReconstruction|frameGeneration|bvhQuality|textureDetail|proDetail|peakUsedMb|medianUsedMb|medianBudgetMb|maxPressureLevel|overTargetSamples|totalSamples):[a-z0-9.\-]+") : Fields(txt, @"(?m)^(?:DLSSMode|DLSSGMode|ReflexMode|FrameRateLimit|bUseVSync|ResolutionSize[XY]|sg\.\w+Quality)=[a-z0-9.\-]+");
            if (x.Length > 0)
            {
                Note(tag, f.LastWriteTimeUtc.ToString("s") + "Z " + x);
                return f.LastWriteTimeUtc;
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return last;
    }

    static void Games()
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "app.skuza.vodka");
        string game = Path.Combine(root, @"data\7952987A");
        string ue = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"Predecessor\Saved");
        Note("start", "v2.2 game logs and display mode");
        Previous("desktop");
        PowerMonitor();
        Start("driver_startup", DriverStartup);
        Start("user_process", Processes);
        Start("timing", Dwm);
        Start("heartbeat", Heartbeat);
        Start("hwinfo", Hwi);
        Tail[] inputs =
        {
            new Tail(Path.Combine(root, @"logs\launcher.log"), "Vodka"),
            new Tail(Path.Combine(game, "crashes.log"), "VodkaCrash"),
            new Tail(Path.Combine(ue, @"Logs\Predecessor.log"), "UE")
        };
        DateTime mem = DateTime.MinValue, a = mem, b = mem;
        string screen = "";
        for (;;)
        {
            try
            {
                string now = GetSystemMetrics(80) + " display(s) " + GetSystemMetrics(0) + "x" + GetSystemMetrics(1);
                if (screen != now)
                {
                    Note("display", now);
                    screen = now;
                }

                foreach (var f in inputs)
                    f.Read();
                mem = CheckSmall(Path.Combine(game, "vram-observed.json"), mem, "VRAM");
                a = CheckSmall(Path.Combine(ue, @"Config\Windows\GameUserSettings.ini"), a, "UE_config");
                b = CheckSmall(Path.Combine(ue, @"Config\WindowsClient\GameUserSettings.ini"), b, "UE_config");
            }
            catch (Exception e)
            {
                Note("error", "games " + e.GetType().Name);
            }

            gameRead = new Sample("");
            Thread.Sleep(1200);
        }
    }
}
