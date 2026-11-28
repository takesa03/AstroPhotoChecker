using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AstroPhotoChecker.App.Services;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.App;

/// <summary>
/// プレビューの拡大ウィンドウ（hdmi_capture_cs の方式：1つだけを使い回し、メイン側の表示に同期し、Esc で閉じる）。
/// タイトルバーありの最大表示で開く。ホイールでカーソル位置を中心にズーム、ドラッグで移動、
/// ダブルクリックで全体／等倍を切り替える。新しい画像が届いたら、拡大の位置と倍率を保ったまま差し替える。
/// </summary>
public partial class EnlargeWindow : Window
{
    private readonly AppSettings _settings;
    private ShownFrame? _frame;
    private double _scale = 1, _offsetX, _offsetY;
    private bool _fitMode = true;
    private Point? _dragStart;
    private double _dragOffsetX, _dragOffsetY;
    private DateTime _lastClick;

    private readonly Func<ShownFrame, IReadOnlyList<AstroPhotoChecker.Astrometry.Annotation>>? _annotations;

    public EnlargeWindow(AppSettings settings, Func<ShownFrame, IReadOnlyList<AstroPhotoChecker.Astrometry.Annotation>>? annotations = null)
    {
        _settings = settings;
        _annotations = annotations;
        InitializeComponent();
        StarsCheck.IsChecked = settings.EnlargeShowStars;
        LinesCheck.IsChecked = settings.EnlargeShowLines;
        ObjectsCheck.IsChecked = settings.EnlargeShowObjects;
        InfoCheck.IsChecked = settings.EnlargeShowInfo;
        SourceInitialized += (_, _) => PlaceOnMonitor();
        Closed += (_, _) =>
        {
            _settings.EnlargeShowStars = StarsCheck.IsChecked == true;
            _settings.EnlargeShowLines = LinesCheck.IsChecked == true;
            _settings.EnlargeShowObjects = ObjectsCheck.IsChecked == true;
            _settings.EnlargeShowInfo = InfoCheck.IsChecked == true;
            SettingsStore.SaveApp(_settings);
        };
    }

    /// <summary>設定のモニター（無ければメインウィンドウと同じモニター）に、タイトルバーありの最大表示で置く。</summary>
    private void PlaceOnMonitor()
    {
        var screens = System.Windows.Forms.Screen.AllScreens;
        System.Windows.Forms.Screen screen;
        if (_settings.EnlargeMonitorIndex >= 0 && _settings.EnlargeMonitorIndex < screens.Length)
            screen = screens[_settings.EnlargeMonitorIndex];
        else
        {
            var owner = Owner ?? Application.Current.MainWindow;
            var handle = owner == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(owner).Handle;
            screen = handle != IntPtr.Zero ? System.Windows.Forms.Screen.FromHandle(handle) : System.Windows.Forms.Screen.PrimaryScreen!;
        }
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (scale <= 0) scale = 1;
        var wa = screen.WorkingArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = wa.Left / scale;
        Top = wa.Top / scale;
        Width = wa.Width / scale * 0.8;
        Height = wa.Height / scale * 0.8;
        WindowState = WindowState.Maximized;
    }

    /// <summary>メイン側の表示を反映する。「この画像で止める」のときは無視する。</summary>
    public void ShowFrame(ShownFrame? frame)
    {
        if (frame == null || HoldCheck.IsChecked == true) return;
        bool sameSize = _frame != null && _frame.Bitmap.PixelWidth == frame.Bitmap.PixelWidth && _frame.Bitmap.PixelHeight == frame.Bitmap.PixelHeight;
        _frame = frame;
        Img.Source = frame.Bitmap;
        Img.Width = frame.Bitmap.PixelWidth;
        Img.Height = frame.Bitmap.PixelHeight;
        ImageHost.Width = Img.Width;
        ImageHost.Height = Img.Height;
        if (!sameSize || _fitMode) Fit();
        else ApplyTransform();
        DrawOverlay();
        UpdateInfo();
    }

