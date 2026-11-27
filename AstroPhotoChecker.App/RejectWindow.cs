using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Storage;

namespace AstroPhotoChecker.App;

/// <summary>
/// 除外フォルダへの退避（除外の候補を確認して移す）と、元に戻す画面。
/// 移動だけを行い、削除はしない。移したものは記録して元に戻せる。
/// </summary>
public sealed class RejectWindow : Window
{
    private sealed class Row
    {
        public required CheckBox Check { get; init; }
        public required string File { get; init; }
        public string? Category { get; init; }
        public string? Why { get; init; }
        public HistoryItem? Item { get; init; }
    }

    private readonly MainViewModel _vm;
    private readonly string _folder;
    private readonly bool _restore;
    private readonly StackPanel _list = new();
    private readonly TextBlock _status = new() { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox _byCategory = new() { Content = "理由別のサブフォルダに分ける（__rejected/guiding など）", Margin = new Thickness(0, 6, 0, 0) };
    private readonly List<Row> _rows = new();

    public RejectWindow(MainViewModel vm, string folder, bool restoreMode = false)
    {
        _vm = vm;
        _folder = folder;
        _restore = restoreMode;
        Title = restoreMode ? "元に戻す" : "除外フォルダへの退避";
        Width = 760;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("BackgroundBrush");
        Foreground = (Brush)Application.Current.FindResource("TextPrimaryBrush");
        _byCategory.IsChecked = vm.Settings.RejectByCategory;

        var head = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = restoreMode
                ? "除外フォルダにあるフレームです。チェックを付けたものを元の場所に戻します。"
                : "除外の候補（警告のフレームと、このセッションの中で相対的にスコアが低いフレーム）です。チェックを付けたものを除外フォルダ（_rejected）へ移します。移動だけで、削除はしません。",
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var run = new Button { Content = restoreMode ? "選んだものを元に戻す" : "選んだものを移す", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };
        run.Click += (_, _) => Execute();
        var close = new Button { Content = "閉じる", Padding = new Thickness(14, 4, 14, 4), IsCancel = true };
        close.Click += (_, _) => Close();
        buttons.Children.Add(run);
        buttons.Children.Add(close);

        var dock = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(head, Dock.Top);
        dock.Children.Add(head);
        var bottom = new StackPanel();
        if (!restoreMode) bottom.Children.Add(_byCategory);
        bottom.Children.Add(_status);
        bottom.Children.Add(buttons);
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(new Border
        {
            Margin = new Thickness(0, 8, 0, 0),
            Background = (Brush)Application.Current.FindResource("PanelBrush"),
            Padding = new Thickness(6),
            Child = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
        });
        Content = dock;

        if (restoreMode) LoadRejected(); else LoadCandidates();
    }

    private void LoadCandidates()
    {
        var mover = _vm.Settings.CreateMover(_folder);
        var already = mover.CurrentlyRejected().Select(a => a.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recs = _vm.HistoryRecords(_folder).Where(x => !x.Item.IsRejected && !already.Contains(x.Record.File)).ToList();
        var plan = RejectionPlanner.Plan(recs.Select(x => x.Record), new RejectionOptions
        {
            RejectRelativeLowScore = _vm.Settings.RejectRelativeLowScore,
            LowScoreK = _vm.Settings.RejectLowScoreK,
        });
        foreach (var c in plan.OrderBy(c => c.File))
        {
            var item = recs.FirstOrDefault(x => x.Record.File == c.File).Item;
            AddRow(c.File, c.Category, c.Why, $"[{ReasonCategory.Display(c.Category)}]  スコア {c.Score:F0}", item);
        }
        _status.Text = plan.Count == 0 ? "除外の候補はありません。" : $"候補 {plan.Count} 枚（判定済み {recs.Count} 枚のうち）";
    }

    private void LoadRejected()
    {
        var mover = _vm.Settings.CreateMover(_folder);
        var list = mover.CurrentlyRejected();
        foreach (var a in list)
            AddRow(a.File, a.Category, a.Why, $"[{ReasonCategory.Display(a.Category ?? "")}]  {Jst.FromUtc(a.TimeUtc):MM-dd HH:mm} に移した", _vm.History.FirstOrDefault(h => h.Path.EndsWith(a.File.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase)));
        _status.Text = list.Count == 0 ? "除外フォルダに移したフレームはありません。" : $"{list.Count} 枚";
    }

    private void AddRow(string file, string? category, string? why, string head, HistoryItem? item)
    {
        var cb = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 8, 0) };
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = $"{head}  {System.IO.Path.GetFileName(file)}", TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(why))
            text.Children.Add(new TextBlock { Text = why, Foreground = (Brush)Application.Current.FindResource("TextSecondaryBrush"), TextWrapping = TextWrapping.Wrap });
        var row = new DockPanel { Margin = new Thickness(0, 2, 0, 6) };
        DockPanel.SetDock(cb, Dock.Left);
        row.Children.Add(cb);
        row.Children.Add(text);
        _list.Children.Add(row);
        _rows.Add(new Row { Check = cb, File = file, Category = category, Why = why, Item = item });
    }

    private void Execute()
    {
        var mover = _vm.Settings.CreateMover(_folder);
        int ok = 0, ng = 0;
        var messages = new List<string>();
        foreach (var r in _rows.Where(r => r.Check.IsChecked == true && r.Check.IsEnabled))
        {
            var res = _restore ? mover.Restore(r.File) : mover.Reject(r.File, r.Category, _byCategory.IsChecked == true, r.Why);
            if (res.Done)
            {
                ok++;
                r.Check.IsChecked = false;
                r.Check.IsEnabled = false;
                if (r.Item != null) r.Item.IsRejected = !_restore;
            }
            else { ng++; messages.Add($"{System.IO.Path.GetFileName(r.File)}: {res.Message}"); }
        }
        if (!_restore)
        {
            _vm.Settings.RejectByCategory = _byCategory.IsChecked == true;
            Services.SettingsStore.SaveApp(_vm.Settings);
        }
        _status.Text = $"{(_restore ? "元に戻した" : "移した")}: {ok} 枚" + (ng > 0 ? $"、できなかった: {ng} 枚\n" + string.Join("\n", messages) : "");
        _vm.StatusMessage = $"{Jst.Now:HH:mm:ss} {(_restore ? "元に戻した" : "除外フォルダへ移した")}: {ok} 枚";
    }
}
