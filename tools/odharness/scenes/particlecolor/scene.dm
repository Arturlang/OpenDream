// T41 (TGMC: melee hits show grey smoke like a gun's): a blood splatter (bloodsplatter/Initialize) makes a
// particle holder with /particles/splatter (smoke5 puffs, 96x96.dmi) and then sets particles.color to the blood
// colour. OD did not use particles.color at all: the puffs were the icon's grey. Here the puffs are made red after
// creation (left, 3,4) and in the type (right, 6,4): both must be red.
#define SECONDS *10

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/particles/puff
	icon = 'smoke.dmi'
	icon_state = "smoke5"
	width = 300
	height = 300
	count = 20
	spawning = 4
	lifespan = 1 SECONDS
	fade = 0.3 SECONDS
	scale = 0.3
	velocity = list(0, 0)
	position = generator("box", list(-12, -12), list(12, 12))

/particles/puff/red
	color = "#ff0000"

/obj/holder
	mouse_opacity = 0
	layer = 5

/world/New()
	..()
	var/obj/holder/a = new(locate(3, 4, 1))
	a.particles = new /particles/puff
	a.particles.color = "#ff0000"
	var/obj/holder/b = new(locate(6, 4, 1))
	b.particles = new /particles/puff/red

/mob/Login()
	..()
	loc = locate(5, 5, 1)
