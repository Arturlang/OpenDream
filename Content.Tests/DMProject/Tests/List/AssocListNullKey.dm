// list(expr = v) where expr is null at run time: a null key with value v, not a plain v.
// Values from BYOND 516.1686. Seen in /tg/ loot lists: list(GLOB.not_yet_made = 150).
/datum/null_key_holder
	var/list/L

/proc/null_key()
	return null

/proc/RunTest()
	var/datum/null_key_holder/h = new
	var/list/a = list(h.L = 150, "k" = 2)
	ASSERT(a.len == 2)
	ASSERT(isnull(a[1]))
	ASSERT(a[null] == 150)
	ASSERT(a["k"] == 2)

	var/list/b = list(1, null_key() = 5, 3)
	ASSERT(b.len == 3)
	ASSERT(b[1] == 1)
	ASSERT(isnull(b[2]))
	ASSERT(b[null] == 5)
	ASSERT(b[3] == 3)

	var/list/c = list(null, "x" = h.L)
	ASSERT(c.len == 2)
	ASSERT(isnull(c[1]))
	ASSERT(isnull(c[null]))

	h.L = list(4)
	var/list/d = list(h.L = 7)
	ASSERT(d.len == 1)
	ASSERT(d[1] == h.L)
	ASSERT(d[h.L] == 7)
