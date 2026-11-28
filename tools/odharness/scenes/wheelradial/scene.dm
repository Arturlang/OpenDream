// TGMC: Shift/Ctrl + wheel over the map looks or moves up and down (atom/MouseWheel). OD never sent the wheel.
// TGMC radial menus: slices in the vis_contents of an image on the anchor, each with its own Click(). OD gave
// their clicks to the anchor, and a hidden slice (mouse_opacity 0) still took clicks. An image held only by
// client.images was deleted (BYOND keeps it): the holder here has no other reference.
// Log: events_<engine>.txt, one line per call.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/floor/Click()
	note("Click turf=[x],[y]")

/mob
	icon = 'tiles.dmi'
	icon_state = "white"

/atom/MouseWheel(delta_x, delta_y, location, control, params)
	var/list/p = params2list(params)
	note("MouseWheel [name] dx=[delta_x] dy=[delta_y] loc=[where(location)] control=[control] shift=[!!p["shift"]] ctrl=[!!p["ctrl"]]")

/obj/anchor
	name = "anchor"
	icon = 'tiles.dmi'
	icon_state = "white"

/obj/anchor/Click()
	note("Click anchor")

/obj/slice
	icon = 'tiles.dmi'
	icon_state = "white"
	layer = 10
	color = "#ff0000"

/obj/slice/Click()
	note("Click [name]")

/obj/slice/MouseEntered()
	note("MouseEntered [name]")

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	fdel("events_[ENGINE].txt")
	var/obj/anchor/A = new(locate(3, 5, 1))
	var/image/holder = image(icon = 'tiles.dmi', loc = A, icon_state = "nothing", layer = 9) // as TGMC show_to()
	var/obj/slice/S = new
	S.name = "slice"
	S.pixel_x = 32 // over 4,5
	var/obj/slice/H = new
	H.name = "hidden"
	H.pixel_y = 32 // over 3,6
	H.mouse_opacity = 0
	holder.vis_contents += S
	holder.vis_contents += H
	client.images += holder
	note("ready")

/proc/note(text)
	text2file("[text]", "events_[ENGINE].txt")

/proc/where(atom/A)
	return A ? "[A.x],[A.y]" : "null"

