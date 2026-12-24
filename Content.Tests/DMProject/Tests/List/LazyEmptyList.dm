// A var set to list() in the type or in New() makes its list on the first read. DM code can't tell.

/datum/holder
	var/list/a = list()
	var/list/b = new/list()
	var/list/c = list()
	var/tmp/list/d = list()
	var/list/filled = list(1, 2)
	var/e

/datum/holder/New()
	e = list()

/datum/holder/child
	c = list("x")
	a = null

/datum/holder/proc/add()
	a += "one"
	return a.len

/proc/RunTest()
	var/datum/holder/H = new
	var/datum/holder/I = new
	ASSERT(islist(H.a) && islist(H.b) && islist(H.d) && islist(H.e))
	ASSERT(H.a == H.a && H.e == H.e)
	ASSERT(H.a != H.b && H.a != I.a && H.e != I.e)
	var/list/kept = H.a
	kept += 5
	ASSERT(H.a.len == 1 && H.a[1] == 5 && I.a.len == 0)
	ASSERT(H.add() == 2 && I.add() == 1)

	// The first use is a write, an "in", a loop, vars or text
	I.b += 3
	ASSERT(I.b.len == 1)
	ASSERT(!(3 in I.c) && I.c && !I.c.len)
	for(var/x in I.d)
		ASSERT(0)
	var/datum/holder/J = new
	var/list/through = J.vars["a"]
	through += 1
	ASSERT(J.a.len == 1 && J.vars["a"] == J.a)
	J.e["key"] = 2
	ASSERT(J.e["key"] == 2)
	J.b.len = 3
	ASSERT(J.b.len == 3 && isnull(J.b[2]))
	ASSERT(issaved(J.a) && !issaved(J.d))
	ASSERT(initial(J.a) != J.a)

	// Set again, and set to null
	J.a = null
	ASSERT(isnull(J.a))
	J.a = list()
	ASSERT(islist(J.a) && !J.a.len)

	var/datum/holder/child/C = new
	ASSERT(isnull(C.a) && C.c.len == 1 && C.c[1] == "x" && C.b)
	ASSERT(H.filled != I.filled)
	H.filled += 3
	ASSERT(I.filled.len == 2)
	return 1
