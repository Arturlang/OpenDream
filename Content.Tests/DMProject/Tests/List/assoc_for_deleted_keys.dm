// MISC-26: a loop over an assoc list with two deleted keys threw "same key". BYOND 516 gives null for them.
/datum/delkey_thing

/proc/RunTest()
	var/datum/delkey_thing/a = new
	var/datum/delkey_thing/b = new
	var/datum/delkey_thing/c = new
	var/list/L = list()
	L[a] = 1
	L[b] = 2
	L[c] = 3
	L["s"] = 4
	del(a)
	del(b)
	var/out = "len=[L.len];"
	for (var/k in L)
		out += "k=[isnull(k) ? "null" : (istext(k) ? k : "obj")] v=[L[k]];"
	var/n = 0
	for (var/datum/delkey_thing/k in L)
		n++
	out += "typed=[n];"
	ASSERT(out == "len=4;k=null v=;k=null v=;k=obj v=3;k=s v=4;typed=1;")
