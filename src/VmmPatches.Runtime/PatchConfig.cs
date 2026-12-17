using System;
using System.IO;
using Newtonsoft.Json;

namespace VmmPatches.Runtime
{
    public sealed class PatchConfig
    {
        public bool logging;
        public Switch ipcDelay = new Switch();
        public sealed class Switch { public bool enabled = true; }
        public static int PollDelay(int installed) { return Instance.ipcDelay.enabled ? installed : 1; }
        public MotionOptions boneMotion = new MotionOptions();
        public WindOptions windFilter = new WindOptions();
        public JawOptions jawResponse = new JawOptions();
        public QualityOptions antiAlias = new QualityOptions();

        public sealed class MotionOptions
        {
            public bool enabled = true;
            public string file = "bone-motion.json";
            public MotionClip[] clips = new MotionClip[0];
        }

        public sealed class WindOptions
        {
            public bool enabled = true;
            public string[] modelNames = new string[0];
            public string[] excludeBonePrefixes = { "breast_" };
        }

        public sealed class JawOptions
        {
            public bool enabled = true;
            public float deadzone = .04f;
            public float gamma = 1.6f;
            public string[] customExpressions = { "JawOpen" };
        }

        public sealed class QualityOptions
        {
            public bool enabled = true;
            public int msaa = 8;
            public float renderScale = 1;
            public bool followAppStyle;
        }

        private static readonly Lazy<PatchConfig> Current = new Lazy<PatchConfig>(Load);
        private static readonly object LogLock = new object();
        public static PatchConfig Instance { get { return Current.Value; } }

        internal static string Resolve(string relative)
        {
            string managed = Path.GetDirectoryName(typeof(PatchConfig).Assembly.Location);
            string root = Path.GetFullPath(Path.Combine(managed, "..", "..", "VmmPatches"))
                + Path.DirectorySeparatorChar;
            if (String.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(":"))
                throw new InvalidDataException("Expected a relative file name");
            string full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Path outside VmmPatches");
            return full;
        }

        public static PatchConfig Parse(string json)
        {
            try
            {
                var c = JsonConvert.DeserializeObject<PatchConfig>(json,
                    new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
                if (c == null) return new PatchConfig();
                var j = c.jawResponse;
                if (!(j.deadzone >= 0 && j.deadzone < 1)) j.deadzone = .04f;
                if (!(j.gamma > 0 && j.gamma < Single.PositiveInfinity)) j.gamma = 1.6f;
                var a = c.antiAlias;
                if (Array.IndexOf(new[] { 1, 2, 4, 8 }, a.msaa) < 0) a.msaa = 8;
                a.renderScale = Single.IsNaN(a.renderScale) ? 1 : Math.Max(.5f, Math.Min(2, a.renderScale));
                return c;
            }
            catch (JsonException) { return new PatchConfig(); }
        }

        private static PatchConfig Load()
        {
            try { return Parse(File.ReadAllText(Resolve("vmm-patches.json"))); }
            catch (Exception) { return new PatchConfig(); }
        }

        internal static void Log(string message)
        {
            if (!Instance.logging) return;
            try
            {
                lock (LogLock)
                    File.AppendAllText(Resolve("runtime.log"), DateTime.Now.ToString("s") + " " + message + Environment.NewLine);
            }
            catch (Exception) { /* Diagnostics must not interrupt rendering. */ }
        }
    }
}
