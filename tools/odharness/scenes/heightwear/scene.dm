#define SHORT 1
#define TALLEST 2
#define EMISSIVE_FLAGS (KEEP_APART|KEEP_TOGETHER|RESET_COLOR)

/world
	view = "21x27"
	maxx = 23
	maxy = 29
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(12, 15, 1)
	winset(src, "map", "zoom=1;zoom-mode=normal")
	for(var/row in 1 to 13)
		for(var/column in 0 to 9)
			var/mob/human/H = new(locate(3 + 2 * column, 29 - 2 * row, 1))
			H.height = column < 5 ? SHORT : TALLEST
			H.name = "h[row]_[column]"
			H.wear(row)
			switch(column % 5)
				if(1)
					H.resize(1.25)
				if(2)
					H.resize(0.8)
				if(3)
					H.lie(90)
				if(4)
					H.lie(30)

/mob/human
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE
	var/height
	var/current_size = 1

// Same as /mob/living/proc/update_transform()
/mob/human/proc/resize(size)
	var/matrix/M = matrix(transform)
	M.Scale(size)
	current_size *= size
	M.Translate(0, (current_size - 1) * 16)
	transform = M

/mob/human/proc/lie(angle)
	transform = turn(transform, angle)

/proc/part(state, flags = 0, color)
	var/mutable_appearance/MA = new()
	if(state == "big")
		MA.icon = 'big.dmi'
	else if(state)
		MA.icon = 'wear.dmi'
	MA.icon_state = state
	MA.layer = FLOAT_LAYER
	MA.plane = FLOAT_PLANE
	MA.appearance_flags = flags
	MA.color = color
	return MA

/proc/emissive(flags = EMISSIVE_FLAGS)
	var/mutable_appearance/MA = part("stripe", flags, "#ff0000")
	MA.plane = 10
	return MA

/mob/human/proc/wear(row)
	var/mutable_appearance/worn
	switch(row)
		if(1) // A suit with blood on it
			worn = part(null, KEEP_TOGETHER)
			worn.overlays += part("vest")
			worn.overlays += part("stripe", KEEP_APART)
			stretch(worn)
		if(2)
			worn = part(null, KEEP_TOGETHER)
			worn.overlays += part("vest")
			worn.overlays += part("stripe")
			stretch(worn)
		if(3) // Painted clothes with an overlay
			worn = part("vest", 0, "#80ff80")
			worn.overlays += part("stripe")
			stretch(worn)
		if(4) // A mask
			worn = part(null, KEEP_TOGETHER, "#8080ff")
			worn.overlays += part("vest")
			worn.overlays += part("stripe")
			worn.alpha = 160
			worn.pixel_z = upper()
		if(5)
			worn = part("vest")
			worn.alpha = 160
			worn.transform = turn(matrix(), 90)
			worn.overlays += part("stripe")
			stretch(worn)
		if(6) // The hazard vest
			worn = part("vest")
			worn.overlays += emissive()
			stretch(worn)
		if(7) // With blood on it
			var/mutable_appearance/vest = part("vest")
			vest.overlays += emissive()
			worn = part(null, KEEP_TOGETHER)
			worn.overlays += vest
			worn.overlays += part("stripe", KEEP_APART, "#00ff00")
			stretch(worn)
		if(8) // A hard hat
			worn = part("vest")
			worn.overlays += emissive()
			worn.pixel_z = upper()
		if(9)
			worn = part("stripe", KEEP_APART)
			worn.pixel_z = upper()
		if(10)
			worn = emissive(0)
			worn.pixel_z = upper()
		if(11)
			worn = emissive(EMISSIVE_FLAGS|RESET_TRANSFORM)
			worn.pixel_z = upper()
		if(12) // A big item, see center_image()
			worn = part("big")
			worn.pixel_w = -16
			worn.pixel_z = -16
			stretch(worn)
		if(13)
			worn = part(null, KEEP_TOGETHER)
			worn.overlays += part("big")
			worn.pixel_w = -16
			worn.pixel_z = -16
			stretch(worn)
	overlays += worn

/mob/human/proc/upper()
	return height == SHORT ? -1 : 3

/mob/human/proc/add_displace(image/appearance, icon/map)
	appearance.filters += filter(type = "displace", icon = map, x = 0, y = 0, size = 1)

// Same as apply_height_filter()
/mob/human/proc/stretch(image/appearance)
	if(height == SHORT)
		add_displace(appearance, icon('cut.dmi', "Cut2"))
	else
		add_displace(appearance, icon('cut.dmi', "Cut3"))
		add_displace(appearance, icon('cut.dmi', "Cut5"))
		add_displace(appearance, icon('cut.dmi', "Cut4"))
	if(appearance.appearance_flags & KEEP_TOGETHER)
		return
	var/list/children = list()
	for(var/child in appearance.overlays)
		var/mutable_appearance/MA = new(child)
		stretch(MA)
		children += MA
	appearance.overlays = children
