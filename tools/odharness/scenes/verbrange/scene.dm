// How far a verb in the right-click menu reaches: "set src in view(1)" and "obj/O in view(2)". OD offered them on every
// atom in view, and listed atoms with no verb at all. After the DM reference and view() on BYOND, the menu itself isn't
// recorded. The player stands at (5,5), "near", "two" and "three" are 1, 2 and 3 tiles to the right and
// "plain", with no verbs of its own, is 3 tiles up, and "wide" starts 3 tiles to the left and is 3 tiles wide. "held" is on the screen at (1,1).
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor

/turf/floor
	name = "floor"
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj
	icon = 'arrow.dmi'
	icon_state = "arrow"

/obj/thing/verb/in_view_1()
	set src in view(1)
	text2file("in_view_1 [name]", "events_od.txt")

/obj/thing/verb/in_oview_1()
	set src in oview(1)
	text2file("in_oview_1 [name]", "events_od.txt")

/obj/thing/verb/in_range_2()
	set src in range(2)
	text2file("in_range_2 [name]", "events_od.txt")

/obj/thing/verb/in_view()
	set src in view()
	text2file("in_view [name]", "events_od.txt")

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"

/mob/verb/pull(obj/O in oview(1))
	text2file("pull [O]", "events_od.txt")

/mob/verb/look(atom/A in view(2))
	text2file("look [A]", "events_od.txt")

/proc/thing(name, type, x, y)
	var/obj/O = new type(locate(x, y, 1))
	O.name = name
	return O

/mob/Login()
	..()
	name = "player"
	loc = locate(5, 5, 1)
	thing("near", /obj/thing, 6, 5)
	thing("two", /obj/thing, 7, 5)
	thing("three", /obj/thing, 8, 5)
	thing("plain", /obj, 5, 8)
	var/obj/wide = thing("wide", /obj/thing, 2, 5)
	wide.bound_width = 96
	var/obj/held = thing("held", /obj/thing, 1, 1)
	held.loc = src
	held.screen_loc = "1,1"
	client.screen += held

/mob/verb/hide()
	var/obj/closet = thing("closet", /obj/thing, 5, 5)
	loc = closet
