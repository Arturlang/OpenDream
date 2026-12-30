// Prints the OpenDream version from DM, and has a reboot verb for the test case
/world
	maxx = 5
	maxy = 5
	maxz = 1
	view = 2
	mob = /mob/viewer

/world/New()
	..()
	world.log << "VERSION world=[world.opendream_version] compiler=[OPENDREAM_VERSION] byond=[world.byond_version]"

/mob/viewer/Login()
	..()
	loc = locate(3, 3, 1)
	world.log << "VERSION in [key]"

/mob/viewer/verb/reboot_world()
	set name = "reboot-world"
	world.log << "VERSION rebooting"
	world.Reboot()
