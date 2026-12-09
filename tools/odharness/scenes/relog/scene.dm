// MISC-46: a player joins again (new client, lost link, second login) and must see all objects; objects made and
// deleted while away, and an object deleted after the rejoin, must be right.
// 61x61 map, a rock on each second tile, a door with an overlay at 18,16, a vis_contents holder at 14,16 whose item
// is in no place, all on level 3. The mob starts at 16,16,3. BULK objs in no place with a long maptext each: many
// looks, so the client's list of all looks is big and comes after the first map state. Log: events_od.txt.
// Verbs: deldoor (del), nulldoor (loc = null), mkdoor, away N (N new rocks named "late" at 12..,14), unlate.

/world
	view = 7
	maxx = 61
	maxy = 61
	maxz = 3
	turf = /turf/floor

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob
	icon = 'tiles.dmi'
	icon_state = "mob"

/obj/rock
	name = "rock"
	icon = 'debris.dmi'
	icon_state = "rock"

/obj/door
	name = "door"
	icon = 'debris.dmi'
	icon_state = "rock"
	color = "#ff0000"
	density = 1
	opacity = 1

/obj/door/New()
	..()
	var/image/I = image('tiles.dmi', icon_state = "mob", layer = MOB_LAYER + 1)
	I.color = "#0000ff"
	overlays += I

/obj/visitem
	name = "visitem"
	icon = 'debris.dmi'
	icon_state = "rock"
	color = "#00ff00"

var/obj/door/door
var/logins = 0
var/list/bulk = list()
#ifndef BULK
#define BULK 3000
#endif

/obj/bulk

/world/New()
	..()
	fdel("events_od.txt")
	for(var/turf/T in world)
		if((T.x + T.y) % 2 == 0)
			new /obj/rock(T)
	door = new(locate(18, 16, 3))
	var/obj/rock/holder = new(locate(14, 16, 3))
	holder.name = "holder"
	var/obj/visitem/V = new
	holder.vis_contents += V
	// Many looks (as a big game has): the client's list of all looks comes after the first map state
	for(var/i in 1 to BULK)
		var/hex = ""
		for(var/k in 1 to 32)
			hex += md5("[i]-[k]")
		var/obj/bulk/B = new
		B.maptext = hex
		bulk += B

/proc/note(text)
	text2file("[text]", "events_od.txt")

/mob/var/placed = 0

/mob/Login()
	..()
	logins++
	if(!placed)
		placed = 1
		loc = locate(16, 16, 3)
	note("login [logins] [key]")

/mob/verb/deldoor()
	if(door)
		del(door)
	note("deldoor")

/mob/verb/nulldoor()
	if(door)
		door.loc = null
	note("nulldoor")

/mob/verb/mkdoor()
	if(!door)
		door = new(locate(18, 16, 3))
	else
		door.loc = locate(18, 16, 3)
	note("mkdoor")

/mob/verb/away(n as num)
	for(var/i in 1 to n)
		var/obj/rock/R = new(locate(11 + i, 14, 3))
		R.name = "late"
	note("away [n]")

/mob/verb/unlate()
	for(var/obj/rock/R in world)
		if(R.name == "late")
			del(R)
	note("unlate")
