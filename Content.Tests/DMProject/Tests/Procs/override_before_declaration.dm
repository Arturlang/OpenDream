// BYOND 516 (space2003: /turf/updatecell() came before /turf/proc/updatecell()): an override before its proc's
// declaration sits on top of the declaration when the type already had a declared proc; with no declared proc
// before it (override_before_def warning) the declaration wins.
/datum/obd_a/proc/other()
/datum/obd_a/upd()
	return "override>" + ..()
/datum/obd_a/proc/upd()
	return "decl"
/datum/obd_a/sub/upd()
	return "sub>" + ..()

/datum/obd_b/upd()
	return "override"
/datum/obd_b/proc/upd()
	return "decl"

/proc/RunTest()
	var/datum/obd_a/A = new
	ASSERT(A.upd() == "override>decl")
	var/datum/obd_a/sub/S = new
	ASSERT(S.upd() == "sub>override>decl")
	var/datum/obd_b/B = new
	ASSERT(B.upd() == "decl")
