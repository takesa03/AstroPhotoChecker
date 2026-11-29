# AstroPhotoChecker

[![License: MIT](https://img.shields.io/github/license/takesa03/AstroPhotoChecker)](LICENSE)
[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Platform: Windows](https://img.shields.io/badge/platform-Windows-0078D6?logo=windows)](#)
[![Last commit](https://img.shields.io/github/last-commit/takesa03/AstroPhotoChecker)](https://github.com/takesa03/AstroPhotoChecker/commits/main)

天体（星野・ディープスカイ）写真のライトフレームを撮影中に監視し、品質の判定（星像の半値幅・ガイドエラー・人工衛星など）、スタックに向かないフレームの退避、プレートソルブ・撮影情報の記録を行う Windows アプリです（.NET 8、開発中）。
ライブ配信で撮影の状態をリアルタイムに見せることを主な目的にしています。

計画と方針は [docs/IMPLEMENTATION_PLAN.md](docs/IMPLEMENTATION_PLAN.md) を参照してください。

## 現在の状態（P0 土台・P1 星の計測・P2 監視・配信アプリ・P3 位置合わせとガイド・P4 線状の写り込み・P5 スコアと退避・P6 プレートソルブ・P7 アノテーション）

| 機能 | 内容 |
|---|---|
| 読み込み | FITS（BITPIX 8/16/32/-32/-64、ROWORDER、BZERO/BSCALE）、XISF（非圧縮・zlib・zlib+バイトシャッフル）、TIFF/PNG/JPEG、一眼レフ・ミラーレスの RAW（CR2・CR3・NEF・ARW・RAF など、LibRaw。StellaShot の .metadata.json も読む） |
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
| 線状の写り込み | 人工衛星・飛行機・流星の線を検出（複数の閾値で細長い塊を取り出し、Hough 変換でつなぐ）。点滅・平行な線・明るさの変化で種類を分ける。拡大ウィンドウに重ねて表示 |
| スコアと退避 | 総合スコア（0〜100、基準比を掛け合わせ、二重像・飛行機は減点）。警告と相対的に低いスコアから除外の候補を選び、_rejected（理由別のサブフォルダも可）へ移す。付随ファイルも一緒に移し、元に戻せる。削除・上書きはしない。自動退避（既定はオフ） |
| プレートソルブ | ASTAP（astap_cli.exe）で解く。結果は一時フォルダに出力し、撮影フォルダ・元画像には書かない。架台の向き・画角をヒントに渡す。写野の中心・画素スケール・北の向き・鏡像・画角・実効焦点距離。アプリでは基準フレームと N 枚ごとに裏で解く |
| アノテーション | 写野の銀河・星雲・星団・明るい恒星を、ASTAP に付いている deep_sky.csv から探す（カタログは同梱せず、実行時に読む）。解いていないフレームは基準フレームの解と星の位置合わせから求める。記録に天体の一覧、拡大ウィンドウに楕円と名前、CLI で注釈入り画像 |
| 書き出し | 採用フレーム（警告・退避済みを除く）を DeepSkyStacker のファイルリスト・パスの一覧・スコアと重みの CSV に。セッションのレポート（1 ファイルの HTML、パスや観測地は載せない） |
| 監視アプリ | 撮影フォルダ（ネットワーク越し可）を監視して1枚ごとに判定。ポーリングが主・変更通知は補助、書き込み完了を待って読む、切断の表示と自動復帰、既存フレームの追いつき判定 |
| 画面 | 状態バナー・撮影の情報・ストレッチ表示のプレビュー・指標の推移グラフ（FWHM・伸び・星数・背景、基準比）・判定履歴。標準／配信用レイアウト（物理ピクセルで大きさと位置を指定、フォルダのパスは映さない） |
| 拡大ウィンドウ | プレビューのクリックで開く（タイトルバーありの最大表示、モニターを選べる）。ホイールでズーム、ドラッグで移動、ダブルクリックで全体／等倍、1:1・2:1・4:1、星の印と伸びの向き、新しい画像は拡大位置を保って差し替え |
| 警告音・設定 | 警告（設定で注意も）で警告音（鳴らすデバイスと音量を選べる。配信に乗せないため）、ウィンドウを前面に。判定設定の画面（閾値・監視・警告音・ストレッチ・配信用レイアウト・拡大ウィンドウ） |

## 構成

```
AstroPhotoChecker.Core/    画像の読み込み・撮影情報・一覧・ストレッチ・合成画像（UI非依存, OpenCvSharp）
AstroPhotoChecker.Astrometry/  WCS（座標変換）・プレートソルブ（ASTAP）・高度とエアマス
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
| `check <folder> [-r] [--no-write] [--out <dir>] [--reference <file>] [--best-of N] [--stars]` | 星を計測して判定し、記録を書く |
| `reject <folder> [--dry-run] [--by-category] [--k 3] [--no-relative] [--min-score N]` | 記録から除外の候補を選び、_rejected へ移す |
| `restore <folder> [--all \| <相対パス>...]` | 除外フォルダから元の場所に戻す（引数なしは一覧） |
| `solve <file\|folder>... [--astap <path>] [--radius 10] [--objects]` | ASTAP でプレートソルブし、写野の中心・画素スケール・回転・実効焦点距離（と写野の天体）を表示 |
| `export <folder> --format dss\|list\|weights\|report -o <out> [--no-caution] [--min-score N] [--group G]` | 採用フレームの一覧・セッションのレポートを書き出す |
| `compare <folder>... [--analyze] [-o 比較.html\|比較.csv] [--title 題名]` | セッションの比較（枚数・正常の割合・FWHM″・星数など）。記録の無いフォルダは `--analyze` でその場で判定（何も書かない） |
| `nina-probe [<N.I.N.A の PC>] [--port 1888] [--seconds 300] [-o 結果.txt]` | N.I.N.A の Advanced API（v2）への接続を確かめ、版・画像の履歴・ガイドの情報と WebSocket のイベントをそのまま表示する（読むだけ） |
| `annotate <file> -o <out.jpg> [--width 2000]` | プレートソルブして、天体の名前を描き込んだ画像を書き出す |

## ビルドとテスト

```
dotnet build AstroPhotoChecker.slnx -c Release
dotnet test AstroPhotoChecker.slnx
```

配布用のシングル exe（publish フォルダ、Git 管理外）:

```
dotnet publish AstroPhotoChecker.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -o publish
```

設定は exe と同じ場所の `settings/` に保存されます。プレートソルブとアノテーションには ASTAP（既定は `C:\Program Files\astap\`）が必要です。

## 観測地・撮影データの扱い

- 観測地は実行ファイルの横の `settings/site.json` に保存します（Git 管理外）。見本は `config-examples/site.example.json`
- 実写の撮影データ（`参考/`）は FITS ヘッダーに観測地を含むため、リポジトリに入れません（`.gitignore` 済み）

## カタログについて

天体の名前は、ASTAP に付いている `deep_sky.csv`（HNSKY のデータベースから抜き出した約 3 万天体。元データは SAC・Steinicke の REV NGC/IC・HyperLEDA など）を、インストール済みの ASTAP のフォルダから実行時に読みます。元データは非商用なら自由に使える条件のため、このリポジトリには含めていません。

## License

未定

## License

MIT License. 詳細は [LICENSE](LICENSE) を参照してください。
