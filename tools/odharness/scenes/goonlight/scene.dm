// Goonstation's lighting (RobustLight2 and the ambient lighting plane), small.
// Plane 5 is the lighting plane: a PLANE_MASTER with BLEND_MULTIPLY and a render_target with no "*".
// Each turf has a BLEND_ADD tile on it. Its icon holds the weights of the four corners in R, G, B and A
// (A is the north-east weight, near 0 on most pixels); a colour matrix turns them into light 0.5 grey.
// Ambient light: a plane master (plane -50, render_target "*ambient") with a green screen fill. A keep-together
// screen object on plane 5 (BLEND_ADD) has in its vis_contents an object that shows "*ambient" and that also has
// PLANE_MASTER in its appearance_flags (Goonstation copies the flags of the plane master). That object is not a
// plane master: BYOND adds the ambient light into plane 5, and plane 5 multiplies the floor.
// Each floor tile then shows its colour times (0.5, 0.75, 0.5).
// The item is drawn at the corner of the view, as a plane master is. With -D NO_PM (no PLANE_MASTER on the item)
// BYOND draws the ambient image from the holder's tile (the top row), not on the whole view.

/world
	view = 3
	maxx = 7
	maxy = 7
	maxz = 1
	turf = /turf/floor
	mob = /mob/eye

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor_a"

/turf/floor/New()
	..()
	if ((x + y) % 2)
		icon_state = "floor_b"
	new /obj/light(src)

/obj/light
	icon = 'tiles.dmi'
	icon_state = "corner"
	plane = 5
	blend_mode = BLEND_ADD
	appearance_flags = TILE_BOUND | PIXEL_SCALE | RESET_ALPHA | RESET_COLOR
	color = list(0.5,0.5,0.5,0, 0.5,0.5,0.5,0, 0.5,0.5,0.5,0, 0.5,0.5,0.5,0, 0,0,0,1)

/atom/movable/screen
	screen_loc = "1,1"
	mouse_opacity = 0

/atom/movable/screen/plane_master
	appearance_flags = PLANE_MASTER | PIXEL_SCALE

/atom/movable/screen/plane_master/lighting
	plane = 5
	blend_mode = BLEND_MULTIPLY
	render_target = "lighting_plane"

/atom/movable/screen/plane_master/ambient
	plane = -50
	appearance_flags = PLANE_MASTER | PIXEL_SCALE | TILE_BOUND
	render_target = "*ambient"

/atom/movable/screen/ambient_fill
	icon = 'tiles.dmi'
	icon_state = "white"
	plane = -50
	screen_loc = "SOUTHWEST to NORTHEAST"
	color = rgb(0, 64, 0)
	appearance_flags = PIXEL_SCALE | TILE_BOUND | RESET_ALPHA | RESET_COLOR

// As Goonstation's /atom/movable/screen/plane_display
/atom/movable/screen/display
#ifdef NO_PM
	appearance_flags = PIXEL_SCALE | TILE_BOUND | PASS_MOUSE
#else
	appearance_flags = PLANE_MASTER | PIXEL_SCALE | TILE_BOUND | PASS_MOUSE
#endif
	render_source = "*ambient"
	vis_flags = VIS_INHERIT_LAYER | VIS_INHERIT_PLANE | VIS_INHERIT_ID

/atom/movable/screen/display_holder
	screen_loc = "NORTH-0,1"
	plane = 5
	blend_mode = BLEND_ADD
	appearance_flags = KEEP_TOGETHER

/mob/eye
	invisibility = 101

/mob/eye/Login()
	..()
	loc = locate(4, 4, 1)
	client.screen += new /atom/movable/screen/plane_master/lighting
	client.screen += new /atom/movable/screen/plane_master/ambient
	client.screen += new /atom/movable/screen/ambient_fill
	var/atom/movable/screen/display_holder/holder = new
	holder.vis_contents += new /atom/movable/screen/display
	client.screen += holder
