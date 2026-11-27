# AstroPhotoChecker

天体（星野・ディープスカイ）写真のライトフレームを撮影中に監視し、品質の判定（星像の半値幅・ガイドエラー・人工衛星など）、スタックに向かないフレームの退避、プレートソルブ・撮影情報の記録を行う Windows アプリです（.NET 8、開発中）。
ライブ配信で撮影の状態をリアルタイムに見せることを主な目的にしています。

計画と方針は [docs/IMPLEMENTATION_PLAN.md](docs/IMPLEMENTATION_PLAN.md) を参照してください。

## 現在の状態（P0 土台・P1 星の計測・P2 監視・配信アプリ・P3 位置合わせとガイド）

| 機能 | 内容 |
|---|---|
| 読み込み | FITS（BITPIX 8/16/32/-32/-64、ROWORDER、BZERO/BSCALE）、XISF（非圧縮・zlib・zlib+バイトシャッフル）、TIFF/PNG/JPEG |
| 元画像の保護 | 元ファイルは読み取り専用・共有モード ReadWrite\|Delete で1回だけ読む。書き込み処理は持たない |
| 書き込み途中の判定 | FITS/XISF はヘッダーが示すデータの長さとファイルの長さを比べる |
| 撮影情報 | 撮影ソフトごとの対応表（`header_map.json`）でヘッダーを読む。N.I.N.A 3.2 の項目に対応 |
| 撮影時刻 | DATE-OBS → MJD-OBS → ファイル名の日時 → ファイルの更新日時 |
| 並べ替え | 撮影時刻の順（連番は使わない）。時間の空きで区切り、フィルターでグループ分け |
| デベイヤー | スーパーピクセル（表示・解析用）、OpenCV の双線形補間（原寸） |
| ストレッチ | オート（STF 方式）・asinh・線形・手動、RGB リンク／チャンネル別、基準と同じ値での表示 |
| 合成画像 | 正常・ディザリング・流れ・二重像・ドリフトと回転・人工衛星・雲・ピンボケ |
| 背景 | タイルごとの σ クリップ中央値 ＋ 平面（勾配）の当てはめ、ノイズ、勾配の大きさと向き |
| 星の計測 | 検出（平滑化画像の局所最大）、楕円 Moffat フィット（FWHM・β）、HFR、離心率・伸び・向き、明るい星のフラックス |
| 判定 | フィルターのグループごとに基準と直近の正常フレームに対する比で判定（FWHM・伸び・星数・明るさ・背景）。基準自体が流れていれば注意 |
| 記録 | 撮影フォルダに `AstroPhotoChecker.frames.jsonl`（追記、相対パス）と `AstroPhotoChecker.frames.csv` |
| 位置合わせ | 三角形マッチング＋RANSAC（失敗時は形の許容差を広げ、最後は平行移動の多数決）。ずれ・回転・拡大率、子午線反転（PIERSIDE・180°）、基準と重なる範囲 |
| ガイドの判定 | 二重像（星像を中央値で重ね合わせ、谷の有無と「2点に止まる／線分の上を動く」モデルの比較で流れと区別）、ドリフト（ずれの傾向の速さ、ディザリングのばらつきは除く）、跳び、視野の回転 |
| そのほかの判定 | 透明度（対応した星どうしの明るさの比）、撮影条件の不一致（露出・ゲイン・オフセット・ビニング・サイズ・読み出しモード・温度）、時間の空き（20分以上）で基準を選び直す |
| 監視アプリ | 撮影フォルダ（ネットワーク越し可）を監視して1枚ごとに判定。ポーリングが主・変更通知は補助、書き込み完了を待って読む、切断の表示と自動復帰、既存フレームの追いつき判定 |
| 画面 | 状態バナー・撮影の情報・ストレッチ表示のプレビュー・指標の推移グラフ（FWHM・伸び・星数・背景、基準比）・判定履歴。標準／配信用レイアウト（物理ピクセルで大きさと位置を指定、フォルダのパスは映さない） |
| 拡大ウィンドウ | プレビューのクリックで開く（タイトルバーありの最大表示、モニターを選べる）。ホイールでズーム、ドラッグで移動、ダブルクリックで全体／等倍、1:1・2:1・4:1、星の印と伸びの向き、新しい画像は拡大位置を保って差し替え |
| 警告音・設定 | 警告（設定で注意も）で警告音、ウィンドウを前面に。判定設定の画面（閾値・監視・警告音・ストレッチ・配信用レイアウト・拡大ウィンドウ） |

## 構成

```
AstroPhotoChecker.Core/    画像の読み込み・撮影情報・一覧・ストレッチ・合成画像（UI非依存, OpenCvSharp）
AstroPhotoChecker.App/     監視・配信アプリ（WPF, CommunityToolkit.Mvvm, LiveChartsCore）
AstroPhotoChecker.Cli/     検証用 CLI（apc）
AstroPhotoChecker.Tests/   単体テスト（xUnit）
config-examples/           設定の見本（観測地はダミーの値）
```

## CLI

```
dotnet run --project AstroPhotoChecker.Cli -c Release -- <command>
```

| コマンド | 内容 |
|---|---|
| `info <file>... [--show-site] [--all-cards]` | ヘッダー・撮影情報・画素の統計。観測地は `--show-site` を付けない限り伏せる |
| `scan <folder> [-r] [--gap-factor 2] [--min-gap 120] [--pattern <regex>]` | 撮影時刻順の一覧、区切り、フィルターのグループ |
| `preview <file> -o <out.png> [--mode auto\|linear\|asinh] [--linked] [--width 1600]` | ストレッチしたプレビュー |
| `synth -o <folder> [--size 1600x1072] [--bayer RGGB]` | 合成星野画像のセット |
| `complete <file>...` | 最後まで書き込まれているか |
| `check <folder> [-r] [--no-write] [--reference <file>] [--best-of N] [--stars]` | 星を計測して判定し、記録を書く |

## ビルドとテスト

```
dotnet build AstroPhotoChecker.slnx -c Release
dotnet test AstroPhotoChecker.slnx
```

## 観測地・撮影データの扱い

- 観測地は実行ファイルの横の `settings/site.json` に保存します（Git 管理外）。見本は `config-examples/site.example.json`
- 実写の撮影データ（`参考/`）は FITS ヘッダーに観測地を含むため、リポジトリに入れません（`.gitignore` 済み）

## License

未定
