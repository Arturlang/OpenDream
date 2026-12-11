// PERF-16: the map draw keeps work from frame to frame (visibility test, float layer order, keep-together groups).
// A kept result must never show an old picture. Verb step N sets each object to state N (0-3); the client case
// spritecache checks the colour of each tile after each step. Eye at 11,11, view 5: tiles 6..16.
//   mover    8,11 (steps 0, 2) / 14,13 (steps 1, 3): white, no pixel offset (visibility quick test, a place change)
//   corner   16,16: cyan, at the view's corner
//   stack    10,11: float layer overlays added out of order; top: blue, red, green, red
//   groupA   12,11: KEEP_TOGETHER, its overlay yellow, purple, yellow, purple
//   groupB   12,9: KEEP_TOGETHER, a vis_contents member red, blue, red, blue (only the member's look changes)
//   groupC   10,9: KEEP_TOGETHER, a member overlay's own overlay green, cyan, green, cyan
// PERF-16 sprite list cache (each changes on odd steps and back on even ones):
//   tint     6,6: the main icon's colour red, inherited by its white overlay (white / red)
//   fade     8,6: alpha 0 (white / floor)
//   xform    10,6: transform moves it one tile east (10,6 white / 11,6 white)
//   anim     12,6: animate(color) replaced mid-way by another animate(): green / blue
//   flicker  14,6: flick() then icon_state blue (white / blue)
//   looping  16,6: a looping animate() of alpha (254-255) runs; icon_state changes (yellow / cyan)
//   glider   6,14 / 7,14: step() (a glide)
//   ghost    8,14: invisibility 10; the eye's see_invisible 0 / 10 (floor / green)
//   remade   10,14: deleted and made again each step (yellow / purple)
//   imaged   12,14: a client image (override) purple on odd steps (white / purple)
//   shown    12,13: render_source "*rt" of an obj (6,9, not drawn) whose icon_state changes (red / blue)
//   filtered 6,11: a colour filter on odd steps (white / red)
//   porthole 14,9: a turf (20,20, outside the view) in its vis_contents (multi-z open space); on that turf a lodger
//            whose icon_state changes (yellow / purple), and on odd steps a second obj there (cyan, over it)
// -D SIDE: the same on a SIDE_MAP map.

/world
	view = 5
	maxx = 21
	maxy = 21
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye
#ifdef SIDE
	map_format = SIDE_MAP
#endif

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	icon = null

/mob/eye/Login()
	..()
	loc = locate(11, 11, 1)
	client.fps = 60
	viewer = src
	if(!length(objs))
		make()

var/list/objs = list()
var/obj/mover
var/obj/stack
var/obj/groupA
var/obj/groupB
var/obj/member
var/obj/groupC
var/obj/tint
var/obj/fade
var/obj/xform
var/obj/anim
var/obj/flicker
var/obj/looping
var/obj/glider
var/obj/ghost
var/obj/remade
var/obj/imaged
var/image/override
var/obj/rtsource
var/obj/shown
var/obj/filtered
var/mob/eye/viewer
var/obj/lodger
var/obj/visitor

/obj/sc
	icon = 'tiles.dmi'
	icon_state = "white"

