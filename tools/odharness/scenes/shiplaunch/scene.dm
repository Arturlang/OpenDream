// OD only. A lit ship that starts docked and is then launched by hand like in /tg/. Verbs:
//  setup(wide, sx, sy, levels, hz, links, hostmarks): builds the 7x7 ship with its corner at sx,sy and a hole at sx,sy+3
//  launch(): moves the ship to its own level, undocks it and marks its turfs again
//  eye(mode): 0 is on board in the middle, 1 is on the host 2 tiles west of the hole, 2 is on board next to the hole
//  turn(angle): turns the flying ship
//  dark(), lit(): switches the lamp off and on
//  away(n): moves the flying ship n tiles east while the viewer stays behind
//  space(plane, sight): moves the space around the ship to that plane, and calls od_sight_plane for it if sight is 1

#define LIGHTING_PLANE 10

/world
	maxx = 60
	maxy = 60
	maxz = 1
	fps = 20
	view = 5
	turf = /turf/space
	mob = /mob/walker

/turf/space
	icon = 'light.dmi'
	icon_state = "floor"
	color = "#6060a0"

/turf/ship
	icon = 'light.dmi'
	icon_state = "floor"

/turf/ship/wall
	icon_state = "wall"
	density = 1
	opacity = 1

/obj/lamp

/mob/walker
	invisibility = 101
	see_invisible = 25

/atom/movable/screen
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

/atom/movable/screen/lighting
	plane = LIGHTING_PLANE
	blend_mode = BLEND_MULTIPLY

/// Covers the background so that no part of the picture is transparent
/atom/movable/screen/backdrop
	icon = 'light.dmi'
	icon_state = "floor"
	color = "#000000"
	screen_loc = "SOUTHWEST to NORTHEAST"
	appearance_flags = 0
	plane = -50

var/datum/od_grid/ship
var/list/ship_turfs
var/turf/hole_turf
var/turf/centre_turf
var/turf/inside_turf
var/obj/lamp/lamp
var/eye_mode = 0

/world/New()
	..()
	od_light_plane(LIGHTING_PLANE, 0.01)
	od_light_plane(LIGHTING_PLANE, 0, 0, null, 1)
	// Like /tg/, let players pick the SS14 vision picture
	od_sight_picture_choice(TRUE)

/mob/walker/Login()
	..()
	client.screen += list(new /atom/movable/screen/lighting, new /atom/movable/screen/backdrop)

var/host_z = 1

// hz is the level the ship is on, links connects the light of levels 2 and 3, hostmarks lights the host around the ship
/mob/verb/setup(wide as num, sx as num, sy as num, levels as num, hz as num, links as num, hostmarks as num)
	if(wide)
		world.maxx = 300
		world.maxy = 300
	if(levels > world.maxz)
		world.maxz = levels
	host_z = max(1, hz)
	if(links && world.maxz >= 3)
		od_light_zlink(3, 1)
	if(hostmarks)
		for(var/turf/T in block(locate(sx - 8, sy - 8, host_z), locate(sx + 14, sy + 14, host_z)))
			od_light_tile(T, TRUE)
	for(var/turf/T in block(locate(sx, sy, host_z), locate(sx + 6, sy + 6, host_z)))
		if(T.x == sx || T.x == sx + 6 || T.y == sy || T.y == sy + 6)
			new /turf/ship/wall(T)
		else
			new /turf/ship(T)
	new /turf/ship(locate(sx, sy + 3, host_z))
	// Hides the tile at sx+5,sy+3 from the center
	for(var/y in sy + 2 to sy + 4)
		new /turf/ship/wall(locate(sx + 4, y, host_z))
	ship_turfs = block(locate(sx, sy, host_z), locate(sx + 6, sy + 6, host_z))
	hole_turf = locate(sx, sy + 3, host_z)
	centre_turf = locate(sx + 3, sy + 3, host_z)
	inside_turf = locate(sx + 1, sy + 3, host_z)
	lamp = new(locate(sx + 2, sy + 3, host_z))
	relight()
	ship = new /datum/od_grid(locate(sx, sy, host_z), locate(sx + 6, sy + 6, host_z))
	ship.ss14 = 1
	ship.dock_merge = 0
	marktiles()
	place_eye()
	world.log << "setup world [world.maxx]x[world.maxy]x[world.maxz] ship [sx],[sy],[host_z]"

/proc/relight()
	od_set_light(lamp, 5, 1, "#FFFFFF")

/proc/marktiles()
	for(var/turf/T in ship_turfs)
		od_light_tile(T, TRUE)

/proc/place_eye()
	var/mob/walker/W = locate() in world
	if(!W)
		return
	if(eye_mode == 1)
		var/turf/hole = ship.docked ? hole_turf : ship.get_host_turf(hole_turf)
		W.loc = locate(hole.x - 2, hole.y, host_z)
	else if(eye_mode == 2)
		W.loc = inside_turf
	else
		W.loc = centre_turf

/mob/verb/launch()
	ship.use_level(od_new_ship_level())
	var/ok = ship.undock()
	marktiles()
	place_eye()
	world.log << "launch [ok] ship_z [ship.ship_z] host_z [ship.host_z] at [ship.x],[ship.y] centre [centre_turf.x],[centre_turf.y],[centre_turf.z]"

/mob/verb/eye(mode as num)
	eye_mode = mode
	place_eye()
	world.log << "eye [mode]"

/mob/verb/turn(angle as num)
	ship.place(ship.x, ship.y, angle)
	place_eye()
	world.log << "turn [angle]"

/mob/verb/away(n as num)
	ship.place(ship.x + n, ship.y, 0)
	world.log << "away [n]"

/mob/verb/dark()
	od_set_light(lamp, 0, 0)

/mob/verb/lit()
	relight()

/mob/verb/space(plane as num, sight as num)
	for(var/turf/space/T in block(locate(hole_turf.x - 12, hole_turf.y - 15, host_z), locate(hole_turf.x + 18, hole_turf.y + 12, host_z)))
		T.plane = plane
	for(var/z in list(host_z, ship.ship_z))
		od_sight_plane(sight ? plane : null, z)
	world.log << "space [plane] sight [sight]"
