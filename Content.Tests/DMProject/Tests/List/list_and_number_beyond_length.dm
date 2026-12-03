// A number in the list is a value, not an index: it has no associated value to read.
// TGMC flag lists (armor_features_flags & ARMOR_FIRE_RESISTANT) gave "list index out of bounds".
/proc/RunTest()
	var/list/flags = list(2, 8)
	var/list/both = flags & 8
	ASSERT(both.len == 1)
	ASSERT(both[1] == 8)
	both = flags & list(8, 16)
	ASSERT(both.len == 1)
	ASSERT(both[1] == 8)
	var/list/assoc = list("a" = 1, "b" = 2) & list("b")
	ASSERT(assoc.len == 1)
	ASSERT(assoc["b"] == 2)
