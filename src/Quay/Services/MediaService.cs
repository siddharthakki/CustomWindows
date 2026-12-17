using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Quay.Core;
using Quay.Interop;
using Windows.Media.Control;

namespace Quay.Services;

/// <summary>
/// What Windows' media controls say is playing (Spotify, a browser tab, Media Player...), shared by the dock widget
/// and the notch. Changes are raised on the UI thread.
/// </summary>
internal sealed class MediaService
{
    public static MediaService Instance { get; } = new();

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GlobalSystemMediaTransportControlsSession? _session;
    private Dispatcher? _ui;
    private int _generation;
    private bool _started;

    public bool HasMedia { get; private set; }
    public bool IsPlaying { get; private set; }
    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string App { get; private set; } = "";
    public ImageSource? Art { get; private set; }

    /// <summary>Raised on the UI thread when anything above changed.</summary>
    public event Action? Changed;

    private MediaService() { }

    public async void Start(Dispatcher ui)
    {
        if (_started) return;
        _started = true;
        _ui = ui;
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => OnUi(Attach);
            _manager.SessionsChanged += (_, _) => OnUi(Attach);
            OnUi(Attach);
        }
        catch (Exception ex) { Log.Error("Media controls unavailable", ex); }
    }

    public void PlayPause() => _ = _session?.TryTogglePlayPauseAsync();
    public void Next() => _ = _session?.TrySkipNextAsync();
    public void Previous() => _ = _session?.TrySkipPreviousAsync();

    private void OnUi(Action action) => _ui?.BeginInvoke(() =>
    {
        try { action(); }
        catch (Exception ex) { Log.Error("Media update failed", ex); }
    });

    private void Attach()
    {
        var session = _manager?.GetCurrentSession();
        if (!ReferenceEquals(session, _session))
        {
            if (_session is not null)
            {
                _session.MediaPropertiesChanged -= OnProps;
                _session.PlaybackInfoChanged -= OnPlayback;
            }
            _session = session;
            if (_session is not null)
            {
                _session.MediaPropertiesChanged += OnProps;
                _session.PlaybackInfoChanged += OnPlayback;
            }
        }
        _ = LoadAsync();
    }

    private void OnProps(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) => OnUi(() => _ = LoadAsync());
    private void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) => OnUi(() => _ = LoadAsync());

    private async Task LoadAsync()
    {
        int gen = ++_generation;
        var session = _session;
        if (session is null)
        {
            Set(false, "", "", "", false, null);
            return;
        }
        try
        {
            var info = session.GetPlaybackInfo();
            var props = await session.TryGetMediaPropertiesAsync();
            ImageSource? art = null;
            if (props?.Thumbnail is { } thumb)
            {
                using var ras = await thumb.OpenReadAsync();
                using var stream = ras.AsStreamForRead();
                var mem = new MemoryStream();
                await stream.CopyToAsync(mem);
                mem.Position = 0;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 320;
                bmp.StreamSource = mem;
                bmp.EndInit();
                bmp.Freeze();
                art = bmp;
            }
            if (gen != _generation) return; // a newer update won the race
            string title = props?.Title ?? "";
            bool playing = info?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            bool has = title.Length > 0 && info?.PlaybackStatus is not (null or GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed);
            Set(has, title, props?.Artist ?? "", AppName(session.SourceAppUserModelId), playing, art);
        }
        catch (Exception ex) { Log.Error("Reading media session failed", ex); }
    }

    private void Set(bool has, string title, string artist, string app, bool playing, ImageSource? art)
    {
        if (has == HasMedia && title == Title && artist == Artist && app == App && playing == IsPlaying && ReferenceEquals(art, Art)) return;
        HasMedia = has; Title = title; Artist = artist; App = app; IsPlaying = playing; Art = art;
        Changed?.Invoke();
    }

    private static string AppName(string aumid)
    {
        if (string.IsNullOrEmpty(aumid)) return "";
        try
        {
            if (aumid.Contains('!') && Shell.GetDisplayName("shell:AppsFolder\\" + aumid) is { Length: > 0 } name) return name;
        }
        catch { }
        string n = aumid.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? aumid[..^4] : aumid;
        return n.Length > 0 ? char.ToUpperInvariant(n[0]) + n[1..] : n;
    }
}
