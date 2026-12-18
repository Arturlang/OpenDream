// PERF-48: an icon's pixels are decoded only when read. tg makes icons for their size (get_icon_dimensions) and
// copies them for spritesheets; each decoded its whole file, and the server kept every one.

/proc/decode_size_only()
	var/icon/I = icon('big_source.dmi')
	return I.Width() * 10000 + I.Height()

/proc/decode_states_only()
	var/icon/I = new('big_source.dmi', "s1")
	return length(icon_states(I))

/proc/decode_pixel_big()
	var/icon/I = icon('big_source.dmi', "s4")
	return I.GetPixel(3, 5)

/proc/decode_pixel_small()
	var/icon/I = icon('hanoi.dmi')
	return I.GetPixel(1, 1)

/proc/RunTest()
	return
