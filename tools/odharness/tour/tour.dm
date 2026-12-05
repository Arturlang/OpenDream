// TGMC tour: the first player is taken through a fixed list of steps. tour.py captures each one.
// Protocol, in the game folder: the director appends "STEP <n> <name> <kind> <arg>" to tour_<engine>.log and waits
// until tour_<engine>.go holds a number >= n. Kinds:
//   shot  - the step is on the screen now; capture the windows, then go
//   film  - on go, the director waits 0.5 s and starts the animation; film <arg> ms from go
//   popup - a prompt or TGUI window is open; capture every window, close the prompts, then go
//   menu  - right click the tile <arg> ("dx,dy" from the player) and capture the menu, then go
#ifdef OPENDREAM
#define TOUR_ENGINE "od"
#else
#define TOUR_ENGINE "byond"
#endif

// TGMC makes these rust_g calls. The built-in procs are enough here, and the same on both engines.
#ifdef file2text
#undef file2text
#endif
#ifdef text2file
#undef text2file
#endif

var/global/tour_started = FALSE
var/global/tour_step_number = 0

/proc/tour_log(text)
	text2file("[text]\n", "tour_[TOUR_ENGINE].log")

/proc/tour_step(name, kind = "shot", arg = "")
	var/n = ++tour_step_number
	tour_log("STEP [n] [name] [kind] [arg]")
	var/polls = 0
	while(text2num(file2text("tour_[TOUR_ENGINE].go")) < n)
		sleep(2)
		if(++polls % 100 == 0)
			tour_log("NOTE step [n] still waits; go file reads '[file2text("tour_[TOUR_ENGINE].go")]'")

/mob/new_player/Login()
	. = ..()
	if(tour_started)
		return
	tour_started = TRUE
	var/client/C = client
	spawn(20)
		tour_run(C)

/proc/tour_film(name, ms)
	tour_step(name, "film", ms)
	sleep(5)

/proc/tour_run(client/C)
	// tour.py --looks: no lobby steps, and no sound (DreamSeeker has no mute of its own)
	tour_mute = fexists("odtour_looks.txt")
	if(tour_mute)
		C << sound(null)
	else
		tour_lobby(C)
	tour_round(C)

/proc/tour_lobby(client/C)
	tour_step("lobby")
	// Preferences from the lobby (its Setup Character button), then closed and opened again
	C.prefs.ShowChoices(C.mob)
	sleep(40)
	tour_step("lobby_preferences", "popup")
	SStgui.close_user_uis(C.mob)
	sleep(10)
	C.prefs.ShowChoices(C.mob)
	sleep(40)
	tour_step("lobby_preferences_again", "popup")
	SStgui.close_user_uis(C.mob)
	// The preview of a dressed marine, and the larva a xenomorph job shows (not saved)
	var/list/old_jobs = C.prefs.job_preferences
	for(var/job in list(SQUAD_MARINE, ROLE_XENOMORPH))
		C.prefs.job_preferences = list("[job]" = JOBS_PRIORITY_HIGH)
		sleep(10)
		C.prefs.ShowChoices(C.mob)
		sleep(40)
		tour_step("lobby_preferences_[job == SQUAD_MARINE ? "marine" : "xeno"]", "popup")
		SStgui.close_user_uis(C.mob)
	C.prefs.job_preferences = old_jobs

