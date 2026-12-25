// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WineExplorer contributors
//
// The system's media player (Windows.Media.Playback.MediaPlayer) behind Uno's MediaPlayerElement. On Windows the framework's transport controls
// follow the player: the position of the slider, the times, the play and the mute state, and they command it. Uno's controls do the same
// with Uno's own player class, which takes a foreign player as an extension (IMediaPlayerExtension): this one.
//
// The link works only while the element is on a page: from its Loaded event to Unloaded. Uno's element starts the player again each time it is
// loaded (its OnLoaded, before the event), which Windows does not do, and stops it when it gets one: both come while the link does not work.
// The player's events come on threads of its own, Uno's handlers want the element's: an event only asks for one Refresh there, which reads the
// player's state. The position goes to Uno's session as "from the player"; as "position changed" it would be written back, a seek each time.
//
// A medium that cannot be opened: the player says so, for an item of a list only the list does. The controls show it until something is opened or the
// list goes on (WinUI's MediaTransportControls, HandleMediaFailed and HandleItemMediaFailed). The list is watched from the player's own event, whose
// next one may be the failure already.
using System.Reflection;
using System.Runtime.CompilerServices;
using Uno.Foundation.Extensibility;
using Uno.Media.Playback;
using Windows.Foundation;
using Windows.Media.Playback;
using Mux = Microsoft.UI.Xaml;
using MuxControls = Microsoft.UI.Xaml.Controls;

namespace XamlShim.Abi;

sealed unsafe class NativePlayer : IMediaPlayerExtension
{
    static readonly Guid IID_IMediaPlayer = new("381a83cb-6fff-499b-8d64-2885dfc1249e");
    static readonly Guid IID_IMediaPlayer3 = new("ee0660da-031b-4feb-bd9b-92e0a0a8d299");
    static readonly Guid IID_IMediaPlayerSource2 = new("82449b9f-7322-4c0b-b03b-3e69a48260c5");
    static readonly Guid IID_IMediaPlaybackList = new("7f77ee9c-dc42-4e26-a98d-7850df8ec925");
    static readonly Guid IID_IWexMediaPlayerFrames = new("5b1f3d0e-8a6c-4e0b-9d4f-576578467261");   /* Wine's wine/wex_media_frames.h: not on Windows */
    static readonly Guid SessionHandler = Handler("MediaPlaybackSession", "c32b683d-0407-41ba-8946-8b345a5a5435");
    static readonly Guid PlayerHandler = Handler("MediaPlayer", "381a83cb-6fff-499b-8d64-2885dfc1249e");
    static readonly Guid FailedHandler = Handler("MediaPlayer", "381a83cb-6fff-499b-8d64-2885dfc1249e", "MediaPlayerFailedEventArgs", "2744e9b9-a7e3-4f16-bac4-7914ebc08301");
    static readonly Guid ItemFailedHandler = Handler("MediaPlaybackList", "7f77ee9c-dc42-4e26-a98d-7850df8ec925", "MediaPlaybackItemFailedEventArgs", "7703134a-e9a7-47c3-862c-c656d30683d4");
    static readonly Guid ItemChangedHandler = Handler("MediaPlaybackList", "7f77ee9c-dc42-4e26-a98d-7850df8ec925", "CurrentMediaPlaybackItemChangedEventArgs", "1743a892-5c43-4a15-967a-572d2d0f26c6");
    static Guid Handler(string sender, string iid, string? args = null, string argsIid = "") => PInterface.Iid(
        "pinterface({9de1c534-6ae1-11e0-84e1-18a905bcc53f};rc(Windows.Media.Playback." + sender + ";{" + iid + "});" +
        (args == null ? "cinterface(IInspectable))" : "rc(Windows.Media.Playback." + args + ";{" + argsIid + "}))"));

