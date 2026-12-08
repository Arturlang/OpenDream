// view()/oview() and the center mob's sight, PARITY-6. OD looked at opacity only: a BLIND mob saw its
// surroundings, SEE_THRU (or SEE_MOBS|SEE_OBJS|SEE_TURFS) did not see through walls, SEE_OBJS/SEE_MOBS did not
// show invisible objs/mobs. range() used see_invisible (BYOND: hides invisibility 101 only).
// No dark areas here: OD has no lighting for view() (BYOND hides unlit tiles past see_in_dark).
/turf/vw_wall
	opacity = 1

/obj/vw_front
/obj/vw_behind
/obj/vw_inv30
	invisibility = 30
/obj/vw_inv101
	invisibility = 101
/mob/vw_inv30
	invisibility = 30
/mob/vw_viewer
/obj/vw_held
/obj/vw_box

/mob/vw_viewer/proc/usr_forms()
	// No view() of world.view 5 here: its rect passes the map edge, where BYOND and OD differ (PARITY-6 notes)
	return "view(2) [vw_s(view(2))] oview(2) [vw_s(oview(2))] view(\"3x3\") [vw_s(view("3x3"))]"

/proc/vw_s(list/L)
	var/turfs = 0
	var/behind = 0
	var/list/names = list()
	for(var/atom/A in L)
		if(isturf(A))
			turfs++
			if(A.x >= 8)
				behind++
		else if(!isarea(A))
			names += "[A.type]"
	return "len [length(L)] turfs [turfs] behind [behind] [jointext(names, ",")]"

/proc/regress_run()
	for(var/y in 1 to 10)
		new /turf/vw_wall(locate(7, y, 1))
	var/mob/vw_viewer/V = new(locate(5, 5, 1))
	new /obj/vw_held(V)
	new /obj/vw_front(locate(4, 5, 1))
	new /obj/vw_behind(locate(8, 5, 1))
	new /obj/vw_inv30(locate(4, 4, 1))
	new /obj/vw_inv101(locate(4, 3, 1))
	new /mob/vw_inv30(locate(3, 4, 1))
	for(var/s in list(0, BLIND, SEE_THRU, SEE_MOBS, SEE_OBJS, SEE_TURFS, SEE_MOBS|SEE_OBJS, SEE_MOBS|SEE_OBJS|SEE_TURFS, BLIND|SEE_THRU, SEE_THRU|SEE_OBJS))
		V.sight = s
		regress_log("sight [s] view", vw_s(view(3, V)))
		regress_log("sight [s] oview", vw_s(oview(3, V)))
		regress_log("sight [s] view(V,3) 3x5 0", "[vw_s(view(V, 3))] | [vw_s(view("3x5", V))] | [vw_s(view(0, V))]")
		regress_log("sight [s] range", vw_s(range(3, V)))
		regress_log("sight [s] turf center", vw_s(view(3, V.loc)))
		var/list/F = list()
		for(var/obj/O in view(3, V))
			F += "[O.type]"
		regress_log("sight [s] for locate", "[jointext(F, ",")] | [locate(/obj/vw_behind) in view(3, V)]")
		usr = V
		regress_log("sight [s] usr", V.usr_forms())
		usr = null
	V.sight = 0
	for(var/si in list(30, 101))
		V.see_invisible = si
		regress_log("see_invisible [si]", "view [vw_s(view(3, V))] range [vw_s(range(3, V))]")
	V.see_invisible = 0
	var/obj/vw_box/box = new(locate(5, 5, 1))
	V.loc = box
	for(var/s in list(0, BLIND, SEE_THRU))
		V.sight = s
		regress_log("in box sight [s]", "view [vw_s(view(3, V))] oview [vw_s(oview(3, V))]")
	V.loc = null
	for(var/s in list(0, BLIND))
		V.sight = s
		regress_log("no map sight [s]", "view [vw_s(view(3, V))] oview [vw_s(oview(3, V))]")
