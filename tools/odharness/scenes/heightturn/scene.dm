#define HUMAN_HEIGHT_DWARF 6
#define HUMAN_HEIGHT_SHORT 10
#define HUMAN_HEIGHT_MEDIUM 12
#define HUMAN_HEIGHT_TALL 14
#define HUMAN_HEIGHT_TALLEST 18

/world
	view = "17x11"
	maxx = 19
	maxy = 13
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(10, 7, 1)
	winset(src, "map", "zoom=2;zoom-mode=normal")
	var/list/heights = list(HUMAN_HEIGHT_MEDIUM, HUMAN_HEIGHT_SHORT, HUMAN_HEIGHT_TALL, HUMAN_HEIGHT_TALLEST, HUMAN_HEIGHT_DWARF)
	for(var/row in 1 to length(heights))
		for(var/column in 1 to 8)
			var/mob/human/H = new(locate(1 + 2 * column, 13 - 2 * row, 1))
			H.mob_height = heights[row]
			H.name = "h[heights[row]]_[column]"
			H.build()
			switch(column)
				if(2)
					H.resize(1.25)
				if(3)
					H.resize(0.8)
				if(4)
					H.lie(90)
				if(5)
					H.resize(1.25)
					H.lie(90)
				if(6)
					H.lie(30)
				if(7) // Turns too slowly to notice
					H.lie(30)
					animate(H, transform = turn(H.transform, 1), time = 1000000)
				if(8)
					H.resize(1.25)
					H.lie(30)

/proc/mutable_appearance(icon, icon_state = "", layer = FLOAT_LAYER)
	var/mutable_appearance/MA = new()
	MA.icon = icon
	MA.icon_state = icon_state
	MA.layer = layer
	MA.plane = FLOAT_PLANE
	return MA

// Same as -D SMOOTH, but without restarting
/mob/verb/nopixelscale()
	for(var/mob/human/H in world)
		H.appearance_flags = KEEP_TOGETHER

/mob/human
#ifdef PLAIN
	appearance_flags = 0
#else
#ifdef SMOOTH
	appearance_flags = KEEP_TOGETHER
#else
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE
#endif
#endif
	var/mob_height = HUMAN_HEIGHT_MEDIUM
	var/current_size = 1

// Same as /mob/living/proc/update_transform()
/mob/human/proc/resize(size)
	var/matrix/M = matrix(transform)
	M.Scale(size)
	current_size *= size
	M.Translate(0, (current_size - 1) * 16)
	transform = M

/mob/human/proc/lie(angle)
	var/matrix/M = matrix(transform)
	M.Translate(0, -(current_size - 1) * 16)
	M.Turn(angle)
	transform = M

/mob/human/proc/build()
	var/list/parts = list("human_chest_m", "human_head_m", "human_l_arm", "human_r_arm", "human_l_hand", "human_r_hand", "human_l_leg", "human_r_leg")
	var/list/standing = list()
	for(var/state in parts)
		var/mutable_appearance/MA = mutable_appearance('bodyparts_greyscale.dmi', state, -40)
		MA.color = "#ffe0bd"
		standing += apply_height_filter(MA)
	var/mutable_appearance/uniform = mutable_appearance('color.dmi', "jumpsuit", -30)
	uniform.color = "#4060c0"
	standing += apply_height_filter(uniform)
	standing += mutable_appearance('feet.dmi', "jackboots", -25)
	var/mutable_appearance/hat = mutable_appearance('hats.dmi', "tophat", -10)
	hat.pixel_z += upper_offset()
	standing += hat
	overlays += standing

/mob/human/proc/upper_offset()
	switch(mob_height)
		if(HUMAN_HEIGHT_DWARF)
			return -5
		if(HUMAN_HEIGHT_SHORT)
			return -1
		if(HUMAN_HEIGHT_TALL)
			return 1
		if(HUMAN_HEIGHT_TALLEST)
			return 3
	return 0

/mob/human/proc/add_displace(image/appearance, icon/map, size)
	appearance.filters += filter(type = "displace", icon = map, x = 0, y = 0, size = size)

/mob/human/proc/apply_height_filter(image/appearance)
	var/static/icon/cut_torso_mask = icon('cut.dmi', "Cut1")
	var/static/icon/cut_legs_mask = icon('cut.dmi', "Cut2")
	var/static/icon/lenghten_torso_mask = icon('cut.dmi', "Cut3")
	var/static/icon/lenghten_legs_mask = icon('cut.dmi', "Cut4")
	var/static/icon/lenghten_arms_mask = icon('cut.dmi', "Cut5")
	switch(mob_height)
		if(HUMAN_HEIGHT_DWARF)
			add_displace(appearance, cut_torso_mask, 2)
			add_displace(appearance, cut_legs_mask, 3)
		if(HUMAN_HEIGHT_SHORT)
			add_displace(appearance, cut_legs_mask, 1)
		if(HUMAN_HEIGHT_TALL)
			add_displace(appearance, lenghten_legs_mask, 1)
		if(HUMAN_HEIGHT_TALLEST)
			add_displace(appearance, lenghten_torso_mask, 1)
			add_displace(appearance, lenghten_arms_mask, 1)
			add_displace(appearance, lenghten_legs_mask, 1)
	return appearance

/obj/blink
	icon = 'tiles.dmi'
	icon_state = "floor"
	transform = matrix(0.1, 0, 0, 0, 0.1, 0)

// For measuring frame time. 30 mobs turn, wear a suit with a KEEP_APART overlay and change their look every frame.
/mob/verb/busymobs()
	usr.client.fps = 240
	var/count = 0
	for(var/mob/human/H in world)
		if(++count > 30)
			del(H)
			continue
		var/mutable_appearance/suit = mutable_appearance()
		suit.appearance_flags = KEEP_TOGETHER
		suit.overlays += mutable_appearance('color.dmi', "jumpsuit")
		var/mutable_appearance/apart = mutable_appearance('hats.dmi', "tophat")
		apart.appearance_flags = KEEP_APART
		suit.overlays += apart
		H.overlays += H.apply_height_filter(suit)
		var/obj/blink/B = new()
		H.vis_contents += B
		animate(B, alpha = 0, time = 20, loop = -1)
		animate(alpha = 255, time = 20)
		var/matrix/M = H.transform
		animate(H, transform = turn(M, 120), time = 10, loop = -1)
		animate(transform = turn(M, 240), time = 10)
		animate(transform = M, time = 10)