    private void UpdateInfo()
    {
        InfoBox.Visibility = InfoCheck.IsChecked == true && _frame != null ? Visibility.Visible : Visibility.Collapsed;
        if (_frame?.Analysis is not { } a) return;
        var r = _frame.Evaluation;
        var level = r == null ? "" : r.IsReference ? "基準" : r.Level switch { CheckLevel.Warning => "警告", CheckLevel.Caution => "注意", _ => "正常" };
        InfoTitle.Text = $"{(_frame.IsLatest ? "最新" : "選択")}  {Jst.FromUtc(a.Capture.ObservationTimeUtc):HH:mm:ss} JST  {level}  {System.IO.Path.GetFileName(a.FilePath)}";
        InfoTitle.Foreground = r?.Level switch { CheckLevel.Warning => Brushes.OrangeRed, CheckLevel.Caution => Brushes.Orange, _ => Brushes.White };
        var fwhm = a.FwhmArcsec is { } s ? $"{s:F2}\"" : $"{a.FwhmPx:F1}px";
        var reasons = r == null ? "" : string.Join(" / ", r.Reasons.Where(x => x != "基準フレーム"));
        InfoLine.Text = $"FWHM {fwhm}  星 {a.StarCount}  伸び {a.Elongation:F2}  {reasons}";
    }

    /// <summary>計測した星の印（FWHM の大きさの円、伸びの向きの線）と、検出した線。</summary>
    private void DrawOverlay()
    {
        Overlay.Children.Clear();
        if (_frame?.Analysis is not { } a) return;
        if (ObjectsCheck.IsChecked == true && _annotations != null && _frame != null) DrawObjects(_annotations(_frame));
        if (LinesCheck.IsChecked == true) DrawLines(a);
        if (StarsCheck.IsChecked != true) return;
        var brush = new SolidColorBrush(Color.FromArgb(200, 80, 220, 120));
        brush.Freeze();
        double thickness = Math.Max(0.5, 1.5 / _scale);
        foreach (var s in a.Stars)
        {
            double r = Math.Max(3, s.FwhmMajor * 1.2);
            var e = new Ellipse { Width = 2 * r, Height = 2 * r, Stroke = brush, StrokeThickness = thickness };
            Canvas.SetLeft(e, s.X + 0.5 - r);
            Canvas.SetTop(e, s.Y + 0.5 - r);
            Overlay.Children.Add(e);
            if (s.Elongation > 1.2)
            {
                // 伸びの向き（角度は y 上向きなので、画面座標では符号を反転）
                double ang = -s.AngleDeg * Math.PI / 180, len = r * 1.6;
                Overlay.Children.Add(new Line
                {
                    X1 = s.X + 0.5 - Math.Cos(ang) * len, Y1 = s.Y + 0.5 - Math.Sin(ang) * len,
                    X2 = s.X + 0.5 + Math.Cos(ang) * len, Y2 = s.Y + 0.5 + Math.Sin(ang) * len,
                    Stroke = Brushes.Orange, StrokeThickness = thickness,
                });
            }
        }
    }

    /// <summary>プレートソルブがあとから終わったときに、重ねる表示だけを描き直す。</summary>
    public void RefreshOverlay()
    {
        DrawOverlay();
        ApplyTransform();
    }

    /// <summary>写野の天体を、楕円（大きさの分からないものは小さな円）と名前で重ねる。</summary>
    private void DrawObjects(IReadOnlyList<AstroPhotoChecker.Astrometry.Annotation> list)
    {
        var stroke = new SolidColorBrush(Color.FromArgb(210, 120, 220, 255));
        stroke.Freeze();
        foreach (var an in list)
        {
            double w = Math.Max(an.MajorPx, 10 / _scale), h = Math.Max(an.MinorPx, 10 / _scale);
            var e = new Ellipse
            {
                Width = w, Height = h, Stroke = stroke, StrokeThickness = Math.Max(0.5, 1.5 / _scale),
                RenderTransform = new RotateTransform(an.AngleDeg, w / 2, h / 2),
            };
            Canvas.SetLeft(e, an.X + 0.5 - w / 2);
            Canvas.SetTop(e, an.Y + 0.5 - h / 2);
            Overlay.Children.Add(e);
            var label = new TextBlock
            {
                Text = an.Object.DisplayName, Foreground = stroke, FontSize = 14,
                RenderTransform = new ScaleTransform(1 / _scale, 1 / _scale),
            };
            Canvas.SetLeft(label, an.X + Math.Min(w, h) / 2 * 0.7 + 4 / _scale);
            Canvas.SetTop(label, an.Y - Math.Min(w, h) / 2 * 0.7 - 18 / _scale);
            Overlay.Children.Add(label);
        }
    }

