// Round restarts (user 2026-12-18: "restarts in OD completely close the game"). world.Reboot(reason) must bring the
// world back and the players with it; shutdown() stops for real. Lines "REBOOT ..." in world.log.
// Verbs: setvar N (sets counter), openwin (a skin window made by winclone), reboot R (world.Reboot(R)),
// stop (shutdown()), status (logs counter, boots, the player).
/world
	view = 5
	maxx = 11
	maxy = 11
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/player

var/counter = 7
var/boot_time

/world/New()
	..()
	boot_time = world.realtime
	world.log << "REBOOT world new counter=[counter]"

/world/Reboot(reason)
	world.log << "REBOOT world reboot reason=[reason]"
	return ..()

/world/Del()
	world.log << "REBOOT world del"
	..()

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/player
	icon = null

/mob/player/Login()
	..()
	loc = locate(6, 6, 1)
	world.log << "REBOOT login [key] counter=[counter]"

/mob/verb/setvar(n as num)
	set hidden = 1
	counter = n
	world.log << "REBOOT counter set [counter]"

/mob/verb/openwin()
	set hidden = 1
	winclone(usr, "window", "rebootwin")
	winset(usr, "rebootwin", "is-visible=true;size=200x100")
	usr << browse("<p>before the reboot</p>", "window=rebootpop;size=200x100")
	world.log << "REBOOT window opened"

/mob/verb/reboot(r as num)
	set hidden = 1
	world.log << "REBOOT asking [r]"
	world.Reboot(r)

/mob/verb/stop()
	set hidden = 1
	world.log << "REBOOT asking shutdown"
	shutdown()

// A shell command that runs about 3 s (the test looks for its window meanwhile)
/mob/verb/shellwait()
	set hidden = 1
	world.log << "REBOOT shell start"
	var/code = shell("cmd /c ping -n 4 127.0.0.1 > nul")
	world.log << "REBOOT shell done [code]"

/mob/verb/status()
	set hidden = 1
	world.log << "REBOOT status counter=[counter] key=[usr.key]"
