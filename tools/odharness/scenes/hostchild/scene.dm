// harness_check hostchild: a server that holds a few hundred MB (as a /tg/ server holds GBs, so its end takes a
// while) and reboots itself once: a new server child of the same host. Lines "HOSTCHILD ..." in world.log.
/world
	maxx = 5
	maxy = 5
	maxz = 1

var/list/ballast

/world/New()
	..()
	// 400 lists of 64k items: about 400 MB of list storage
	ballast = list()
	for(var/i in 1 to 400)
		var/list/L = new /list(65536)
		ballast += list(L)
	if(fexists("hostchild_rebooted.txt"))
		world.log << "HOSTCHILD ready after reboot"
	else
		text2file("1", "hostchild_rebooted.txt")
		world.log << "HOSTCHILD ready first"
		spawn(10)
			world.Reboot()
