// BYOND: the default world.IsBanned() gives null when the player is not banned (OD gave 0)
/proc/RunTest()
	ASSERT(isnull(world.IsBanned("key", "127.0.0.1", "123", "seeker")))
	ASSERT(isnull(world.IsBanned()))
