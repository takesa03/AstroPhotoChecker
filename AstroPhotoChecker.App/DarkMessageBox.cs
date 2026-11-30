using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AstroPhotoChecker.App;

/// <summary>
/// MessageBox.Show の代わり（Windows 標準のメッセージボックスはダークモードにならないため）。
/// 引数と戻り値は MessageBox.Show と同じ形。標準と同じく、Ctrl+C で本文をコピーでき、アイコンに合わせてシステムの音を鳴らす。
/// 既定のボタンと Esc の扱いも標準に合わせる（はい/いいえ だけのときは Esc でも × でも閉じない）。
/// SynScanControl の DarkMessageBox と同じ作り。
/// </summary>
public static class DarkMessageBox
{
    public static MessageBoxResult Show(string text, string caption = "", MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage image = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None)
        => Show(null, text, caption, buttons, image, defaultResult);

    public static MessageBoxResult Show(Window? owner, string text, string caption = "", MessageBoxButton buttons = MessageBoxButton.OK,
        MessageBoxImage image = MessageBoxImage.None, MessageBoxResult defaultResult = MessageBoxResult.None)
    {
        var w = new DarkMessageWindow(text ?? "", caption ?? "", buttons, image, defaultResult);
        if (owner != null && owner.IsLoaded) { w.Owner = owner; w.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        w.ShowDialog();
        return w.Result;
    }

    private sealed class DarkMessageWindow : Window
    {
        public MessageBoxResult Result { get; private set; }
        private readonly bool _canCancel;
        private readonly MessageBoxResult _cancelResult;
        private bool _closingByButton;

        public DarkMessageWindow(string text, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult)
        {
            Title = caption;
            // Window の暗黙のスタイルは派生クラスには当たらないので、色は直接指定する
            SetResourceReference(BackgroundProperty, "BackgroundBrush");
            SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
            FontFamily = new FontFamily("Yu Gothic UI");
            FontSize = 14;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowInTaskbar = false;
            MinWidth = 300;

            var list = ButtonsFor(buttons);
            // 結果を返さずに閉じたとき（Esc・×）の値。標準と同じく、キャンセルがあればキャンセル、OK だけなら OK
            if (list.Any(b => b.Result == MessageBoxResult.Cancel)) { _canCancel = true; _cancelResult = MessageBoxResult.Cancel; }
            else if (list.Length == 1) { _canCancel = true; _cancelResult = list[0].Result; }
            Result = _canCancel ? _cancelResult : MessageBoxResult.None;

            var body = new DockPanel { Margin = new Thickness(20, 18, 24, 14) };
            if (IconFor(image) is { } icon)
            {
                var img = new Image { Source = icon, Width = 32, Height = 32, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top };
                DockPanel.SetDock(img, Dock.Left);
                body.Children.Add(img);
            }
            body.Children.Add(new TextBlock
            {
                Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("TextPrimaryBrush")
            });

            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 4, 12, 12) };
            Button? def = null;
            for (int i = 0; i < list.Length; i++)
            {
                var (label, result) = list[i];
                var b = new Button { Content = label, MinWidth = 96, Height = 30, Margin = new Thickness(6, 0, 0, 0), Padding = new Thickness(12, 0, 12, 0) };
                b.Click += (_, _) => { Result = result; _closingByButton = true; Close(); };
                if (_canCancel && result == _cancelResult) b.IsCancel = true;
                if (result == defaultResult) def = b;
                bar.Children.Add(b);
            }
            def ??= (Button)bar.Children[0];
            def.IsDefault = true;

            var bottom = new Border { Child = bar };
            bottom.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            var root = new DockPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(body);
            Content = root;

            Loaded += (_, _) => { def.Focus(); PlaySound(image); };
            Closing += (_, e) => { if (!_closingByButton && !_canCancel) e.Cancel = true; };   // はい/いいえ は × で閉じない（標準と同じ）
            KeyDown += (_, e) =>
            {
                if (e.Key == Key.C && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
                {
                    // 標準のメッセージボックスと同じ形でコピーする
                    try { Clipboard.SetText($"---------------------------\r\n{caption}\r\n---------------------------\r\n{text.Replace("\r\n", "\n").Replace("\n", "\r\n")}\r\n---------------------------"); } catch { }
                    e.Handled = true;
                }
            };
        }

        private static (string Label, MessageBoxResult Result)[] ButtonsFor(MessageBoxButton b) => b switch
        {
            MessageBoxButton.OKCancel => [("OK", MessageBoxResult.OK), ("キャンセル", MessageBoxResult.Cancel)],
            MessageBoxButton.YesNo => [("はい", MessageBoxResult.Yes), ("いいえ", MessageBoxResult.No)],
            MessageBoxButton.YesNoCancel => [("はい", MessageBoxResult.Yes), ("いいえ", MessageBoxResult.No), ("キャンセル", MessageBoxResult.Cancel)],
            _ => [("OK", MessageBoxResult.OK)],
        };

        private static BitmapSource? IconFor(MessageBoxImage image)
        {
            var icon = image switch
            {
                MessageBoxImage.Error => System.Drawing.SystemIcons.Error,          // Hand / Stop も同じ値
                MessageBoxImage.Warning => System.Drawing.SystemIcons.Warning,      // Exclamation も同じ値
                MessageBoxImage.Question => System.Drawing.SystemIcons.Question,
                MessageBoxImage.Information => System.Drawing.SystemIcons.Information, // Asterisk も同じ値
                _ => null,
            };
            return icon == null ? null : Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        }

        private static void PlaySound(MessageBoxImage image)
        {
            try
            {
                switch (image)
                {
                    case MessageBoxImage.Error: SystemSounds.Hand.Play(); break;
                    case MessageBoxImage.Warning: SystemSounds.Exclamation.Play(); break;
                    case MessageBoxImage.Question: SystemSounds.Question.Play(); break;
                    case MessageBoxImage.Information: SystemSounds.Asterisk.Play(); break;
                    default: SystemSounds.Beep.Play(); break;
                }
            }
            catch { }
        }
    }
}
