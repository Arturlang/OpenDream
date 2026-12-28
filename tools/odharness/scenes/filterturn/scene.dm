#define SHADOW "#03020781"
#define HOURS 200000

/world
	view = "27x17"
	maxx = 29
	maxy = 19
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(15, 10, 1)
	winset(src, "map", "zoom=1;zoom-mode=normal")
	for(var/row in 1 to 8)
		for(var/column in 1 to 13)
			var/mob/human/H = new(locate(1 + 2 * column, 19 - 2 * row, 1))
			H.name = "f[row]_[column]"
			H.lie(column, row)
			H.effect(row)

/mob/human
	icon = 'mob.dmi'
	icon_state = "body"
	appearance_flags = KEEP_TOGETHER|TILE_BOUND|PIXEL_SCALE|LONG_GLIDE

/mob/human/New()
	..()
	var/image/hat = image('mob.dmi', "hat")
	hat.pixel_y = 3
	overlays += hat

/mob/human/proc/lie(column, row)
	switch(column)
		if(2, 7, 8, 12, 13)
			transform = turn(matrix(), 90)
		if(3, 9)
			transform = turn(matrix(), 270)
		if(4) // How TGMC and /tg/ lay a mob down
			animate(src, transform = turn(matrix(), 90), time = 2, easing = SINE_EASING)
		if(5)
			transform = turn(matrix(), 180)
		if(10)
			transform = turn(matrix(), 30)
		if(11)
			transform = turn(matrix() * 1.5, 90)
	switch(column)
		if(6, 7, 9)
			appearance_flags &= ~KEEP_TOGETHER
		if(8)
			appearance_flags &= ~PIXEL_SCALE
		if(12, 13) // Mobs that block emissives are drawn from their render target
			render_target = "mob[column]_[row]"
			if(column == 13)
				var/image/block = image(null)
				block.render_source = render_target
				block.plane = 10
				block.appearance_flags = KEEP_APART|KEEP_TOGETHER|RESET_TRANSFORM|RESET_COLOR|RESET_ALPHA
				block.color = "#ffa0a0"
				block.pixel_y = 14
				overlays += block

/mob/human/proc/shadow(x, y, size)
	filters += filter(type = "drop_shadow", x = x, y = y, size = size, color = SHADOW)
	return filters[length(filters)]

/mob/human/proc/objectify(y, goal, time)
	filters += filter(type = "alpha", icon = icon('mob.dmi', "white"), y = y)
	animate(filters[length(filters)], y = goal, time = time)
	var/obj/bun = new
	bun.icon = 'mob.dmi'
	bun.icon_state = "bun"
	bun.layer = FLOAT_LAYER
	bun.appearance_flags |= KEEP_TOGETHER|KEEP_APART
	bun.vis_flags = VIS_INHERIT_ID
	bun.filters = filter(type = "alpha", icon = icon('mob.dmi', "white"), y = y, flags = MASK_INVERSE)
	animate(bun.filters[1], y = goal, time = time)
	vis_contents += bun
	var/obj/bar = new
	bar.icon = 'mob.dmi'
	bar.icon_state = "bar"
	bar.layer = FLOAT_LAYER
	bar.vis_flags = VIS_INHERIT_ID
	bar.pixel_y = 16 + y
	animate(bar, pixel_y = 16 + goal, time = time)
	vis_contents += bar

/mob/human/proc/effect(row)
	switch(row)
		if(1)
			pixel_z = 8
			shadow(0, -8, 1)
		if(2) // A jump that's still going
			pixel_z = 8
			var/shade = shadow(0, -8, 1)
			animate(src, pixel_z = 9, time = HOURS, flags = ANIMATION_PARALLEL)
			animate(shade, y = -9, time = HOURS, flags = ANIMATION_PARALLEL)
		if(3) // A jump that stops at the top
			var/shade = shadow(0, 0, 0.9)
			animate(src, pixel_z = 10, time = 3, easing = CIRCULAR_EASING|EASE_OUT, flags = ANIMATION_PARALLEL)
			animate(shade, y = -10, size = 2, time = 3, easing = CIRCULAR_EASING|EASE_OUT, flags = ANIMATION_PARALLEL)
		if(4)
			shadow(7, 0, 1)
			pixel_x = 3
			pixel_y = 5
		if(5)
			filters += filter(type = "alpha", icon = icon('mob.dmi', "white"), y = -12)
		if(6)
			filters += filter(type = "alpha", icon = icon('mob.dmi', "white"), x = 10)
		if(7)
			objectify(-12, -13, HOURS)
		if(8)
			objectify(0, -20, 3)