/proc/tour_round(client/C)
	tour_log("NOTE after lobby: state [SSticker.current_state], latejoin [length(GLOB.latejoin)]")
	var/waited = 0
	while(!length(GLOB.latejoin) || SSticker.current_state < GAME_STATE_PLAYING)
		sleep(10)
		if(++waited % 10 == 0)
			tour_log("NOTE waiting for the round: state [SSticker.current_state], latejoin [length(GLOB.latejoin)]")

	// Spawn: a dressed field commander, as the join menu makes one
	// The same tile on both engines: the latejoin point with the least x, then y
	var/turf/spot
	for(var/atom/point as anything in GLOB.latejoin)
		var/turf/T = get_turf(point)
		if(!spot || T.x < spot.x || (T.x == spot.x && T.y < spot.y))
			spot = T
	var/mob/living/carbon/human/M = new(spot)
	var/datum/outfit/outfit = new /datum/outfit/job/command/fieldcommander
	outfit.equip(M)
	M.name = "Tour Commander"
	M.real_name = "Tour Commander"
	// The same face on both engines (a new human's look is random): long red hair, no beard, blue eyes
	M.gender = MALE
	M.physique = MALE
	M.h_style = "Braid Long"
	M.r_hair = 128
	M.g_hair = 0
	M.b_hair = 0
	M.f_style = "Shaved"
	M.grad_style = "None"
	M.ethnicity = "Western"
	M.r_eyes = 0
	M.g_eyes = 0
	M.b_eyes = 200
	M.update_body()
	M.update_hair()
	M.key = C.key
	sleep(30)
	tour_hair(M)
	tour_step("spawn")
	if(fexists("odtour_looks.txt")) // tour.py --looks
		tour_looks(C, M, spot)
		tour_log("DONE")
		return
	tour_step("say_box", "say") // the runner presses T and Esc
	tour_parallax(M)
	if(fexists("odtour_quick.txt")) // tour.py --quick
		tour_swaps_and_multiz(M)
		return
	if(fexists("odtour_tgui.txt")) // tour.py --tgui
		tour_tgui(C, M, spot)
		tour_log("DONE")
		return

	// Overlays in each direction
	for(var/d in list(WEST, NORTH, EAST, SOUTH))
		M.setDir(d)
		sleep(5)
		tour_step("face_[dir2text(d)]")

	// Other mobs: a zombie, a plain human and a dead one
	var/turf/east1 = locate(spot.x + 1, spot.y, spot.z)
	var/turf/east2 = locate(spot.x + 2, spot.y, spot.z)
	var/mob/zombie = new /mob/living/carbon/human/species/zombie(east1)
	zombie.name = "tour zombie"
	var/mob/living/carbon/human/other = new(east2)
	other.name = "tour human"
	var/mob/living/carbon/human/dead = new(locate(spot.x - 1, spot.y, spot.z))
	dead.name = "tour dead"
	dead.death()
	sleep(15)
	tour_step("other_mobs")

	// Animations, filmed
	tour_film("anim_spin", 2500)
	M.SpinAnimation(10, 2)
	sleep(25)
	tour_film("anim_jitter", 1500)
	M.do_jitter_animation()
	sleep(15)
	tour_film("anim_shake", 3000)
	M.Shake()
	sleep(30)
	tour_film("anim_flash", 1500)
	animation_flash_color(other)
	sleep(15)
	tour_film("anim_teleport", 3000)
	animation_teleport_quick_out(other)
	sleep(12)
	animation_teleport_quick_in(other)
	sleep(18)

	// States of the body
	M.set_resting(TRUE)
	sleep(10)
	tour_step("resting")
	M.set_resting(FALSE)
	sleep(10)
	M.apply_damage(40, BRUTE)
	M.apply_damage(30, BURN)
	sleep(10)
	tour_step("hurt")
	M.revive(TRUE)
	sleep(10)

	// Chat
	to_chat(C, span_notice("Tour: a notice."))
	to_chat(C, span_danger("Tour: a danger line."))
	to_chat(C, span_boldnotice("Tour: a bold notice with <i>italics</i> and <u>underline</u>."))
	sleep(10)
	tour_step("chat")

	// BYOND prompts
	spawn(0)
		input(C, "Tour text prompt", "Tour text", "abc") as text|null
	sleep(10)
	tour_step("input_text", "popup")
	spawn(0)
		input(C, "Tour number prompt", "Tour number", 5) as num|null
	sleep(10)
	tour_step("input_num", "popup")
	spawn(0)
		input(C, "Tour list prompt", "Tour list", "banana") as null|anything in list("apple", "banana", "cherry", "date")
	sleep(10)
	tour_step("input_list", "popup")
	var/list/many = list()
	for(var/i in 1 to 60)
		many += "item [i]"
	spawn(0)
		input(C, "Tour long list prompt", "Tour long list") as null|anything in many
	sleep(10)
	tour_step("input_long_list", "popup")
	spawn(0)
		input(C, "Tour message prompt", "Tour message", "line one\nline two") as message|null
	sleep(10)
	tour_step("input_message", "popup")
	spawn(0)
		alert(C, "Tour alert with three buttons", "Tour alert", "One", "Two", "Three")
	sleep(10)
	tour_step("alert", "popup")

	tour_tgui(C, M, spot)

	// Right click menu: three items and a mob on one tile, one tile south
	var/turf/south = locate(spot.x, spot.y - 1, spot.z)
	new /obj/item/tool/wrench(south)
	new /obj/item/tool/screwdriver(south)
	new /obj/item/tool/crowbar(south)
	var/mob/living/carbon/human/crowd = new(south)
	crowd.name = "tour crowd"
	// As with Shift held in TGMC's skin: a right click opens the menu and is not sent to the game
	winset(C, null, "map.right-click=false")
	sleep(15)
	tour_step("menu_stack", "menu", "0,-1")
	tour_step("menu_self", "menu", "0,0")
	winset(C, null, "map.right-click=true")
	tour_swaps_and_multiz(M)

