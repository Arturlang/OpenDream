// TGMC update_body() draws the legs of a human so: start from icon(file, "blank"), a state that is not in the
// file, insert one dir at a time, then blend the result over or under the body (update_icons.dm:410).
// In OD the legs did not turn with the mob. This records the pixels of each dir after each step.
// legs.dmi: "body" grey in all dirs; "leg" red S, green N, blue E, yellow W. Leg pixel at (4,8) and (15,8),
// body covers (15,8) only.

/proc/dir_pixels(icon/I, x, y)
	. = ""
	for(var/d in list(SOUTH, NORTH, EAST, WEST))
		. += " [d]=[I.GetPixel(x, y, null, d) || "-"]"

/proc/legs(position)
	var/icon/base = icon('legs.dmi', "body")
	var/icon/temp = icon('legs.dmi', "leg")
	var/icon/temp2 = new('legs.dmi', "blank")
	regress_log("[position] blank states", jointext(icon_states(temp2), ","))
	temp2.Insert(new/icon(temp, dir = NORTH), dir = NORTH)
	regress_log("[position] after N", dir_pixels(temp2, 4, 8))
	temp2.Insert(new/icon(temp, dir = SOUTH), dir = SOUTH)
	regress_log("[position] after S", dir_pixels(temp2, 4, 8))
	if(position != "left")
		temp2.Insert(new/icon(temp, dir = EAST), dir = EAST)
	if(position != "right")
		temp2.Insert(new/icon(temp, dir = WEST), dir = WEST)
	regress_log("[position] first temp2", dir_pixels(temp2, 4, 8))
	base.Blend(temp2, ICON_OVERLAY)
	if(position == "left")
		temp2.Insert(new/icon(temp, dir = EAST), dir = EAST)
	if(position == "right")
		temp2.Insert(new/icon(temp, dir = WEST), dir = WEST)
	regress_log("[position] second temp2", dir_pixels(temp2, 4, 8))
	base.Blend(temp2, ICON_UNDERLAY)
	regress_log("[position] base states", jointext(icon_states(base), ","))
	regress_log("[position] base outside body", dir_pixels(base, 4, 8))
	regress_log("[position] base on body", dir_pixels(base, 15, 8))

/proc/regress_run()
	var/icon/one = new/icon(icon('legs.dmi', "leg"), dir = EAST)
	regress_log("one dir icon", dir_pixels(one, 4, 8))
	for(var/position in list("left", "right"))
		legs(position)
