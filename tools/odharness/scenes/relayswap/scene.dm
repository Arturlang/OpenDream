// TGMC's HUD draws each plane into a render target; a relay on the screen draws that target on a plate plane.
// Entering a body (ghost, back in body) makes a new HUD: new plane masters and new relays, in one tick. OD drew
// nothing for a plane whose new relay was still on its way: the whole view went black for about 0.2 s.
// Every second the player moves into a new mob here; the relay gets a new look each time. The probe watches the
// relay of "*game" in each frame.

/world
	view = 2
	maxx = 5
	maxy = 5
	maxz = 1
	turf = /turf/floor
	fps = 20
	mob = /mob/body

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/atom/movable/screen/plane_master
	screen_loc = "CENTER"
	plane = 0
	appearance_flags = PLANE_MASTER
	render_target = "*game"

/atom/movable/screen/relay
	screen_loc = "CENTER"
	plane = 10
	render_source = "*game"
	appearance_flags = KEEP_TOGETHER

// Only the first body has this relay: when it goes, it must go for good
/atom/movable/screen/relay/once
	plane = 11

// TGMC keeps objects with no screen_loc in client.screen. They are not drawn, and are not "on their way": OD held
// old relays while any screen object was on its way, so the relay above stayed, at its old place, for good.
/atom/movable/screen/no_loc
	screen_loc = null

var/swaps = 0

/mob/body
	icon = 'tiles.dmi'
	icon_state = "mob"
	var/list/hud

/mob/body/New()
	..()
	loc = locate(3, 3, 1)

/mob/body/Login()
	..()
	client.screen = list()
	swaps++
	var/atom/movable/screen/plane_master/master = new
	var/atom/movable/screen/relay/relay = new
	// A new look each time, as a new HUD: the client does not have it yet
	relay.alpha = 255 - swaps % 50
	hud = list(master, relay)
	if(swaps == 1)
		hud += new /atom/movable/screen/relay/once
	client.screen += hud
	client.screen += new /atom/movable/screen/no_loc
	spawn(10)
		if(client)
			var/mob/body/next = new
			next.key = key
			del(src)

/mob/body/Logout()
	if(client)
		client.screen -= hud
	hud = null
	..()

// The case counts frames: draw at 60, not at world.fps (client.fps 0 means world.fps, as on BYOND)
/client
	fps = 60
