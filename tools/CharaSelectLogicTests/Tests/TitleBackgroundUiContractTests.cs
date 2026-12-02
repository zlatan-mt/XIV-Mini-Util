internal static partial class TestRunner
{
    private static void AddTitleBackgroundUiContractTests(List<LogicTestCase> tests)
    {
        var components = Path.Combine(FindRepositoryRoot(), "projects", "XIV-Mini-Util", "Windows", "Components");
        var source = File.ReadAllText(Path.Combine(components, "SettingsTab.TitleBackground.cs"));
        var body = ExtractMethodBody(source, "private void DrawTitleBackgroundSettings(");
        tests.Add(new(720, "normal title settings has a selector and one contextual action", () =>
            CountOccurrences(body, "ImGui.BeginCombo(") == 1 && CountOccurrences(body, "ImGui.Button(") == 1
            && CountOccurrences(body, "ImGui.Selectable(") == 2 && CountOccurrences(body, "ImGui.TextUnformatted(") <= 2
            && body.Contains("SetEnabled(false)") && body.Contains("SelectTitleBackgroundPreset(candidate.Id)")
            && body.Contains("TryCaptureCharaSelectViewFromCurrentCamera(") && body.Contains("ResetSimpleTitleBackgroundSettings()")
            && !body.Contains("Developer") && !body.Contains("QuickCheck") && !body.Contains("Diagnostics")
            && !body.Contains("ImGui.Checkbox(") && !body.Contains("ImGui.Input")));

        var dev = File.ReadAllText(Path.Combine(components, "SettingsTab.cs"));
        tests.Add(new(721, "save and copy includes both feature summaries in the same dev snapshot", () =>
            dev.Contains("_titleScreenBackgroundService.GetDevState().Concat(_charaSelectService.GetDevState())")
            && dev.Contains("SaveSnapshot(") && dev.Contains("SetClipboardText(")));
    }
}
