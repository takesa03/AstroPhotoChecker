using System.Diagnostics;
using System.Globalization;
using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Imaging;

namespace AstroPhotoChecker.Astrometry;

/// <summary>保存しておくプレートソルブの解（監視を始め直したときに ASTAP を動かさずに使う）。</summary>
public sealed record SavedSolve(string Message, long ElapsedMs, string Solver, double CrPix1, double CrPix2, double CrVal1, double CrVal2,
    double Cd11, double Cd12, double Cd21, double Cd22, int Width, int Height, bool BottomUp);

/// <summary>プレートソルブの結果。</summary>
public sealed record SolveResult
{
    public required bool Success { get; init; }
    public string Message { get; init; } = "";
    public Wcs? Wcs { get; init; }
    public long ElapsedMs { get; init; }
    public string Solver { get; init; } = "ASTAP";

    /// <summary>画面中央の赤経・赤緯（度）。</summary>
    public double? CenterRaDeg => Wcs?.Center.Ra;
    public double? CenterDecDeg => Wcs?.Center.Dec;
    public double? PixelScaleArcsec => Wcs?.PixelScaleArcsec;
    /// <summary>北の向き（画像の上方向からの回転、度）。</summary>
    public double? RotationDeg => Wcs?.RotationDeg;
    public bool? Flipped => Wcs?.Flipped;
    public double? FieldWidthDeg => Wcs?.FieldWidthDeg;
    public double? FieldHeightDeg => Wcs?.FieldHeightDeg;

    /// <summary>実効焦点距離（mm）＝ 206.265 × 画素サイズ（ビニング込み）÷ 画素スケール。</summary>
    public double? EffectiveFocalLengthMm(CaptureInfo c)
        => c.EffectivePixelSizeUm is { } p && PixelScaleArcsec is { } s && s > 0 ? Optics.FocalLengthMm(p, s) : null;

    public static SolveResult Fail(string msg, long ms = 0) => new() { Success = false, Message = msg, ElapsedMs = ms };

    /// <summary>保存用の形（解けたときだけ。SIP の補正は持たない）。</summary>
    public SavedSolve? ToSaved() => Success && Wcs is { } w
        ? new SavedSolve(Message, ElapsedMs, Solver, w.CrPix1, w.CrPix2, w.CrVal1, w.CrVal2, w.Cd11, w.Cd12, w.Cd21, w.Cd22, w.Width, w.Height, w.BottomUp)
        : null;

    public static SolveResult FromSaved(SavedSolve s) => new()
    {
        Success = true, Message = s.Message, ElapsedMs = s.ElapsedMs, Solver = s.Solver,
        Wcs = new Wcs
        {
            CrPix1 = s.CrPix1, CrPix2 = s.CrPix2, CrVal1 = s.CrVal1, CrVal2 = s.CrVal2,
            Cd11 = s.Cd11, Cd12 = s.Cd12, Cd21 = s.Cd21, Cd22 = s.Cd22, Width = s.Width, Height = s.Height, BottomUp = s.BottomUp,
        },
    };

    /// <summary>記録（frames.jsonl）に入れる指標。</summary>
    public IReadOnlyDictionary<string, double?> ToMetrics(CaptureInfo c) => new Dictionary<string, double?>
    {
        ["solve.success"] = Success ? 1 : 0,
        ["solve.raDeg"] = CenterRaDeg,
        ["solve.decDeg"] = CenterDecDeg,
        ["solve.scaleArcsec"] = PixelScaleArcsec,
        ["solve.rotationDeg"] = RotationDeg,
        ["solve.flipped"] = Flipped is { } f ? (f ? 1 : 0) : null,
        ["solve.fovWidthDeg"] = FieldWidthDeg,
        ["solve.fovHeightDeg"] = FieldHeightDeg,
        ["solve.elapsedMs"] = ElapsedMs,
        ["optics.effectiveFocalMm"] = EffectiveFocalLengthMm(c),
    };
}

/// <summary>プレートソルバーの共通の形（ASTAP 以外にも差し替えられるように）。</summary>
public interface IPlateSolver
{
    Task<SolveResult> SolveAsync(string imagePath, CaptureInfo? hint, CancellationToken token = default);
}

/// <summary>
/// ASTAP（astap_cli.exe）でプレートソルブする（計画書 §7.1）。
/// </summary>
/// <remarks>
/// - 結果のファイル（.wcs・.ini）は一時フォルダに出力し、撮影フォルダや元画像には書かない（-update は使わない）。
/// - N.I.N.A が同じ ASTAP を使っていても邪魔をしないよう、優先度を下げた別プロセスで、一度に 1 つだけ実行する。
/// - ヘッダーの架台の向き（RA/DEC）と、画素サイズ・焦点距離から求めた画角をヒントに渡して速くする。
/// </remarks>
public sealed class AstapSolver : IPlateSolver
{
    public const string DefaultPath = @"C:\Program Files\astap\astap_cli.exe";
    private static readonly SemaphoreSlim OneAtATime = new(1, 1);

