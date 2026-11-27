using System.IO;
using System.Windows.Threading;
using NAudio.Wave;

namespace AstroPhotoChecker.App.Services;

/// <summary>
/// 警告音の再生。開始後は確認(Stop)されるまで一定間隔で繰り返す（TimelapseChecker の AlarmPlayer を元にした）。
/// Windowsのサウンド設定（「無音」等）に左右されないよう、既定音はアプリ内で生成した警告トーンを再生する。
/// 音を出すデバイスと音量を選べる（配信に警告音を乗せない・この PC のスピーカーだけで鳴らす、など）。
/// 再生には NAudio（WinMM の WaveOut）を使う。ファイルは wav/mp3 など（Media Foundation で読める形式）。
/// </summary>
public sealed class AlarmPlayer : IDisposable
{
    private readonly DispatcherTimer timer = new();
    private readonly byte[] defaultTone = CreateToneWav();
    private WaveOutEvent? output;
    private WaveStream? reader;
    private string soundFile = "";
    private string deviceName = "";
    private float volume = 1f;

    public bool IsRunning { get; private set; }

    /// <summary>直近の再生エラー（ファイルを開けない等）。UI表示用。</summary>
    public event Action<string>? Error;

    public AlarmPlayer()
    {
        timer.Tick += (_, _) => PlayOnce();
    }

    /// <summary>音を出すデバイスの一覧（WinMM の出力デバイス名。先頭は既定のデバイス）。</summary>
    public static IReadOnlyList<string> Devices()
    {
        var list = new List<string>();
        try
        {
            for (int i = 0; i < WaveOut.DeviceCount; i++) list.Add(WaveOut.GetCapabilities(i).ProductName);
        }
        catch (Exception) { }
        return list;
    }

    /// <param name="device">デバイス名（空なら既定のデバイス）。名前の前方一致で探す（WinMM の名前は 31 文字で切れるため）。</param>
    /// <param name="vol">音量（0〜1）。</param>
    public void Configure(string device, double vol)
    {
        deviceName = device ?? "";
        volume = (float)Math.Clamp(vol, 0, 1);
    }

    public void Start(string soundFilePath, int repeatSeconds)
    {
        soundFile = soundFilePath;
        timer.Interval = TimeSpan.FromSeconds(Math.Max(1, repeatSeconds));
        IsRunning = true;
        PlayOnce();
        timer.Start();
    }

    public void Stop()
    {
        timer.Stop();
        IsRunning = false;
        StopOutput();
    }

    public void SetSoundFile(string path) => soundFile = path;

    public void PlayOnce()
    {
        StopOutput();
        WaveStream? src = null;
        if (!string.IsNullOrWhiteSpace(soundFile))
        {
            if (File.Exists(soundFile))
            {
                try { src = new AudioFileReader(soundFile); }
                catch (Exception ex) { Error?.Invoke($"警告音ファイルを再生できません: {ex.Message}（標準の警告音を使用します）"); }
            }
            else Error?.Invoke($"警告音ファイルが見つかりません: {soundFile}（標準の警告音を使用します）");
        }
        src ??= new WaveFileReader(new MemoryStream(defaultTone));

        try
        {
            reader = src;
            output = new WaveOutEvent { DeviceNumber = DeviceNumber(), Volume = volume };
            output.Init(reader);
            output.Play();
        }
        catch (Exception ex)
        {
            Error?.Invoke($"警告音を再生できません（{ex.Message}）");
            StopOutput();
            System.Media.SystemSounds.Beep.Play();
        }
    }

    private int DeviceNumber()
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return -1;   // 既定のデバイス
        var devices = Devices();
        for (int i = 0; i < devices.Count; i++)
            if (deviceName.StartsWith(devices[i], StringComparison.OrdinalIgnoreCase) || devices[i].StartsWith(deviceName, StringComparison.OrdinalIgnoreCase))
                return i;
        Error?.Invoke($"警告音のデバイスが見つかりません: {deviceName}（既定のデバイスで鳴らします）");
        return -1;
    }

    private void StopOutput()
    {
        try { output?.Stop(); } catch (Exception) { }
        output?.Dispose();
        output = null;
        reader?.Dispose();
        reader = null;
    }

    public void Dispose() => Stop();

    /// <summary>2音を交互に鳴らす約1.8秒の警告トーン(16bit/44.1kHz/モノラルPCM)を生成する。</summary>
    private static byte[] CreateToneWav()
    {
        const int sampleRate = 44100;
        const double toneSec = 0.22;
        const double gapSec = 0.06;
        double[] freqs = { 988, 740, 988, 740, 988, 740 };

        var samples = new List<short>();
        foreach (double f in freqs)
        {
            int n = (int)(sampleRate * toneSec);
            for (int i = 0; i < n; i++)
            {
                // クリックノイズを避けるため、両端を短くフェードさせる
                double env = Math.Min(1.0, Math.Min(i, n - i) / (sampleRate * 0.01));
                double v = Math.Sin(2 * Math.PI * f * i / sampleRate) * 0.8 * env;
                samples.Add((short)(v * short.MaxValue));
            }
            samples.AddRange(new short[(int)(sampleRate * gapSec)]);
        }

        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataLen = samples.Count * 2;
        w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36 + dataLen);
        w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16);
        w.Write((short)1);          // PCM
        w.Write((short)1);          // mono
        w.Write(sampleRate);
        w.Write(sampleRate * 2);    // byte rate
        w.Write((short)2);          // block align
        w.Write((short)16);         // bits
        w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
        w.Write(dataLen);
        foreach (short s in samples) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }
}
