// T11: TGMC eye blur. update_eye_blur() puts filter(type = "blur", size = 0.6 to 3) on the game render plate (a plane
// master that other plane masters relay into, and that relays on). Here each blur size has its own chain, as TGMC:
// content plane K (master at CENTER, render_target "*pK", relay at 1,1) -> plate plane 10+K with the blur
// (render_target "*plateK") -> plane 30 (master plate, draws). Row 2K-1 holds plane K: white and black tiles in turns,
// so each row has sharp vertical edges 32 px apart. The 10%-90% width of an edge gives the blur in map px.
// Sizes, bottom row first: 0.6, 1.8, 2, 3, 5 (TGMC's are eye_blurry * 0.1, so often not whole numbers).
// -D ZOOM2 / ZOOM3 sets the map zoom (else 1).

var/list/blur_sizes = list(0.6, 1.8, 2, 3, 5)

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "grey"
	plane = -1

/obj/tile
	icon = 'tiles.dmi'

/atom/movable/screen
	appearance_flags = PLANE_MASTER

/atom/movable/screen/relay
	appearance_flags = 0
	screen_loc = "1,1"

/atom/movable/screen/ruler
	appearance_flags = 0
	icon = 'tiles.dmi'
	icon_state = "blue"
	screen_loc = "1,1"
	plane = 40

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(5, 5, 1)
#if defined(ZOOM3)
	winset(src, "map", "zoom=3")
#elif defined(ZOOM2)
	winset(src, "map", "zoom=2")
#else
	winset(src, "map", "zoom=1")
#endif
	for(var/k in 1 to blur_sizes.len)
		var/y = 2 * k - 1
		for(var/x in 2 to 8)
			var/obj/tile/T = new(locate(x, y, 1))
			T.icon_state = (x % 2) ? "white" : "black"
			T.plane = k
		var/atom/movable/screen/M = new
		M.plane = k
		M.screen_loc = "CENTER"
		M.render_target = "*p[k]"
		var/atom/movable/screen/relay/R = new
		R.plane = 10 + k
		R.render_source = "*p[k]"
		var/atom/movable/screen/P = new
		P.plane = 10 + k
		P.screen_loc = "CENTER"
		P.render_target = "*plate[k]"
		P.filters = filter(type = "blur", size = blur_sizes[k])
		var/atom/movable/screen/relay/R2 = new
		R2.plane = 30
		R2.render_source = "*plate[k]"
		client.screen += list(M, R, P, R2)
	var/atom/movable/screen/top = new
	top.plane = 30
	top.screen_loc = "CENTER"
	client.screen += top
	client.screen += new /atom/movable/screen/ruler
