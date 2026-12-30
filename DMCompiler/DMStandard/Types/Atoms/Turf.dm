/turf
	parent_type = /atom

	layer = TURF_LAYER
	var/vis_flags = 0

	// OpenDream only (SHUTTLE-16): may a flying /datum/od_grid hull be over this turf? 1: no (it stops the hull as a
	// wall does), 0: yes, null: the ship's own rule (od_grid.no_fly_over, fly_over, else world.turf's type). Set by
	// type, per turf in a map, or at run time; a new turf type (ChangeTurf) takes that type's value.
	var/od_ship_block = null

	// Enter/Exit/Entered/Exited rules for turfs are in /atom (_Atom.dm)
