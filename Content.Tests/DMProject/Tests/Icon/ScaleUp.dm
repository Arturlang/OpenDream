// Scaling an icon up repeats each of its pixels

/proc/scaled_icon(state, width, height)
	var/icon/I = icon('transform_states.dmi', state)
	I.Scale(width, height)
	return I

/proc/scaled_icon_blended(state, width, height)
	var/icon/I = scaled_icon(state, width, height)
	I.Blend(rgb(10, 20, 30), ICON_ADD)
	return I

/proc/check_scale_up(state, times_x, times_y)
	var/icon/old = icon('transform_states.dmi', state)
	var/icon/new_icon = scaled_icon(state, old.Width() * times_x, old.Height() * times_y)
	for(var/x in 1 to old.Width())
		for(var/y in 1 to old.Height())
			var/pixel = old.GetPixel(x, y)
			ASSERT(new_icon.GetPixel((x - 1) * times_x + 1, (y - 1) * times_y + 1) == pixel)
			ASSERT(new_icon.GetPixel(x * times_x, y * times_y) == pixel)

/proc/RunTest()
	check_scale_up("half", 2, 3)
	check_scale_up("grad", 3, 1)
	check_scale_up("solid", 1, 2)
