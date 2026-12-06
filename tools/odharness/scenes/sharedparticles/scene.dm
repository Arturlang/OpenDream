// Does BYOND run one simulation for atoms that share one /particles datum (T59)? Bottom row: x 1 and 3 share ONE
// instance, x 5 and 7 have one instance each (same type). Random spawn place and speed: in step or not shows at once.
// -D NORAND: no generators (all constants), for the "identical by construction" case.
#define GEN_BOX "box"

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

/mob
	icon = null

/particles/test
	icon = 'debris.dmi'
	icon_state = "rock"
	width = 48
	height = 224
	count = 12
	spawning = 0.3
	lifespan = 24
#ifdef NORAND
	position = list(0, -12)
	velocity = list(0.5, 3)
#else
	position = generator(GEN_BOX, list(-10, -12), list(10, -12))
	velocity = generator(GEN_BOX, list(-1, 2), list(1, 4))
#endif

/obj/emitter
	icon = 'tiles.dmi'
	icon_state = "wall"

var/particles/test/shared_set

/world/New()
	..()
	shared_set = new
	for(var/x in list(1, 3))
		var/obj/emitter/E = new(locate(x, 1, 1))
		E.particles = shared_set
	for(var/x in list(5, 7))
		var/obj/emitter/E = new(locate(x, 1, 1))
		E.particles = new /particles/test
#ifdef MANY
	// 21 more atoms on the shared datum (a fire field): OD pools their simulations (client case sharedparticles)
	for(var/y in 5 to 7)
		for(var/x in 1 to 7)
			var/obj/emitter/E = new(locate(x, y, 1))
			E.particles = shared_set
#endif

/mob/Login()
	..()
	loc = locate(4, 4, 1)
