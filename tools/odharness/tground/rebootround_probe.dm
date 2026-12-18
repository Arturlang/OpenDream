// world.Reboot() in a tg round (tground.py --extra rebootround_probe.dm): the admin restart path, SSticker.Reboot()
// with a 1 s delay, which ends in /world/Reboot (Master.Shutdown, shutdown_logging, TgsReboot) and ..(). The flag
// file marks the second world: there the round runs on to ODROUND DONE, as tground waits for. Lines "ODREBOOT ...".
#define ODREBOOT_FLAG "odreboot_probe.flag"

/datum/odround_extra/rebootround/run(client/C)
	if(fexists(ODREBOOT_FLAG))
		var/first = file2text(ODREBOOT_FLAG)
		fdel(ODREBOOT_FLAG)
		world.log << "ODREBOOT back t=[world.time] round=[GLOB.round_id] first=[first] key=[C?.key] mob=[C?.mob ? C.mob.type : "none"]"
		return
	text2file("[GLOB.round_id]", ODREBOOT_FLAG)
	world.log << "ODREBOOT go t=[world.time] round=[GLOB.round_id] key=[C?.key]"
	usr = null
	SSticker.Reboot("ODREBOOT probe", "proper completion", 10)
	sleep(600)
	world.log << "ODREBOOT FAIL no reboot in 60 s"

#undef ODREBOOT_FLAG
