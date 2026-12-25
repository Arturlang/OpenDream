// OD only: Line of sight over a level that's seen through open space, with the planes set up like /tg/'s. A wall
// column at x 12 with a gap at 12,10. Open space west of it (x 3 to 11, level 2) shows level 1, whose planes are
// relayed under those of level 2. Light is multiplied into a plate that all world planes are relayed to, and a glow
// plane is relayed on top of the light. The viewer starts at 14,11 on level 2.
// Two objects of 2x2 tiles stand at 8,9: a pink one on level 2, a cyan one on level 1. Yellow glows are at 9,8 and
// 11,9 on level 1. A green man is at 8,14 on level 1, never in sight.
// The turfs at 9,14 to 9,16 on level 1 have a glowing overlay.
// Verbs: relay_light(on) takes the light's relay out of the screen, rays(on), place(x, y), stepglide(dir, size), xray(on), show(pink, cyan, glow, near).

/world
	view = 7
	maxx = 25
	maxy = 21
	maxz = 2
	fps = 20
	turf = /turf/floor
	mob = /mob/player

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = -6

/turf/floor/wall
	icon_state = "wall"
	density = 1
	opacity = 1

/turf/below
	icon = 'tiles.dmi'
	icon_state = "below"
	plane = -113

/turf/hole
	icon = null
	plane = -10

/obj/big
	icon = 'big.dmi'
	icon_state = "here"
	plane = -4

/obj/big/under
	icon_state = "under"
	plane = -111

/obj/glow
	icon = 'tiles.dmi'
	icon_state = "glow"
	plane = 25

/obj/holder
	plane = 40
	mouse_opacity = 0

/obj/lamp
	icon = 'tiles.dmi'
	icon_state = "lamp"
	plane = 25

/mob/man
	icon = 'tiles.dmi'
	icon_state = "man"
	plane = -111

/mob/player
	icon = 'tiles.dmi'
	icon_state = "mob"
	plane = -4
	density = 0

/atom/movable/screen
	screen_loc = "CENTER"
	mouse_opacity = 0

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER

/atom/movable/screen/relay
	screen_loc = "1,1"
	appearance_flags = PASS_MOUSE | NO_CLIENT_COLOR | KEEP_TOGETHER

/proc/plane_master(p, target)
	var/atom/movable/screen/plane_master/M = new
	M.plane = p
	M.render_target = target
	return M

/proc/relay(source, p, l, mode = BLEND_OVERLAY)
	var/atom/movable/screen/relay/R = new
	R.render_source = source
	R.plane = p
	R.layer = l
	R.blend_mode = mode
	return R

var/list/shown = list()

/world/New()
	..()
	for(var/turf/T in block(locate(1, 1, 1), locate(maxx, maxy, 1)))
		new /turf/below(T)
	for(var/turf/T in block(locate(9, 14, 1), locate(9, 16, 1)))
		T.overlays += new /obj/lamp
	for(var/turf/T in block(locate(3, 3, 2), locate(11, 19, 2)))
		new /turf/hole(T)
	for(var/turf/hole/T in world)
		T.vis_contents += locate(T.x, T.y, 1)
	for(var/y in 1 to maxy)
		if(y != 10)
			new /turf/floor/wall(locate(12, y, 2))
		var/obj/holder/H = new(locate(12, y, 2)) // As /tg/, the solid ring round a hole shows what's below it too
		H.vis_contents += locate(12, y, 1)
	shown += new /obj/big(locate(8, 9, 2))
	shown += new /obj/big/under(locate(8, 9, 1))
	shown += new /obj/glow(locate(9, 9, 1))
	shown += new /obj/glow(locate(11, 10, 1))
	new /mob/man(locate(8, 14, 1))
	od_light_plane(10, 0.01)
	od_sight_rays(1)

/mob/player/Login()
	..()
	client.fps = 60
	loc = locate(14, 11, 2)
	client.screen += list(plane_master(-113, "*floor1"), plane_master(-111, "*game1"), plane_master(-108, "*plate1"),
		plane_master(-10, "*open"), plane_master(-6, "*floor"), plane_master(-4, "*game"), plane_master(10, "*light"),
		plane_master(25, "*glow"), plane_master(30, null),
		relay("*floor1", -108, 1), relay("*game1", -108, 2), relay("*plate1", -10, 1),
		relay("*open", 30, 1), relay("*floor", 30, 2), relay("*game", 30, 3), light_relay,
		relay("*glow", 30, 5))
	world.log << "ready"

var/atom/movable/screen/relay/light_relay = relay("*light", 30, 4, BLEND_MULTIPLY)

/mob/verb/relay_light(on as num)
	if(on)
		client.screen += light_relay
	else
		client.screen -= light_relay

/mob/verb/rays(on as num)
	od_sight_rays(on)

/mob/verb/place(x as num, y as num)
	animate_movement = NO_STEPS
	loc = locate(x, y, 2)

/mob/verb/stepglide(dir as num, size as num)
	animate_movement = SLIDE_STEPS
	glide_size = size
	step(src, dir)

/mob/verb/xray(on as num)
	sight = on ? SEE_TURFS | SEE_MOBS | SEE_OBJS : 0

/mob/verb/show(pink as num, cyan as num, glow as num, near as num)
	var/list/on = list(pink, cyan, glow, near)
	for(var/i in 1 to 4)
		var/obj/O = shown[i]
		O.alpha = on[i] ? 255 : 0
