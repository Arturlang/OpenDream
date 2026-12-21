using System.Security.Cryptography;
using System.Text;
using OpenDreamRuntime.Procs.Native;
using OpenDreamRuntime.Rendering;
using OpenDreamRuntime.Resources;
using OpenDreamShared.Dream;
using Robust.Shared.Map;

namespace OpenDreamRuntime.Objects.Types;

public sealed class DreamObjectClient : DreamObject {
    public readonly DreamConnection Connection;
    public readonly ClientScreenList Screen;
    public readonly ClientImagesList Images;
    public readonly ClientVerbsList ClientVerbs;
    public ViewRange View { get; private set; }

    /// <summary>client.view as DM last set it (null: never set)</summary>
    private DreamValue _viewValue = DreamValue.Null;
    public bool ShowPopupMenus { get; private set; } = true;
    /// <summary>The frame rate the client draws at; 0 = the world's (BYOND). client.tick_lag is 10 / fps.</summary>
    public int Fps => (int)MathF.Round(_fps);
    private float _fps;
    public IconResource? CursorIcon;

    /// <summary>client.color as a color matrix, applied to the whole view</summary>
    public ColorMatrix Color { get; private set; } = ColorMatrix.Identity;

    /// <summary>
    /// client.computer_id, and the computer_id world.IsBanned() gets: a number from the key, as text. Not secure: a
    /// player who types another name gets another id (RT's HWId is Windows only and not trusted either).
    /// </summary>
    public static string ComputerIdOf(string key) {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes(key));
        // The first 15 hex digits fit in a 64-bit number; decimal text, as BYOND's
        var hex = Convert.ToHexString(hash).ToLowerInvariant().Substring(0, 15);
        return long.Parse(hex, System.Globalization.NumberStyles.HexNumber).ToString();
    }

    public DreamObjectClient(DreamObjectDefinition objectDefinition, DreamConnection connection, ServerScreenOverlaySystem? screenOverlaySystem, ServerClientImagesSystem? clientImagesSystem) : base(objectDefinition) {
        Connection = connection;
        Screen = new(ObjectTree, screenOverlaySystem, Connection);
        ClientVerbs = new(ObjectTree, this);
        Images = new(ObjectTree, clientImagesSystem, Connection);

        DreamManager.Clients.Add(this);

        View = DreamManager.WorldInstance.DefaultView;
        if (objectDefinition.Variables["fps"].TryGetValueAsFloat(out var fps) && fps > 0)
            _fps = fps;
        else if (objectDefinition.Variables["tick_lag"].TryGetValueAsFloat(out var tickLag) && tickLag > 0)
            _fps = 10f / tickLag;
    }

    /// <summary>
    /// Holds client.pixel_x/y/w/z in its appearance, so animate(client, pixel_x = ...) runs on the client as for an
    /// atom. Not on the map and not drawn: the client moves its view by these offsets. Made on first use.
    /// </summary>
    public EntityUid PixelEntity { get; private set; } = EntityUid.Invalid;
    public DMISpriteComponent? PixelSprite { get; private set; }

    private static readonly string[] PixelVars = ["pixel_x", "pixel_y", "pixel_w", "pixel_z"];

    public static bool IsPixelVar(string varName) => Array.IndexOf(PixelVars, varName) >= 0;

    /// <summary>The pixel entity, made if needed. Null with no sprite system (DM unit tests).</summary>
    public DMISpriteComponent? GetOrCreatePixelSprite() {
        if (PixelSprite != null || AppearanceSystem == null)
            return PixelSprite;

        PixelEntity = EntityManager.Spawn(null, new MapCoordinates(0, 0, MapId.Nullspace));
        PixelSprite = EntityManager.AddComponent<DMISpriteComponent>(PixelEntity);
        using (var appearance = MutableAppearance.Get()) {
            foreach (var name in PixelVars)
                AtomManager.SetAppearanceVar(appearance, name, base.TryGetVar(name, out var v) ? v : new DreamValue(0));
            AtomManager.SetSpriteAppearance(new(PixelEntity, PixelSprite), appearance);
        }

        if (Connection.Session != null)
            PvsOverrideSystem?.AddSessionOverride(PixelEntity, Connection.Session);
        Connection.QueueClientInfoUpdate();
        return PixelSprite;
    }

    private float PixelVar(string name) =>
        base.TryGetVar(name, out var v) && v.TryGetValueAsFloat(out var f) ? f : 0;

    public void UpdatePvsView() {
        if (AppearanceSystem == null)
            return;

        Connection.UpdatePvsView(new(PixelVar("pixel_x") + PixelVar("pixel_w"), PixelVar("pixel_y") + PixelVar("pixel_z")));
    }

    protected override void HandleDeletion() {
        if (PixelEntity != EntityUid.Invalid) {
            EntityManager.DeleteEntity(PixelEntity);
            PixelEntity = EntityUid.Invalid;
            PixelSprite = null;
        }

        Connection.Session?.Channel.Disconnect("Your client object was deleted");
        DreamManager.Clients.Remove(this);

        Screen.DecRef();
        ClientVerbs.DecRef();
        Images.DecRef();

        base.HandleDeletion();
    }

    protected override bool TryGetVar(string varName, out DreamValue value) {
        switch (varName) {
            case "ckey":
                value = new(DreamProcNativeHelpers.Ckey(Connection.Key));
                return true;
            case "key":
                value = new(Connection.Key);
                return true;
            case "mob":
                Connection.Mob?.IncRef();
                value = new(Connection.Mob);
                return true;
            case "statobj":
                Connection.StatObj.IncRef();
                value = Connection.StatObj;
                return true;
            case "eye":
                Connection.Eye?.IncRef();
                value = new(Connection.Eye);
                return true;
            case "fps":
                value = new DreamValue(_fps);
                return true;
            case "tick_lag":
                value = new DreamValue(_fps > 0 ? 10f / _fps : 0f);
                return true;
            case "view":
                if (!_viewValue.IsNull) {
                    value = _viewValue;
                    return true;
                }

                // Never set: number if square & centerable, string representation otherwise
                if (View is { IsSquare: true, IsCenterable: true }) {
                    value = new DreamValue(View.Range);
                } else {
                    value = new DreamValue(View.ToString());
                }

                return true;
            case "computer_id":
                value = new(ComputerIdOf(Connection.Key));
                return true;
            case "address":
                // TODO: Session could be null if this is gotten from /mob/Logout() or /client/Del()
                // BYOND's behavior there needs tested
                value = new(Connection.Session!.Channel.RemoteEndPoint.Address.ToString());
                return true;
            case "inactivity":
                value = new(0); // TODO
                return true;
            case "timezone":
                value = new(0); // TODO
                return true;
            case "statpanel":
                value = Connection.SelectedStatPanel is null ? DreamValue.Null : new(Connection.SelectedStatPanel);
                return true;
            case "connection":
                value = new("seeker");
                return true;
            case "screen":
                Screen.IncRef();
                value = new(Screen);
                return true;
            case "verbs":
                ClientVerbs.IncRef();
                value = new(ClientVerbs);
                return true;
            case "show_popup_menus":
                value = new(ShowPopupMenus ? 1 : 0);
                return true;
            case "images":
                Images.IncRef();
                value = new(Images);
                return true;
            case "mouse_pointer_icon":
                value = CursorIcon is null ? DreamValue.Null : new(CursorIcon);
                return true;
            case "pixel_x" or "pixel_y" or "pixel_w" or "pixel_z" when PixelSprite?.Appearance is { } pixelAppearance:
                value = AtomManager.GetAppearanceVar(pixelAppearance, varName);
                return true;
            default:
                return base.TryGetVar(varName, out value);
        }
    }

    protected override void SetVar(string varName, DreamValue value) {
        switch (varName) {
            case "mob": {
                value.TryGetValueAsDreamObject<DreamObjectMob>(out var newMob);

                Connection.Mob = newMob;
                break;
            }
            case "statobj":
                value.IncRef();
                Connection.StatObj.DecRef();
                Connection.StatObj = value;
                break;
            case "eye": {
                value.TryGetValueAsDreamObject<DreamObjectAtom>(out var newEye);
                if (newEye is not (DreamObjectMovable or DreamObjectTurf or null)) {
                    throw new DMException($"Cannot set eye to {value}");
                }

                newEye?.IncRef();
                Connection.Eye?.DecRef();
                Connection.Eye = newEye;
                break;
            }
            case "view": {
                // BYOND: a text view reads back as the same text, a square "15x15" too; others are a runtime error
                if (value.TryGetValueAsInteger(out var viewInt)) {
                    View = new(viewInt);
                } else if (value.TryGetValueAsString(out var viewStr)) {
                    try {
                        View = new(viewStr);
                    } catch (Exception) {
                        throw new DMException("invalid view size");
                    }
                } else {
                    throw new DMException("invalid view size");
                }

                _viewValue = value;

                UpdatePvsView();
                Connection.QueueClientInfoUpdate();
                break;
            }
            case "fps": {
                value.TryGetValueAsFloat(out var fps);
                _fps = Math.Max(fps, 0);
                Connection.QueueClientInfoUpdate();
                break;
            }
            case "tick_lag": { // The same value as fps, in deciseconds a frame (Goonstation sets only this)
                value.TryGetValueAsFloat(out var tickLag);
                _fps = tickLag > 0 ? 10f / tickLag : 0;
                Connection.QueueClientInfoUpdate();
                break;
            }
            case "show_popup_menus": {
                // TODO: See what BYOND does with non-integer values. Per the ref only 0 should disable, but this needs to be verified.
                if (value.TryGetValueAsInteger(out var viewInt) && viewInt == 0) {
                    ShowPopupMenus = false;
                } else {
                    ShowPopupMenus = true;
                }

                Connection.QueueClientInfoUpdate();
                break;
            }
            case "screen": {
                Screen.Cut();

                if (value.TryGetValueAsDreamList(out var valueList)) {
                    foreach (DreamValue screenValue in valueList.EnumerateValues()) {
                        Screen.AddValue(screenValue);
                    }
                } else if (!value.IsNull) {
                    Screen.AddValue(value);
                }

                break;
            }
            case "images": {
                Images.Cut();

                if (value.TryGetValueAsDreamList(out var valueList)) {
                    foreach (DreamValue screenValue in valueList.EnumerateValues()) {
                        Images.AddValue(screenValue);
                    }
                } else if (!value.IsNull) {
                    Images.AddValue(value);
                }

                break;
            }
            case "verbs": {
                ClientVerbs.Cut();

                if (value.TryGetValueAsDreamList(out var valueList)) {
                    foreach (DreamValue verbValue in valueList.EnumerateValues()) {
                        ClientVerbs.AddValue(verbValue);
                    }
                } else {
                    ClientVerbs.AddValue(value);
                }

                break;
            }
            case "statpanel":
                if (!value.TryGetValueAsString(out var statPanel))
                    return;

                Connection.SelectedStatPanel = statPanel;
                break;
            case "mouse_pointer_icon":
                //resolve the value to an icon file
                if (value.TryGetValueAsDreamResource(out var iconResource) && iconResource is IconResource resource)
                    CursorIcon = resource;
                else
                    CursorIcon = null;

                Connection.QueueClientInfoUpdate();
                break;
            case "color": {
                // A color or a color matrix list. Anything else is no color.
                if (value.TryGetValueAsString(out var colorString) && ColorHelpers.TryParseColor(colorString, out var color))
                    Color = new ColorMatrix(color);
                else if (value.TryGetValueAsDreamList(out var colorList) && DreamProcNativeHelpers.TryParseColorMatrix(colorList, out var matrix))
                    Color = matrix;
                else
                    Color = ColorMatrix.Identity;

                base.SetVar(varName, value);
                Connection.QueueClientInfoUpdate();
                break;
            }
            case "pixel_x" or "pixel_y" or "pixel_w" or "pixel_z": {
                base.SetVar(varName, value.TryGetValueAsFloat(out var px) ? new DreamValue(px) : new DreamValue(0));
                if (GetOrCreatePixelSprite() is { Appearance: { } old } sprite) {
                    using var appearance = old.ToMutable();
                    AtomManager.SetAppearanceVar(appearance, varName, value);
                    AtomManager.SetSpriteAppearance(new(PixelEntity, sprite), appearance);
                }

                UpdatePvsView();
                break;
            }
            default:
                base.SetVar(varName, value);
                break;
        }
    }

    public override void OperatorOutput(DreamValue b) {
        Connection.OutputDreamValue(b);
    }
}
