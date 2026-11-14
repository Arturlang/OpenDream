// Overlays on float layers (below 0) draw in layer order, not list order. TGMC dresses a mob before it adds the
// body overlay (-28), so in list order the body came last; with a FLOAT_LAYER (-1) overlay in the mix, OD's sort
// put the body over the gloves (-21) and boots (-22). Field commanders spawned with bare hands and feet.
// Each overlay is offset 4 px more than the one before it in the list, so a screenshot shows which is on top.
// Expected draw order (bottom first): base icon, body -28, uniform -24, gloves -21, float1 -1.

/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	icon_size = 32

/mob
	icon = 'cards.dmi'
	icon_state = "base"

/proc/card(state, layer, offset)
	var/mutable_appearance/M = new
	M.icon = 'cards.dmi'
	M.icon_state = state
	M.layer = layer
	M.pixel_x = offset
	M.pixel_y = offset
	return M

/mob/Login()
	..()
	loc = locate(3, 3, 1)
	// List order as TGMC builds it: dressed first, then a float overlay, then the body last
	overlays += card("gloves", -21, 4)
	overlays += card("uniform", -24, 8)
	overlays += card("float1", FLOAT_LAYER, 12)
	overlays += card("body", -28, 16)
