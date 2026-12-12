// Removal by value on long lists (OD defers the shift and keeps an index there), checked against removal by
// position on a second list. The last copy goes; the rest keep their order.

/datum/lrb
	var/n

/datum/lrb/New(n)
	src.n = n

/proc/lrb_remove_last(list/R, v)
	for(var/i = R.len, i >= 1, i--)
		if(R[i] == v)
			R.Cut(i, i + 1)
			return 1
	return 0

/proc/lrb_same(list/L, list/R)
	if(L.len != R.len)
		return FALSE
	for(var/i in 1 to L.len)
		if(L[i] != R[i])
			return FALSE
	return TRUE

var/lrb_seed = 12345
/proc/lrb_rand(n)
	lrb_seed = (lrb_seed * 1103515245 + 12345) % 2147483648
	return (round(lrb_seed / 65536) % n) + 1

/proc/RunTest()
	var/list/items = list()
	for(var/i in 1 to 3000)
		items += new /datum/lrb(i)
	var/datum/lrb/A = items[10]
	var/list/L = items.Copy()
	L.Insert(1500, A)
	L += A
	L += "s"
	L.Insert(700, "s")
	L += 5
	L.Insert(20, 5)
	var/list/R = L.Copy()

	// A run of removals in block order, as tg's turf reservation does
	for(var/i = 100, i <= 1600, i += 3)
		var/datum/lrb/D = items[i]
		L -= D
		lrb_remove_last(R, D)
		if(i == 400)
			ASSERT(!(D in L))
			ASSERT(items[i + 1] in L)
			L -= D
			L -= "absent"
			L -= new /datum/lrb(0)
	ASSERT(lrb_same(L, R))

	// Duplicates: the last copy goes each time
	for(var/k in 1 to 3)
		L -= A
		lrb_remove_last(R, A)
		ASSERT(lrb_same(L, R))
	ASSERT(!(A in L))
	for(var/k in 1 to 3)
		for(var/i = 2000, i <= 2100, i++)
			L -= items[i]
			lrb_remove_last(R, items[i])
		L -= "s"
		lrb_remove_last(R, "s")
		L -= 5
		lrb_remove_last(R, 5)
		ASSERT(lrb_same(L, R))
	ASSERT(!("s" in L) && !(5 in L))

	// -= of a list, Remove() with several items
	for(var/i in 1 to 20)
		L -= items[2200 + i]
	L -= list(items[2300], items[2301], "absent", items[2300])
	for(var/i in 1 to 20)
		lrb_remove_last(R, items[2200 + i])
	lrb_remove_last(R, items[2300])
	lrb_remove_last(R, items[2301])
	ASSERT(lrb_same(L, R))
	for(var/i in 1 to 20)
		L -= items[2400 + i]
	ASSERT(L.Remove(items[2500], "absent", items[2501]) == 1)
	ASSERT(L.Remove("absent", items[2500]) == 0)
	for(var/i in 1 to 20)
		lrb_remove_last(R, items[2400 + i])
	lrb_remove_last(R, items[2500])
	lrb_remove_last(R, items[2501])
	ASSERT(lrb_same(L, R))

	// Removals mixed with adds, Insert, Swap, index writes, Find, Cut and len
	for(var/step in 1 to 600)
		var/op = lrb_rand(10)
		var/datum/lrb/D = items[lrb_rand(3000)]
		switch(op)
			if(1)
				L += D
				R += D
			if(2)
				var/at = lrb_rand(L.len)
				L.Insert(at, D)
				R.Insert(at, D)
			if(3)
				var/a = lrb_rand(L.len)
				var/b = lrb_rand(L.len)
				L.Swap(a, b)
				R.Swap(a, b)
			if(4)
				var/at = lrb_rand(L.len)
				L[at] = D
				R[at] = D
			if(5)
				ASSERT(L.Find(D) == R.Find(D))
			else
				L -= D
				lrb_remove_last(R, D)
		if(step % 100 == 0)
			ASSERT(lrb_same(L, R))
	for(var/i in 1 to 30)
		L -= items[2600 + i]
		lrb_remove_last(R, items[2600 + i])
	L.Cut(5, 50)
	R.Cut(5, 50)
	ASSERT(lrb_same(L, R))
	for(var/i in 1 to 30)
		L -= items[2700 + i]
		lrb_remove_last(R, items[2700 + i])
	L.len -= 10
	R.len -= 10
	ASSERT(lrb_same(L, R))

	// A deleted object equals null; null and deleted items are found from the end
	var/list/N = items.Copy()
	var/datum/lrb/X = N[50]
	for(var/i in 100 to 120)
		N -= items[i]
	del(X)
	N -= null
	ASSERT(N.len == 2978 && N[49] == items[49] && N[50] == items[51])
	for(var/i in 200 to 220)
		N -= items[i]
	ASSERT(N.len == 2957)
	N -= null
	ASSERT(N.len == 2957)

	// Removing while iterating: the loop runs over the items as they were
	var/list/I = items.Copy(51)
	var/seen = 0
	for(var/datum/lrb/D in I)
		seen++
		if(D.n % 2)
			I -= D
	ASSERT(seen == 2950 && I.len == 1475)
	for(var/D in I)
		I -= D
	ASSERT(I.len == 0)

	// Associations go with their item; the others stay
	var/list/S = list()
	for(var/i in 1 to 3000)
		S["k[i]"] = i
	for(var/i in 1 to 3000)
		S += i
	for(var/i = 1, i <= 3000, i += 2)
		S -= "k[i]"
		S -= i
	ASSERT(S.len == 3000)
	ASSERT(S[1] == "k2" && S["k2"] == 2 && S[1500] == "k3000" && S[1501] == 2)
	ASSERT(isnull(S["k1"]) && !("k1" in S))
	S["k1"] = 7
	ASSERT(S.len == 3001 && S[3001] == "k1" && S["k1"] == 7)
