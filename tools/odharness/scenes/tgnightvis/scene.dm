// TG-28 / TG-38: tg's turf lighting under the lighting plate's cutoff filters (Bubberstation's bloodsucker eyes:
// colour cutoffs 25,8,5). A grey floor in five 3-column groups, each lit by tg lighting objects (light.dmi, corner
// weights in RGBA, the corner colours in a colour matrix): dark, white 0.6, emergency red (#FF3232 at 0.75), dim
// red, and four different corners. Verbs: "eyes" (cutoff 0, colours 25,8,5), "nv" (cutoff 10, colours 10,25,10),
// "ghost" (cutoff 15), "plain" (cutoff 0, no colours), "emerg" (as set_light() on fixtures reaches the lighting
// objects: dark -> dim red, white -> emergency red, dim red -> dark) and "normal" (back).

#define FLOOR_PLANE -6
#define LIGHTING_PLANE 10
#define RENDER_PLANE_TURF_LIGHTING 12
#define RENDER_PLANE_EMISSIVE 14
#define RENDER_PLANE_UNLIT_GAME 20
#define RENDER_PLANE_LIGHTING 22
#define RENDER_PLANE_LIGHT_MASK 23
#define RENDER_PLANE_GAME 50
#define RENDER_PLANE_MASTER 57
#define APPEARANCE_UI (RESET_COLOR|RESET_TRANSFORM|NO_CLIENT_COLOR|PIXEL_SCALE)
#define EM_MASK_MATRIX list(0,0,0,1/3, 0,0,0,1/3, 0,0,0,1/3, 0,0,0,0, 1,1,1,0)
#define LAZYINITLIST(L) if (!L) { L = list(); }

/world
	view = "15x15"
	maxx = 15
	maxy = 15
	maxz = 1
	turf = /turf/floor
	mob = /mob/viewer
	icon_size = 32

/turf/floor
	icon = 'light.dmi'
	icon_state = "floor"
	plane = FLOOR_PLANE

/atom/movable/lighting_object
	icon = 'light.dmi'
	icon_state = "lighting_dark"
	plane = LIGHTING_PLANE
	appearance_flags = RESET_COLOR | RESET_ALPHA | RESET_TRANSFORM
	mouse_opacity = 0
	invisibility = 20
	layer = 0.01

// tg's update(): corners SW, SE, NW, NE as rows of the matrix, alpha 1 from the last row
/atom/movable/lighting_object/proc/set_corners(list/sw, list/se, list/nw, list/ne)
	icon_state = null
	color = list(sw[1], sw[2], sw[3], 0, se[1], se[2], se[3], 0, nw[1], nw[2], nw[3], 0, ne[1], ne[2], ne[3], 0, 0, 0, 0, 1)

/atom/movable/screen
	var/list/filter_cache
	var/list/filter_data

// tg's add_filter / remove_filter (datum.dm), the parts that set filters
/atom/movable/screen/proc/add_filter(name, priority, list/params)
	LAZYINITLIST(filter_data)
	LAZYINITLIST(filter_cache)
	var/list/p = params.Copy()
	p["name"] = name
	p["priority"] = priority
	var/at = length(filter_data) + 1
	for(var/i in 1 to length(filter_data))
		var/list/info = filter_data[i]
		if(info["priority"] > priority)
			at = i
			break
	filter_data.Insert(at, list(p))
	var/list/arguments = p.Copy()
	arguments -= "priority"
	filter_cache.Insert(at, filter(arglist(arguments)))
	filters = filter_cache

/atom/movable/screen/proc/remove_filter(list/names)
	var/list/new_data = list()
	var/list/new_cache = list()
	for(var/i in 1 to length(filter_data))
		var/list/info = filter_data[i]
		if(!(info["name"] in names))
			new_data += list(info)
			new_cache += filter_cache[i]
	filter_data = new_data
	filter_cache = new_cache
	filters = filter_cache

/atom/movable/screen/plane_master
	screen_loc = "CENTER"
	appearance_flags = PLANE_MASTER
	var/list/relays_to // plane, layer, blend, colour

/atom/movable/screen/plane_master/proc/relays(client/C)
	for(var/list/r in relays_to)
		var/atom/movable/screen/relay/R = new
		R.render_source = render_target
		R.plane = r[1]
		R.layer = r[2]
		R.blend_mode = r[3]
		if(length(r) > 3)
			R.color = r[4]
		C.screen += R

