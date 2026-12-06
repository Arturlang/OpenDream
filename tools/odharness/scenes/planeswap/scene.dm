// TGMC gives each mob its own HUD with plane masters. Entering a body: the old mob's plane masters leave
// client.screen (Logout) and the new mob's come (Login), new objects, in one tick. OD drew the plane without a
// master for a frame or so: a flash. Every second the player moves into a new mob here; the plane master tints
// plane 0 dark red. The probe counts frames where the floor's plane has no plane master ("pm").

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
	icon = 'tiles.dmi'
	icon_state = "pm"
	screen_loc = "CENTER"
	plane = 0
	appearance_flags = PLANE_MASTER
	color = list(0.6,0,0, 0,0.2,0, 0,0,0.2)

var/swaps = 0

/mob/body
	icon = 'tiles.dmi'
	icon_state = "mob"
	var/atom/movable/screen/plane_master/hud_master

/mob/body/New()
	..()
	loc = locate(3, 3, 1)

/mob/body/Login()
	..()
	client.screen = list() // TGMC mob/Login: "remove hud items just in case", then a new HUD
	hud_master = new
	// A new look each time, as TGMC's per-HUD lighting plate: the client does not have it yet
	swaps++
	hud_master.color = list(0.6,0,0, 0,0.2 + swaps / 10000,0, 0,0,0.2)
	client.screen += hud_master
	spawn(10)
		if(client)
			var/mob/body/next = new
			next.key = key
			del(src)

/mob/body/Logout()
	if(client)
		client.screen -= hud_master
	hud_master = null
	..()

// The case counts frames: draw at 60, not at world.fps (client.fps 0 means world.fps, as on BYOND)
/client
	fps = 60
