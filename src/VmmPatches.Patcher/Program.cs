using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal sealed class Program
{
    private const string Runtime = "VmmPatches.Runtime";
    private static readonly string[] Features = {
        "--bone-motion", "--wind-filter", "--jaw-response", "--anti-alias", "--ipc-delay", "--config-exit-fix", "--config-tab"
    };
    private readonly HashSet<string> selected = new HashSet<string>();
    private int delay = 8;
    private bool verify, changed;
    private ModuleDefinition module, runtime;

    private static int Main(string[] args)
    {
        try { new Program().Run(args); return 0; }
        catch (Exception e) { Console.Error.WriteLine("Patch failed: " + e.Message); return 1; }
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    private void Run(string[] args)
    {
        Require(args.Length > 1, "Usage: VmmPatches.Patcher APPDIR --all [--ipc-delay 1..16] [--verify]");
        for (int i = 1; i < args.Length; i++)
        {
            string flag = args[i];
            if (flag == "--all") selected.UnionWith(Features);
            else if (flag == "--verify") verify = true;
            else
            {
                Require(Features.Contains(flag), "Unknown flag: " + flag);
                selected.Add(flag);
                if (flag == "--ipc-delay")
                    Require(++i < args.Length && Int32.TryParse(args[i], out delay) && delay >= 1 && delay <= 16,
                        "IPC delay must be 1..16 ms");
            }
        }
        if (verify && selected.Count == 0) selected.UnionWith(Features);
        string root = Path.GetFullPath(args[0]);
        if (Features.Take(5).Any(selected.Contains))
        {
            string managed = Directory.GetDirectories(root, "*_Data")
                .Select(d => Path.Combine(d, "Managed")).Single(d => File.Exists(Path.Combine(d, "Assembly-CSharp.dll")));
            using (runtime = ModuleDefinition.ReadModule(Path.Combine(managed, Runtime + ".dll")))
                Process(Path.Combine(managed, "Assembly-CSharp.dll"), PatchApp);
        }
        string config = Path.Combine(root, "ConfigApp");
        if (selected.Contains("--config-exit-fix") || selected.Contains("--config-tab"))
            Process(Path.Combine(config, "VMagicMirrorConfig.dll"), delegate {
                if (selected.Contains("--config-exit-fix")) PatchExit();
                if (selected.Contains("--config-tab"))
                    using (var ui = ModuleDefinition.ReadModule(Path.Combine(config, "VmmPatches.ConfigUi.dll")))
                        PatchTab(ui);
            });
    }

    private void PatchTab(ModuleDefinition ui)
    {
        var window = module.GetType("Baku.VMagicMirrorConfig.View.MainWindow");
        var field = window.Fields.Single(f => f.Name == "MainTabControl" && f.FieldType.FullName == "Dragablz.TabablzControl");
        var ctor = window.Methods.Single(m => m.IsConstructor && !m.IsStatic && !m.HasParameters);
        var init = ctor.Body.Instructions.Single(i => i.OpCode == OpCodes.Call &&
            i.Operand.ToString() == "System.Void " + window.FullName + "::InitializeComponent()");
        var editor = ui.GetType("VmmPatches.ConfigUi.Editor");
        Require(editor.IsPublic && editor.Methods.Count(m => m.Name == "Attach" && m.IsPublic && m.IsStatic &&
            m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.Object") == 1,
            "Invalid ConfigTab entry point");
        var source = editor.Methods.Single(m => m.Name == "LoadPatches");
        var loader = window.Methods.SingleOrDefault(m => m.Name == source.Name);
        if (loader == null)
        {
            Change("MainWindow.MainTabControl: Patches");
            loader = new MethodDefinition(source.Name, MethodAttributes.Private | MethodAttributes.Static, module.TypeSystem.Void);
            loader.Parameters.Add(new ParameterDefinition(module.TypeSystem.Object));
            window.Methods.Add(loader);
            // Copy only the dependency-free bootstrap. The bundled host does not probe
            // arbitrary DLLs absent from deps.json; load the editor explicitly.
            foreach (var v in source.Body.Variables)
                loader.Body.Variables.Add(new VariableDefinition(module.ImportReference(v.VariableType)));
            loader.Body.InitLocals = source.Body.InitLocals;
            foreach (var i in source.Body.Instructions)
            {
                var copy = Instruction.Create(OpCodes.Nop);
                copy.Offset = i.Offset;
                copy.OpCode = i.OpCode;
                copy.Operand = i.Operand is MethodReference ? module.ImportReference((MethodReference)i.Operand) :
                    i.Operand is TypeReference ? module.ImportReference((TypeReference)i.Operand) : i.Operand;
                loader.Body.Instructions.Add(copy);
            }
            Func<Instruction, Instruction> map = i => i == null ? null : loader.Body.Instructions[source.Body.Instructions.IndexOf(i)];
            foreach (var i in loader.Body.Instructions)
                if (i.Operand is Instruction) i.Operand = map((Instruction)i.Operand);
            foreach (var h in source.Body.ExceptionHandlers)
                loader.Body.ExceptionHandlers.Add(new ExceptionHandler(h.HandlerType) {
                    TryStart = map(h.TryStart), TryEnd = map(h.TryEnd), HandlerStart = map(h.HandlerStart),
                    HandlerEnd = map(h.HandlerEnd), CatchType = module.ImportReference(h.CatchType)
                });
            var il = ctor.Body.GetILProcessor();
            var before = init.Next;
            il.InsertBefore(before, il.Create(OpCodes.Ldarg_0));
            il.InsertBefore(before, il.Create(OpCodes.Ldfld, field));
            il.InsertBefore(before, il.Create(OpCodes.Call, loader));
        }
        Require(loader.IsStatic && loader.Parameters.Count == 1 && loader.Parameters[0].ParameterType.FullName == "System.Object" &&
            init.Next.OpCode == OpCodes.Ldarg_0 && init.Next.Next.OpCode == OpCodes.Ldfld &&
            init.Next.Next.Operand == field && init.Next.Next.Next.OpCode == OpCodes.Call &&
            init.Next.Next.Next.Operand == loader && ctor.Body.Instructions.Count(i => i.Operand == loader) == 1 &&
            loader.Body.ExceptionHandlers.Count == 2 &&
            loader.Body.Instructions.Select(i => i.ToString()).SequenceEqual(source.Body.Instructions.Select(i => i.ToString())),
            "Invalid ConfigTab bootstrap");
    }

    private void Process(string path, Action patch)
    {
        changed = false;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var resolver = new DefaultAssemblyResolver())
        {
            resolver.AddSearchDirectory(Path.GetDirectoryName(path));
            var options = new ReaderParameters { AssemblyResolver = resolver, InMemory = true };
            try
            {
                using (module = ModuleDefinition.ReadModule(path, options))
                {
                    patch();
                    if (changed) module.Write(temp);
                }
                if (changed)
                {
                    // Re-open serialized IL and check all selected sites before replacing the file.
                    verify = true;
                    using (module = ModuleDefinition.ReadModule(temp, options)) patch();
                    verify = false;
                    File.Replace(temp, path, null);
                }
                Console.WriteLine("{0}: {1}", Path.GetFileName(path),
                    verify ? "verified" : changed ? "patched" : "already patched");
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }

    private void Change(string site)
    {
        Require(!verify, "Missing or incorrect patch: " + site);
        changed = true;
        Console.WriteLine("  " + site);
    }

    private MethodDefinition Target(string type, string name, params string[] parameters)
    {
        var method = module.GetType("Baku.VMagicMirror." + type).Methods.Single(m => m.Name == name);
        bool expectStatic = type == "ImageQualitySettingReceiver";
        Require(method.HasBody && method.IsStatic == expectStatic && method.ReturnType.FullName == "System.Void" &&
            method.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters),
            "Unsupported signature: " + method.FullName);
        return method;
    }

    private MethodReference Hook(string type, string name)
    {
        var method = runtime.GetType(Runtime + "." + type).Methods.Single(m => m.Name == name && m.IsStatic);
        return module.ImportReference(method);
    }

    private static bool Same(Instruction actual, Instruction expected)
    {
        if (actual == null || actual.OpCode != expected.OpCode) return false;
        var member = expected.Operand as MemberReference;
        if (member == null) return Object.Equals(actual.Operand, expected.Operand);
        var other = actual.Operand as MemberReference;
        return other != null && other.FullName == member.FullName &&
            other.DeclaringType.Scope.Name == member.DeclaringType.Scope.Name;
    }

    // Anchors are either the first instruction, the final return, or the Spout field assignment.
    private void Insert(MethodDefinition method, Instruction anchor, params Instruction[] sequence)
    {
        var body = method.Body;
        var il = body.GetILProcessor();
        var code = body.Instructions;
        var calls = code.Where(i => i.Operand is MethodReference &&
            ((MethodReference)i.Operand).DeclaringType.Namespace == Runtime).ToArray();
        bool atEnd = anchor != null && anchor.OpCode == OpCodes.Ret;
        int index = anchor == null ? 0 : code.IndexOf(anchor) + (atEnd ? -sequence.Length : 1);
        if (calls.Length != 0)
        {
            Require(calls.Length == 1 && index >= 0 && index + sequence.Length <= code.Count &&
                sequence.Select((s, n) => Same(code[index + n], s)).All(b => b),
                "Duplicate or malformed hook in " + method.FullName);
            return;
        }
        Change(method.FullName);
        var before = anchor == null ? code[0] : atEnd ? anchor : anchor.Next;
        foreach (var instruction in sequence) il.InsertBefore(before, instruction);
        if (atEnd)
            foreach (var instruction in code)
                if (instruction.Operand == anchor) instruction.Operand = sequence[0];
    }

    private void PatchApp()
    {
        if (selected.Contains("--bone-motion"))
        {
            var method = Target("VRM10LoadController", "SetModel", "UniVRM10.Vrm10Instance", "Baku.VMagicMirror.MouvLoadSource");
            Insert(method, null, Instruction.Create(OpCodes.Ldarg_1),
                Instruction.Create(OpCodes.Call, Hook("BoneMotionPlayer", "Attach")));
        }
        if (selected.Contains("--wind-filter"))
        {
            var update = Target("VRMWind", "Update");
            var site = update.Body.Instructions.Single(i => i.Operand is MethodReference &&
                ((MethodReference)i.Operand).Name == "SetModelLevel");
            var replacement = Instruction.Create(OpCodes.Call, Hook("WindFilter", "SetModelLevel"));
            if (!Same(site, replacement))
            {
                Require(site.OpCode == OpCodes.Callvirt && site.Operand.ToString() ==
                    "System.Void UniVRM10.IVrm10SpringBoneRuntime::SetModelLevel(UnityEngine.Transform,UniGLTF.SpringBoneJobs.Blittables.BlittableModelLevel)",
                    "Unexpected SpringBone call");
                Change(update.FullName);
                site.OpCode = replacement.OpCode;
                site.Operand = replacement.Operand;
            }
            var disable = Target("VRMWind", "DisableWind");
            Insert(disable, disable.Body.Instructions.Last(i => i.OpCode == OpCodes.Ret),
                Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, Hook("WindFilter", "Reset")));
        }
        if (selected.Contains("--jaw-response"))
        {
            var method = Target("ExpressionAccumulator", "Accumulate", "UniVRM10.ExpressionKey", "System.Single");
            Insert(method, null, Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldarg_2),
                Instruction.Create(OpCodes.Call, Hook("JawResponse", "Adjust")),
                Instruction.Create(OpCodes.Starg, method.Parameters[1]));
        }
        if (selected.Contains("--anti-alias"))
        {
            var style = Target("AntiAliasSettingSetter", "SetAntiAliasStyle", "System.Int32");
            Insert(style, style.Body.Instructions.Last(i => i.OpCode == OpCodes.Ret),
                Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Call, Hook("AntiAliasEnforcer", "OnStyle")));
            var quality = Target("ImageQualitySettingReceiver", "SetImageQuality", "System.String", "System.Boolean", "System.Boolean");
            Insert(quality, quality.Body.Instructions.Last(i => i.OpCode == OpCodes.Ret),
                Instruction.Create(OpCodes.Call, Hook("AntiAliasEnforcer", "OnQuality")));
            var spout = Target("SpoutSenderController", "InitializeRenderTexture", "System.Int32", "System.Int32");
            var store = spout.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld &&
                i.Operand.ToString() == "UnityEngine.RenderTexture Baku.VMagicMirror.SpoutSenderController::_renderTexture");
            Insert(spout, store, Instruction.Create(OpCodes.Ldarg_0),
                Instruction.Create(OpCodes.Ldfld, (FieldReference)store.Operand),
                Instruction.Create(OpCodes.Call, Hook("AntiAliasEnforcer", "Apply")));
        }
        if (selected.Contains("--ipc-delay")) PatchDelay();
    }

    private const string DelayCall = "System.Threading.Tasks.Task System.Threading.Tasks.Task::Delay(System.Int32,System.Threading.CancellationToken)";

    private void PatchDelay()
    {
        // RunAsync's separate 10 ms throttle and StartAsClientAsync's 100 ms wait are not polling sites.
        var connector = module.GetType("Baku.VMagicMirror.Mmf.MemoryMappedFileConnector");
        foreach (var name in new[] { "WaitReadReadyAsync", "RewindAsync" })
        {
            var owner = connector.NestedTypes.Single(t => t.Name == (name == "RewindAsync" ? "InternalWriter" : "InternalReader"));
            var method = StateMachine(owner, name);
            var sites = method.Body.Instructions.Where(i => i.OpCode == OpCodes.Call && i.Operand.ToString() == DelayCall).ToArray();
            Require(sites.Length == (name == "RewindAsync" ? 1 : 2), "Unexpected IPC wait count");
            foreach (var call in sites)
            {
                var field = call.Previous;
                var value = field.Previous.Previous;
                var hook = Instruction.Create(OpCodes.Call, Hook("PatchConfig", "PollDelay"));
                bool installed = Same(value, hook);
                if (installed) value = value.Previous;
                Require(field.OpCode == OpCodes.Ldfld && ((FieldReference)field.Operand).FieldType.FullName ==
                    "System.Threading.CancellationToken" && field.Previous.OpCode == OpCodes.Ldarg_0, "Unexpected IPC token");
                int old = DelayConstant(value);
                Require(old >= 1 && old <= 16, "Unexpected delay constant");
                if (installed && old == delay) continue;
                Change(name + ": " + old + " -> " + delay + " ms");
                WidenBranches(method.Body);
                value.OpCode = OpCodes.Ldc_I4_S;
                value.Operand = (sbyte)delay;
                if (!installed) method.Body.GetILProcessor().InsertAfter(value, hook);
            }
        }
    }

    private static int DelayConstant(Instruction value)
    {
        if (value.OpCode == OpCodes.Ldc_I4_S) return (sbyte)value.Operand;
        if (value.OpCode == OpCodes.Ldc_I4) return (int)value.Operand;
        if (value.OpCode.Code >= Code.Ldc_I4_1 && value.OpCode.Code <= Code.Ldc_I4_8)
            return (int)value.OpCode.Code - (int)Code.Ldc_I4_0;
        throw new InvalidDataException("Expected an integer literal before the IPC token");
    }

    private static MethodDefinition StateMachine(TypeDefinition type, string name)
    {
        return type.NestedTypes.Single(t => t.Name.StartsWith("<" + name + ">d__", StringComparison.Ordinal))
            .Methods.Single(m => m.Name == "MoveNext" && m.HasBody);
    }

    private static void WidenBranches(MethodBody body)
    {
        foreach (var i in body.Instructions.Where(i => i.OpCode.OperandType == OperandType.ShortInlineBrTarget))
        {
            string name = i.OpCode.Code.ToString();
            i.OpCode = (OpCode)typeof(OpCodes).GetField(name.Substring(0, name.Length - 2)).GetValue(null);
        }
    }

    private void PatchExit()
    {
        var body = StateMachine(module.GetType("Baku.VMagicMirrorConfig.DeviceListSource"), "PollingDeviceNames").Body;
        var handlers = body.ExceptionHandlers;
        Require(handlers.Count == 2 && handlers.All(h => h.HandlerType == ExceptionHandlerType.Catch &&
            h.CatchType.FullName == "System.Exception"), "Unexpected polling exception handlers");
        var inner = handlers[0];
        var outer = handlers[1];
        var code = body.Instructions;
        var wait = code.Single(i => i.OpCode == OpCodes.Call && i.Operand.ToString() == DelayCall);
        var bounds = new[] { outer.TryStart, wait, inner.TryStart, inner.HandlerStart, inner.HandlerEnd,
            outer.HandlerStart, outer.HandlerEnd }.Select(i => code.IndexOf(i)).ToArray();
        Require(bounds[0] >= 0 && bounds.SequenceEqual(bounds.Distinct().OrderBy(x => x)) &&
            inner.TryEnd == inner.HandlerStart && outer.TryEnd == outer.HandlerStart, "Invalid polling handler boundaries");
        var tail = code.Skip(bounds[5]).ToArray();
        bool patched = tail.Length == 24;
        int n = patched ? 8 : 0;
        string pattern = "stloc.s " + (patched ? "ldloc isinst brfalse ldarg.0 ldflda call brfalse leave " : "") +
            "ldarg.0 ldc.i4.s stfld ldarg.0 ldflda ldloc.s call leave ldarg.0 ldc.i4.s stfld ldarg.0 ldflda call ret";
        Require(String.Join(" ", tail.Select(i => i.OpCode.Name == "leave.s" ? "leave" : i.OpCode.Name)) == pattern,
            "Unrecognized cancellation handler");
        var ex = (VariableDefinition)tail[0].Operand;
        var type = body.Method.DeclaringType;
        var token = type.Fields.Single(f => f.Name == "cancellationToken" && f.FieldType.FullName == "System.Threading.CancellationToken");
        Require(wait.Previous.OpCode == OpCodes.Ldfld && wait.Previous.Operand == token &&
            wait.Previous.Previous.OpCode == OpCodes.Ldarg_0, "Polling delay uses an unexpected token");
        var state = type.Fields.Single(f => f.Name == "<>1__state" && f.FieldType.FullName == "System.Int32");
        const string builderType = "System.Runtime.CompilerServices.AsyncVoidMethodBuilder";
        var builder = type.Fields.Single(f => f.Name == "<>t__builder" && f.FieldType.FullName == builderType);
        Require(ex.VariableType.FullName == "System.Exception" && tail[n+6].Operand == ex &&
            tail[n+9] == outer.HandlerEnd && tail[n+8].Operand == tail[n+15] &&
            (sbyte)tail[n+2].Operand == -2 && (sbyte)tail[n+10].Operand == -2 &&
            tail[n+3].Operand == state && tail[n+11].Operand == state &&
            tail[n+5].Operand == builder && tail[n+13].Operand == builder &&
            tail[n+7].Operand.ToString() == "System.Void " + builderType + "::SetException(System.Exception)" &&
            tail[n+14].Operand.ToString() == "System.Void " + builderType + "::SetResult()" &&
            tail[0].Previous.Operand == outer.HandlerEnd &&
            (tail[0].Previous.OpCode == OpCodes.Leave_S || tail[0].Previous.OpCode == OpCodes.Leave),
            "Unexpected async completion path");
        var cancel = module.GetTypeReferences().Single(t => t.FullName == "System.OperationCanceledException");
        var getter = module.GetMemberReferences().OfType<MethodReference>().Single(m =>
            m.FullName == "System.Boolean System.Threading.CancellationToken::get_IsCancellationRequested()");
        if (patched)
        {
            Require(tail[1].Operand == ex && tail[2].Operand == cancel && tail[3].Operand == tail[9] &&
                tail[5].Operand == token && tail[6].Operand == getter && tail[7].Operand == tail[9] &&
                tail[8].Operand == outer.HandlerEnd &&
                !code.Any(i => i.OpCode.OperandType == OperandType.ShortInlineBrTarget), "Invalid cancellation guard");
            return;
        }
        Change("DeviceListSource: complete only requested cancellation");
        WidenBranches(body);
        var il = body.GetILProcessor();
        var failure = tail[1];
        foreach (var i in new[] {
            il.Create(OpCodes.Ldloc, ex), il.Create(OpCodes.Isinst, cancel), il.Create(OpCodes.Brfalse, failure),
            il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldflda, token), il.Create(OpCodes.Call, getter),
            il.Create(OpCodes.Brfalse, failure), il.Create(OpCodes.Leave, outer.HandlerEnd)
        }) il.InsertBefore(failure, i);
    }
}
