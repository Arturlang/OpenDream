// TGMC moves a player to a new body with mind.transfer_to(): new_character.key = key. Movement then comes
// from a tick loop over GLOB.player_list that reads mob.client (SSinput.fire -> keyLoop).
// Log: events_<engine>.txt. Hold D before and after the transfer; the mob must keep moving.
#ifdef OPENDREAM
#define ENGINE "od"
#else
#define ENGINE "byond"
#endif

var/list/player_list = list()

/world
	view = 7
	maxx = 15
	maxy = 15
	maxz = 1
	turf = /turf/floor
	mob = /mob/walker
	fps = 20

/world/New()
	..()
	fdel("events_[ENGINE].txt")
	spawn(1)
		key_loop()

/proc/note(text)
	text2file("[world.time]\t[text]", "events_[ENGINE].txt")

/turf/floor
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/walker
	icon = 'tiles.dmi'
	icon_state = "white"
	var/transferred = FALSE

/client
	var/list/keys_held = list()
	var/list/movement_keys = list("W" = NORTH, "A" = WEST, "S" = SOUTH, "D" = EAST)

/client/verb/keyDown(_key as text)
	set instant = TRUE
	set hidden = TRUE
	keys_held[_key] = world.time
	note("down [_key] client.mob=[mob?.name] usr=[usr?.name]")

/client/verb/keyUp(_key as text)
	set instant = TRUE
	set hidden = TRUE
	keys_held -= _key
	note("up [_key] client.mob=[mob?.name] usr=[usr?.name]")

/mob/Login()
	..()
	player_list |= src
	note("Login [name] client=[!!client] key=[key]")
	var/mob/walker/W = src
	if(istype(W) && !W.transferred && name == "first")
		spawn(20)
			W.transfer()

/mob/Logout()
	player_list -= src
	note("Logout [name] client=[!!client]")
	..()

/mob/walker/New()
	..()
	if(!name || name == "walker")
		name = "first"

/mob/walker/proc/transfer()
	var/mob/walker/B = new(locate(4, 4, 1))
	B.name = "second"
	B.transferred = TRUE
	transferred = TRUE
	note("transfer start: [name] key=[key]")
	B.key = key
	note("transfer done: first.client=[!!client] second.client=[!!B.client] second.key=[B.key] client.mob=[B.client?.mob?.name]")

/proc/key_loop()
	var/last_report = 0
	while(TRUE)
		for(var/mob/M in player_list)
			var/client/C = M.client
			if(!C)
				continue
			var/dir = 0
			for(var/k in C.keys_held)
				dir |= C.movement_keys[k]
			if(dir)
				step(M, dir)
		if(world.time - last_report >= 10)
			last_report = world.time
			var/list/parts = list()
			for(var/mob/M in player_list)
				parts += "[M.name]@[M.x],[M.y] client=[!!M.client]"
			for(var/mob/M in world)
				if(!(M in player_list))
					parts += "(not listed) [M.name]@[M.x],[M.y] client=[!!M.client]"
			note("tick [jointext(parts, " ")]")
		sleep(world.tick_lag)
