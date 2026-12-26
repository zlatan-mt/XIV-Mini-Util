// Path: projects/XIV-Mini-Util/Windows/Components/SubmarineTab.cs
// Description: 潜水艦タブのUI描画を担当する
// Reason: MainWindowから潜水艦表示ロジックを分離するため
using Dalamud.Bindings.ImGui;
using System.Numerics;
using ImGui = Dalamud.Bindings.ImGui.ImGui;
using ImGuiTableColumnFlags = Dalamud.Bindings.ImGui.ImGuiTableColumnFlags;
using ImGuiTableFlags = Dalamud.Bindings.ImGui.ImGuiTableFlags;
using XivMiniUtil.Models.Submarine;
using XivMiniUtil.Services.Submarine;

namespace XivMiniUtil.Windows.Components;

public sealed class SubmarineTab : ITabComponent
{
    private readonly Configuration _configuration;
    private readonly SubmarineDataStorage _submarineDataStorage;
    private (ulong Id, string Name, string Label)[] _tabs = [];
    private IReadOnlyDictionary<ulong, CharacterSubmarines>? _snapshot;
    private DateTime _summaryAtUtc;
    private string _returnedCountText = string.Empty;
    private SubmarineSummaryNextReturn? _nextReturn;

    public SubmarineTab(Configuration configuration, SubmarineDataStorage submarineDataStorage)
    {
        _configuration = configuration;
        _submarineDataStorage = submarineDataStorage;
    }

    public void Draw()
    {
        ImGui.Text("潜水艦探索状況");
        ImGui.Separator();

        if (!_configuration.SubmarineTrackerEnabled)
        {
            ImGui.Text("この機能は現在無効化されています。設定タブで有効にしてください。");
            return;
        }

        var allData = _submarineDataStorage.GetAll();
        var nowUtc = DateTime.UtcNow;
        RefreshSnapshot(allData, nowUtc);
        if (allData.Count == 0)
        {
            ImGui.Text("潜水艦情報がありません。FCハウスに入室してください。");
            return;
        }

        DrawSummary(nowUtc);

        if (ImGui.BeginTabBar("SubmarineChars"))
        {
            foreach (var tab in _tabs)
            {
                if (ImGui.BeginTabItem(tab.Label))
                {
                    DrawSubmarineList(allData[tab.Id].Submarines);
                    ImGui.EndTabItem();
                }
            }
            ImGui.EndTabBar();
        }
    }

    private void RefreshSnapshot(IReadOnlyDictionary<ulong, CharacterSubmarines> allData, DateTime nowUtc)
    {
        // GetAll returns the same immutable snapshot until a character or submarine changes.
        if (!ReferenceEquals(allData, _snapshot))
        {
            Array.Resize(ref _tabs, allData.Count);
            var index = 0;
            foreach (var (id, character) in allData)
            {
                ref var tab = ref _tabs[index++];
                var name = string.IsNullOrEmpty(character.CharacterName) ? $"ID: {id}" : character.CharacterName;
                if (tab.Id != id || tab.Name != name)
                    tab = (id, name, $"{name}##{id}");
            }
        }
        else if (nowUtc >= _summaryAtUtc && (_nextReturn is null || nowUtc < _nextReturn.Value.ReturnTimeUtc))
        {
            return;
        }

        var summary = SubmarineSummaryCalculator.Calculate(allData, nowUtc);
        _snapshot = allData;
        _summaryAtUtc = nowUtc;
        _returnedCountText = $"帰還済み（全キャラクター）: {summary.ReturnedCount}隻";
        _nextReturn = summary.NextReturn;
    }

    private void DrawSummary(DateTime nowUtc)
    {
        ImGui.Text(_returnedCountText);

        if (_nextReturn is not { } nextReturn)
        {
            ImGui.Text("次の帰還: なし");
            return;
        }

        var localTime = nextReturn.ReturnTimeUtc.ToLocalTime();
        var remaining = nextReturn.ReturnTimeUtc - nowUtc;
        ImGui.Text($"次の帰還: {nextReturn.CharacterName} / {nextReturn.SubmarineName} ({localTime:MM/dd HH:mm}, あと {FormatTimeSpan(remaining)})");
    }

    public void Dispose()
    {
    }

