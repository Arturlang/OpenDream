#define GEN_CIRCLE "circle"
#define GEN_NUM "num"
#define GEN_VECTOR "vector"
#define NORMAL_RAND 2
#define WALL_PLANE -5

/world
	view = 7
	maxx = 15
	maxy = 15
	maxz = 1
	turf = /turf/floor
	fps = 20

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	invisibility = 101

/particles/shuttle_dust
	icon = 'dust.dmi'
	icon_state = "smoke"
	width = 750
	height = 750
	count = 1000
	spawning = 20
	lifespan = 8
	fade = 50
	grow = 0.3
	velocity = list(0, 0)
	position = generator(GEN_CIRCLE, 160, 160, NORMAL_RAND)
	gravity = list(0, 0)
	scale = generator(GEN_VECTOR, list(1, 1), list(2,2), NORMAL_RAND)
	rotation = 0
	spin = generator(GEN_NUM, -20, 20)

/obj/holder
	mouse_opacity = 0
	layer = 4.5
	vis_flags = VIS_INHERIT_PLANE
	appearance_flags = KEEP_APART|TILE_BOUND

/obj/holder/New(loc)
	..()
	particles = new /particles/shuttle_dust
	var/turf/T = loc
	T.vis_contents += src
	plane = WALL_PLANE
	var/width = 7
	var/height = 9
	particles.position = generator(GEN_CIRCLE, width*12, height*12, NORMAL_RAND)
	particles.width = width * 65
	particles.height = height * 65

/mob/Login()
	..()
	loc = locate(8, 8, 1)
	spawn(10)
		while(client)
			var/obj/holder/H = new(locate(8, 8, 1))
			sleep(40)
			var/turf/T = H.loc
			T.vis_contents -= H
			del(H)
			sleep(40)
