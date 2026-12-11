// space2003 (SS13 of 2003): /turf/updatecell() (the air code) comes before the body-less /turf/proc/updatecell().
// BYOND 516: when the type already had a proc/ declaration, the later declaration becomes the base and the earlier
// override stays on top; with no declaration before it (override_before_def warning) the declaration wins.
// OD let the later declaration win in both cases: the air never moved and players choked.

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

/turf/proc/obd_first()
/turf/obd_cell()
	return "turf override"
/turf/proc/obd_cell()

/proc/regress_run()
	var/datum/obd_a/A = new
	regress_log("declared type", A.upd())
	var/datum/obd_a/sub/S = new
	regress_log("subtype", S.upd())
	var/datum/obd_b/B = new
	regress_log("no declaration before", B.upd())
	var/turf/T = locate(1, 1, 1)
	regress_log("turf like space2003", T.obd_cell())
