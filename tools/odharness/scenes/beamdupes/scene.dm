// TG-16 (/tg/: "when both sides of beams move there are duplicate beam icons"). A copy of /tg/'s beam
// (code/datums/beam.dm): Draw() makes a new set of segments each time, full segments show one shared "visuals"
// obj through vis_contents, the tip has its own made icon, segments glide (animate PARALLEL) from the old line,
// an emissive-like KEEP_APART overlay; old segments are qdel'd (tg Destroy: invisible, overlays cut, nullspace,
// vis_contents cut) and kept in a garbage list as tg's GC queue does. Both ends step in the same tick, so two
// Draws run back to back and the first Draw's segments are qdel'd in the tick they were made.
// A qdel'd segment goes to nullspace: the client learns it only from the PVS leave message, and applies at most
// net.pvs_exit_budget leaves a tick (Robust: 75). Behind a big batch of leaves (verb flood) the old segments
// stay drawn: copies of the beam along its old lines.
// Verbs: halt (ends stop), go, flood, count (server counts to world.log). -D NOANIM: no animate. -D ONEEND: only
// the target moves. -D NOEMIS: no overlay.
#define TILE 32

/world
	view = 6
	maxx = 15
	maxy = 15
	maxz = 1
	fps = 20
	turf = /turf/floor
	mob = /mob/eye

/client
	fps = 60

/turf/floor
	icon = 'beam.dmi'
	icon_state = "floor"

/mob/eye
	icon = 'beam.dmi'
	icon_state = "eye"

/obj/endpoint
	icon = 'beam.dmi'
	glide_size = 16

/obj/endpoint/origin
	name = "origin"
	icon_state = "origin"

/obj/endpoint/target
	name = "target"
	icon_state = "target"

/obj/effect/ebeam
	name = "seg"
	mouse_opacity = 0
	layer = 4.8
	var/datum/beam/owner
	var/deleted = FALSE

/obj/effect/ebeam/visuals
	name = "vis"

/obj/effect/ebeam/New(loc, beam_owner)
	..()
	owner = beam_owner

var/list/garbage = list()
var/datum/beam/the_beam
var/moving = TRUE
var/obj/endpoint/origin/O
var/obj/endpoint/target/T

/proc/qdel(obj/effect/ebeam/E)
	if(!E || E.deleted)
		return
	E.deleted = TRUE
	E.owner = null
	E.invisibility = 101
	if(length(E.overlays))
		E.overlays.Cut()
	E.loc = null
	if(length(E.vis_contents))
		E.vis_contents.Cut()
	garbage += E

/proc/qdel_in(obj/effect/ebeam/E, time)
	spawn(time)
		qdel(E)

/datum/beam
	var/atom/origin
	var/atom/target
	var/list/elements = list()
	var/obj/effect/ebeam/visuals
	var/last_draw_valid = FALSE
	var/last_ox
	var/last_oy
	var/last_tx
	var/last_ty
	var/from_ox
	var/from_oy
	var/from_tx
	var/from_ty
	var/anim_start_time = 0
	var/anim_duration = 0
	var/pending_animate_time = 0

/datum/beam/New(origin, target)
	src.origin = origin
	src.target = target

/datum/beam/proc/Start()
	visuals = new /obj/effect/ebeam/visuals()
	visuals.icon = 'beam.dmi'
	visuals.icon_state = "beam"
	visuals.vis_flags = VIS_INHERIT_PLANE|VIS_INHERIT_LAYER
	visuals.layer = 4.8
	Draw()

/datum/beam/proc/redrawing(atom/movable/mover)
#ifndef NOANIM
	var/queued_time = TILE / max(mover.glide_size, 1) * world.tick_lag
	if(queued_time > pending_animate_time)
		pending_animate_time = queued_time
#endif
	Draw()

