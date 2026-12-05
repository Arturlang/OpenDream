// The right side of an assignment is evaluated before the left side's index and owner (BYOND 516, parity suite evalorder)
var/list/assign_order_log

/proc/assign_order(name, val)
	assign_order_log += name
	return val

/datum/assign_order_obj
	var/list/v
	var/w = 0

/datum/assign_order_obj/New()
	v = list(10, 20, 30)

// /tg/ blackbox.dm record_feedback_recurse_list
/proc/assign_order_recurse(list/L, list/key_list, increment, depth = 1)
	if(depth == key_list.len)
		if(L.Find(key_list[depth]))
			L["[key_list[depth]]"] += increment
		else
			var/list/LFI = list(key_list[depth] = increment)
			L += LFI
	else
		if(!L.Find(key_list[depth]))
			var/list/LGD = list(key_list[depth] = list())
			L += LGD
		L["[key_list[depth-1]]"] = .(L["[key_list[depth]]"], key_list, increment, ++depth)
	return L

/proc/RunTest()
	var/list/L = list(10, 20, 30, 40)
	assign_order_log = list()
	L[assign_order("i", 2)] = assign_order("v", 5)
	ASSERT(assign_order_log ~= list("v", "i"))
	ASSERT(L ~= list(10, 5, 30, 40))

	assign_order_log = list()
	L[assign_order("i", 2)] += assign_order("v", 5)
	ASSERT(assign_order_log ~= list("v", "i"))
	ASSERT(L[2] == 10)

	assign_order_log = list()
	assign_order("L", L)[assign_order("i", 1)] = assign_order("v", 7)
	ASSERT(assign_order_log ~= list("v", "L", "i"))
	ASSERT(L[1] == 7)

	var/datum/assign_order_obj/O = new
	assign_order_log = list()
	assign_order("o", O).w = assign_order("v", 5)
	ASSERT(assign_order_log ~= list("v", "o"))
	ASSERT(O.w == 5)

	assign_order_log = list()
	O.v[assign_order("i", 3)] = assign_order("v", 9)
	ASSERT(assign_order_log ~= list("v", "i"))
	ASSERT(O.v ~= list(10, 20, 9))

	// Output is not an assignment: left side first
	assign_order_log = list()
	L[assign_order("i", 2)] << assign_order("v", 5)
	ASSERT(assign_order_log ~= list("i", "v"))

	var/i = 1
	L = list(10, 20, 30, 40)
	L[i] = i++
	ASSERT(L ~= list(10, 1, 30, 40))
	i = 1
	L = list(10, 20, 30, 40)
	L[i++] = i
	ASSERT(L ~= list(1, 20, 30, 40))
	i = 1
	L = list(10, 20, 30, 40)
	L[++i] = i++
	ASSERT(L ~= list(10, 20, 1, 40))
	i = 1
	L = list(10, 20, 30, 40)
	L[i] += i++
	ASSERT(L ~= list(10, 21, 30, 40))
	i = 1
	var/list/A = list(0, 0, 0, 0)
	var/list/B = list(1, 2, 3, 4)
	var/list/C = list(10, 20, 30, 40)
	A[B[i++]] = C[i++]
	ASSERT(A ~= list(0, 10, 0, 0))
	i = 1
	L = list(10, 20, 30, 40)
	L[i] := 5
	ASSERT(L[1] == 5)

	var/list/T = assign_order_recurse(list(), list("a", "b", "c"), 1)
	ASSERT(T["a"]["b"]["c"] == 1)
