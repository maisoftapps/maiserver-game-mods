using System;
using System.IO;
using System.Threading;
using BepInEx;

// Reads BepInEx/config/bootbreaker.mode at load, before the world loads:
//   crash  -> the process dies (Wings sees it go offline)
//   hang   -> the main thread never returns (Wings keeps saying starting)
//   anything else, or no file -> does nothing
[BepInPlugin("test.maiserver.bootbreaker", "BootBreaker (test only)", "0.0.1")]
public sealed class BootBreaker : BaseUnityPlugin
{
    private void Awake()
    {
        var file = Path.Combine(Paths.ConfigPath, "bootbreaker.mode");
        var mode = File.Exists(file) ? File.ReadAllText(file).Trim() : "";
        Logger.LogWarning("BootBreaker mode: '" + mode + "'");
        if (mode == "crash") Environment.FailFast("BootBreaker: crashing the boot on purpose");
        if (mode == "hang") Thread.Sleep(Timeout.Infinite);
    }
}
