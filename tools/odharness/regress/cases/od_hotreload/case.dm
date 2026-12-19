// OD only: hot reload of DM code through the debug adapter. driver.py edits a copy of this file, compiles
// it beside the running json and sends "hotreload". It finds the lines it edits by the marks at their ends.

// As /tg/ after init: with no player the game pauses, and a paused game must still serve the debugger
/world
	sleep_offline = 1
	fps = 10 // MARK:fps

/datum/hr_thing
	var/level = 1 // MARK:level

// hr.dmi is written by the driver: an icon edited alone must reach a client that had it cached
/obj/hr_icon
	icon = 'hr.dmi'
	icon_state = "a"

// Small (sent as data, not by hash); the driver copies another file over it, which keeps that file's old time
/obj/hr_small
	icon = 'hr_small.dmi'
	icon_state = "a"

/mob/Login()
	..()
	loc = locate(5, 5, 1)
	regress_log("login", 1)

/proc/hr_value()
	return "old" // MARK:value

/proc/hr_sleeper()
	sleep(50)
	regress_log("sleeper", "old") // MARK:sleeper
	regress_log("after", hr_value())

/proc/hr_command(c)
	switch(c)
		if("value")
			regress_log("value", hr_value())
		if("sleep")
			spawn(0)
				hr_sleeper()
		if("level")
			var/datum/hr_thing/t = new
			regress_log("level", t.level)
	regress_log("cmd done", c)

/proc/regress_run()
	new /obj/hr_icon(locate(5, 5, 1))
	new /obj/hr_small(locate(4, 5, 1))
	while(TRUE)
		if(fexists("cmd.txt"))
			var/c = trimtext(file2text("cmd.txt"))
			fdel("cmd.txt")
			if(c == "quit")
				return
			hr_command(c)
		sleep(1)
