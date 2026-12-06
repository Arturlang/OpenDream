// An overlay with render_target "*name" feeds an alpha mask filter on its own parent (TGMC: the Send Order
// mugshot, T2; hologram scanlines, makeHologram). mask.dmi "announcement" is TGMC's mask: opaque at x 6..26,
// the top 18 rows of 32.
// A (2,7): orange square, masked.
// B (6,7): the same, scaled 3 (the mask overlay has RESET_TRANSFORM, as TGMC's APPEARANCE_UI).
// C (2,3): TGMC custom_mugshot: a screen object, in its vis_contents a KEEP_TOGETHER holder on another plane,
//    on that an overlay copied from a KEEP_TOGETHER mob (TGMC: a body icon and overlays), scaled 3, pixel_x 17, with the mask.
// D (map, 8,5): the same as A on a map object.
// OD put the main icon of a KEEP_TOGETHER group off the centre of the group texture (the size was rounded up on
// one side), and the mask is put on that centre: the mask missed the mugshot and it was not drawn.

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor_b"

/atom/movable/screen
	mouse_opacity = 0
	plane = 5

/mob/eye
	invisibility = 101

/mob/person
	icon = 'tiles.dmi'
	icon_state = "body"
	name = "person"

/obj/masked
	icon = 'tiles.dmi'
	icon_state = "body"
	plane = 5

/proc/mask_overlay(name)
	var/mutable_appearance/m = mutable_appearance('mask.dmi', "announcement")
	m.appearance_flags = RESET_COLOR | RESET_TRANSFORM | NO_CLIENT_COLOR | PIXEL_SCALE
	m.render_target = name
	return m

/proc/add_mask(atom/A, name)
	A.overlays += mask_overlay(name)
	A.filters += filter(type = "alpha", render_source = name)

/mob/eye/Login()
	..()
	loc = locate(5, 5, 1)

	var/atom/movable/screen/a = new
	a.icon = 'tiles.dmi'
	a.icon_state = "body"
	a.screen_loc = "2,7"
	add_mask(a, "*mask_a")

	var/atom/movable/screen/b = new
	b.icon = 'tiles.dmi'
	b.icon_state = "body"
	b.screen_loc = "6,7"
	b.transform = matrix().Scale(3)
	add_mask(b, "*mask_b")

	// TGMC custom_mugshot (code/modules/screen_alert/misc_alert.dm)
	var/mob/person/P = new(locate(1, 1, 1))
	var/mutable_appearance/body = mutable_appearance('tiles.dmi', "body", FLOAT_LAYER)
	var/mutable_appearance/head = mutable_appearance('tiles.dmi', "head", FLOAT_LAYER)
	head.pixel_y = 10
	P.overlays += head
	P.appearance_flags = KEEP_TOGETHER
	var/atom/movable/screen/c = new
	c.screen_loc = "2,3"
	c.layer = 20
	var/atom/movable/holder = new
	holder.appearance_flags = RESET_COLOR | RESET_TRANSFORM | NO_CLIENT_COLOR | PIXEL_SCALE | KEEP_TOGETHER
	holder.mouse_opacity = 0
	var/mutable_appearance/mugshot = mutable_appearance()
	mugshot.appearance = P.appearance
	mugshot.pixel_x = 17
	mugshot.pixel_y = -1
	mugshot.layer = 20.1
	mugshot.plane = 5
	mugshot.transform = matrix().Scale(3)
	mugshot.dir = SOUTH
	mugshot.overlays += mask_overlay("*mask_c")
	mugshot.filters += filter(type = "alpha", render_source = "*mask_c")
	holder.overlays += mugshot
	c.vis_contents += holder

	client.screen += list(a, b, c)

	var/obj/masked/d = new(locate(8, 5, 1))
	add_mask(d, "*mask_d")

/proc/mutable_appearance(icon, icon_state = "", layer = FLOAT_LAYER)
	var/mutable_appearance/MA = new
	MA.icon = icon
	MA.icon_state = icon_state
	MA.layer = layer
	return MA
