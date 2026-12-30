// NOBYOND - only OpenDream has these

/proc/RunTest()
	ASSERT(istext(OPENDREAM_VERSION))
	ASSERT(length(OPENDREAM_VERSION))
	ASSERT(world.opendream_version == OPENDREAM_VERSION)
	ASSERT(world.byond_version == DM_VERSION)
#ifndef OPENDREAM_VERSION
	CRASH("OPENDREAM_VERSION is not defined")
#endif
