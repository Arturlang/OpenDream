// /tg/ blood on items (G6, playtest 2026-12-05: "blood/effect overlays on clothes break item sprites").
// code/datums/elements/decals/blood.dm: the item gets KEEP_TOGETHER and an overlay "itemblood" with
// BLEND_INSET_OVERLAY, RESET_COLOR, a blood colour and a scale. An item coloured by a colour filter
// (code/game/atom/atom_color.dm) also gets a render_target, and the blood overlay KEEP_APART and an alpha mask
// filter with that render target as its source. Left to right: the coat, with blood, coloured by var color with
// blood, coloured by a colour filter with blood.
/world
	view = "5x3"
	maxx = 5
	maxy = 3
	maxz = 1

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/obj/item
	icon = 'labcoat.dmi'
	icon_state = "labcoat"

/proc/blood_overlay(obj/item/I, uses_filter)
	I.appearance_flags |= KEEP_TOGETHER
	var/mutable_appearance/splatter = new
	splatter.icon = 'blood.dmi'
	splatter.icon_state = "itemblood"
	splatter.appearance_flags = RESET_COLOR
	splatter.transform = splatter.transform.Scale(1, 1)
	splatter.blend_mode = BLEND_INSET_OVERLAY
	splatter.color = "#a10808"
	if(uses_filter)
		splatter.appearance_flags |= KEEP_APART
		if(!I.render_target)
			I.render_target = "blood_target_[ref(I)]"
		splatter.filters += filter(type = "alpha", render_source = I.render_target)
	I.overlays += splatter

/mob/Login()
	..()
	loc = locate(3, 1, 1)
	new /obj/item(locate(1, 2, 1))
	blood_overlay(new /obj/item(locate(2, 2, 1)), FALSE)
	var/obj/item/C = new(locate(3, 2, 1))
	C.color = "#6080ff"
	blood_overlay(C, FALSE)
	var/obj/item/F = new(locate(4, 2, 1))
	F.filters += filter(type = "color", color = list(0.3, 0.3, 1, 0.3, 0.6, 0.3, 0.3, 0.3, 0.3), space = FILTER_COLOR_RGB)
	F.appearance_flags |= KEEP_TOGETHER
	blood_overlay(F, TRUE)
