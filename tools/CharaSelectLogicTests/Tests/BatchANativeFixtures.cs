using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using Dalamud.Game;
using Lumina;
using Lumina.Data;
using Lumina.Excel;
using static Dalamud.Plugin.Services.IGameInteropProvider;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using InteropGenerator.Runtime;
using XivMiniUtil;
using XivMiniUtil.Services.CharaSelect;
using XivMiniUtil.Services.Common;
using XivMiniUtil.Services.TitleBackground;
using Framework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;

internal static partial class TestRunner
{
    private sealed class BatchEnvironment : IDisposable
    {
        internal readonly Configuration Config = new()
        {
            CharaSelectEmoteEnabled = false,
            TitleBackgroundCharacterSelectOverrideCandidateId = TitleBackgroundCharacterSelectOverrideCandidateRegistry.DefaultCandidateId,
        };
        internal readonly ISigScanner Scanner;
        internal readonly IFramework Framework;
        internal readonly IClientState Client;
        internal readonly BatchDataManager Data = new();
        internal readonly IAddonLifecycle Addons;
        internal readonly BatchInteropProvider Interop = new();
        internal readonly IPluginLog Log;
        internal readonly DevDiagnosticsService Diagnostics;
        internal readonly CharaSelectService Chara;
        internal readonly TitleScreenBackgroundService Title;
        internal readonly List<string> Warnings = [];
        internal bool LoggedIn;
        internal Func<bool>? ReadLogin;
        internal Func<MethodInfo, object?[], object?>? AddonCall;
        internal Func<MethodInfo, object?[], object?>? ScanCall;
        internal int FrameSubscriptions, LoginSubscriptions, LogoutSubscriptions;

        internal BatchEnvironment()
        {
            Framework = BatchService<IFramework>((method, _) =>
            {
                if (method.Name == "add_Update") FrameSubscriptions++;
                if (method.Name == "remove_Update") FrameSubscriptions--;
                return null;
            });
            Client = BatchService<IClientState>((method, _) =>
            {
                if (method.Name == "get_IsLoggedIn") return ReadLogin?.Invoke() ?? LoggedIn;
                if (method.Name == "add_Login") LoginSubscriptions++;
                if (method.Name == "remove_Login") LoginSubscriptions--;
                if (method.Name == "add_Logout") LogoutSubscriptions++;
                if (method.Name == "remove_Logout") LogoutSubscriptions--;
                return null;
            });
            Log = BatchService<IPluginLog>((method, args) =>
            {
                if (method.Name is "Warning" or "Error")
                    Warnings.Add(string.Join(" ", args.OfType<string>().Concat(args.OfType<object[]>().SelectMany(values => values.OfType<string>()))));
                return null;
            });
            Addons = BatchService<IAddonLifecycle>((method, args) => AddonCall?.Invoke(method, args));
            Scanner = BatchService<ISigScanner>((method, args) => ScanCall?.Invoke(method, args));
            var player = BatchService<IPlayerState>((method, _) => method.Name == "get_ContentId" ? 25UL : null);
            Diagnostics = new DevDiagnosticsService(Config);
            Chara = new CharaSelectService(Interop, Framework, Client, BatchService<IObjectTable>(), player, Data, Log, Config, Diagnostics);
            Title = CreateTitle();
        }

        internal TitleScreenBackgroundService CreateTitle() =>
            new(Interop, Scanner, Addons, Framework, Client, Data, Log, Config, Chara, Diagnostics);

        public void Dispose()
        {
            ReadLogin = null;
            Title.Dispose();
            Chara.Dispose();
        }
    }

    private sealed class BatchDataManager : IDataManager
    {
        internal int SheetReads { get; private set; }

        public ExcelSheet<T> GetExcelSheet<T>(ClientLanguage? language = null, string? name = null) where T : struct, IExcelRow<T>
        {
            SheetReads++;
            throw new InvalidOperationException("sheet unavailable");
        }

        public bool FileExists(string path) => true;
        public ClientLanguage Language => throw new NotSupportedException();
        public GameData GameData => throw new NotSupportedException();
        public ExcelModule Excel => throw new NotSupportedException();
        public bool HasModifiedGameDataFiles => false;
        public SubrowExcelSheet<T> GetSubrowExcelSheet<T>(ClientLanguage? language = null, string? name = null) where T : struct, IExcelSubrow<T>
            => throw new NotSupportedException();
        public FileResource? GetFile(string path) => throw new NotSupportedException();
        public T? GetFile<T>(string path) where T : FileResource => throw new NotSupportedException();
        public Task<T> GetFileAsync<T>(string path, CancellationToken cancellationToken = default) where T : FileResource
            => throw new NotSupportedException();
    }

