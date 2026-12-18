// IGNORE: DMTests.WorldRebootReason runs this with the reboot replaced by a hook
/var/list/reboot_seen = list()

/world/Reboot(reason)
	reboot_seen += "[isnull(reason) ? "null" : reason]"
	..()

/proc/RunTest()
	world.Reboot()
	world.Reboot(1)
	world.Reboot(2)
	world.Reboot(reason = 3)
	ASSERT(reboot_seen.Join(",") == "null,1,2,3")
