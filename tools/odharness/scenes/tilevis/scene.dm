// The client keeps the tiles of sight while the eye stays on its tile (opacity, see_invisible and the eye's tile are
// the inputs). Verb tstep N makes one change that must make the tiles be worked out again; the client case tilevis
// compares the kept tiles with ones gathered again (probe tilevis verify) after each.
//   0  reset: eye at 6,6, see_invisible 0, blocker at 4,6 clear, ghost wall at 6,8 (opaque, invisibility 10),
//      mover (opaque) at 8,8, turf 4,4 floor, no late box
//   1  the eye steps east (glide)
//   2  blocker opacity 1
//   3  see_invisible 10 (the ghost wall blocks)
//   4  blocker deleted
//   5  mover moves to 8,4
//   6  turf 4,4 becomes a wall
//   7  a late box: opaque, its icon made at run time (the client loads it after the look)
//   8  the mover steps west (a glide of an opaque atom)

/world
	view = 5
	maxx = 13
	maxy = 13
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/turf/wall
	icon = 'tiles.dmi'
	icon_state = "wall"
	opacity = 1

/obj/box
	icon = 'tiles.dmi'
	icon_state = "box"

/obj/box/ghost
	icon_state = "ghost"
	opacity = 1
	invisibility = 10

/mob/eye
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/eye/Login()
	..()
	client.fps = 60
	go_step(0)

var/obj/box/blocker
var/obj/box/ghost/ghost
var/obj/box/mover
var/obj/box/late

/mob/verb/tstep(n as num)
	set hidden = 1
	go_step(n)

/proc/go_step(n)
	var/mob/eye/E = locate() in world
	switch(n)
		if(0)
			E.loc = locate(6, 6, 1)
			// Facing the step's way: the step sends no new look, only the move
			E.dir = EAST
			E.see_invisible = 0
			if(!blocker)
				blocker = new(locate(4, 6, 1))
			blocker.opacity = 0
			if(!ghost)
				ghost = new(locate(6, 8, 1))
			if(!mover)
				mover = new(locate(8, 8, 1))
				mover.opacity = 1
			mover.loc = locate(8, 8, 1)
			new /turf/floor(locate(4, 4, 1))
			if(late)
				del(late)
		if(1)
			step(E, EAST)
		if(2)
			blocker.opacity = 1
		if(3)
			E.see_invisible = 10
		if(4)
			del(blocker)
		if(5)
			mover.loc = locate(8, 4, 1)
		if(6)
			new /turf/wall(locate(4, 4, 1))
		if(7)
			var/icon/I = icon('tiles.dmi', "box")
			I.Blend(rgb(rand(0, 255), rand(0, 255), rand(0, 255)), ICON_MULTIPLY)
			late = new(locate(5, 8, 1))
			late.icon = I
			late.opacity = 1
		if(8)
			// A glide: the drawn place moves in each frame, the tile once
			step(mover, WEST)
	world.log << "TILEVIS step [n]"
