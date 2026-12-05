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
        // 大きなグラフの点をクリックしたら、その画像を判定履歴で選ぶ
        MainChart.DataPointerDown += (_, points) => _vm.SelectGraphPoint(NearestFirst(MainChart, points));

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
            Place(PreviewPanel, 0, 0); PreviewPanel.Margin = new Thickness(0, 0, 0, 2);
            Place(PreviewSplitter, 1, 0);
            PreviewSplitter.Visibility = Visibility.Visible;
            Place(BannerPanel, 2, 0);
            Place(InfoToggle, 3, 0);
            Place(InfoPanel, 4, 0);
            Place(ChartsPanel, 5, 0);
            Place(HistoryToggle, 6, 0);
            HistorySplitter.Visibility = Visibility.Collapsed;
            GraphTitle.Visibility = Visibility.Collapsed;   // 配信では「指標の推移」の見出しは出さない（凡例だけ）
            ColumnSplitter.Visibility = Visibility.Collapsed;
            // 配信用の狭い枠ではプレビューを大きく見せるため、表示の調整の帯は出さない（標準レイアウトで調整した値はそのまま使う）
            StretchBar.Visibility = Visibility.Collapsed;
            GraphRangeButtons.Visibility = Visibility.Collapsed;   // 配信では範囲のボタンは出さない（凡例は出す）
            GraphHint.Text = "";
            Place(HistoryPanel, 7, 0);
            ApplyStreamSections();   // 行の高さと、開いている部分（アコーディオン）
            TopBar.Visibility = Visibility.Collapsed;
            UseLatestButton.Content = "最新を基準に";
            LayoutToggleButton.Content = "標準";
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
            foreach (var t in new[] { InfoToggle, HistoryToggle, MainChartToggle, StripsToggle }) t.Visibility = Visibility.Collapsed;
            PreviewSplitter.Visibility = Visibility.Collapsed;
            GraphTitle.Visibility = Visibility.Visible;
            InfoPanel.Visibility = Visibility.Visible;
            HistoryPanel.Visibility = Visibility.Visible;
            HistorySplitter.Visibility = Visibility.Visible;
            StripsPanel.Visibility = Visibility.Visible;
            MainChartHost.Visibility = Visibility.Visible;
            MainChartRow.Height = new GridLength(1, GridUnitType.Star);
            MainChartRow.MinHeight = 80;
            StripsRow.Height = GridLength.Auto;
            GraphHint.Text = "  点をクリックでその画像、帯をクリックで指標を切り替え";
            Place(HistoryPanel, 4, 2);
            TopBar.Visibility = Visibility.Visible;
            UseLatestButton.Content = "最新を基準にする";
            LayoutToggleButton.Content = "配信用レイアウト";
            _vm.CompactGraph = false;
            MainArea.LayoutTransform = null;
            ApplyBounds();
            RefreshGraphLater();
        }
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

    /// <summary>
    /// 配信用レイアウトの行の高さと、アコーディオンで開いている部分を合わせる。
    /// プレビューを優先して大きく（配信で見せたいのは画像）、閉じた部分は見出しの1行だけにする。
    /// </summary>
    private void ApplyStreamSections()
    {
        var s = _vm.Settings;
        static string Head(bool open, string title) => (open ? "▼ " : "▶ ") + title;
        InfoToggle.Content = Head(s.StreamInfoOpen, "情報");
        MainChartToggle.Content = Head(s.StreamMainChartOpen, "拡大グラフ");
        StripsToggle.Content = Head(s.StreamStripsOpen, "指標");
        HistoryToggle.Content = Head(s.StreamHistoryOpen, "リスト（判定履歴）");
        foreach (var t in new[] { InfoToggle, HistoryToggle, MainChartToggle, StripsToggle }) t.Visibility = Visibility.Visible;

        InfoPanel.Visibility = s.StreamInfoOpen ? Visibility.Visible : Visibility.Collapsed;
        MainChartHost.Visibility = s.StreamMainChartOpen ? Visibility.Visible : Visibility.Collapsed;
        StripsPanel.Visibility = s.StreamStripsOpen ? Visibility.Visible : Visibility.Collapsed;
        StripsRow.Height = GridLength.Auto;
        HistoryPanel.Visibility = s.StreamHistoryOpen ? Visibility.Visible : Visibility.Collapsed;
        // 拡大グラフは決まった高さ（伸び縮みするのはリストだけ）
        MainChartRow.Height = s.StreamMainChartOpen ? new GridLength(160) : new GridLength(0);
        MainChartRow.MinHeight = 0;
        // 拡大グラフを開いているときは帯で指標を選べるので、選んでいる帯に枠を付ける
        _vm.CompactGraph = !s.StreamMainChartOpen;

        // 映像は決まった高さ（境界のドラッグで変えられ、保存する）。残りの高さはリストが使う
        var rows = MainArea.RowDefinitions;
        rows.Clear();
        rows.Add(new RowDefinition { Height = new GridLength(Math.Max(100, s.StreamPreviewHeight)), MinHeight = 100 });  // 0 映像
        rows.Add(new RowDefinition { Height = new GridLength(6) });                     // 1 映像の高さを変える境界
        rows.Add(new RowDefinition { Height = GridLength.Auto });                       // 2 状態
        rows.Add(new RowDefinition { Height = GridLength.Auto });                       // 3 情報の見出し
        rows.Add(new RowDefinition { Height = GridLength.Auto });                       // 4 情報
        rows.Add(new RowDefinition { Height = GridLength.Auto });                       // 5 グラフ（凡例・拡大グラフ・指標）
        rows.Add(new RowDefinition { Height = GridLength.Auto });                       // 6 リストの見出し
        rows.Add(s.StreamHistoryOpen                                                    // 7 リスト（ここだけ伸び縮みする）
            ? new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 60 }
            : new RowDefinition { Height = new GridLength(0) });
    }

    private void PreviewSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (!_isStream) return;
        var h = MainArea.RowDefinitions[0].ActualHeight;
        _vm.Settings.StreamPreviewHeight = Math.Round(h);
        MainArea.RowDefinitions[0].Height = new GridLength(Math.Round(h));
        try { SettingsStore.SaveApp(_vm.Settings); } catch (System.IO.IOException) { }
        RefreshGraphLater();
    }

    private void AccordionHeader_Click(object sender, RoutedEventArgs e)
    {
        var s = _vm.Settings;
        switch ((sender as FrameworkElement)?.Tag as string)
        {
            case "info": s.StreamInfoOpen = !s.StreamInfoOpen; break;
            case "main": s.StreamMainChartOpen = !s.StreamMainChartOpen; break;
            case "strips": s.StreamStripsOpen = !s.StreamStripsOpen; break;
            case "history": s.StreamHistoryOpen = !s.StreamHistoryOpen; break;
            default: return;
        }
        try { SettingsStore.SaveApp(s); } catch (System.IO.IOException) { }
        if (!_isStream) return;
        ApplyStreamSections();
        RefreshGraphLater();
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
