// TGMC bullet impacts (code/datums/elements/debris.dm): a debris and a smoke particle holder in the vis_contents of
// the hit wall, their particles changed after creation, deleted after 0.7 s. Fired every 1.5 s at the wall east of
// the mob, as from a shot going east. Compare OD and BYOND with odh.py burst.
#define SECONDS *10
#define GEN_CIRCLE "circle"
#define GEN_NUM "num"
#define SQUARE_RAND 1

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/wall
	icon = 'tiles.dmi'
	icon_state = "wall"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/particles/debris
	icon = 'debris.dmi'
	width = 500
	height = 500
	count = 10
	spawning = 10
	lifespan = 0.7 SECONDS
	fade = 0.4 SECONDS
	position = generator(GEN_CIRCLE, 3, 3)
	scale = 1
	velocity = list(50, 0)
	friction = generator(GEN_NUM, 0.3, 0.6)
	rotation = generator(GEN_NUM, -20, 20)
	spin = generator(GEN_NUM, -20, 20)
	drift = generator(GEN_CIRCLE, 0, 9, SQUARE_RAND)

/particles/impact_smoke
	icon = 'smoke.dmi'
	icon_state = "smoke5"
	width = 500
	height = 500
	count = 5
	spawning = 15
	lifespan = 0.7 SECONDS
	fade = 3.3 SECONDS
	grow = 0.065
	drift = generator(GEN_CIRCLE, 8, 8)
	scale = 0.1
	spin = generator(GEN_NUM, -20, 20)
	velocity = list(50, 0)
	friction = generator(GEN_NUM, 0.3, 0.6)

// No generators at all, for narrowing down
/particles/simple
	icon = 'debris.dmi'
	icon_state = "rock"
	width = 500
	height = 500
	count = 10
	spawning = 10
	lifespan = 10
	velocity = list(20, 0)

/obj/effect/particle_holder
	mouse_opacity = 0
	layer = 4.1
	vis_flags = VIS_INHERIT_PLANE
	appearance_flags = KEEP_APART|TILE_BOUND

/obj/effect/particle_holder/New(atom/attached, particle_path)
	..()
	particles = new particle_path
#ifndef PLAIN_LOC
	attached:vis_contents += src
#endif

/proc/impact(turf/wall)
	// A shot going east: angle 90
	var/angle = 90
	var/debris_velocity = -40
	var/x_component = sin(angle) * debris_velocity
	var/y_component = cos(angle) * debris_velocity
	var/x_component_smoke = sin(angle) * -37
	var/y_component_smoke = cos(angle) * -37
	var/position_offset = 3
	var/obj/effect/particle_holder/smoke = new(wall, /particles/impact_smoke)
#ifdef SIMPLE
	var/obj/effect/particle_holder/debris = new(wall, /particles/simple)
#else
	var/obj/effect/particle_holder/debris = new(wall, /particles/debris)
#endif
#ifndef NO_CHANGES
	smoke.particles.position = list(position_offset, position_offset)
	smoke.particles.velocity = list(x_component_smoke, y_component_smoke)
	debris.particles.position = generator(GEN_CIRCLE, position_offset, position_offset)
	debris.particles.velocity = list(x_component, y_component)
	debris.layer = 4.02
	debris.particles.icon_state = "rock"
	debris.particles.count = 8
	debris.particles.spawning = 8
	debris.particles.scale = 1
#endif
	smoke.layer = 4.01
	spawn(0.7 SECONDS)
		wall.vis_contents -= smoke
		wall.vis_contents -= debris
		del(smoke)
		del(debris)

/world/New()
	..()
	var/turf/wall = locate(5, 4, 1)
	wall = new /turf/wall(wall)
	spawn(20)
		while(TRUE)
			impact(locate(5, 4, 1))
			sleep(1.5 SECONDS)

/mob/Login()
	..()
	loc = locate(3, 4, 1)
#ifdef MOBPARTS
	particles = new /particles/simple
#endif
