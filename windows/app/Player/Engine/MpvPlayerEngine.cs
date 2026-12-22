using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StreamHub.Windows.Core.Diagnostics;
using StreamHub.Windows.Player.MpvNative;

namespace StreamHub.Windows.Player.Engine;

public sealed record PlayerTelemetry(
    double PositionSec,
    double DurationSec,
    double CacheDurationSec,
    double DownloadSpeedBytesPerSec,
    bool IsPaused,
    bool IsBuffering);

public sealed record MpvTrackItem(
    string Id,
    string Type,
    string Label,
    string Language,
    bool IsSelected,
    bool IsExternal);

public sealed record MpvStatsSnapshot(
    string VideoCodec,
    string HwDecMode,
    string Resolution,
    double Fps,
    long DroppedFrames,
    string AudioCodec,
    double CacheSeconds,
    double SpeedBytesPerSec);

/// <summary>
/// High-performance native libmpv GPU video player engine for Windows.
/// Enforces StreamHub invariants:
/// - Direct3D11 hardware acceleration (NVDEC / QuickSync / D3D11VA)
/// - 256 MB strict demuxer forward ceiling + 16 MB back-buffer
/// - Instant HTTP range reconnect healing + full ASS/SSA libass typography + live wid handoff
/// </summary>
public sealed class MpvPlayerEngine : IDisposable
{
    private const long HardBufferCeilingBytes = 256L * 1024L * 1024L;
    private const long BackBufferCeilingBytes = 16L * 1024L * 1024L;

    private readonly object _handleLock = new();
    private readonly Dictionary<string, string> _propCache = new(StringComparer.Ordinal);
    private IntPtr _mpvHandle = IntPtr.Zero;
    private CancellationTokenSource? _eventLoopCts;
    private Task? _eventLoopTask;
    private volatile bool _disposed;
    private volatile bool _ignorePosUntilFileLoaded;

    public bool IsNativeAvailable { get; private set; }
    public string InitializationError { get; private set; } = string.Empty;

    private double _positionSec;
    private double _durationSec;
    private double _cacheDurationSec;
    private long _downloadSpeedBytesPerSec;
    private double _nativeVideoAspect = 16.0 / 9.0;
    private volatile bool _isPaused;
    private volatile bool _isMuted;
    private volatile bool _isBuffering;
    private double _currentSpeed = 1.0;
    private int _currentVolume = 100;

    public double PositionSec { get => Volatile.Read(ref _positionSec); private set => Volatile.Write(ref _positionSec, value); }
    public double DurationSec { get => Volatile.Read(ref _durationSec); private set => Volatile.Write(ref _durationSec, value); }
    public double CacheDurationSec { get => Volatile.Read(ref _cacheDurationSec); private set => Volatile.Write(ref _cacheDurationSec, value); }
    public double DownloadSpeedBytesPerSec { get => Interlocked.Read(ref _downloadSpeedBytesPerSec); private set => Interlocked.Exchange(ref _downloadSpeedBytesPerSec, (long)value); }
    public bool IsPaused { get => _isPaused; private set => _isPaused = value; }
    public bool IsMuted { get => _isMuted; private set => _isMuted = value; }
    public bool IsBuffering { get => _isBuffering; private set => _isBuffering = value; }
    public double CurrentSpeed { get => Volatile.Read(ref _currentSpeed); private set => Volatile.Write(ref _currentSpeed, value); }
    public int CurrentVolume { get => Volatile.Read(ref _currentVolume); private set => Volatile.Write(ref _currentVolume, value); }

    public event Action<PlayerTelemetry>? TelemetryUpdated;
    public event Action? FileLoaded;
    public event Action? EndReached;
    public event Action<int, string>? PlaybackError;
    public event Action? TrackListChanged;

