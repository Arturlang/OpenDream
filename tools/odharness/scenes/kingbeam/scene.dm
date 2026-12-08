// T54 King's Zero-Form Energy Beam charge fade-in, copied from TGMC (code/datums/beam.dm, castes/king/
// abilities_king.dm). The beam type's Initialize() sets alpha 0 and animates it to 255 over the 2 s charge.
// Row y=6: the game's path: visuals = new beam_type() in nullspace (fades), Draw(): each segment new beam_type
// (fades), vis_contents += visuals, then segment.alpha = 255 set at once; the last segment has its own cut icon.
// Row y=4: segments alone: new beam_type, own icon, then alpha = 255 (no vis_contents).
// Row y=2: visuals alone: the fading nullspace object in the vis_contents of plain objects.
// Verb fire draws all three rows again. -D AUTO: fires every 4 s (BYOND film). byond.png: BYOND 516 shot of -D AUTO
// (window 496x340), the rows at their end. BYOND film: rows 2 and 3 rise linearly over 2 s, row 1 as the square.
#define ZEROFORM_CHARGE_TIME 20

/world
	view = "15x9"
	maxx = 15
	maxy = 9
	maxz = 1
	fps = 20

/client
	fps = 60

/mob
	invisibility = 101

/obj/effect/ebeam
	mouse_opacity = 0
	layer = 4.8
	icon = null
	var/datum/beam/owner

/obj/effect/ebeam/New(loc, beam_owner)
	..()
	owner = beam_owner
	alpha = 0
	animate(src, alpha = 255, time = ZEROFORM_CHARGE_TIME)

/obj/plain
	mouse_opacity = 0
	layer = 4.8

/datum/beam
	var/list/elements = list()
	var/obj/effect/ebeam/visuals
	var/turf/origin
	var/turf/target
	var/mode

/datum/beam/New(turf/origin, turf/target, mode)
	src.origin = origin
	src.target = target
	src.mode = mode

/datum/beam/proc/Start()
	visuals = new /obj/effect/ebeam()
	visuals.icon = 'beam.dmi'
	visuals.icon_state = "plasmabeam"
	visuals.color = null
	visuals.vis_flags = VIS_INHERIT_PLANE|VIS_INHERIT_LAYER
	visuals.layer = 4.8
	Draw()

/datum/beam/proc/Draw()
	var/length = (target.x - origin.x) * 32
	var/matrix/rot_matrix = matrix()
	rot_matrix.Turn(90)
	for(var/N in 0 to length - 1 step 32)
		var/atom/movable/segment
		if(mode == 3)
			segment = new /obj/plain(origin)
		else
			segment = new /obj/effect/ebeam(origin, src)
		elements += segment
		if(mode == 2)
			segment.icon = 'beam.dmi'
			segment.icon_state = "plasmabeam"
		else if(N + 32 > length && mode == 1)
			var/icon/terminal_icon = new('beam.dmi', "plasmabeam")
			terminal_icon.DrawBox(null, 1, 20, 32, 32)
			segment.icon = terminal_icon
			segment.color = null
		else
			segment.vis_contents += visuals
		segment.transform = rot_matrix
		var/Pixel_x = round(sin(90) + 32 * sin(90) * (N + 16) / 32, 1)
		var/final_x = segment.x
		if(abs(Pixel_x) > 32)
			final_x += round(Pixel_x / 32)
			Pixel_x %= 32
		segment.loc = locate(final_x, segment.y, segment.z)
		if(mode != 3)
			segment.alpha = 255
		segment.layer = 4.8
		segment.pixel_x = Pixel_x
		segment.pixel_y = 0

/datum/beam/proc/Clear()
	for(var/atom/movable/A in elements)
		A.loc = null
	elements.Cut()
	visuals = null

var/list/beams = list()

/proc/fire()
	for(var/datum/beam/B in beams)
		B.Clear()
	beams.Cut()
	var/rows = list(6, 4, 2)
	for(var/i in 1 to 3)
		var/datum/beam/B = new(locate(2, rows[i], 1), locate(12, rows[i], 1), i)
		beams += B
		spawn(0)
			B.Start()
	world.log << "FIRED [world.time]"

/mob/verb/fire_beam()
	set name = "fire"
	fire()

/mob/Login()
	..()
	loc = locate(8, 5, 1)
#ifdef AUTO
	spawn(10)
		while(client)
			fire()
			sleep(40)
#endif
