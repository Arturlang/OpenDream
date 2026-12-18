// RETURN TRUE
// PERF-48 follow-up: what tg's asset cache does to each kind of icon (asset_cache_item New: fcopy_rsc, md5,
// md5asfile; spritesheets: fcopy to a file, icon(file), fdel, then the icon goes to the cache). Each must keep its
// bytes; expected md5s are from OD a3fa537f8 (before icon pixels were decoded on use).

/proc/asset_md5asfile(f)
	fdel("asset_paths_tmp.dmi")
	fcopy(f, "asset_paths_tmp.dmi")
	. = md5(file("asset_paths_tmp.dmi"))
	fdel("asset_paths_tmp.dmi")

/proc/asset_line(f)
	var/rsc = isfile(f) ? f : fcopy_rsc(f)
	return "[md5(rsc)]:[length(rsc)]:[asset_md5asfile(rsc)]"

/proc/asset_paths()
	var/list/out = list()
	// A file in the game
	out += asset_line('hanoi.dmi')
	// new /icon(file, state)
	out += asset_line(new /icon('big_source.dmi', "s1"))
	// A blended (made) icon
	var/icon/B = icon('transform_states.dmi', "grad")
	B.Blend(rgb(10, 200, 30), ICON_ADD)
	out += asset_line(B)
	// getFlatIcon-like: Insert of a file state and a made icon of the same size
	var/icon/F = new
	F.Insert(icon('transform_states.dmi', "solid"), "one")
	F.Insert(B, "two")
	out += asset_line(F)
	// tg spritesheet: the made icon to a file, icon(file), the file deleted, then the icon to the cache
	fdel("asset_paths_sheet.dmi")
	ASSERT(fcopy(fcopy_rsc(B), "asset_paths_sheet.dmi"))
	var/icon/S = icon(file("asset_paths_sheet.dmi"))
	ASSERT(S)
	fdel("asset_paths_sheet.dmi")
	out += "[S.Width()]x[S.Height()]"
	out += asset_line(S)
	// The same, made again after the deleted file: a new icon of the same states
	var/icon/S2 = icon(S)
	S2.Blend(rgb(1, 2, 3), ICON_ADD)
	out += asset_line(S2)
	return jointext(out, ",")

/proc/RunTest()
	var/result = asset_paths()
	var/expected = "aac445fdd392f4f6b2de4b12a0186780:1986:aac445fdd392f4f6b2de4b12a0186780,c560e7a5344a578ce0b998395bc564bc:6882:c560e7a5344a578ce0b998395bc564bc,d2a8792417da137712da064403f16b9e:273:d2a8792417da137712da064403f16b9e,c27254c7fd304b401f42e68daf0d1e69:349:c27254c7fd304b401f42e68daf0d1e69,32x32,d2a8792417da137712da064403f16b9e:273:d2a8792417da137712da064403f16b9e,15b4ac84ee42d88c050d9d07445dccc8:272:15b4ac84ee42d88c050d9d07445dccc8"
	if(result != expected)
		CRASH("asset bytes changed: [result]")
	return TRUE
