using System;
using System.Threading;
using System.Runtime.InteropServices;

internal static partial class Recorder
{
    // Windows display power policy. This does not measure a physical DisplayPort/HDMI signal.
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate uint PowerCallback(IntPtr context, uint type, IntPtr setting);
    [StructLayout(LayoutKind.Sequential)]
    struct Registration
    {
        public IntPtr callback, context;
    }

    [DllImport("powrprof.dll")]
    static extern uint PowerSettingRegisterNotification(ref Guid guid, uint flags, ref Registration parameter,
        out IntPtr registration);
    static readonly PowerCallback powerCallback = PowerChange;
    static IntPtr powerRegistration;
    static int displayPower = -1;
    static string StateName(int v)
    {
        return v == 0 ? "off" : v == 1 ? "on" : v == 2 ? "dim" : "unknown";
    }

    static string PowerState()
    {
        return StateName(Volatile.Read(ref displayPower));
    }

    static uint PowerChange(IntPtr context, uint type, IntPtr setting)
    {
        try
        {
            if (type == 0x8013 && setting != IntPtr.Zero && Marshal.ReadInt32(setting, 16) == 4)
            {
                int n = Marshal.ReadInt32(setting, 20);
                int old = Interlocked.Exchange(ref displayPower, n);
                DateTimeOffset when = DateTimeOffset.Now;
                if (old != n)
                    ThreadPool.QueueUserWorkItem(delegate (object ignored)
                    {
                        try
                        {
                            string detail = (Desktop ? "session" : "console") + " " + StateName(old) + " -> " +
                                StateName(n) + " at=" + when.ToString("o");
                            Note("display_power", detail);
                            if (n == 0 && old >= 0 && Detail)
                                Mark("windows_display_off", detail, when);
                        }
                        catch
                        {
                        }
                    });
            }
        }
        catch
        {
        }

        return 0;
    }

    static void PowerMonitor()
    {
        try
        {
            Guid mode = new Guid(Desktop ? "2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5" : "6FE69556-704A-47A0-8F24-C28D936FDA47");
            Registration p = new Registration
            {
                callback = Marshal.GetFunctionPointerForDelegate(powerCallback)
            };
            uint rc = PowerSettingRegisterNotification(ref mode, 2, ref p, out powerRegistration);
            Note("power_watch", "rc=" + rc);
        }
        catch (Exception e)
        {
            Note("power_watch", e.GetType().Name);
        }
    }
}
