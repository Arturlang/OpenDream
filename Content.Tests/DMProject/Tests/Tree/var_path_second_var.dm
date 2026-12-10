// NSV13 hail_computer.dm: "var/obj/var/obj/structure/overmap/ship".
// BYOND 516: the type starts again after the second var/ (the var is a /obj/structure/overmap).
/obj/structure/overmap
	var/ov = 3

/datum/holder
	var/obj/var/obj/structure/overmap/ship
	var/obj/var/obj/structure/overmap/ship2 = 5

/proc/RunTest()
	var/datum/holder/h = new
	h.ship = new /obj/structure/overmap
	ASSERT(h.ship.ov == 3)
	ASSERT(h.ship2 == 5)
	var/obj/var/obj/structure/overmap/local = h.ship
	ASSERT(local.ov == 3)
