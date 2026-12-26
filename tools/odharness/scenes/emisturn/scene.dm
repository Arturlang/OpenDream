#define EMISSIVE_FLAGS (KEEP_APART|KEEP_TOGETHER|RESET_COLOR)

/world
	view = "23x13"
	maxx = 25
	maxy = 15
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/obj/master
	plane = 10
	screen_loc = "1,1"
	appearance_flags = PLANE_MASTER
	render_target = "emissives"

/obj/relay
	plane = 12
	screen_loc = "1,1"
	render_source = "emissives"

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(13, 8, 1)
	winset(src, "map", "zoom=1;zoom-mode=normal")
#ifndef NOMASTER
	client.screen += new /obj/master
	client.screen += new /obj/relay
#endif
	for(var/row in 1 to 6)
		for(var/column in 1 to 11)
			var/mob/human/H = new(locate(1 + 2 * column, 15 - 2 * row, 1))
			H.name = "e[row]_[column]"
			H.wear(column, row)

/mob/human
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE

/mob/human/proc/move_it(row)
	switch(row)
		if(1)
			transform = turn(matrix(), 90)
		if(2)
			transform = matrix() * 1.5
		if(3)
			animate(src, transform = turn(matrix(), 90), time = 3, dir = NORTH, easing = SINE_EASING)
		if(4)
			transform = turn(matrix(), 30)
		if(5)
			transform = matrix(1, 0, 6, 0, 1, 4)
		if(6)
			color = "#a0a0ff"
			alpha = 160

/obj/eyelid
	icon = 'wear.dmi'
	icon_state = "stripe"
	layer = FLOAT_LAYER
	vis_flags = VIS_INHERIT_DIR|VIS_INHERIT_PLANE|VIS_INHERIT_ID

/proc/part(state, flags = 0)
	var/mutable_appearance/MA = new()
	if(state)
		MA.icon = 'wear.dmi'
	MA.icon_state = state
	MA.layer = FLOAT_LAYER
	MA.plane = FLOAT_PLANE
	MA.appearance_flags = flags
	return MA

/proc/emissive(flags = EMISSIVE_FLAGS)
	var/mutable_appearance/MA = part("stripe", flags)
	MA.color = "#ff8080"
	MA.plane = 10
	return MA

/mob/human/proc/wear(column, row)
	var/mutable_appearance/vest = part("vest")
	var/mutable_appearance/holder = part(null, KEEP_TOGETHER)
	switch(column)
		if(1) // The hazard vest
			vest.overlays += emissive()
		if(2) // Put on while lying
			vest.overlays += emissive()
			move_it(row)
		if(3) // Same emissive, but on the mob itself
			overlays += emissive()
		if(4) // Not KEEP_TOGETHER
			appearance_flags = TILE_BOUND|PIXEL_SCALE|LONG_GLIDE
			vest.overlays += emissive()
		if(5)
			vest.overlays += emissive(KEEP_APART)
		if(6)
			vest.overlays += emissive(0)
		if(7)
			vest.overlays += emissive(EMISSIVE_FLAGS|RESET_TRANSFORM)
		if(8) // KEEP_APART on the mob's own plane
			var/mutable_appearance/MA = emissive()
			MA.plane = FLOAT_PLANE
			vest.overlays += MA
		if(9) // With blood on it
			vest.overlays += emissive()
			holder.overlays += vest
			holder.overlays += part("stripe", KEEP_APART)
			vest = holder
		if(10) // The vest itself is turned
			vest.transform = turn(matrix(), 180)
			vest.overlays += emissive()
		if(11) // /tg/ eyelids, drawn to a render target and shown by an overlay
			var/obj/eyelid/E = new()
			E.render_target = "*eyelid[row]"
			vis_contents += E
			var/mutable_appearance/MA = part(null)
			MA.render_source = "*eyelid[row]"
			overlays += vest
			vest = MA
	overlays += vest
	if(column != 2)
		move_it(row)
