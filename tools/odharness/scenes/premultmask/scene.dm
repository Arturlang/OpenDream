// TGMC's lighting plate multiplies the game, and an alpha mask filter (MASK_INVERSE) cuts it where emissives are.
// A plane's image is premultiplied. The mask scaled only its alpha: white light at half alpha then multiplied the
// floor by 1.5, so every lit machine with a half-alpha emissive came out 1.5x too bright.
// Here a white plane multiplies a grey floor, masked by a half-alpha square on tile 2,2. BYOND: multiply by white
// changes nothing at any alpha, so the whole floor stays #808080.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = -1

// The mask: drawn only into its render target
/obj/half
	icon = 'tiles.dmi'
	icon_state = "half"
	plane = 3

/atom/movable/screen/plane_master/mask
	screen_loc = "CENTER"
	plane = 3
	appearance_flags = PLANE_MASTER
	render_target = "*mask"

/atom/movable/screen/plane_master/light
	screen_loc = "CENTER"
	plane = 5
	appearance_flags = PLANE_MASTER
	blend_mode = BLEND_MULTIPLY

/atom/movable/screen/light
	icon = 'tiles.dmi'
	icon_state = "white"
	plane = 5
	screen_loc = "1,1 to 7,7"

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(4, 4, 1)
	new /obj/half(locate(2, 2, 1))
	var/atom/movable/screen/plane_master/light/light = new
	light.filters += filter(type = "alpha", render_source = "*mask", flags = MASK_INVERSE)
	client.screen += new /atom/movable/screen/plane_master/mask
	client.screen += light
	client.screen += new /atom/movable/screen/light
