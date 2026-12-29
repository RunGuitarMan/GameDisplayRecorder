// Optional, read-only HWiNFO Gadget adapter in the interactive user's process.
// No injection, network endpoints, shared-memory timeouts or periodic HWiNFO restarts.
using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

internal static partial class Recorder
{
    const string HwiPath = @"Software\HWiNFO64\VSB";
    const string HwiTime = "yyyy-MM-ddTHH:mm:ss.fffzzz";
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegQueryInfoKeyW(SafeRegistryHandle key, IntPtr cls, IntPtr cchClass, IntPtr reserved,
        IntPtr children, IntPtr maxChild, IntPtr maxClass, IntPtr values, IntPtr maxName, IntPtr maxData,
        IntPtr security, out long utcWriteTime);
    static long SensorWrite(RegistryKey k)
    {
        long stamp;
        int err = RegQueryInfoKeyW(k.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, out stamp);
        return err == 0 ? stamp : 0;
    }

    class Sensor
    {
        internal readonly string column, english, local, device;
        internal Sensor(string name, string en, string ru, string group)
        {
            column = name;
            english = en;
            local = ru;
            device = group;
        }
    }

    // Indices correspond to VSBidx on this computer. Verify label and source on each read.
    static readonly Sensor[] Exported =
    {
        new Sensor("cpu_p0_C", "P-core 0", "P-core 0", "14600K: DTS"),
        new Sensor("cpu_p1_C", "P-core 1", "P-core 1", "14600K: DTS"),
        new Sensor("cpu_p2_C", "P-core 2", "P-core 2", "14600K: DTS"),
        new Sensor("cpu_p3_C", "P-core 3", "P-core 3", "14600K: DTS"),
        new Sensor("cpu_p4_C", "P-core 4", "P-core 4", "14600K: DTS"),
        new Sensor("cpu_p5_C", "P-core 5", "P-core 5", "14600K: DTS"),
        new Sensor("cpu_e6_C", "E-core 6", "E-core 6", "14600K: DTS"),
        new Sensor("cpu_e7_C", "E-core 7", "E-core 7", "14600K: DTS"),
        new Sensor("cpu_e8_C", "E-core 8", "E-core 8", "14600K: DTS"),
        new Sensor("cpu_e9_C", "E-core 9", "E-core 9", "14600K: DTS"),
        new Sensor("cpu_e10_C", "E-core 10", "E-core 10", "14600K: DTS"),
        new Sensor("cpu_e11_C", "E-core 11", "E-core 11", "14600K: DTS"),
        new Sensor("cpu_e12_C", "E-core 12", "E-core 12", "14600K: DTS"),
        new Sensor("cpu_e13_C", "E-core 13", "E-core 13", "14600K: DTS"),
        new Sensor("cpu_package_C", "CPU Package", "Весь ЦП", "14600K: DTS"),
        new Sensor("cpu_max_C", "Core Max", "Ядро макс.", "14600K: DTS"),
        new Sensor("cpu_core0_throttle", "P-core 0 Thermal Throttling", "P-core 0 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core1_throttle", "P-core 1 Thermal Throttling", "P-core 1 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core2_throttle", "P-core 2 Thermal Throttling", "P-core 2 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core3_throttle", "P-core 3 Thermal Throttling", "P-core 3 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core4_throttle", "P-core 4 Thermal Throttling", "P-core 4 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core5_throttle", "P-core 5 Thermal Throttling", "P-core 5 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core6_throttle", "E-core 6 Thermal Throttling", "E-core 6 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core7_throttle", "E-core 7 Thermal Throttling", "E-core 7 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core8_throttle", "E-core 8 Thermal Throttling", "E-core 8 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core9_throttle", "E-core 9 Thermal Throttling", "E-core 9 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core10_throttle", "E-core 10 Thermal Throttling", "E-core 10 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core11_throttle", "E-core 11 Thermal Throttling", "E-core 11 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core12_throttle", "E-core 12 Thermal Throttling", "E-core 12 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_core13_throttle", "E-core 13 Thermal Throttling", "E-core 13 Тепловой троттлинг", "14600K: DTS"),
        new Sensor("cpu_package_throttle", "Package/Ring Thermal Throttling", "Термический троттлинг пакета/кольца",
            "14600K: DTS"),
        new Sensor("cpu_critical", "Package/Ring Critical Temperature", "Критическая температура корпуса/кольца",
            "14600K: DTS"),
        new Sensor("cpu_package_W", "CPU Package Power", "Полная потребляемая мощность ЦП", "14600K: Enhanced"),
        new Sensor("mos_C", "MOS", "MOS", "Nuvoton NCT6687D"),
        new Sensor("board_12V", "+12V", "+12В", "Nuvoton NCT6687D"),
        new Sensor("cpu_fan_rpm", "CPU", "ЦП", "Nuvoton NCT6687D"),
        new Sensor("gpu_C", "GPU Temperature", "Температура ГП", "RTX 4070 Ti"),
        new Sensor("vram_junction_C", "GPU Memory Junction Temperature", "Температура соединений в ГП", "RTX 4070 Ti"),
        new Sensor("gpu_hotspot_C", "GPU Hot Spot Temperature", "Температура горячей точки ГП", "RTX 4070 Ti"),
        new Sensor("pcie_12V", "GPU PCIe +12V Input Voltage", "GPU PCIe +12В Входное напряжение", "RTX 4070 Ti"),
        new Sensor("gpu_12vhpwr_V", "GPU 12VHPWR Voltage", "GPU 12VHPWR Напряжение", "RTX 4070 Ti"),
        new Sensor("pcie_12V_W", "GPU PCIe +12V Input Power", "GPU PCIe +12В Входное питание", "RTX 4070 Ti"),
        new Sensor("gpu_12vhpwr_W", "GPU 12VHPWR Power", "GPU 12VHPWR Потребляемая мощность", "RTX 4070 Ti"),
    };
    static readonly string HwiHead = "local_time;uptime_ms;source_local_time;age_ms;status;valid;game;" +
        string.Join(";", Exported.Select(t => t.column)) + ";gpu_hotspot_delta_C;cpu_throttled_cores;gpu_sensors";
    static string HwiValue(int index, string sensor, string label, string text, string raw)
    {
        var d = Exported[index];
        if (string.IsNullOrEmpty(sensor) || sensor.IndexOf(d.device, StringComparison.OrdinalIgnoreCase) < 0 ||
            (label != d.local && label != d.english) || string.IsNullOrEmpty(raw) || raw.Length > 32 || text == null)
            return "";
        if (index >= 16 && index <= 31)
        {
            switch (raw.Trim().ToLowerInvariant())
            {
                case "yes":
                case "да":
                case "true":
                case "1":
                    return "1";
                case "no":
                case "нет":
                case "false":
                case "0":
                    return "0";
                default:
                    return "";
            }
        }

        // A changed temperature unit must not silently corrupt Celsius columns.
        string display = text.TrimEnd();
        if (d.column.EndsWith("_C") && !display.EndsWith("\u00B0C", StringComparison.Ordinal) &&
            !display.EndsWith("\u00B0С", StringComparison.Ordinal))
            return "";
        if (d.column.EndsWith("V") && !(display.EndsWith(" V") || display.EndsWith(" В")))
            return "";
        if (d.column.EndsWith("_W") && !(display.EndsWith(" W") || display.EndsWith(" Вт")))
            return "";
        double x;
        if (!double.TryParse(raw.Trim().Replace(',', '.'),
            NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out x) ||
            double.IsNaN(x) || double.IsInfinity(x) || x > 100000 || x < -273.15)
            return "";
        return x.ToString("0.####", CultureInfo.InvariantCulture);
    }