    private sealed unsafe class BatchInteropProvider : IGameInteropProvider
    {
        internal Func<nint, Delegate, BatchHookState>? Register;

        public Hook<T> HookFromAddress<T>(nint address, T detour, HookBackend backend = HookBackend.Automatic) where T : Delegate
            => (Register ?? throw new NotSupportedException())(address, detour).Create<T>();

        public Hook<T> HookFromAddress<T>(nuint address, T detour, HookBackend backend = HookBackend.Automatic) where T : Delegate
            => HookFromAddress((nint)address, detour, backend);
        public Hook<T> HookFromAddress<T>(void* address, T detour, HookBackend backend = HookBackend.Automatic) where T : Delegate
            => HookFromAddress((nint)address, detour, backend);
        public void InitializeFromAttributes(object self) => throw new NotSupportedException();
        public Hook<T> HookFromFunctionPointerVariable<T>(nint address, T detour) where T : Delegate => throw new NotSupportedException();
        public Hook<T> HookFromImport<T>(ProcessModule? module, string moduleName, string functionName, uint hintOrOrdinal, T detour) where T : Delegate
            => throw new NotSupportedException();
        public Hook<T> HookFromSymbol<T>(string moduleName, string exportName, T detour, HookBackend backend = HookBackend.Automatic) where T : Delegate
            => throw new NotSupportedException();
        public Hook<T> HookFromSignature<T>(string signature, T detour, HookBackend backend = HookBackend.Automatic) where T : Delegate
            => throw new NotSupportedException();
    }

    // These addresses belong only to the test process. No live game or Dalamud hooks are installed.
    private sealed unsafe class BatchNative : IDisposable
    {
        private static BatchNative? _active;
        private readonly List<nint> _memory = [];
        private readonly List<(Address Address, nint Original)> _addresses = [];

        private readonly Framework** _framework;
        private readonly UIModule* _ui;
        private readonly AgentModule* _agents;
        private readonly LayoutWorld** _layoutWorld;
        private readonly Character** _currentCharacter;
        internal readonly AgentLobby* Lobby;
        internal AgentLobby* CurrentLobby;
        internal readonly CharaSelectCharacterEntry* Entry;
        internal readonly CharaSelectCharacterList* Characters;
        internal readonly ClientObjectManager* Objects;
        internal readonly Character* Actor;
        internal Character* MappedActor;
        internal readonly LayoutManager* Layout;
        internal readonly Control* ControlState;
        internal readonly LobbyCamera* Camera;
        internal readonly GameLobbyType* Map;
        internal int ModeChanges, TimelineCalls, EntryReads, PositionWrites;
        internal uint LastTimeline;
        internal float Rotation;

