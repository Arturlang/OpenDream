// Values from BYOND 516.1686 (passes there). icon(I, state) of an /icon object keeps only that state, named "";
// with a state the icon does not have, it keeps the whole icon.
/proc/RunTest()
	var/icon/source = icon('icons.dmi', "mob")
	source.Insert('icons.dmi', "other")
	ASSERT(length(icon_states(source)) == 2)

	var/list/states = icon_states(icon(source, "other"))
	ASSERT(length(states) == 1)
	ASSERT(states[1] == "")

	states = icon_states(icon(source, "mob"))
	ASSERT(length(states) == 2)
	ASSERT(states[1] == "")
	ASSERT(states[2] == "other")