    /// <summary>検出した線を、種類ごとの色の半透明の帯と名前で重ねる。</summary>
    private void DrawLines(AstroPhotoChecker.Core.Analysis.FrameAnalysis a)
    {
        foreach (var l in a.Lines)
        {
            var color = l.Kind switch
            {
                AstroPhotoChecker.Core.Analysis.LineKind.Airplane => Color.FromArgb(140, 255, 80, 80),
                AstroPhotoChecker.Core.Analysis.LineKind.Satellite => Color.FromArgb(140, 255, 200, 60),
                AstroPhotoChecker.Core.Analysis.LineKind.Meteor => Color.FromArgb(140, 120, 200, 255),
                _ => Color.FromArgb(140, 220, 220, 220),
            };
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Overlay.Children.Add(new Line
            {
                X1 = l.X0 + 0.5, Y1 = l.Y0 + 0.5, X2 = l.X1 + 0.5, Y2 = l.Y1 + 0.5,
                Stroke = brush, StrokeThickness = Math.Max(6, l.WidthPx / a.BinFactor * 3), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round,
                Tag = "line",
            });
            var label = new TextBlock
            {
                Text = l.KindText, Foreground = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)), FontSize = 14,
                RenderTransform = new ScaleTransform(1 / _scale, 1 / _scale),
            };
            Canvas.SetLeft(label, (l.X0 + l.X1) / 2 + 8 / _scale);
            Canvas.SetTop(label, (l.Y0 + l.Y1) / 2 + 8 / _scale);
            Overlay.Children.Add(label);
        }
    }

    // ── ズーム・パン ─────────────────────────────────────────

    private void Fit()
    {
        if (_frame == null || Viewport.ActualWidth <= 0) return;
        double iw = _frame.Bitmap.PixelWidth, ih = _frame.Bitmap.PixelHeight;
        _scale = Math.Min(Viewport.ActualWidth / iw, Viewport.ActualHeight / ih);
        _offsetX = (Viewport.ActualWidth - iw * _scale) / 2;
        _offsetY = (Viewport.ActualHeight - ih * _scale) / 2;
        _fitMode = true;
        ApplyTransform();
    }

    /// <summary>画面上の点 <paramref name="at"/> を中心に倍率を変える。</summary>
    private void ZoomAt(double newScale, Point at)
    {
        newScale = Math.Clamp(newScale, 0.02, 32);
        double ix = (at.X - _offsetX) / _scale, iy = (at.Y - _offsetY) / _scale;
        _scale = newScale;
        _offsetX = at.X - ix * _scale;
        _offsetY = at.Y - iy * _scale;
        _fitMode = false;
        ApplyTransform();
    }

    private void ApplyTransform()
    {
        ImageHost.RenderTransform = new MatrixTransform(_scale, 0, 0, _scale, _offsetX, _offsetY);
        // 1:1 は物理ピクセル基準（DPI スケーリングを考慮）
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        ZoomText.Text = _fitMode ? "全体" : $"{_scale * dpi * 100:0}%";
        if (Overlay.Children.Count > 0)
        {
            double t = Math.Max(0.5, 1.5 / _scale);
            foreach (var c in Overlay.Children.OfType<Shape>().Where(c => !"line".Equals(c.Tag))) c.StrokeThickness = t;
            foreach (var tb in Overlay.Children.OfType<TextBlock>()) tb.RenderTransform = new ScaleTransform(1 / _scale, 1 / _scale);
        }
    }

    private Point ViewCenter => new(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2);

    private void Fit_Click(object sender, RoutedEventArgs e) => Fit();

    private void Zoom_Click(object sender, RoutedEventArgs e)
    {
        double factor = double.Parse((string)((Button)sender).Tag);
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        ZoomAt(factor / dpi, ViewCenter);
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
        => ZoomAt(_scale * Math.Pow(1.25, e.Delta / 120.0), e.GetPosition(Viewport));

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(Viewport);
        if ((DateTime.Now - _lastClick).TotalMilliseconds < 350)
        {
            // ダブルクリック：全体 ⇔ 等倍（クリックした位置を中心に）
            if (_fitMode) ZoomAt(1 / VisualTreeHelper.GetDpi(this).DpiScaleX, p);
            else Fit();
            _lastClick = DateTime.MinValue;
            return;
        }
        _lastClick = DateTime.Now;
        _dragStart = p;
        _dragOffsetX = _offsetX;
        _dragOffsetY = _offsetY;
        Viewport.CaptureMouse();
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } s) return;
        var p = e.GetPosition(Viewport);
        _offsetX = _dragOffsetX + p.X - s.X;
        _offsetY = _dragOffsetY + p.Y - s.Y;
        if (Math.Abs(p.X - s.X) + Math.Abs(p.Y - s.Y) > 2) _fitMode = false;
        ApplyTransform();
    }

    private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        Viewport.ReleaseMouseCapture();
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitMode) Fit();
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        DrawOverlay();
        ApplyTransform();
        UpdateInfo();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }

    /// <summary>ストレッチの操作の上でのクリックは、画像のドラッグにしない。</summary>
    private void StretchBox_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => e.Handled = true;
}
