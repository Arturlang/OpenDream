// MISC-60 (OD only): each level has its own light plane, as /tg/'s multi-z plane offsets (od_light_plane with Z):
// level 1 plane 10, level 2 plane 20. The viewer sees only its own level's light plane (the other's master is hidden,
// as tg hides the planes of offsets above the viewer). Both levels are the same: a wall column at x 12 with a gap at
// 12,10, the viewer at 14,11 by default. Line of sight is on (od_sight_rays). The shading must be drawn on the
// viewer's level's plane: the frame on level 2 equals the frame on level 1.
// Verbs: level(z) puts the viewer on level z at 14,11; rays(on).

/world
	maxx = 25
	maxy = 21
	maxz = 2
	fps = 20
	view = 5
	turf = /turf/floor
	mob = /mob/walker

/turf/floor
	icon = 'light.dmi'
	icon_state = "floor"

/turf/floor/wall
	icon_state = "wall"
	density = 1
	opacity = 1

/mob/walker
	invisibility = 101
	see_invisible = 25

/atom/movable/screen/light_master
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"
	blend_mode = BLEND_MULTIPLY

/world/New()
	..()
	for(var/z in 1 to 2)
		for(var/y in 1 to world.maxy)
			if(y != 10)
				new /turf/floor/wall(locate(12, y, z))
	od_light_plane(10, 0.01)
	od_light_plane(20, 0.01, 0, 2)
	od_sight_rays(1)

/mob/walker/Login()
	..()
	place(1)

/mob/walker/proc/place(z)
	loc = locate(14, 11, z)
	for(var/atom/movable/screen/light_master/M in client.screen)
		client.screen -= M
	for(var/p in list(10, 20))
		var/atom/movable/screen/light_master/M = new
		M.plane = p
		// The other level's plane is not shown (tg: plane_hide_highest_offset, the offsets above the viewer)
		if(p != (z == 1 ? 10 : 20))
			M.alpha = 0
		client.screen += M
	world.log << "level [z]"

/mob/verb/level(z as num)
	var/mob/walker/W = src
	W.place(z)

/mob/verb/rays(on as num)
	od_sight_rays(on)
