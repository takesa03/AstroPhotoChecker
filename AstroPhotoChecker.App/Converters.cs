using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using AstroPhotoChecker.Core.Checks;

namespace AstroPhotoChecker.App;

public class InverseBoolConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b ? !b : value;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => value is bool b ? !b : value;
}

/// <summary>ConverterParameter に "真の時;偽の時" を指定して bool → 文字列へ変換する。</summary>
public class BoolToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var parts = (parameter as string ?? ";").Split(';');
        return value is bool b && b ? parts[0] : (parts.Length > 1 ? parts[1] : "");
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>判定レベル → 色。</summary>
public class LevelToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value switch
        {
            CheckLevel.Warning => "WarningBrush",
            CheckLevel.Caution => "CautionBrush",
            CheckLevel.Normal => "NormalBrush",
            _ => "ControlBrush",
        };
        return Application.Current.TryFindResource(key) as Brush ?? Brushes.Gray;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public class NullToCollapsedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value == null || value is string s && s.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>値が ConverterParameter と同じなら選択中の色（アクセント）、違えば通常のボタンの色を返す。</summary>
public class SelectedBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string key = Equals(value?.ToString(), parameter?.ToString()) ? "AccentBrush" : "ControlBrush";
        return System.Windows.Application.Current.FindResource(key);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
