internal static partial class Recorder
{
    static void Machine()
    {
        Note("start", "v2.2 machine uptime_ms=" + GetTickCount64());
        Previous("metrics");
        PowerMonitor();
        Start("pci", PciWatch);
        Start("raw", RawLoop);
        Start("process", Processes);
        Start("nvml", Gpu);
        Start("rapid", Rapid);
        Start("diskC", () => Volume("C"));
        Start("diskD", () => Volume("D"));
        Start("pdh", Counters);
        Channel("System", "Level=1 or Level=2 or Level=3 or EventID=12 or EventID=13 or EventID=20 or EventID=27 or EventID=41 or EventID=42 or EventID=107 or EventID=109 or EventID=1074 or EventID=6005 or EventID=6006 or EventID=6008 or Provider[@Name='nvlddmkm'] or Provider[@Name='volmgr']");
        Channel("Application", "EventID=1000 or EventID=1001 or EventID=1002 or EventID=0 or EventID=9027");
        Channel("Microsoft-Windows-DxgKrnl-Admin", "EventID>=0");
        Channel("Microsoft-Windows-DxgKrnl-Operational", "Level<=3");
        Channel("Microsoft-Windows-Kernel-PnP/Configuration", "EventID=400 or EventID=410 or EventID=411 or EventID=420");
        Channel("Microsoft-Windows-Kernel-WHEA/Errors", "EventID>=0");
        Channel("Microsoft-Windows-Storage-Storport/Operational", "EventID=549");
        Channel("Microsoft-Windows-Storage-Storport/Health", "EventID=548");
        Channel("Microsoft-Windows-Resource-Exhaustion-Detector/Operational", "EventID>=0");
        Metrics();
    }
}