        internal BatchNative()
        {
            _active = this;
            _framework = (Framework**) Allocate<nint>();
            *_framework = Allocate<Framework>();
            _ui = Allocate<UIModule>();
            _ui->VirtualTable = Allocate<UIModule.UIModuleVirtualTable>();
            _ui->VirtualTable->GetAgentModule = &AgentModuleForTest;
            _agents = Allocate<AgentModule>();
            CurrentLobby = Lobby = Allocate<AgentLobby>();
            Entry = Allocate<CharaSelectCharacterEntry>();
            Characters = Allocate<CharaSelectCharacterList>();
            Objects = Allocate<ClientObjectManager>();
            _currentCharacter = (Character**) Allocate<nint>();
            *_currentCharacter = MappedActor = Actor = Allocate<Character>();
            _layoutWorld = (LayoutWorld**) Allocate<nint>();
            *_layoutWorld = Allocate<LayoutWorld>();
            (*_layoutWorld)->ActiveLayout = Layout = Allocate<LayoutManager>();
            ControlState = Allocate<Control>();
            ControlState->CameraManager.LobbyCamera = Camera = Allocate<LobbyCamera>();
            Map = Allocate<GameLobbyType>();
            Bind(Framework.Addresses.Instance, (nint)_framework);
            Bind(Framework.Addresses.GetUIModule, (nint)(delegate* unmanaged<Framework*, UIModule*>)&UIModuleForTest);
            Bind(AgentModule.Addresses.GetAgentByInternalId, (nint)(delegate* unmanaged<AgentModule*, AgentId, AgentInterface*>)&AgentForTest);
            Bind(LobbyData.Addresses.GetCharacterEntryByIndex,
                (nint)(delegate* unmanaged<LobbyData*, int, int, int, CharaSelectCharacterEntry*>)&EntryForTest);
            Bind(CharaSelectCharacterList.Addresses.Instance, (nint)Characters);
            Bind(CharaSelectCharacterList.Addresses.GetCurrentCharacter, (nint)_currentCharacter);
            Bind(ClientObjectManager.Addresses.Instance, (nint)Objects);
            Bind(ClientObjectManager.Addresses.GetObjectByIndex,
                (nint)(delegate* unmanaged<ClientObjectManager*, ushort, Character*>)&ActorForTest);
            Bind(Character.Addresses.SetMode, (nint)(delegate* unmanaged<Character*, CharacterModes, byte, void>)&SetModeForTest);
            Bind(ActionTimelineSequencer.Addresses.PlayTimeline,
                (nint)(delegate* unmanaged<ActionTimelineSequencer*, ushort, void*, void>)&TimelineForTest);
            Bind(GameObject.Addresses.SetPosition,
                (nint)(delegate* unmanaged<GameObject*, float, float, float, void>)&PositionForTest);
            Bind(GameObject.Addresses.SetRotation, (nint)(delegate* unmanaged<GameObject*, float, void>)&RotationForTest);
            Bind(LayoutWorld.Addresses.Instance, (nint)_layoutWorld);
            Bind(LayoutWorld.Addresses.UnloadPrefetchLayout, (nint)(delegate* unmanaged<void>)&UnloadForTest);
            Bind(Control.Addresses.Instance, (nint)ControlState);
        }

        private T* Allocate<T>() where T : unmanaged
        {
            var pointer = NativeMemory.AllocZeroed((nuint)sizeof(T));
            _memory.Add((nint)pointer);
            return (T*)pointer;
        }

        internal void Bind(Address address, nint value)
        {
            _addresses.Add((address, address.Value));
            address.Value = value;
        }

        internal void Select(ulong contentId, sbyte index = 0)
        {
            Lobby->DisplayedCharacterIndex = index;
            Lobby->SelectedCharacterContentId = contentId;
            Entry->ContentId = contentId;
            Characters->CharacterMapping[0].ContentId = contentId;
            Characters->CharacterMapping[0].ClientObjectIndex = 1;
            Actor->ObjectIndex = 1;
            Actor->EntityId = 42;
        }

        public void Dispose()
        {
            for (var i = _addresses.Count - 1; i >= 0; i--)
                _addresses[i].Address.Value = _addresses[i].Original;
            foreach (var pointer in _memory)
                NativeMemory.Free((void*)pointer);
            _active = null;
        }

        [UnmanagedCallersOnly] private static UIModule* UIModuleForTest(Framework* _) => _active!._ui;
        [UnmanagedCallersOnly] private static AgentModule* AgentModuleForTest(UIModule* _) => _active!._agents;
        [UnmanagedCallersOnly] private static AgentInterface* AgentForTest(AgentModule* _, AgentId id)
            => id == AgentId.Lobby ? (AgentInterface*)_active!.CurrentLobby : null;
        [UnmanagedCallersOnly] private static CharaSelectCharacterEntry* EntryForTest(LobbyData* _, int a, int world, int index)
        {
            _active!.EntryReads++;
            return index is >= 0 and <= 39 ? _active.Entry : null;
        }
        [UnmanagedCallersOnly] private static Character* ActorForTest(ClientObjectManager* _, ushort index)
            => index == 1 ? _active!.MappedActor : null;
        [UnmanagedCallersOnly] private static void SetModeForTest(Character* _, CharacterModes mode, byte parameter)
            => _active!.ModeChanges++;
        [UnmanagedCallersOnly] private static void TimelineForTest(ActionTimelineSequencer* _, ushort timeline, void* options)
        {
            _active!.TimelineCalls++;
            _active.LastTimeline = timeline;
        }
        [UnmanagedCallersOnly] private static void PositionForTest(GameObject* gameObject, float x, float y, float z)
        {
            _active!.PositionWrites++;
            gameObject->Position = new Vector3(x, y, z);
        }
        [UnmanagedCallersOnly] private static void RotationForTest(GameObject* gameObject, float rotation)
        {
            _active!.Rotation = gameObject->Rotation = rotation;
        }
        [UnmanagedCallersOnly] private static void UnloadForTest() { }
    }
}

