// The turfs and movables that overlap the pixel box of Ref, made larger by Dist on each side.
// bounds(Ref, x, y, width, height) moves the box by x and y and makes it larger by width and height.
// bounds(x, y, width, height, z) is the box at those pixel coordinates.
/proc/bounds(Ref=src, Dist=0, y_offset, width_change, height_change)
	if (isnum(Ref))
		return __od_box_contents(Ref - 1, Dist - 1, Ref - 1 + y_offset, Dist - 1 + width_change, height_change, null)
	if (!isnull(y_offset) || !isnull(width_change) || !isnull(height_change))
		return __od_bounds(Ref, Dist, y_offset || 0, width_change || 0, height_change || 0, FALSE)
	if (!isnum(Dist))
		CRASH("invalid bounds")
	return __od_bounds(Ref, -Dist, -Dist, Dist * 2, Dist * 2, FALSE)

// The pixel box of a turf or movable as list(left, bottom, right, top)
/proc/__od_pixel_box(atom/A)
	var/left = (A:x - 1) * world.icon_size
	var/bottom = (A:y - 1) * world.icon_size
	if (!ismovable(A))
		return list(left, bottom, left + world.icon_size, bottom + world.icon_size)

	var/atom/movable/M = A
	left += M.step_x + M.bound_x
	bottom += M.step_y + M.bound_y
	return list(left, bottom, left + M.bound_width, bottom + M.bound_height)

/proc/__od_bounds(Ref, x_offset, y_offset, width_change, height_change, exclude_ref)
	// Ref must be a turf or a movable on a turf
	if (!(isturf(Ref) || (ismovable(Ref) && isturf(Ref:loc))) || !isnum(x_offset) || !isnum(y_offset) || !isnum(width_change) || !isnum(height_change))
		CRASH("invalid bounds")

	var/list/box = __od_pixel_box(Ref)
	return __od_box_contents(box[1] + x_offset, box[2] + y_offset, box[3] + x_offset + width_change, box[4] + y_offset + height_change, Ref:z, exclude_ref ? Ref : null)

// The turfs and movables in a pixel box, by rows of turfs. Each turf comes before the movables on it.
/proc/__od_box_contents(left, bottom, right, top, z, atom/excluded)
	var/list/found = list()
	if (!isnum(z) || z < 1 || z > world.maxz)
		return found

	var/min_x = max(round(left / world.icon_size) + 1, 1)
	var/max_x = min(-round(-right / world.icon_size), world.maxx)
	var/min_y = max(round(bottom / world.icon_size) + 1, 1)
	var/max_y = min(-round(-top / world.icon_size), world.maxy)

	// Turfs in the box, each with its contents (a wide movable is in the contents of each turf it covers)
	for (var/ty = min_y, ty <= max_y, ty++)
		for (var/tx = min_x, tx <= max_x, tx++)
			var/turf/T = locate(tx, ty, z)
			if (!T)
				continue
			if (T != excluded)
				found += T
			for (var/atom/movable/AM in T)
				// A box left or below its loc (TGMC's tank hitbox: bound_x/y -32) is on turfs before its loc's
				if (AM == excluded || ((AM.loc != T || AM.bound_x < 0 || AM.bound_y < 0) && (AM in found)))
					continue
				var/list/other = __od_pixel_box(AM)
				if (other[1] < right && other[3] > left && other[2] < top && other[4] > bottom)
					found += AM

	// A movable's step offsets can move its box past its own turf, so look a little further for movables
	for (var/ty = max(min_y - 2, 1), ty <= min(max_y + 2, world.maxy), ty++)
		for (var/tx = max(min_x - 2, 1), tx <= min(max_x + 2, world.maxx), tx++)
			if (tx >= min_x && tx <= max_x && ty >= min_y && ty <= max_y)
				continue
			var/turf/T = locate(tx, ty, z)
			if (!T)
				continue
			for (var/atom/movable/AM in T)
				if (AM == excluded || AM.loc != T || (AM in found))
					continue
				var/list/other = __od_pixel_box(AM)
				if (other[1] < right && other[3] > left && other[2] < top && other[4] > bottom)
					found += AM
	return found

// An undocumented proc
// Doesn't evaluate DM as you might expect, but instead DMScript
/proc/eval(script)
	set opendream_unsupported = "eval() is officially deprecated"

/proc/ispointer(Value)
	set opendream_unimplemented = TRUE
	return FALSE

/proc/load_resource(File)
proc/missile(Type, Start, End)

// bounds() without Ref
/proc/obounds(Ref=src, Dist=0, y_offset, width_change, height_change)
	if (!isnull(y_offset) || !isnull(width_change) || !isnull(height_change))
		return __od_bounds(Ref, Dist, y_offset || 0, width_change || 0, height_change || 0, TRUE)
	if (!isnum(Dist))
		CRASH("invalid bounds")
	return __od_bounds(Ref, -Dist, -Dist, Dist * 2, Dist * 2, TRUE)
/proc/run(File)
/proc/shell(command)
/proc/bound_pixloc(var/atom/Atom, var/Dir as num)
	if (!istype(Atom))
		return null
	if (Atom.z <= 0)
		return null

	var/left = ((Atom.x - 1) * world.icon_size) + (Atom.step_x || 0) + Atom:bound_x + 1
	var/right = left + Atom:bound_width
	var/bottom = ((Atom.y - 1) * world.icon_size) + (Atom.step_y || 0) + Atom:bound_y + 1
	var/top = bottom + Atom:bound_height

	var/pixel_x
	if (Dir & EAST)
		pixel_x = right
	else if (Dir & WEST)
		pixel_x = left
	else
		pixel_x = (left + right) / 2

	var/pixel_y
	if (Dir & NORTH)
		pixel_y = top
	else if (Dir & SOUTH)
		pixel_y = bottom
	else
		pixel_y = (bottom + top) / 2

	var/pixloc/result = pixloc(pixel_x, pixel_y, Atom.z)
	return result

/proc/_dm_db_new_con(filename)
/proc/_dm_db_connect(database, filename)
/proc/_dm_db_close(database)
/proc/_dm_db_is_connected(database)
/proc/_dm_db_quote(value, flags)
/proc/_dm_db_new_query(text, ...)
/proc/_dm_db_execute(query, database, a, b, c)
/proc/_dm_db_next_row(query, a, b)
/proc/_dm_db_rows_affected(query)
/proc/_dm_db_row_count(query)
/proc/_dm_db_error_msg(database_or_query)
/proc/_dm_db_columns(query, column)

// OpenDream only: converts a savefile, or each *.sav in a folder tree, to format "byond" or "opendream".
// Returns the number of files converted. See also the server console command savefile_convert.
/proc/__od_savefile_convert(path, format)
