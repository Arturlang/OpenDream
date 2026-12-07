// "set waitfor = FALSE" on a proc is kept by its overrides (BYOND 516.1686).
// tg-based games set it on /atom/proc/LateInitialize(); Ratwood's NPC equipper overrides sleep in do_after(),
// and on OD the init loop waited for each (30-80 s of the server start).

// The override comes before the proc it overrides (Ratwood: /obj overrides before /atom/proc/LateInitialize())
/obj/waitfor_order/wf_late()
	. = 12
	sleep(1)
	. = 13

/atom/movable/proc/wf_late()
	set waitfor = FALSE

/datum/waitfor_base/proc/act()
	set waitfor = FALSE
	. = 1

/datum/waitfor_base/child/act()
	. = 2
	sleep(1)
	. = 3

/datum/waitfor_base/child/grandchild/act()
	. = ..()

/datum/waitfor_base/child/grandchild/act()
	. = 4
	sleep(1)
	. = 5

// An override can turn it back on
/datum/waitfor_base/waits/act()
	set waitfor = TRUE
	. = 6
	sleep(0) // The test runner does not advance ticks: a wait of 1 tick never ends here
	. = 7

// The sleep is deep in procs it calls, as do_after() in the equipper
/datum/waitfor_base/deep/act()
	. = 8
	waitfor_deep_1()
	. = 9

/proc/waitfor_deep_1()
	return waitfor_deep_2()

/proc/waitfor_deep_2()
	sleep(1)
	return 1

// A base proc with no body, as /atom/proc/LateInitialize()
/datum/waitfor_empty/proc/act()
	set waitfor = FALSE

/datum/waitfor_empty/child/act()
	. = 10
	sleep(1)
	. = 11

/proc/RunTest()
	var/obj/waitfor_order/O = new
	ASSERT(O.wf_late() == 12)
	var/datum/waitfor_empty/child/E = new
	ASSERT(E.act() == 10)
	var/datum/waitfor_base/deep/D = new
	ASSERT(D.act() == 8)
	var/datum/waitfor_base/child/C = new
	ASSERT(C.act() == 2)
	var/datum/waitfor_base/child/grandchild/G = new
	ASSERT(G.act() == 4)
	var/datum/waitfor_base/waits/W = new
	ASSERT(W.act() == 7)
