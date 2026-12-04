using System.IO;
using System.Threading.Channels;
using AstroPhotoChecker.Core.Analysis;
using AstroPhotoChecker.Core.Capture;
using AstroPhotoChecker.Core.Checks;
using AstroPhotoChecker.Core.Imaging;
using AstroPhotoChecker.Core.Session;
using AstroPhotoChecker.Core.Storage;

namespace AstroPhotoChecker.App.Services;

/// <summary>表示用にストレッチした画像（8bit、BGR かグレー）。</summary>
public sealed record DisplayImage(int Width, int Height, int Channels, byte[] Pixels, StretchParams[] Params);

/// <summary>1フレームの処理結果。</summary>
/// <param name="Display">表示用の画像。追いつき中で保存済みの解析を使ったフレームは、画像を読まないので null（最後の 1 枚は作る）。</param>
public sealed record FrameResult(FrameAnalysis Analysis, EvaluationResult Evaluation, DisplayImage? Display, bool IsCatchUp,
                                 IReadOnlyDictionary<string, double?>? NinaMetrics = null);

/// <summary>
/// 撮影フォルダを監視し、新しいフレームを解析・判定する（TimelapseChecker の FolderMonitor を元にした）。
/// </summary>
/// <remarks>
/// N.I.N.A は別の PC で動かし、撮影データはネットワーク越し（共有フォルダ・NAS）に読む前提。
/// SMB では変更通知が抜けやすいので、**一定間隔のポーリングを主**にし、FileSystemWatcher は補助にする。
/// 書き込み途中のファイルは、サイズが変わらなくなり、ヘッダーが示すデータの長さまで揃ってから読む。
/// 元ファイルは読み取り専用で1回だけ読む。
/// </remarks>
public sealed class FrameMonitor : IDisposable
{
    private readonly AppSettings _settings;
    private readonly FrameAnalyzer _analyzer;
    private readonly HashSet<string> _extensions;
    private readonly Channel<(string Path, bool CatchUp)> _queue = Channel.CreateUnbounded<(string, bool)>();
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FrameAnalysis> _analyses = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private FileSystemWatcher? _watcher;
    private FrameEvaluator _evaluator;
    private FrameJournal? _journal;
    private string _folder = "";
    private bool _connected = true;
    private StretchParams[]? _referenceStretch;
    private AstroPhotoChecker.Core.Nina.NinaClient? _nina;
    private readonly AstroPhotoChecker.Core.Nina.NinaEventLog _ninaLog = new();

    /// <summary>N.I.N.A との接続の状態（つながっているか、説明）。</summary>
    public event Action<bool, string>? NinaConnectionChanged;
    /// <summary>N.I.N.A のイベントのうち画面に出すもの（説明つき）。</summary>
    public event Action<AstroPhotoChecker.Core.Nina.NinaEvent, string>? NinaEventReceived;

    public event Action<FrameResult>? FrameProcessed;
    /// <summary>プレートソルブが終わった（成功・失敗とも）。</summary>
    public event Action<string, AstroPhotoChecker.Astrometry.SolveResult>? FrameSolved;

    private readonly Dictionary<string, EvaluationResult> _evaluations = new(StringComparer.OrdinalIgnoreCase);
    private int _framesSinceSolve;
    public event Action<string>? Message;
    /// <summary>撮影フォルダに接続できるか（ネットワークの切断の検出）。</summary>
    public event Action<bool>? ConnectionChanged;
    /// <summary>待ち行列の枚数（既存のフレームの判定の進み具合の表示用）。</summary>
    public event Action<int>? QueueLengthChanged;

    private int _pending;

    public FrameMonitor(AppSettings settings)
    {
        _settings = settings;
        var map = HeaderMap.LoadWithOverride(AppPaths.HeaderMapFile);
        AstroPhotoChecker.Core.Imaging.RawLoader.Sensors = CameraSensors.Load(AppPaths.CameraSensorsFile);
        _analyzer = new FrameAnalyzer(captureReader: new CaptureInfoReader(map, settings.FileNamePattern));
        _evaluator = new FrameEvaluator(settings.Thresholds);
        _extensions = new HashSet<string>(
            settings.Extensions.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(e => e.StartsWith('.') ? e : "." + e),
            StringComparer.OrdinalIgnoreCase);
    }

    public string Folder => _folder;

