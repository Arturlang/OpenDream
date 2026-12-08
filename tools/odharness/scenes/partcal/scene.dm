// Particle calibration (MISC-31): simple particle sets, one var changed at a time, on black. 5x5 regions of 5x5
// tiles, the holder in the middle tile. Blue marks at (1,1) and (25,25) give the grid in a shot.
// -D FPS10: world.fps 10 (default 20, as TGMC). -D HOLDERS: row y=18 has the holder/alpha controls.
// BYOND 516.1686, DreamSeeker film (scratch tool pcal.py: "ink" = sum of brightness a frame):
//   live count = spawning * lifespan (n1..n5), count caps it; a particle tick is 0.1 s also at world.fps 20 (v1:
//   20 px/s at velocity 2); fade, fadein, alpha in color, holder alpha, BLEND_ADD, scale 2, grow on the 8x8 square:
//   as OD. A plain particle (scale 1, no turn) is drawn on whole pixels, sharp (g1). Scaled or turned ones are
//   bilinear and much fainter: "x" ink g1 21479, h1 (scale 0.6) 2551, h5 (spin) 11500, g4 (TGMC toxic_slash) 5884.
/world
	maxx = 25
	view = "25x25"
	maxy = 25
	maxz = 1
	turf = /turf/black
#ifdef FPS10
	fps = 10
#else
	fps = 20
#endif

/client
	fps = 60

// Opaque black: OD draws a translucent pixel over the empty map darker than BYOND (alpha 128 white: 92, BYOND 128)
/turf/black
	icon = 'tile.dmi'
	icon_state = "black"

/mob
	invisibility = 101

/obj/mark
	icon = 'tile.dmi'
	icon_state = "mark"

/obj/grey
	icon = 'tile.dmi'
	icon_state = "grey"
	layer = 2

/obj/holder
	layer = 4

/obj/holder/New(loc, ptype)
	..()
	particles = new ptype

/particles/cal
	icon = 'dot.dmi'
	icon_state = "dot"
	width = 160
	height = 160
	count = 1000
	spawning = 1
	lifespan = 10
	position = generator("box", list(-44, -44), list(44, 44), UNIFORM_RAND)

// Row y=13: live count
/particles/cal/n1
/particles/cal/n2
	lifespan = 20
/particles/cal/n3
	spawning = 0.5
	lifespan = 20
/particles/cal/n4
	spawning = 5
	count = 15
/particles/cal/n5
	spawning = 2
	lifespan = generator("num", 5, 15)

// Row y=8: alpha over life, size
/particles/cal/f1
	lifespan = 20
	fade = 20
/particles/cal/f2
	lifespan = 20
	fadein = 20
/particles/cal/f3
	lifespan = 20
	fade = 10
	fadein = 10
/particles/cal/s1
	icon = 'sq.dmi'
	icon_state = "sq"
	spawning = 0.3
	scale = 2
/particles/cal/s2
	icon = 'sq.dmi'
	icon_state = "sq"
	spawning = 0.3
	lifespan = 20
	grow = 0.1

// Row y=3: time (one mover), blending, colour alpha
/particles/cal/v1
	count = 1
	lifespan = 70
	position = list(-70, 0)
	velocity = list(2, 0)
/particles/cal/b
	icon = 'sq.dmi'
	icon_state = "sq"
	spawning = 0.5
	color = "#404040"
/particles/cal/x1
	icon = 'sq.dmi'
	icon_state = "sq"
	spawning = 1
	lifespan = 13
	fade = 5
	fadein = 5
	color = "#952CF4"
/particles/cal/x2
	color = "#FFFFFF80"
	lifespan = 20

// Row y=23: TGMC's small icons (generic_particles.dmi: 3x3 shapes in a 32x32 frame), scale, spin, gradient
/particles/cal/g1
	icon = 'generic_particles.dmi'
	icon_state = "x"
	lifespan = 20
/particles/cal/g1/h1
	scale = 0.6
/particles/cal/g1/h2
	spawning = 2
	lifespan = 9
	grow = 0.2
/particles/cal/g1/h3
	spawning = 2
	lifespan = 9
	fade = 10
/particles/cal/g1/h4
	scale = generator("vector", list(0.3, 0.3), list(0.9, 0.9), NORMAL_RAND)
/particles/cal/g1/h5
	spin = generator("num", 10, 20)
/particles/cal/g2
	icon = 'generic_particles.dmi'
	icon_state = "cross"
	lifespan = 20
	scale = 0.8
/particles/cal/g3
	icon = 'generic_particles.dmi'
	icon_state = "cross"
	lifespan = 20
	scale = 0.8
	spin = generator("num", -20, 20)
/particles/cal/g4
	icon = 'generic_particles.dmi'
	icon_state = "x"
	spawning = 2
	lifespan = 9
	fade = 10
	grow = 0.2
	scale = generator("vector", list(0.3, 0.3), list(0.9, 0.9), NORMAL_RAND)
	spin = generator("num", 10, 20)
/particles/cal/g5
	icon = 'generic_particles.dmi'
	icon_state = "down_arrow"
	spawning = 2
	lifespan = 10
	fade = 8
	color = 1
	color_change = 0.05
	gradient = list(1, "#f00", 2, "#ff0", "loop")

