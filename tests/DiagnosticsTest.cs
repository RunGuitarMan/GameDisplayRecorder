// Runs for a few seconds. Only the optional live check calls Windows and NVIDIA.
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Globalization;

internal static partial class Recorder
{
    internal static void SelfTest(string directory, bool live)
    {
        Dir = directory;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        Action<bool, string> check = (yes, name) =>
        {
            if (!yes)
                throw new Exception(name);
            Console.WriteLine("OK " + name);
        };
        check(BackendMarker("1229-21:08:55.827 8752[E]: NvAPI_Initialize failed with -6 in private") == "1229-21:08:55.827 NvAPI_Initialize failed with -6", "NVIDIA startup marker redaction");
        check(BackendMarker("1229-21:08:55.827 8752[I]: unrelated details") == "", "unrelated vendor data ignored");
        string[] missing = new string[0];
        check(NodeInfo(ids[0], missing, 0) == "not_listed;;;;;", "missing PCI function");
        check(NodeInfo(ids[0], missing, 5) == "unknown;;;;;", "enumeration failure distinct from missing device");
        string[] fake = Enumerable.Repeat(@"PCI\VEN_10DE&DEV_2782&TEST", 2).ToArray();
        check(NodeInfo(ids[0], fake, 0) == "ambiguous;;;;;", "duplicate PCI IDs handled");
        string[] sensors = Enumerable.Repeat("12", 43).ToArray();
        check(GpuSensors(sensors, "ok") == "reported", "reported sensors");
        sensors[38] = "0";
        check(GpuSensors(sensors, "ok") == "invalid", "zero hotspot invalidates GPU set");
        sensors[38] = "";
        check(GpuSensors(sensors, "partial") == "missing", "missing GPU sensors");
        var tr = new ApiTrace();
        tr.Add("clock", 15);
        tr.Add("mask", 0);
        check(tr.lost && tr.errors == "clock=15", "first failing API preserved");
        var x = new Sample("0;61;97;1;1000;12000;200;285;41;2835");
        check(Quality(x, x.at + 2000, false, true) == "stale", "stale GPU quality");
        var test = new LoadTracker();
        var p = new Sample("vodka;3");
        for (int i = 0; i < 16; i++)
        {
            long t = i * 1000L;
            x.at = t;
            test.Update(t, p, x, i == 3 ? "stale" : "ok", DateTimeOffset.Now.AddSeconds(i).ToString("o"));
        }

        test.Update(16000, p, new Sample("15" + Empty(GpuHead), "lost"), "lost", Stamp());
        test.Update(17000, null, null, "missing", Stamp());
        var sess = File.ReadAllLines(Directory.GetFiles(Dir, "gdr-sessions-*").Last());
        check(sess.Count(s => s.Contains(";first_load;")) == 1 &&
            sess.First(s => s.Contains(";first_load;")).Split(';')[8] == "4000", "ten fresh samples, gap resets start");
        check(sess.Single(s => s.Contains(";lost;")).Split(';').Skip(11).Take(6).All(v => v == ""),
            "no stale watts or temperatures on loss");
        check(sess.Last().Contains(";process_end;"), "session end");
        for (int i = 0; i < 102; i++)
            PushRaw("x");
        check(rawQueue.Count == 100 && rawOverrun == 2, "bounded queue");
        rawQueue.Clear();
        rawOverrun = 0;
        if (live)
        {
            active = true;
            Start("nodes", PciWatch);
            Start("gpu", Gpu);
            Start("rapid", Rapid);
            Start("raw", RawLoop);
            Start("metrics", Metrics);
            Thread.Sleep(6600);
            check(nodeSample != null, "Configuration Manager responsive");
            Console.WriteLine(nodeSample.data);
            check(gpu != null && gpu.data.StartsWith("0;"), "NVML responsive");
            check(fast != null && fast.quality == "ok", "fast sampler healthy");
            var f = File.ReadAllLines(Directory.GetFiles(Dir, "gdr-fast-*").Last());
            check(f.Length > 15, "fast batches stored");
            check(f.Skip(1).Any(a => a.Split(';')[3] != ""), "instant power present");
        }

        foreach (string file in Directory.GetFiles(Dir, "gdr-*.csv"))
        {
            var rows = File.ReadAllLines(file);
            check(rows.Length >= 2 && rows.Skip(1).All(s => s.Split(';').Length == rows[0].Split(';').Length),
                Path.GetFileName(file) + " schema");
        }
    }
}

internal class DiagnosticsTest
{
    public static void Main(string[] args)
    {
        string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "diagnostics_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        Console.WriteLine(dir);
        Recorder.SelfTest(dir, args.Length == 1 && args[0] == "--live");
    }
}
