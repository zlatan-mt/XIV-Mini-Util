internal static partial class TestRunner
{
    private static void AddTitleBackgroundUiContractTests(List<LogicTestCase> tests)
    {
        var components = Path.Combine(FindRepositoryRoot(), "projects", "XIV-Mini-Util", "Windows", "Components");
        var source = File.ReadAllText(Path.Combine(components, "SettingsTab.TitleBackground.cs"));
        var body = ExtractMethodBody(source, "private void DrawTitleBackgroundSettings(");
        tests.Add(new(720, "normal title settings has a selector and at most two view actions", () =>
            CountOccurrences(body, "ImGui.BeginCombo(") == 1 && CountOccurrences(body, "ImGui.Button(") == 2
            && CountOccurrences(body, "ImGui.Selectable(") == 2 && CountOccurrences(body, "ImGui.TextUnformatted(") <= 2
            && body.Contains("SetEnabled(false)") && body.Contains("SelectTitleBackgroundPreset(candidate.Id)")
            && body.Contains("if (canSave && ImGui.Button(\"現在の構図を保存##")
            && body.Contains("TryCaptureCharaSelectViewFromCurrentCamera(")
            && ExtractMethodBody(body, "if (_titleScreenBackgroundService.HasSavedCharaSelectView())")
                .Contains("ImGui.Button(\"初期状態に戻す##TitleBackgroundViewReset\")")
            && body.Contains("ResetSavedCharaSelectView()")
            && !body.Contains("Developer") && !body.Contains("QuickCheck") && !body.Contains("Diagnostics")
            && !body.Contains("CollapsingHeader(") && !body.Contains("TreeNode(")
            && !body.Contains("ImGui.Checkbox(") && !body.Contains("ImGui.Input")));

        var dev = File.ReadAllText(Path.Combine(components, "SettingsTab.cs"));
        tests.Add(new(721, "save and copy includes both feature summaries in the same dev snapshot", () =>
            dev.Contains("_titleScreenBackgroundService.GetDevState().Concat(_charaSelectService.GetDevState())")
            && dev.Contains("SaveSnapshot(") && dev.Contains("SetClipboardText(")));
    }
}
