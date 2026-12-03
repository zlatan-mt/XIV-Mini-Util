// Path: projects/XIV-Mini-Util/Services/CharaSelect/CharaSelectCharacterApplier.cs
// Description: キャラ選択画面の表示キャラクターへロビー情報を反映する
// Reason: 声ID反映をゲーム非依存テストで検証できる単位に分けるため
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace XivMiniUtil.Services.CharaSelect;

internal static unsafe class CharaSelectCharacterApplier
{
    public static void ApplyVoice(Character* character, ushort voiceId)
        => character->Vfx.VoiceId = voiceId;
}
