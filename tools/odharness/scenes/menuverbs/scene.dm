// Which verbs the right-click menu lists for each "set src" (or none) on objs, mobs, turfs and areas, and their range.
// The player stands at (5,5). The objs "here", "near" and "two" are 0, 1 and 2 tiles to the right, and "held" is on the
// screen at (1,1). The mobs "other" and "far" are one and two tiles up. The player enters a closet on its tile once
// hide.txt exists.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	turf = /turf/floor
	area = /area/place

#define VERBS(T) \
/##T/verb/none() { } \
/##T/verb/eq_usr() { set src = usr; } \
/##T/verb/in_usr() { set src in usr; } \
/##T/verb/in_usr_contents() { set src in usr.contents; } \
/##T/verb/eq_usr_loc() { set src = usr.loc; } \
/##T/verb/eq_view_1() { set src = view(1); } \
/##T/verb/in_view_0() { set src in view(0); } \
/##T/verb/in_view_1() { set src in view(1); } \
/##T/verb/in_view() { set src in view(); } \
/##T/verb/eq_oview_1() { set src = oview(1); } \
/##T/verb/in_oview_1() { set src in oview(1); } \
/##T/verb/eq_range_1() { set src = range(1); } \
/##T/verb/in_range_1() { set src in range(1); } \
/##T/verb/in_orange_1() { set src in orange(1); } \
/##T/verb/in_world() { set src in world; } \
/##T/verb/takes_num(n as num) { set src in view(1); } \
/##T/verb/takes_obj(obj/O in view(1)) { set src in view(1); }

VERBS(obj/thing)
VERBS(mob)
VERBS(turf/floor)
VERBS(area/place)

/turf/floor
	name = "floor"
	icon = 'arrow.dmi'
	icon_state = "floor"

/area/place
	name = "place"

/obj
	icon = 'arrow.dmi'
	icon_state = "arrow"

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"

/client/verb/of_client()

/client/verb/client_arg(obj/O in view())

// Verbs of "near" that have an atom argument. "plain" (up right of the player) has no verbs of its own
/obj/thing/near/verb/in_view_takes_obj(obj/O in view())
	set src in view(1)
/obj/thing/near/verb/eq_view_takes_obj(obj/O in view())
	set src = view(1)

// The player's own verbs, listed on valid targets for their argument
/mob/player/verb/arg_view_1(atom/A in view(1))
/mob/player/verb/arg_view_0(atom/A in view(0))
/mob/player/verb/arg_view(atom/A in view())
/mob/player/verb/arg_oview_1(atom/A in oview(1))
/mob/player/verb/arg_range_1(atom/A in range(1))
/mob/player/verb/arg_orange_1(atom/A in orange(1))
/mob/player/verb/arg_world(atom/A in world)
/mob/player/verb/arg_usr(atom/A in usr)
/mob/player/verb/arg_usr_loc(atom/A in usr.loc)
/mob/player/verb/arg_any(atom/A)
/mob/player/verb/arg_obj(obj/O)
/mob/player/verb/arg_mob(mob/M)
/mob/player/verb/arg_turf(turf/T)
/mob/player/verb/arg_area(area/A)
/mob/player/verb/arg_second(n as num, obj/O in view(1))

/proc/thing(name, type, x, y)
	var/atom/movable/O = new type(locate(x, y, 1))
	O.name = name
	return O

/mob/player/Login()
	..()
	name = "player"
	loc = locate(5, 5, 1)
	thing("here", /obj/thing, 5, 5)
	thing("near", /obj/thing/near, 6, 5)
	thing("plain", /obj, 6, 6)
	thing("two", /obj/thing, 7, 5)
	thing("other", /mob, 5, 6)
	thing("far", /mob, 5, 7)
	var/obj/held = thing("held", /obj/thing, 1, 1)
	held.loc = src
	held.screen_loc = "1,1"
	client.screen += held
	fdel("hide.txt")
	text2file("ready", "events_[ENGINE].txt")
	while(!fexists("hide.txt"))
		sleep(2)
	var/obj/closet = thing("closet", /obj/thing, 5, 5)
	thing("inside", /obj/thing, 5, 5).loc = closet
	loc = closet
	text2file("hidden", "events_[ENGINE].txt")

/world
	mob = /mob/player
