using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace VmmPatches.ConfigUi
{
    public sealed class Editor
    {
        // Copied into MainWindow by Cecil. Keep this method self-contained.
        public static void LoadPatches(object tabs)
        {
            try
            {
                Assembly.LoadFrom(Path.Combine(AppContext.BaseDirectory, "VmmPatches.ConfigUi.dll"))
                    .GetType("VmmPatches.ConfigUi.Editor").GetMethod("Attach").Invoke(null, new object[] { tabs });
            }
            catch (Exception e)
            {
                try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "ConfigTab.log"), e + Environment.NewLine); }
                catch (Exception) { }
            }
        }

        public static void Attach(object target)
        {
            var tabs = target as TabControl;
            if (tabs == null || tabs.Name != "MainTabControl" || tabs.GetType().FullName != "Dragablz.TabablzControl" ||
                tabs.ItemsSource != null || tabs.Items.Count == 0)
                throw new InvalidOperationException("Unsupported MainTabControl");
            if (tabs.Items.OfType<TabItem>().Any(t => t.Name == "VmmPatchesTab")) return;
            var type = ((TabItem)tabs.Items[0]).Header.GetType();
            if (type.FullName != "Baku.VMagicMirrorConfig.View.VerticalTabHeaderIconText")
                throw new InvalidOperationException("Unsupported tab header");
            var header = (Control)Activator.CreateInstance(type);
            type.GetProperty("Text").SetValue(header, "Patches", null);
            var icon = type.GetProperty("IconKind");
            icon.SetValue(header, Enum.Parse(icon.PropertyType, "Tune"), null);
            var item = new TabItem { Name = "VmmPatchesTab", Header = header, Content = new Editor().Build() };
            Action update = delegate {
                header.SetResourceReference(Control.ForegroundProperty,
                    item.IsSelected ? "SelectedTabItemForeground" : "UnselectedTabItemForeground");
            };
            update();
            tabs.Items.Add(item);
            tabs.SelectionChanged += delegate(object sender, SelectionChangedEventArgs args) {
                if (args.OriginalSource == tabs) update();
            };
        }

        private static readonly string Root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "VmmPatches"));
        private static readonly string FileName = Path.Combine(Root, "vmm-patches.json");
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static string L(string en, string zh)
        {
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? zh : en;
        }

        // Read metadata, never load Unity or execute code from the managed directory.
        private static HashSet<string> Installed()
        {
            var result = new HashSet<string>();
            string parent = Directory.GetParent(Root).FullName;
            string managed = Directory.GetDirectories(parent, "*_Data").Select(d => Path.Combine(d, "Managed"))
                .Single(d => File.Exists(Path.Combine(d, "Assembly-CSharp.dll")));
            if (!File.Exists(Path.Combine(managed, "VmmPatches.Runtime.dll"))) return result;
            using (var stream = File.OpenRead(Path.Combine(managed, "Assembly-CSharp.dll")))
            using (var pe = new PEReader(stream))
            {
                var reader = pe.GetMetadataReader();
                foreach (var handle in reader.MemberReferences)
                {
                    var member = reader.GetMemberReference(handle);
                    if (member.Parent.Kind != HandleKind.TypeReference) continue;
                    var type = reader.GetTypeReference((TypeReferenceHandle)member.Parent);
                    if (reader.GetString(type.Namespace) == "VmmPatches.Runtime")
                        result.Add(reader.GetString(type.Name) + "." + reader.GetString(member.Name));
                }
            }
            return result;
        }

        private readonly StackPanel panel = new StackPanel { Margin = new Thickness(14) };
        private readonly TextBlock status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        private readonly Dictionary<string, CheckBox> switches = new Dictionary<string, CheckBox>();
        private readonly TextBox motion = new TextBox { Name = "MotionFile" };
        private readonly TextBox wind = new TextBox { Name = "Prefixes" };
        private readonly TextBox scale = new TextBox { Name = "RenderScale" };
        private readonly ComboBox samples = new ComboBox { Name = "MSAA", ItemsSource = new[] { 1, 2, 4, 8 } };
        private readonly ComboBox jaw = new ComboBox { Name = "Curve" };
        private readonly HashSet<string> installed = Installed();
        private string snapshot;
        private string initialMotion, initialWind, initialScale;
        private int initialSamples, initialJaw;
        private bool loaded;

        private StackPanel Section(string name, string hook)
        {
            bool active = installed.Contains(hook);
            var box = new CheckBox { Name = name, FontWeight = FontWeights.Bold,
                Content = name + (active ? "" : L(" (not installed)", "（未安装）")) };
            switches.Add(Char.ToLowerInvariant(name[0]) + name.Substring(1), box);
            var section = new StackPanel { IsEnabled = active, Margin = new Thickness(0, 10, 0, 4) };
            section.Children.Add(box);
            panel.Children.Add(section);
            return section;
        }

        private Button Button(string name, string label, Action action)
        {
            var button = new Button { Name = name, Content = label, Margin = new Thickness(2), Padding = new Thickness(8, 2, 8, 2) };
            button.Click += delegate { Try(action); };
            return button;
        }

        private void Try(Action action)
        {
            try { action(); }
            catch (Exception e) { status.Text = L("Error: ", "错误：") + e.Message; }
        }

        private UIElement Build()
        {
            var host = new DockPanel { Margin = new Thickness(6) };
            var notice = new TextBlock { FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
                Text = L("Save, then restart VMagicMirror to apply changes.", "保存后重启 VMagicMirror 生效") };
            DockPanel.SetDock(notice, Dock.Top);
            host.Children.Add(notice);
            var footer = new StackPanel();
            DockPanel.SetDock(footer, Dock.Bottom);
            host.Children.Add(footer);
            footer.Children.Add(status);
            var buttons = new WrapPanel();
            footer.Children.Add(buttons);
            buttons.Children.Add(Button("Save", L("Save", "保存"), Save));
            buttons.Children.Add(Button("Reload", L("Reload", "重新加载"), Reload));
            buttons.Children.Add(Button("OpenFolder", L("Open folder", "打开配置目录"), delegate {
                Directory.CreateDirectory(Root);
                Process.Start(new ProcessStartInfo(Root) { UseShellExecute = true });
            }));
            host.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var bone = Section("BoneMotion", "BoneMotionPlayer.Attach");
            bone.Children.Add(new TextBlock { Text = L("JSON path relative to VmmPatches (unless clips set)", "JSON 相对路径（clips 非空时优先使用 clips）"), TextWrapping = TextWrapping.Wrap });
            var row = new DockPanel();
            bone.Children.Add(row);
            var browse = Button("Browse", L("Browse", "浏览"), delegate {
                var dialog = new OpenFileDialog { InitialDirectory = Root, Filter = "JSON|*.json" };
                if (dialog.ShowDialog(Window.GetWindow(panel)) == true)
                    motion.Text = ValidatePath(Path.GetRelativePath(Root, dialog.FileName));
            });
            DockPanel.SetDock(browse, Dock.Right);
            row.Children.Add(browse);
            row.Children.Add(motion);
            var filter = Section("WindFilter", "WindFilter.SetModelLevel");
            filter.Children.Add(new TextBlock { Text = L("Excluded bone prefixes (comma-separated)", "排除骨骼前缀（英文逗号分隔）") });
            filter.Children.Add(wind);
            jaw.ItemsSource = new[] { L("Keep custom curve", "保留自定义曲线"), L("Default", "默认"), L("Linear", "线性"), L("Gentle onset", "柔和起始") };
            Section("JawResponse", "JawResponse.Adjust").Children.Add(jaw);
            var aa = Section("AntiAlias", "AntiAliasEnforcer.OnStyle");
            aa.Children.Add(new TextBlock { Text = "MSAA" });
            aa.Children.Add(samples);
            aa.Children.Add(new TextBlock { Text = "RenderScale (0.5–2)" });
            aa.Children.Add(scale);
            Section("IpcDelay", "PatchConfig.PollDelay").Children.Add(new TextBlock {
                Text = L("On: installed delay. Off: original 1 ms.", "开启：安装时指定的延迟。关闭：原版 1 毫秒。"),
                TextWrapping = TextWrapping.Wrap
            });
            Try(Reload);
            return host;
        }

        private static string ValidatePath(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || Path.IsPathRooted(value) ||
                !value.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                value.Split('/', '\\').Any(p => p.Length == 0 || p.EndsWith(".") || p.EndsWith(" ") ||
                    p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                String.Equals(Path.GetFullPath(Path.Combine(Root, value)), FileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(L("Use a relative motion JSON path inside VmmPatches.", "请使用 VmmPatches 内的动作 JSON 相对路径。"));
            return value;
        }

        private static string Read()
        {
            return File.ReadAllText(FileName, new UTF8Encoding(false, true));
        }

        private static JsonObject Parse(string raw)
        {
            var doc = JsonNode.Parse(raw, new JsonNodeOptions { PropertyNameCaseInsensitive = true }).AsObject();
            // Materialize objects before editing: duplicate keys must not silently replace data.
            foreach (var pair in doc)
                if (pair.Value is JsonObject) ((JsonObject)pair.Value).ContainsKey("enabled");
            return doc;
        }

        private static T Get<T>(JsonObject doc, string key, string field, T fallback)
        {
            var part = doc[key];
            var value = part == null ? null : part.AsObject()[field];
            return value == null ? fallback : value.GetValue<T>();
        }

        private void Reload()
        {
            loaded = false;
            snapshot = Read();
            var doc = Parse(snapshot);
            foreach (var pair in switches) pair.Value.IsChecked = Get(doc, pair.Key, "enabled", true);
            motion.Text = initialMotion = Get(doc, "boneMotion", "file", "bone-motion.json");
            var prefixes = doc["windFilter"] == null ? null : doc["windFilter"]["excludeBonePrefixes"];
            wind.Text = initialWind = prefixes == null ? "breast_" :
                String.Join(", ", prefixes.AsArray().Select(n => n.GetValue<string>()));
            double d = Get(doc, "jawResponse", "deadzone", .04), g = Get(doc, "jawResponse", "gamma", 1.6);
            jaw.SelectedIndex = initialJaw = d == .04 && g == 1.6 ? 1 : d == 0 && g == 1 ? 2 : d == .08 && g == 2 ? 3 : 0;
            samples.SelectedItem = initialSamples = Get(doc, "antiAlias", "msaa", 8);
            scale.Text = initialScale = Get(doc, "antiAlias", "renderScale", 1.0).ToString("R", Inv);
            loaded = true;
            status.Text = L("Loaded.", "已加载。");
        }

        private void Save()
        {
            if (!loaded || Read() != snapshot) throw new InvalidDataException(L("Reload the file first.", "请先重新加载配置。"));
            var doc = Parse(snapshot);
            foreach (var pair in switches)
            {
                if (!pair.Value.IsEnabled) continue;
                string key = pair.Key;
                var part = doc[key] as JsonObject ?? new JsonObject();
                bool enabled = pair.Value.IsChecked == true;
                if (enabled != Get(doc, key, "enabled", true)) part["enabled"] = enabled;
                if (key == "boneMotion" && (enabled || motion.Text != initialMotion))
                {
                    ValidatePath(motion.Text);
                    if (motion.Text != initialMotion) part["file"] = motion.Text;
                }
                if (key == "windFilter" && wind.Text != initialWind)
                {
                    var list = new JsonArray();
                    foreach (var p in wind.Text.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0))
                        list.Add((JsonNode)p);
                    part["excludeBonePrefixes"] = list;
                }
                if (key == "jawResponse" && jaw.SelectedIndex > 0 && jaw.SelectedIndex != initialJaw)
                {
                    part["deadzone"] = new[] { 0, .04, 0, .08 }[jaw.SelectedIndex];
                    part["gamma"] = new[] { 0, 1.6, 1, 2 }[jaw.SelectedIndex];
                }
                if (key == "antiAlias")
                {
                    if (samples.SelectedItem == null) throw new InvalidDataException("MSAA: 1/2/4/8");
                    if ((int)samples.SelectedItem != initialSamples) part["msaa"] = (int)samples.SelectedItem;
                    double n;
                    if (!Double.TryParse(scale.Text, NumberStyles.Float, Inv, out n) || !(n >= .5 && n <= 2))
                        throw new InvalidDataException("RenderScale: 0.5–2");
                    if (scale.Text != initialScale) part["renderScale"] = n;
                }
                if (part.Count > 0 && doc[key] == null) doc[key] = part;
            }
            string temp = FileName + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Replace(temp, FileName, null);
            }
            finally { File.Delete(temp); }
            Reload();
            status.Text = L("Saved. Restart VMagicMirror.", "已保存，请重启 VMagicMirror。");
        }
    }
}
