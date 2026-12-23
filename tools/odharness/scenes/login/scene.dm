// auth.mode 3: world.od_login_hash() and world.od_login() of the example (od_accounts.dm), with special names:
//   Sleeper...: od_login_hash() sleeps 3 s    Stuck...: it sleeps for ever    Broken: it has a runtime error
//   Blocked: refused with a text of the game    Careless: let in with any password (the engine refuses that)
// Log lines "LOGIN ..." for the test; "LOGIN dump" has all that DM gets.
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

/world/New()
	..()
#ifdef OFFLINE // /tg/ sets this once it has initialized
	sleep_offline = TRUE
#endif
	spawn(0)
		var/n = 0
		while(TRUE)
			n++
			world.log << "LOGIN tick [n]"
			sleep(5)

/world/od_login_hash(key, address, computer_id)
	world.log << "LOGIN dump hash args [json_encode(args)]"
	if(findtext(key, "Sleeper"))
		sleep(30)
		world.log << "LOGIN slept"
	if(findtext(key, "Stuck"))
		sleep(100000)
	if(key == "Broken")
		var/datum/od_login/none
		none.key = "runtime"
	return ..()

/world/od_login(datum/od_login/login)
	var/list/seen = list()
	for(var/name in login.vars)
		if(!istype(login.vars[name], /datum) && !islist(login.vars[name]))
			seen[name] = login.vars[name]
	world.log << "LOGIN dump [json_encode(seen)]"
	if(login.key == "Careless")
		return 1
	if(login.key == "Blocked")
		return list("message" = "Blocked by the scene")
	return ..()

/world/IsBanned(key, address, computer_id, type)
	world.log << "LOGIN banned? key=[key]"
	return ..()

/client/New()
	world.log << "LOGIN client new key=[key] ckey=[ckey] connection=[connection]"
	return ..()

/client/Del()
	world.log << "LOGIN client del key=[key]"
	return ..()

/mob/viewer/Login()
	..()
	loc = locate(5, 5, 1)
	world.log << "LOGIN in mob=[key] client=[client.key] ckey=[client.ckey] names=[jointext(ClientNames(), ",")]"
	src << output("LOGINMARKER in the clear", "info")

/proc/ClientNames()
	. = list()
	for(var/client/C)
		. += C.key

/mob/viewer/verb/cancel_tokens()
	od_accounts.CancelTokens(ckey)
	world.log << "LOGIN tokens cancelled"

/mob/viewer/verb/outage()
	od_accounts.ready = FALSE
	world.log << "LOGIN outage"
	spawn(60)
		od_accounts.ready = TRUE
		world.log << "LOGIN outage over"

/mob/viewer/verb/allow_first(name as text)
	od_accounts.AllowFirstPassword(name)
	world.log << "LOGIN first allowed [name]"

/mob/viewer/verb/reboot_world()
	world.Reboot()
