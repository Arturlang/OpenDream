// PERF-16: each screen object's sprite list is kept from frame to frame (opendream.screen_cache). A kept list must
// never show an old picture. Verb step N sets each screen object to state N (0-3); the client case hudcache checks
// the colour of each screen tile after each step. View 5 (11x11 tiles of 32 px), screen_loc "1,1" is the south-west.
//   mover    "2,2" (steps 0, 2) / "4,2" (steps 1, 3): white (a screen_loc change)
//   stater   "6,2": icon_state red / blue
//   over     "8,2": white, an overlay green / none (white)
//   shown    "2,4": in client.screen on even steps (yellow), out on odd ones (floor)
//   imaged   "4,4": a client image (override) purple on odd steps (white / purple)
//   looping  "6,4": a looping animate() of alpha (254-255) runs; icon_state yellow / cyan
//   texter   "8,4": white, maptext "A" / "B"
//   strip    "2,6 to 4,6": cyan, a stretched screen_loc; icon_state cyan / green
//   faded    "6,6": alpha 255 / 0 (white / floor)
//   moved    "8,6": pixel_x 0 / 32 (white at 8,6 / 9,6)
// Step 3 also sets client.view 6 (the case checks only the kept lists there) and step 0 sets it back to 5.

/world
	view = 5
	maxx = 15
	maxy = 15
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	icon = null

/atom/movable/screen
	icon = 'tiles.dmi'
	icon_state = "white"
	plane = 40

var/atom/movable/screen/mover
var/atom/movable/screen/stater
var/atom/movable/screen/over
var/atom/movable/screen/shown
var/atom/movable/screen/imaged
var/atom/movable/screen/looping
var/atom/movable/screen/texter
var/atom/movable/screen/strip
var/atom/movable/screen/faded
var/atom/movable/screen/moved
var/image/override
var/client/viewer

/proc/hud(loc, state = "white")
	var/atom/movable/screen/S = new
	S.screen_loc = loc
	S.icon_state = state
	return S

/mob/eye/Login()
	..()
	loc = locate(8, 8, 1)
	client.fps = 60
	viewer = client
	mover = hud("2,2")
	stater = hud("6,2", "red")
	over = hud("8,2")
	shown = hud("2,4", "yellow")
	imaged = hud("4,4")
	looping = hud("6,4", "yellow")
	texter = hud("8,4")
	strip = hud("2,6 to 4,6", "cyan")
	faded = hud("6,6")
	moved = hud("8,6")
	client.screen += list(mover, stater, over, shown, imaged, looping, texter, strip, faded, moved)
	override = image('tiles.dmi', imaged, "purple")
	override.override = 1
	animate(looping, alpha = 254, time = 5, loop = -1)
	animate(alpha = 255, time = 5)
	set_step(0)

/proc/set_step(n)
	var/odd = n % 2
	mover.screen_loc = odd ? "4,2" : "2,2"
	stater.icon_state = odd ? "blue" : "red"
	over.overlays.Cut()
	if(!odd)
		over.overlays += image('tiles.dmi', "green")
	if(odd)
		viewer.screen -= shown
		viewer.images += override
	else
		viewer.screen |= shown
		viewer.images -= override
	looping.icon_state = odd ? "cyan" : "yellow"
	texter.maptext = odd ? "B" : "A"
	strip.icon_state = odd ? "green" : "cyan"
	faded.alpha = odd ? 0 : 255
	moved.pixel_x = odd ? 32 : 0
	viewer.view = n == 3 ? 6 : 5
	world.log << "HUDCACHE step [n]"

/mob/verb/step_to_state(n as num)
	set hidden = 1
	set_step(n)
