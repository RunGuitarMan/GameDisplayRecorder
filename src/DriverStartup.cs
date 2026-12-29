// Optional, allow-listed markers from the current user's NVIDIA App backend log.
// Never copy the log line, command lines or file paths.
using System;
using System.IO;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Threading;

internal static partial class Recorder
{
    static readonly Regex BackendPattern = new Regex(@"^(\d{4}-\d\d:\d\d:\d\d\.\d{3})\s+.{0,220}?(NvAPI_Initialize failed with -?\d{1,8}|Primary GPU not found|DriverVersion=\d{1,4}\.\d{1,4}|phyGPUCount=\d{1,2} logicGPUCount=\d{1,2})\b", RegexOptions.CultureInvariant);
    static string BackendMarker(string line)
    {
        if (line == null || line.Length > 4096)
            return "";
        Match m = BackendPattern.Match(line);
        return m.Success ? m.Groups[1].Value + " " + m.Groups[2].Value : "";
    }

    static void DriverStartup()
    {
        string basePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            @"NVIDIA Corporation\NVIDIA App\NvBackend\backend.log");
        var seen = new HashSet<string>();
        var last = new Dictionary<string, long>();
        // Catch a boot without video even if the current log has already rotated.
        while (Mono.ElapsedMilliseconds < 180000)
        {
            foreach (string path in new[]
            {
                basePath + ".bak",
                basePath
            }

            )
            {
                try
                {
                    var file = new FileInfo(path);
                    if (!file.Exists || file.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-20) ||
                        (file.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    long version = file.LastWriteTimeUtc.Ticks;
                    if (last.ContainsKey(path) && last[path] == version)
                        continue;
                    using (var f = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    {
                        byte[] bytes = new byte[Math.Min(131072L, f.Length)];
                        int n = f.Read(bytes, 0, bytes.Length);
                        foreach (var line in Utf.GetString(bytes, 0, n).Split('\n'))
                        {
                            string tag = BackendMarker(line);
                            if (tag == "" || seen.Count >= 64 || !seen.Add(tag))
                                continue;
                            Note(path == basePath ? "driver_boot" : "prior_driver_boot", tag);
                        }
                    }

                    last[path] = version;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            Thread.Sleep(3000);
        }

        Thread.Sleep(Timeout.Infinite);
    }
}
