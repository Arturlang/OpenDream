// Var reads of a mutable_appearance give the values set, and the same values as an image made from it.
// OD reads the plain vars of a mutable appearance directly (no immutable copy for each read).

/proc/ma_reads(atom/movable/A)
	return list(A.name, A.desc, A.icon_state, A.dir, A.pixel_x, A.pixel_y, A.pixel_w, A.pixel_z, A.layer, A.invisibility,
		A.opacity, A.mouse_opacity, A.plane, A.blend_mode, A.appearance_flags, A.alpha, A.render_source, A.render_target,
		A.maptext, A.maptext_width, A.maptext_height, A.maptext_x, A.maptext_y, A.icon, A.glide_size,
		A.mouse_drag_pointer, A.mouse_drop_pointer, A.mouse_over_pointer, A.mouse_drop_zone)

/proc/RunTest()
	var/mutable_appearance/M = new
	M.name = "thing"
	M.desc = "a thing"
	M.icon_state = "solid"
	M.dir = EAST
	M.pixel_x = 3
	M.pixel_y = -4
	M.pixel_w = 5
	M.pixel_z = 6
	M.layer = 4.5
	M.invisibility = 7
	M.opacity = 1
	M.mouse_opacity = 2
	M.plane = 3
	M.blend_mode = BLEND_ADD
	M.appearance_flags = KEEP_TOGETHER
	M.alpha = 100
	M.render_source = "src"
	M.render_target = "tgt"
	M.maptext = "hi"
	M.maptext_width = 64
	M.maptext_height = 16
	M.maptext_x = 2
	M.maptext_y = 1
	var/list/expected = list("thing", "a thing", "solid", EAST, 3, -4, 5, 6, 4.5, 7, 1, 2, 3, BLEND_ADD, KEEP_TOGETHER,
		100, "src", "tgt", "hi", 64, 16, 2, 1, null)
	var/list/got = ma_reads(M)
	var/list/from_image = ma_reads(image(M))
	for(var/i in 1 to length(got))
		if(i <= length(expected) && got[i] != expected[i])
			CRASH("read [i]: [got[i]] != [expected[i]]")
		if(got[i] != from_image[i])
			CRASH("read [i]: mutable_appearance [got[i]], image [from_image[i]]")
