// BYOND 516: a text in a mutable_appearance's overlays stays text until the mutable_appearance is used as an
// appearance; then the list holds an appearance. tg's build_planeed_apperance_queue reads .overlays of each
// item after new_appearance.appearance = item ("Cannot get field overlays from chest_2s").
/proc/RunTest()
	var/mutable_appearance/M = new
	M.overlays += "chest_2s"
	ASSERT(istext(M.overlays[1]))

	var/mutable_appearance/C = new
	C.appearance = M
	ASSERT(!istext(M.overlays[1]))

	var/mutable_appearance/child = M.overlays[1]
	ASSERT(child.icon_state == "chest_2s")
	ASSERT(length(child.overlays) == 0)
