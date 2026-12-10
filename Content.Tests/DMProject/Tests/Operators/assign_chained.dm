// Ratwood mail.dm: "(I.marquevalue -= 4) += bonuses".
// BYOND 516: an assignment in parens is an l-value for op=: the inner op runs, then the outer one
// on the same var (its left side is evaluated again). The result is the var's last value.
var/global/chain_gets = 0

/datum/achain
	var/n = 10
var/global/datum/achain/chain_obj

/proc/chain_get()
	chain_gets++
	return chain_obj

/proc/RunTest()
	chain_obj = new
	var/r = (chain_obj.n -= 4) += 3
	ASSERT(r == 9 && chain_obj.n == 9)
	r = (chain_get().n -= 4) += 3
	ASSERT(r == 8 && chain_obj.n == 8 && chain_gets == 2)
	var/q = 1
	r = (q = chain_obj.n) += 5
	ASSERT(q == 13 && r == 13 && chain_obj.n == 8)
	var/z = 1
	r = ((z += 1) += 2) += 3
	ASSERT(z == 7 && r == 7)
	z = 2
	r = ((z *= 3) -= 1)
	ASSERT(z == 5 && r == 5)
	z = 0
	r = ((z ||= 0) ||= 6)
	ASSERT(z == 6 && r == 6)
	var/list/L = list(1, 2)
	r = (L[1] += 2) += 3
	ASSERT(L[1] == 6 && r == 6)
