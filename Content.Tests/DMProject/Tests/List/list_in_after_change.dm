// "in" on a long list (OD keeps a set of the items for it) after each kind of change

/datum/list_in_item

/proc/RunTest()
	var/list/L = list()
	for(var/i in 1 to 100)
		L += "s[i]"
	var/datum/list_in_item/A = new
	var/datum/list_in_item/B = new
	L += A
	L += A
	L += B
	ASSERT(A in L)
	ASSERT(!("nothing" in L))

	// -= takes the last copy; another copy is still in the list
	L -= A
	ASSERT(A in L)
	ASSERT(L.len == 102)
	L -= A
	ASSERT(!(A in L))
	ASSERT(L.len == 101)
	// -= of an item that is not there changes nothing
	L -= A
	L -= "nothing"
	ASSERT(L.len == 101)
	ASSERT(L[101] == B)

	// A copy earlier in the list
	L.Insert(1, "s50")
	ASSERT(L[1] == "s50")
	L -= "s50"
	ASSERT("s50" in L)
	ASSERT(L[1] == "s50" && L.Find("s50") == 1)
	L -= "s50"
	ASSERT(!("s50" in L))

	L.Insert(5, A)
	ASSERT(A in L)
	ASSERT(L.Find(A) == 5)
	L.Swap(5, 6)
	ASSERT((A in L) && L.Find(A) == 6)
	L[6] = "new"
	ASSERT(!(A in L))
	ASSERT("new" in L)
	L.Remove(B)
	ASSERT(!(B in L))
	L += B
	ASSERT(B in L)
	L.Cut(1, 50)
	ASSERT(!("s1" in L))
	ASSERT("s99" in L)
	L.Remove("s99", "s98")
	ASSERT(!("s99" in L) && !("s98" in L))
	L.Add(1, 1)
	L -= 1
	ASSERT(1 in L)
	L -= 1
	ASSERT(!(1 in L))
	L -= list("s97", "s96")
	ASSERT(!("s97" in L) && !("s96" in L) && ("s95" in L))
	L.len = 0
	ASSERT(!("s95" in L))

	// Many changes with no "in" between them
	for(var/i in 1 to 100)
		L += "m[i]"
	ASSERT("m1" in L)
	for(var/i in 1 to 100)
		L += "n[i]"
		L -= "m[i]"
	L.Insert(1, "m5")
	ASSERT(!("m4" in L) && ("m5" in L) && ("n100" in L) && !("n101" in L))
	ASSERT(L.len == 101)

	// Deleted objects read as null in the list
	var/list/O = list()
	for(var/i in 1 to 70)
		O += new /datum/list_in_item
	var/datum/list_in_item/C = O[10]
	var/datum/list_in_item/D = O[20]
	ASSERT(C in O)
	ASSERT(!(null in O))
	del(C)
	ASSERT(null in O)
	ASSERT(D in O)
	O -= D
	ASSERT(!(D in O))
	ASSERT(O.len == 69)
	O -= null
	ASSERT(O.len == 68)
	ASSERT(!(null in O))
	var/datum/list_in_item/E = O[30]
	O += E
	del(E)
	ASSERT(null in O)
	O -= null
	ASSERT(null in O)
	O -= null
	ASSERT(!(null in O))
	ASSERT(O.len == 67)
