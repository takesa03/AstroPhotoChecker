namespace AstroPhotoChecker.App;

/// <summary>
/// 画面に出す時刻は日本標準時（JST）に統一する。PC のタイムゾーンの設定に左右されないよう、明示的に変換する。
/// 記録（frames.jsonl）は UTC のまま。
/// </summary>
public static class Jst
{
    private static readonly TimeZoneInfo Zone = Find();

    private static TimeZoneInfo Find()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("Tokyo Standard Time"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.CreateCustomTimeZone("JST", TimeSpan.FromHours(9), "JST", "JST"); }
    }

    /// <summary>UTC の時刻を JST にする。</summary>
    public static DateTime FromUtc(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), Zone);

    /// <summary>現在の JST。</summary>
    public static DateTime Now => FromUtc(DateTime.UtcNow);
}