// The time from a TGUI window's initialize() to its first message from the page (the page is loaded): a NOTE line
var/global/list/tour_tgui_init = list()

/datum/tgui_window/initialize(strict_mode = FALSE, assets = list(), inline_html = "", inline_js = "", inline_css = "")
	tour_tgui_init[id] = world.timeofday
	return ..()

/datum/tgui_window/on_message(type, payload, href_list)
	if(status != TGUI_WINDOW_READY && (id in tour_tgui_init))
		tour_log("NOTE tgui [id] loaded ([type]) after [(world.timeofday - tour_tgui_init[id]) * 100] ms")
		tour_tgui_init -= id
	return ..()

// tour.py --tguifilm: each TGUI window opens in a film step (<name>_open), so every frame of the open is kept
/proc/tour_tgui_film(name)
	if(fexists("odtour_tguifilm.txt"))
		tour_film("[name]_open", 3000)

/proc/tour_tgui(client/C, mob/living/carbon/human/M, turf/spot)
	var/list/many = list()
	for(var/i in 1 to 60)
		many += "item [i]"
	// TGUI prompts
	tour_tgui_film("tgui_alert")
	spawn(0)
		tgui_alert(M, "Tour TGUI alert", "Tour TGUI alert", list("Yes", "No", "Maybe"))
	sleep(25)
	tour_step("tgui_alert", "popup")
	SStgui.close_user_uis(M)
	tour_tgui_film("tgui_input_list")
	spawn(0)
		tgui_input_list(M, "Tour TGUI list", "Tour TGUI list", many)
	sleep(25)
	tour_step("tgui_input_list", "popup")
	SStgui.close_user_uis(M)
	tour_tgui_film("tgui_input_text")
	spawn(0)
		tgui_input_text(M, "Tour TGUI text", "Tour TGUI text", "abc")
	sleep(25)
	tour_step("tgui_input_text", "popup")
	SStgui.close_user_uis(M)
	tour_tgui_film("tgui_input_number")
	spawn(0)
		tgui_input_number(M, "Tour TGUI number", "Tour TGUI number", 5)
	sleep(25)
	tour_step("tgui_input_number", "popup")
	SStgui.close_user_uis(M)

	// Full TGUI windows
	tour_tgui_film("tgui_preferences")
	C.prefs.ui_interact(M)
	sleep(40)
	tour_step("tgui_preferences", "popup")
	SStgui.close_user_uis(M)
	var/obj/machinery/vending/cigarette/vendor = new(locate(spot.x, spot.y + 1, spot.z))
	sleep(5)
	tour_tgui_film("tgui_vendor")
	vendor.ui_interact(M)
	sleep(40)
	tour_step("tgui_vendor", "popup")
	SStgui.close_user_uis(M)

