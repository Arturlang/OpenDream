// L[key] = value into new lists: length, order and values, with plain items, removals and big then small lists.
// OD sizes a proc's new key tables from the size its lists reached before, and skips the item search when each item
// has a value. Neither may change what the list holds.

/proc/assoc_fill(count, prefix)
	var/list/L = list()
	for(var/i in 1 to count)
		L["[prefix][i]"] = i
	return L

/proc/assoc_text(list/L)
	var/list/out = list()
	for(var/k in L)
		out += "[k]=[L[k]]"
	return "[length(L)]:" + jointext(out, ",")

/proc/RunTest()
	// Big lists, then small ones from the same proc
	for(var/round in 1 to 3)
		var/list/B = assoc_fill(100, "k")
		ASSERT(length(B) == 100)
		ASSERT(B[1] == "k1" && B[100] == "k100" && B["k57"] == 57)
	ASSERT(assoc_text(assoc_fill(2, "s")) == "2:s1=1,s2=2")
	ASSERT(assoc_text(assoc_fill(0, "z")) == "0:")

	// A key that is already a plain item is not added again
	var/list/A = list()
	A += "a"
	A["a"] = 1
	ASSERT(assoc_text(A) == "1:a=1")
	// A plain item after keys, then a value for it
	var/list/C = list()
	C["x"] = 1
	C += "y"
	C["y"] = 2
	C["z"] = 3
	ASSERT(assoc_text(C) == "3:x=1,y=2,z=3")
	// A removed key set again goes to the end
	C -= "x"
	C["x"] = 4
	ASSERT(assoc_text(C) == "3:y=2,z=3,x=4")
	// Two copies of a plain item: a value for it does not add a third
	var/list/D = list("p", "p")
	D["p"] = 5
	ASSERT(length(D) == 2 && D["p"] == 5)
	// Numbers as values, objects as keys
	var/datum/K = new
	var/list/E = list()
	E[K] = "obj"
	E["t"] = K
	ASSERT(length(E) == 2 && E[K] == "obj" && E["t"] == K && E[1] == K)