    public string ExePath { get; init; } = DefaultPath;
    /// <summary>星データベースのフォルダ（空なら ASTAP の既定）。</summary>
    public string? DatabasePath { get; init; }
    /// <summary>ヒントの座標から探す範囲（度）。ヒントが無ければ全天を探す。</summary>
    public double SearchRadiusDeg { get; init; } = 10;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    public bool IsAvailable => File.Exists(ExePath);

    /// <summary>画角のヒントを渡さず ASTAP に推定させる（ヒントが間違っていて解けなかったときのやり直し用）。</summary>
    internal bool ForceAutoFov { get; init; }

    public async Task<SolveResult> SolveAsync(string imagePath, CaptureInfo? hint, CancellationToken token = default)
    {
        var r = await SolveOnceAsync(imagePath, hint, token);
        // 画角のヒント（焦点距離）が間違っていると解けない（一眼レフの EXIF の焦点距離は望遠鏡では当てにならない）。
        // 解けなかったら、画角を ASTAP に推定させてもう一度試す
        if (!r.Success && !ForceAutoFov && hint?.FieldHeightDeg != null && IsAvailable && File.Exists(imagePath))
        {
            var retry = await new AstapSolver { ExePath = ExePath, DatabasePath = DatabasePath, SearchRadiusDeg = SearchRadiusDeg, Timeout = Timeout, ForceAutoFov = true }
                .SolveOnceAsync(imagePath, hint, token);
            if (retry.Success) return retry with { Message = "画角を自動にして解けた（焦点距離の情報が実際と違う可能性）", ElapsedMs = r.ElapsedMs + retry.ElapsedMs };
        }
        return r;
    }

