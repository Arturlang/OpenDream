// Extra TGMC unit tests for OpenDream regressions. smoke.py includes this file in odsmoke.dme with UNIT_TESTS.
// Each one checks a bug that broke TGMC on OD; the BYOND run must pass it too.
// Own macros: _unit_tests.dm undefines TEST_ASSERT and TEST_ASSERT_EQUAL at its end.
#define OD_ASSERT(a, reason) if(!(a)) { return Fail("Assertion failed: [reason]", __FILE__, __LINE__) }
#define OD_EQUAL(a, b, reason) if((a) != (b)) { return Fail("[reason]: expected [b], got [a]", __FILE__, __LINE__) }

// Fast mode (world param odsmoke_fast) skips the tests that take minutes: create_and_destroy makes every type,
// spawn_humans equips every job outfit.
/datum/unit_test/create_and_destroy/Run()
	if(world.params["odsmoke_fast"])
		return
	return ..()

/datum/unit_test/spawn_humans/Run()
	if(world.params["odsmoke_fast"])
		return
	return ..()

/// A human walks off a turf that has an item on it, there and back. Broke when DMStandard /turf/Exit() ran
/// Uncross() on contents (TGMC's Uncross() crashes): no move off an occupied turf worked.
/datum/unit_test/od_walk_occupied

/datum/unit_test/od_walk_occupied/Run()
	var/mob/living/carbon/human/walker = allocate(/mob/living/carbon/human)
	allocate(/obj/item/tool/wrench)
	var/turf/start = walker.loc
	for(var/i in 1 to 3)
		OD_ASSERT(step(walker, EAST), "step [i] east from [walker.loc] failed")
	OD_EQUAL(walker.x, start.x + 3, "x after three steps east")
	for(var/i in 1 to 3)
		OD_ASSERT(step(walker, WEST), "step [i] west from [walker.loc] failed")
	OD_EQUAL(walker.loc, start, "loc after walking back")

/// Moves keep working for several seconds, not only the first few
/datum/unit_test/od_walk_keeps_working

/datum/unit_test/od_walk_keeps_working/Run()
	var/mob/living/carbon/human/walker = allocate(/mob/living/carbon/human)
	var/moved = 0
	for(var/i in 1 to 20)
		if(step(walker, i % 2 ? EAST : WEST))
			moved++
		sleep(2)
	OD_EQUAL(moved, 20, "steps that moved, of 20 over 4 seconds")

/// A thrown item lands on its target
/datum/unit_test/od_throw

/datum/unit_test/od_throw/Run()
	var/obj/item/tool/wrench/thrown = allocate(/obj/item/tool/wrench)
	var/turf/target = locate(thrown.x + 3, thrown.y, thrown.z)
	thrown.throw_at(target, 5, 1)
	for(var/i in 1 to 30)
		if(!thrown.throwing)
			break
		sleep(1)
	OD_EQUAL(thrown.loc, target, "where the thrown item landed")

/// Overlay dirs of a human after it turns. Overlays that keep their own dir do not turn with the mob.
/// Recorded as a notice: smoke.py compares it with the BYOND run.
/datum/unit_test/od_dir_overlays

/datum/unit_test/od_dir_overlays/Run()
	var/mob/living/carbon/human/turner = allocate(/mob/living/carbon/human)
	turner.setDir(WEST)
	OD_EQUAL(turner.dir, WEST, "dir after setDir(WEST)")
	var/list/dirs = list()
	for(var/mutable_appearance/overlay as anything in turner.overlays)
		dirs["[overlay.dir]"]++
	var/list/parts = list()
	for(var/d in dirs)
		parts += "[d]x[dirs[d]]"
	TEST_NOTICE(src, "overlay dirs after WEST: [jointext(sortList(parts), ",")]")

#undef OD_ASSERT
#undef OD_EQUAL
