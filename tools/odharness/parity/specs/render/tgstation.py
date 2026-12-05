"""Render suite: looks /tg/station builds that players saw wrong on OD (playtest 2026-12-05)."""
from pathlib import Path

SCENE = Path(__file__).resolve().parents[3] / "scenes" / "itemblood"

# code/datums/elements/decals/blood.dm: the item gets KEEP_TOGETHER, the blood an inset overlay with RESET_COLOR
BLOOD = [
    "O.appearance_flags |= KEEP_TOGETHER",
    "var/mutable_appearance/B = new",
    "B.icon = 'blood.dmi'",
    'B.icon_state = "itemblood"',
    "B.appearance_flags = RESET_COLOR",
    "B.blend_mode = BLEND_INSET_OVERLAY",
    'B.color = "#a10808"',
]
COAT = ["var/obj/O = render_x_obj(T, \"labcoat\", 'labcoat.dmi')"]


def build(s):
    s.render()
    s.resource("blood.dmi", SCENE / "blood.dmi")
    s.resource("labcoat.dmi", SCENE / "labcoat.dmi")
    tol = (0.01, 1.0)
    s.cell("tg blood: item", COAT + BLOOD + ["O.overlays += B"], tol=tol)
    s.cell("tg blood: coloured item", COAT + ['O.color = "#6080ff"'] + BLOOD + ["O.overlays += B"], tol=tol)
    # An item coloured by a colour filter: a render target, and the blood cut out by an alpha mask of it
    s.cell("tg blood: colour filter item, alpha mask", COAT + [
        'O.filters += filter(type = "color", color = list(0.3, 0.3, 1, 0.3, 0.6, 0.3, 0.3, 0.3, 0.3))'] + BLOOD + [
        "B.appearance_flags |= KEEP_APART",
        'O.render_target = "blood_target_[ref(O)]"',
        'B.filters += filter(type = "alpha", render_source = O.render_target)',
        "O.overlays += B"], tol=tol)
    # Not in a keep-together group
    s.cell("tg blood: inset overlay, no KEEP_TOGETHER", COAT + BLOOD[1:] + ["O.overlays += B"], tol=tol)
    # Not checked: on a half-transparent part of the group BYOND draws the overlay's colour at its own alpha (not
    # times the group's alpha) and keeps the group's alpha; a GL blend cannot do that. OD scales it by the group's
    # alpha (test.dmi "alpha": 2.1% px differ, mean 0.6). Opaque item pixels are equal.
