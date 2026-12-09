// vis_contents items with VIS_INHERIT_* flags, as /tg/ pipes (gas_visual) and plastic flaps (SSvis_overlays).
// gas.dmi: state "" red (the error picture), "b" white. Holders are clear (tiles.dmi "b").
// 2,2: item VIS_INHERIT_ICON_STATE, color black, animate(color = green) once the client is here -> green.
//      OD drew the animated item without the holder's state: red * green = black (TG-25).
// 2,4: item VIS_INHERIT_ICON, icon_state "blue", animate(alpha) -> blue from tiles.dmi.
// 4,2 and 6,2: one item (white, RESET_ALPHA) in both alpha 0 holders, then taken out of 6,2 before any client
//      joins -> white at 4,2 only. OD stopped sending it when one holder dropped it (TG-12).

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/obj/holder
	icon = 'tiles.dmi'
	icon_state = "b"

/obj/holder/clear
	alpha = 0

/obj/gas
	icon = 'gas.dmi'
	appearance_flags = RESET_COLOR
	vis_flags = VIS_INHERIT_ICON_STATE | VIS_INHERIT_LAYER | VIS_INHERIT_PLANE | VIS_INHERIT_ID
	color = "#000000"

/obj/iconitem
	icon = 'gas.dmi'
	icon_state = "blue"
	vis_flags = VIS_INHERIT_ICON

/obj/shared
	icon = 'tiles.dmi'
	icon_state = "white"
	appearance_flags = RESET_ALPHA
	vis_flags = VIS_INHERIT_DIR

/mob/eye
	invisibility = 101

var/obj/gas/gas
var/obj/iconitem/iconitem

/world/New()
	..()
	var/obj/holder/a = new(locate(2, 2, 1))
	gas = new
	a.vis_contents += gas
	var/obj/holder/b = new(locate(2, 4, 1))
	iconitem = new
	b.vis_contents += iconitem
	var/obj/shared/s = new
	var/obj/holder/clear/c = new(locate(4, 2, 1))
	var/obj/holder/clear/d = new(locate(6, 2, 1))
	c.vis_contents += s
	d.vis_contents += s
	d.vis_contents -= s

/mob/eye/Login()
	..()
	loc = locate(4, 4, 1)
	spawn(2)
		animate(gas, color = "#00ff00", time = 5)
		animate(iconitem, alpha = 200, time = 5)
		animate(alpha = 255, time = 1)
