// A typed loop over world gives movables oldest first (BYOND, measured). TGMC's SDQL2 "call gib() ON
// /mob/living/carbon/human" stops after the admin's own mob: on OD that newest mob came first.
/mob/world_order_mob
/obj/world_order_obj

/proc/RunTest()
	var/list/made = list()
	for(var/i in 1 to 4)
		var/mob/world_order_mob/M = new
		M.name = "m[i]"
		made += M
		var/obj/world_order_obj/O = new
		O.name = "o[i]"
		made += O
	var/list/names = list()
	for(var/mob/world_order_mob/M in world)
		names += M.name
	for(var/obj/world_order_obj/O in world)
		names += O.name
	for(var/atom/movable/A in made)
		del A
	ASSERT(jointext(names, " ") == "m1 m2 m3 m4 o1 o2 o3 o4")