    private void DrawSubmarineList(IReadOnlyList<SubmarineData> submarines)
    {
        if (submarines.Count == 0)
        {
            ImGui.Text("登録されている潜水艦がありません。");
            return;
        }

        if (ImGui.BeginTable("SubmarineTable", 4, ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
        {
            ImGui.TableSetupColumn("名称");
            ImGui.TableSetupColumn("ランク", ImGuiTableColumnFlags.WidthFixed, 50f);
            ImGui.TableSetupColumn("状態", ImGuiTableColumnFlags.WidthFixed, 100f);
            ImGui.TableSetupColumn("帰還時刻 (Local)");
            ImGui.TableHeadersRow();

            for (var i = 0; i < submarines.Count; i++)
            {
                var sub = submarines[i];
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.Text(sub.Name);

                ImGui.TableSetColumnIndex(1);
                ImGui.Text(sub.Rank.ToString());

                ImGui.TableSetColumnIndex(2);
                var hasReturnTime = sub.ReturnTime > DateTime.UnixEpoch;
                var statusText = !hasReturnTime ? "待機" : sub.Status switch
                {
                    SubmarineStatus.Exploring => "探索中",
                    SubmarineStatus.Completed => "完了",
                    _ => "不明"
                };

                // 探索中でも時間が過ぎていれば完了扱い（メモリ上のステータス更新がまだの場合など）
                // ただしStatusプロパティはメモリ読み取り時に判定されているはず
                var now = DateTime.UtcNow;
                if (hasReturnTime && sub.Status == SubmarineStatus.Exploring && sub.ReturnTime <= now)
                {
                    statusText = "完了 (未更新)";
                    ImGui.TextColored(new Vector4(0f, 1f, 0f, 1f), statusText);
                }
                else if (hasReturnTime && sub.Status == SubmarineStatus.Completed)
                {
                    ImGui.TextColored(new Vector4(0f, 1f, 0f, 1f), statusText);
                }
                else
                {
                    ImGui.Text(statusText);
                }

                ImGui.TableSetColumnIndex(3);
                if (hasReturnTime)
                {
                    var localTime = sub.ReturnTime.ToLocalTime();
                    var remaining = sub.ReturnTime - now;

                    if (remaining.TotalSeconds > 0)
                    {
                        ImGui.Text($"{localTime:MM/dd HH:mm} (あと {FormatTimeSpan(remaining)})");
                    }
                    else
                    {
                        ImGui.Text($"{localTime:MM/dd HH:mm}");
                    }
                }
                else
                {
                    ImGui.Text("-");
                }
            }

            ImGui.EndTable();
        }
    }

    private static string FormatTimeSpan(TimeSpan ts)
    {
        if (ts.TotalDays >= 1) return $"{ts.Days}日{ts.Hours}時間";
        if (ts.TotalHours >= 1) return $"{ts.Hours}時間{ts.Minutes}分";
        return $"{ts.Minutes}分";
    }
}

internal readonly record struct SubmarineSummary(
    int ReturnedCount,
    SubmarineSummaryNextReturn? NextReturn);

internal readonly record struct SubmarineSummaryNextReturn(
    string CharacterName,
    string SubmarineName,
    DateTime ReturnTimeUtc);

internal static class SubmarineSummaryCalculator
{
    public static SubmarineSummary Calculate(
        IReadOnlyDictionary<ulong, CharacterSubmarines> allData,
        DateTime nowUtc)
    {
        var evaluationTimeUtc = AsUtc(nowUtc);
        var returnedCount = 0;
        SubmarineSummaryNextReturn? nextReturn = null;

        foreach (var characterEntry in allData)
        {
            var characterInfo = characterEntry.Value;
            var characterName = string.IsNullOrWhiteSpace(characterInfo.CharacterName)
                ? "キャラクター名不明"
                : characterInfo.CharacterName;

            foreach (var submarine in characterInfo.Submarines)
            {
                var returnTimeUtc = AsUtc(submarine.ReturnTime);
                if (returnTimeUtc <= DateTime.UnixEpoch) continue;

                if (submarine.Status == SubmarineStatus.Completed
                    || (submarine.Status == SubmarineStatus.Exploring && returnTimeUtc <= evaluationTimeUtc))
                {
                    returnedCount++;
                }

                if (returnTimeUtc <= evaluationTimeUtc)
                {
                    continue;
                }

                if (nextReturn is null || returnTimeUtc < nextReturn.Value.ReturnTimeUtc)
                {
                    nextReturn = new SubmarineSummaryNextReturn(
                        characterName,
                        submarine.Name,
                        returnTimeUtc);
                }
            }
        }

        return new SubmarineSummary(returnedCount, nextReturn);
    }

    private static DateTime AsUtc(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        };
    }
}
