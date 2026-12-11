// PERF-16 part 5: each turf's sprite list is kept from frame to frame (opendream.turf_cache). A kept list must never
// show an old turf. Verb step N (0-3) sets each test turf to state N; each changes on odd steps and back on even ones.
// The client case turfcache checks each tile's colour after each step. Eye at 6,6, view 5: tiles 1..11.
//   2,4  change    the turf is replaced (ChangeTurf): floor / red
//   3,4  overlay   an overlay blue on odd steps: floor / blue
//   4,4  underlay  a turf with no icon, its underlay yellow / purple
//   5,4  state     icon_state floor / cyan
//   6,4  colour    white, color red on odd steps: white / red
//   7,4  alpha     white, alpha 0 on odd steps (no colour checked: the map's background)
//   8,4  anim      a fixed icon animation (red / blue, 0.1 s a frame): both colours in a few frames
//   9,4  ghost     a green turf with invisibility 10; the eye's see_invisible 0 (steps 0, 1) / 10 (2, 3): not checked / green
//   10,4 area      its own area, icon_state purple / cyan (areas are drawn on their turfs)
//   2,6  decal     an overlay green at a decal layer on odd steps: floor / green
//   3,6  smooth    the overlays replaced: red / blue (smoothing corners)
//   4,6  lit       an overlay on another plane, its colour red / green (a lighting overlay)

/world
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye
	area = /area

/area
	icon = null

/area/tinted
	icon = 'tiles.dmi'
	icon_state = "purple"
	layer = 2.5

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/red
	icon = 'tiles.dmi'
	icon_state = "red"

/turf/hollow
	icon = null

/turf/white
	icon = 'tiles.dmi'
	icon_state = "white"

/turf/anim
	icon = 'tiles.dmi'
	icon_state = "anim"

/turf/ghost
	icon = 'tiles.dmi'
	icon_state = "green"
	invisibility = 10

/mob/eye
	icon = null

/mob/eye/Login()
	..()
	loc = locate(6, 6, 1)
	client.fps = 60
	if(!made)
		made = 1
		make()
	step_to_state(0)

var/made = 0

/proc/make()
	new /turf/hollow(locate(4, 4, 1))
	new /turf/white(locate(6, 4, 1))
	new /turf/white(locate(7, 4, 1))
	new /turf/anim(locate(8, 4, 1))
	new /turf/ghost(locate(9, 4, 1))
	var/area/tinted/A = new
	A.contents += locate(10, 4, 1)

/mob/verb/tstep(n as num)
	set hidden = 1
	step_to_state(n)

/proc/step_to_state(n)
	var/odd = n % 2
	var/turf/T = locate(2, 4, 1)
	if(odd)
		new /turf/red(T)
	else
		new /turf/floor(T)

	T = locate(3, 4, 1)
	T.overlays.Cut()
	if(odd)
		T.overlays += image('tiles.dmi', icon_state = "blue")

	T = locate(4, 4, 1)
	T.underlays.Cut()
	T.underlays += image('tiles.dmi', icon_state = odd ? "purple" : "yellow")

	T = locate(5, 4, 1)
	T.icon_state = odd ? "cyan" : "floor"

	T = locate(6, 4, 1)
	T.color = odd ? "#FF0000" : null

	T = locate(7, 4, 1)
	T.alpha = odd ? 0 : 255

	for(var/mob/eye/E in world)
		E.see_invisible = n >= 2 ? 10 : 0

	var/area/tinted/A = locate(/area/tinted)
	A.icon_state = odd ? "cyan" : "purple"

	T = locate(2, 6, 1)
	T.overlays.Cut()
	if(odd)
		T.overlays += image('tiles.dmi', icon_state = "green", layer = 2.1)

	T = locate(3, 6, 1)
	T.overlays.Cut()
	T.overlays += image('tiles.dmi', icon_state = odd ? "blue" : "red")

	T = locate(4, 6, 1)
	T.overlays.Cut()
	var/image/L = image('tiles.dmi', icon_state = "white")
	L.plane = 5
	L.color = odd ? "#00FF00" : "#FF0000"
	T.overlays += L
	world.log << "TURFCACHE step [n]"
