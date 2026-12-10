// L -= obj: the last copy goes; a deleted obj equals null. Checked on BYOND 516 (byondtest.py).

/datum/lro

/proc/RunTest()
	var/datum/lro/A = new
	var/datum/lro/B = new
	var/datum/lro/C = new
	var/list/L = list(A, B, A, C, A)
	L -= A
	ASSERT(L.len == 4 && L[1] == A && L[3] == A && L[4] == C)
	L.Remove(A, C)
	ASSERT(L.len == 2 && L[1] == A && L[2] == B)
	L -= C
	ASSERT(L.len == 2)

	// A deleted object in the list equals null
	var/list/D = list(1, B, "x", null, 2)
	del(B)
	D -= null
	ASSERT(D.len == 4 && D[2] == null && D[3] == "x")
	D -= null
	ASSERT(D.len == 3 && D[1] == 1 && D[2] == "x" && D[3] == 2)

	// The same object in a list of numbers and text
	var/list/M = list("a", 1, A, "a", 1)
	M -= A
	ASSERT(M.len == 4 && !(A in M))
	M -= "a"
	ASSERT(M.len == 3 && M[1] == "a" && M[3] == 1)
