"""Vars read from a bare appearance: overlays[i], atom.appearance, image.appearance,
mutable_appearance.appearance. BYOND lets every appearance var be read this way, filters too
(TGMC reads overlay filters). Writes give "Static appearances are not modifiable."

Each source is filled with a known value per var (where its type has the var), then each var is
read with the ':' operator. appbare_sum() prints lists by length and items, and filters and
appearances by their type and name, so no ref ids show up.
"""
from gen import dm_str

HELPERS = r'''
/proc/appbare_set(datum/D, n, v)
	try
		D.vars[n] = v
	catch

/proc/appbare_fill(datum/D, nfilters)
	appbare_set(D, "name", "nm")
	appbare_set(D, "desc", "ds")
	appbare_set(D, "suffix", "sf")
	appbare_set(D, "text", "t")
	appbare_set(D, "icon", 'test.dmi')
	appbare_set(D, "icon_state", "grad")
	appbare_set(D, "dir", EAST)
	appbare_set(D, "pixel_x", 3)
	appbare_set(D, "pixel_y", -2)
	appbare_set(D, "pixel_w", 5)
	appbare_set(D, "pixel_z", 6)
	appbare_set(D, "color", "#ff0000")
	appbare_set(D, "alpha", 120)
	appbare_set(D, "layer", 7)
	appbare_set(D, "plane", 2)
	appbare_set(D, "invisibility", 4)
	appbare_set(D, "opacity", 1)
	appbare_set(D, "density", 1)
	appbare_set(D, "luminosity", 2)
	appbare_set(D, "gender", "female")
	appbare_set(D, "mouse_opacity", 2)
	appbare_set(D, "mouse_over_pointer", 1)
	appbare_set(D, "mouse_drag_pointer", 2)
	appbare_set(D, "mouse_drop_pointer", 3)
	appbare_set(D, "mouse_drop_zone", 1)
	appbare_set(D, "blend_mode", BLEND_ADD)
	appbare_set(D, "appearance_flags", KEEP_TOGETHER | RESET_COLOR)
	appbare_set(D, "render_source", "rs")
	appbare_set(D, "render_target", "rt")
	appbare_set(D, "vis_flags", VIS_INHERIT_ICON)
	appbare_set(D, "maptext", "mt")
	appbare_set(D, "maptext_x", 1)
	appbare_set(D, "maptext_y", 2)
	appbare_set(D, "maptext_width", 64)
	appbare_set(D, "maptext_height", 48)
	appbare_set(D, "transform", matrix(2, 0, 0, 0, 2, 0))
	appbare_set(D, "screen_loc", "2,3")
	appbare_set(D, "glide_size", 4)
	appbare_set(D, "override", 1)
	var/list/F = list()
	if(nfilters >= 1)
		F += filter(type = "blur", size = 2, name = "b")
	if(nfilters >= 2)
		F += filter(type = "drop_shadow", x = 3, y = -1, size = 1, name = "ds")
	appbare_set(D, "filters", F)
	return D

/proc/appbare_one(x)
	if(isnull(x) || isnum(x) || istext(x) || ispath(x) || istype(x, /matrix))
		return parity_canon(x)
	if(isfile(x) || istype(x, /icon))
		return "icon:[x]"
	try
		return "o:[x:type]/[x:name]"
	catch(var/exception/e)
		return "o:? ([e.name])"

/proc/appbare_sum(v)
	if(islist(v))
		var/list/L = v
		var/list/parts = list()
		for(var/x in L)
			parts += appbare_one(x)
		return "L len=[L.len] \[[jointext(parts, ", ")]\]"
	return appbare_one(v)

/datum/appbare_fnames
	var/size
	var/x
	var/y
	var/override
	var/particles
	var/vis_flags
	var/pixel_w
	var/pixel_z
'''

OBJ = "var/obj/O = parity_track(new /obj(locate(1, 1, 1)))"


def src_lines(kind, nfilters=2):
    """Lines that end with var/A holding a bare appearance."""
    if kind == "overlay":
        return [OBJ, "var/image/I = image('test.dmi', \"solid\")", f"appbare_fill(I, {nfilters})",
                "O.overlays += I", "var/A = O.overlays[1]"]
    if kind == "atom":
        return [OBJ, f"appbare_fill(O, {nfilters})", "var/A = O.appearance"]
    if kind == "plain":
        return [OBJ, "var/A = O.appearance"]
    if kind == "image":
        return ["var/image/I = image('test.dmi', \"solid\")", f"appbare_fill(I, {nfilters})", "var/A = I.appearance"]
    if kind == "ma":
        return ["var/mutable_appearance/M = new", f"appbare_fill(M, {nfilters})", "var/A = M.appearance"]
    raise ValueError(kind)


KINDS = ["overlay", "atom", "plain", "image", "ma"]

VARS = ["name", "desc", "suffix", "text", "icon", "icon_state", "dir", "pixel_x", "pixel_y", "pixel_w",
        "pixel_z", "icon_w", "icon_z", "color", "alpha", "layer", "plane", "invisibility", "opacity",
        "density", "luminosity", "gender", "mouse_opacity", "mouse_over_pointer", "mouse_drag_pointer",
        "mouse_drop_pointer", "mouse_drop_zone", "blend_mode", "appearance_flags", "render_source",
        "render_target", "vis_flags", "maptext", "maptext_x", "maptext_y", "maptext_width",
        "maptext_height", "transform", "screen_loc", "glide_size", "override", "overlays", "underlays",
        "filters", "verbs", "vis_contents", "particles", "animate_movement", "type", "parent_type",
        "loc", "x", "tag", "contents", "vars"]


