// Ratwood _anvil_recipe.dm: "var/obj/item/C = initial(new created_item)".
// BYOND 516: initial(new X) and initial(new X()) are initial(X); no object is made.
// initial(new X(args)) and initial(new /type) are errors there ("bad variable").
var/global/initial_new_count = 0

/obj/inew
	var/v = 5
/obj/inew/New()
	initial_new_count++
/obj/inew/sub
	v = 7

/datum/inew_holder
	var/T = /obj/inew/sub
/datum/inew_holder/proc/Peek()
	var/obj/inew/a = initial(new T)
	return a

/proc/RunTest()
	var/datum/inew_holder/h = new
	ASSERT(h.Peek() == /obj/inew/sub)
	h.T = /obj/inew
	ASSERT(h.Peek() == /obj/inew/sub)
	ASSERT(initial(new h.T()) == /obj/inew/sub)
	var/L = /obj/inew
	ASSERT(initial(new L) == /obj/inew)
	ASSERT(initial_new_count == 0)
