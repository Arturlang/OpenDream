using Robust.Client.Graphics;
using Robust.Client.UserInterface;

namespace OpenDreamClient.Interface.Controls;

internal sealed partial class ControlBrowser {
    /// <summary>Test probe: frames drawn since the page was sent</summary>
    public int DrawnFrames { get; private set; }

    /// <summary>Test probe: drawn frames whose page frame was not the control's size (stale or no paint)</summary>
    public int StaleFrames { get; private set; }

    /// <summary>Test probe: control and page frame size of the first drawn frame, "WxH/WxH"</summary>
    public string FirstFrame { get; private set; } = string.Empty;

    private readonly System.Diagnostics.Stopwatch _pageClock = new();
    private readonly System.Diagnostics.Stopwatch _bridgeClock = System.Diagnostics.Stopwatch.StartNew();

    /// <summary>Milliseconds since the page last sent a winset or winget</summary>
    public long BridgeIdleMs => _bridgeClock.ElapsedMilliseconds;

    /// <summary>Frames the browser painted; a frame painted after a request shows the page as it was then</summary>
    public int PaintCount => _webView.PaintCount;

    /// <summary>Whether the browser's last frame has the web view's pixel size (1 px off for rounding at UI scales)</summary>
    public bool PaintedAtViewSize {
        get {
            var painted = _webView.PaintedSize;
            var size = _webView.PixelSize;
            return size.X > 0 && size.Y > 0 && Math.Abs(painted.X - size.X) <= 1 && Math.Abs(painted.Y - size.Y) <= 1;
        }
    }

    public void RepaintPage() => _webView.RepaintPage();

    private const long PaintStallMs = 250;

    /// <summary>Test probe: size changes of the web view with no frame at the new size for PaintStallMs</summary>
    public int PaintStalls { get; private set; }

    /// <summary>Test probe: most milliseconds from a size change to a frame at that size</summary>
    public long PaintLagMaxMs { get; private set; }

    private Vector2i _lagSize;
    private bool _lagWaiting;
    private readonly System.Diagnostics.Stopwatch _lagClock = new();

    /// <summary>Called each frame, also while hidden: times each size change until a frame at that size</summary>
    public void WatchPaintLag() {
        var size = _webView.PixelSize;
        if (size != _lagSize || PaintCount == 0) {
            if (_lagWaiting && _lagClock.ElapsedMilliseconds >= PaintStallMs)
                PaintStalls++;

            _lagSize = size;
            _lagWaiting = PaintCount > 0;
            _lagClock.Restart();
        }

        if (!_lagWaiting || !PaintedAtViewSize)
            return;

        var lag = _lagClock.ElapsedMilliseconds;
        PaintLagMaxMs = Math.Max(PaintLagMaxMs, lag);
        if (lag >= PaintStallMs)
            PaintStalls++;
        _lagWaiting = false;
    }

    /// <summary>Test probe: control sizes drawn, in order; "|" where the popup was shown</summary>
    public string DrawnSizes => _drawnSizes.ToString();

    private readonly System.Text.StringBuilder _drawnSizes = new();
    private Vector2i _lastDrawnSize;

    /// <summary>The popup was shown: the next drawn size starts a new run</summary>
    public void MarkShown() {
        _drawnSizes.Append('|');
        _lastDrawnSize = default;
    }

    /// <summary>Milliseconds since the page was sent (for the popup's trace lines)</summary>
    public long PageMs => _pageClock.ElapsedMilliseconds;
    private bool _lastStale;

    private void ResetFrameWatch() {
        DrawnFrames = 0;
        StaleFrames = 0;
        FirstFrame = string.Empty;
        _lastStale = false;
        _drawnSizes.Clear();
        _lastDrawnSize = default;
        _pageClock.Restart();
    }

    private void WatchFrame(Vector2i size) {
        var painted = _webView.PaintedSize;
        var stale = painted != size;
        DrawnFrames++;
        if (size != _lastDrawnSize) {
            if (_drawnSizes.Length > 0 && _drawnSizes[^1] != '|')
                _drawnSizes.Append(',');
            _drawnSizes.Append(size.X).Append('x').Append(size.Y);
            _lastDrawnSize = size;
        }

        if (stale)
            StaleFrames++;

        if (DrawnFrames == 1)
            FirstFrame = $"{size.X}x{size.Y}/{painted.X}x{painted.Y}";

        if (DrawnFrames == 1 || stale != _lastStale)
            _sawmill.Debug($"frame [{ControlDescriptor.Id.Value}] #{DrawnFrames} {_pageClock.ElapsedMilliseconds}ms control {size.X}x{size.Y} page {painted.X}x{painted.Y}{(stale ? " STALE" : "")}");

        _lastStale = stale;
    }

    /// <summary>Drawn after the web view: sees the page frame the web view drew this frame</summary>
    private sealed class FrameWatchControl : Control {
        private readonly ControlBrowser _owner;
        private readonly Control _view;

        public FrameWatchControl(ControlBrowser owner, Control view) {
            _owner = owner;
            _view = view;
            MouseFilter = MouseFilterMode.Ignore;
        }

        protected override void Draw(DrawingHandleScreen handle) {
            _owner.WatchFrame(_view.PixelSize);
        }

        protected override void FrameUpdate(Robust.Shared.Timing.FrameEventArgs args) {
            base.FrameUpdate(args);
            _owner.UpdateShowHold();
        }
    }
}
