using System.Diagnostics.CodeAnalysis;
using OpenDreamShared.Rendering;

namespace OpenDreamClient.Rendering;

internal sealed partial class ClientImagesSystem : SharedClientImagesSystem {
    [Dependency] private IEntityManager _entityManager = default!;

    private readonly Dictionary<Vector3, List<NetEntity>> _turfClientImages = new();
    private readonly Dictionary<EntityUid, List<NetEntity>> _amClientImages = new();
    // Images on atoms the client doesn't have, because they're out of view or on another level
    private readonly Dictionary<NetEntity, List<NetEntity>> _waitingImages = new();

    public override void Initialize() {
        SubscribeNetworkEvent<ClientImagesEvent>(OnClientImages);
    }

    private void OnClientImages(ClientImagesEvent e) {
        foreach (var op in e.Ops) {
            if (op.Add)
                OnAddClientImage(op);
            else
                OnRemoveClientImage(op);
        }
    }

    public override void Shutdown() {
        _turfClientImages.Clear();
        _amClientImages.Clear();
        _waitingImages.Clear();
    }

    /// <summary>Test probe: each holder (entity or turf) and its image entities</summary>
    public IEnumerable<(string Holder, List<NetEntity> Images)> TestDescribe() {
        foreach (var (uid, list) in _amClientImages)
            yield return ($"entity:{uid}", list);
        foreach (var (turf, list) in _turfClientImages)
            yield return ($"turf:{turf.X},{turf.Y},{turf.Z}", list);
    }

    public bool TryGetClientImages(EntityUid entity, Vector3? tileCoords, [NotNullWhen(true)] out List<NetEntity>? result) {
        if(entity == EntityUid.Invalid && tileCoords is not null) {
            if (!_turfClientImages.TryGetValue(tileCoords.Value, out result))
                return false;
        } else {
            if (!_amClientImages.TryGetValue(entity, out result))
                return false;
        }

        return result.Count > 0;
    }

    private static void MarkTurf(Vector3 turf) =>
        TileMarks.Shared.Mark(new Vector2i((int)turf.X, (int)turf.Y), (int)turf.Z);

    /// <summary>Attaches the images that were waiting for this atom</summary>
    public void HolderAdded(EntityUid holder) {
        if (_waitingImages.Count > 0 && _waitingImages.Remove(GetNetEntity(holder), out var images))
            _amClientImages[holder] = images;
    }

    /// <summary>Saves the atom's images, since a full state can recreate it as a new entity</summary>
    public void HolderRemoved(EntityUid holder) {
        if (_amClientImages.Remove(holder, out var images) && GetNetEntity(holder) is { Valid: true } netHolder)
            _waitingImages[netHolder] = images;
    }

    private void OnAddClientImage(ClientImageOp e) {
        if (!e.AttachedEntity.IsValid()) {
            MarkTurf(e.TurfCoords);
            AddTo(_turfClientImages, e.TurfCoords, e.ImageEntity);
        } else if (_entityManager.TryGetEntity(e.AttachedEntity, out var holder)) {
            SpriteChanges.Entity(holder.Value, SpriteChanges.Source.Image);
            AddTo(_amClientImages, holder.Value, e.ImageEntity);
        } else {
            AddTo(_waitingImages, e.AttachedEntity, e.ImageEntity);
        }
    }

    private void OnRemoveClientImage(ClientImageOp e) {
        if (!e.AttachedEntity.IsValid()) {
            MarkTurf(e.TurfCoords);
            RemoveFrom(_turfClientImages, e.TurfCoords, e.ImageEntity);
        } else if (_entityManager.TryGetEntity(e.AttachedEntity, out var holder)) {
            SpriteChanges.Entity(holder.Value, SpriteChanges.Source.Image);
            RemoveFrom(_amClientImages, holder.Value, e.ImageEntity);
        } else {
            RemoveFrom(_waitingImages, e.AttachedEntity, e.ImageEntity);
        }
    }

    private static void AddTo<T>(Dictionary<T, List<NetEntity>> holders, T holder, NetEntity image) where T : notnull {
        if (!holders.TryGetValue(holder, out var images))
            holders[holder] = images = new List<NetEntity>();
        images.Add(image);
    }

    private static void RemoveFrom<T>(Dictionary<T, List<NetEntity>> holders, T holder, NetEntity image) where T : notnull {
        if (!holders.TryGetValue(holder, out var images))
            return;
        images.Remove(image);
        if (images.Count == 0)
            holders.Remove(holder);
    }
}
