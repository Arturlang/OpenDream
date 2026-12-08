// TG-4: /tg/'s space parallax and lighting planes (values from a dump of a living human's screen on MetaStation).
// Space turfs on PLANE_SPACE are made white by the whitifier and relayed to the unlit plate, the light mask and the
// emissive plate. The parallax plane multiplies its stars onto the white space. The emissive plate's colour filter
// turns space into alpha, and the lighting plate (black backdrop, no lights) is cut there by an inverse alpha mask:
// space is not darkened, the floor is black (living) or dim (GHOST: lighting_cutoff 15). Space on the left 8
// columns, floor on the right 7. Verb "ghost": the cutoff of a ghost (15).
// The filters are set as tg's add_filter() does: atom.filters = filter_cache, a list of filter objects kept and set
// again after each change. OD dropped its ref to each object it read from that list, so they were deleted and the
// next set lost them: the lighting plate kept only its last filter, the emissive plate none, and space was black.

#define PLANE_SPACE -21
#define PLANE_SPACE_PARALLAX -20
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
	turf = /turf/space
	mob = /mob/viewer
	icon_size = 32

/turf/space
	icon = 'tiles.dmi'
	icon_state = "white"
	plane = PLANE_SPACE
	layer = 1.8

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"
	plane = FLOOR_PLANE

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

/atom/movable/screen/plane_master/parallax_white
	plane = PLANE_SPACE
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	render_target = "*Parallax whitifier #0"
	color = list(0,0,0,0, 0,0,0,0, 0,0,0,0, 1,1,1,1, 0,0,0,0)
	relays_to = list(list(RENDER_PLANE_UNLIT_GAME, 1479, BLEND_OVERLAY), list(RENDER_PLANE_LIGHT_MASK, 1479, BLEND_OVERLAY), list(RENDER_PLANE_EMISSIVE, 3, BLEND_OVERLAY))

/atom/movable/screen/plane_master/parallax
	plane = PLANE_SPACE_PARALLAX
	appearance_flags = PLANE_MASTER | NO_CLIENT_COLOR
	blend_mode = BLEND_MULTIPLY
	render_target = "*Parallax #0"
	relays_to = list(list(RENDER_PLANE_UNLIT_GAME, 1480, BLEND_MULTIPLY))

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

/atom/movable/screen/plane_master/lighting/proc/set_light_cutoff(cutoff)
	remove_filter(list("light_cutdown", "light_cutup"))
	var/ratio = cutoff / 100
	add_filter("light_cutdown", 3, list("type" = "color", "color" = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, -ratio,-ratio,-ratio,0)))
	add_filter("light_cutup", 4, list("type" = "color", "color" = list(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1, ratio,ratio,ratio,0)))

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
	icon = 'tiles.dmi'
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

/atom/movable/screen/parallax_home
	appearance_flags = APPEARANCE_UI
	blend_mode = BLEND_ADD
	plane = PLANE_SPACE_PARALLAX
	screen_loc = "CENTER-7,CENTER-7"
	mouse_opacity = 0

/atom/movable/screen/parallax_layer
	icon = 'stars.dmi'
	appearance_flags = APPEARANCE_UI | KEEP_TOGETHER
	blend_mode = BLEND_ADD
	plane = PLANE_SPACE_PARALLAX
	mouse_opacity = 0

// update_o() for a 15x15 view: tiles -2..2 around the layer own
/atom/movable/screen/parallax_layer/New(loc, state, l)
	..()
	icon_state = state
	layer = l
	for(var/x in -2 to 2)
		for(var/y in -2 to 2)
			if(x == 0 && y == 0)
				continue
			var/mutable_appearance/tile = new
			tile.icon = icon
			tile.icon_state = icon_state
			tile.plane = FLOAT_PLANE
			tile.layer = FLOAT_LAYER
			tile.pixel_w += 480 * x
			tile.pixel_z += 480 * y
			overlays += tile

/mob/viewer
	invisibility = 101
	see_invisible = 25

/mob/viewer/Login()
	..()
	loc = locate(8, 8, 1)
	// Floor on the right half, space on the left
	for(var/turf/T in block(locate(9, 1, 1), locate(15, 15, 1)))
		new /turf/floor(T)
	var/list/pms = list(new /atom/movable/screen/plane_master/parallax_white, new /atom/movable/screen/plane_master/parallax,
		new /atom/movable/screen/plane_master/floor, new /atom/movable/screen/plane_master/unlit,
		new /atom/movable/screen/plane_master/turf_lighting, new /atom/movable/screen/plane_master/turf_lighting_plate,
		new /atom/movable/screen/plane_master/emissive_slate, new /atom/movable/screen/plane_master/light_mask,
		new /atom/movable/screen/plane_master/game, new /atom/movable/screen/plane_master/master)
	var/atom/movable/screen/plane_master/lighting/lighting = new
	pms += lighting
	for(var/atom/movable/screen/plane_master/P in pms)
#ifdef NOLIGHT
		if(P == lighting)
			continue
#endif
#ifdef NOMASK
		if(istype(P, /atom/movable/screen/plane_master/light_mask))
			continue
#endif
		client.screen += P
		P.relays(client)
	client.screen += new /atom/movable/screen/backdrop/lit
	client.screen += new /atom/movable/screen/backdrop/unlit
	// show_to(): the mob's own cutoff
#ifdef GHOST
	lighting.set_light_cutoff(15)
#else
	lighting.set_light_cutoff(0)
#endif
	var/atom/movable/screen/parallax_home/home = new
	home.vis_contents += new /atom/movable/screen/parallax_layer(null, "layer1", 1)
	home.vis_contents += new /atom/movable/screen/parallax_layer(null, "layer2", 2)
	client.screen += home
	var/atom/movable/screen/plane_master/emissive_slate/E = locate() in pms
	world.log << "TGPX lighting filters [length(lighting.filters)] emissive filters [length(E.filters)]"

// The case: living first, then this verb as ghostize() (show_to() of the new mob sets the cutoff again)
/mob/viewer/verb/ghost()
	var/atom/movable/screen/plane_master/lighting/L = locate() in client.screen
	L.set_light_cutoff(15)

/client
	fps = 60
