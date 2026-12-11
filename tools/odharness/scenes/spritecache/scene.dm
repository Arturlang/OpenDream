// PERF-16: the map draw keeps work from frame to frame (visibility test, float layer order, keep-together groups).
// A kept result must never show an old picture. Verb step N sets each object to state N (0-3); the client case
// spritecache checks the colour of each tile after each step. Eye at 11,11, view 5: tiles 6..16.
//   mover    8,11 (steps 0, 2) / 14,13 (steps 1, 3): white, no pixel offset (visibility quick test, a place change)
//   corner   16,16: cyan, at the view's corner
//   stack    10,11: float layer overlays added out of order; top: blue, red, green, red
//   groupA   12,11: KEEP_TOGETHER, its overlay yellow, purple, yellow, purple
//   groupB   12,9: KEEP_TOGETHER, a vis_contents member red, blue, red, blue (only the member's look changes)
//   groupC   10,9: KEEP_TOGETHER, a member overlay's own overlay green, cyan, green, cyan

/world
	view = 5
	maxx = 21
	maxy = 21
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	icon = null

/mob/eye/Login()
	..()
	loc = locate(11, 11, 1)
	client.fps = 60
	if(!length(objs))
		make()

var/list/objs = list()
var/obj/mover
var/obj/stack
var/obj/groupA
var/obj/groupB
var/obj/member
var/obj/groupC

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
	world.log << "SPRITECACHE step [n]"

/mob/verb/step_to_state(n as num)
	set hidden = 1
	set_step(n)
