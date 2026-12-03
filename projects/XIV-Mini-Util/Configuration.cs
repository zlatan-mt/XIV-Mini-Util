// Path: projects/XIV-Mini-Util/Configuration.cs
// Description: プラグイン設定の保存と読み込みを管理する
// Reason: 再起動後もユーザー設定を維持するため
// RELEVANT FILES: projects/XIV-Mini-Util/Plugin.cs, projects/XIV-Mini-Util/Windows/MainWindow.cs, projects/XIV-Mini-Util/Services/ShopDataCache.cs
using Dalamud.Configuration;
using Dalamud.Plugin;
using System.Text;
using System.Text.Json;

namespace XivMiniUtil;

[Serializable]
public sealed partial class Configuration : IPluginConfiguration
{
    public const int ExportVersion = 1;
    public const int CurrentVersion = 7;

    public int Version { get; set; } = CurrentVersion;

    private IDalamudPluginInterface? _pluginInterface;

    public void Initialize(IDalamudPluginInterface pluginInterface)
        => Initialize(pluginInterface, recoveredTitleBackground: false);

    internal void Initialize(IDalamudPluginInterface pluginInterface, bool recoveredTitleBackground)
    {
        EnsureSupportedVersion();
        _pluginInterface = pluginInterface;

        if (NormalizeAndMigrate() || recoveredTitleBackground)
        {
            Save();
        }
    }

    public void Save()
    {
        // 設定変更時は即時保存する
        if (Version <= CurrentVersion)
            _pluginInterface?.SavePluginConfig(this);
    }

    public string ExportToBase64()
    {
        var envelope = new ConfigurationEnvelope(ExportVersion, BuildExportSnapshot());
        var json = JsonSerializer.Serialize(envelope);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
    }

    public bool TryParseImport(string base64, out Configuration imported, out string errorMessage)
    {
        imported = new Configuration();
        errorMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(base64))
        {
            errorMessage = "インポート文字列が空です。";
            return false;
        }

        try
        {
            var json = Encoding.UTF8.GetString(Convert.FromBase64String(base64.Trim()));
            var envelope = JsonSerializer.Deserialize<ConfigurationEnvelope>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
            });

            if (envelope == null || envelope.Config == null)
            {
                errorMessage = "設定データを読み取れませんでした。";
                return false;
            }

            if (envelope.Version != ExportVersion)
            {
                errorMessage = $"バージョンが一致しません。(期待: {ExportVersion} / 取得: {envelope.Version})";
                return false;
            }

            if (envelope.Config.Version > CurrentVersion)
            {
                errorMessage = $"この設定は新しいバージョンのプラグインで作成されています。(取得: {envelope.Config.Version})";
                return false;
            }

            imported = envelope.Config;
            imported.NormalizeAndMigrate();
            return true;
        }
        catch (FormatException)
        {
            errorMessage = "Base64形式が正しくありません。";
            return false;
        }
        catch (JsonException)
        {
            errorMessage = "JSON形式が正しくありません。";
            return false;
        }
        catch (Exception)
        {
            errorMessage = "読み込み中にエラーが発生しました。";
            return false;
        }
    }

    public void ApplyFrom(Configuration source)
    {
        EnsureSupportedVersion();
        source.EnsureSupportedVersion();
        // 外部入力の設定値はここで安全な範囲に収める
        Version = CurrentVersion;
        ApplyCoreFeatureSettingsFrom(source);
        DutyReadySoundNotificationEnabled = source.DutyReadySoundNotificationEnabled;
        DutyReadySoundDurationSeconds = Math.Clamp(source.DutyReadySoundDurationSeconds, 3, 30);
        ApplyCharaSelectFrom(source);
        ApplyTitleBackgroundFrom(source);
        NormalizeAndMigrate();
    }

    internal void EnsureSupportedVersion()
    {
        if (Version > CurrentVersion)
            throw new NotSupportedException($"Configuration version {Version} requires a newer XIV Mini Util.");
    }

    internal bool NormalizeAndMigrate()
    {
        var changed = false;

        EnsureSupportedVersion();
        if (Version < CurrentVersion)
        {
            Version = CurrentVersion;
            changed = true;
        }

        changed |= NormalizeCoreFeatureSettings();
        changed |= NormalizeCharaSelectSettings();
        changed |= NormalizeTitleBackgroundSettings();

        return changed;
    }

    private static int Clamp(int value, int min, int max, out bool changed)
    {
        var clamped = Math.Clamp(value, min, max);
        changed = clamped != value;
        return clamped;
    }

    private static bool DictionaryListEquals(Dictionary<ulong, List<uint>> left, Dictionary<ulong, List<uint>> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var pair in left)
        {
            if (!right.TryGetValue(pair.Key, out var values)
                || pair.Value == null
                || !pair.Value.SequenceEqual(values))
            {
                return false;
            }
        }

        return true;
    }

    private Configuration BuildExportSnapshot()
    {
        var snapshot = new Configuration();
        snapshot.ApplyFrom(this);
        return snapshot;
    }

    private sealed record ConfigurationEnvelope(int Version, Configuration Config);
}
