"""Render suite: looks TGMC builds that players saw wrong on OD (playtest 2026-12-05)."""
from pathlib import Path

FONTS = Path(__file__).resolve().parents[3] / "scenes" / "runechat" / "fonts"

# TGMC get_alt_image() (order_designation/interactions.dm): an image on the target with the target's appearance,
# no pixel offsets, an outline filter, override on, shown through client.images.
ALT_IMAGE = [
    "var/image/I = image(loc = O)",
    "I.appearance = O.appearance",
    "I.pixel_w = 0", "I.pixel_x = 0", "I.pixel_y = 0", "I.pixel_z = 0",
    "I.dir = O.dir",
    "I.filters = null",
    'I.filters += filter(type = "outline", size = 1, color = "#BEFFFF")',
    "I.override = TRUE",
    "parity_track(I)",
    "if(live_client) live_client.images += I",
]


def build(s):
    s.render()
    human = [
        'var/obj/O = render_x_obj(T, "half")',
        "O.overlays += image(icon = 'small.dmi', icon_state = \"solid\", pixel_x = 8, pixel_y = 8)",
        "O.underlays += image(icon = 'test.dmi', icon_state = \"asym\", pixel_x = -6)",
    ]
    tol = (0.01, 1.0)
    # Pale filter colours as TGMC uses them (COLOR_PULSE_BLUE outline, the runechat plane's shadow)
    s.cell("tgmc filter: outline #BEFFFF", ['var/obj/O = render_x_obj(T, "half")',
                                            'O.filters = filter(type = "outline", size = 2, color = "#BEFFFF")'], tol=tol)
    s.cell("tgmc filter: outline on a KEEP_TOGETHER group", human + [
        "O.appearance_flags = KEEP_TOGETHER", 'O.filters = filter(type = "outline", size = 1, color = "#ffff00")'], tol=tol)
    s.cell("tgmc filter: drop_shadow #8080C0", ['var/obj/O = render_x_obj(T, "half")',
                                                'O.filters = filter(type = "drop_shadow", x = 4, y = -4, size = 0, color = "#8080C0")'], tol=tol)
    s.cell("tgmc order: mob copy", human + ALT_IMAGE, tol=tol)
    s.cell("tgmc order: KEEP_TOGETHER mob copy", human + ["O.appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE"]
           + ALT_IMAGE, tol=tol)
    s.cell("tgmc order: KEEP_TOGETHER mob copy, pixel_x", human + [
        "O.appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE", "O.pixel_x = 6"] + ALT_IMAGE, tol=tol)
    s.cell("tgmc order: mob copy, flash colour", human + ALT_IMAGE + ['I.color = "#9d0b0b"'], tol=tol)
    # The order on a floor: the image copies the turf
    turf = ["var/turf/O = T"]
    s.cell("tgmc order: turf copy", turf + ALT_IMAGE, tol=tol)
    s.cell("tgmc order: turf copy, flash colour", turf + ALT_IMAGE + ['I.color = "#06e2cc"'], tol=tol)
    s.cell("tgmc order: obj on turf, turf copy", ['var/obj/X = render_x_obj(T, "half")'] + turf + ALT_IMAGE, tol=tol)
    # Runechat: maptext on the runechat plane, whose master has TGMC's ambient occlusion shadow
    s.resource("Grand9K_Pixel.ttf", FONTS / "Grand9K_Pixel.ttf")
    s.dm("var/global/tgmc_font = 'Grand9K_Pixel.ttf'")
    chat = [
        "var/obj/O = render_x_obj(T, \"empty\")",
        "O.plane = 30",
        "O.maptext_width = 96", "O.maptext_height = 32", "O.maptext_x = -32",
        "O.maptext = \"<span style='font-family: \\\"Grand9K Pixel\\\"; font-size: 6pt; -dm-text-outline: 1px black; "
        "color: white'><span style='color: #c9a0f0'><span style='text-align: center'>Hello there!</span></span></span>\"",
    ]
    s.cell("tgmc runechat: maptext, no shadow", chat, tol=tol)
    s.cell("tgmc runechat: two lines", [line.replace("Hello there!", "Hello there, two lines of it.")
                                        .replace("O.maptext_height = 32", "O.maptext_height = 40") for line in chat], tol=tol)
    s.cell("tgmc runechat: plane shadow", chat + [
        "var/obj/M = render_x_master(30)",
        'M.filters = filter(type = "drop_shadow", x = 0, y = -2, size = 4, color = "#04080FAA")'], solo=True, tol=tol)
    s.cell("tgmc runechat: obj shadow", ["var/obj/O = render_x_obj(T, \"half\")", "O.plane = 30",
        "var/obj/M = render_x_master(30)",
        'M.filters = filter(type = "drop_shadow", x = 0, y = -2, size = 4, color = "#04080FAA")'], solo=True, tol=tol)

    # Which neighbour turf draws over a turf's spill (same layer, turf order)
    for name, dx, dy in [("east", 16, 0), ("west", -16, 0), ("north", 0, 16), ("south", 0, -16)]:
        s.cell(f"turf order: spill {name}", [
            "var/image/I = image('test.dmi', T, \"solid\", TURF_LAYER)",
            f"I.pixel_x = {dx}", f"I.pixel_y = {dy}",
            "parity_track(I)", "if(live_client) live_client.images += I"], tol=tol)
