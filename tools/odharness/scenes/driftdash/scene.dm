// MOVE-67, the user: "dashed and got pulled back, but i think it instantly pulled me back before i could see" (tg's
// ninja dash while drifting in space). The player's mob drifts (od_drift, not Trail: drawn ahead of the server) east
// at 6 tiles a second; the dash is a loc set 5 tiles away, across the drift, then 5 back against it; the drift goes on
// from there. world.log "dash" lines carry the server's place a tick and four ticks after each dash.

/world
	view = 10
	maxx = 60
	maxy = 30
	maxz = 1
	fps = 20
	mob = /mob/dasher

/turf
	icon = 'tiles.dmi'
	icon_state = "floor"

/mob/dasher
	icon = 'tiles.dmi'
	icon_state = "mob"

/proc/place(atom/movable/M)
	var/list/i = od_drift_info(M)
	return "[round(M.x + (i ? i[3] : 0), 0.01)],[round(M.y + (i ? i[4] : 0), 0.01)]"

/mob/dasher/Login()
	..()
	dash_loop()

/mob/dasher/proc/dash_loop()
	set waitfor = 0
	sleep(10)
	while(client)
		od_drift_stop(src)
		loc = locate(5, 10, 1)
		sleep(world.tick_lag * 2)
		od_drift(src, 6, 0)
		sleep(world.tick_lag * 6)
		dash(x, y + 5, "across")
		sleep(world.tick_lag * 6)
		dash(x - 5, y, "against")
		sleep(world.tick_lag * 8)

/mob/dasher/proc/dash(tx, ty, name)
	var/before = place(src)
	loc = locate(tx, ty, 1)
	sleep(world.tick_lag)
	var/one = place(src)
	sleep(world.tick_lag * 3)
	world.log << "dash [name] from [before] to [tx],[ty]: a tick [one], four ticks [place(src)]"
