// viewers()/hearers() and mob.sight, PARITY-6. OD asked whether the center was in each mob's own view (BYOND:
// the mob's tile in view from the center) and looked at no sight flag (BLIND, SEE_MOBS, SEE_OBJS, SEE_TURFS).
/turf/vs_wall
	opacity = 1
	density = 1

/obj/vs_block
	opacity = 1

/mob/vs_viewer
/mob/vs_center
/obj/vs_center

/proc/vs_has(list/L, x)
	return (x in L) ? 1 : 0

/proc/regress_run()
	for(var/y in 1 to 10)
		new /turf/vs_wall(locate(7, y, 1))
	var/mob/vs_viewer/V = new(locate(5, 5, 1))
	var/mob/vs_center/CM = new(locate(9, 5, 1))
	var/obj/vs_center/CO = new(locate(9, 6, 1))
	var/turf/CT = locate(9, 7, 1)
	var/mob/vs_center/NEAR = new(locate(6, 6, 1))
	for(var/s in list(0, SEE_MOBS, SEE_OBJS, SEE_TURFS, BLIND, BLIND | SEE_MOBS, SEE_THRU))
		V.sight = s
		regress_log("sight [s]", "vw mob [vs_has(viewers(7, CM), V)] obj [vs_has(viewers(7, CO), V)] turf [vs_has(viewers(7, CT), V)] near [vs_has(viewers(7, NEAR), V)] | hr mob [vs_has(hearers(7, CM), V)] near [vs_has(hearers(7, NEAR), V)] | center: near [vs_has(viewers(7, V), NEAR)] self [vs_has(viewers(7, V), V)]")
