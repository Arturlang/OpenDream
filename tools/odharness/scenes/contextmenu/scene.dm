// The right-click menu as BYOND shows it (measured on TGMC, tour steps menu_stack and menu_self):
// - entries: the atom drawn on top first, the turf last; an atom with no name is not listed
// - verbs: sorted by category, then by name, a verb with no category first; not in the order they were added
// - an untyped /atom/movable argument takes an obj or a mob, so the verb is not offered on a turf
// - an argument "in oview()" is not offered on usr
// - an argument "as anything" is not offered on any atom (TGMC's "Imaginary Friend": "mob/living/M AS in list",
//   AS is "as anything"); the same verb without "as" is offered on mobs ("Give Mob")
// The player stands at (4,4); a crate and a nameless obj are at (5,4).
/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor

/turf/floor
	name = "floor"
	icon = 'arrow.dmi'
	icon_state = "floor"

/obj/crate
	name = "crate"
	icon = 'arrow.dmi'
	icon_state = "arrow"
	layer = OBJ_LAYER

/obj/nameless
	name = ""
	icon = 'arrow.dmi'
	icon_state = "dot"
	layer = 10

/mob
	icon = 'arrow.dmi'
	icon_state = "arrow"

/mob/Login()
	..()
	loc = locate(4, 4, 1)
	new /obj/crate(locate(5, 4, 1))
	new /obj/nameless(locate(5, 4, 1))
	// Added in an order that is neither sorted by name nor by category
	verbs += /mob/proc/zeta_debug
	verbs += /mob/proc/alpha_fun
	verbs += /mob/proc/beta_nocat
	verbs += /mob/proc/movable_only
	verbs += /mob/proc/not_on_me
	client.verbs += /client/proc/give_thing
	client.verbs += /client/proc/imaginary_thing

/client/proc/give_thing(mob/M in world)
	set category = "Admin"
	set name = "Give Thing"
	set popup_menu = TRUE

/client/proc/imaginary_thing(mob/M as anything in world)
	set category = "Admin"
	set name = "Imaginary Thing"
	set popup_menu = TRUE

/mob/proc/zeta_debug(atom/A as obj|mob|turf in view())
	set category = "Debug"
	set name = "Zeta Debug"

/mob/proc/alpha_fun(atom/A as obj|mob|turf in view())
	set category = "Admin.Fun"
	set name = "Alpha Fun"

/mob/proc/beta_nocat(atom/A as obj|mob|turf in view())
	set category = null
	set name = "Beta No Category"

/mob/proc/movable_only(atom/movable/AM in view())
	set category = "Admin"
	set name = "Movable Only"

/mob/proc/not_on_me(atom/movable/AM as obj|mob in oview(1))
	set category = "Admin"
	set name = "Not On Me"