/proc/tour_swaps_and_multiz(mob/living/carbon/human/M)
	// Ghost. Each body swap is filmed: OD flashed the whole view when the client went into a new mob
	// As an admin does it: the Aghost verb out and in again (localhost is an admin, config LOCALHOST_RANK)
	var/client/C = M.client
	tour_log("NOTE admin: [C?.holder ? "yes" : "no"]")
	tour_film("ghost_swap", 2500)
	var/mob/dead/observer/ghost
	if(C?.holder)
		SSadmin_verbs.dynamic_invoke_verb(C, /datum/admin_verb/aghost)
		ghost = C.mob
	else
		ghost = M.ghostize(TRUE, TRUE)
	tour_look("ghost", ghost)
	tour_look("body", M)
	tour_walk(ghost)
	sleep(5)
	tour_step("ghost")
	// The ghost alone, a tile east of the body: its look (alpha, overlays) without the body under it
	ghost.abstract_move(get_step(M, EAST))
	sleep(5)
	tour_step("ghost_apart")
	ghost.abstract_move(get_turf(M))
	tour_film("body_swap", 2500)
	if(C?.holder)
		SSadmin_verbs.dynamic_invoke_verb(C, /datum/admin_verb/aghost)
	else if(ghost)
		usr = ghost
		ghost.reenter_corpse()
	tour_walk(M)
	sleep(5)
	tour_step("back_in_body")

	// An admin ghost takes another body (Give Mob: take_over), then the Aghost verb back into the first one
	var/mob/living/carbon/human/taken = new(get_step(M, EAST))
	var/datum/outfit/taken_outfit = new /datum/outfit/job/command/fieldcommander
	taken_outfit.equip(taken)
	taken.name = "Tour Taken"
	sleep(10)
	tour_film("ghost_again", 1500)
	if(C?.holder)
		SSadmin_verbs.dynamic_invoke_verb(C, /datum/admin_verb/aghost)
	else
		M.ghostize(TRUE, TRUE)
	sleep(20)
	tour_film("take_swap", 2500)
	var/mob/dead/observer/taker = C?.mob
	if(istype(taker))
		taken.take_over(taker, TRUE)
	tour_walk(taken)
	sleep(5)
	tour_step("in_taken_body")
	if(taken.mind)
		taken.mind.transfer_to(M, TRUE)
	sleep(10)

	// A new dressed body, made and entered in one tick (an admin's spawn). OD showed its overlays one by one.
	tour_film("fresh_body", 2500)
	var/mob/living/carbon/human/fresh = new(get_step(M, WEST))
	var/datum/outfit/fresh_outfit = new /datum/outfit/job/command/fieldcommander
	fresh_outfit.equip(fresh)
	fresh.name = "Tour Fresh"
	fresh.key = M.key
	tour_walk(fresh)
	sleep(10)
	tour_step("in_fresh_body")
	M.key = fresh.key
	sleep(10)

	// Spatial agent, as an admin makes one: ctrl-shift click on the own ghost (CtrlShiftClickOn in observer.dm).
	// A new human gets the key, then its outfit, and the ghost is deleted, all in one tick.
	if(C?.holder)
		SSadmin_verbs.dynamic_invoke_verb(C, /datum/admin_verb/aghost)
		sleep(20)
		var/mob/dead/observer/agent_ghost = C.mob
		if(istype(agent_ghost))
			tour_film("spatial_agent", 2500)
#ifndef OPENDREAM
			sleep(15) // BYOND's film shots start late
#endif
			usr = agent_ghost
			agent_ghost.CtrlShiftClickOn(agent_ghost)
			var/mob/agent = C.mob
			tour_log("NOTE spatial agent: [agent.type]")
			tour_walk(agent)
			sleep(5)
			tour_step("in_spatial_agent")
			M.key = agent.key
			qdel(agent)
			sleep(10)

	// Multi-z (tour.py --ship multiz_debug): on each upper ship level, stand by a hole and look at the levels below
	var/list/ship_z = SSmapping.levels_by_trait(ZTRAIT_MARINE_MAIN_SHIP)
	for(var/i in 2 to length(ship_z))
		var/turf/stand = tour_hole_side(ship_z[i])
		if(!stand)
			tour_log("NOTE no hole on ship level [i] (z [ship_z[i]])")
			continue
		M.forceMove(stand)
		sleep(30)
		tour_step("multiz_level[i]")
	tour_log("DONE")

// Pixels of the hair icon, made at runtime (icon Blend): the same face must give the same on both engines
/proc/tour_hair(mob/living/carbon/human/M)
	var/mutable_appearance/hair = M.overlays_standing[HAIR_LAYER]
	if(!hair?.icon)
		tour_log("NOTE hair: none")
		return
	var/icon/I = icon(hair.icon)
	var/list/px = list()
	for(var/y in list(20, 24, 26, 28, 30))
		for(var/x in list(10, 14, 16, 18, 22))
			px += "[I.GetPixel(x, y, dir = SOUTH)]"
	tour_log("NOTE hair [M.h_style]: [jointext(px, " ")]")

