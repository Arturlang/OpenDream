// TG-49: how late a change shows on a remote client. A 9x9 map, all in view; the mob in the middle.
// Verb prep: puts one obj on each test tile. Verb go: changes them all in one tick:
//   2,7 del       the obj is deleted (a broken table)
//   4,7 replace   deleted, a new obj with a look never sent before in its place (the table's debris)
//   6,7 state     icon_state a <-> b (looks sent before)
//   8,7 overlay   an overlay with a new colour (a new look)
//   2,3 door      flick("opening") then icon_state "open" (empty: an opened airlock)
//   4,3 pickup    moved into the mob (an item picked up)
//   6,3 recolour  a new colour (a new look on the same obj)
// Verb big N: N KB of output() text (bulk data on the reliable channel, as chat or a tgui payload).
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
	icon = 'tiles.dmi'
	icon_state = "mob"

/mob/Login()
	..()
	client.fps = 100
	loc = locate(5, 5, 1)

/obj/thing
	icon = 'tiles.dmi'
	icon_state = "a"

/obj/shard
	icon = 'tiles.dmi'
	icon_state = "thing"

var/list/things = list()

/proc/new_colour()
	return rgb(rand(40, 255), rand(40, 255), rand(40, 255))

/mob/verb/prep()
	for(var/obj/O in world)
		del(O)
	things = list()
	for(var/spot in list("del=2,7", "replace=4,7", "state=6,7", "overlay=8,7", "door=2,3", "pickup=4,3", "recolour=6,3"))
		var/list/parts = splittext(spot, "=")
		var/list/xy = splittext(parts[2], ",")
		var/obj/thing/T = new(locate(text2num(xy[1]), text2num(xy[2]), 1))
		things[parts[1]] = T

/mob/verb/go()
	var/obj/thing/T = things["del"]
	del(T)
	T = things["replace"]
	var/turf/at = T.loc
	del(T)
	var/obj/shard/S = new(at)
	S.color = new_colour()
	T = things["state"]
	T.icon_state = T.icon_state == "a" ? "b" : "a"
	T = things["overlay"]
	var/image/I = image('tiles.dmi', "ovl")
	I.color = new_colour()
	T.overlays += I
	T = things["door"]
	flick("opening", T)
	T.icon_state = "open"
	T = things["pickup"]
	T.loc = usr
	T = things["recolour"]
	// Red 200 or less: the icon is pure red, and the case wants a change of more than 24 (a red of 231 or more was
	// drawn but not seen: 1 run in 9)
	T.color = rgb(rand(40, 200), rand(40, 255), rand(40, 255))

/mob/verb/big(n as num)
	var/line = ""
	for(var/i in 1 to 1000)
		line += "x"
	for(var/i in 1 to n)
		usr << line
