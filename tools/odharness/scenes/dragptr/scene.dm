// The mouse pointer while an atom is dragged (playtest T15: TGMC sets mouse_drag_pointer = MOUSE_ACTIVE_POINTER on
// items and mobs; OD showed a crosshair). Row y=3, x=1..5: objs with mouse_drag_pointer MOUSE_INACTIVE_POINTER,
// MOUSE_ACTIVE_POINTER, MOUSE_DRAG_POINTER, an icon file, and the default. Row y=1, x=3: a drop zone
// (mouse_drop_zone = 1, mouse_drop_pointer default). The tools drag each obj to the empty tile (x, 2) and to the zone.
/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj/d
	icon = 'arrow.dmi'
	icon_state = "arrow"

/obj/d/MouseDrop(over)
	world.log << "drop [name] on [over]"

/obj/d/inactive
	name = "inactive"
	mouse_drag_pointer = MOUSE_INACTIVE_POINTER

/obj/d/active
	name = "active"
	mouse_drag_pointer = MOUSE_ACTIVE_POINTER

/obj/d/drag
	name = "drag"
	mouse_drag_pointer = MOUSE_DRAG_POINTER

/obj/d/iconfile
	name = "iconfile"
	mouse_drag_pointer = 'arrow.dmi'

/obj/d/default
	name = "default"

/obj/zone
	name = "zone"
	icon = 'arrow.dmi'
	icon_state = "dot"
	mouse_drop_zone = 1

/mob
	icon = null

/mob/Login()
	..()
	loc = locate(3, 3, 1)
	new /obj/d/inactive(locate(1, 3, 1))
	new /obj/d/active(locate(2, 3, 1))
	new /obj/d/drag(locate(3, 3, 1))
	new /obj/d/iconfile(locate(4, 3, 1))
	new /obj/d/default(locate(5, 3, 1))
	new /obj/zone(locate(3, 1, 1))
