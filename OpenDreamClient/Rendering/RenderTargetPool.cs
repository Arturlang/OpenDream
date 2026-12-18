using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Utility;

namespace OpenDreamClient.Rendering;

public sealed class RenderTargetPool(IClyde clyde) {
    private readonly Dictionary<Vector2i, List<IRenderTexture>> _renderTargets = new();
    private readonly Dictionary<Vector2i, List<IRenderTexture>> _filteredRenderTargets = new();
    private readonly HashSet<IRenderTexture> _filteredSet = new();
    private readonly Stack<IRenderTexture> _renderTargetsToReturn = new();

    // Pooled targets of a size nobody has rented for this long get freed, or every size ever rented
    // (maptext, filters, keep-together groups) would hold its VRAM for the rest of the session. Time, not frames:
    // a held map is drawn once a second, hundreds of frames apart when the frame rate is high (TG-42).
    private static readonly TimeSpan IdleBeforeFree = TimeSpan.FromSeconds(10);
    // Smooth rotations on: the map at scale only while a turned sprite is in view; its targets are kept between turns
    // (each turn made them again: PERF-44)
    private static readonly TimeSpan IdleBeforeFreeLong = TimeSpan.FromMinutes(2);

    /// <summary>Keep idle targets for <see cref="IdleBeforeFreeLong"/></summary>
    public bool KeepLonger;
    private readonly Dictionary<Vector2i, TimeSpan> _lastRented = new();
    private readonly Dictionary<Vector2i, TimeSpan> _lastRentedFiltered = new();
    private int _frame;
    private TimeSpan _now;

    /// <summary>Targets rented since start (test probe)</summary>
    public static long Rents;

    public IRenderTexture Rent(Vector2i size) {
        IRenderTexture result;
        Rents++;
        _lastRented[size] = _now;

        if (!_renderTargets.TryGetValue(size, out var listResult)) {
            result = clyde.CreateRenderTarget(size, new(RenderTargetColorFormat.Rgba8));
        } else {
            result = listResult.Count > 0
                ? listResult.Pop()
                : clyde.CreateRenderTarget(size, new(RenderTargetColorFormat.Rgba8));
        }

        return result;
    }

    /// <summary>
    /// Rents a render target whose texture samples with bilinear filtering, for draws
    /// that scale or rotate the result. DMI atlas textures must stay nearest-sampled
    /// (filtering would bleed neighboring states), so smoothing goes through these.
    /// </summary>
    public IRenderTexture RentFiltered(Vector2i size) {
        IRenderTexture result;
        Rents++;
        _lastRentedFiltered[size] = _now;

        if (_filteredRenderTargets.TryGetValue(size, out var listResult) && listResult.Count > 0) {
            result = listResult.Pop();
        } else {
            result = clyde.CreateRenderTarget(size, new(RenderTargetColorFormat.Rgba8),
                new TextureSampleParameters { Filter = true });
            _filteredSet.Add(result);
        }

        return result;
    }

    public void ReturnAtEndOfFrame(IRenderTexture rental) {
        _renderTargetsToReturn.Push(rental);
    }

    public void Return(IRenderTexture rental) {
        var store = _filteredSet.Contains(rental) ? _filteredRenderTargets : _renderTargets;
        if (!store.TryGetValue(rental.Size, out var storeList)) {
            storeList = new List<IRenderTexture>(4);
            store.Add(rental.Size, storeList);
        }

        storeList.Add(rental);
    }

    [Access(typeof(DreamViewOverlay))]
    public void HandleEndOfFrame(TimeSpan now) {
        //some render targets need to be kept until the end of the render cycle, so return them here.
        while (_renderTargetsToReturn.TryPop(out var toReturn))
            Return(toReturn);

        _now = now;
        if (++_frame % 60 == 0) {
            FreeIdle(_renderTargets, _lastRented);
            FreeIdle(_filteredRenderTargets, _lastRentedFiltered);
        }
    }

    private void FreeIdle(Dictionary<Vector2i, List<IRenderTexture>> store, Dictionary<Vector2i, TimeSpan> lastRented) {
        List<Vector2i>? idle = null;
        var keep = KeepLonger ? IdleBeforeFreeLong : IdleBeforeFree;
        foreach (var (size, last) in lastRented) {
            if (_now - last > keep)
                (idle ??= new()).Add(size);
        }

        if (idle == null)
            return;

        foreach (var size in idle) {
            lastRented.Remove(size);
            if (!store.Remove(size, out var targets))
                continue;

            foreach (var target in targets) {
                _filteredSet.Remove(target);
                target.Dispose();
            }
        }
    }
}
