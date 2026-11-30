using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using AstroPhotoChecker.App.Services;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.App;

/// <summary>
/// 判定設定の画面。設定のコピーを編集し、OK で <see cref="Result"/> に返す。
/// 項目が多く、今後も増えるので、XAML ではなく「見出し・ラベル・入力欄」の並びをコードで組み立てる。
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly AppSettings _edit;
    private readonly List<Func<string?>> _apply = new();   // 反映処理（エラーならメッセージを返す）
    private readonly StackPanel _panel = new() { Margin = new Thickness(14) };

    public AppSettings Result => _edit;

    public SettingsWindow(AppSettings current)
    {
        // 深いコピー（キャンセルしたら元のまま）
        _edit = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(current))!;
        Title = "判定設定";
        Width = 560;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (System.Windows.Media.Brush)Application.Current.FindResource("BackgroundBrush");
        Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("TextPrimaryBrush");

        var t = _edit.Thresholds;
        Section("判定の閾値（基準に対する比。注意 / 警告）");
        Pair("FWHM（高度補正後、増加）", () => t.FwhmCaution, () => t.FwhmWarning, (c, w) => t = t with { FwhmCaution = c, FwhmWarning = w });
        Pair("星の伸び（増加）", () => t.ElongationCaution, () => t.ElongationWarning, (c, w) => t = t with { ElongationCaution = c, ElongationWarning = w });
        Pair("星の数（減少）", () => t.StarCountCaution, () => t.StarCountWarning, (c, w) => t = t with { StarCountCaution = c, StarCountWarning = w });
        Pair("星の明るさ（減少）", () => t.FluxCaution, () => t.FluxWarning, (c, w) => t = t with { FluxCaution = c, FluxWarning = w });
        Pair("背景の明るさ（増加）", () => t.BackgroundCaution, () => t.BackgroundWarning, (c, w) => t = t with { BackgroundCaution = c, BackgroundWarning = w });
        Number("流れと判定する向きのそろい（0〜1）", () => t.TrailConsistency, v => t = t with { TrailConsistency = v });
        Number("基準が流れているとみなす伸び", () => t.ReferenceMaxElongation, v => t = t with { ReferenceMaxElongation = v });
        Number("基準を入れ替える最初の枚数", () => t.ReferenceWarmupFrames, v => t = t with { ReferenceWarmupFrames = (int)v });
        Number("FWHM のエアマス補正の指数（0 で補正なし）", () => t.FwhmAirmassExponent, v => t = t with { FwhmAirmassExponent = v });
        Number("直近の正常フレームを基準に使う枚数", () => t.BaselineWindow, v => t = t with { BaselineWindow = (int)v });

        Section("位置・ガイドの判定（注意 / 警告）");
        Check("二重像（ガイドの跳び）を警告にする", () => t.DoubleImageWarning, v => t = t with { DoubleImageWarning = v });
        Pair("基準と重なる範囲（割合、減少）", () => t.OverlapCaution, () => t.OverlapWarning, (c, w) => t = t with { OverlapCaution = c, OverlapWarning = w });
        Pair("ドリフト（センサーの画素/分）", () => t.DriftRateCaution, () => t.DriftRateWarning, (c, w) => t = t with { DriftRateCaution = c, DriftRateWarning = w });
        Number("ドリフトを求める時間（分）", () => t.DriftWindowMinutes, v => t = t with { DriftWindowMinutes = v });
        Pair("視野の回転（度、子午線反転は除く）", () => t.RotationCautionDeg, () => t.RotationWarningDeg, (c, w) => t = t with { RotationCautionDeg = c, RotationWarningDeg = w });
        Number("跳びとみなす最小の移動量（センサーの画素）", () => t.JumpMinPx, v => t = t with { JumpMinPx = v });
        Number("センサー温度の許容差（℃）", () => t.SensorTempToleranceC, v => t = t with { SensorTempToleranceC = v });
        _apply.Add(() => { _edit.Thresholds = t; return null; });

        Section("線状の写り込み（判定のレベル）");
        string[] levels = ["正常（記録だけ）", "注意", "警告（除外を勧める）"];
        Choice("飛行機", levels, () => (int)t.AirplaneLevel, i => t = t with { AirplaneLevel = (CheckLevel)i });
        Choice("人工衛星", levels, () => (int)t.SatelliteLevel, i => t = t with { SatelliteLevel = (CheckLevel)i });
        Choice("流星", levels, () => (int)t.MeteorLevel, i => t = t with { MeteorLevel = (CheckLevel)i });
        Choice("種類の分からない線", levels, () => (int)t.UnknownLineLevel, i => t = t with { UnknownLineLevel = (CheckLevel)i });
        _apply.Add(() => { _edit.Thresholds = t; return null; });   // 上の選択を反映した閾値を入れ直す

        Section("監視");
        Check("サブフォルダも監視する", () => _edit.Recursive, v => _edit.Recursive = v);
        Check("監視開始時に既存のフレームも判定する", () => _edit.ProcessExistingFiles, v => _edit.ProcessExistingFiles = v);
        Number("フォルダを確認する間隔（秒）", () => _edit.PollSeconds, v => _edit.PollSeconds = Math.Max(1, (int)v));
        Text("判定する拡張子（; 区切り）", () => _edit.Extensions, v => _edit.Extensions = v);
        Text("ファイル名の日時のパターン（正規表現。空なら N.I.N.A・StellaShot の既定）", () => _edit.FileNamePattern, v => _edit.FileNamePattern = v);
        Check("判定結果を撮影フォルダに記録する（frames.jsonl）", () => _edit.WriteJournal, v => _edit.WriteJournal = v);
        Check("起動時に監視を開始する", () => _edit.AutoStart, v => _edit.AutoStart = v);

        Section("N.I.N.A との連携（Advanced API プラグイン。読むだけで撮影には何もしません）");
        Check("N.I.N.A に接続する", () => _edit.NinaEnabled, v => _edit.NinaEnabled = v);
        Text("N.I.N.A の PC の名前か IP アドレス", () => _edit.NinaHost, v => _edit.NinaHost = v.Trim());
        Number("ポート", () => _edit.NinaPort, v => _edit.NinaPort = Math.Clamp((int)v, 1, 65535));

        Section("プレートソルブ（ASTAP。結果は一時フォルダに出力し、撮影フォルダには書きません）");
        Check("プレートソルブする", () => _edit.SolveEnabled, v => _edit.SolveEnabled = v);
        Text("ASTAP（astap_cli.exe）の場所", () => _edit.AstapPath, v => _edit.AstapPath = v);
        Number("基準フレームのほかに何枚ごとに解くか（0 で基準だけ）", () => _edit.SolveEveryFrames, v => _edit.SolveEveryFrames = Math.Max(0, (int)v));
        Number("架台の向きから探す範囲（度）", () => _edit.SolveRadiusDeg, v => _edit.SolveRadiusDeg = Math.Clamp(v, 0.5, 180));

        Section("除外フォルダへの退避（移動だけで削除はしません）");
        Check("警告のフレームを判定直後に移す（自動退避）", () => _edit.AutoReject, v => _edit.AutoReject = v);
        Check("理由別のサブフォルダに分ける（_rejected/guiding など）", () => _edit.RejectByCategory, v => _edit.RejectByCategory = v);
        Check("相対的にスコアが低いフレームも候補にする", () => _edit.RejectRelativeLowScore, v => _edit.RejectRelativeLowScore = v);
        Number("相対的に低いとみなす目安 k（中央値 − k × MAD）", () => _edit.RejectLowScoreK, v => _edit.RejectLowScoreK = Math.Max(0.5, v));
        Text("一緒に移す付随ファイルの拡張子（; 区切り）", () => _edit.SidecarExtensions, v => _edit.SidecarExtensions = v);

        Section("警告音");
        Check("警告で鳴らす", () => _edit.SoundEnabled, v => _edit.SoundEnabled = v);
        Check("注意でも鳴らす", () => _edit.SoundOnCaution, v => _edit.SoundOnCaution = v);
        Text("音のファイル（wav/mp3。空なら標準の音）", () => _edit.SoundFilePath, v => _edit.SoundFilePath = v);
        Number("繰り返す間隔（秒）", () => _edit.RepeatSeconds, v => _edit.RepeatSeconds = Math.Max(1, (int)v));
        var devices = Services.AlarmPlayer.Devices();
        var devNames = new[] { "既定のデバイス" }.Concat(devices).ToArray();
        Choice("鳴らすデバイス（配信に乗せたくなければ、配信に使わないデバイス）", devNames,
               () => { int i = devices.ToList().FindIndex(d => d == _edit.AlarmDevice); return i < 0 ? 0 : i + 1; },
               i => _edit.AlarmDevice = i <= 0 ? "" : devices[i - 1]);
        Number("音量（0〜1）", () => _edit.AlarmVolume, v => _edit.AlarmVolume = Math.Clamp(v, 0, 1));
        var test = new Button { Content = "試しに鳴らす", Padding = new Thickness(10, 2, 10, 2), HorizontalAlignment = HorizontalAlignment.Left };
        test.Click += (_, _) =>
        {
            foreach (var a in _apply) if (a() is { } err) { DarkMessageBox.Show(this, err); return; }
            var p = new Services.AlarmPlayer();
            p.Configure(_edit.AlarmDevice, _edit.AlarmVolume);
            p.SetSoundFile(_edit.SoundFilePath);
            p.PlayOnce();
        };
        Row("", test);

        Section("表示（ストレッチ。判定には影響しません）");
        Choice("方式", new[] { "オート", "asinh", "線形" }, () => _edit.StretchMode switch { StretchMode.Asinh => 1, StretchMode.Linear => 2, _ => 0 },
               i => _edit.StretchMode = i switch { 1 => StretchMode.Asinh, 2 => StretchMode.Linear, _ => StretchMode.Auto });
        Number("オートの背景の明るさ（0〜1）", () => _edit.StretchTarget, v => _edit.StretchTarget = Math.Clamp(v, 0.02, 0.8));
        Choice("色の合わせ方", new[] { "色そのまま（RGB を同じ値で）", "背景を合わせる（色ごとに色かぶりを取る）", "オートホワイトバランス（背景を灰色、星の平均を白に）" },
               () => _edit.StretchAutoWhiteBalance ? 2 : _edit.StretchLinked ? 0 : 1,
               i => { _edit.StretchAutoWhiteBalance = i == 2; _edit.StretchLinked = i == 0; });
        Check("基準画像と同じストレッチの値で表示する（背景の変化が見える）", () => _edit.StretchSameAsReference, v => _edit.StretchSameAsReference = v);

        Section("配信用レイアウト（物理ピクセル。配信画面でこの PC の画面が映る範囲に合わせる）");
        Number("幅", () => _edit.StreamWindowWidth, v => _edit.StreamWindowWidth = (int)v);
        Number("高さ（0 で作業領域いっぱい）", () => _edit.StreamWindowHeight, v => _edit.StreamWindowHeight = (int)v);
        Number("左端（-1 で水平中央）", () => _edit.StreamWindowLeft, v => _edit.StreamWindowLeft = (int)v);
        Number("上端（-1 で上端）", () => _edit.StreamWindowTop, v => _edit.StreamWindowTop = (int)v);
        Number("文字の大きさの倍率", () => _edit.StreamFontScale, v => _edit.StreamFontScale = Math.Clamp(v, 0.6, 2.5));

        Section("拡大ウィンドウ");
        var screens = System.Windows.Forms.Screen.AllScreens;
        var names = new[] { "メインウィンドウと同じモニター" }
            .Concat(screens.Select((s, i) => $"モニター {i + 1}（{s.Bounds.Width}×{s.Bounds.Height}{(s.Primary ? "、メイン" : "")}）")).ToArray();
        Choice("表示するモニター", names, () => _edit.EnlargeMonitorIndex < 0 || _edit.EnlargeMonitorIndex >= screens.Length ? 0 : _edit.EnlargeMonitorIndex + 1,
               i => _edit.EnlargeMonitorIndex = i - 1);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(14, 8, 14, 14) };
        var ok = new Button { Content = "OK", Padding = new Thickness(20, 4, 20, 4), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        ok.Click += (_, _) => Ok();
        var cancel = new Button { Content = "キャンセル", Padding = new Thickness(14, 4, 14, 4), IsCancel = true };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);

        var dock = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Bottom);
        dock.Children.Add(buttons);
        dock.Children.Add(new ScrollViewer { Content = _panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = dock;
    }

    private void Ok()
    {
        foreach (var a in _apply)
        {
            var err = a();
            if (err != null)
            {
                DarkMessageBox.Show(this, err, "判定設定", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        DialogResult = true;
    }

    private void Section(string title)
        => _panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Bold, Margin = new Thickness(0, _panel.Children.Count == 0 ? 0 : 14, 0, 6) });

    private Grid Row(string label, UIElement editor)
    {
        var g = new Grid { Margin = new Thickness(8, 2, 0, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        g.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) });
        Grid.SetColumn(editor, 1);
        g.Children.Add(editor);
        _panel.Children.Add(g);
        return g;
    }

    private static string F(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static bool TryNum(string s, out double v)
        => double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || double.TryParse(s.Trim(), out v);

    private void Number(string label, Func<double> get, Action<double> set)
    {
        var tb = new TextBox { Text = F(get()), Padding = new Thickness(3, 2, 3, 2) };
        Row(label, tb);
        _apply.Add(() =>
        {
            if (!TryNum(tb.Text, out var v)) return $"「{label}」に数値を入力してください";
            set(v);
            return null;
        });
    }

    private void Pair(string label, Func<double> getC, Func<double> getW, Action<double, double> set)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var c = new TextBox { Text = F(getC()), Width = 70, Padding = new Thickness(3, 2, 3, 2) };
        var w = new TextBox { Text = F(getW()), Width = 70, Padding = new Thickness(3, 2, 3, 2), Margin = new Thickness(8, 0, 0, 0) };
        sp.Children.Add(c);
        sp.Children.Add(w);
        Row(label, sp);
        _apply.Add(() =>
        {
            if (!TryNum(c.Text, out var cv) || !TryNum(w.Text, out var wv)) return $"「{label}」に数値を入力してください";
            set(cv, wv);
            return null;
        });
    }

    private void Text(string label, Func<string> get, Action<string> set)
    {
        var tb = new TextBox { Text = get(), Padding = new Thickness(3, 2, 3, 2) };
        Row(label, tb);
        _apply.Add(() => { set(tb.Text.Trim()); return null; });
    }

    private void Check(string label, Func<bool> get, Action<bool> set)
    {
        var cb = new CheckBox { IsChecked = get(), VerticalAlignment = VerticalAlignment.Center };
        Row(label, cb);
        _apply.Add(() => { set(cb.IsChecked == true); return null; });
    }

    private void Choice(string label, string[] items, Func<int> get, Action<int> set)
    {
        var cb = new ComboBox { ItemsSource = items, SelectedIndex = get() };
        Row(label, cb);
        _apply.Add(() => { set(Math.Max(0, cb.SelectedIndex)); return null; });
    }
}
