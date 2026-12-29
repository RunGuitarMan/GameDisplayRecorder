// Isolated test of the recorder. Only touches files below the test scratch directory.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Diagnostics;

class Smoke
{
    const BindingFlags Any = BindingFlags.NonPublic | BindingFlags.Static;
    static void Check(bool yes, string what)
    {
        if (!yes)
            throw new Exception("Failed: " + what);
        Console.WriteLine("OK " + what);
    }

    static void Set(string name, object value)
    {
        typeof(Recorder).GetField(name, Any).SetValue(null, value);
    }

    static object Call(string method, params object[] args)
    {
        return typeof(Recorder).GetMethod(method, Any).Invoke(null, args);
    }

    public static void Main()
    {
        var dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "scratch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Set("Dir", dir);
        string old = Path.Combine(dir, "gdr-metrics-20001231-000.csv");
        string other = Path.Combine(dir, "untouched.csv");
        File.WriteAllText(old, "old");
        File.WriteAllText(other, "other");
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-17));
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddDays(-17));
        Call("KeepBounded");
        Check(!File.Exists(old) && File.Exists(other), "retention removes old recorder files only");
        for (int j = 0; j < 14; j++)
        {
            var f = Path.Combine(dir, "gdr-games-20250101-" + j.ToString("000") + ".csv");
            using (var a = File.Create(f))
            {
                a.SetLength(8388608);
            }
        }

        Set("Desktop", true);
        Set("cleanupAt", -1L);
        Call("KeepBounded");
        Check(Directory.GetFiles(dir, "gdr-games-*").Length == 12, "96 MiB game quota");
        Set("Desktop", false);
        Call("Row", "events", "a;b", "one;two");
        var path = Directory.GetFiles(dir, "gdr-events-*")[0];
        using (var a = File.OpenWrite(path))
        {
            a.SetLength(8388608);
        }

        Call("Row", "events", "a;b", "three;four");
        Check(Directory.GetFiles(dir, "gdr-events-*").Length == 2, "8 MiB rotation");
        var filtered = Call("Unreal", "GPU Crash DXGI_ERROR_DEVICE_HUNG 0x887A0006 PlayerID=private SECRET").ToString();
        Check(filtered.Contains("DXGI_ERROR_DEVICE_HUNG") && !filtered.Contains("SECRET"), "UE error filter");
        Check(Call("Unreal", "Game chat player text").ToString() == "", "unrelated game lines omitted");
        Check(Call("Vodka",
            "[launcher] GPU failure (0x887A0005). DXGI_ERROR_DEVICE_RESET (0x887A0007).").ToString().Contains("0x887A0007"), "VODKA code saved");
        Call("Row", "games", "a;b", "x;y");
        ((System.Collections.IDictionary)typeof(Recorder).GetField("Paths", Any).GetValue(null)).Clear();
        Call("Row", "games", "a;b;c", "1;2;3");
        var test = Directory.GetFiles(dir, "gdr-games-" + DateTime.Now.ToString("yyyyMMdd") + "-*");
        Check(test.Length == 2, "schema version rotation");
        File.AppendAllText(test.OrderBy(x => x).Last(), "partial");
        Check(!(bool)Call("Reuse", test.OrderBy(x => x).Last(), "a;b;c"), "partial line from hard reset not extended");
        Check((string)Call("Avg", 150000L, 3U) == 5.0.ToString("F3") && (string)Call("Avg", 75000L, 0U) == "",
            "disk delay and no requests");
        double? [] values = new double? [16];
        foreach (string key in new[]
        {
            "pid_17_luid_A_engtype_3D",
            "pid_171_luid_A_engtype_3D",
            "pid_42_luid_A_engtype_Copy"
        }

        )
            Call("Feed", values, 7, key, key.StartsWith("pid_171_") ? 100.0 : 7.5, "17", new[] { "42" });
        Check(values[7] == 7.5 && values[14] == 7.5 && values[8] == null, "game and compositor filtering");
        Call("Signal", "prior_Vodka", "DXGI_ERROR_DEVICE_HUNG");
        Check(Directory.GetFiles(dir, "gdr-incidents-*").Length == 0, "prior game errors do not raise new incidents");
        Call("Signal", "Vodka", "DXGI_ERROR_DEVICE_HUNG");
        Call("Signal", "Vodka", "GPU failure");
        Check(File.ReadAllLines(Directory.GetFiles(dir, "gdr-incidents-*")[0]).Length == 2,
            "incident index suppresses duplicate alerts");
        string cpu = "Intel Core i5-14600K: DTS", rtx = "NVIDIA GeForce RTX 4070 Ti";
        Check((string)Call("HwiValue", 0, cpu, "P-core 0", "90 \u00b0C", "90") == "90", "CPU Celsius");
        Check((string)Call("HwiValue", 0, cpu, "P-core 0", "194 \u00b0F", "194") == "", "reject Fahrenheit for Celsius");
        Check((string)Call("HwiValue", 38, rtx, "GPU Hot Spot Temperature", "92.6 \u00b0C", "92,6") == "92.6",
            "localized decimal");
        Check((string)Call("HwiValue", 38, rtx, "GPU Temperature", "75 \u00b0C", "75") == "",
            "reject changed sensor label");
        Check((string)Call("HwiValue", 40, "Intel UHD Graphics", "GPU 12VHPWR Voltage", "12.2 V", "12.2") == "",
            "reject wrong device");
        Check((string)Call("HwiValue", 30, cpu, "Package/Ring Thermal Throttling", "yes", "Да") == "1",
            "localized thermal flags");
        Check((string)Call("HwiState", 8200L) == "stale" && (string)Call("HwiState", 300L) == "ok",
            "stale reading cutoff");
        Set("active", true);
        var t = new Thread(new ThreadStart(() => Call("Metrics")));
        t.IsBackground = true;
        t.Start();
        Thread.Sleep(2350);
        var rows = File.ReadAllLines(Directory.GetFiles(dir, "gdr-metrics-*")[0]);
        Check(rows.Length >= 3 && rows.Skip(1).All(x => x.Split(';').Length == rows[0].Split(';').Length),
            "metrics continue without GPU sampler or process feed");
    }
}
