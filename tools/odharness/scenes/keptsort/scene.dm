// PERF-16: the map's sprite order is kept from frame to frame (opendream.kept_sort). A kept order must never draw
// an old order. Verb kstep N (0-3): each case changes on odd steps and back on even ones (between: n 1 / 3).
// The client case keptsort checks each tile's colour after each step. Eye at 6,6, view 5: tiles 1..11. Objects
// do not glide. -D SIDE: a SIDE_MAP map.
//   2,4  layer     red layer 3, blue layer 4; odd: red layer 5 (blue / red)
//   3,4  plane     red layer 3, blue layer 4; odd: red plane 1 (blue / red)
//   4,4  between   red layer 3, blue half alpha layer 5; red's overlay green: none / layer 4 (between) / none /
//                  layer 6 (over): purple-ish / teal / purple-ish / green
//   5,4  new       white layer 3; odd: a new cyan layer 4 (white / cyan)
//   7,4  enters    white layer 3; a purple layer 4 at 20,4 (out of view) / here (white / purple)
//   8,4  deleted   white layer 3; a green layer 4 deleted on odd steps (green / white)
//   3,6  turf      the turf's overlay red layer 3.5 over a white obj layer 3; odd: obj layer 4 (red / white)
//   9,6  tall      tall red at 9,6 / 9,8, tall blue at 9,7 (64 px high, same layer). SIDE_MAP: the south one in
//                  front; topdown: blue (made later) in front
// Verbs for the cache jump case: eyeto X Y, setview N.

/world
	view = 5
	maxx = 40
	maxy = 40
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye
#ifdef SIDE
	map_format = SIDE_MAP
#endif

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	icon = null

/mob/eye/Login()
	..()
	loc = locate(6, 6, 1)
	client.fps = 60
	if(!made)
		made = 1
		make()
		kstep(0)
	world.log << "KEPTSORT login"

/obj/k
	icon = 'tiles.dmi'
	icon_state = "white"
	animate_movement = 0

var/made = 0
var/obj/lay_red
var/obj/pl_red
var/obj/bt_red
var/obj/newcomer
var/obj/walker
var/obj/doomed
var/obj/onturf
var/obj/tall_red
var/obj/tall_blue

/proc/kobj(x, y, state, layer)
	var/obj/k/O = new(locate(x, y, 1))
	O.icon_state = state
	O.layer = layer
	return O

/proc/make()
	lay_red = kobj(2, 4, "red", 3)
	kobj(2, 4, "blue", 4)
	pl_red = kobj(3, 4, "red", 3)
	kobj(3, 4, "blue", 4)
	bt_red = kobj(4, 4, "red", 3)
	kobj(4, 4, "halfblue", 5)
	kobj(5, 4, "white", 3)
	kobj(7, 4, "white", 3)
	walker = kobj(20, 4, "purple", 4)
	kobj(8, 4, "white", 3)
	onturf = kobj(3, 6, "white", 3)
	var/turf/T = locate(3, 6, 1)
	T.overlays += image('tiles.dmi', icon_state = "red", layer = 3.5)
	tall_red = kobj(9, 6, "red", 3)
	tall_red.icon = 'tall.dmi'
	tall_blue = kobj(9, 7, "blue", 3)
	tall_blue.icon = 'tall.dmi'

/proc/kstep(n)
	var/odd = n % 2
	lay_red.layer = odd ? 5 : 3
	pl_red.plane = odd ? 1 : 0
	bt_red.overlays.Cut()
	if(n == 1)
		bt_red.overlays += image('tiles.dmi', icon_state = "green", layer = 4)
	if(n == 3)
		bt_red.overlays += image('tiles.dmi', icon_state = "green", layer = 6)
	if(newcomer)
		del(newcomer)
	if(odd)
		newcomer = kobj(5, 4, "cyan", 4)
	walker.loc = locate(odd ? 7 : 20, 4, 1)
	if(odd)
		if(doomed)
			del(doomed)
	else if(!doomed)
		doomed = kobj(8, 4, "green", 4)
	onturf.layer = odd ? 4 : 3
	tall_red.loc = locate(9, odd ? 8 : 6, 1)
	world.log << "KEPTSORT step [n]"

/mob/verb/ksort_step(n as num)
	set hidden = 1
	kstep(n)

/mob/verb/eyeto(x as num, y as num)
	set hidden = 1
	loc = locate(x, y, 1)
	world.log << "KEPTSORT eye [x],[y]"

/mob/verb/setview(n as num)
	set hidden = 1
	client.view = n
	world.log << "KEPTSORT view [n]"
