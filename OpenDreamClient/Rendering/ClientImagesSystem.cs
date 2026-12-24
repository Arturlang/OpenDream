using System.Diagnostics.CodeAnalysis;
using OpenDreamShared.Rendering;

namespace OpenDreamClient.Rendering;

internal sealed partial class ClientImagesSystem : SharedClientImagesSystem {
    [Dependency] private IEntityManager _entityManager = default!;

    private readonly Dictionary<Vector3, List<NetEntity>> _turfClientImages = new();
    private readonly Dictionary<EntityUid, List<NetEntity>> _amClientImages = new();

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

    private void OnAddClientImage(ClientImageOp e) {
        EntityUid ent = _entityManager.GetEntity(e.AttachedEntity);
        if (ent == EntityUid.Invalid) {
            MarkTurf(e.TurfCoords);
            if (!_turfClientImages.TryGetValue(e.TurfCoords, out var iconList))
                iconList = new List<NetEntity>();
            iconList.Add(e.ImageEntity);
            _turfClientImages[e.TurfCoords] = iconList;
        } else {
            SpriteChanges.Entity(ent, SpriteChanges.Source.Image);
            if (!_amClientImages.TryGetValue(ent, out var iconList))
                iconList = new List<NetEntity>();
            iconList.Add(e.ImageEntity);
            _amClientImages[ent] = iconList;
        }
    }

    private void OnRemoveClientImage(ClientImageOp e) {
        EntityUid ent = _entityManager.GetEntity(e.AttachedEntity);
        if (ent == EntityUid.Invalid) {
            MarkTurf(e.TurfCoords);
            if (!_turfClientImages.TryGetValue(e.TurfCoords, out var iconList))
                return;
            iconList.Remove(e.ImageEntity);
            if (iconList.Count == 0)
                _turfClientImages.Remove(e.TurfCoords);
        } else {
            SpriteChanges.Entity(ent, SpriteChanges.Source.Image);
            if (!_amClientImages.TryGetValue(ent, out var iconList))
                return;
            iconList.Remove(e.ImageEntity);
            if (iconList.Count == 0)
                _amClientImages.Remove(ent);
        }
    }
}
