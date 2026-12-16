using System.Globalization;
using System.Text;
using OpenDreamShared.Rendering;

namespace OpenDreamClient.Rendering;

// Test probe "lights": every engine light entity this client has and every light layer's sources, as text lines, so a
// test can count lights left at an old place (a shuttle's launch spot) against lights that moved.
internal sealed partial class DreamViewOverlay {
    private static string F(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    public List<object?> ProbeLights() {
        var lines = new List<object?>();
        var query = _entityManager.AllEntityQueryEnumerator<DreamLightComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var light, out var xform)) {
            var world = _transformSystem.GetWorldPosition(xform);
            var drawn = "-";
            if (!light.Dynamic && xform.MapID == _currentLightEyeMap && StaticLightPlace(light, xform, out var center, out _))
                drawn = F(center.X) + "," + F(center.Y);
            lines.Add($"L {uid.Id} parent={xform.ParentUid.Id} grid={xform.GridUid?.Id ?? 0} map={xform.MapID} " +
                      $"world={F(world.X)},{F(world.Y)} local={F(xform.LocalPosition.X)},{F(xform.LocalPosition.Y)} " +
                      $"dyn={(light.Dynamic ? 1 : 0)} range={F(light.Range)} power={F(light.Power)} drawn={drawn}");
        }

        foreach (var (gridUid, layer) in _lightLayers) {
            var sb = new StringBuilder();
            foreach (var s in layer.Sources) {
                sb.Append(s.Tile.X).Append(',').Append(s.Tile.Y).Append(s.Cross ? "c" : "").Append(';');
            }

            // The tiles the light is drawn on (od_light_tile) in the field
            if (_entityManager.TryGetComponent<DreamLightMaskComponent>(gridUid, out var mask) && mask.HasMask) {
                var lit = new StringBuilder();
                var box = layer.FieldBox;
                for (var x = box.Left; x <= box.Right; x++) {
                    for (var y = box.Bottom; y <= box.Top; y++) {
                        if (mask.Lit(x, y))
                            lit.Append(x).Append(',').Append(y).Append(';');
                    }
                }

                lines.Add($"M grid={gridUid.Id} z={layer.Z} lit={lit}");
            }

            lines.Add($"Y grid={gridUid.Id} map={layer.Map} z={layer.Z} ready={(layer.Ready ? 1 : 0)} used={(layer.UsedThisFrame ? 1 : 0)} " +
                      $"sources={layer.Sources.Count} pixel={layer.Pixel.Count} field={layer.FieldBox.Left},{layer.FieldBox.Bottom}," +
                      $"{layer.FieldBox.Right},{layer.FieldBox.Top} src={sb}");
        }

        lines.Add($"E eyegrid={_currentLightEyeGrid.Id} eyemap={_currentLightEyeMap} lights14={_lights14.Count} dyn={_dynamicLights.Count}");
        return lines;
    }
}