    public bool Initialize(nint targetWindowHandle, bool hardwareDecode = true)
    {
        lock (_handleLock)
        {
            if (_disposed) return false;
            if (_mpvHandle != IntPtr.Zero)
            {
                AttachWindow(targetWindowHandle);
                SetHardwareDecode(hardwareDecode);
                return true;
            }

            var dllPath = Path.Combine(AppContext.BaseDirectory, "libmpv-2.dll");
            if (!File.Exists(dllPath))
            {
                InitializationError = "libmpv-2.dll not found next to StreamHub.exe. Run windows/scripts/fetch-libmpv.ps1 to install native engine.";
                SecureLogger.Warn("MpvEngine", InitializationError);
                return false;
            }

            try
            {
                _mpvHandle = LibMpvInterop.mpv_create();
                if (_mpvHandle == IntPtr.Zero)
                {
                    InitializationError = "mpv_create() returned null context.";
                    return false;
                }

                long wid = targetWindowHandle;
                if (wid != 0)
                {
                    LibMpvInterop.mpv_set_option(_mpvHandle, "wid", MpvFormat.Int64, ref wid);
                }

                var shaderCacheDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "StreamHub",
                    "ShaderCache");
                Directory.CreateDirectory(shaderCacheDir);

                LibMpvInterop.mpv_set_option_string(_mpvHandle, "vo", "gpu-next");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "gpu-api", "d3d11");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "gpu-shader-cache-dir", shaderCacheDir);
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "hwdec", hardwareDecode ? "auto-safe" : "no");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "keep-open", "yes");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "idle", "yes");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "osc", "no");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "input-default-bindings", "no");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "cache", "yes");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "cache-on-disk", "no");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "demuxer-max-bytes", HardBufferCeilingBytes.ToString());
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "demuxer-max-back-bytes", BackBufferCeilingBytes.ToString());
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "demuxer-seekable-cache", "yes");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "demuxer-readahead-secs", "900");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "stream-buffer-size", "524288");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "demuxer-lavf-probesize", "65536");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "demuxer-lavf-analyzeduration", "0.1");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "demuxer-mkv-probe-start-time", "no");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "demuxer-mkv-probe-video-duration", "no");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "embeddedfonts", "yes");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "sid", "auto");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "cache-pause-initial", "no");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "cache-pause-wait", "0.15");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "cache-secs", "0.25");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "network-timeout", "10");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "tls-verify", "yes");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "stream-lavf-o", "reconnect=1,reconnect_streamed=1,reconnect_delay_max=1,tcp_nodelay=1");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "sub-auto", "fuzzy");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "volume-max", "200");
                LibMpvInterop.mpv_set_option_string(_mpvHandle, "background-color", "#05060A");

                var initErr = LibMpvInterop.mpv_initialize(_mpvHandle);
                if (initErr < 0)
                {
                    InitializationError = $"mpv_initialize failed ({initErr}).";
                    CleanupPartialHandle();
                    return false;
                }

                ObserveProperties();
                StartEventLoop();
                IsNativeAvailable = true;
                return true;
            }
            catch (Exception ex)
            {
                InitializationError = ex.Message;
                CleanupPartialHandle();
                SecureLogger.Error("MpvEngine", "Failed to initialize libmpv", ex);
                return false;
            }
        }
    }

    private void CleanupPartialHandle()
    {
        lock (_handleLock)
        {
            if (_mpvHandle != IntPtr.Zero)
            {
                try { LibMpvInterop.mpv_terminate_destroy(_mpvHandle); } catch { }
                _mpvHandle = IntPtr.Zero;
            }
            IsNativeAvailable = false;
        }
    }

    public void AttachWindow(nint targetWindowHandle)
    {
        if (targetWindowHandle == 0) return;
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            long wid = targetWindowHandle;
            LibMpvInterop.mpv_set_property(_mpvHandle, "wid", MpvFormat.Int64, ref wid);
        }
    }

    public void DetachWindow()
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            long zeroWid = 0;
            LibMpvInterop.mpv_set_property(_mpvHandle, "wid", MpvFormat.Int64, ref zeroWid);
        }
    }

    public void StopAndDetach()
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            LibMpvInterop.ExecuteCommand(_mpvHandle, "stop");
            PositionSec = 0;
            DurationSec = 0;
            long zeroWid = 0;
            LibMpvInterop.mpv_set_property(_mpvHandle, "wid", MpvFormat.Int64, ref zeroWid);
        }
    }

    public void LoadStream(string streamUrl, double startAtSeconds = 0, string? audioLangPref = null, string? subLangPref = null)
    {
        if (string.IsNullOrWhiteSpace(streamUrl)) return;
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;

            _ignorePosUntilFileLoaded = true;
            PositionSec = 0;
            DurationSec = 0;
            CacheDurationSec = 0;
            DownloadSpeedBytesPerSec = 0;
            Volatile.Write(ref _nativeVideoAspect, 16.0 / 9.0);
            IsBuffering = true;

            SetPreferredTrackLanguagesCore(audioLangPref, subLangPref);
            SetPropCachedCore("mute", IsMuted ? "yes" : "no");
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "start",
                startAtSeconds > 1.0 ? $"+{startAtSeconds.ToString("F1", CultureInfo.InvariantCulture)}" : "none");
            LibMpvInterop.ExecuteCommand(_mpvHandle, "loadfile", streamUrl, "replace");
            IsPaused = false;
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "pause", "no");
        }
    }

    public void SetPreferredTrackLanguages(string? audioLangPref, string? subLangPref)
    {
        lock (_handleLock)
        {
            SetPreferredTrackLanguagesCore(audioLangPref, subLangPref);
        }
    }

    private void SetPreferredTrackLanguagesCore(string? audioLangPref, string? subLangPref)
    {
        if (_disposed || _mpvHandle == IntPtr.Zero) return;
        var aList = BuildLangPriority(audioLangPref);
        SetPropCachedCore("alang", aList);

        var subClean = (subLangPref ?? string.Empty).Trim();
        if (subClean.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            subClean.Equals("off", StringComparison.OrdinalIgnoreCase))
        {
            SetPropCachedCore("slang", string.Empty);
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "sid", "no");
        }
        else
        {
            SetPropCachedCore("slang", BuildLangPriority(subClean));
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "sid", "auto");
        }
    }

    private static string BuildLangPriority(string? lang)
    {
        var clean = (lang ?? string.Empty).Trim().ToLowerInvariant();
        return clean switch
        {
            "" or "auto" => "",
            "en" or "eng" or "english" => "en,eng",
            "ja" or "jpn" or "japanese" => "ja,jpn",
            "hi" or "hin" or "hindi" => "hi,hin",
            "es" or "spa" or "spanish" => "es,spa",
            "fr" or "fre" or "fra" or "french" => "fr,fra,fre",
            "de" or "ger" or "deu" or "german" => "de,deu,ger",
            "ko" or "kor" or "korean" => "ko,kor",
            "zh" or "chi" or "zho" or "chinese" => "zh,zho,chi",
            "bn" or "ben" or "bengali" => "bn,ben",
            "te" or "tel" or "telugu" => "te,tel",
            "ta" or "tam" or "tamil" => "ta,tam",
            "ml" or "mal" or "malayalam" => "ml,mal",
            "kn" or "kan" or "kannada" => "kn,kan",
            "mr" or "mar" or "marathi" => "mr,mar",
            "it" or "ita" or "italian" => "it,ita",
            "pt" or "por" or "portuguese" => "pt,por",
            "ru" or "rus" or "russian" => "ru,rus",
            "ar" or "ara" or "arabic" => "ar,ara",
            "id" or "ind" or "indonesian" => "id,ind",
            _ => clean
        };
    }

    private void SetPropCached(string name, string value)
    {
        lock (_handleLock) { SetPropCachedCore(name, value); }
    }

    private void SetPropCachedCore(string name, string value)
    {
        if (_disposed || _mpvHandle == IntPtr.Zero) return;
        lock (_propCache)
        {
            if (_propCache.TryGetValue(name, out var cur) && string.Equals(cur, value, StringComparison.Ordinal))
                return;
            _propCache[name] = value;
        }
        LibMpvInterop.mpv_set_property_string(_mpvHandle, name, value);
    }

    public void SetPaused(bool paused)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            IsPaused = paused;
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "pause", paused ? "yes" : "no");
        }
    }

    public void TogglePause() => SetPaused(!IsPaused);

    public void SeekRelative(double deltaSeconds)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            LibMpvInterop.ExecuteCommand(_mpvHandle, "seek", deltaSeconds.ToString("F1", CultureInfo.InvariantCulture), "relative");
        }
    }

    public void SeekAbsolute(double targetSeconds)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            LibMpvInterop.ExecuteCommand(_mpvHandle, "seek", Math.Max(0, targetSeconds).ToString("F1", CultureInfo.InvariantCulture), "absolute");
        }
    }

    public void SetVolume(int volumePercent)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            CurrentVolume = Math.Clamp(volumePercent, 0, 200);
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "volume", CurrentVolume.ToString());
        }
    }

    public void SetMute(bool muted)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            IsMuted = muted;
            SetPropCachedCore("mute", muted ? "yes" : "no");
        }
    }

    public void SetSpeed(double speed)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            CurrentSpeed = Math.Clamp(speed, 0.25, 4.0);
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "speed", CurrentSpeed.ToString("F2", CultureInfo.InvariantCulture));
        }
    }

    public void StepFrame(bool forward = true)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            LibMpvInterop.ExecuteCommand(_mpvHandle, forward ? "frame-step" : "frame-back-step");
        }
    }

    public void SetAudioTrack(string trackId)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "aid", trackId);
        }
    }

    public void AddExternalAudio(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            LibMpvInterop.ExecuteCommand(_mpvHandle, "audio-add", filePath, "select");
        }
    }

    public void SetAudioDelayMs(int delayMs)
    {
        var sec = (Math.Clamp(delayMs, -5000, 5000) / 1000.0).ToString("F3", CultureInfo.InvariantCulture);
        SetPropCached("audio-delay", sec);
    }

    public void SetAudioProfile(string profile, bool normalizeVolume)
    {
        var norm = normalizeVolume ? ",dynaudnorm=f=150:g=15" : string.Empty;
        var filter = (profile?.ToUpperInvariant()) switch
        {
            "CLEAR VOICE" or "CLEAR_DIALOGUE" => $"lavfi=[equalizer=f=1200:t=q:w=1.5:g=4,equalizer=f=3000:t=q:w=1.5:g=5{norm}]",
            "NIGHT" or "NIGHT_CINEMA" => $"lavfi=[acompressor=threshold=-20dB:ratio=4:attack=20:release=250{norm}]",
            _ => normalizeVolume ? "lavfi=[dynaudnorm=f=150:g=15]" : ""
        };
        SetPropCached("af", filter);
    }

    public void SetSubtitleTrack(string trackId)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "sid", trackId);
        }
    }

    public void AddExternalSubtitle(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            LibMpvInterop.ExecuteCommand(_mpvHandle, "sub-add", filePath, "select");
        }
    }

    public void RemoveTrack(string trackId)
    {
        if (string.IsNullOrWhiteSpace(trackId)) return;
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            LibMpvInterop.ExecuteCommand(_mpvHandle, "sub-remove", trackId);
        }
    }

    public void SetSubtitleDelayMs(int delayMs)
    {
        var sec = (Math.Clamp(delayMs, -5000, 5000) / 1000.0).ToString("F3", CultureInfo.InvariantCulture);
        SetPropCached("sub-delay", sec);
    }

    public void ApplySubtitleStyle(int fontSize, bool bold, bool italic, string align, string colorHex, int bgOpacityPct, int bottomPos, bool forceCleanStyle = false)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            SetPropCachedCore("sub-use-margins", "yes");
            SetPropCachedCore("sub-align-y", "bottom");
            SetPropCachedCore("sub-ass-override", forceCleanStyle ? "force" : "scale");
            SetPropCachedCore("sub-font-size", Math.Clamp(fontSize, 18, 96).ToString());
            SetPropCachedCore("sub-bold", bold ? "yes" : "no");
            SetPropCachedCore("sub-italic", italic ? "yes" : "no");
            var alignX = align?.ToLowerInvariant() switch { "left" => "left", "right" => "right", _ => "center" };
            SetPropCachedCore("sub-align-x", alignX);
            SetPropCachedCore("sub-color", string.IsNullOrWhiteSpace(colorHex) ? "#FFFFFF" : colorHex);
            var alpha = Math.Clamp((int)Math.Round(bgOpacityPct / 100.0 * 255), 0, 220);
            SetPropCachedCore("sub-back-color", $"#{alpha:X2}000000");
            SetPropCachedCore("sub-pos", Math.Clamp(bottomPos, 40, 100).ToString());
        }
    }

    public void SetAspectRatio(string presetId, string? customRatio = null)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            var p = presetId.ToUpperInvariant();
            if (p == "FILL")
            {
                LibMpvInterop.mpv_set_property_string(_mpvHandle, "keepaspect", "yes");
                LibMpvInterop.mpv_set_property_string(_mpvHandle, "panscan", "1.0");
                LibMpvInterop.mpv_set_property_string(_mpvHandle, "video-aspect-override", "-1");
                return;
            }
            if (p == "STRETCH")
            {
                LibMpvInterop.mpv_set_property_string(_mpvHandle, "panscan", "0.0");
                LibMpvInterop.mpv_set_property_string(_mpvHandle, "keepaspect", "no");
                LibMpvInterop.mpv_set_property_string(_mpvHandle, "video-aspect-override", "-1");
                return;
            }
            if (p is "DEFAULT" or "FIT")
            {
                LibMpvInterop.mpv_set_property_string(_mpvHandle, "panscan", "0.0");
                LibMpvInterop.mpv_set_property_string(_mpvHandle, "keepaspect", "yes");
                LibMpvInterop.mpv_set_property_string(_mpvHandle, "video-aspect-override", "-1");
                return;
            }

            // Fixed target ratio: keepaspect=yes honors video-aspect-override cleanly with native letterbox/pillarbox parity
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "panscan", "0.0");
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "keepaspect", "yes");
            var val = p switch
            {
                "4_3" => "4:3",
                "16_9" => "16:9",
                "16_10" => "16:10",
                "21_9" => "21:9",
                "32_9" => "32:9",
                "1_1" => "1:1",
                "2.35_1" => "2.35:1",
                "2.39_1" => "2.39:1",
                "CUSTOM" when !string.IsNullOrWhiteSpace(customRatio) => customRatio,
                _ => "-1"
            };
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "video-aspect-override", val);
        }
    }

    public double GetNativeVideoAspect()
    {
        var ar = Volatile.Read(ref _nativeVideoAspect);
        return ar > 0.2 && ar < 5.0 ? ar : 16.0 / 9.0;
    }

    public void SetVideoZoom(double zoomScale)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            // mpv video-zoom is log2 scale (0 = 100%, 1 = 200%, 1.58 = 300%)
            var clamped = Math.Clamp(zoomScale, 1.0, 3.0);
            var log2 = Math.Log2(clamped);
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "video-zoom", log2.ToString("F3", CultureInfo.InvariantCulture));
            if (clamped <= 1.01) SetVideoPan(0, 0);
        }
    }

    public void SetVideoPan(double panX, double panY)
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return;
            var px = Math.Clamp(panX, -0.45, 0.45);
            var py = Math.Clamp(panY, -0.45, 0.45);
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "video-pan-x", px.ToString("F3", CultureInfo.InvariantCulture));
            LibMpvInterop.mpv_set_property_string(_mpvHandle, "video-pan-y", py.ToString("F3", CultureInfo.InvariantCulture));
        }
    }

    public string? CaptureScreenshot()
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return null;
            try
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "StreamHub");
                Directory.CreateDirectory(dir);
                var filePath = Path.Combine(dir, $"StreamHub_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                LibMpvInterop.ExecuteCommand(_mpvHandle, "screenshot-to-file", filePath, "subtitles");
                return filePath;
            }
            catch (Exception ex)
            {
                SecureLogger.Warn("MpvEngine", $"Screenshot failed: {ex.Message}");
                return null;
            }
        }
    }

    public void SetHardwareDecode(bool enabled)
    {
        SetPropCached("hwdec", enabled ? "auto-safe" : "no");
    }

    public void SetAmbientBackgroundColor(string hexColor)
    {
        if (string.IsNullOrWhiteSpace(hexColor)) return;
        SetPropCached("background-color", hexColor);
    }

    public List<MpvTrackItem> GetParsedTracks()
    {
        var list = new List<MpvTrackItem>();
        try
        {
            using var doc = JsonDocument.Parse(GetRawTrackListJson());
            int audioOrd = 0, subOrd = 0;
            foreach (var tr in doc.RootElement.EnumerateArray())
            {
                var type = tr.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                if (type is not ("audio" or "sub")) continue;
                int ord = type == "audio" ? ++audioOrd : ++subOrd;
                var id = tr.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.TryGetInt32(out var idVal)
                    ? idVal.ToString(CultureInfo.InvariantCulture)
                    : (tr.TryGetProperty("id", out var iStr) ? iStr.ToString() : "0");
                var lang = tr.TryGetProperty("lang", out var l) ? l.GetString() ?? "" : "";
                var title = tr.TryGetProperty("title", out var ti) ? ti.GetString() ?? "" : "";
                var codec = tr.TryGetProperty("codec", out var co) ? co.GetString() ?? "" : "";
                int ch = tr.TryGetProperty("demux-channel-count", out var chProp) && chProp.ValueKind == JsonValueKind.Number && chProp.TryGetInt32(out var chVal)
                    ? chVal : 0;
                bool forced = tr.TryGetProperty("forced", out var fp) && fp.ValueKind == JsonValueKind.True;
                var selected = tr.TryGetProperty("selected", out var sel) && sel.ValueKind == JsonValueKind.True;
                var external = tr.TryGetProperty("external", out var ext) && ext.ValueKind == JsonValueKind.True;

                var langName = ExpandLanguageName(lang);
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(langName)) parts.Add(langName);
                if (!string.IsNullOrWhiteSpace(title) && !title.Equals(langName, StringComparison.OrdinalIgnoreCase)) parts.Add(title);
                if (!string.IsNullOrWhiteSpace(codec)) parts.Add(codec.ToUpperInvariant());
                if (ch >= 6) parts.Add(ch == 8 ? "7.1ch" : "5.1ch");
                else if (ch == 2) parts.Add("Stereo");
                if (forced) parts.Add("Forced");

                var label = parts.Count > 0 ? string.Join(" · ", parts) : (type == "audio" ? $"Audio Track {ord}" : $"Subtitle Track {ord}");
                list.Add(new MpvTrackItem(id, type, label, langName, selected, external));
            }
        }
        catch { }
        return list;
    }

    private static string ExpandLanguageName(string code) => code.Trim().ToLowerInvariant() switch
    {
        "en" or "eng" => "English",
        "hi" or "hin" => "Hindi",
        "ja" or "jpn" => "Japanese",
        "te" or "tel" => "Telugu",
        "ta" or "tam" => "Tamil",
        "ml" or "mal" => "Malayalam",
        "kn" or "kan" => "Kannada",
        "bn" or "ben" => "Bengali",
        "mr" or "mar" => "Marathi",
        "ko" or "kor" => "Korean",
        "zh" or "chi" or "zho" => "Chinese",
        "es" or "spa" => "Spanish",
        "fr" or "fre" or "fra" => "French",
        "de" or "ger" or "deu" => "German",
        "it" or "ita" => "Italian",
        "pt" or "por" => "Portuguese",
        "ru" or "rus" => "Russian",
        "ar" or "ara" => "Arabic",
        "id" or "ind" => "Indonesian",
        "und" or "" => "",
        var other => other.ToUpperInvariant()
    };

    public MpvStatsSnapshot GetStatsSnapshot()
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero)
                return new MpvStatsSnapshot("—", "—", "—", 0, 0, "—", CacheDurationSec, DownloadSpeedBytesPerSec);

            var vcodec = GetPropStrLocked("video-codec");
            var hwdec = GetPropStrLocked("hwdec-current");
            var w = GetPropStrLocked("width");
            var h = GetPropStrLocked("height");
            var res = (!string.IsNullOrEmpty(w) && !string.IsNullOrEmpty(h)) ? $"{w}x{h}" : "—";
            _ = double.TryParse(GetPropStrLocked("estimated-vf-fps"), NumberStyles.Float, CultureInfo.InvariantCulture, out var fps);
            _ = long.TryParse(GetPropStrLocked("frame-drop-count"), out var drops);
            var acodec = GetPropStrLocked("audio-codec-name");
            return new MpvStatsSnapshot(
                string.IsNullOrWhiteSpace(vcodec) ? "HEVC" : vcodec.ToUpperInvariant(),
                string.IsNullOrWhiteSpace(hwdec) ? "Software" : hwdec,
                res, fps, drops,
                string.IsNullOrWhiteSpace(acodec) ? "AAC" : acodec.ToUpperInvariant(),
                CacheDurationSec,
                DownloadSpeedBytesPerSec);
        }
    }

    private string GetPropStrLocked(string name)
    {
        if (_disposed || _mpvHandle == IntPtr.Zero) return string.Empty;
        return LibMpvInterop.ReadUtf8AndFree(LibMpvInterop.mpv_get_property_string(_mpvHandle, name));
    }

    public string GetRawTrackListJson()
    {
        lock (_handleLock)
        {
            if (_disposed || _mpvHandle == IntPtr.Zero) return "[]";
            return LibMpvInterop.ReadUtf8AndFree(LibMpvInterop.mpv_get_property_string(_mpvHandle, "track-list"));
        }
    }

    private void ObserveProperties()
    {
        LibMpvInterop.mpv_observe_property(_mpvHandle, 1, "time-pos", MpvFormat.Double);
        LibMpvInterop.mpv_observe_property(_mpvHandle, 2, "duration", MpvFormat.Double);
        LibMpvInterop.mpv_observe_property(_mpvHandle, 3, "demuxer-cache-duration", MpvFormat.Double);
        LibMpvInterop.mpv_observe_property(_mpvHandle, 4, "cache-speed", MpvFormat.Int64);
        LibMpvInterop.mpv_observe_property(_mpvHandle, 5, "paused-for-cache", MpvFormat.Flag);
        LibMpvInterop.mpv_observe_property(_mpvHandle, 6, "pause", MpvFormat.Flag);
        LibMpvInterop.mpv_observe_property(_mpvHandle, 7, "mute", MpvFormat.Flag);
        LibMpvInterop.mpv_observe_property(_mpvHandle, 8, "track-list", MpvFormat.None);
        LibMpvInterop.mpv_observe_property(_mpvHandle, 9, "video-params/aspect", MpvFormat.Double);
    }

    private void StartEventLoop()
    {
        _eventLoopCts = new CancellationTokenSource();
        var token = _eventLoopCts.Token;

        _eventLoopTask = Task.Factory.StartNew(() =>
        {
            while (!token.IsCancellationRequested && !_disposed)
            {
                IntPtr handle = _mpvHandle;
                if (handle == IntPtr.Zero) break;
                try
                {
                    var evPtr = LibMpvInterop.mpv_wait_event(handle, 0.25);
                    if (evPtr == IntPtr.Zero || _disposed) continue;

                    var ev = Marshal.PtrToStructure<MpvEvent>(evPtr);
                    if (ev.EventId == MpvEventId.Shutdown) break;

                    if (ev.EventId == MpvEventId.FileLoaded)
                    {
                        _ignorePosUntilFileLoaded = false;
                        IsBuffering = false;
                        FileLoaded?.Invoke();
                    }
                    else if (ev.EventId == MpvEventId.EndFile) HandleEndFile(ev.Data);
                    else if (ev.EventId == MpvEventId.PropertyChange && ev.Data != IntPtr.Zero)
                        HandlePropertyChange(ev.Data);
                }
                catch (Exception ex)
                {
                    SecureLogger.Warn("MpvEngine", $"Event loop iteration error: {ex.Message}");
                }
            }
        }, token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private void HandleEndFile(IntPtr dataPtr)
    {
        if (dataPtr == IntPtr.Zero) return;
        var endEv = Marshal.PtrToStructure<MpvEventEndFile>(dataPtr);
        if (endEv.Reason == (int)MpvEndFileReason.Eof)
        {
            _ignorePosUntilFileLoaded = false;
            IsBuffering = false;
            EndReached?.Invoke();
        }
        else if (endEv.Reason == (int)MpvEndFileReason.Error)
        {
            _ignorePosUntilFileLoaded = false;
            IsBuffering = false;
            var errMsg = Marshal.PtrToStringUTF8(LibMpvInterop.mpv_error_string(endEv.Error)) ?? $"mpv error {endEv.Error}";
            SecureLogger.Warn("MpvEngine", $"EndFile error ({endEv.Error}): {errMsg}");
            PlaybackError?.Invoke(endEv.Error, errMsg);
        }
    }

    private void HandlePropertyChange(IntPtr propPtr)
    {
        var prop = Marshal.PtrToStructure<MpvEventProperty>(propPtr);
        var name = Marshal.PtrToStringUTF8(prop.Name) ?? string.Empty;

        switch (name)
        {
            case "time-pos" when prop.Format == MpvFormat.Double && prop.Data != IntPtr.Zero:
                if (_ignorePosUntilFileLoaded) return;
                PositionSec = Marshal.PtrToStructure<double>(prop.Data);
                break;
            case "duration" when prop.Format == MpvFormat.Double && prop.Data != IntPtr.Zero:
                if (_ignorePosUntilFileLoaded) return;
                DurationSec = Marshal.PtrToStructure<double>(prop.Data);
                break;
            case "demuxer-cache-duration" when prop.Format == MpvFormat.Double && prop.Data != IntPtr.Zero:
                CacheDurationSec = Marshal.PtrToStructure<double>(prop.Data);
                break;
            case "cache-speed" when prop.Format == MpvFormat.Int64 && prop.Data != IntPtr.Zero:
                DownloadSpeedBytesPerSec = Marshal.ReadInt64(prop.Data);
                break;
            case "paused-for-cache" when prop.Format == MpvFormat.Flag && prop.Data != IntPtr.Zero:
                IsBuffering = Marshal.ReadInt32(prop.Data) != 0;
                break;
            case "pause" when prop.Format == MpvFormat.Flag && prop.Data != IntPtr.Zero:
                IsPaused = Marshal.ReadInt32(prop.Data) != 0;
                break;
            case "mute" when prop.Format == MpvFormat.Flag && prop.Data != IntPtr.Zero:
                IsMuted = Marshal.ReadInt32(prop.Data) != 0;
                break;
            case "video-params/aspect" when prop.Format == MpvFormat.Double && prop.Data != IntPtr.Zero:
                var ar = Marshal.PtrToStructure<double>(prop.Data);
                if (ar > 0.2 && ar < 5.0) Volatile.Write(ref _nativeVideoAspect, ar);
                TrackListChanged?.Invoke();
                return;
            case "track-list":
                TrackListChanged?.Invoke();
                return;
        }

        TelemetryUpdated?.Invoke(new PlayerTelemetry(
            PositionSec, DurationSec, CacheDurationSec, DownloadSpeedBytesPerSec, IsPaused, IsBuffering));
    }

    public void Dispose()
    {
        IntPtr handleToDestroy;
        Task? loopTask;
        CancellationTokenSource? loopCts;
        lock (_handleLock)
        {
            if (_disposed) return;
            _disposed = true;
            loopCts = _eventLoopCts;
            _eventLoopCts = null;
            handleToDestroy = _mpvHandle;
            _mpvHandle = IntPtr.Zero;
            loopTask = _eventLoopTask;
            _eventLoopTask = null;
        }

        try { loopCts?.Cancel(); } catch { }
        if (handleToDestroy != IntPtr.Zero)
        {
            // Never block the WinUI thread waiting synchronously on DXGI/lavf teardown (prevents AppHangB1)
            _ = Task.Run(() =>
            {
                try { LibMpvInterop.mpv_wakeup(handleToDestroy); } catch { }
                try { loopTask?.Wait(); } catch { }
                try { LibMpvInterop.mpv_terminate_destroy(handleToDestroy); } catch { }
                try { loopCts?.Dispose(); } catch { }
            });
        }
        else
        {
            try { loopCts?.Dispose(); } catch { }
        }
    }
}
