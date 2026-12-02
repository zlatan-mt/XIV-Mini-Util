using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace XivMiniUtil.Services.TitleBackground;

internal sealed class TitleBackgroundAddressResolver
{
    public nint CreateScene { get; private set; }
    public nint LobbyUpdate { get; private set; }
    public nint LoadLobbyScene { get; private set; }
    public nint LobbyCurrentMap { get; private set; }
    public nint UpdateLobbyUIStage { get; private set; }
    public nint SetCameraCurveMidPoint { get; private set; }
    public nint CalculateCameraCurveLowAndHighPoint { get; private set; }
    public string LastError { get; private set; } = string.Empty;

    public bool Resolve(ISigScanner scanner, Configuration configuration)
    {
        // Dalamud's text scanner resolves an initial E8/E9 rel32 to its function address.
        // Do not look for arbitrary calls inside the resolved function.
        CreateScene = ResolveText(scanner, configuration.TitleBackgroundCreateSceneSignature, TitleBackgroundKnownSignatures.CreateScene);
        LobbyUpdate = ResolveText(scanner, configuration.TitleBackgroundLobbyUpdateSignature, TitleBackgroundKnownSignatures.LobbyUpdate);
        LoadLobbyScene = ResolveText(scanner, configuration.TitleBackgroundLoadLobbySceneSignature, TitleBackgroundKnownSignatures.LoadLobbyScene);
        var mapSignature = UseKnown(configuration.TitleBackgroundLobbyCurrentMapSignature, TitleBackgroundKnownSignatures.LobbyCurrentMap);
        var dataStart = scanner.Module.BaseAddress + scanner.DataSectionOffset;
        LobbyCurrentMap = scanner.TryGetStaticAddressFromSig(mapSignature, out var map)
            && map >= dataStart && map - dataStart <= scanner.DataSectionSize - sizeof(short) ? map : 0;

        LastError = CreateScene == 0 ? "CreateScene signature not resolved"
            : LobbyUpdate == 0 ? "LobbyUpdate signature not resolved"
            : LoadLobbyScene == 0 ? "LoadLobbyScene signature not resolved"
            : LobbyCurrentMap == 0 ? "LobbyCurrentMap signature not resolved"
            : string.Empty;
        if (LastError.Length != 0)
            return false;

        UpdateLobbyUIStage = ResolveText(scanner, AgentLobby.Addresses.UpdateLobbyUIStage.String, string.Empty);
        SetCameraCurveMidPoint = ResolveText(scanner, configuration.TitleBackgroundSetCameraCurveMidPointSignature,
            TitleBackgroundKnownSignatures.SetCameraCurveMidPoint);
        CalculateCameraCurveLowAndHighPoint = ResolveText(scanner, configuration.TitleBackgroundCalculateCameraCurveLowAndHighPointSignature,
            TitleBackgroundKnownSignatures.CalculateCameraCurveLowAndHighPoint);
        return true;
    }

    private static string UseKnown(string? configured, string known)
        => string.IsNullOrWhiteSpace(configured) ? known : configured.Trim();

    private static nint ResolveText(ISigScanner scanner, string? configured, string known)
    {
        var signature = UseKnown(configured, known);
        if (signature.Length == 0 || !scanner.TryScanText(signature, out var address))
            return 0;

        var textStart = scanner.Module.BaseAddress + scanner.TextSectionOffset;
        return address >= textStart && address - textStart < scanner.TextSectionSize ? address : 0;
    }
}
