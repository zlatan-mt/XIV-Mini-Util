// Path: projects/XIV-Mini-Util/Windows/Components/SettingsTab.cs
// Description: 設定タブのUIと設定入出力を担当する
// Reason: MainWindowから設定UIを分離するため
using System.Numerics;
using ImGui = Dalamud.Bindings.ImGui.ImGui;
using ImGuiKey = Dalamud.Bindings.ImGui.ImGuiKey;
using ImGuiTableColumnFlags = Dalamud.Bindings.ImGui.ImGuiTableColumnFlags;
using ImGuiTableFlags = Dalamud.Bindings.ImGui.ImGuiTableFlags;
using ImGuiWindowFlags = Dalamud.Bindings.ImGui.ImGuiWindowFlags;
using XivMiniUtil.Services.CharaSelect;
using XivMiniUtil.Services.Common;
using XivMiniUtil.Services.Desynth;
using XivMiniUtil.Services.Materia;
using XivMiniUtil.Services.Notification;
using XivMiniUtil.Services.Shop;
using XivMiniUtil.Services.TitleBackground;

namespace XivMiniUtil.Windows.Components;

public sealed partial class SettingsTab : ITabComponent
{
    private readonly Configuration _configuration;
    private readonly DevDiagnosticsService _devDiagnostics;
    private readonly string _configDirectory;
    private readonly ShopDataCache _shopDataCache;
    private readonly DiscordService _discordService;
    private readonly DutyReadyNotificationService _dutyReadyNotificationService;
    private readonly CharaSelectService _charaSelectService;
    private readonly TitleScreenBackgroundService _titleScreenBackgroundService;
    private readonly MateriaExtractService _materiaExtractService;
    private readonly MateriaRetrievalService _materiaRetrievalService;
    private readonly DesynthService _desynthService;

    private int _settingsCategoryIndex;
    private string _shopAreaFilter = string.Empty;
    private string _cachedShopAreaFilter = string.Empty;
    private int _cachedPriorityHash;
    private int _cachedTerritoryGroupsVersion = -1;
    private List<ShopTerritoryGroup> _cachedFilteredTerritories = new();
    private string _importBase64 = string.Empty;
    private bool _showImportConfirm;
    private Configuration? _pendingImportConfig;
    private string? _configIoMessage;
    private string? _devDiagnosticsMessage;
    private Task<string>? _devDiagnosticsWrite;
    private Vector4 _configIoMessageColor = new(0.9f, 0.9f, 0.9f, 1f);

    // Submarine Settings State

    public SettingsTab(
        Configuration configuration,
        DevDiagnosticsService devDiagnostics,
        string configDirectory,
        ShopDataCache shopDataCache,
        DiscordService discordService,
        DutyReadyNotificationService dutyReadyNotificationService,
        CharaSelectService charaSelectService,
        TitleScreenBackgroundService titleScreenBackgroundService,
        MateriaExtractService materiaExtractService,
        MateriaRetrievalService materiaRetrievalService,
        DesynthService desynthService)
    {
        _configuration = configuration;
        _devDiagnostics = devDiagnostics;
        _configDirectory = configDirectory;
        _shopDataCache = shopDataCache;
        _discordService = discordService;
        _dutyReadyNotificationService = dutyReadyNotificationService;
        _charaSelectService = charaSelectService;
        _titleScreenBackgroundService = titleScreenBackgroundService;
        _materiaExtractService = materiaExtractService;
        _materiaRetrievalService = materiaRetrievalService;
        _desynthService = desynthService;
    }

