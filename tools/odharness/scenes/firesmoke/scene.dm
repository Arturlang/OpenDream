// /tg/ fire smoke (G3, playtest 2026-12-05: "fire smoke particles do not move up correctly"). A burning object gets
// a shared particle holder (code/game/objects/effects/shared_particle_holder.dm) in its vis_contents: the holder sits
// in nullspace and emits /particles/smoke/burning (code/game/objects/effects/particles/smoke.dm). Left: a burning
// structure (/particles/smoke/burning), right: a burning item (/particles/smoke/burning/small).
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	fps = 20

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/obj/crate
	icon = 'tiles.dmi'
	icon_state = "crate"

/particles/smoke
	icon = 'smoke.dmi'
	icon_state = list("smoke_1" = 1, "smoke_2" = 1, "smoke_3" = 2)
	width = 100
	height = 100
	count = 1000
	spawning = 4
	lifespan = 15
	fade = 10
	velocity = list(0, 0.4, 0)
	position = list(6, 0, 0)
	drift = generator("sphere", 0, 2, NORMAL_RAND)
	friction = 0.2
	gravity = list(0, 0.95)
	grow = 0.05

/particles/smoke/burning
	position = list(0, 0, 0)

/particles/smoke/burning/small
	spawning = 1
	scale = list(0.8, 0.8)
	velocity = list(0, 0.4, 0)

/obj/holder
	name = "shared particle holder"
#ifdef NOKT
	appearance_flags = KEEP_APART | TILE_BOUND | PIXEL_SCALE | LONG_GLIDE | RESET_COLOR
#else
	appearance_flags = KEEP_APART | KEEP_TOGETHER | TILE_BOUND | PIXEL_SCALE | LONG_GLIDE | RESET_COLOR
#endif
	vis_flags = VIS_INHERIT_PLANE
	layer = 4.9
	mouse_opacity = 0

/obj/holder/New(loc, ptype)
	..()
	src.loc = null
	particles = new ptype

/mob/Login()
	..()
	client.fps = 100
	loc = locate(5, 2, 1)
	var/obj/crate/A = new(locate(3, 4, 1))
	A.vis_contents += new /obj/holder(null, /particles/smoke/burning)
	var/obj/crate/B = new(locate(7, 4, 1))
	B.vis_contents += new /obj/holder(null, /particles/smoke/burning/small)
