// world.IsBanned() when a player connects (BYOND: before the client is made and before client/New). By the name:
//   ...Denied...: a list with "desc" (the player sees it) and "reason"
//   ...Plain...: 1 (a plain true value)
//   ...Sleeper...: sleeps 3 s, then lets them in (a database query)
//   ...LoginBanned...: a ban list with "Login" = 1: client/New is still called
//   else the default IsBanned() (null)
// Log lines "BAN ..." for the test.
/world
	view = 4
	maxx = 9
	maxy = 9
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/viewer

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/viewer
	icon = 'ghost.dmi'
	icon_state = "ghost"

// A tick count each 0.5 s: a sleeping IsBanned() must not stop the world
/world/New()
	..()
#ifdef OFFLINE // /tg/ sets this once it has initialized
	sleep_offline = TRUE
#endif
	spawn(0)
		var/n = 0
		while(TRUE)
			n++
			world.log << "BAN tick [n]"
			sleep(5)

/world/IsBanned(key, address, computer_id, type)
	world.log << "BAN ask key=[key] address=[address] cid=[computer_id] type=[type]"
	if(findtext(key, "Denied"))
		return list("reason" = "scene ban", "desc" = "Denied by the scene: go away")
	if(findtext(key, "Plain"))
		return 1
	if(findtext(key, "Sleeper"))
		sleep(30)
		world.log << "BAN slept key=[key]"
		return null
	if(findtext(key, "LoginBanned"))
		return list("reason" = "scene ban", "desc" = "Banned, but let in", "Login" = 1)
	. = ..()
	world.log << "BAN default key=[key] result=[isnull(.) ? "null" : .]"

/client/New()
	world.log << "BAN client new key=[key] address=[address] cid=[computer_id] connection=[connection]"
	return ..()

/mob/viewer/Login()
	..()
	loc = locate(5, 5, 1)
	world.log << "BAN login key=[key]"
