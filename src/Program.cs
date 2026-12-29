using System;
using System.IO;
using System.Globalization;
using System.Threading;

internal static partial class Recorder
{
    static int Main(string[] args)
    {
        if (args.Length != 1 || (args[0] != "machine" && args[0] != "games"))
            return 2;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        Desktop = args[0] == "games";
        Dir = Path.Combine(Root, Desktop ? "Games" : "Logs");
        if (!Directory.Exists(Dir))
            return 3;
        try
        {
            using (var instance = new FileStream(Path.Combine(Dir, "instance.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None))
            {
                if (Desktop)
                    Games();
                else
                    Machine();
            }
        }
        catch (Exception e)
        {
            Note("stop", e.GetType().Name);
            return 4;
        }

        return 0;
    }
}