// The look of an atom and its overlays (LOOK lines in the log), to compare the engines
/proc/tour_look(name, atom/A)
	tour_look_part(name, A, "")

/proc/tour_look_part(name, mutable_appearance/A, indent)
	tour_log("LOOK [name] [indent][A.icon]:[A.icon_state] alpha [A.alpha] color [json_encode(A.color)] flags [A.appearance_flags] plane [A.plane] layer [A.layer] blend [A.blend_mode] invis [A.invisibility] dir [A.dir] px [A.pixel_x],[A.pixel_y] render [A.render_source]/[A.render_target]")
	for(var/mutable_appearance/U as anything in A.underlays)
		tour_look_part(name, U, indent + "u ")
	for(var/mutable_appearance/O as anything in A.overlays)
		tour_look_part(name, O, indent + "o ")

// Right after a body swap: 4 moves as a held key makes them (client/Move), there and back, so the film shows
// whether the new body glides from the first step
/proc/tour_walk(mob/M)
	var/list/seen = list("[world.time]:[M.client ? length(M.client.screen) : -1]")
	for(var/i in 1 to 4)
		sleep(world.tick_lag)
		seen += "[world.time]:[M.client ? length(M.client.screen) : -1]"
	tour_log("NOTE screen after swap (time:count) [jointext(seen, " ")] fps [world.fps]")
	var/list/moves = list()
	for(var/i in 1 to 4)
		var/client/C = M.client
		if(!C)
			break
		var/d = i <= 2 ? EAST : WEST
		var/turf/T = get_step(M, d)
		if(!T || T.density)
			d = turn(d, 180)
			T = get_step(M, d)
		C.move_delay = 0
		var/moved = C.Move(T, d)
		moves += "[moved ? "moved" : "stuck"] [dir2text(d)] glide [M.glide_size]"
		sleep(3)
	tour_log("NOTE walk [M.type]: [jointext(moves, ", ")]")

/// A floor on level z with open space to its east and a floor under that, the first in x then y order
/proc/tour_hole_side(z)
	for(var/turf/open/floor/F in block(locate(1, 1, z), locate(world.maxx - 1, world.maxy, z)))
		if(F.density)
			continue
		var/turf/open/openspace/hole = locate(F.x + 1, F.y, z)
		if(!istype(hole))
			continue
		var/turf/open/openspace/hole2 = locate(F.x + 2, F.y, z)
		if(!istype(hole2))
			continue
		var/turf/below = GET_TURF_BELOW(hole)
		if(istype(below, /turf/open/floor))
			return F

// Parallax: the player goes 3 tiles and stands still; the space background must move on the screen, but less than
// the map does. (OD sent the layers' animations to no client: the stars stayed where they were.)
/proc/tour_parallax(mob/living/M)
	var/turf/start = get_turf(M)
	tour_step("parallax_before")
	var/moved = 0
	var/turf/T = start
	for(var/d in list(NORTH, SOUTH))
		for(var/i in 1 to 3)
			var/turf/next = get_step(T, d)
			if(!next || next.density)
				break
			M.forceMove(next)
			T = next
			moved++
			sleep(3)
		if(moved)
			tour_log("NOTE parallax: moved [moved] tiles, dir [d]")
			break
	sleep(15)
	tour_step("parallax_after")
	M.forceMove(start)
	sleep(10)

var/global/tour_mute = FALSE

/mob/playsound_local(turf/turf_source, soundin, vol, vary, frequency, falloff, is_global, channel = 0, sound/sound_to_use, distance_multiplier = 1)
	if(tour_mute)
		return
	return ..()

/// A free floor tile at dx, dy from T, or T
/proc/tour_near(turf/T, dx, dy)
	var/turf/N = locate(T.x + dx, T.y + dy, T.z)
	return (N && !N.density) ? N : T

