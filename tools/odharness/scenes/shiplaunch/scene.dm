// OD only: a lit ship seen docked, then launched as /tg/ launches by hand (ss14, dock_merge 0, its own sized level from
// od_new_ship_level). Verbs:
//  setup(wide, sx, sy, levels, hz, links, hostmarks): world 300x300 when wide (else 60x60); the ship is turfs sx,sy to
//    sx+6,sy+6 of level hz (walls round, a floor hole in the west wall at sx,sy+3, an inner wall sx+4,sy+2 to sy+4, a lamp
//    on board at sx+2,sy+3), docked; its turfs marked for the light
//    (od_light_tile, as tg's lighting objects); the viewer on board at sx+3,sy+3.
//  launch(): use_level(od_new_ship_level()), undock(), the turfs marked again (tg's relight).
//  eye(mode): 0 on board at the ship's centre, 1 on the host 2 tiles west of the hole, 2 on board 1 tile in from the hole.
//  turn(angle): the flying ship at that angle.
//  dark(): the lamp off. lit(): on again.
//  away(n): the flying ship n tiles east; the viewer stays where the eye's place was (eye 1).
//  space(plane, sight): the host's space round the ship on that plane; sight 1: od_sight_plane names it.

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

/// Under everything: the picture has no clear part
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
	// As /tg/: each player picks the SS14 vision picture (opendream.sight_picture)
	od_sight_picture_choice(TRUE)

/mob/walker/Login()
	..()
	client.screen += list(new /atom/movable/screen/lighting, new /atom/movable/screen/backdrop)

var/host_z = 1

// levels: world.maxz; hz: the level the ship is built on; links: levels 2 and 3 linked for light (tg multi-z);
// hostmarks: host turfs round the ship marked lit too (tg station floor)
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
	// An inner wall east of the centre: from the centre the tile behind it (sx+5, sy+3) is hidden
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