/datum/beam/proc/Draw()
	var/animate_time = pending_animate_time
	pending_animate_time = 0
	var/progress = 1
	if(last_draw_valid && anim_duration > 0)
		progress = clamp((world.time - anim_start_time) / anim_duration, 0, 1)
	// world pixel places of the ends (centre of the tile), now and where the old beam is drawn now
	var/ox = origin.x * TILE + 16
	var/oy = origin.y * TILE + 16
	var/tx = target.x * TILE + 16
	var/ty = target.y * TILE + 16
	var/old_ox = last_draw_valid ? from_ox + (last_ox - from_ox) * progress : ox
	var/old_oy = last_draw_valid ? from_oy + (last_oy - from_oy) * progress : oy
	var/old_tx = last_draw_valid ? from_tx + (last_tx - from_tx) * progress : tx
	var/old_ty = last_draw_valid ? from_ty + (last_ty - from_ty) * progress : ty
	if(!last_draw_valid)
		animate_time = 0
	var/Angle = 90 - arctan(tx - ox, ty - oy) // degrees from north, clockwise
	var/old_angle = 90 - arctan(old_tx - old_ox, old_ty - old_oy)
	var/matrix/rot_matrix = matrix()
	rot_matrix.Turn(Angle)
	var/matrix/old_rot_matrix = matrix()
	old_rot_matrix.Turn(old_angle)
	var/delta = abs(Angle - old_angle)
	if(delta > 180)
		delta = 360 - delta
	var/animate_rotation = animate_time && delta < 90
	var/length = round(sqrt((tx - ox) ** 2 + (ty - oy) ** 2))
	var/old_length = round(sqrt((old_tx - old_ox) ** 2 + (old_ty - old_oy) ** 2))
	var/turf/origin_turf = origin.loc
	var/list/old_elements = elements
	var/list/new_elements = list()
	for(var/N in 0 to length - 1 step 32)
		var/old_pos = clamp(N + 16, 0, old_length)
		var/obj/effect/ebeam/segment = new /obj/effect/ebeam(origin_turf, src)
		new_elements += segment
		var/icon/terminal_icon = null
		if(N + 32 > length)
			terminal_icon = new('beam.dmi', "beam")
			var/cut_row = length - N
			terminal_icon.DrawBox(null, 1, cut_row, 32, 32)
			segment.icon = terminal_icon
		else
			segment.vis_contents += visuals
		segment.transform = animate_rotation ? old_rot_matrix : rot_matrix
		// place along the line: tile + pixel offset, as tg
		var/along = N + 16
		var/wx = ox + sin(Angle) * along
		var/wy = oy + cos(Angle) * along
		var/final_x = round(wx / TILE)
		var/final_y = round(wy / TILE)
		segment.loc = locate(final_x, final_y, 1)
		segment.layer = 4.8
		var/new_px = round(wx - final_x * TILE - 16, 1)
		var/new_py = round(wy - final_y * TILE - 16, 1)
		if(animate_time)
			var/owx = old_ox + sin(old_angle) * old_pos
			var/owy = old_oy + cos(old_angle) * old_pos
			segment.pixel_x = new_px + round(owx - wx, 1)
			segment.pixel_y = new_py + round(owy - wy, 1)
			if(N >= old_length)
				segment.alpha = 0
				animate(segment, alpha = 255, time = animate_time, flags = ANIMATION_PARALLEL)
			if(animate_rotation)
				animate(segment, pixel_x = new_px, pixel_y = new_py, transform = rot_matrix, time = animate_time, flags = ANIMATION_PARALLEL)
			else
				animate(segment, pixel_x = new_px, pixel_y = new_py, time = animate_time, flags = ANIMATION_PARALLEL)
		else
			segment.pixel_x = new_px
			segment.pixel_y = new_py
#ifndef NOEMIS
		var/mutable_appearance/emis = new()
		emis.icon = terminal_icon ? terminal_icon : 'beam.dmi'
		emis.icon_state = terminal_icon ? "" : "emis"
		emis.plane = 3
		emis.alpha = segment.alpha
		emis.appearance_flags = KEEP_APART|KEEP_TOGETHER|RESET_COLOR
		segment.overlays += emis
#endif
	elements = new_elements
	var/old_count = length(old_elements)
	var/new_count = length(new_elements)
	if(animate_time && old_count > new_count && progress >= 1)
		for(var/i in 1 to new_count)
			qdel(old_elements[i])
		for(var/i in new_count + 1 to old_count)
			var/obj/effect/ebeam/dying = old_elements[i]
			var/proj_pos = clamp((i - 1) * TILE + 16, 0, length)
			var/px = ox + sin(Angle) * proj_pos - dying.x * TILE - 16
			var/py = oy + cos(Angle) * proj_pos - dying.y * TILE - 16
			dying.overlays.Cut()
			animate(dying, pixel_x = round(px, 1), pixel_y = round(py, 1), alpha = 0, time = animate_time, flags = ANIMATION_PARALLEL)
			qdel_in(dying, animate_time)
	else
		for(var/E in old_elements)
			qdel(E)
	from_ox = old_ox
	from_oy = old_oy
	from_tx = old_tx
	from_ty = old_ty
	last_ox = ox
	last_oy = oy
	last_tx = tx
	last_ty = ty
	anim_start_time = world.time
	anim_duration = animate_time
	last_draw_valid = TRUE

// The ends walk round a fixed path, both in the same tick, a step every 2 ticks.
var/list/origin_path = list(NORTH, EAST, SOUTH, SOUTH, WEST, NORTH)
var/list/target_path = list(SOUTH, SOUTH, WEST, NORTH, NORTH, EAST)

// The crowd: objs that leave the client's view in one tick (verb flood), as at a /tg/ chunk edge: a walk on
// MetaStation gave 1642 PVS leaves in one tick.
#define CROWD 1600
/obj/crowd
var/list/crowd = list()

/mob/eye/Login()
	..()
	loc = locate(8, 8, 1)
	if(the_beam)
		return
	for(var/i in 1 to CROWD)
		crowd += new /obj/crowd(locate(3, 3, 1))
	O = new(locate(4, 8, 1))
	T = new(locate(12, 9, 1))
	the_beam = new(O, T)
	the_beam.Start()
	spawn(0)
		var/n = 0
		while(TRUE)
			sleep(world.tick_lag * 2)
			if(!moving)
				continue
			n++
#ifndef ONEEND
			step(O, origin_path[(n % length(origin_path)) + 1])
			the_beam.redrawing(O)
#endif
			step(T, target_path[(n % length(target_path)) + 1])
			the_beam.redrawing(T)

/mob/eye/verb/halt()
	moving = FALSE

/mob/eye/verb/go()
	moving = TRUE

/mob/eye/verb/flood()
	for(var/obj/crowd/C in crowd)
		C.loc = null
	world.log << "FLOOD [length(crowd)]"

/mob/eye/verb/count()
	var/live = 0
	var/shown = 0
	var/holders = 0
	var/tips = 0
	for(var/obj/effect/ebeam/E in world)
		if(E.loc && !E.deleted)
			live++
	for(var/obj/effect/ebeam/E in the_beam.elements)
		if(E.alpha > 0)
			shown++
		if(length(E.vis_contents))
			holders++
		else
			tips++
	world.log << "BEAMCOUNT live=[live] elements=[length(the_beam.elements)] shown=[shown] holders=[holders] tips=[tips] garbage=[length(garbage)]"