def build(s):
    s.dm(HELPERS)
    for kind in KINDS:
        for v in VARS:
            s.body("appbare.var", src_lines(kind), f"appbare_sum(A:{v})")

    # filters: kind of value, length, items, filter fields, for 0, 1 and 2 filters
    for kind in ["overlay", "atom", "image", "ma"]:
        for n in (0, 1, 2):
            src = src_lines(kind, n)
            s.body("appbare.filters", src, "islist(A:filters)")
            s.body("appbare.filters", src + ["var/list/L = A:filters"], "L.len")
            s.body("appbare.filters", src + ["var/list/L = A:filters"], "length(L)")
            s.body("appbare.filters", src + ["var/list/L = A:filters", "var/list/R = list()",
                                             "for(var/F in L)", "\tR += F:type"], "R")
        src = src_lines(kind, 2)
        s.body("appbare.filters", src + ["var/list/L = A:filters", "var/F = L[1]"], "list(F:type, F:size, F:name)")
        s.body("appbare.filters", src + ["var/list/L = A:filters", "var/F = L[2]"], "list(F:type, F:x, F:y, F:size, F:name)")
        s.body("appbare.filters", src + ["var/list/L = A:filters", "var/F = L[\"ds\"]"], "appbare_sum(F)")
        s.body("appbare.filters", src + ["var/list/L = A:filters", "var/F = L[\"none\"]"], "appbare_sum(F)")
        s.body("appbare.filters", src + ["var/list/L = A:filters"], "appbare_sum(L[3])")
        s.body("appbare.filters", src, "A:filters == A:filters")
        s.body("appbare.filters", src, "A:filters ~= A:filters")
        s.body("appbare.filters", src + ["var/list/L = A:filters"], "L.type")
        # Is the list a copy? Change it, then read again
        s.body("appbare.filters", src + ["var/list/L = A:filters", "L += filter(type = \"blur\", size = 5)"],
               "list(length(L), length(A:filters))")
        s.body("appbare.filters", src + ["var/list/L = A:filters", "L.Cut()"], "list(length(L), length(A:filters))")
        s.body("appbare.filters", src + ["var/list/L = A:filters", "var/F = L[1]", "F:size = 9"],
               "list(F:size, A:filters[1]:size)")
        # Writes to the appearance
        s.body("appbare.filters", src + ["A:filters = null"], "length(A:filters)")
        s.body("appbare.filters", src + ["A:filters += filter(type = \"blur\", size = 5)"], "length(A:filters)")
        s.body("appbare.filters", src + ["A:filters = filter(type = \"blur\", size = 5)"], "length(A:filters)")

    # A mutable_appearance's filters go with its appearance
    MAF = ["var/mutable_appearance/M = new", "M.filters += filter(type = \"blur\", size = 3)"]
    s.body("appbare.mafilters", MAF, "length(M.filters)")
    s.body("appbare.mafilters", MAF + [OBJ, "O.overlays += M", "var/A = O.overlays[1]"], "appbare_sum(A:filters)")
    s.body("appbare.mafilters", MAF + [OBJ, "O.appearance = M"], "appbare_sum(O.filters)")
    s.body("appbare.mafilters", MAF + [OBJ, "var/image/I = image(M)"], "appbare_sum(I.filters)")
    s.body("appbare.mafilters", ["var/image/X = image('test.dmi', \"grad\")", "var/mutable_appearance/M = new",
                                 "M.overlays += X"] + MAF[1:], "list(length(M.overlays), M.overlays[1] == X, length(M.filters))")
    s.body("appbare.mafilters", [OBJ, "O.filters = filter(type = \"blur\", size = 3)", "var/mutable_appearance/M = new(O)"],
           "appbare_sum(M.filters)")
    s.body("appbare.mafilters", [OBJ, "O.filters = filter(type = \"blur\", size = 3)", "var/mutable_appearance/M = new(O)",
                                 "M.filters = null"], "list(length(M.filters), length(O.filters))")
    s.body("appbare.mafilters", MAF + ["M.filters -= M.filters[1]"], "length(M.filters)")
    s.body("appbare.mafilters", MAF + ["var/F = M.filters[1]", "F:size = 7"], "M.filters[1]:size")

    # Writes to other vars of a bare appearance
    for kind in ["overlay", "atom", "image", "ma"]:
        src = src_lines(kind)
        for v, val in [("name", '"x"'), ("alpha", "5"), ("icon_state", '"solid"'), ("overlays", "null"),
                       ("transform", "null"), ("color", '"#00ff00"'), ("density", "0"), ("render_target", '"q"')]:
            s.body("appbare.write", src + [f"A:{v} = {val}"], f"appbare_sum(A:{v})")
        s.body("appbare.write", src + ["A:overlays += 'test.dmi'"], "length(A:overlays)")
        s.body("appbare.write", src + ["var/matrix/T = A:transform", "T.Scale(3)"], "A:transform")
        s.body("appbare.write", src + ["var/list/L = A:overlays", "L += 'test.dmi'"], "list(length(L), length(A:overlays))")
