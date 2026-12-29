// Read-only, independent of nvml.dll. No rescans or changes to devices.
using System;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;

internal static partial class Recorder
{
    const string Cfg = @"C:\Windows\System32\cfgmgr32.dll";
    [DllImport(Cfg, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint CM_Get_Device_ID_List_SizeW(out uint n, string filter, uint flags);
    [DllImport(Cfg, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint CM_Get_Device_ID_ListW(string filter, IntPtr buffer, uint n, uint flags);
    [DllImport(Cfg, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern uint CM_Locate_DevNodeW(out uint dev, string name, uint flags);
    [DllImport(Cfg, ExactSpelling = true)]
    static extern uint CM_Get_DevNode_Status(out uint state, out uint problem, uint dev, uint flags);
    [StructLayout(LayoutKind.Sequential)]
    struct PropKey
    {
        public Guid fmtid;
        public uint pid;
    }

    [DllImport(Cfg, ExactSpelling = true)]
    static extern uint CM_Get_DevNode_PropertyW(uint dev, ref PropKey key, out uint type, out uint value, ref uint size,
        uint flags);
    static string ReadProp(uint dev, string key, uint index, bool hex)
    {
        PropKey pk = new PropKey
        {
            fmtid = new Guid(key),
            pid = index
        };
        uint type, value, size = 4;
        uint rc = CM_Get_DevNode_PropertyW(dev, ref pk, out type, out value, ref size, 0);
        return rc != 0 || size != 4 ? "" : hex ? "0x" + value.ToString("X8") : value.ToString();
    }

    const string PciKey = "3ab22e31-8264-4b4e-9af5-a8d2d8e33e62";
    const string StatusKey = "4340a6c5-93fa-4706-972c-7b648008a5a7";
    // Persistent model IDs of the four nodes verified on this board. No full paths in CSV.
    static readonly string[] ids =
    {
        "10DE&DEV_2782",
        "10DE&DEV_22BC",
        "8086&DEV_A70D",
        "8086&DEV_A780"
    };
    static readonly string[] names =
    {
        "rtx",
        "audio",
        "root",
        "intel"
    };
    const string NodeCols = "state;flags;problem;ntstatus;speed;width";
    static readonly string NodeHeader = "local_time;uptime_ms;sample_ms;enum_rc;" + string.Join(";",
        names.Select(n => Prefix(n + "_", NodeCols)));
    static uint Present(out string[] pci)
    {
        pci = new string[0];
        const uint flags = 0x100 | 1; // PRESENT | ENUMERATOR
        for (int tries = 0; tries < 3; tries++)
        {
            uint n;
            uint rc = CM_Get_Device_ID_List_SizeW(out n, "PCI", flags);
            if (rc != 0)
                return rc;
            if (n < 2 || n > 1048576)
                return 0x1A;
            var mem = Marshal.AllocHGlobal((int)n * 2);
            try
            {
                // Size can shrink if the device disappears between calls.
                var empty = new byte[n * 2];
                Marshal.Copy(empty, 0, mem, empty.Length);
                rc = CM_Get_Device_ID_ListW("PCI", mem, n, flags);
                if (rc == 0)
                {
                    pci = Marshal.PtrToStringUni(mem, (int)n).Split(new[] { '\0' },
                        StringSplitOptions.RemoveEmptyEntries);
                    return 0;
                }

                if (rc != 0x1A)
                    return rc;
            }
            finally
            {
                Marshal.FreeHGlobal(mem);
            }
        }

        return 0x1A;
    }

    static string NodeInfo(string id, string[] pci, uint enumeration)
    {
        if (enumeration != 0)
            return "unknown;;;;;";
        var matches = pci.Where(x => x.StartsWith(@"PCI\VEN_" + id + "&", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
            return "not_listed;;;;;";
        if (matches.Length > 1)
            return "ambiguous;;;;;";
        uint dev, flags, problem;
        uint rc = CM_Locate_DevNodeW(out dev, matches[0], 0);
        if (rc == 0)
            rc = CM_Get_DevNode_Status(out flags, out problem, dev, 0);
        else
            return "locate_" + rc + ";;;;;";
        if (rc != 0)
            return "status_" + rc + ";;;;;";
        bool issue = (flags & 0x400) != 0; // DN_HAS_PROBLEM
        return string.Join(";", issue ? "problem" : (flags & 8) != 0 ? "started" : "not_started", "0x" +
            flags.ToString("X8"), issue ? problem.ToString() : "0", issue ? ReadProp(dev, StatusKey, 12, true) : "",
            ReadProp(dev, PciKey, 9, false), ReadProp(dev, PciKey, 10, false));
    }

    static volatile Sample nodeSample;
    static long nodeRequest;
    static void PciWatch()
    {
        long lastWrite = -60000, handled = 0;
        string prev = null;
        for (;;)
        {
            long start = Mono.ElapsedMilliseconds;
            long request = Interlocked.Read(ref nodeRequest);
            string[] list;
            uint rc = Present(out list);
            string[] data = ids.Select(x => NodeInfo(x, list, rc)).ToArray();
            string body = rc + ";" + string.Join(";", data);
            string brief = string.Join(",", data.Select((x, i) => names[i] + "=" + x.Split(';')[0]));
            var now = Mono.ElapsedMilliseconds;
            nodeSample = new Sample(brief);
            bool detailed = Detail || start < 90000;
            if (prev != body || now - lastWrite >= (detailed ? 10000 : 60000) || request != handled || start < 45000)
            {
                Row("nodes", NodeHeader, string.Join(";", Stamp(), GetTickCount64(), now - start, body));
                if (body != prev && data.Take(3).Any(n => !n.StartsWith("started;")))
                {
                    Note("pci_state", brief + " enum_rc=" + rc);
                    if (rc == 0)
                        Mark("pci_state", brief, DateTimeOffset.Now);
                }

                prev = body;
                lastWrite = now;
                handled = request;
            }

            // React promptly to loss of NVML, including when a game process already exited.
            long due = now + (detailed ? 1000 : 5000);
            do
            {
                Thread.Sleep(200);
            }
            while (Mono.ElapsedMilliseconds < due && Interlocked.Read(ref nodeRequest) == handled);
        }
    }
}
