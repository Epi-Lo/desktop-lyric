using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DesktopLyric.Services;

namespace DesktopLyric.Views;

public partial class OverlayWindow : Window
{
    private AppSettings _settings;
    private bool _applyingSize;
    private bool _closed;
    private bool _offsetCustom;
    private HoldRepeat? _offsetHold;
    private DispatcherTimer? _hitTimer;

    public event Action? TraditionalToggled;
    public event Action<int>? OffsetNudged;
    public event Action? PickSongRequested;
    public event Action? FullscreenRequested;
    public event Action? TimingEditorRequested;
    public event Action<bool>? LockToggled;

    public OverlayWindow() : this(AppSettings.Load()) { }

    public OverlayWindow(AppSettings settings)
    {
        InitializeComponent();
        ShowActivated = false;
        _settings = settings;
        ApplyTheme();
        ApplyAccentColor();
        ApplyTradButton();
        ApplyTopmost();
        ApplyLock();
        ApplyFont();
        ApplyPlateOpacity();
        _offsetHold = new HoldRepeat(delta => OffsetNudged?.Invoke(delta));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        try
        {
            if (PresentationSource.FromVisual(this) is HwndSource src && src.CompositionTarget != null)
                src.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            _hitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _hitTimer.Tick += (_, _) => UpdateClickThrough();
            _hitTimer.Start();
            UpdateClickThrough();
            RunLog.Write("overlay-sw-render");
        }
        catch (Exception ex) { RunLog.Write("overlay-sw-ex " + ex.GetType().Name); }
    }

    private void UpdateClickThrough()
    {
        if (_closed || !IsVisible) return;
        if (Mouse.LeftButton == MouseButtonState.Pressed) return;
        ShellWindow.ClickThrough(this, !CursorOverWindow());
    }

    private bool CursorOverWindow()
    {
        if (!GetCursorPos(out var pt)) return false;
        try
        {
            var p = PointFromScreen(new Point(pt.X, pt.Y));
            return p.X >= 0 && p.Y >= 0 && p.X <= ActualWidth && p.Y <= ActualHeight;
        }
        catch { return false; }
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointI pt);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointI
    {
        public int X;
        public int Y;
    }

    private void ApplyFont()
    {
        FontFamily = LyricFonts.FromSettings(_settings.FontFamily);
        OvTrackTitle.FontFamily = FontFamily;
        OvTrackArtist.FontFamily = FontFamily;
    }

