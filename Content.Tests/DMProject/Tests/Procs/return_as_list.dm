// A proc can state "as list" for its return (BYOND 516.1686; Ratwood dice_poker.dm)
/proc/evalhand(list/hand) as list
	return list(1, 2)

// BYOND 516 also takes these words there; none of them changes the returned value
/proc/r_atom() as atom
	return 5
/proc/r_movable() as movable
	return 5
/proc/r_key() as key
	return 5
/proc/r_password() as password
	return 5
/proc/r_listnull() as list|null
	return "a"

/proc/RunTest()
	var/list/L = evalhand(null)
	ASSERT(length(L) == 2)
	ASSERT(r_atom() == 5)
	ASSERT(r_movable() == 5)
	ASSERT(r_key() == 5)
	ASSERT(r_password() == 5)
	ASSERT(r_listnull() == "a")
