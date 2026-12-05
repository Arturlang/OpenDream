"""Render suite: looks TGMC builds that players saw wrong on OD (playtest 2026-12-05)."""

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
    # Which neighbour turf draws over a turf's spill (same layer, turf order)
    for name, dx, dy in [("east", 16, 0), ("west", -16, 0), ("north", 0, 16), ("south", 0, -16)]:
        s.cell(f"turf order: spill {name}", [
            "var/image/I = image('test.dmi', T, \"solid\", TURF_LAYER)",
            f"I.pixel_x = {dx}", f"I.pixel_y = {dy}",
            "parity_track(I)", "if(live_client) live_client.images += I"], tol=tol)