    private async Task<SolveResult> SolveOnceAsync(string imagePath, CaptureInfo? hint, CancellationToken token)
    {
        if (!IsAvailable) return SolveResult.Fail($"ASTAP が見つかりません: {ExePath}");
        imagePath = Path.GetFullPath(imagePath);   // ASTAP は一時フォルダで動かすので、相対パスは使えない
        if (!File.Exists(imagePath)) return SolveResult.Fail($"画像が見つかりません: {imagePath}");

        var tmp = Path.Combine(Path.GetTempPath(), "AstroPhotoChecker", "astap", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        var outBase = Path.Combine(tmp, "solve");
        var sw = Stopwatch.StartNew();
        await OneAtATime.WaitAsync(token);
        try
        {
            var psi = new ProcessStartInfo(ExePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = tmp,
            };
            // ASTAP のコマンド版は RAW を読めないので、一時フォルダに輝度の FITS（半分の大きさ）を書いて解き、
            // 解をセンサーの画素の座標に直す（写真のフォルダには何も書かない）
            string solveFile = imagePath;
            int rawBinning = 1;
            if (RawLoader.IsRaw(imagePath))
            {
                var raw = ImageLoader.Load(imagePath).Image;
                var lum = AstroPhotoChecker.Core.Imaging.Debayer.Luminance(raw, out int lw, out int lh);
                solveFile = Path.Combine(tmp, "raw.fits");
                AstroPhotoChecker.Core.Synthetic.FitsWriter.Write16(solveFile, new ImageData(lw, lh, [lum], raw.WhiteLevel));
                rawBinning = raw.PixelBinning;
            }
            foreach (var a in Arguments(solveFile, outBase, hint)) psi.ArgumentList.Add(a);

            using var p = Process.Start(psi) ?? throw new InvalidOperationException("ASTAP を起動できません");
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch (InvalidOperationException) { }
            var stdout = p.StandardOutput.ReadToEndAsync(token);
            var stderr = p.StandardError.ReadToEndAsync(token);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
            cts.CancelAfter(Timeout);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch (InvalidOperationException) { }
                token.ThrowIfCancellationRequested();
                return SolveResult.Fail($"ASTAP が {Timeout.TotalSeconds:0} 秒以内に終わりませんでした", sw.ElapsedMilliseconds);
            }
            var log = (await stdout) + (await stderr);

            var ini = outBase + ".ini";
            var wcsFile = outBase + ".wcs";
            if (!File.Exists(ini)) return SolveResult.Fail("ASTAP の結果がありません: " + LastLine(log), sw.ElapsedMilliseconds);
            var iniHeader = Wcs.ReadHeaderFile(ini);
            if (iniHeader.GetBool("PLTSOLVD") != true)
                return SolveResult.Fail("解けませんでした: " + (iniHeader.GetString("ERROR") ?? iniHeader.GetString("WARNING") ?? LastLine(log)), sw.ElapsedMilliseconds);

            var layout = ImageLoader.DetectFormat(solveFile) == ImageFormat.Fits ? FitsReader.ReadLayout(solveFile) : null;
            var header = File.Exists(wcsFile) ? Wcs.ReadHeaderFile(wcsFile) : iniHeader;
            var wcs = Wcs.FromHeader(header, layout?.Width ?? 0, layout?.Height ?? 0);
            if (wcs == null) return SolveResult.Fail("ASTAP の結果に座標がありません", sw.ElapsedMilliseconds);
            // ASTAP は元の FITS の並び（ROWORDER）のまま解く。表示の座標に直すときのために向きを残す
            if (layout != null)
                wcs = new Wcs
                {
                    CrPix1 = wcs.CrPix1, CrPix2 = wcs.CrPix2, CrVal1 = wcs.CrVal1, CrVal2 = wcs.CrVal2,
                    Cd11 = wcs.Cd11, Cd12 = wcs.Cd12, Cd21 = wcs.Cd21, Cd22 = wcs.Cd22,
                    Width = wcs.Width, Height = wcs.Height, SipA = wcs.SipA, SipB = wcs.SipB,
                    BottomUp = string.Equals(layout.Header.GetString("ROWORDER")?.Trim(), "BOTTOM-UP", StringComparison.OrdinalIgnoreCase),
                };
            if (rawBinning > 1) wcs = ScaleToSensor(wcs, rawBinning);
            return new SolveResult { Success = true, Wcs = wcs, ElapsedMs = sw.ElapsedMilliseconds, Message = LastLine(log) };
        }
        finally
        {
            OneAtATime.Release();
            try { Directory.Delete(tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>
    /// 縮小した画像（1 画素 = センサーの b 画素）の解を、センサーの画素の座標の解に直す。
    /// 縮小した画像の画素 x' の中心は、センサーの画素で (x' − 0.5)·b + 0.5（1 始まり）。
    /// </summary>
    internal static Wcs ScaleToSensor(Wcs w, int b) => new()
    {
        CrPix1 = (w.CrPix1 - 0.5) * b + 0.5,
        CrPix2 = (w.CrPix2 - 0.5) * b + 0.5,
        CrVal1 = w.CrVal1, CrVal2 = w.CrVal2,
        Cd11 = w.Cd11 / b, Cd12 = w.Cd12 / b, Cd21 = w.Cd21 / b, Cd22 = w.Cd22 / b,
        Width = w.Width * b, Height = w.Height * b, BottomUp = w.BottomUp,
        // SIP の補正は縮小した座標での係数なので、使っていないとき（既定）だけ正しい
        SipA = w.SipA, SipB = w.SipB,
    };

    internal IEnumerable<string> Arguments(string imagePath, string outBase, CaptureInfo? hint)
    {
        var inv = CultureInfo.InvariantCulture;
        yield return "-f"; yield return imagePath;
        yield return "-o"; yield return outBase;
        yield return "-wcs";
        if (!string.IsNullOrEmpty(DatabasePath)) { yield return "-d"; yield return DatabasePath; }

        // 画角のヒント（高さ、度）：画素サイズ × 画素数 ÷ 焦点距離
        if (!ForceAutoFov && hint?.FieldHeightDeg is { } fov)
        {
            yield return "-fov";
            yield return fov.ToString("0.###", inv);
        }
        else { yield return "-fov"; yield return "0"; }

        // 座標のヒント（架台の向き、無ければ対象の座標）
        var ra = hint?.MountRaDeg ?? hint?.ObjectRaDeg;
        var dec = hint?.MountDecDeg ?? hint?.ObjectDecDeg;
        if (ra is { } r && dec is { } d)
        {
            yield return "-ra"; yield return (r / 15).ToString("0.#####", inv);
            yield return "-spd"; yield return (d + 90).ToString("0.#####", inv);
            yield return "-r"; yield return SearchRadiusDeg.ToString("0.#", inv);
        }
        else { yield return "-r"; yield return "180"; }

        // カラーカメラの生データ（ベイヤー）
        if (!string.IsNullOrEmpty(hint?.BayerPattern) && hint.BinX == 1 && !imagePath.EndsWith("raw.fits", StringComparison.OrdinalIgnoreCase)) yield return "-check";
    }

    private static string LastLine(string log)
        => log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault() ?? "";
}
