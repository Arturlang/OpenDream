// TGMC's emissive blocker overlay copies the mob's dir (fast_emissive_blocker: blocker.dir = make_blocker.dir).
// BYOND read it back from overlays as dir 0 and OD as 2 (smoke od_dir_overlays). This records which dir BYOND
// stores for an overlay, by how the overlay got its dir and which way the parent faces.
/obj/thing
	icon = 'icon.dmi'
	icon_state = "a"

/proc/overlay_dir(parent_dir, how)
	var/obj/thing/T = new(locate(1, 1, 1))
	T.dir = parent_dir
	var/mutable_appearance/M = new
	M.icon = 'icon.dmi'
	M.icon_state = "a"
	switch(how)
		if("default")
		if("set_south")
			M.dir = SOUTH
		if("set_west")
			M.dir = WEST
		if("set_parent")
			M.dir = T.dir
		if("set_zero")
			M.dir = 0
		if("image_dir_east")
			M = image('icon.dmi', icon_state = "a", dir = EAST)
		if("list_add", "list_assign", "appearance_add")
			M.dir = WEST
	// TGMC's add_overlay() adds a list; update_appearance() adds each overlay's .appearance
	if(how == "list_add")
		T.overlays += list(M)
	else if(how == "list_assign")
		T.overlays = list(M)
	else if(how == "appearance_add")
		var/mutable_appearance/A = M.appearance
		regress_log("appearance_add parent [parent_dir] before: M.dir", "[M.dir] appearance.dir [A.dir]")
		T.overlays += M.appearance
	else
		T.overlays += M
	var/mutable_appearance/O = T.overlays[1]
	. = "[O.dir]"
	// Turning the parent after the overlay is added
	T.dir = NORTH
	O = T.overlays[1]
	. += " after NORTH [O.dir]"
	del(T)

/proc/regress_run()
	for(var/how in list("default", "set_south", "set_west", "set_parent", "set_zero", "image_dir_east", "list_add", "list_assign", "appearance_add"))
		for(var/parent_dir in list(SOUTH, WEST))
			regress_log("[how] parent [parent_dir]", overlay_dir(parent_dir, how))