    /* the slots of the interfaces (Windows' metadata) */
    const int PlayerAddOpened = 25, PlayerAddFailed = 29, Player3AddSourceChanged = 8, ListAddItemFailed = 6, ListAddItemChanged = 8, FailedGetError = 6, ItemFailedGetError = 7,
              ItemErrorGetCode = 6;
    const int PlayerGetLooping = 15, PlayerPutLooping = 16, PlayerGetMuted = 18, PlayerPutMuted = 19, PlayerGetVolume = 22, PlayerPutVolume = 23, PlayerAddVolumeChanged = 37,
              PlayerPlay = 45, PlayerPause = 46, Player3AddMutedChanged = 6, Player3GetSession = 24, Player3StepForward = 25, Player3StepBackward = 26,
              SessionAddStateChanged = 6, SessionAddRateChanged = 8, SessionAddSeekCompleted = 10, SessionAddBufferingChanged = 16, SessionAddDurationChanged = 20,
              SessionAddPositionChanged = 22, SessionAddVideoSizeChanged = 24, SessionGetDuration = 27, SessionGetPosition = 28, SessionPutPosition = 29, SessionGetState = 30,
              SessionGetCanSeek = 31, SessionGetCanPause = 32, SessionGetIsProtected = 33, SessionGetRate = 34, SessionPutRate = 35, SessionGetBuffering = 36,
              SessionGetVideoHeight = 38, SessionGetVideoWidth = 39, FramesCopy = 3, ListMoveNext = 19, ListMovePrevious = 20;

    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly MethodInfo? putState = typeof(MediaPlaybackSession).GetProperty("PlaybackState", Any)?.GetSetMethod(true);
    static readonly MethodInfo? putPosition = typeof(MediaPlaybackSession).GetProperty("PositionFromPlayer", Any)?.GetSetMethod(true);
    static readonly MethodInfo? putDuration = typeof(MediaPlaybackSession).GetProperty("NaturalDuration", Any)?.GetSetMethod(true);
    static readonly MethodInfo? setPlayer = typeof(MuxControls.MediaTransportControls).GetMethod("SetMediaPlayer", Any);
    static readonly MethodInfo? updateMuted = typeof(MuxControls.MediaTransportControls).GetMethod("UpdateVolumeMuteStates", Any);
    static readonly MethodInfo? setError = typeof(MuxControls.MediaTransportControls).GetMethod("SetMediaError", Any);
    /* what this file needs of Uno's own members, for the self-test */
    internal static bool HasMembers => putState != null && putPosition != null && putDuration != null && setPlayer != null && updateMuted != null && setError != null;

    [ThreadStatic] static NativePlayer? next;
    static bool registered;

    static readonly ConditionalWeakTable<MediaPlayer, NativePlayer> links = new();
    /* the link behind a player of Uno's, or null */
    internal static NativePlayer? Of(MediaPlayer? uno) => uno != null && links.TryGetValue(uno, out var link) ? link : null;

    IntPtr player, player3, session, frames;      /* AddRef'd; zero after Dispose */
    readonly MuxControls.MediaPlayerElement element;
    readonly List<(IntPtr Object, int Remove, long Token)> events = new();
    internal MediaPlayer Uno = null!;
    MuxControls.MediaTransportControls? controls;
    bool controlsLoaded, active, syncing;
    int asked;
    TimeSpan? duration, position;
    (uint, uint) videoSize;
    /* another size of the video, or none any more; on the element's thread */
    internal event Action? VideoChanged;
    double? volume;
    bool? muted;
    /* a seek that Uno's controls asked for: its target is the position until the player says it is done */
    TimeSpan seekTarget;
    long seekUntil;
    /* the last failure, a MediaPlayerError, and the one the controls show */
    const int NoError = -1;
    internal volatile int Error = NoError;
    int shownError = NoError;
    /* the source, when it is a list */
    readonly object listLock = new();
    readonly List<(IntPtr Object, int Remove, long Token)> listEvents = new();
    IntPtr list;

