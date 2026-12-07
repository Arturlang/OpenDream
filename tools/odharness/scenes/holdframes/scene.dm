// Hold of unchanged map frames (OD client): a still map is not drawn again, and each kind of change still shows.
// Verb go: one change of each kind, each on its own tiles, 0.1 s apart from 0.3 s on, while the test films the
// window. A mouse-over from the test just before go sets a colour 1 s later (MouseEntered).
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

/mob/walker
	name = "walker"
	icon = 'tiles.dmi'
	icon_state = "thing"

/obj/step
	icon = 'tiles.dmi'
	icon_state = "thing"
	maptext_width = 32
	maptext_height = 32

/obj/step/hover
	name = "hover"
	mouse_opacity = 2

/obj/step/hover/MouseEntered(location, control, params)
	spawn(10)
		color = "#00ff00"

/obj/box
	name = "box"
	icon = 'tiles.dmi'
	icon_state = "box"
	screen_loc = "1,1"

// The only icon on plane 5
/obj/step/planed
	plane = 5

/obj/plane5_master
	name = "plane 5 master"
	appearance_flags = PLANE_MASTER
	plane = 5
	screen_loc = "1,1"

/particles/sparks
	width = 64
	height = 64
	count = 40
	spawning = 4
	lifespan = 5
	velocity = list(0, 2)
	position = generator("box", list(-4, -4, 0), list(4, 4, 0))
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

var/obj/step/anim
var/obj/step/blink
var/obj/step/sparks
var/obj/step/mtext
var/obj/step/planed/planed
var/mob/walker/walker
var/obj/box/box
var/obj/plane5_master/master

/client/New()
	. = ..()
	fps = 60
	mob.loc = locate(5, 5, 1)
	anim = new(locate(2, 3, 1))
	anim.name = "anim"
	walker = new(locate(5, 3, 1))
	blink = new(locate(2, 5, 1))
	blink.name = "blink"
	new /obj/step/hover(locate(7, 5, 1))
	sparks = new(locate(8, 7, 1))
	sparks.name = "sparks"
	mtext = new(locate(2, 7, 1))
	mtext.name = "text"
	planed = new(locate(5, 8, 1))
	planed.name = "planed"
	new /obj/tint/red(locate(3, 7, 1))
	new /obj/tint/green(locate(4, 7, 1))
	new /obj/tint/blue(locate(5, 7, 1))
	new /obj/tint/half(locate(6, 7, 1))
	box = new
	master = new
	screen += box
	screen += master

/mob/verb/go()
	spawn(3)
		box.icon_state = "box2"
	spawn(4)
		mtext.maptext = "<span style='color:#ffffff'>HI</span>"
	spawn(5)
		master.color = "#ff8080"
	spawn(6)
		animate(anim, pixel_x = 16, time = 5)
	spawn(7)
		step(walker, EAST)
	spawn(8)
		blink.icon_state = "blink"
	spawn(9)
		sparks.particles = new /particles/sparks