    public void Draw()
    {
        if (ImGui.BeginTable("SettingsLayout", 2, ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("Category", ImGuiTableColumnFlags.WidthFixed, 180f);
            ImGui.TableSetupColumn("Content", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableNextRow();

            ImGui.TableSetColumnIndex(0);
            DrawSettingsCategoryList();

            ImGui.TableSetColumnIndex(1);
            DrawSettingsCategoryContent();

            ImGui.EndTable();
        }

    }

    public void Dispose()
    {
    }

    private void DrawSettingsCategoryList()
    {
        var categories = new[]
        {
            "マテリア・分解",
            "ショップ検索",
            "シャキ通知",
            "ログイン背景",
            "キャラ選択",
            "潜水艦",
            "バックアップ",
        };

        if (ImGui.BeginChild("SettingsCategories", new Vector2(0, 0), true))
        {
            for (var i = 0; i < categories.Length; i++)
            {
                if (ImGui.Selectable(categories[i], _settingsCategoryIndex == i))
                {
                    _settingsCategoryIndex = i;
                }
            }
        }

        ImGui.EndChild();
    }

    private void DrawSettingsCategoryContent()
    {
        ImGui.BeginChild("SettingsContent", new Vector2(0, 0), false);

        switch (_settingsCategoryIndex)
        {
            case 0:
                DrawDesynthSettings();
                break;
            case 1:
                DrawShopSearchSettings();
                break;
            case 2:
                DrawDutyReadySettings();
                break;
            case 3:
                DrawTitleBackgroundSettings();
                break;
            case 4:
                DrawCharaSelectEmoteSettings();
                break;
            case 5:
                DrawSubmarineSettings();
                break;
            case 6:
                DrawConfigIoSection();
                DrawDevDiagnosticsSection();
                break;
            default:
                DrawDesynthSettings();
                break;
        }

        ImGui.EndChild();
    }

    private void DrawConfigIoSection()
    {
        ImGui.Text("設定のバックアップ");
        ImGui.Separator();
        ImGui.TextUnformatted("※Discord Webhook URL を含むため、他人へ共有しないでください");

        if (ImGui.Button("エクスポート (クリップボード)"))
        {
            var exportText = _configuration.ExportToBase64();
            ImGui.SetClipboardText(exportText);
            SetConfigIoMessage("エクスポートしました。", false);
        }

        ImGui.SameLine();
        if (ImGui.Button("クリップボードから読み込み"))
        {
            _importBase64 = ImGui.GetClipboardText() ?? string.Empty;
        }

        var io = ImGui.GetIO();
        var pastePressed = io.KeyCtrl && ImGui.IsKeyPressed(ImGuiKey.V)
            || io.KeyShift && ImGui.IsKeyPressed(ImGuiKey.Insert);
        var pasteText = pastePressed ? ImGui.GetClipboardText() : null;
        ImGui.InputTextMultiline("##ImportBase64", ref _importBase64,
            GetBackupInputCapacity(_importBase64, pasteText), new Vector2(-1, 80));

        if (ImGui.Button("インポート"))
        {
            if (_configuration.TryParseImport(_importBase64, out var imported, out var error))
            {
                _pendingImportConfig = imported;
                _showImportConfirm = true;
            }
            else
            {
                SetConfigIoMessage(error, true);
            }
        }

        DrawImportConfirmDialog();

        if (!string.IsNullOrWhiteSpace(_configIoMessage))
        {
            ImGui.TextColored(_configIoMessageColor, _configIoMessage);
        }
    }

    internal static int GetBackupInputCapacity(string text, string? pasteText = null) =>
        Math.Max(65_536, System.Text.Encoding.UTF8.GetByteCount(text)
            + System.Text.Encoding.UTF8.GetByteCount(pasteText ?? string.Empty) + 1);

    private void DrawDevDiagnosticsSection()
    {
        ImGui.Spacing();
        ImGui.Separator();

        var enabled = _devDiagnostics.IsEnabled;
        if (ImGui.Checkbox("Devモード（診断ログを記録）", ref enabled))
        {
            _configuration.DevModeEnabled = enabled;
            _configuration.Save();
            if (enabled)
            {
                _devDiagnostics.Record("Settings", "Devモードを有効にしました。");
            }
            else
            {
                _devDiagnostics.Clear();
            }

            _devDiagnosticsMessage = null;
        }

        if (!enabled)
        {
            return;
        }

        if (_devDiagnosticsWrite is { IsCompletedSuccessfully: true } finished)
        {
            _devDiagnosticsMessage = finished.Result;
            _devDiagnosticsWrite = null;
        }

        ImGui.TextUnformatted($"記録件数: {_devDiagnostics.EventCount} 件");
        ImGui.BeginDisabled(_devDiagnosticsWrite != null);
        if (ImGui.Button("診断ログを保存＆コピー"))
        {
            try
            {
                var snapshot = _devDiagnostics.BuildSnapshotText(MainWindow.BuildInfo,
                    _titleScreenBackgroundService.GetDevState().Concat(_charaSelectService.GetDevState()));
                ImGui.SetClipboardText(snapshot);
                _devDiagnosticsMessage = "コピーしました。ファイルに保存中です。";
                _devDiagnosticsWrite = Task.Run(() =>
                {
                    try
                    {
                        _devDiagnostics.SaveSnapshot(_configDirectory, snapshot);
                        return "dev-diagnostics-latest.txt に保存し、コピーしました。";
                    }
                    catch (Exception)
                    {
                        return "コピーしました。診断ログのファイル保存に失敗しました。";
                    }
                });
            }
            catch (Exception)
            {
                _devDiagnosticsMessage = "診断ログの保存またはコピーに失敗しました。";
            }
        }

        ImGui.EndDisabled();
        ImGui.SameLine();
        if (ImGui.Button("クリア"))
        {
            _devDiagnostics.Clear();
            _devDiagnosticsMessage = "記録をクリアしました。";
        }

        if (_devDiagnosticsMessage is { } message)
        {
            ImGui.TextUnformatted(message);
        }
    }

    private void DrawImportConfirmDialog()
    {
        if (_showImportConfirm)
        {
            ImGui.OpenPopup("設定インポート確認");
            _showImportConfirm = false;
        }

        var dialogOpen = true;
        if (ImGui.BeginPopupModal("設定インポート確認", ref dialogOpen, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.Text("現在の設定を上書きします。");
            ImGui.Text("よろしいですか？");
            ImGui.Separator();

            if (ImGui.Button("インポートする"))
            {
                if (_pendingImportConfig != null)
                {
                    _configuration.ApplyFrom(_pendingImportConfig);
                    _materiaExtractService.SyncFromConfiguration();
                    _materiaRetrievalService.SyncFromConfiguration();
                    _desynthService.SyncFromConfiguration();
                    _configuration.Save();
                    _charaSelectService.SyncFromConfiguration();
                    _titleScreenBackgroundService.ReloadNativeIntegration();
                    SetConfigIoMessage("インポートしました。", false);
                }

                _pendingImportConfig = null;
                ImGui.CloseCurrentPopup();
            }

            ImGui.SameLine();
            if (ImGui.Button("キャンセル"))
            {
                _pendingImportConfig = null;
                ImGui.CloseCurrentPopup();
            }

            ImGui.EndPopup();
        }
    }

    private void SetConfigIoMessage(string message, bool isError)
    {
        _configIoMessage = message;
        _configIoMessageColor = isError
            ? new Vector4(0.9f, 0.3f, 0.3f, 1f)
            : new Vector4(0.3f, 0.7f, 0.4f, 1f);
    }


}