    NativePlayer(MuxControls.MediaPlayerElement element, IntPtr player)
    {
        this.element = element;
        this.player = player;
        if (Ccw.QueryInterface(player, IID_IMediaPlayer3, out player3) < 0) player3 = IntPtr.Zero;
        IntPtr s = IntPtr.Zero;
        if (Ccw.QueryInterface(player, IID_IWexMediaPlayerFrames, out frames) < 0) frames = IntPtr.Zero;
        if (player3 != IntPtr.Zero && ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(player3, Player3GetSession))(player3, &s) >= 0) session = s;
    }

    /* Uno makes the two parts of its MediaPlayerElement that a platform provides by these; to register twice does nothing */
    internal static void Register()
    {
        if (registered) return;
        /* a player of Uno's that is not made here (its element makes one if it has none) stays without */
        ApiExtensibility.Register(typeof(IMediaPlayerExtension), _ => next!);
        ApiExtensibility.Register(typeof(MuxControls.IMediaPlayerPresenterExtension), o => new NativePicture((MuxControls.MediaPlayerPresenter)o));
        registered = true;
    }

    /* the element's player is the system's one from now on (null: none); the link before it ends. A failure leaves the element without one. */
    public static NativePlayer? Connect(MuxControls.MediaPlayerElement element, object? native, NativePlayer? before)
    {
        before?.End();
        if (native == null) return null;
        var p = Boxing.BoxAs(native, IID_IMediaPlayer);
        if (p == IntPtr.Zero) return null;
        Register();
        var link = new NativePlayer(element, p);
        if (link.session == IntPtr.Zero) { Ccw.Log("media player without a session: not linked"); link.Dispose(); return null; }
        next = link;
        try { link.Uno = new MediaPlayer(); }
        finally { next = null; }
        links.Add(link.Uno, link);
        element.SetMediaPlayer(link.Uno);
        element.Loaded += link.OnLoaded;
        element.Unloaded += link.OnUnloaded;
        if (element.IsLoaded) link.Start();
        return link;
    }

    void OnLoaded(object sender, Mux.RoutedEventArgs e) => Start();
    void OnUnloaded(object sender, Mux.RoutedEventArgs e) => Stop(false);

    internal void Start()
    {
        if (active || session == IntPtr.Zero) return;
        active = true;
        duration = position = null;
        volume = null;
        muted = null;
        Error = NoError;
        foreach (var slot in new[] { SessionAddStateChanged, SessionAddRateChanged, SessionAddBufferingChanged, SessionAddDurationChanged, SessionAddPositionChanged, SessionAddVideoSizeChanged })
            Add(events, session, slot, SessionHandler);
        Add(events, session, SessionAddSeekCompleted, SessionHandler, (self, _) => Volatile.Write(ref self.seekUntil, 0));
        Add(events, player, PlayerAddVolumeChanged, PlayerHandler);
        Add(events, player3, Player3AddMutedChanged, PlayerHandler);
        Add(events, player, PlayerAddOpened, PlayerHandler, (self, _) => self.Error = NoError);
        Add(events, player, PlayerAddFailed, FailedHandler, (self, args) => self.Error = Known(Get<int>(args, FailedGetError)));
        Add(events, player3, Player3AddSourceChanged, PlayerHandler, (self, _) => self.WatchList());
        WatchList();
        Ask();   /* not at once: the controls are loaded after their element */
    }

    void Stop(bool forGood)
    {
        active = false;
        Remove(events);
        WatchList();
        if (forGood) { element.Loaded -= OnLoaded; element.Unloaded -= OnUnloaded; }
    }

    void End()
    {
        Stop(true);
        /* Uno's controls show no medium any more */
        putDuration?.Invoke(Uno.PlaybackSession, [TimeSpan.Zero]);
        putState?.Invoke(Uno.PlaybackSession, [MediaPlaybackState.None]);
        putPosition?.Invoke(Uno.PlaybackSession, [TimeSpan.Zero]);
        Dispose();
        VideoChanged?.Invoke();
    }

    static void Remove(List<(IntPtr Object, int Remove, long Token)> events)
    {
        foreach (var (o, remove, token) in events) ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(o, remove))(o, token);
        events.Clear();
    }

    /* the events of the list that the player has now, on any thread; none any more when the link does not work */
    void WatchList()
    {
        lock (listLock)
        {
            var now = active ? CurrentList() : IntPtr.Zero;
            if (now == list)
            {
                if (now != IntPtr.Zero) Ccw.ComRelease(now);
                return;
            }
            Remove(listEvents);
            if (list != IntPtr.Zero) Ccw.ComRelease(list);
            list = now;
            if (list == IntPtr.Zero) return;
            Add(listEvents, list, ListAddItemFailed, ItemFailedHandler, (self, args) =>
            {
                var error = Get<IntPtr>(args, ItemFailedGetError);
                self.Error = Known(Get<int>(error, ItemErrorGetCode));
                if (error != IntPtr.Zero) Ccw.ComRelease(error);
            });
            Add(listEvents, list, ListAddItemChanged, ItemChangedHandler, (self, _) => self.Error = NoError);
        }
    }

    /* both enumerations have the same numbers; an item has one more (encryption) */
    static int Known(int error) => error is >= 0 and <= (int)MediaPlayerError.SourceNotSupported ? error : (int)MediaPlayerError.Unknown;

    /* the player holds the handler and the handler holds this only weakly: an element that is given up while it is loaded can go */
    void Add(List<(IntPtr Object, int Remove, long Token)> events, IntPtr o, int slot, Guid iid, Action<NativePlayer, IntPtr>? first = null)
    {
        if (o == IntPtr.Zero) return;
        var weak = new WeakReference<NativePlayer>(this);
        var handler = Ccw.Get(new NativeDelegate(iid, (_, args) =>
        {
            if (!weak.TryGetTarget(out var self)) return;
            first?.Invoke(self, args);
            self.Ask();
        }), iid);
        long token;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)Slot(o, slot))(o, handler, &token);
        Ccw.ComRelease(handler);
        if (hr >= 0) events.Add((o, slot + 1, token));
        else Ccw.Log($"media player event {slot}: {hr:x8}");
    }

    /* one Refresh on the element's thread, however many events ask for it */
    void Ask()
    {
        if (Interlocked.Exchange(ref asked, 1) != 0) return;
        if (element.DispatcherQueue?.TryEnqueue(() => { Volatile.Write(ref asked, 0); if (active) Refresh(); }) != true) Volatile.Write(ref asked, 0);
    }

    internal void Refresh()
    {
        if (session == IntPtr.Zero) return;
        /* new controls, or controls that have their parts only now, know nothing yet */
        var now = element.TransportControls;
        if (!ReferenceEquals(now, controls) || now != null && now.IsLoaded != controlsLoaded)
        {
            if (now != null && !ReferenceEquals(now, controls)) setPlayer?.Invoke(now, [Uno]);
            (controls, controlsLoaded) = (now, now?.IsLoaded == true);
            duration = position = null;
            volume = null;
            muted = null;
            shownError = NoError;
        }
        syncing = true;
        try
        {
            var size = (VideoWidth, VideoHeight);
            if (size != videoSize) { videoSize = size; VideoChanged?.Invoke(); Events?.RaiseNaturalVideoDimensionChanged(); }
            var length = NaturalDuration;
            if (length != duration) { duration = length; putDuration?.Invoke(Uno.PlaybackSession, [length]); }
            putState?.Invoke(Uno.PlaybackSession, [(MediaPlaybackState)Get<int>(session, SessionGetState)]);
            var error = Error;
            if (now != null && error != shownError) { shownError = error; setError?.Invoke(now, [error == NoError ? null : (MediaPlayerError?)error]); }
            var at = Position;
            if (at != position) { position = at; putPosition?.Invoke(Uno.PlaybackSession, [at]); }
            var loud = Get<double>(player, PlayerGetVolume);
            var silent = Get<byte>(player, PlayerGetMuted) != 0;
            if (loud != volume) { volume = loud; Events?.RaiseVolumeChanged(loud); }
            if (silent != muted)
            {
                muted = silent;
                Uno.IsMuted = silent;
                if (now is { IsLoaded: true }) updateMuted?.Invoke(now, [false, true]);
            }
        }
        catch (Exception e) { Ccw.Log($"media player to the controls: {(e as TargetInvocationException)?.InnerException ?? e}"); }
        finally { syncing = false; }
    }

    static IntPtr Slot(IntPtr o, int slot) => (*(IntPtr**)o)[slot];

    static T Get<T>(IntPtr o, int slot) where T : unmanaged
    {
        T value = default;
        if (o == IntPtr.Zero) return value;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, T*, int>)Slot(o, slot))(o, &value);
        return hr >= 0 ? value : default;
    }

    void Do(IntPtr o, int slot, string what)
    {
        if (!active || o == IntPtr.Zero) return;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(o, slot))(o);
        if (hr < 0) Ccw.Log($"media player {what}: {hr:x8}");
    }

    void Put(IntPtr o, int slot, double value)
    {
        if (active && o != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, double, int>)Slot(o, slot))(o, value);
    }
    void Put(IntPtr o, int slot, bool value)
    {
        if (active && o != IntPtr.Zero) ((delegate* unmanaged[Stdcall]<IntPtr, byte, int>)Slot(o, slot))(o, value ? (byte)1 : (byte)0);
    }

    /* what Uno's player asks for */
    public IMediaPlayerEventsExtension? Events { get; set; }
    public double PlaybackRate { get => Get<double>(session, SessionGetRate); set => Put(session, SessionPutRate, value); }
    public bool IsLoopingEnabled { get => Get<byte>(player, PlayerGetLooping) != 0; set => Put(player, PlayerPutLooping, value); }
    public bool IsLoopingAllEnabled { get; set; }
    public MediaPlayerState CurrentState => Get<int>(session, SessionGetState) switch
    {
        1 => MediaPlayerState.Opening, 2 => MediaPlayerState.Buffering, 3 => MediaPlayerState.Playing, 4 => MediaPlayerState.Paused, _ => MediaPlayerState.Closed,
    };
    public TimeSpan NaturalDuration => TimeSpan.FromTicks(Get<long>(session, SessionGetDuration));
    public bool IsProtected => Get<byte>(session, SessionGetIsProtected) != 0;
    public double BufferingProgress => Get<double>(session, SessionGetBuffering);
    public bool CanPause => Get<byte>(session, SessionGetCanPause) != 0;
    public bool CanSeek => Get<byte>(session, SessionGetCanSeek) != 0;
    public bool? IsVideo => VideoWidth != 0;
    internal uint VideoWidth => Get<uint>(session, SessionGetVideoWidth);
    internal uint VideoHeight => Get<uint>(session, SessionGetVideoHeight);
    internal bool IsPlaying => Get<int>(session, SessionGetState) == 3;
    /* the picture that came after *time, 32 bits a pixel; 1 (S_FALSE): none */
    internal int CopyFrame(byte* bits, int stride, int width, int height, long* time) => frames == IntPtr.Zero ? 1 :
        ((delegate* unmanaged[Stdcall]<IntPtr, byte*, uint, uint, uint, long*, int>)Slot(frames, FramesCopy))(frames, bits, (uint)stride, (uint)width, (uint)height, time);
    public TimeSpan Position
    {
        get => Environment.TickCount64 < Volatile.Read(ref seekUntil) ? seekTarget : TimeSpan.FromTicks(Get<long>(session, SessionGetPosition));
        set
        {
            if (!active || syncing || session == IntPtr.Zero) return;
            seekTarget = value;
            Volatile.Write(ref seekUntil, Environment.TickCount64 + 2000);
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(session, SessionPutPosition))(session, value.Ticks);
            if (hr >= 0) return;
            Volatile.Write(ref seekUntil, 0);
            Ccw.Log($"media player position: {hr:x8}");
        }
    }
    public void Play() => Do(player, PlayerPlay, "play");
    public void Pause() => Do(player, PlayerPause, "pause");
    public void Stop() { if (active) { Pause(); Position = TimeSpan.Zero; } }
    public void ToggleMute() { if (!syncing) Put(player, PlayerPutMuted, Uno.IsMuted); }
    public void OnVolumeChanged() { if (!syncing) Put(player, PlayerPutVolume, Uno.Volume); }
    public void StepForwardOneFrame() => Do(player3, Player3StepForward, "step forward");
    public void StepBackwardOneFrame() => Do(player3, Player3StepBackward, "step backward");
    public void NextTrack() => Move(ListMoveNext);
    public void PreviousTrack() => Move(ListMovePrevious);

    /* the source when it is a list, AddRef'd, or zero */
    IntPtr CurrentList()
    {
        if (player == IntPtr.Zero || Ccw.QueryInterface(player, IID_IMediaPlayerSource2, out var source2) < 0) return IntPtr.Zero;
        var source = Get<IntPtr>(source2, 6);
        Ccw.ComRelease(source2);
        if (source == IntPtr.Zero) return IntPtr.Zero;
        if (Ccw.QueryInterface(source, IID_IMediaPlaybackList, out var found) < 0) found = IntPtr.Zero;
        Ccw.ComRelease(source);
        return found;
    }

    /* the next or previous item of the list */
    void Move(int slot)
    {
        var from = active ? CurrentList() : IntPtr.Zero;
        if (from == IntPtr.Zero) return;
        IntPtr item = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(from, slot))(from, &item);
        if (hr < 0) Ccw.Log($"media list move {slot}: {hr:x8}");
        if (item != IntPtr.Zero) Ccw.ComRelease(item);
        Ccw.ComRelease(from);
    }

    /* the application's own business: it has the system's player, not Uno's */
    public MediaPlayerAudioDeviceType AudioDeviceType { get; set; }
    public MediaPlayerAudioCategory AudioCategory { get; set; }
    public TimeSpan TimelineControllerPositionOffset { get; set; }
    public bool RealTimePlayback { get; set; }
    public double AudioBalance { get; set; }
    public void SetTransportControlsBounds(Rect bounds) { }
    public void SetUriSource(Uri value) { }
    public void SetFileSource(global::Windows.Storage.IStorageFile file) { }
    public void SetStreamSource(global::Windows.Storage.Streams.IRandomAccessStream stream) { }
    public void SetMediaSource(global::Windows.Media.Core.IMediaSource source) { }
    public void SetSurfaceSize(Size size) { }
    public void InitializeSource() { }
    public void Initialize() { }
    public void OnOptionChanged(string name, object value) { }

    public void Dispose()
    {
        active = false;
        WatchList();
        lock (listLock)   /* an event of the player may just look for its list */
        {
            foreach (var p in new[] { session, player3, player, frames }) if (p != IntPtr.Zero) Ccw.ComRelease(p);
            session = player3 = player = frames = IntPtr.Zero;
        }
        GC.SuppressFinalize(this);
    }
    ~NativePlayer()
    {
        foreach (var p in new[] { session, player3, player, frames, list }) if (p != IntPtr.Zero) Ccw.ComRelease(p);
    }
}
