// TGMC xeno ability particles, copied from the game (T70 T72 T74 T75 T39). Particle holders as TGMC's
// /obj/effect/abstract/particle_holder: no icon, KEEP_APART|TILE_BOUND, VIS_INHERIT_PLANE, in the owner's
// vis_contents (a turf for Royal Bulwark). Mobs are KEEP_TOGETHER as TGMC's humans and xenos.
// Row y=12, left to right: gun_skill scatter debuff (King Off-Guard), accuracy debuff, zero_form (gradient,
// color 0.3), sentinel coloured #7FFF00 with drain_surge and toxic_slash holders, intoxicated human standing,
// lying (turned 90), lying (turned 270). Row y=4: Royal Bulwark (6,5); flamer fire red, blue, green (15/18/21,4).
#define SECONDS *10
#define GEN_NUM "num"
#define GEN_VECTOR "vector"
#define GEN_BOX "box"
#define GEN_CIRCLE "circle"
#define GEN_SPHERE "sphere"
#define GEN_SQUARE "square"
#define LIGHT_COLOR_PURPLE "#952CF4"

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

/mob
	invisibility = 101

/obj/dummy
	icon = 'body.dmi'
	icon_state = "human"
	layer = 4
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE

/obj/dummy/xeno
	icon_state = "xeno"

/obj/holder
	mouse_opacity = 0
	layer = 4.7
	vis_flags = VIS_INHERIT_PLANE
	appearance_flags = KEEP_APART|TILE_BOUND

/obj/holder/New(loc, ptype, owner)
	..()
	particles = new ptype
	owner:vis_contents |= src

/obj/fire
	layer = 3

// code/datums/status_effects/gun_skill.dm
/particles/gun_skill
	count = 30
	spawning = 3
	gravity = list(0, -0.03)
	icon = 'generic_particles.dmi'
	lifespan = 10
	fade = 8
	color = 1
	color_change = 0.05
	position = generator(GEN_SPHERE, 0, 14, NORMAL_RAND)

/particles/gun_skill/accuracy
	icon_state = list("cross" = 1, "x" = 1)

/particles/gun_skill/accuracy/debuff
	gradient = list(1, "#f00", 2, "#ff0", "loop")

/particles/gun_skill/scatter/debuff
	icon_state = "down_arrow"
	gradient = list(1, "#f00", 2, "#ff0", "loop")

// castes/king/abilities_king.dm
/particles/zero_form
	icon = 'generic_particles.dmi'
	icon_state = "square"
	width = 400
	height = 400
	spawning = 5
	fadein = generator(GEN_NUM, 5, 10, NORMAL_RAND)
	lifespan = generator(GEN_NUM, 10, 20, NORMAL_RAND)
	fade = generator(GEN_NUM, 5, 10, NORMAL_RAND)
	gradient = list(1, "#C3B1E1", 2, "#800080", "loop")
	color = 0.3
	gravity = list(0, 1)
	position = generator(GEN_VECTOR, list(-2, 16), list(34, 16), SQUARE_RAND)

// castes/sentinel/abilities_sentinel.dm
/particles/toxic_slash
	icon = 'generic_particles.dmi'
	icon_state = "x"
	width = 100
	height = 100
	count = 1000
	spawning = 4
	lifespan = 9
	fade = 10
	grow = 0.2
	velocity = list(0, 0)
	position = generator(GEN_CIRCLE, 10, 10, NORMAL_RAND)
	drift = generator(GEN_VECTOR, list(0, -0.15), list(0, 0.15))
	gravity = list(0, 0.4)
	scale = generator(GEN_VECTOR, list(0.3, 0.3), list(0.9,0.9), NORMAL_RAND)
	rotation = 0
	spin = generator(GEN_NUM, 10, 20)
	color = "#7DCC00"

// status_effects/xeno_buffs.dm
/particles/drain_surge
	icon = 'generic_particles.dmi'
	icon_state = "drip"
	width = 100
	height = 100
	count = 1000
	spawning = 0.5
	lifespan = 9
	fade = 8
	fadein = 1
	grow = 0
	velocity = list(0, 0)
	position = generator(GEN_CIRCLE, 9, 9, NORMAL_RAND)
	drift = generator(GEN_VECTOR, list(0, -0.15), list(0, 0.15))
	gravity = list(0, -0.8)
	scale = 0.6
	rotation = 0
	spin = 0

