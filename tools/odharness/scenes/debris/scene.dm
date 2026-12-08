// TGMC bullet impact particles (T79): code/datums/elements/debris.dm, copied. A wall turf gets a smoke and a debris
// particle holder (effects/particle_holder.dm: loc = the turf, in its vis_contents) for 0.7 s.
// Columns x = 4, 10, 16, 22: debris kinds (default: spark rock wood glass; -D KINDS2: leaf snow paper none).
// Rows: y = 2 bullet going south (angle 180, debris flies north), y = 7 going west (270, flies east),
// y = 11 going south-west (225, flies north-east). All walls are hit each 1.5 s.
#define SECONDS *10
#define GEN_NUM "num"
#define GEN_CIRCLE "circle"
#define ABOVE_OBJ_LAYER 3.2
#define ABOVE_ALL_MOB_LAYER 4.7
#define FLOOR_PLANE -6
#define WALL_PLANE -5

/world
	view = "25x15"
	maxx = 25
	maxy = 15
	maxz = 1
	turf = /turf/floor
	fps = 20

/client
	fps = 60

/turf/floor
	icon = 'body.dmi'
	icon_state = "floor"
	plane = FLOOR_PLANE

/turf/wall
	icon = 'wall.dmi'
	icon_state = "metal-0"
	plane = WALL_PLANE
	layer = 2.056
	density = 1
	opacity = 1

/mob
	invisibility = 101

/obj/holder
	mouse_opacity = 0
	layer = ABOVE_ALL_MOB_LAYER
	vis_flags = VIS_INHERIT_PLANE
	appearance_flags = KEEP_APART|TILE_BOUND

/obj/holder/New(loc, ptype)
	..()
	particles = new ptype
	loc:vis_contents |= src

/particles/debris
	icon = 'generic_particles.dmi'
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

// /datum/element/debris/on_impact
/proc/impact(turf/source, angle, debris, debris_velocity = -40, debris_amount = 8, debris_scale = 1)
	var/x_component = sin(angle) * debris_velocity
	var/y_component = cos(angle) * debris_velocity
	var/x_component_smoke = sin(angle) * -37
	var/y_component_smoke = cos(angle) * -37
	var/obj/holder/debris_visuals
	var/obj/holder/smoke_visuals
	var/position_offset = rand(-6,6)
	smoke_visuals = new(source, /particles/impact_smoke)
	smoke_visuals.particles.position = list(position_offset, position_offset)
	smoke_visuals.particles.velocity = list(x_component_smoke, y_component_smoke)
	if(debris)
		debris_visuals = new(source, /particles/debris)
		debris_visuals.particles.position = generator(GEN_CIRCLE, position_offset, position_offset)
		debris_visuals.particles.velocity = list(x_component, y_component)
		debris_visuals.layer = ABOVE_OBJ_LAYER + 0.02
		debris_visuals.particles.icon_state = debris
		debris_visuals.particles.count = debris_amount
		debris_visuals.particles.spawning = debris_amount
		debris_visuals.particles.scale = debris_scale
	smoke_visuals.layer = ABOVE_OBJ_LAYER + 0.01
	spawn(0.7 SECONDS) // remove_ping
		smoke_visuals.loc:vis_contents -= smoke_visuals
		smoke_visuals.loc = null
		if(debris_visuals)
			debris_visuals.loc:vis_contents -= debris_visuals
			debris_visuals.loc = null

/world/New()
	..()
	rand_seed(1)
	// kind, amount, scale as each wall type adds the element
	#ifdef KINDS2
	var/list/kinds = list(list("leaf", 5, 1), list("snow", 5, 1), list("paper", 5, 1), list(null, 8, 0.7))
	#else
	var/list/kinds = list(list("spark", 8, 1), list("rock", 5, 1), list("wood", 5, 1), list("glass", 5, 1))
	#endif
	var/list/rows = list(list(2, 180), list(7, 270), list(11, 225))
	var/list/walls = list()
	for(var/i in 1 to 4)
		for(var/list/row in rows)
			var/turf/t = locate(4 + (i - 1) * 6, row[1], 1)
			#ifndef SMOKETEST
			t = new /turf/wall(t)
			#endif
			walls[t] = list(row[2]) + kinds[i]
	#ifdef SMOKETEST
	// Smoke alone on plain objs, all the time: (8,14) as the game, (12,14) scale 1 no grow, (16,14) no fade
	var/list/tests = list(list(8, 0.1, 0.065, 3.3 SECONDS), list(12, 1, 0, 3.3 SECONDS), list(16, 0.1, 0.065, 0))
	for(var/list/k in tests)
		var/obj/o = new(locate(k[1], 14, 1))
		o.particles = new /particles/impact_smoke
		o.particles.velocity = list(0, 0)
		o.particles.scale = k[2]
		o.particles.grow = k[3]
		o.particles.fade = k[4]
		o.particles.spawning = 0.7
	// Motion: spark dots, 20 live, lifespan 10: (4,12) drift circle 8 + friction 0.45; (10,12) drift only;
	// (16,12) velocity circle 8 + friction 0.45, no drift
	for(var/list/k in list(list(4, 1, 0.45), list(10, 1, 0), list(16, 0, 0.45)))
		var/obj/o = new(locate(k[1], 12, 1))
		var/particles/p = new
		p.icon = 'generic_particles.dmi'
		p.icon_state = "spark"
		p.width = 300
		p.height = 300
		p.count = 20
		p.spawning = 2
		p.lifespan = 10
		if(k[2])
			p.drift = generator(GEN_CIRCLE, 8, 8)
		else
			p.velocity = generator(GEN_CIRCLE, 8, 8)
		p.friction = k[3]
		o.particles = p
	// One still smoke particle: (20,14) scale 1.01 (drawn bilinear), (23,14) scale 1 (plain)
	for(var/list/k in list(list(20, 1.01), list(23, 1)))
		var/obj/o = new(locate(k[1], 14, 1))
		var/particles/p = new
		p.icon = 'smoke.dmi'
		p.icon_state = "smoke5"
		p.width = 200
		p.height = 200
		p.count = 1
		p.spawning = 1
		p.lifespan = 100000
		p.scale = k[2]
		o.particles = p
	#endif
	#ifndef SMOKETEST
	spawn(1 SECONDS)
		for()
			for(var/turf/t in walls)
				var/list/k = walls[t]
				impact(t, k[1], k[2], -40, k[3], k[4])
			sleep(1.5 SECONDS)
	#endif

/mob/Login()
	..()
	loc = locate(13, 8, 1)
