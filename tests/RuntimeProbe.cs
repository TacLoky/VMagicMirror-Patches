using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using UniVRM10;
using VmmPatches.Runtime;

internal static class RuntimeProbe
{
    private static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception("Failed: " + name);
    }

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs e) {
            string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
        try { Run(args[1], args.Length > 2); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }

    private static void Run(string example, bool disabled)
    {
        var config = PatchConfig.Parse("{\"antiAlias\":{\"msaa\":4,\"renderScale\":3},\"jawResponse\":{\"gamma\":2}}");
        Check(config.antiAlias.msaa == 4 && config.antiAlias.renderScale == 2 && config.jawResponse.gamma == 2, "JSON");
        Check(PatchConfig.Parse("{").antiAlias.msaa == 8, "invalid JSON defaults");
        Check(PatchConfig.Instance.logging, "read installed config");
        Check(PatchConfig.PollDelay(6) == (disabled ? 1 : 6) && PatchConfig.PollDelay(16) == (disabled ? 1 : 16), "IPC switch");
        Console.WriteLine("PASS IPC delay: " + PatchConfig.PollDelay(6) + " ms");
        if (disabled) return;
        Check(Object.ReferenceEquals(PatchConfig.Instance, PatchConfig.Instance), "config singleton");
        Console.WriteLine("PASS config parsing, file loading and defaults");

        foreach (var key in new[] { ExpressionKey.Aa, ExpressionKey.Ih, ExpressionKey.Ou, ExpressionKey.Ee,
            ExpressionKey.Oh, ExpressionKey.CreateCustom("jawopen") })
        {
            Check(JawResponse.Adjust(key, .03f) == 0, "deadzone");
            Check(Math.Abs(JawResponse.Adjust(key, .52f) - Math.Pow(.5, 1.6)) < .00001, "curve");
        }
        foreach (var key in new[] { ExpressionKey.Blink, ExpressionKey.Happy, ExpressionKey.CreateCustom("Other") })
            Check(JawResponse.Adjust(key, .52f) == .52f, "pass-through");
        Console.WriteLine("PASS jaw presets, custom expression, blink and unrelated keys");

        var prefixes = config.windFilter.excludeBonePrefixes;
        Check(WindFilter.Matches("Breast_L", prefixes) && !WindFilter.Matches("Hair", prefixes) &&
            !WindFilter.Matches("Other_breast_R", prefixes), "prefix matching");
        Console.WriteLine("PASS wind prefix matching");

        var clip = JsonConvert.DeserializeObject<MotionClip>(File.ReadAllText(example));
        Check(clip.Valid() && clip.Matches("Example") && clip.tracks[0].rotations[1].z > .13f, "motion JSON");
        Check(clip.Frame(2) == 0 && clip.Frame(5.5) == 1.5, "motion phase");
        clip.model = "Example";
        Check(clip.Matches("example") && !clip.Matches("Different"), "model filter");
        clip.fps = 0;
        Check(!clip.Valid(), "invalid sampling rate");
        Console.WriteLine("PASS bone motion JSON, loop math and model selection");
    }
}