// Hook<T>'s constructor is internal to Dalamud. The generated test subclass only
// forwards virtual calls to this recorder and never creates a native trampoline.
public sealed class BatchHookState(Delegate original)
{
    private static readonly ModuleBuilder Module = CreateModule();
    private static readonly Dictionary<Type, Type> HookTypes = [];
    public Delegate Original { get; } = original;
    public bool Enabled { get; private set; }
    public bool FailEnable { get; set; }
    public bool FailDisable { get; set; }
    public bool FailDispose { get; set; }
    public int DisposalCalls { get; private set; }

    public void Enable()
    {
        if (FailEnable) throw new InvalidOperationException("hook enable failed");
        Enabled = true;
    }

    public void Disable()
    {
        if (FailDisable) throw new InvalidOperationException("hook disable failed");
        Enabled = false;
    }

    public void DisposeHook()
    {
        DisposalCalls++;
        if (FailDispose) throw new InvalidOperationException("hook dispose failed");
        Enabled = false;
    }

    public Hook<T> Create<T>() where T : Delegate => (Hook<T>)Create(typeof(T));

    public object Create(Type delegateType)
    {
        if (!HookTypes.TryGetValue(delegateType, out var type))
            HookTypes[delegateType] = type = BuildHookType(delegateType);
        return Activator.CreateInstance(type, this)!;
    }

    private static ModuleBuilder CreateModule()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("BatchAHookDoubles"), AssemblyBuilderAccess.Run);
        var ctor = typeof(System.Runtime.CompilerServices.IgnoresAccessChecksToAttribute).GetConstructor([typeof(string)])!;
        foreach (var target in new[] { typeof(Hook<>).Assembly, typeof(TitleScreenBackgroundService).Assembly,
                     typeof(BatchHookState).Assembly })
            assembly.SetCustomAttribute(new CustomAttributeBuilder(ctor, [target.GetName().Name!]));
        return assembly.DefineDynamicModule("HookDoubles");
    }

    private static Type BuildHookType(Type delegateType)
    {
        var baseType = typeof(Hook<>).MakeGenericType(delegateType);
        var type = Module.DefineType("Hook" + HookTypes.Count, TypeAttributes.Public, baseType);
        var state = type.DefineField("_state", typeof(BatchHookState), FieldAttributes.Private | FieldAttributes.InitOnly);
        var factory = type.DefineConstructor(MethodAttributes.Public, CallingConventions.Standard, [typeof(BatchHookState)]);
        var il = factory.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_0);
        il.Emit(OpCodes.Conv_I);
        il.Emit(OpCodes.Call, baseType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(nint)], null)!);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldarg_1);
        il.Emit(OpCodes.Stfld, state);
        il.Emit(OpCodes.Ret);

        Forward("get_Original", "get_Original", delegateType);
        Forward("get_IsEnabled", "get_Enabled");
        Forward("Enable", nameof(Enable));
        Forward("Disable", nameof(Disable));
        Forward("Dispose", nameof(DisposeHook), dispose: true);
        return type.CreateType()!;

        void Forward(string method, string handler, Type? cast = null, bool dispose = false)
        {
            var inherited = baseType.GetMethod(method)!;
            var implementation = type.DefineMethod(method, MethodAttributes.Public | MethodAttributes.Virtual, inherited.ReturnType, []);
            var body = implementation.GetILGenerator();
            body.Emit(OpCodes.Ldarg_0);
            body.Emit(OpCodes.Ldfld, state);
            body.Emit(OpCodes.Callvirt, typeof(BatchHookState).GetMethod(handler)!);
            if (cast != null) body.Emit(OpCodes.Castclass, cast);
            if (dispose)
            {
                body.Emit(OpCodes.Ldarg_0);
                body.Emit(OpCodes.Call, inherited);
            }
            body.Emit(OpCodes.Ret);
            type.DefineMethodOverride(implementation, inherited);
        }
    }
}

// The test-only dynamic assembly needs access to the internal constructor and delegate types.
namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute(string assemblyName) : Attribute
    {
        public string AssemblyName { get; } = assemblyName;
    }
}