// castes/queen/abilities_queen.dm
/particles/bulwark_aoe
	icon = 'generic_particles.dmi'
	icon_state = list("cross" = 1, "x" = 1, "rectangle" = 1, "up_arrow" = 1, "down_arrow" = 1, "square" = 1)
	width = 500
	height = 500
	count = 2000
	spawning = 50
	gravity = list(0, 0.1)
	color = LIGHT_COLOR_PURPLE
	lifespan = 13
	fade = 5
	fadein = 5
	scale = 0.8
	friction = generator(GEN_NUM, 0.1, 0.15)
	spin = generator(GEN_NUM, -20, 20)

// projectiles/guns/flamer.dm
/particles/flamer_fire
	icon = 'fire.dmi'
	icon_state = "bonfire"
	width = 100
	height = 100
	count = 1000
	spawning = 8
	lifespan = 0.7 SECONDS
	fade = 1 SECONDS
	grow = -0.01
	velocity = list(0, 0)
	position = generator(GEN_BOX, list(-16, -16), list(16, 16), NORMAL_RAND)
	drift = generator(GEN_VECTOR, list(0, -0.2), list(0, 0.2))
	gravity = list(0, 0.95)
	scale = generator(GEN_VECTOR, list(0.3, 0.3), list(1,1), NORMAL_RAND)
	rotation = 30
	spin = generator(GEN_NUM, -20, 20)

/particles/flamer_fire/New(set_color)
	..()
	if(set_color != "red")
		color = set_color

// MISC-31: BYOND draws no particle with z below -1 (scenes/partcal -D ZTEST). White squares at z -5 at (3,8): none.
/particles/below
	icon = 'generic_particles.dmi'
	icon_state = "square"
	count = 20
	spawning = 2
	lifespan = 10
	position = generator(GEN_BOX, list(-20, -20, -5), list(20, 20, -5))

/proc/dummy(x, y, type = /obj/dummy)
	return new type(locate(x, y, 1))

/world/New()
	..()
	new /obj/holder(null, /particles/gun_skill/scatter/debuff, dummy(3, 12))
	new /obj/holder(null, /particles/gun_skill/accuracy/debuff, dummy(6, 12))
	new /obj/holder(null, /particles/zero_form, dummy(9, 12))
	var/obj/below = new(locate(3, 8, 1))
	below.particles = new /particles/below

	// Sentinel after a drain sting with Toxic Slash on: X.color = "#7FFF00"
	var/obj/dummy/xeno/sentinel = dummy(12, 12, /obj/dummy/xeno)
	sentinel.color = "#7FFF00"
	var/obj/holder/h = new(null, /particles/drain_surge, sentinel)
	h.pixel_x = 11
	h.pixel_y = 12
	h = new(null, /particles/toxic_slash, sentinel)
	h.pixel_x = 9
	h.pixel_y = 2

	// Intoxicated humans: standing, lying at 90 and at 270 (carbon/update_transform: TurnTo, pixel_y -6)
	for(var/i in 0 to 2)
		var/obj/dummy/victim = dummy(15 + i * 3, 12)
		h = new(null, /particles/toxic_slash, victim)
		h.particles.spawning = 3
		h.pixel_x = -2
		if(i)
			var/matrix/m = matrix()
			victim.transform = m.Turn(i == 1 ? 90 : 270)
			victim.pixel_y = -6

	// Royal Bulwark: the holder on the turf under the queen
	var/turf/t = locate(6, 5, 1)
	h = new(null, /particles/bulwark_aoe, t)
	h.particles.position = generator(GEN_SQUARE, 0, 16 + (4 - 1) * 32, LINEAR_RAND)

	// Flamer fire: one /particles for each colour, shared by its fires
	var/list/shared = list()
	for(var/c in list("red", "blue", "green"))
		shared[c] = new /particles/flamer_fire(c)
	var/x = 15
	for(var/c in list("red", "blue", "green"))
		var/obj/fire/f = new(locate(x, 4, 1))
		f.particles = shared[c]
		x += 3
	for(var/y in list(3, 5))
		var/obj/fire/f = new(locate(15, y, 1))
		f.particles = shared["red"]

/mob/Login()
	..()
	loc = locate(13, 8, 1)
