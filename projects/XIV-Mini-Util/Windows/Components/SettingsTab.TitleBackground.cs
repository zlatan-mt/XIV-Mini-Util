using ImGui = Dalamud.Bindings.ImGui.ImGui;
using XivMiniUtil.Services.TitleBackground;

namespace XivMiniUtil.Windows.Components;

public sealed partial class SettingsTab
{
    private string _titleBackgroundViewMessage = string.Empty;

    private void DrawTitleBackgroundSettings()
    {
        var selectedId = _configuration.TitleBackgroundOverrideEnabled
            ? _configuration.TitleBackgroundCharacterSelectOverrideCandidateId : string.Empty;
        var preview = TitleBackgroundCharacterSelectOverrideCandidateRegistry.TryGet(selectedId, out var selected)
            ? selected.DisplayName : "OFF";
        if (ImGui.BeginCombo("背景##TitleBackgroundPreset", preview))
        {
            if (ImGui.Selectable("OFF", preview == "OFF"))
            {
                _titleScreenBackgroundService.SetEnabled(false);
                _titleBackgroundViewMessage = string.Empty;
            }

            foreach (var candidate in TitleBackgroundCharacterSelectOverrideCandidateRegistry.All)
            {
                if (ImGui.Selectable(candidate.DisplayName, candidate.Id == selectedId))
                {
                    _titleScreenBackgroundService.SelectTitleBackgroundPreset(candidate.Id);
                    _titleBackgroundViewMessage = string.Empty;
                }
            }
            ImGui.EndCombo();
        }

        var canSave = _titleScreenBackgroundService.IsCharaSelectViewCaptureAvailable();
        if (canSave && ImGui.Button("現在の構図を保存##TitleBackgroundView"))
            _titleScreenBackgroundService.TryCaptureCharaSelectViewFromCurrentCamera(out _titleBackgroundViewMessage);

        if (_titleScreenBackgroundService.HasSavedCharaSelectView())
        {
            if (canSave)
                ImGui.SameLine();
            if (ImGui.Button("初期状態に戻す##TitleBackgroundViewReset"))
            {
                _titleScreenBackgroundService.ResetSavedCharaSelectView();
                _titleBackgroundViewMessage = string.Empty;
            }
        }

        ImGui.TextUnformatted(_titleScreenBackgroundService.GetStatusText());
        if (_titleBackgroundViewMessage.Length != 0)
            ImGui.TextUnformatted(_titleBackgroundViewMessage);
    }
}