// tour.py --looks: what players saw look wrong (playtest 2026-12-05): runechat (T1), the order designator's copies of
// a human and of a turf (T2, T3), the fullscreen overlays (T11), foam (T12), shuttle dust (T8), transit parallax (T9)
/proc/tour_looks(client/C, mob/living/carbon/human/M, turf/spot)
	C << sound(null)
	var/mob/living/carbon/human/other = new(tour_near(spot, 2, 0))
	other.name = "Tour Marine"
	other.real_name = "Tour Marine"
	sleep(10)

	// T11 eye blur (pain: shock stage 40 and up calls blur_eyes(1 or 2)): a blur filter on the game render plate,
	// size clamp(eye_blurry * 0.1, 0.6, 3). First, so --until looks_eyeblur_30 is a short run.
	for(var/blur in list(2, 20, 30))
		M.set_blurriness(blur)
		sleep(10)
		tour_step("looks_eyeblur_[blur]")
	M.set_blurriness(0)
	sleep(3)

	// T1 runechat
	M.say("Tour: a runechat line, long enough to wrap over two lines.")
	other.say("TO ME MY MEN!!")
	sleep(15)
	tour_step("looks_runechat")
	sleep(60) // the messages fade

	// T2, T3 the order designator: the marine picked (a copy of him with an outline), then a floor ordered
	var/datum/action/ability/activable/build_designator/D = new(M)
	D.owner = M
	D.select_mob_to_interact(other)
	sleep(5)
	tour_step("looks_order_select")
	var/turf/floor = tour_near(spot, 1, 2)
	var/image/I = D.get_alt_image(floor)
	floor.add_alt_appearance(/datum/atom_hud/alternate_appearance/basic/one_person, "tour_order_floor", I, M)
	sleep(5)
	tour_step("looks_order_floor")
	floor.remove_alt_appearance("tour_order_floor")
	tour_film("looks_order_flash", 1500)
	D.designate_target(floor)
	sleep(15)
	D.unindicate_target(other)
	sleep(5)

	// T11 fullscreen overlays, one at a time
	var/list/screens = list(
		list(/atom/movable/screen/fullscreen/damage/brute, 6), list(/atom/movable/screen/fullscreen/damage/oxy, 7),
		list(/atom/movable/screen/fullscreen/impaired, 2), list(/atom/movable/screen/fullscreen/impaired/crit, 9),
		list(/atom/movable/screen/fullscreen/pain, 2), list(/atom/movable/screen/fullscreen/blind, 0),
		list(/atom/movable/screen/fullscreen/flash, 0), list(/atom/movable/screen/fullscreen/machine, 0))
	for(var/list/S in screens)
		var/path = S[1]
		M.overlay_fullscreen("tour_fs", path, S[2])
		sleep(10)
		tour_step("looks_fs_[replacetext(replacetext("[path]", "/atom/movable/screen/fullscreen/", ""), "/", "_")]")
		M.clear_fullscreen("tour_fs", 0)
		sleep(3)

	// T12 foam, as a foam grenade makes it
	var/datum/reagents/R = new(1000)
	R.add_reagent(/datum/reagent/water, 100)
	var/datum/effect_system/foam_spread/F = new
	F.set_up(30, tour_near(spot, 0, 3), R)
	tour_film("looks_foam_spread", 3000)
	F.start()
	sleep(120)
	tour_film("looks_foam_end", 3000)
	sleep(60)

	// T8 the dust of a landing shuttle (create_ripples of a TAD: 7x9)
	var/obj/effect/abstract/particle_holder/P = new(tour_near(spot, 0, 3), /particles/shuttle_dust)
	P.plane = WALL_PLANE
	P.particles.position = generator(GEN_CIRCLE, 7 * 12, 9 * 12, NORMAL_RAND)
	P.particles.width = 7 * 65
	P.particles.height = 9 * 65
	tour_film("looks_dust", 2500)
	sleep(25)
	qdel(P)
	sleep(10)

	// T9 transit: the parallax goes north, then stops (arrival)
	tour_film("looks_transit", 4000)
	M.hud_used.set_parallax_movedir(NORTH, FALSE, M)
	sleep(40)
	tour_film("looks_arrive", 3000)
	M.hud_used.set_parallax_movedir(NONE, FALSE, M)
	sleep(30)

	// T12 a metal foam grenade: foam, then foamed metal walls that smooth with each other
	var/obj/item/explosive/grenade/chem_grenade/metalfoam/G = new(tour_near(spot, 0, 3))
	tour_film("looks_metalfoam", 3000)
	G.prime()
	sleep(170)
	tour_step("looks_metalfoam_walls")
