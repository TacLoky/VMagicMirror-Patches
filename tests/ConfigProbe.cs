using System;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;

// Run under the isolated ConfigApp apphost. Track async-void completion, not just a timeout.
internal sealed class ConfigProbe : SynchronizationContext
{
    private readonly ManualResetEvent done = new ManualResetEvent(false);
    private int pending;
    public override void OperationStarted() { Interlocked.Increment(ref pending); }
    public override void OperationCompleted()
    {
        if (Interlocked.Decrement(ref pending) == 0) done.Set();
    }

    public override void Post(SendOrPostCallback callback, object state)
    {
        Interlocked.Increment(ref pending);
        ThreadPool.QueueUserWorkItem(delegate {
            callback(state);
            OperationCompleted();
        });
    }

    private static int Main(string[] args)
    {
        AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e) {
            Console.WriteLine("Unhandled: " + e.ExceptionObject.GetType().FullName);
            // Avoid launching Windows Error Reporting for the expected baseline failure.
            Environment.Exit(e.ExceptionObject is TaskCanceledException ? 23 : 24);
        };
        Console.WriteLine("ConfigApp CLR " + Environment.Version);
        if (Environment.Version.Major != 8) return 2;
        var assembly = Assembly.Load(System.IO.File.ReadAllBytes(args[0]));
        var type = assembly.GetType("Baku.VMagicMirrorConfig.DeviceListSource", true);
        var instance = FormatterServices.GetUninitializedObject(type);
        var method = type.GetMethod("PollingDeviceNames", BindingFlags.NonPublic | BindingFlags.Instance);
        var context = new ConfigProbe();
        SetSynchronizationContext(context);
        using (var cancel = new CancellationTokenSource())
        {
            method.Invoke(instance, new object[] { cancel.Token });
            if (context.pending != 1) return 3;
            cancel.Cancel();
            if (!context.done.WaitOne(5000)) return 4;
        }
        Console.WriteLine("PollingDeviceNames completed; 0 errors");
        return 0;
    }
}