    private void ApplyTheme()
    {
        var file = _settings.Theme == "suika" ? "Suika.xaml" : "Classic.xaml";
        Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri("/Themes/" + file, UriKind.Relative),
        };
    }

    // on / off colour of the toggle buttons comes from the theme, cyan + grey in classic
    private Brush OnOff(bool on) => (Brush)FindResource(on ? "OverlayOn" : "OverlayOff");

    private void ApplyAccentColor()
    {
        try
        {
            var accent = _settings.AccentColor;
            // cyan cannot read on the cream paper, 萃香 sings in red (from her bow) instead
            if (_settings.Theme == "suika") accent = "#b8372c";
            var c = (Color)ColorConverter.ConvertFromString(accent);
            var b = new SolidColorBrush(c);
            b.Freeze();
            OvCurrent.AccentBrush = b;
            OvCurrent.Foreground = b;
        }
        catch { }
    }

    public void SetTrackInfo(string title, string artist)
    {
        if (!WindowGuard.CanTouch(this) || _closed) return;
        OvTrackTitle.Text = title ?? "";
        OvTrackArtist.Text = artist ?? "";
    }

    public void RefreshTradButton() => ApplyTradButton();

    public void SetOffsetLabel(int ms, double rate = 1.0, bool? custom = null)
    {
        if (!WindowGuard.CanTouch(this)) return;
        BtnOffset.Content = LyricOffsetStore.FormatLabel(ms, rate);
        _offsetCustom = custom ?? (ms != 0 || Math.Abs(rate - 1.0) >= 0.0005);
        BtnOffset.Foreground = OnOff(_offsetCustom);
    }

    public void RefreshFonts()
    {
        if (!WindowGuard.CanTouch(this) || _closed) return;
        var custom = _settings.FontFamily ?? "";
        OvCurrent.SettingsFont = custom;
        OvTrans.SettingsFont = custom;
        OvNext.SettingsFont = custom;
        ApplyLineSizes();
    }

    public void RefreshAppearance()
    {
        if (!WindowGuard.CanTouch(this) || _closed) return;
        ApplyTheme();
        ApplyAccentColor();
        ApplyTradButton();
        ApplyTopmost();
        // these two keep the colour from before the theme swap otherwise
        ApplyLock();
        BtnOffset.Foreground = OnOff(_offsetCustom);
        ApplyFont();
        ApplyPlateOpacity();
        RefreshFonts();
    }

    // only the plate go see-through, lyrics stay solid. before this the whole window fade,
    // suika picture + words mix together and look muddy below 100%
    private void ApplyPlateOpacity()
    {
        var plate = Math.Clamp(_settings.OverlayOpacity / 100.0, 0.35, 1);
        RimBorder.Opacity = plate;
        BgBorder.Opacity = plate;
        StripBg.Opacity = plate;
    }

    private void ApplyTradButton()
    {
        BtnTrad.Foreground = OnOff(_settings.ForceTraditional);
    }

    private void ApplyTopmost()
    {
        Topmost = _settings.OverlayTopmost;
        BtnTopmost.Foreground = OnOff(_settings.OverlayTopmost);
    }

    public void UpdateLyrics(string current, string? translated, string? next = null,
        List<KaraokeWordTiming>? wordTimings = null, double lineElapsedMs = 0)
    {
        if (!WindowGuard.CanTouch(this) || _closed) return;
        try
        {
            var custom = _settings.FontFamily ?? "";
            var needLayout = OvCurrent.Text != (current ?? "")
                || OvTrans.Text != (translated ?? "")
                || OvNext.Text != (next ?? "");
            if (!needLayout && ReferenceEquals(OvCurrent.Words, wordTimings))
            {
                if (KaraokeWordTiming.OverlayFrozen(wordTimings, OvCurrent.LineElapsedMs)
                    && KaraokeWordTiming.OverlayFrozen(wordTimings, lineElapsedMs))
                    return;
                if (Math.Abs(OvCurrent.LineElapsedMs - lineElapsedMs) < 8)
                    return;
            }
            OvCurrent.SettingsFont = custom;
            OvCurrent.Text = current ?? "";
            OvCurrent.Words = wordTimings;
            OvCurrent.LineElapsedMs = lineElapsedMs;
            OvTrans.SettingsFont = custom;
            OvTrans.Text = translated ?? "";
            OvNext.SettingsFont = custom;
            OvNext.Text = next ?? "";
            if (needLayout) ApplyLineSizes();
        }
        catch (Exception ex) { ErrorLog.Write(ex); }
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_applyingSize) ApplyLineSizes();
    }

    private void ApplyLineSizes()
    {
        if (_applyingSize || _closed || !IsLoaded) return;
        _applyingSize = true;
        try
        {
            var area = LyricsHost?.ActualHeight > 1
                ? LyricsHost.ActualHeight
                : Math.Max(50, ActualHeight - 96);
            if (double.IsNaN(area) || double.IsInfinity(area)) return;
            var sizes = LyricFonts.FitOverlaySizes(
                area,
                hasTrans: !string.IsNullOrWhiteSpace(OvTrans.Text),
                hasNext: !string.IsNullOrWhiteSpace(OvNext.Text),
                originalIsJapanese: LyricFonts.HasKana(OvCurrent.Text),
                originalScale: _settings.OverlayOriginalScale,
                translationScale: _settings.OverlayTranslationScale);
            WindowGuard.SetFontSize(OvCurrent, sizes.CurrentFont);
            WindowGuard.SetFontSize(OvTrans, sizes.TransFont);
            WindowGuard.SetMaxHeight(OvTrans, sizes.TransMaxHeight);
            WindowGuard.SetFontSize(OvNext, sizes.NextFont);
            WindowGuard.SetMaxHeight(OvNext, sizes.NextMaxHeight);
            OvCurrent.InvalidateVisual();
            OvTrans.InvalidateVisual();
            OvNext.InvalidateVisual();
        }
        catch (Exception ex) { ErrorLog.Write(ex); }
        finally { _applyingSize = false; }
    }

    // --- controls ---

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.OriginalSource is System.Windows.Controls.Button) return;
        try { DragMove(); } catch { }
    }

    private bool _barOpen;
    private DispatcherTimer? _foldTimer;

    // mouse gone this long = done with the buttons, fold so the game / novel is clear again
    private static readonly TimeSpan AutoFoldDelay = TimeSpan.FromSeconds(3);

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        _foldTimer?.Stop();
        BtnFold.Visibility = Visibility.Visible;
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (!_barOpen)
        {
            BtnFold.Visibility = Visibility.Hidden;
            return;
        }

        // bar open = maybe still using it, wait abit before folding
        if (_foldTimer == null)
        {
            _foldTimer = new DispatcherTimer { Interval = AutoFoldDelay };
            _foldTimer.Tick += (_, _) => AutoFold();
        }
        _foldTimer.Stop();
        _foldTimer.Start();
    }

    private void AutoFold()
    {
        _foldTimer?.Stop();
        if (!_barOpen || IsMouseOver) return;
        SetBarOpen(false);
        BtnFold.Visibility = Visibility.Hidden;
    }

    private void OnFoldClick(object sender, RoutedEventArgs e)
    {
        SetBarOpen(!_barOpen);
    }

    private void SetBarOpen(bool open)
    {
        if (open == _barOpen) return;
        _barOpen = open;
        BarStrip.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        ResizeForStrip(open ? BarStrip.Height : -BarStrip.Height);
        // flip the arrow, down = can open, up = can fold
        FoldArrow.RenderTransform = new ScaleTransform(1, open ? -1 : 1);
    }

    private bool _liftedForStrip;

    // window grow / shrink by the strip so the lyrics part keep the same size.
    // overlay often sit at the bottom of the screen, there the strip would hang off, so lift it up instead
    private void ResizeForStrip(double delta)
    {
        _applyingSize = true;
        try
        {
            Height = Math.Clamp(Height + delta, MinHeight, MaxHeight);
            if (delta > 0 && Top + Height > SystemParameters.WorkArea.Bottom)
            {
                Top -= delta;
                _liftedForStrip = true;
            }
            else if (delta < 0 && _liftedForStrip)
            {
                Top -= delta;
                _liftedForStrip = false;
            }
        }
        catch (Exception ex) { ErrorLog.Write(ex); }
        finally { _applyingSize = false; }
    }

    private void NudgeOriginal(double delta)
    {
        _settings.OverlayOriginalScale = Math.Clamp(
            _settings.OverlayOriginalScale + delta, LyricFonts.ScaleMin, LyricFonts.ScaleMax);
        _settings.Save();
        ApplyLineSizes();
    }

    private void NudgeTranslation(double delta)
    {
        _settings.OverlayTranslationScale = Math.Clamp(
            _settings.OverlayTranslationScale + delta, LyricFonts.ScaleMin, LyricFonts.ScaleMax);
        _settings.Save();
        ApplyLineSizes();
    }

    private void OnOriginalSmaller(object sender, RoutedEventArgs e) => NudgeOriginal(-LyricFonts.ScaleStep);
    private void OnOriginalLarger(object sender, RoutedEventArgs e) => NudgeOriginal(LyricFonts.ScaleStep);
    private void OnTransSmaller(object sender, RoutedEventArgs e) => NudgeTranslation(-LyricFonts.ScaleStep);
    private void OnTransLarger(object sender, RoutedEventArgs e) => NudgeTranslation(LyricFonts.ScaleStep);

    private void OnFontLarger(object sender, RoutedEventArgs e)
    {
        GrowWindow(1.12);
    }

    private void OnFontSmaller(object sender, RoutedEventArgs e)
    {
        GrowWindow(1 / 1.12);
    }

    private void GrowWindow(double factor)
    {
        _applyingSize = true;
        try
        {
            var h = Height * factor;
            if (double.IsNaN(h) || double.IsInfinity(h)) return;
            Height = Math.Clamp(h, MinHeight, MaxHeight);
        }
        catch (Exception ex) { ErrorLog.Write(ex); }
        finally { _applyingSize = false; }
        ApplyLineSizes();
    }

    private void OnOffsetEarlierDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _offsetHold?.Down(1, sender as IInputElement);
    }

    private void OnOffsetLaterDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _offsetHold?.Down(-1, sender as IInputElement);
    }

    private void OnOffsetHoldUp(object sender, MouseEventArgs e)
        => _offsetHold?.Up();

    private void OnOffsetReset(object sender, RoutedEventArgs e)
        => OffsetNudged?.Invoke(int.MinValue);

    private void OnToggleTrad(object sender, RoutedEventArgs e)
    {
        _settings.ForceTraditional = !_settings.ForceTraditional;
        ApplyTradButton();
        _settings.Save();
        TraditionalToggled?.Invoke();
    }

    private void OnToggleTopmost(object sender, RoutedEventArgs e)
    {
        _settings.OverlayTopmost = !_settings.OverlayTopmost;
        _settings.Save();
        ApplyTopmost();
    }

    public bool LyricsLocked { get; private set; }

    public void SetLyricsLocked(bool locked)
    {
        LyricsLocked = locked;
        ApplyLock();
    }

    private void ApplyLock()
    {
        if (BtnLock == null) return;
        BtnLock.Foreground = OnOff(LyricsLocked);
        BtnLock.ToolTip = LyricsLocked
            ? "已鎖定歌詞。再撳解除，跟返播放器。"
            : "鎖定而家呢首歌詞。播放器換歌／YouTube 預覽都唔會改。再撳解除。";
    }

    private void OnToggleLock(object sender, RoutedEventArgs e)
    {
        LyricsLocked = !LyricsLocked;
        ApplyLock();
        LockToggled?.Invoke(LyricsLocked);
    }

    private void OnTimingEditor(object sender, RoutedEventArgs e) => TimingEditorRequested?.Invoke();

    private void OnPickSong(object sender, RoutedEventArgs e) => PickSongRequested?.Invoke();

    private void OnFullscreen(object sender, RoutedEventArgs e) => FullscreenRequested?.Invoke();

    private void OnShowMain(object sender, RoutedEventArgs e)
    {
        if (Application.Current.MainWindow is MainWindow main)
            main.RestoreFromOverlay();
    }

    private void OnClose(object sender, RoutedEventArgs e)
    {
        // Only the ✕ button quits when main is hidden. Closed from style/HWND
        // changes must not kill the process (startup lasted ~4s with no dump).
        if (Application.Current is { MainWindow: MainWindow { IsVisible: false } main })
            main.QuitApp("overlay-close");
        else
            Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _hitTimer?.Stop();
        _hitTimer = null;
        _foldTimer?.Stop();
        _foldTimer = null;
        _offsetHold?.Dispose();
        _offsetHold = null;
        try
        {
            var vis = Application.Current?.MainWindow?.IsVisible;
            RunLog.Write("overlay-closed mainVisible=" + vis);
        }
        catch { }
        base.OnClosed(e);
    }
}