// TGMC gun_skill.dm /particles/gun_skill/scatter/debuff (King Off-Guard)
/particles/og
	count = 30
	spawning = 3
	gravity = list(0, -0.03)
	icon = 'generic_particles.dmi'
	icon_state = "down_arrow"
	lifespan = 10
	fade = 8
	color = 1
	color_change = 0.05
	gradient = list(1, "#f00", 2, "#ff0", "loop")
	position = generator("sphere", 0, 14, NORMAL_RAND)
/particles/og/flat
	position = generator("circle", 0, 14, NORMAL_RAND)
/particles/og/even
	position = generator("sphere", 0, 14, UNIFORM_RAND)

/obj/ogmob
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE

/obj/oghold
	vis_flags = VIS_INHERIT_PLANE
	appearance_flags = KEEP_APART|TILE_BOUND

/obj/oghold/New(loc, ptype)
	..()
	particles = new ptype

/obj/sq
	icon = 'sq.dmi'
	icon_state = "sq"

/obj/kt
	appearance_flags = KEEP_TOGETHER

/world/New()
	..()
	new /obj/mark(locate(1, 1, 1))
	new /obj/mark(locate(25, maxy, 1))
#ifdef HOLDERS
	// Row y=18 (OD and BYOND alike, 2026-12-08): an obj at alpha 128 and one at 255; holders at alpha 128, in a
	// KEEP_TOGETHER obj's vis_contents, in a turf's vis_contents, in a plain obj's vis_contents
	var/obj/o = new /obj/sq(locate(3, 18, 1))
	o.alpha = 128
	o = new /obj/sq(locate(3, 18, 1))
	o.pixel_x = 16
	new /obj/grey(locate(2, 18, 1))
	o = new /obj/sq(locate(2, 18, 1))
	o.alpha = 128
	o.layer = 5
	var/obj/holder/hh = new(locate(8, 18, 1), /particles/cal/n2)
	hh.alpha = 128
	var/obj/kt/k = new(locate(13, 18, 1))
	hh = new(null, /particles/cal/n2)
	k.vis_contents += hh
	hh = new(null, /particles/cal/n2)
	var/turf/tt = locate(18, 18, 1)
	tt.vis_contents += hh
	var/obj/p = new(locate(23, 18, 1))
	hh = new(null, /particles/cal/n2)
	p.vis_contents += hh
#elif defined(ZTEST)
	// Row y=18: the "x" particle (g1) at a fixed z: -5, -0.5, 0, 0.5, 5
#ifdef ZTEST2
	var/list/zs = list(-0.9, -1, -1.1, -2, -4)
#else
	var/list/zs = list(-5, -0.5, 0, 0.5, 5)
#endif
	for(var/j in 1 to 5)
		var/obj/holder/zh = new(locate(j * 5 - 2, 18, 1), /particles/cal/g1)
		zh.particles.position = generator("box", list(-44, -44, zs[j]), list(44, 44, zs[j]), UNIFORM_RAND)
#elif defined(OFFGUARD)
	// Row y=18: TGMC Off-Guard (gun_skill scatter debuff) as it is, then one thing changed each
	new /obj/holder(locate(3, 18, 1), /particles/og)
	new /obj/holder(locate(8, 18, 1), /particles/og/flat)
	var/obj/ogmob/m = new(locate(13, 18, 1))
	var/obj/oghold/oh = new(null, /particles/og)
	m.vis_contents += oh
	m = new(locate(18, 18, 1))
	oh = new(null, /particles/og)
	oh.appearance_flags = KEEP_APART
	m.vis_contents += oh
	// The last one over turfs with no icon: are particles with z below 0 behind the turf, or not drawn?
	for(var/turf/t in block(locate(21, 16, 1), locate(25, 20, 1)))
		t.icon = null
	new /obj/holder(locate(23, 18, 1), /particles/og)
#else
	// Row y=18: the "x" icon with one var each
	var/list/row18 = list(/particles/cal/g1/h1, /particles/cal/g1/h2, /particles/cal/g1/h3, /particles/cal/g1/h4, /particles/cal/g1/h5)
	for(var/j in 1 to 5)
		new /obj/holder(locate(j * 5 - 2, 18, 1), row18[j])
#endif
	var/list/types = list(
		/particles/cal/n1, /particles/cal/n2, /particles/cal/n3, /particles/cal/n4, /particles/cal/n5,
		/particles/cal/f1, /particles/cal/f2, /particles/cal/f3, /particles/cal/s1, /particles/cal/s2,
		/particles/cal/v1, /particles/cal/b, /particles/cal/b, /particles/cal/x1, /particles/cal/x2,
		/particles/cal/g1, /particles/cal/g2, /particles/cal/g3, /particles/cal/g4, /particles/cal/g5)
	var/i = 0
	for(var/y in list(13, 8, 3, 23))
		for(var/x in list(3, 8, 13, 18, 23))
			i++
			var/obj/holder/h = new(locate(x, y, 1), types[i])
			if(i == 12 || i == 13)
				for(var/turf/t in block(locate(x - 2, y - 2, 1), locate(x + 2, y + 2, 1)))
					new /obj/grey(t)
				if(i == 12)
					h.blend_mode = BLEND_ADD

/mob/Login()
	..()
	loc = locate(13, 8, 1)