/atom/movable/screen/relay
	screen_loc = "1,1"
	appearance_flags = PASS_MOUSE | NO_CLIENT_COLOR | KEEP_TOGETHER

/atom/movable/screen/plane_master/floor
	plane = FLOOR_PLANE
	render_target = "*Floor #0"
	relays_to = list(list(RENDER_PLANE_UNLIT_GAME, 1494, BLEND_OVERLAY), list(RENDER_PLANE_LIGHT_MASK, 1494, BLEND_OVERLAY), list(RENDER_PLANE_EMISSIVE, 2, BLEND_OVERLAY, "#000000"))

/atom/movable/screen/plane_master/unlit
	plane = RENDER_PLANE_UNLIT_GAME
	render_target = "*Unlit #0"
	relays_to = list(list(RENDER_PLANE_GAME, 1520, BLEND_OVERLAY))

/atom/movable/screen/plane_master/turf_lighting
	plane = LIGHTING_PLANE
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	render_target = "*Turf Lighting #0"
	relays_to = list(list(RENDER_PLANE_TURF_LIGHTING, 1510, BLEND_ADD))

/atom/movable/screen/plane_master/turf_lighting_plate
	plane = RENDER_PLANE_TURF_LIGHTING
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	render_target = "*Turf lighting plate #0"
	relays_to = list(list(RENDER_PLANE_LIGHTING, 1512, BLEND_ADD))

/atom/movable/screen/plane_master/emissive_slate
	plane = RENDER_PLANE_EMISSIVE
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	render_target = "*RENDER_PLANE_EMISSIVE #0"

/atom/movable/screen/plane_master/emissive_slate/New()
	..()
	add_filter("em_block_masking", 2, list("type" = "color", "color" = EM_MASK_MATRIX))

/atom/movable/screen/plane_master/lighting
	plane = RENDER_PLANE_LIGHTING
	render_target = "*Lighting plate #0"
	relays_to = list(list(RENDER_PLANE_GAME, 1522, BLEND_MULTIPLY))

/atom/movable/screen/plane_master/lighting/New()
	..()
	add_filter("emissives", 1, list("type" = "alpha", "render_source" = "*RENDER_PLANE_EMISSIVE #0", "flags" = MASK_INVERSE))
	set_light_cutoff(10)

// tg's set_light_cutoff (render_plate.dm)
/atom/movable/screen/plane_master/lighting/proc/set_light_cutoff(cutoff, list/colours)
	remove_filter(list("light_cutdown", "light_cutup"))
	var/ratio = cutoff / 100
	if(!colours)
		colours = list(0, 0, 0)
	var/red = colours[1] / 100
	var/green = colours[2] / 100
	var/blue = colours[3] / 100
	add_filter("light_cutdown", 3, list("type" = "color", "color" = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, -(ratio + red),-(ratio + green),-(ratio + blue),0)))
	add_filter("light_cutup", 4, list("type" = "color", "color" = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, ratio + red,ratio + green,ratio + blue,0)))

/atom/movable/screen/plane_master/light_mask
	plane = RENDER_PLANE_LIGHT_MASK
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR | KEEP_TOGETHER
	color = list(255,255,255,255, 255,255,255,255, 255,255,255,255, 255,255,255,255, 0,0,0,0)
	blend_mode = BLEND_MULTIPLY
	render_target = "*RENDER_PLANE_LIGHT_MASK #0"
	relays_to = list(list(RENDER_PLANE_GAME, 1523, BLEND_MULTIPLY, list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, 0,0,0,1)))

/atom/movable/screen/plane_master/game
	plane = RENDER_PLANE_GAME
	render_target = "*Game plate #0"
	relays_to = list(list(RENDER_PLANE_MASTER, 1550, BLEND_OVERLAY))

/atom/movable/screen/plane_master/master
	plane = RENDER_PLANE_MASTER

/atom/movable/screen/backdrop
	icon = 'light.dmi'
	icon_state = "white"
	screen_loc = "WEST,SOUTH to EAST,NORTH"
	plane = LIGHTING_PLANE

