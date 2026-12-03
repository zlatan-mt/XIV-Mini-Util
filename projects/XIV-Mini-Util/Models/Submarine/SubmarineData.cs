// Path: projects/XIV-Mini-Util/Models/Submarine/SubmarineData.cs
using System.Text.Json.Serialization;

namespace XivMiniUtil.Models.Submarine;

public enum SubmarineStatus
{
    Unknown,
    Exploring,
    Completed
}

public sealed record SubmarineData
{
    public string Name { get; init; } = string.Empty;
    public ushort Rank { get; init; }
    
    // 常にUTCで保持
    public DateTime ReturnTime { get; init; }
    public DateTime RegisterTime { get; init; }
    public DateTime LastNotifiedReturnTime { get; init; } = DateTime.MinValue;

    public DateTime ObservedAtUtc { get; init; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SubmarineStatus Status { get; init; } = SubmarineStatus.Unknown;
}

public sealed record CharacterSubmarines
{
    public string CharacterName { get; init; } = string.Empty;
    public IReadOnlyList<SubmarineData> Submarines { get; init; } = [];
    public DateTime RosterObservedAtUtc { get; init; }
}
