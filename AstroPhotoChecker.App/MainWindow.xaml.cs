using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AstroPhotoChecker.App.Services;

namespace AstroPhotoChecker.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm = new();
    private readonly WindowSettings _windowSettings = SettingsStore.LoadWindow();
    private EnlargeWindow? _enlarge;
    private bool _isStream;

    /// <summary>グラフの列数（標準は縦1列、配信用は狭いので 3 列）。</summary>
    public static readonly DependencyProperty ChartColumnsProperty =
        DependencyProperty.Register(nameof(ChartColumns), typeof(int), typeof(MainWindow), new PropertyMetadata(1));

    public int ChartColumns
    {
        get => (int)GetValue(ChartColumnsProperty);
        set => SetValue(ChartColumnsProperty, value);
    }

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        _vm.RequestAttention += BringToFront;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Shown)) _enlarge?.ShowFrame(_vm.Shown);
            // 選んだ項目（グラフの点から選んだときも）が見えるよう、判定履歴をスクロールする
            if (e.PropertyName == nameof(MainViewModel.SelectedHistory) && _vm.SelectedHistory is { } item)
                HistoryList.ScrollIntoView(item);
        };
        _vm.ObjectsChanged += () => _enlarge?.RefreshOverlay();

        ApplyBounds();
        Loaded += (_, _) =>
        {
            ApplyLayout(_vm.Settings.StreamLayout);
            _vm.RefreshGraph();
            if (_vm.Settings.AutoStart && _vm.FolderText.Length > 0) _vm.StartMonitoring();
        };
        Closing += (_, _) => SaveBounds();
        Closed += (_, _) =>
        {
            _enlarge?.Close();
            _vm.Dispose();
        };
    }

    // ── レイアウト ─────────────────────────────────────────

    /// <summary>
    /// 標準レイアウトと配信用レイアウトを切り替える（TimelapseChecker と同じ方式）。
    /// 標準：左に状態・情報・プレビュー、右にグラフと判定履歴。
    /// 配信用：縦1列（プレビュー → 状態 → 情報 → グラフ → 履歴）。フォルダ欄は隠す（パスを映さないため）。
    /// </summary>
    private void ApplyLayout(bool stream)
    {
        if (!_isStream && stream) SaveBounds();
        _isStream = stream;
        _vm.Settings.StreamLayout = stream;
        SettingsStore.SaveApp(_vm.Settings);

        var rows = MainArea.RowDefinitions;
        rows.Clear();
        if (stream)
        {
            MainCol0.Width = new GridLength(1, GridUnitType.Star);
            MainCol0.MinWidth = 0;
            MainCol2.MinWidth = 0;
            MainCol1.Width = new GridLength(0);
            MainCol2.Width = new GridLength(0);
            // 狭い枠でも各部が消えないよう、プレビュー・グラフ・履歴は比率で分ける（最小の高さあり）
            // プレビューを優先して大きく（配信で見せたいのは画像）。グラフ・履歴は最小限の高さを保つ
            rows.Add(new RowDefinition { Height = new GridLength(5, GridUnitType.Star), MinHeight = 160 });  // プレビュー
            rows.Add(new RowDefinition { Height = GridLength.Auto });                                       // 状態
            rows.Add(new RowDefinition { Height = GridLength.Auto });                                       // 情報
            rows.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 140 });  // グラフ
            rows.Add(new RowDefinition { Height = new GridLength(6) });                                     // 区切り
            rows.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 70 });   // 履歴
            Place(PreviewPanel, 0, 0); PreviewPanel.Margin = new Thickness(0, 0, 0, 8);
            Place(BannerPanel, 1, 0);
            Place(InfoPanel, 2, 0);
            Place(ChartsPanel, 3, 0);
            Place(HistorySplitter, 4, 0);
            ColumnSplitter.Visibility = Visibility.Collapsed;
            // 配信用の狭い枠ではプレビューを大きく見せるため、表示の調整の帯は出さない（標準レイアウトで調整した値はそのまま使う）
            StretchBar.Visibility = Visibility.Collapsed;
            GraphRangeButtons.Visibility = Visibility.Collapsed;   // 配信では範囲のボタンは出さない（凡例は出す）
            Place(HistoryPanel, 5, 0);
            TopBar.Visibility = Visibility.Collapsed;
            UseLatestButton.Content = "最新を基準に";
            LayoutToggleButton.Content = "標準";
            _vm.CompactGraph = true;
            ChartColumns = 3;   // 6つのグラフを 3 列 × 2 段（狭い枠でも線を描く高さを確保）
            MainArea.LayoutTransform = _vm.Settings.StreamFontScale is > 0.5 and < 3 and not 1.0
                ? new ScaleTransform(_vm.Settings.StreamFontScale, _vm.Settings.StreamFontScale) : null;
            PlaceStreamWindow();
            RefreshGraphLater();
        }
        else
        {
            MainCol0.Width = new GridLength(Math.Max(MinLeftWidth, _windowSettings.LeftWidth));
            MainCol0.MinWidth = MinLeftWidth;
            MainCol2.MinWidth = MinRightWidth;
            MainCol1.Width = new GridLength(10);
            MainCol2.Width = new GridLength(1, GridUnitType.Star);
            rows.Add(new RowDefinition { Height = GridLength.Auto });
            rows.Add(new RowDefinition { Height = GridLength.Auto });
            rows.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rows.Add(new RowDefinition { Height = new GridLength(6) });
            rows.Add(new RowDefinition { Height = new GridLength(_windowSettings.HistoryHeight) });
            Place(BannerPanel, 0, 0);
            Place(InfoPanel, 1, 0);
            Place(PreviewPanel, 2, 0, rowSpan: 3); PreviewPanel.Margin = new Thickness(0);
            Place(ChartsPanel, 0, 2, rowSpan: 3);
            Place(HistorySplitter, 3, 2);
            Place(ColumnSplitter, 0, 1, rowSpan: 5);
            ColumnSplitter.Visibility = Visibility.Visible;
            StretchBar.Visibility = Visibility.Visible;
            GraphRangeButtons.Visibility = Visibility.Visible;
            Place(HistoryPanel, 4, 2);
            TopBar.Visibility = Visibility.Visible;
            UseLatestButton.Content = "最新を基準にする";
            LayoutToggleButton.Content = "配信用レイアウト";
            _vm.CompactGraph = false;
            ChartColumns = 1;
            MainArea.LayoutTransform = null;
            ApplyBounds();
            RefreshGraphLater();
        }
    }

    // グラフの点をクリックしたら、その画像を判定履歴で選ぶ（グラフはテンプレートで作られるので、表示されたときにつなぐ）
    private readonly HashSet<LiveChartsCore.SkiaSharpView.WPF.CartesianChart> _hookedCharts = new();

    private void Chart_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is LiveChartsCore.SkiaSharpView.WPF.CartesianChart c && _hookedCharts.Add(c))
            c.DataPointerDown += (_, points) => _vm.SelectGraphPoint(NearestFirst(c, points));
    }

    /// <summary>
    /// クリック位置に近い順に並べる。フィルターごとに線が分かれていると、線ごとに横方向で一番近い点が来るので、
    /// 縦方向も含めた画面上の距離で選ぶ。
    /// </summary>
    private static IEnumerable<object?> NearestFirst(LiveChartsCore.SkiaSharpView.WPF.CartesianChart c,
        IEnumerable<LiveChartsCore.Kernel.ChartPoint> points)
    {
        var m = System.Windows.Input.Mouse.GetPosition(c);
        return points
            .Select(p =>
            {
                var px = c.ScaleDataToPixels(new LiveChartsCore.Drawing.LvcPointD(p.Coordinate.SecondaryValue, p.Coordinate.PrimaryValue));
                double dx = px.X - m.X, dy = px.Y - m.Y;
                return (p.Context.DataSource, D: dx * dx + dy * dy);
            })
            .OrderBy(t => t.D)
            .Select(t => (object?)t.DataSource)
            .ToList();
    }

    // レイアウトを変えたあと、実際の大きさが決まってからグラフを描き直す（大きさ 0 のまま描かれるのを避ける）
    private void RefreshGraphLater()
        => Dispatcher.BeginInvoke(new Action(_vm.RefreshGraph), System.Windows.Threading.DispatcherPriority.Loaded);

    private const double MinLeftWidth = 320, MinRightWidth = 360;

    private void ColumnSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (_isStream) return;
        _windowSettings.LeftWidth = MainCol0.ActualWidth;
        SaveBounds();
        RefreshGraphLater();
    }

    private static void Place(UIElement e, int row, int col, int rowSpan = 1)
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        Grid.SetRowSpan(e, rowSpan);
    }

    /// <summary>
    /// 配信用レイアウトの位置とサイズ。配信画面でこの PC の画面が映る範囲に合わせて、物理ピクセルで指定する。
    /// </summary>
    private void PlaceStreamWindow()
    {
        WindowState = WindowState.Normal;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0) scale = 1;
        var work = SystemParameters.WorkArea;
        var s = _vm.Settings;
        double w = Math.Min(s.StreamWindowWidth > 0 ? s.StreamWindowWidth / scale : 646 / scale, work.Width);
        double h = Math.Min(s.StreamWindowHeight > 0 ? s.StreamWindowHeight / scale : work.Height, work.Height);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = w;
        Height = h;
        Left = s.StreamWindowLeft >= 0 ? s.StreamWindowLeft / scale : work.Left + (work.Width - w) / 2;
        Top = s.StreamWindowTop >= 0 ? s.StreamWindowTop / scale : work.Top;
    }

    private void ApplyBounds()
    {
        var b = _windowSettings;
        WindowState = WindowState.Normal;
        Width = Math.Max(MinWidth, b.Width);
        Height = Math.Max(MinHeight, b.Height);
        if (!double.IsNaN(b.Left) && !double.IsNaN(b.Top))
        {
            // 画面外に出ていたら戻す
            var vs = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (vs.Contains(new Point(b.Left + 40, b.Top + 20)))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = b.Left;
                Top = b.Top;
            }
        }
        if (b.Maximized) WindowState = WindowState.Maximized;
    }

    private void SaveBounds()
    {
        if (!_isStream)
        {
            var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            _windowSettings.Left = r.Left;
            _windowSettings.Top = r.Top;
            _windowSettings.Width = r.Width;
            _windowSettings.Height = r.Height;
            _windowSettings.Maximized = WindowState == WindowState.Maximized;
            if (MainArea.RowDefinitions.Count == 5) _windowSettings.HistoryHeight = MainArea.RowDefinitions[4].ActualHeight;
            if (!_isStream && MainCol0.ActualWidth > 0) _windowSettings.LeftWidth = MainCol0.ActualWidth;
        }
        SettingsStore.SaveWindow(_windowSettings);
    }

    private void LayoutToggle_Click(object sender, RoutedEventArgs e) => ApplyLayout(!_isStream);

    // ── 操作 ─────────────────────────────────────────

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "撮影フォルダを選択" };
        if (System.IO.Directory.Exists(_vm.FolderText)) dlg.InitialDirectory = _vm.FolderText;
        if (dlg.ShowDialog(this) != true) return;
        _vm.FolderText = dlg.FolderName;
        RestartIfMonitoring();
    }

    private void FolderBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) RestartIfMonitoring();
    }

    private void FolderBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_vm.FolderText.Trim() != _vm.Settings.WatchFolder) RestartIfMonitoring();
    }

    /// <summary>フォルダ欄を変えたら、監視中なら新しいフォルダで監視し直す（TimelapseChecker と同じ）。</summary>
    private void RestartIfMonitoring()
    {
        if (_vm.IsMonitoring)
        {
            _vm.StopMonitoring();
            _vm.StartMonitoring();
        }
        else _vm.SaveFolderSetting();
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        var w = new SettingsWindow(_vm.Settings) { Owner = this };
        if (w.ShowDialog() == true)
        {
            _vm.ReloadSettings(w.Result);
            if (_isStream) ApplyLayout(true);
        }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        ExportButton.ContextMenu.PlacementTarget = ExportButton;
        ExportButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
        ExportButton.ContextMenu.IsOpen = true;
    }

    private void ExportItem_Click(object sender, RoutedEventArgs e)
    {
        var folder = _vm.CurrentFolder;
        if (folder == null || _vm.History.Count == 0) { _vm.StatusMessage = "書き出す判定結果がありません（監視を開始してください）"; return; }
        var kind = (string)((MenuItem)sender).Tag;
        var (filter, ext, name) = kind switch
        {
            "dss" => ("DeepSkyStacker のファイルリスト|*.txt", ".txt", "dss_filelist.txt"),
            "list" => ("テキスト|*.txt", ".txt", "accepted_frames.txt"),
            "weights" => ("CSV|*.csv", ".csv", "frame_weights.csv"),
            _ => ("HTML|*.html", ".html", "session_report.html"),
        };
        var dlg = new Microsoft.Win32.SaveFileDialog { Filter = filter, DefaultExt = ext, FileName = name, InitialDirectory = folder };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var records = _vm.HistoryRecords(folder).Select(x => x.Record).ToList();
            var rejected = _vm.Settings.CreateMover(folder).CurrentlyRejected();
            var accepted = AstroPhotoChecker.Core.Storage.Exporters.Accepted(records, rejected);
            switch (kind)
            {
                case "dss": AstroPhotoChecker.Core.Storage.Exporters.WriteDssList(dlg.FileName, folder, records, accepted); break;
                case "list": AstroPhotoChecker.Core.Storage.Exporters.WriteList(dlg.FileName, folder, accepted); break;
                case "weights": AstroPhotoChecker.Core.Storage.Exporters.WriteWeights(dlg.FileName, folder, accepted); break;
                default:
                    AstroPhotoChecker.Core.Storage.SessionReport.Write(dlg.FileName, System.IO.Path.GetFileName(folder.TrimEnd('\\', '/')), records, rejected);
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dlg.FileName) { UseShellExecute = true }); } catch (Exception) { }
                    break;
            }
            _vm.StatusMessage = $"{Jst.Now:HH:mm:ss} 書き出した: {System.IO.Path.GetFileName(dlg.FileName)}（採用 {accepted.Count} 枚 / 判定 {records.Count} 枚）";
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            _vm.StatusMessage = $"書き出せません: {ex.Message}";
        }
    }

    private void Reject_Click(object sender, RoutedEventArgs e)
    {
        var folder = _vm.CurrentFolder;
        if (folder == null) { _vm.StatusMessage = "監視中の撮影フォルダがありません"; return; }
        var w = new RejectWindow(_vm, folder) { Owner = this };
        w.ShowDialog();
    }

    private void Restore_Click(object sender, RoutedEventArgs e)
    {
        var folder = _vm.CurrentFolder;
        if (folder == null) { _vm.StatusMessage = "監視中の撮影フォルダがありません"; return; }
        var w = new RejectWindow(_vm, folder, restoreMode: true) { Owner = this };
        w.ShowDialog();
    }

    private void Preview_Click(object sender, MouseButtonEventArgs e)
    {
        if (_vm.Shown == null) return;
        // 拡大ウィンドウは1つだけを使い回す（hdmi_capture_cs と同じ）
        if (_enlarge == null)
        {
            _enlarge = new EnlargeWindow(_vm.Settings, _vm.AnnotationsFor) { Owner = this, DataContext = _vm };
            _enlarge.Closed += (_, _) => _enlarge = null;
            _enlarge.Show();
        }
        else _enlarge.Activate();
        _enlarge.ShowFrame(_vm.Shown);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _vm.IsViewingSelected)
        {
            _vm.ReturnToLatestCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
    }

    /// <summary>ストレッチの操作の上でのクリックは、プレビューの拡大にしない。</summary>
    private void StretchBar_MouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e) => e.Handled = true;
}
