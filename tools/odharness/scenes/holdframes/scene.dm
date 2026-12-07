// Hold of unchanged map frames (OD client): a still map is not drawn again, and each kind of change still shows.
// Each step verb makes its change 0.5 s after the call, while the test films the window. reset puts all back.
/world
	view = 3
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	mob = /mob/viewer

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/viewer
	icon = 'tiles.dmi'
	icon_state = "mob"

/obj/thing
	name = "thing"
	icon = 'tiles.dmi'
	icon_state = "thing"
	mouse_opacity = 2
	maptext_width = 64
	maptext_height = 32

/obj/thing/MouseEntered(location, control, params)
	color = "#00ff00"
	world.log << "MouseEntered [src]"

/obj/box
	name = "box"
	icon = 'tiles.dmi'
	icon_state = "box"
	screen_loc = "1,1"

/obj/game_master
	name = "game master"
	appearance_flags = PLANE_MASTER
	plane = 0
	screen_loc = "1,1"

/particles/sparks
	width = 96
	height = 96
	count = 40
	spawning = 4
	lifespan = 8
	velocity = list(0, 3)
	position = generator("box", list(-8, -8, 0), list(8, 8, 0))
	icon = 'tiles.dmi'
	icon_state = "spark"

// One white icon frame under three colour matrices (not plain colours: each mixes two channels) and an alpha. The
// coloured image of a frame is shared by the icons with the same frame and matrix, never by another matrix.
/obj/tint
	icon = 'tiles.dmi'
	icon_state = "white"

/obj/tint/red
	name = "tint red"
	color = list(0.5,0,0, 0.5,0,0, 0,0,0)

/obj/tint/green
	name = "tint green"
	color = list(0,0,0, 0,0.5,0, 0,0.5,0)

/obj/tint/blue
	name = "tint blue"
	color = list(0,0,0.5, 0,0,0, 0,0,0.5)

/obj/tint/half
	name = "tint half"
	alpha = 128

var/obj/thing/thing
var/obj/box/box
var/obj/game_master/master

/client/New()
	. = ..()
	fps = 60
	mob.loc = locate(5, 5, 1)
	thing = new(locate(6, 5, 1))
	new /obj/tint/red(locate(3, 7, 1))
	new /obj/tint/green(locate(4, 7, 1))
	new /obj/tint/blue(locate(5, 7, 1))
	new /obj/tint/half(locate(6, 7, 1))
	box = new
	master = new
	screen += box
	screen += master

/mob/verb/step_animate()
	spawn(5)
		animate(thing, pixel_x = 16, time = 10)

/mob/verb/step_iconanim()
	thing.icon_state = "blink"

/mob/verb/step_glide()
	spawn(5)
		step(src, EAST)

/mob/verb/step_particles()
	spawn(5)
		thing.particles = new /particles/sparks

/mob/verb/step_screen()
	spawn(5)
		box.icon_state = "box2"

/mob/verb/step_maptext()
	spawn(5)
		thing.maptext = "<span style='color:#ffffff'>HI</span>"

/mob/verb/step_plane()
	spawn(5)
		master.color = "#ff8080"

/mob/verb/reset()
	animate(thing)
	thing.pixel_x = 0
	thing.icon_state = "thing"
	thing.particles = null
	thing.maptext = null
	thing.color = null
	box.icon_state = "box"
	master.color = null
	loc = locate(5, 5, 1)
	world.log << "RESET"
