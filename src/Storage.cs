using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static partial class Recorder
{
    // Query volume statistics only. Neither READ nor WRITE access to the disk is requested.
    [StructLayout(LayoutKind.Sequential)]
    struct DiskInfo
    {
        public long read, written, readTime, writeTime, idle;
        public uint reads, writes, queue, splits;
        public long queried;
        public uint device;
        public ulong driver1, driver2; // opaque tail including alignment, not used
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint mode,
        uint attrs, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle h, uint control, IntPtr input, uint bytesIn, out DiskInfo data,
        uint bytesOut, out uint actual, IntPtr asyncOp);
    const string DiskHead = "rc;interval_ms;queue;read_ops;write_ops;read_MiBs;write_MiBs;read_avg_ms;write_avg_ms;split_ops";
    static string Prefix(string prefix, string head)
    {
        return string.Join(";", head.Split(';').Select(x => prefix + x));
    }

    static volatile Sample diskC, diskD;
    static string Avg(long delta, uint ops)
    {
        return delta >= 0 && ops > 0 ? (delta / 10000.0 / ops).ToString("F3") : "";
    }

    static string DiskDelta(DiskInfo a, DiskInfo b, long time)
    {
        if (time <= 0 || b.read < a.read || b.written < a.written || b.reads < a.reads || b.writes < a.writes ||
            b.splits < a.splits)
            return "0;;" + b.queue + ";;;;;;;";
        uint r = b.reads - a.reads, w = b.writes - a.writes;
        return string.Join(";", 0, time, b.queue, r, w, ((b.read - a.read) * 1000.0 / time / 1048576).ToString("F2"),
            ((b.written - a.written) * 1000.0 / time / 1048576).ToString("F2"), Avg(b.readTime - a.readTime, r),
            Avg(b.writeTime - a.writeTime, w), b.splits - a.splits);
    }

    static void Volume(string letter)
    {
        long lastTime = -1;
        DiskInfo last = new DiskInfo();
        int prev = -1;
        for (;;)
        {
            long begin = Mono.ElapsedMilliseconds;
            int rc = 0;
            uint written;
            DiskInfo cur = new DiskInfo();
            using (var h = CreateFileW(@"\\.\" + letter + ":", 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero))
            {
                if (h.IsInvalid)
                    rc = Marshal.GetLastWin32Error();
                else if (!DeviceIoControl(h, 0x70020, IntPtr.Zero, 0, out cur, (uint)Marshal.SizeOf(typeof(DiskInfo)),
                    out written, IntPtr.Zero))
                    rc = Marshal.GetLastWin32Error();
                else if (written < 68)
                    rc = 13;
            }

            long now = Mono.ElapsedMilliseconds;
            var s = new Sample(rc == 0 ? DiskDelta(last, cur, lastTime < 0 ? 0 : now - lastTime) : rc + Empty(DiskHead));
            if (letter == "C")
                diskC = s;
            else
                diskD = s;
            if (rc != prev)
            {
                Note("disk_sampler", letter + " rc=" + rc);
                prev = rc;
            }

            lastTime = rc == 0 ? now : -1;
            last = cur;
            Thread.Sleep((int)Math.Max(100, (rc != 0 ? 15000 : Detail ? 1000 : 5000) - (now - begin)));
        }
    }

    static string WithAge(Sample s, string head, long now)
    {
        return s == null ? "-1;" + Empty(head) : Math.Max(0, now - s.at) + ";" + s.data;
    }
}