/atom/movable/screen/backdrop/lit
	appearance_flags = APPEARANCE_UI | KEEP_TOGETHER
	invisibility = 20
	layer = BACKGROUND_LAYER + 21
	color = "#000"

/atom/movable/screen/backdrop/unlit
	appearance_flags = APPEARANCE_UI
	layer = BACKGROUND_LAYER + 20

var/list/lights_by_group = list(list(), list(), list(), list(), list())

/world/New()
	..()
	for(var/turf/T in world)
		var/atom/movable/lighting_object/L = new
		T.vis_contents += L
		var/g = round((T.x - 1) / 3) + 1
		lights_by_group[g] += L
		set_group(g, L)

// Emergency: group 1 dark -> dim red, group 2 white -> emergency red, group 4 dim red -> dark
/proc/set_group(g, atom/movable/lighting_object/L, emergency = FALSE)
	var/list/white = list(0.6, 0.6, 0.6)
	var/list/emerg = list(0.75, 0.15, 0.15)
	var/list/dim = list(0.3, 0.06, 0.06)
	switch(g)
		if(1)
			if(emergency)
				L.set_corners(dim, dim, dim, dim)
		if(2)
			if(emergency)
				L.set_corners(emerg, emerg, emerg, emerg)
			else
				L.set_corners(white, white, white, white)
		if(3)
			L.set_corners(emerg, emerg, emerg, emerg)
		if(4)
			if(emergency)
				L.icon_state = "lighting_dark"
				L.color = null
			else
				L.set_corners(dim, dim, dim, dim)
		if(5)
			L.set_corners(list(1, 0.2, 0.2), list(0.2, 0, 0), list(0, 0, 0), list(0.5, 0.5, 0.5))

/mob/viewer
	invisibility = 101
	see_invisible = 25

/mob/viewer/Login()
	..()
	loc = locate(8, 8, 1)
	var/list/pms = list(new /atom/movable/screen/plane_master/floor, new /atom/movable/screen/plane_master/unlit,
		new /atom/movable/screen/plane_master/turf_lighting, new /atom/movable/screen/plane_master/turf_lighting_plate,
		new /atom/movable/screen/plane_master/emissive_slate, new /atom/movable/screen/plane_master/light_mask,
		new /atom/movable/screen/plane_master/game, new /atom/movable/screen/plane_master/master)
	var/atom/movable/screen/plane_master/lighting/lighting = new
	pms += lighting
	for(var/atom/movable/screen/plane_master/P in pms)
		client.screen += P
		P.relays(client)
	client.screen += new /atom/movable/screen/backdrop/lit
	client.screen += new /atom/movable/screen/backdrop/unlit
#if defined(EYES)
	lighting.set_light_cutoff(0, list(25, 8, 5))
#elif defined(NV)
	lighting.set_light_cutoff(10, list(10, 25, 10))
#elif defined(GHOST)
	lighting.set_light_cutoff(15)
#else
	lighting.set_light_cutoff(0)
#endif
#ifdef EMERG
	set_emergency(TRUE)
#endif

/mob/viewer/proc/plate()
	return locate(/atom/movable/screen/plane_master/lighting) in client.screen

/mob/viewer/verb/eyes()
	var/atom/movable/screen/plane_master/lighting/L = plate()
	L.set_light_cutoff(0, list(25, 8, 5))

/mob/viewer/verb/nv()
	var/atom/movable/screen/plane_master/lighting/L = plate()
	L.set_light_cutoff(10, list(10, 25, 10))

/mob/viewer/verb/ghost()
	var/atom/movable/screen/plane_master/lighting/L = plate()
	L.set_light_cutoff(15)

/mob/viewer/verb/plain()
	var/atom/movable/screen/plane_master/lighting/L = plate()
	L.set_light_cutoff(0)

/proc/set_emergency(on)
	for(var/g in 1 to 5)
		for(var/atom/movable/lighting_object/L in lights_by_group[g])
			set_group(g, L, on)

/mob/viewer/verb/emerg()
	set_emergency(TRUE)

/mob/viewer/verb/normal()
	set_emergency(FALSE)
	var/list/dark = lights_by_group[1]
	for(var/atom/movable/lighting_object/L in dark)
		L.icon_state = "lighting_dark"
		L.color = null

/client
	fps = 60