/proc/make()
	mover = new /obj/sc(locate(8, 11, 1))
	var/obj/corner = new /obj/sc(locate(16, 16, 1))
	corner.icon_state = "cyan"
	stack = new /obj/sc(locate(10, 11, 1))
	groupA = new /obj/sc(locate(12, 11, 1))
	groupA.appearance_flags = KEEP_TOGETHER
	groupB = new /obj/sc(locate(12, 9, 1))
	groupB.appearance_flags = KEEP_TOGETHER
	member = new /obj/sc
	member.layer = OBJ_LAYER + 1
	member.vis_flags = VIS_INHERIT_ID
	groupB.vis_contents += member
	groupC = new /obj/sc(locate(10, 9, 1))
	groupC.appearance_flags = KEEP_TOGETHER
	objs = list(mover, corner, stack, groupA, groupB, groupC)
	tint = new /obj/sc(locate(6, 6, 1))
	tint.overlays += layered("white", -1)
	fade = new /obj/sc(locate(8, 6, 1))
	fade.overlays += layered("white", -1)
	xform = new /obj/sc(locate(10, 6, 1))
	xform.overlays += layered("white", -1)
	anim = new /obj/sc(locate(12, 6, 1))
	flicker = new /obj/sc(locate(14, 6, 1))
	looping = new /obj/sc(locate(16, 6, 1))
	animate(looping, alpha = 254, time = 5, loop = -1)
	animate(alpha = 255, time = 5)
	glider = new /obj/sc(locate(6, 14, 1))
	ghost = new /obj/sc(locate(8, 14, 1))
	ghost.icon_state = "green"
	ghost.invisibility = 10
	imaged = new /obj/sc(locate(12, 14, 1))
	var/obj/source = new /obj/sc(locate(6, 9, 1))
	source.render_target = "*rt"
	rtsource = source
	shown = new /obj/sc(locate(12, 13, 1))
	shown.icon = null
	shown.render_source = "*rt"
	filtered = new /obj/sc(locate(6, 11, 1))
	var/obj/porthole = new /obj/sc(locate(14, 9, 1))
	porthole.icon = null
	porthole.vis_contents += locate(20, 20, 1)
	lodger = new /obj/sc(locate(20, 20, 1))
	set_step(0)

/proc/layered(state, layer)
	var/image/I = image('tiles.dmi', icon_state = state, layer = layer)
	return I

/proc/set_step(n)
	mover.loc = n % 2 ? locate(14, 13, 1) : locate(8, 11, 1)
	stack.overlays.Cut()
	switch(n)
		if(0)
			stack.overlays += layered("blue", -1)
			stack.overlays += layered("red", -2)
		if(1, 3)
			stack.overlays += layered("blue", -2)
			stack.overlays += layered("red", -1)
		if(2)
			stack.overlays += layered("blue", -2)
			stack.overlays += layered("green", -1.5)
	groupA.overlays.Cut()
	groupA.overlays += layered(n % 2 ? "purple" : "yellow", -1)
	member.icon_state = n % 2 ? "blue" : "red"
	// A member overlay that has an overlay of its own: only the inner look changes
	var/image/outer = layered("white", -1)
	outer.overlays += layered(n % 2 ? "cyan" : "green", -1)
	groupC.overlays.Cut()
	groupC.overlays += outer
	var/odd = n % 2
	tint.color = odd ? "#FF0000" : null
	fade.alpha = odd ? 0 : 255
	xform.transform = odd ? matrix(1, 0, 32, 0, 1, 0) : matrix()
	// A long colour change, replaced by another after 0.1 s
	animate(anim, color = "#FF0000", time = 20)
	spawn(1)
		animate(anim, color = odd ? "#0000FF" : "#00FF00", time = 0)
	if(odd)
		flick("flash", flicker)
		spawn(1)
			flicker.icon_state = "blue"
	else
		flicker.icon_state = "white"
	looping.icon_state = odd ? "cyan" : "yellow"
	if(glider.x == (odd ? 6 : 7))
		step(glider, odd ? EAST : WEST)
	if(viewer)
		viewer.see_invisible = odd ? 10 : 0
	if(remade)
		del(remade)
	remade = new /obj/sc(locate(10, 14, 1))
	remade.icon_state = odd ? "purple" : "yellow"
	if(viewer?.client)
		if(override)
			viewer.client.images -= override
			override = null
		if(odd)
			override = image('tiles.dmi', imaged, "purple")
			override.override = TRUE
			viewer.client.images += override
	rtsource.icon_state = odd ? "blue" : "red"
	filtered.filters = odd ? filter(type = "color", color = list(1,0,0, 0,0,0, 0,0,0)) : null
	lodger.icon_state = odd ? "purple" : "yellow"
	if(visitor)
		del(visitor)
	if(odd)
		visitor = new /obj/sc(locate(20, 20, 1))
		visitor.icon_state = "cyan"
		visitor.layer = OBJ_LAYER + 1
	world.log << "SPRITECACHE step [n]"

/mob/verb/step_to_state(n as num)
	set hidden = 1
	set_step(n)
