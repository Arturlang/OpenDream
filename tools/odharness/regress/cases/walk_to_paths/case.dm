// Mob AI paths (walk_to, step_to, get_step_to, get_step_away), PARITY-2 and PARITY-8. OD walked a dense mob into a
// wall when walk_to planned without the mover (walls are objs), gave no step towards a target it could not reach,
// stepped get_step_away into walls, and ignored its Max. Positions per tick on BYOND 516.
/world
	view = 5
	fps = 10

/obj/wtp_wall
	density = 1

/mob/wtp_walker
	density = 1

/proc/wtp_trace(mob/M, atom/T, label, ticks)
	var/list/out = list()
	walk_to(M, T, 0, 1)
	for(var/i in 1 to ticks)
		sleep(1)
		out += "[M.x],[M.y]"
	walk(M, 0)
	regress_log(label, jointext(out, " "))

/proc/wtp_loc(atom/A)
	return A ? "[A.x],[A.y]" : "null"

/proc/regress_run()
	world.maxx = 20
	world.maxy = 20
	var/mob/wtp_walker/A = new(locate(3, 10, 1))
	wtp_trace(A, locate(9, 12, 1), "walk open", 10)
	for(var/y in 1 to 20)
		new /obj/wtp_wall(locate(12, y, 1))
	A.loc = locate(5, 10, 1)
	wtp_trace(A, locate(15, 13, 1), "walk behind wall", 12)
	regress_log("get_step_to behind wall", wtp_loc(get_step_to(A, locate(15, 13, 1))))
	A.loc = locate(11, 5, 1)
	A.dir = SOUTH
	var/obj/wtp_wall/W5 = locate() in locate(12, 5, 1)
	regress_log("step_to into wall", "[step_to(A, W5)] dir [A.dir]")
	del W5
	A.loc = locate(9, 10, 1)
	wtp_trace(A, locate(15, 10, 1), "walk round gap at 12,5", 16)
	// get_step_away: Max and walls (only cases with one best step; ties are random on BYOND)
	A.loc = locate(10, 10, 1)
	regress_log("get_step_away max 2", wtp_loc(get_step_away(A, locate(7, 10, 1), 2)))
	regress_log("get_step_away max 3", wtp_loc(get_step_away(A, locate(7, 10, 1), 3)))
	regress_log("get_step_away default far", wtp_loc(get_step_away(A, locate(3, 10, 1))))
	A.loc = locate(11, 10, 1)
	regress_log("get_step_away wall east", wtp_loc(get_step_away(A, locate(8, 8, 1))))
	for(var/obj/wtp_wall/W in world)
		del W
	A.loc = locate(1, 1, 1)
	wtp_trace(A, locate(18, 1, 1), "walk far", 20)
	A.loc = locate(1, 5, 1)
	walk_to(A, locate(9, 5, 1), 3, 1)
	sleep(12)
	walk(A, 0)
	regress_log("walk min 3", wtp_loc(A))
