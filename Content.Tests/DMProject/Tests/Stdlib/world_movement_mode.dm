// world.movement_mode can be set in the world definition (Goonstation: movement_mode = TILE_MOVEMENT_MODE)
/world
	movement_mode = TILE_MOVEMENT_MODE

/proc/RunTest()
	ASSERT(world.movement_mode == TILE_MOVEMENT_MODE)
	world.movement_mode = PIXEL_MOVEMENT_MODE
	ASSERT(world.movement_mode == PIXEL_MOVEMENT_MODE)
