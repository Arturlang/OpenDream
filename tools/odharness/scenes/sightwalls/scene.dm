// SIGHT-25 (OD only): /tg/ NebulaStation's engine corridor (map x 108-132, y 84-106 of its lower station level) in
// small: walls (#), full-tile windows (W: clear, dense), glass airlocks (D: clear), closed doors (O: opaque), lockers
// (L), lamps (*). Engine light on plane 10 (multiplied over the map); Line of sight on (od_sight_rays). The viewer
// stands at 13,12 (/tg/ 120,95): beside a wall row to its west, the window and door column 3 tiles east, lockers
// behind it. Verbs: goto_xy(x, y), rays(on), lightonly(on): a white plate under the light (the frame is the light
// and the shading alone), lamps(on), sightflags(sight).
#define LIGHTING_PLANE 10

/world
	maxx = 25
	maxy = 23
	maxz = 1
	fps = 20
	view = 7
	turf = /turf/floor
	mob = /mob/walker

/turf/floor
	icon = 'light.dmi'
	icon_state = "floor"

/turf/wall
	icon = 'light.dmi'
	icon_state = "wall"
	density = 1
	opacity = 1

/obj/window
	icon = 'light.dmi'
	icon_state = "white"
	color = "#8040C0"
	density = 1

/obj/glassdoor
	icon = 'light.dmi'
	icon_state = "white"
	color = "#C0A020"
	density = 1

/obj/door
	icon = 'light.dmi'
	icon_state = "white"
	color = "#806020"
	density = 1
	opacity = 1

/obj/locker
	icon = 'light.dmi'
	icon_state = "white"
	color = "#D02020"
	density = 1

/obj/lamp

/mob/walker
	invisibility = 101
	see_invisible = 25

/atom/movable/screen
	appearance_flags = PLANE_MASTER
	screen_loc = "CENTER"

/atom/movable/screen/lighting
	plane = LIGHTING_PLANE
	blend_mode = BLEND_MULTIPLY

// With DELTA: a corridor of /tg/ DeltaStation by arrivals. Walls with rows of windows between them (y 14 and x 10),
// a wall one tile wide like the one its sign hangs on (15,14), and a room behind the windows.
#ifdef DELTA
var/list/map_rows = list(
	".....#...#...............",
	".....#...#...............",
	".....#...#...............",
	".....#...#...............",
	".....#...#...............",
	".....#DDD#...............",
	"....#...*....*...........",
	"....#....................",
	"....#....................",
	".....#...##WWW#WWW#WWW#WW",
	".....#...LW..............",
	".....#...LW........*.....",
	".....#....W..............",
	".....#..*########W.......",
	".....#...#......#........",
	".....#...W.*....#........",
	".....#*..W......#........",
	".....#...W......#........",
	".....#...########........",
	".....#...#...............",
	".....#...#...............",
	".....#...#...............",
	".....#...#...............")
#else
var/list/map_rows = list(
	"##WWW#WDW#WWW##OO######D#",
	".....L...L.......*.#..*..",
	".........................",
	".*...........*...*.......",
	"##WWW#WDW#WWW##....###WDW",
	"#*...........*##...#.*...",
	".......*.......W...#.....",
	"...............D...D.....",
	".....##D##.....WLLL#.....",
	".....#..*#.....#####.....",
	"...####D####...WLL.##WWD#",
	"..........*....D....#....",
	"...............#...*#*...",
	"....*..........D....#*...",
	"...####W####...W...###...",
	"...............#####.###*",
	"L......*.......O.#....WL.",
	"#*...........*##W#....W..",
	"##WDW#.W.#WDW##.......WW.",
	".#...........#.........WW",
	".#...........#..........",
	".#...........#...........",
	".#...........#...........")
#endif

var/list/lamps = list()

/world/New()
	..()
	for(var/j in 1 to length(map_rows))
		var/row = map_rows[j]
		var/y = length(map_rows) + 1 - j
		for(var/x in 1 to length(row))
			var/turf/T = locate(x, y, 1)
			switch(copytext(row, x, x + 1))
				if("#")
					new /turf/wall(T)
				if("W")
					new /obj/window(T)
				if("D")
					new /obj/glassdoor(T)
				if("O")
					new /obj/door(T)
				if("L")
					new /obj/locker(T)
				if("*")
					lamps += new /obj/lamp(T)
	od_light_plane(LIGHTING_PLANE, 0.01)
	od_sight_rays(1)
	relight(1)

/proc/relight(on)
	for(var/obj/lamp/L in lamps)
		od_set_light(L, on ? 5 : 0, on ? 1 : 0, "#FFFFFF")

/mob/walker/Login()
	..()
	client.screen += new /atom/movable/screen/lighting
	loc = locate(13, 12, 1)

/mob/verb/goto_xy(x as num, y as num)
	var/old = animate_movement
	animate_movement = NO_STEPS
	loc = locate(x, y, 1)
	animate_movement = old

// A green mob on host x, y
/mob/marker
	icon = 'light.dmi'
	icon_state = "white"
	color = "#00FF00"

/mob/verb/marker(x as num, y as num)
	for(var/mob/marker/M in world)
		M.loc = locate(x, y, 1)
		return
	new /mob/marker(locate(x, y, 1))

// The green mob slides back and forth
/mob/verb/wave()
	for(var/mob/marker/M in world)
		animate(M, pixel_x = 14, time = 4, loop = -1)
		animate(pixel_x = -14, time = 4)

/mob/verb/rays(on as num)
	od_sight_rays(on)

/mob/verb/sightflags(flags as num)
	sight = flags

/mob/verb/lamps_on(on as num)
	relight(on)

/obj/white_plate
	icon = 'light.dmi'
	icon_state = "floor"
	color = list(0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1)
	screen_loc = "SOUTHWEST to NORTHEAST"
	plane = 5

/mob/verb/lightonly(on as num)
	for(var/obj/white_plate/W in client.screen)
		client.screen -= W
	if(on)
		client.screen += new /obj/white_plate

/obj/rail
	icon = 'light.dmi'
	icon_state = "white"
	color = "#20A0A0"
	pixel_y = -16

// Rails hanging half over the tile south of them, all over the dark hall in the north east
/mob/verb/rails()
	for(var/turf/T in block(locate(11, 16, 1), locate(world.maxx, world.maxy, 1)))
		new /obj/rail(T)

/mob/verb/stepglide(dir as num, size as num)
	animate_movement = SLIDE_STEPS
	glide_size = size
	step(src, dir)
