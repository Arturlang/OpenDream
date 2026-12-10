// TG-13: /tg/ stasis bed "on" look. tg's bed (stasis.dmi "stasis") gets a vis_contents obj (SSvis_overlays, alpha 0,
// VIS_INHERIT_DIR, own dir south, "stasis_on") that fades to 255 in 5 s (CUBIC_EASING|EASE_OUT). Each
// update_appearance takes it out of vis_contents and puts it back. Client case "stasisbed": each bed must look as
// its reference (a bed with a plain "stasis_on" overlay) once the fades end.
// 2,5 south on.  4,5 east on.  4,1 south on, turned east at 2 s.  2,1 south on, updated every 0.5 s.
// 6,5 on, turned off at 2 s.  References (same column: the map is scaled): 2,3 south, 4,3 east, 6,3 no glow.
#define BELOW_OBJ_LAYER 2.9

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	invisibility = 101

/obj/vis
	mouse_opacity = 0
	vis_flags = VIS_INHERIT_DIR

/obj/ref
	icon = 'stasis.dmi'
	icon_state = "stasis"

/obj/ref/New(loc, d, glow)
	..()
	dir = d
	if(glow)
		overlays += image('stasis.dmi', "stasis_on", layer = BELOW_OBJ_LAYER)

/obj/bed
	icon = 'stasis.dmi'
	icon_state = "stasis"
	var/on = TRUE
	var/obj/vis/mattress_on
	var/list/managed

/obj/bed/proc/update()
	if(managed)
		vis_contents -= managed
		managed = null
	if(!mattress_on)
		mattress_on = new
		mattress_on.icon = icon
		mattress_on.icon_state = "stasis_on"
		mattress_on.layer = BELOW_OBJ_LAYER
		mattress_on.plane = plane
		mattress_on.dir = dir
		mattress_on.alpha = 0
	vis_contents += mattress_on
	managed = list(mattress_on)
	if(mattress_on.alpha ? !on : on)
		animate(mattress_on, alpha = on ? 255 : 0, time = 50, easing = CUBIC_EASING | (on ? EASE_OUT : EASE_IN))

/mob/eye/Login()
	..()
	loc = locate(4, 4, 1)
	new /obj/ref(locate(2, 3, 1), SOUTH, TRUE)
	new /obj/ref(locate(4, 3, 1), EAST, TRUE)
	new /obj/ref(locate(6, 3, 1), SOUTH, FALSE)
	new /obj/bed(locate(2, 5, 1))
	var/obj/bed/east = new(locate(4, 5, 1))
	east.dir = EAST
	var/obj/bed/turned = new(locate(4, 1, 1))
	var/obj/bed/updated = new(locate(2, 1, 1))
	var/obj/bed/off = new(locate(6, 5, 1))
	for(var/obj/bed/B in world)
		B.update()
	spawn(20)
		turned.dir = EAST
		turned.update()
		off.on = FALSE
		off.update()
	spawn(0)
		for(var/i in 1 to 40)
			sleep(5)
			updated.update()