    private AnalysisCache? _cache;

    /// <summary>解析の結果を左右する条件（ファイル名の規則・ヘッダーの対応表・センサーの表）。変わったら保存済みの解析は使わない。</summary>
    private string CacheSignature()
    {
        static string Text(string path) { try { return File.Exists(path) ? File.ReadAllText(path) : ""; } catch (IOException) { return ""; } }
        return AnalysisCache.Hash(string.Join("\n", _settings.FileNamePattern ?? "", Text(AppPaths.HeaderMapFile), Text(AppPaths.CameraSensorsFile)));
    }

    public void Start(string folder)
    {
        if (_cts != null) throw new InvalidOperationException("既に監視中です");
        _folder = Path.GetFullPath(folder);
        _cts = new CancellationTokenSource();
        _evaluator = new FrameEvaluator(_settings.Thresholds);
        _journal = _settings.WriteJournal ? new FrameJournal(_folder) : null;
        _cache = new AnalysisCache(AnalysisCache.DirectoryFor(AppPaths.AnalysisCacheDirectory, _folder), CacheSignature());
        var token = _cts.Token;

        try
        {
            _watcher = new FileSystemWatcher(_folder)
            {
                IncludeSubdirectories = _settings.Recursive,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            _watcher.Created += (_, e) => Enqueue(e.FullPath, false);
            _watcher.Renamed += (_, e) => Enqueue(e.FullPath, false);
            _watcher.Changed += (_, e) => Enqueue(e.FullPath, false);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // ネットワークの場所では使えないことがある。ポーリングだけで続ける
            Message?.Invoke($"フォルダの変更通知を使えないため、{_settings.PollSeconds} 秒ごとの確認だけで監視します（{e.Message}）");
            _watcher = null;
        }

        _ = Task.Run(() => InitialScanAsync(token), token);
        _ = Task.Run(() => WorkerLoopAsync(token), token);
        StartNina(token);
    }

    /// <summary>N.I.N.A の Advanced API につなぐ（設定でオンのとき。読むだけ）。</summary>
    private void StartNina(CancellationToken token)
    {
        if (!_settings.NinaEnabled || string.IsNullOrWhiteSpace(_settings.NinaHost)) return;
        _nina = new AstroPhotoChecker.Core.Nina.NinaClient(_settings.NinaHost, _settings.NinaPort);
        _nina.ConnectionChanged += (ok, msg) => { NinaConnectionChanged?.Invoke(ok, msg); Message?.Invoke(msg); };
        _nina.EventReceived += ev =>
        {
            _ninaLog.Add(ev);
            if (ev.Image is { } img)
            {
                // 保存の知らせを受けたら、確認の間隔を待たずにすぐ判定する（ファイル名だけなので監視フォルダの中で探す）
                if (img.IsLight) _ = Task.Run(() => EnqueueByNameAsync(img.FileName, token), token);
            }
            else if (AstroPhotoChecker.Core.Nina.NinaEvents.Describe(ev.Name) is { } text)
            {
                if (ev.Name == AstroPhotoChecker.Core.Nina.NinaEvents.AutofocusFinished)
                {
                    // ピントが変わったので、次の数枚で星像が良ければ基準を入れ替える
                    lock (_gate) _evaluator.RestartReferenceWarmup();
                    text += "（次の数枚で基準を見直します）";
                }
                NinaEventReceived?.Invoke(ev, text);
            }
        };
        _nina.Start();
    }

    private async Task EnqueueByNameAsync(string fileName, CancellationToken token)
    {
        // 共有フォルダでは少し遅れて見えることがあるので何度か探す（見つからなければいつもの確認に任せる）
        for (int i = 0; i < 10 && !token.IsCancellationRequested; i++)
        {
            try
            {
                var opt = _settings.Recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                var hit = Directory.EnumerateFiles(_folder, fileName, opt).FirstOrDefault(IsTarget);
                if (hit != null) { Enqueue(hit, false); return; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            try { await Task.Delay(1000, token); } catch (OperationCanceledException) { return; }
        }
    }

    public void Stop()
    {
        _cts?.Cancel();
        _nina?.Dispose();
        _nina = null;
        _watcher?.Dispose();
        _watcher = null;
        _cts = null;
        lock (_gate) { _seen.Clear(); _analyses.Clear(); }
    }

    public void Dispose() => Stop();

    public FrameAnalysis? ReferenceOf(string group)
    {
        lock (_gate) return _evaluator.ReferenceOf(group);
    }

    /// <summary>判定済みのフレームを基準にする。</summary>
    public bool SetReference(string path)
    {
        lock (_gate)
        {
            if (!_analyses.TryGetValue(path, out var a)) return false;
            _evaluator.SetReference(a);
            _referenceStretch = null;
        }
        // 解いていないフレームのアノテーションは基準の解から作るので、新しい基準がまだ解けていなければ解く
        if (_settings.SolveEnabled) SolveNow(path, force: false);
        return true;
    }

    /// <summary>表示用の画像を作る（履歴で選んだフレームの表示など）。元ファイルは読み取り専用。</summary>
    public DisplayImage? Render(string path)
    {
        try
        {
            if (CachedDisplay(path) is { } cached) return StretchDisplay(cached, null);
            return RenderDisplay(ImageLoader.Load(path).Image, null, path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            Message?.Invoke($"画像を表示できません: {Path.GetFileName(path)}（{e.Message}）");
            return null;
        }
    }

    /// <summary>
    /// 表示用の画像（デベイヤー後）を数枚だけ覚えておき、ストレッチを変えたときにファイルを読み直さずに描き直す。
    /// </summary>
    private readonly LinkedList<(string Path, ImageData Image)> _displayCache = new();
    private const int DisplayCacheSize = 3;

    private ImageData? CachedDisplay(string path)
    {
        lock (_displayCache)
            return _displayCache.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)).Image;
    }

    private void RememberDisplay(string path, ImageData img)
    {
        lock (_displayCache)
        {
            var old = _displayCache.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (old.Image != null) _displayCache.Remove(old);
            _displayCache.AddFirst((path, img));
            while (_displayCache.Count > DisplayCacheSize) _displayCache.RemoveLast();
        }
    }

    /// <summary>今の設定のストレッチで描き直す（プレビューのストレッチの操作から）。</summary>
    public DisplayImage? Restretch(string path) => Render(path);

    private DisplayImage RenderDisplay(ImageData img, StretchParams[]? fixedParams, string? path = null)
    {
        var disp = Debayer.ForDisplay(img);
        if (path != null) RememberDisplay(path, disp);
        return StretchDisplay(disp, fixedParams);
    }

    private DisplayImage StretchDisplay(ImageData disp, StretchParams[]? fixedParams)
    {
        var s = _settings.ToStretchSettings();
        var ps = fixedParams ?? Stretch.Resolve(disp, s);
        return new DisplayImage(disp.Width, disp.Height, disp.Channels, Stretch.ToDisplay8(disp, ps, s), ps);
    }

    private bool IsTarget(string path)
    {
        if (!_extensions.Contains(Path.GetExtension(path))) return false;
        // 退避フォルダ・キャッシュは対象外
        var rel = Path.GetRelativePath(_folder, path);
        return !rel.Split(Path.DirectorySeparatorChar).Any(p => p is "_rejected" or ".apc_cache");
    }

    private void Enqueue(string path, bool catchUp)
    {
        if (!IsTarget(path)) return;
        lock (_gate)
        {
            if (!_seen.Add(path)) return;
        }
        Interlocked.Increment(ref _pending);
        QueueLengthChanged?.Invoke(_pending);
        _queue.Writer.TryWrite((path, catchUp));
    }

    private IEnumerable<string> ListFiles()
        => FrameCatalog.EnumerateFiles(_folder, new CatalogOptions { Recursive = _settings.Recursive, Extensions = _extensions.ToArray() });

    private async Task InitialScanAsync(CancellationToken token)
    {
        try
        {
            var existing = ListFiles().ToList();
            if (_settings.ProcessExistingFiles && existing.Count > 0)
            {
                Message?.Invoke($"フォルダ内の {existing.Count} 枚を撮影時刻の順に判定します");
                var reader = new CaptureInfoReader(HeaderMap.LoadWithOverride(AppPaths.HeaderMapFile), _settings.FileNamePattern);
                var ordered = existing
                    .Select(p => { try { return (p, t: reader.ReadFromFile(p).ObservationTimeUtc); } catch (Exception) { return (p, t: File.GetLastWriteTimeUtc(p)); } })
                    .OrderBy(x => x.t).Select(x => x.p);
                foreach (var p in ordered) Enqueue(p, true);
            }
            else
            {
                lock (_gate) foreach (var p in existing) _seen.Add(p);
                if (existing.Count > 0) Message?.Invoke($"フォルダ内の既存の {existing.Count} 枚は判定せず、新しいフレームから判定します");
            }
            SetConnected(true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetConnected(false, e.Message);
        }
        await PollLoopAsync(token);
    }

    private async Task PollLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _settings.PollSeconds)), token);
                foreach (var p in ListFiles()) Enqueue(p, false);
                SetConnected(true);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                SetConnected(false, e.Message);
            }
        }
    }

    private void SetConnected(bool ok, string? detail = null)
    {
        if (_connected == ok) return;
        _connected = ok;
        ConnectionChanged?.Invoke(ok);
        Message?.Invoke(ok ? "撮影フォルダに再接続しました" : $"撮影フォルダに接続できません（{detail}）。復帰したら続きから処理します");
    }

    private async Task WorkerLoopAsync(CancellationToken token)
    {
        try
        {
            await foreach (var (path, catchUp) in _queue.Reader.ReadAllAsync(token))
            {
                try
                {
                    if (!await WaitForCompleteAsync(path, token)) continue;
                    ProcessOne(path, catchUp);
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    Message?.Invoke($"解析エラー {Path.GetFileName(path)}: {e.Message}");
                }
                finally
                {
                    Interlocked.Decrement(ref _pending);
                    QueueLengthChanged?.Invoke(Math.Max(0, _pending));
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ProcessOne(string path, bool catchUp)
    {
        // 前に解析したファイルで、変わっていなければ保存してある結果を使う（画像を読まない）。判定は今の基準でやり直す
        var a = _cache?.TryLoad(path);
        bool fromCache = a != null;
        LoadedImage? loaded = null;
        if (a == null)
        {
            loaded = ImageLoader.Load(path);
            a = _analyzer.Analyze(loaded);
            _cache?.Save(a);
        }
        if (a.Capture.ImageType is { } it && !it.Contains("LIGHT", StringComparison.OrdinalIgnoreCase))
        {
            Message?.Invoke($"ライトフレームではないので判定しません: {Path.GetFileName(path)}（{it}）");
            return;
        }

        EvaluationResult r;
        StretchParams[]? fixedStretch = null;
        lock (_gate)
        {
            _analyses[path] = a;
            r = _evaluator.Evaluate(a);
            if (r.IsReference) _referenceStretch = null;
            if (_settings.StretchSameAsReference) fixedStretch = _referenceStretch;
        }

        // N.I.N.A の情報（HFR・星数・ガイドの RMS と、露出中のディザー・子午線反転など）
        Dictionary<string, double?>? ninaMetrics = null;
        if (_nina != null && !catchUp)
        {
            // 保存の知らせより先にファイルが見えることがあるので少し待つ
            for (int i = 0; i < 6 && _ninaLog.ImageOf(path) == null && _nina.IsConnected; i++) Thread.Sleep(500);
            ninaMetrics = _ninaLog.MetricsFor(path, a.Capture.ObservationTimeUtc, a.Capture.ExposureSec ?? 0);
            var notes = _ninaLog.During(a.Capture.ObservationTimeUtc, a.Capture.ExposureSec ?? 0)
                                .Select(e => AstroPhotoChecker.Core.Nina.NinaEvents.Describe(e.Name)).Distinct().ToList();
            if (notes.Count > 0 && r.Level != CheckLevel.Normal)
                r = r with { Reasons = [.. r.Reasons, $"N.I.N.A：露出中に{string.Join("・", notes)}"] };
        }

        // 追いつき中は、まとめて処理するので表示用の画像は最後の 1 枚だけ作る（途中の画像は履歴で選べば作る）
        DisplayImage? display = null;
        if (!catchUp || Volatile.Read(ref _pending) <= 1)
            display = RenderDisplay((loaded ?? ImageLoader.Load(path)).Image, fixedStretch, path);
        if (r.IsReference && display != null) lock (_gate) _referenceStretch = display.Params;

        // 保存済みの解析を使ったフレームは、前に記録してあるので記録に足さない
        if (_journal != null && !fromCache)
        {
            try { _journal.Append(_journal.CreateRecord(a, r, extraMetrics: ninaMetrics)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Message?.Invoke($"記録を書き込めません: {e.Message}");
            }
        }
        lock (_gate) _evaluations[path] = r;
        FrameProcessed?.Invoke(new FrameResult(a, r, display, catchUp, ninaMetrics));

        // 前に解いてあれば、ASTAP を動かさずにその解を使う
        if (_settings.SolveEnabled && _cache?.TryLoadExtra<AstroPhotoChecker.Astrometry.SavedSolve>(path, "solve") is { } saved)
        {
            lock (_gate) _solvedPaths.Add(path);
            _framesSinceSolve = 0;
            FrameSolved?.Invoke(path, AstroPhotoChecker.Astrometry.SolveResult.FromSaved(saved));
            return;
        }
        MaybeSolve(path, a, r);
    }

    /// <summary>
    /// 基準フレームと N 枚ごとにプレートソルブする。判定を止めないよう裏で行い、ASTAP は一度に 1 つだけ動かす。
    /// 結果は記録に追記する（同じフレームの新しい行として）。
    /// </summary>
    private void MaybeSolve(string path, FrameAnalysis a, EvaluationResult r)
    {
        if (!_settings.SolveEnabled) return;
        _framesSinceSolve++;
        bool due = r.IsReference || (_settings.SolveEveryFrames > 0 && _framesSinceSolve >= _settings.SolveEveryFrames);
        if (!due) return;
        _framesSinceSolve = 0;
        StartSolve(path, a, r);
    }

    private readonly HashSet<string> _solvedPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>判定済みのフレームをいま解く（右クリックの「プレートソルブする」・基準の切り替え）。解けていれば force でない限り何もしない。</summary>
    public bool SolveNow(string path, bool force = true)
    {
        FrameAnalysis? a; EvaluationResult? r;
        lock (_gate)
        {
            if (!force && _solvedPaths.Contains(path)) return false;
            if (!_analyses.TryGetValue(path, out a)) return false;
            r = _evaluations.GetValueOrDefault(path);
        }
        if (r == null) return false;
        Message?.Invoke($"プレートソルブを始めます: {Path.GetFileName(path)}");
        return StartSolve(path, a, r);
    }

    private bool StartSolve(string path, FrameAnalysis a, EvaluationResult r)
    {
        var solver = new AstroPhotoChecker.Astrometry.AstapSolver { ExePath = _settings.AstapPath, SearchRadiusDeg = _settings.SolveRadiusDeg };
        if (!solver.IsAvailable)
        {
            Message?.Invoke($"ASTAP が見つからないのでプレートソルブしません: {_settings.AstapPath}");
            return false;
        }
        var token = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            try
            {
                var res = await solver.SolveAsync(path, a.Capture, token);
                if (res.Success)
                {
                    lock (_gate) _solvedPaths.Add(path);
                    if (res.ToSaved() is { } s) _cache?.SaveExtra(path, "solve", s);
                }
                if (_journal != null && res.Success)
                {
                    EvaluationResult ev;
                    lock (_gate) ev = _evaluations.GetValueOrDefault(path, r);
                    var catalog = AstroPhotoChecker.Astrometry.DeepSkyCatalog.Load(_settings.CatalogPath);
                    var objects = catalog == null ? null : AstroPhotoChecker.Astrometry.Annotator.ToRecords(AstroPhotoChecker.Astrometry.Annotator.Find(res.Wcs!, catalog));
                    try { _journal.Append(_journal.CreateRecord(a, ev, extraMetrics: res.ToMetrics(a.Capture), objects: objects)); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message?.Invoke($"記録を書き込めません: {e.Message}"); }
                }
                FrameSolved?.Invoke(path, res);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Message?.Invoke($"プレートソルブのエラー {Path.GetFileName(path)}: {e.Message}"); }
        }, token);
        return true;
    }

    /// <summary>書き込みが終わるまで待つ（サイズが2回続けて同じ、かつデータが最後まで揃っている）。最大5分。</summary>
    private static async Task<bool> WaitForCompleteAsync(string path, CancellationToken token)
    {
        long last = -1;
        for (int i = 0; i < 300; i++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!File.Exists(path)) return false;
                long len = new FileInfo(path).Length;
                if (len > 0 && len == last && ImageLoader.IsComplete(path)) return true;
                last = len;
            }
            catch (IOException) { }
            await Task.Delay(1000, token);
        }
        return false;
    }
}
