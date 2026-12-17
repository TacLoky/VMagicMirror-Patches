using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;

internal static class TabProbe
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            // Use VMM's own design-mode branches. No App.Run, OnStartup, Show or device services.
            DesignerProperties.IsInDesignModeProperty.OverrideMetadata(typeof(DependencyObject), new FrameworkPropertyMetadata(true));
            var assembly = Assembly.LoadFrom(args[0]);
            var app = (Application)assembly.CreateInstance("Baku.VMagicMirrorConfig.App");
            app.GetType().GetMethod("InitializeComponent").Invoke(app, null);
            var window = (Window)assembly.CreateInstance("Baku.VMagicMirrorConfig.View.MainWindow");
            var tabs = (TabControl)window.FindName("MainTabControl");
            if (args[2] == "missing")
            {
                Check(!tabs.Items.OfType<TabItem>().Any(i => i.Name == "VmmPatchesTab"), "missing editor was loaded");
                Check(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ConfigTab.log")).Contains("VmmPatches.ConfigUi"),
                    "missing loader diagnostic");
                Console.WriteLine("PASS missing editor: MainWindow survived, diagnostic logged");
                return 0;
            }
            var tab = tabs.Items.OfType<TabItem>().Single(i => i.Name == "VmmPatchesTab");
            Check((string)tab.Header.GetType().GetProperty("Text").GetValue(tab.Header, null) == "Patches", "wrong header");
            tabs.SelectedItem = tab;
            Check(tab.IsSelected, "tab not selectable");
            Console.WriteLine("PASS STA MainWindow / " + tabs.GetType().FullName + " / Patches");
            var host = (DockPanel)tab.Content;
            var footer = (StackPanel)host.Children[1];
            var buttons = (WrapPanel)footer.Children[1];
            var panel = (StackPanel)((ScrollViewer)host.Children[2]).Content;
            Func<string, CheckBox> toggle = name => panel.Children.Cast<StackPanel>()
                .Select(p => (CheckBox)p.Children[0]).Single(c => c.Name == name);
            Action<string> click = name => buttons.Children.Cast<Button>().Single(b => b.Name == name)
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool all = args[2] == "all";
            foreach (string name in new[] { "BoneMotion", "WindFilter", "JawResponse", "AntiAlias", "IpcDelay" })
                Check(toggle(name).IsEnabled == all, "unexpected installed state: " + name);
            if (all)
            {
                string file = args[1];
                var raw = File.ReadAllText(file);
                var doc = JsonNode.Parse(raw);
                doc.AsObject().Remove("ipcDelay"); // pre-switch installation
                doc["future"] = 42;
                doc["jawResponse"]["gamma"] = 1.777;
                doc["antiAlias"]["extra"] = "keep";
                File.WriteAllText(file, doc.ToJsonString());
                click("Reload");
                var path = (TextBox)((DockPanel)((StackPanel)panel.Children[0]).Children[2]).Children[1];
                var wind = (TextBox)((StackPanel)panel.Children[1]).Children[2];
                var jaw = (ComboBox)((StackPanel)panel.Children[2]).Children[1];
                var msaa = (ComboBox)((StackPanel)panel.Children[3]).Children[2];
                var scale = (TextBox)((StackPanel)panel.Children[3]).Children[4];
                var before = File.ReadAllText(file);
                path.Text = "../escape.json";
                click("Save");
                Check(File.ReadAllText(file) == before, "accepted unsafe path");
                path.Text = "motion/test.json";
                scale.Text = "NaN";
                click("Save");
                Check(File.ReadAllText(file) == before, "accepted NaN");
                scale.Text = "1.25";
                wind.Text = "left, right";
                msaa.SelectedItem = 4;
                toggle("IpcDelay").IsChecked = false;
                click("Save");
                Check(File.ReadAllText(file) != before, "save: " + ((TextBlock)footer.Children[0]).Text);
                toggle("IpcDelay").IsChecked = true;
                click("Reload");
                doc = JsonNode.Parse(File.ReadAllText(file));
                Check(toggle("IpcDelay").IsChecked == false && path.Text == "motion/test.json" &&
                    doc["future"].GetValue<int>() == 42 && doc["jawResponse"]["gamma"].GetValue<double>() == 1.777 &&
                    doc["antiAlias"]["extra"].GetValue<string>() == "keep" && scale.Text == "1.25" &&
                    (int)msaa.SelectedItem == 4 && doc["windFilter"]["excludeBonePrefixes"][1].GetValue<string>() == "right",
                    "roundtrip: " + ((TextBlock)footer.Children[0]).Text);
                jaw.SelectedIndex = 2;
                click("Save");
                Check(JsonNode.Parse(File.ReadAllText(file))["jawResponse"]["gamma"].GetValue<double>() == 1, "linear curve");
                File.WriteAllText(file, "{");
                click("Save");
                click("Reload");
                click("Save");
                Check(File.ReadAllText(file) == "{", "overwrote invalid JSON");
                File.WriteAllText(file, raw);
                Console.WriteLine("PASS real controls, validation, save/reload, custom curve and unknown fields");
            }
            else Console.WriteLine("PASS uninstalled modules disabled");
            return 0;
        }
        catch (Exception e) { Console.WriteLine(e); return 1; }
    }
}