    static string HwiString(RegistryKey k, string name)
    {
        return k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    static string HwiState(long age)
    {
        return age < -1000 ? "clock" : age > 6500 ? "stale" : "ok";
    }

    static string GpuSensors(string[] values, string state)
    {
        if (state != "ok" && state != "partial")
            return "unavailable";
        if (values.Skip(36).Take(7).Any(v => string.IsNullOrEmpty(v)))
            return "missing";
        for (int i = 36; i <= 40; i++)
        {
            double n;
            if (!double.TryParse(values[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n) || n <= 0)
                return "invalid";
        }

        return "reported";
    }

    static string HwiDelta(string[] v)
    {
        if (string.IsNullOrEmpty(v[38]) || string.IsNullOrEmpty(v[36]))
            return "";
        return (double.Parse(v[38], CultureInfo.InvariantCulture) - double.Parse(v[36],
            CultureInfo.InvariantCulture)).ToString("F1", CultureInfo.InvariantCulture);
    }

    static void Hwi()
    {
        long written = 0, lastLog = -1, lastAlarm = -300000;
        string prev = null;
        bool throttle = false;
        for (;;)
        {
            long t = Mono.ElapsedMilliseconds;
            string state = "missing", stamp = "", ageText = "";
            long moment = 0;
            string[] values = new string[Exported.Length];
            int valid = 0;
            bool newSet = false, busy = false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(HwiPath, false))
                {
                    if (key != null && (moment = SensorWrite(key)) > 0)
                    {
                        DateTimeOffset observed = DateTimeOffset.FromFileTime(moment);
                        long age = (long)(DateTimeOffset.UtcNow - observed).TotalMilliseconds;
                        state = HwiState(age);
                        ageText = age.ToString();
                        stamp = observed.ToString(HwiTime);
                        if (state == "ok")
                        {
                            if (moment == written)
                                state = prev ?? "waiting";
                            else if (age < 35)
                                busy = true;
                            else
                            {
                                for (int i = 0; i < values.Length; i++)
                                {
                                    values[i] = HwiValue(i, HwiString(key, "Sensor" + i), HwiString(key, "Label" + i),
                                        HwiString(key, "Value" + i), HwiString(key, "ValueRaw" + i));
                                    if (values[i] != "")
                                        valid++;
                                }

                                if (moment != SensorWrite(key))
                                    busy = true;
                                else
                                {
                                    written = moment;
                                    newSet = true;
                                    if (valid != values.Length)
                                        state = "partial";
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                state = "unavailable_" + e.GetType().Name;
                Array.Clear(values, 0, values.Length);
                valid = 0;
                newSet = false;
            }

            if (busy)
            {
                Thread.Sleep(75);
                continue;
            }

            if (newSet || state != prev || (state != "ok" && state != "partial" && t - lastLog >= 30000))
            {
                string count = values.Skip(16).Take(14).All(x => !string.IsNullOrEmpty(x)) ? values.Skip(16).Take(14).Count(x => x == "1").ToString() : "";
                var proc = processes;
                string game = proc == null ? "" : proc.data.Split(';')[0];
                Row("hwinfo", HwiHead, string.Join(";", Stamp(), GetTickCount64(), stamp, ageText, state, valid, game,
                    string.Join(";", values), GpuSensors(values, state) == "reported" ? HwiDelta(values) : "", count,
                    GpuSensors(values, state)));
                if (state != prev)
                {
                    Note("hwinfo", state + " valid=" + valid + "/" + values.Length + (state == "partial" ? " missing=" +
                        string.Join(",", Exported.Where((x,
                        i) => string.IsNullOrEmpty(values[i])).Select(x => x.column)) : ""));
                    if (prev == "ok" && state != "ok")
                        Mark("hwinfo_gap", state, DateTimeOffset.Now);
                }

                if (newSet)
                {
                    bool limited = values[30] == "1" || values.Skip(16).Take(14).Contains("1");
                    if (limited && !throttle && t - lastAlarm >= 300000)
                    {
                        Mark("cpu_thermal_throttle", "CoreMax_C=" + values[15] + " package_C=" + values[14] + " cores=" +
                            count + " package_throttle=" + values[30] + " CPU_W=" + values[32],
                            DateTimeOffset.FromFileTime(moment));
                        lastAlarm = t;
                    }

                    throttle = limited;
                    if (values[31] == "1")
                        Mark("cpu_critical", "HWiNFO package/ring critical flag=1", DateTimeOffset.FromFileTime(moment));
                }

                prev = state;
                lastLog = t;
            }

            Thread.Sleep(Detail ? 250 : 800);
        }
    }
}
