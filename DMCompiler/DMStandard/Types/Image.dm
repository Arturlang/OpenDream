/image
	parent_type = /datum

	//note these values also need to be set in MutableAppearance.cs
	var/alpha = 255
	var/tmp/animate_movement = 1
	var/tmp/appearance
	var/appearance_flags = 0
	var/blend_mode = 0
	var/color = null
	var/list/contents
	var/density = 0
	var/desc = null
	var/gender = "neuter"
	var/glide_size = 0
	var/infra_luminosity = 0
	var/invisibility = 0
	var/list/filters = list()
	var/layer = FLOAT_LAYER
	var/luminosity = 0
	var/maptext = null
	var/maptext_width = 32
	var/maptext_height = 32
	var/maptext_x = 0
	var/maptext_y = 0
	var/tmp/mouse_over_pointer = 0 
	var/tmp/mouse_drag_pointer = 0 
	var/tmp/mouse_drop_pointer = 1 
	var/mouse_drop_zone = 0 
	var/tmp/mouse_opacity = 1
	var/name = null
	var/opacity = 0
	var/list/overlays = null
	var/tmp/override = 0
	var/tmp/pixel_step_size = 0
	var/pixel_x = 0
	var/pixel_y = 0
	var/pixel_w = 0
	var/pixel_z = 0
	var/plane = FLOAT_PLANE
	var/render_source
	var/render_target
	var/screen_loc
	var/suffix
	var/text
	var/matrix/transform
	var/list/underlays = null
	var/tmp/list/verbs

	var/tmp/x = 0
	var/tmp/y = 0
	var/tmp/z = 0
	var/list/vis_contents

	var/dir = SOUTH
	var/icon
	var/icon_state
	var/icon_w = 0
	var/icon_z = 0

	var/tmp/atom/loc

	// The ref does not mention the pixel_x and pixel_y args...
	New(icon, loc, icon_state, layer, dir, pixel_x, pixel_y)
