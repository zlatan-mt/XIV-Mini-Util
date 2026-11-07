# Agent guide — Title Background / Character Select 恒久契約

> **現在のステータス（2026-12-02 スリム化・Devモード一本化後）**: **本番コアのみ維持・原則凍結（maintenance-only）**。
> ログイン背景機能自体は削除・無効化せず今後もそのまま利用を継続する。旧来の巨大診断群（OneClick / QuickCheck / Timeline / ColdStart自動録画 / Probes / V2 / FixOn）は撤去し、必要時のみ既定 OFF の統一 `DevDiagnosticsService`（設定 > バックアップ > Devモード）から「診断ログを保存＆コピー」で取得する構成へ簡素化済み。編集・調査を再開してよいのは、①大型パッチ等によるビルド破損・クラッシュ・致命的不具合の最小限の復旧、②ユーザーの明示的な指示がある場合のみ。再開時は以下の安全境界と最小UI契約をすべて維持する。

**いつ読むか**: Title Background / Character Select フィーチャーに触れるときだけ。root
`AGENTS.md` からここへ conditional route される。この契約はフィーチャー横断で、
1つの directory subtree に収まらないため nested `AGENTS.md` ではなく通常ドキュメントとして置く。

**scope（このどれかに触れるなら読む）**:

- `projects/XIV-Mini-Util/Services/TitleBackground/`
- `projects/XIV-Mini-Util/Services/CharaSelect/`
- `projects/XIV-Mini-Util/Windows/Components/SettingsTab.TitleBackground.cs` / `SettingsTab.CharaSelect.cs`
- `projects/XIV-Mini-Util/Configuration.TitleBackground.cs` / `Configuration.CharaSelect.cs`
- `tools/CharaSelectLogicTests/`

関連: `/title-background` skill（カメラ・配置・環境・保存view・facing・診断コードの境界と蓄積知見。実装・レビュー・実機レポート判読の前に必ず参照）。このガイドは skill を呼ばずに上記ファイルを編集する agent 向けの backstop。skill とこのガイドが矛盾する場合は skill を優先する。

この契約は root `AGENTS.md` §5 の実機確認の方針（診断経路で確認回数を最小化する）より優先する。

## 通常画面（ユーザーが普段見る画面）

- 常時表示量は、過去の Developer 表示時の 10 分の 1 以下にする。
- 操作部品は最大 4 個、定常時の説明・状態行は最大 6 行。
- 現行画面は背景セレクタと「現在の構図を保存」「初期状態に戻す」だけを表示し、状態は最大 2 行。構図の保存が可能な画面でも、保存済みの構図があれば初期化できる。初期化の対象は構図と向きの補正に限る。
- `CollapsingHeader` / `TreeNode` / 表示モード切替 / 閉じたタブで隠すだけ、の「見かけ上の削減」は禁止。実際に量を削る。
- 通常利用に不要な診断・生設定・signature・resolver・legacy 比較・manual candidate・probe 操作・anchor 座標・nudge・layer 探索・FixOn toggle・camera profile compare・delivery mode・preset raw・Phase 番号・英語の内部診断文言は、通常画面から削除する。
- 通常画面の描画から Developer 系描画メソッドを呼ばない。

## 実機確認と診断

- 必要なときだけ「設定 > バックアップ」で Dev モードを有効にして、対象の操作を一度再現する。
- 同じ画面の「診断ログを保存＆コピー」で、Title Background と CharaSelect の状態と、Dev モード中に記録した直近のイベントをまとめて取得する。同じ内容を `dev-diagnostics-latest.txt` とクリップボードに出す。
- pre-login でしか安全に読めない値はその場で取得し、保存時は記録済みの状態を使う。原因の判定に必要な状態と失敗理由を診断に含める。
- 通常画面から開発用の描画を呼び出さない。診断時も、設定の初期化、手動での診断キー検索、何度も同じ操作を試すことを求めない。

## 安全境界（自動化しても緩めない）

- 安全ゲート、run-scoped 判定、pre-login snapshot、非永続 probe、`PersistentApplyEnabled` は緩めない。
- world 座標を FixOn／カメラ焦点へ流さない。実機確認前に ground-verified へ昇格させない。
  - 2026-09-15 のユーザー承認による限定例外: FRU の配置成功後、同一 scene・同一実キャラの描画位置へ焦点 X/Z だけを一度同期する。既存 SetCameraCurveMidPoint の Original 後を使い、描画位置が配置先へ反映されたことを確認する。焦点 Y・カメラ位置・保存設定は変更せず、ログイン後・自動確認 run 中・対象不一致では適用しない。DLL交換・ゲーム操作の承認は含まない。

## テストで固定する

通常画面の操作部品数と状態行の上限、許可ラベル、通常画面と開発用の表示の分離、両機能の状態を含む診断の保存とコピー、安全境界を自動テストで固定する。検証は `dotnet run --project tools/CharaSelectLogicTests`。
